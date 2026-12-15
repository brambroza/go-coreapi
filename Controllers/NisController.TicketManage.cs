using System.Globalization;
using System.Security.Claims;
using goalongapi.Dtos.Nis;
using goalongapi.Models.Nis;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace goalongapi.Controllers;

/// <summary>
/// NIS — Service Manager จัดการตั๋วที่สร้างไปแล้ว (แก้ไข / ปิด / ลบ) + guard ของ wizard แก้ไขโครงการ
///
/// กติกา (backend เป็นผู้ตัดสิน — client mirror ไว้แค่ปิด/เปิดปุ่ม):
///   ยังไม่เริ่ม  → แก้ได้ทุกช่อง · ปิดได้ · ลบได้
///   เริ่มแล้ว    → แก้ได้เฉพาะหัวข้อ/ความสำคัญ/กำหนดส่ง · ปิดได้ · ลบไม่ได้
///   ปิดแล้ว      → แก้/ปิด/ลบไม่ได้
///   รออนุมัติคำขอ (Waiting Approval) → จัดการผ่านแท็บคำขอเท่านั้น
///
/// Auth: [Authorize] + role claim "mng" ทั้งสาม endpoint (ต่างจากส่วนอื่นของ NisController ที่ไม่มี [Authorize])
/// เพราะเป็น action ทำลายข้อมูล/เปลี่ยนสถานะแทนช่าง — ข้อยกเว้นแบบเดียวกับ tickets/{id}/photos
/// </summary>
public partial class NisController
{
    private const string TicketClosedCode = "TICKET_CLOSED";
    private const string TicketAlreadyStartedCode = "TICKET_ALREADY_STARTED";
    private const string TicketTypeLockedCode = "TICKET_TYPE_LOCKED";
    private const string ProjectFieldLockedCode = "PROJECT_FIELD_LOCKED";
    private const string OnsiteQuotaBelowUsedCode = "ONSITE_QUOTA_BELOW_USED";

    /// เหตุผล/หมายเหตุขั้นต่ำของการลบและการปิดโดย SM
    private const int ManageReasonMinLength = 5;

    /// <summary>role claim จาก JWT ("mng" = Service Manager) — JwtBearer อาจ map เป็น ClaimTypes.Role จึงอ่านทั้งสองชื่อ</summary>
    private bool IsNisManager()
    {
        var role = User.FindFirst("role")?.Value ?? User.FindFirst(ClaimTypes.Role)?.Value;
        return string.Equals(role, "mng", StringComparison.OrdinalIgnoreCase);
    }

    private static ObjectResult ManagerOnlyForbidden() => new(new
    {
        code = "NIS_MANAGER_ONLY",
        message = "เฉพาะ Service Manager เท่านั้นที่ทำรายการนี้ได้",
    })
    { StatusCode = StatusCodes.Status403Forbidden };

    /// ตั๋วปิดงานแล้ว (Closed / Done)
    private static bool IsTicketClosed(NisTicket t) => t.Status is "Closed" or "Done";

    /// <summary>
    /// ตั๋วที่ช่างเริ่มงานแล้ว — รับงาน (Pct ≥ 10) / เช็คอิน / อยู่ระหว่างทำ / รออนุมัติปิด
    /// ตั๋วที่มอบหมายแล้วแต่ช่างยังไม่กดรับ (Scheduled, Pct 0) ถือว่า "ยังไม่เริ่ม"
    /// </summary>
    private static bool IsTicketStarted(NisTicket t) =>
        !IsTicketClosed(t)
        && (t.Pct > NIS_PCT_NOT_ACCEPTED
            || t.CheckInTime != null
            || t.Status is "In Progress" or "Pending" or "Waiting Close Approval");

    /// <summary>
    /// เลขรันถัดไปของ TicketCode (TK-{prefix}-{projectNo}-{run}) — นับรวมตั๋วที่ลบแล้ว (soft delete)
    /// ใช้ค่ามากสุดระหว่าง "เลขท้ายสูงสุดของ code ที่ prefix ตรงกัน" กับ "จำนวนตั๋วประเภทนี้" แล้ว +1
    /// → ไม่มีทางได้เลขที่เคยออกไปแล้ว แม้ตั๋วกลางลำดับถูกลบ
    /// </summary>
    /// <param name="projectId">โครงการ</param>
    /// <param name="type">ประเภทตั๋ว (กำหนด prefix)</param>
    /// <param name="projectNo">เลขโครงการที่ใช้ประกอบ code</param>
    private async Task<int> NextTicketRunNoAsync(string projectId, string? type, string? projectNo)
    {
        var codePrefix = $"TK-{TicketPrefixFor(type)}-{FormatProjectNo(projectNo)}-";

        var rows = await _context.NisTickets
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(t => t.ProjectId == projectId)
            .Select(t => new { t.TicketCode, t.Type, t.ParentTicketId })
            .ToListAsync();

        var maxSuffix = 0;
        foreach (var row in rows)
        {
            var code = row.TicketCode;
            if (string.IsNullOrEmpty(code) || !code.StartsWith(codePrefix, StringComparison.Ordinal)) continue;
            if (int.TryParse(code[codePrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                maxSuffix = Math.Max(maxSuffix, n);
        }

        // ใบรายวันงานติดตั้งไม่กินเลขรัน (code = ใบหลัก + "-D01")
        var sameTypeCount = rows.Count(r => r.Type == type && r.ParentTicketId == null);
        return Math.Max(maxSuffix, sameTypeCount) + 1;
    }

    /// ลบนัด Google Calendar ที่ผูกกับตั๋ว — best-effort (ไม่มี mapping / ยังไม่ต่อ OAuth ไม่ถือว่าผิดพลาด)
    private async Task RemoveTicketCalendarEventAsync(NisTicket ticket)
    {
        try
        {
            await _googleOAuthCalendar.DeleteEventForTicketAsync(ticket.CmpId, "nis", ticket.TicketId);
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "NIS ticket manage: ไม่ได้ลบนัด Google Calendar ของตั๋ว {TicketId}", ticket.TicketId);
        }
    }

    /// Expo push ถึงช่างทุกคนที่รับมอบหมายตั๋ว (ปิดแอปก็ถึง) — best-effort, dedupe ระดับนาที
    private async Task PushTicketManagedAsync(NisTicket ticket, string action, string title)
    {
        try
        {
            var stamp = DateTime.Now.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
            var body = $"{ticket.TicketCode ?? ticket.TicketId} · {ticket.Title}";
            foreach (var staff in SplitAssignees(ticket.Assignee))
            {
                await _push.SendToStaffAsync(
                    ticket.CmpId,
                    staff,
                    eventKey: $"{action}:{ticket.TicketId}:{staff}:{stamp}",
                    title: title,
                    body: body,
                    ticketId: ticket.TicketId,
                    data: new Dictionary<string, string> { ["type"] = action });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "NIS ticket manage push ไม่สำเร็จ (ticket {TicketId}, action {Action})", ticket.TicketId, action);
        }
    }

    // ── PUT api/nis/tickets/{id} ─────────────────────────────────────────────

    /// <summary>
    /// Service Manager แก้ข้อมูลหลักของตั๋ว (หัวข้อ / ประเภท / ความสำคัญ / กำหนดส่ง) — ส่งเฉพาะ field ที่แก้
    /// ตั๋วที่เริ่มงานแล้วเปลี่ยนประเภทไม่ได้ · เปลี่ยนประเภท (ตั๋วที่ยังไม่เริ่ม) จะออก TicketCode ใหม่ตาม prefix ของประเภทใหม่
    /// Matches frontend updateNisTicket.
    /// </summary>
    /// <response code="403">ไม่ใช่ role mng</response>
    /// <response code="409">TICKET_CLOSED / TICKET_TYPE_LOCKED / TICKET_WAITING_APPROVAL</response>
    [Authorize]
    [HttpPut("tickets/{id}")]
    public async Task<IActionResult> EditTicket(string id, [FromBody] NisTicketEditDto dto)
    {
        if (!IsNisManager()) return ManagerOnlyForbidden();

        var ticket = await _context.NisTickets
            .Include(t => t.Files)
            .FirstOrDefaultAsync(t => t.TicketId == id);
        if (ticket == null)
            return NotFound(new { message = $"Ticket {id} not found" });
        if (!string.IsNullOrWhiteSpace(dto.CmpId) && ticket.CmpId != dto.CmpId)
            return Forbid();
        if (IsWaitingApproval(ticket))
            return WaitingApprovalConflict(ticket);
        if (IsTicketClosed(ticket))
            return Conflict(new { code = TicketClosedCode, message = "ตั๋วนี้ปิดงานแล้ว แก้ไขไม่ได้" });

        if (dto.Title != null)
        {
            var title = dto.Title.Trim();
            if (title.Length == 0) return BadRequest(new { message = "title is required" });
            if (title.Length > 500) return BadRequest(new { message = "title ยาวเกิน 500 ตัวอักษร" });
            ticket.Title = title;
        }

        if (dto.Priority != null)
        {
            var priority = dto.Priority.Trim();
            if (priority.Length is 0 or > 20) return BadRequest(new { message = "priority ไม่ถูกต้อง" });
            ticket.Priority = priority;
        }

        if (dto.Due != null)
        {
            var due = ParseDate(dto.Due);
            if (due == null && !string.IsNullOrWhiteSpace(dto.Due))
                return BadRequest(new { message = "due ต้องเป็นรูปแบบ yyyy-MM-dd" });
            ticket.Due = due;
        }

        if (dto.Type != null)
        {
            var type = dto.Type.Trim();
            if (type.Length is 0 or > 50) return BadRequest(new { message = "type ไม่ถูกต้อง" });
            if (!string.Equals(type, ticket.Type, StringComparison.Ordinal))
            {
                if (IsTicketStarted(ticket))
                    return Conflict(new
                    {
                        code = TicketTypeLockedCode,
                        message = "ช่างเริ่มงานตั๋วนี้แล้ว เปลี่ยนประเภทงานไม่ได้",
                    });
                if (IsInstallDay(ticket) || await RejectIfInstallMasterAsync(ticket) != null)
                    return Conflict(new
                    {
                        code = TicketTypeLockedCode,
                        message = "งานติดตั้งแบบหลายวัน เปลี่ยนประเภทงานไม่ได้",
                    });

                var projectNo = await _context.NisProjects
                    .Where(p => p.ProjectId == ticket.ProjectId)
                    .Select(p => p.ProjectNo)
                    .FirstOrDefaultAsync();
                // เลขงานผูกกับ prefix ของประเภท → ออกเลขใหม่ในชุดของประเภทใหม่ (เลขเดิมไม่ถูกนำกลับมาใช้)
                ticket.TicketCode = BuildTicketCode(type, projectNo, await NextTicketRunNoAsync(ticket.ProjectId, type, projectNo));
                ticket.Type = type;
            }
        }

        if (!string.IsNullOrWhiteSpace(dto.UpdatedBy))
            ticket.UpdatedBy = dto.UpdatedBy;
        ticket.UpdatedDate = DateTime.Now;

        await _context.SaveChangesAsync();

        await NotifyTicketChangedAsync(ticket, "updated", dto.UpdatedBy);
        await PushTicketManagedAsync(ticket, "updated", "📝 ผู้จัดการแก้ไขข้อมูลตั๋ว");

        return Ok(MapTicket(ticket));
    }

    // ── PUT api/nis/tickets/{id}/close ───────────────────────────────────────

    /// <summary>
    /// Service Manager ปิดตั๋วเอง (ยกเลิกงาน / สร้างซ้ำ ฯลฯ) → Status "Closed" พร้อมเหตุผล
    /// Pct คงเดิม และข้อมูลหน้างานที่ช่างทำไปแล้ว (check-in / รูป / รายงาน) ไม่ถูกแตะ
    /// ลบนัด Google Calendar · แจ้งช่าง · ปิดเคส helpdesk ต้นทาง (เหมือนการลากไป Closed)
    /// Matches frontend closeNisTicket.
    /// </summary>
    /// <response code="403">ไม่ใช่ role mng</response>
    /// <response code="409">TICKET_CLOSED / TICKET_WAITING_APPROVAL</response>
    [Authorize]
    [HttpPut("tickets/{id}/close")]
    public async Task<IActionResult> CloseTicketByManager(string id, [FromBody] NisTicketManagerCloseDto dto)
    {
        if (!IsNisManager()) return ManagerOnlyForbidden();

        var note = dto.Note?.Trim() ?? string.Empty;
        if (note.Length < ManageReasonMinLength)
            return BadRequest(new { message = $"note ต้องมีอย่างน้อย {ManageReasonMinLength} ตัวอักษร" });

        var ticket = await _context.NisTickets
            .Include(t => t.Files)
            .FirstOrDefaultAsync(t => t.TicketId == id);
        if (ticket == null)
            return NotFound(new { message = $"Ticket {id} not found" });
        if (!string.IsNullOrWhiteSpace(dto.CmpId) && ticket.CmpId != dto.CmpId)
            return Forbid();
        if (IsWaitingApproval(ticket))
            return WaitingApprovalConflict(ticket);
        if (IsTicketClosed(ticket))
            return Conflict(new { code = TicketClosedCode, message = "ตั๋วนี้ปิดงานแล้ว" });

        var reason = TrimOrNull(dto.Reason, 100);
        // ปิดใบหลักงานติดตั้งหลายวัน → ปิดใบรายวันที่ยังค้างไปพร้อมกัน
        var openDays = (await LoadInstallDaysAsync(ticket.TicketId)).Where(d => !IsTicketClosed(d)).ToList();
        foreach (var target in openDays.Prepend(ticket))
        {
            target.Status = "Closed";
            target.CloseReason = TrimOrNull(reason == null ? note : $"{reason} — {note}", 500);
            // ใบที่ไม่มีชื่อผู้ปิดจะแยกจากการปิดปกติไม่ได้ (IsCancelledInstallDay)
            target.ClosedBy = TrimOrNull(dto.ClosedBy, 100) ?? "manager";
            ApplyClosedDate(target);
            if (!string.IsNullOrWhiteSpace(dto.ClosedBy))
                target.UpdatedBy = dto.ClosedBy;
            target.UpdatedDate = DateTime.Now;
        }

        await _context.SaveChangesAsync();
        await RecalcInstallMasterAsync(ticket);

        foreach (var day in openDays)
        {
            await RemoveTicketCalendarEventAsync(day);
            await PushTicketManagedAsync(day, "closed_by_manager", "⛔ ผู้จัดการปิดตั๋วนี้แล้ว");
        }
        await RemoveTicketCalendarEventAsync(ticket);
        await NotifyTicketChangedAsync(ticket, "closed_by_manager", dto.ClosedBy, body: $"ผู้จัดการปิดตั๋วนี้แล้ว — {ticket.CloseReason}");
        await PushTicketManagedAsync(ticket, "closed_by_manager", "⛔ ผู้จัดการปิดตั๋วนี้แล้ว");
        await CloseSourceHelpdeskCaseAsync(ticket, dto.ClosedBy, null);

        return Ok(MapTicket(ticket));
    }

    // ── DELETE api/nis/tickets/{id} ──────────────────────────────────────────

    /// <summary>
    /// Service Manager ลบตั๋วที่ยังไม่มีช่างเริ่มงาน — soft delete (IsDeleted) แถวยังอยู่เพื่อกันเลขงานซ้ำ
    /// ตั๋วอื่นในโครงการไม่ถูกแตะ · โควตา Onsite Incident case คืนเอง (นับเฉพาะตั๋วที่ไม่ถูกลบ)
    /// Matches frontend deleteNisTicket.
    /// </summary>
    /// <response code="403">ไม่ใช่ role mng</response>
    /// <response code="409">TICKET_ALREADY_STARTED / TICKET_CLOSED / TICKET_WAITING_APPROVAL</response>
    [Authorize]
    [HttpDelete("tickets/{id}")]
    public async Task<IActionResult> DeleteTicket(string id, [FromBody] NisTicketDeleteDto dto)
    {
        if (!IsNisManager()) return ManagerOnlyForbidden();

        var reason = dto.Reason?.Trim() ?? string.Empty;
        if (reason.Length < ManageReasonMinLength)
            return BadRequest(new { message = $"reason ต้องมีอย่างน้อย {ManageReasonMinLength} ตัวอักษร" });

        var ticket = await _context.NisTickets.FirstOrDefaultAsync(t => t.TicketId == id);
        if (ticket == null)
            return NotFound(new { message = $"Ticket {id} not found" });
        if (!string.IsNullOrWhiteSpace(dto.CmpId) && ticket.CmpId != dto.CmpId)
            return Forbid();
        if (IsWaitingApproval(ticket))
            return WaitingApprovalConflict(ticket);
        if (IsTicketClosed(ticket))
            return Conflict(new { code = TicketClosedCode, message = "ตั๋วนี้ปิดงานแล้ว ลบไม่ได้ — เก็บไว้เป็นประวัติ" });
        if (IsTicketStarted(ticket))
            return Conflict(new
            {
                code = TicketAlreadyStartedCode,
                message = "ช่างเริ่มงานตั๋วนี้แล้ว ลบไม่ได้ — ใช้ \"ปิด Ticket\" แทน",
            });

        var finishedConflict = await RejectIfInstallMasterFinishedAsync(ticket);
        if (finishedConflict != null) return finishedConflict;

        // ลบใบหลักงานติดตั้งหลายวัน → ลบใบรายวันด้วย (ทุกใบต้องยังไม่เริ่มงาน)
        var installDays = await LoadInstallDaysAsync(ticket.TicketId);
        if (installDays.Any(d => IsTicketStarted(d) || (IsTicketClosed(d) && !IsCancelledInstallDay(d))))
            return Conflict(new
            {
                code = TicketAlreadyStartedCode,
                message = "มีใบรายวันที่เริ่มงานแล้ว ลบไม่ได้ — ใช้ \"ปิด Ticket\" แทน",
            });

        foreach (var target in installDays.Prepend(ticket))
        {
            target.IsDeleted = true;
            target.DeletedBy = TrimOrNull(dto.DeletedBy, 100);
            target.DeletedDate = BangkokNow();
            target.DeleteReason = TrimOrNull(reason, 500);
            target.UpdatedDate = DateTime.Now;
        }

        await _context.SaveChangesAsync();
        await RecalcInstallMasterAsync(ticket);

        foreach (var day in installDays)
        {
            await RemoveTicketCalendarEventAsync(day);
            await PushTicketManagedAsync(day, "deleted", "🗑️ ผู้จัดการลบตั๋วนี้แล้ว");
        }
        await RemoveTicketCalendarEventAsync(ticket);
        await NotifyTicketChangedAsync(ticket, "deleted", dto.DeletedBy);
        await PushTicketManagedAsync(ticket, "deleted", "🗑️ ผู้จัดการลบตั๋วนี้แล้ว");

        return Ok(new { message = "Ticket deleted", ticketId = ticket.TicketId });
    }

    // ── PUT api/nis/projects/{id} — ช่องของ wizard โหมดแก้ไข ──────────────────

    /// <summary>
    /// ใช้ค่าจาก wizard โหมดแก้ไขลงบน project (ยังไม่ SaveChanges) พร้อม guard กันกระทบตั๋วที่ทำไปแล้ว:
    ///   ลูกค้า / SO      → แก้ได้เมื่อยังไม่มีตั๋วเริ่มงานหรือปิดงาน
    ///   ประเภทโครงการ    → แก้ได้เมื่อยังไม่มีตั๋วเลย
    ///   โควตา Onsite     → ลดต่ำกว่าที่ใช้ไปแล้วไม่ได้
    ///   checklist        → เขียนทับเฉพาะตั๋วที่ยังไม่เริ่มงาน (ตั๋วที่เริ่ม/ปิด/รออนุมัติ คงเดิม)
    /// ไม่สร้างและไม่ลบตั๋ว
    /// </summary>
    /// <param name="project">โครงการ (tracked, Include Tickets แล้ว)</param>
    /// <param name="dto">ค่าจาก client — null = ไม่แก้ช่องนั้น</param>
    /// <param name="changedTickets">ตั๋วที่ checklist ถูกเขียนทับ (ผู้เรียกใช้แจ้ง realtime หลัง save)</param>
    /// <returns>null = ผ่าน · ไม่ null = response ข้อผิดพลาดที่ต้องคืนทันที</returns>
    private async Task<ActionResult?> ApplyProjectEditAsync(
        NisProject project,
        NisProjectUpdateDto dto,
        List<NisTicket> changedTickets)
    {
        if (!IsNisManager()) return ManagerOnlyForbidden();

        var tickets = project.Tickets.ToList();
        var hasWorkedTicket = tickets.Any(t => IsTicketStarted(t) || IsTicketClosed(t));

        ConflictObjectResult Locked(string field, string message) => Conflict(new
        {
            code = ProjectFieldLockedCode,
            field,
            message,
        });

        // ── ช่องที่ล็อกตามสถานะตั๋ว ──
        var customerChanged =
            (dto.CustomerCode != null && !string.Equals(dto.CustomerCode.Trim(), project.CustomerCode ?? string.Empty, StringComparison.Ordinal))
            || (dto.Customer != null && !string.Equals(dto.Customer.Trim(), project.Customer ?? string.Empty, StringComparison.Ordinal));
        var soChanged = dto.SoRef != null && !string.Equals(dto.SoRef.Trim(), project.SoRef ?? string.Empty, StringComparison.Ordinal);
        var typeChanged = dto.Type != null && !string.Equals(dto.Type.Trim(), project.Type ?? string.Empty, StringComparison.Ordinal);

        if (customerChanged && hasWorkedTicket)
            return Locked("customer", "มีตั๋วที่เริ่มงานหรือปิดงานแล้ว เปลี่ยนลูกค้าไม่ได้");
        if (soChanged && hasWorkedTicket)
            return Locked("soRef", "มีตั๋วที่เริ่มงานหรือปิดงานแล้ว เปลี่ยน Sales Order ไม่ได้");
        if (typeChanged && tickets.Count > 0)
            return Locked("type", "โครงการมีตั๋วแล้ว เปลี่ยนประเภทโครงการไม่ได้");

        // ── โควตา Onsite Incident case — ห้ามลดต่ำกว่าที่ใช้ไปแล้ว ──
        if (dto.ServiceConditions != null)
        {
            var onsiteUsed = tickets.Count(t => t.Type == OnsiteTicketType);
            var oldQuota = ComputeOnsiteQuota(ParseJson<NisServiceConditionsDto?>(project.ServiceConditionsJson, null), onsiteUsed);
            var newQuota = ComputeOnsiteQuota(dto.ServiceConditions, onsiteUsed);
            if (newQuota != null && newQuota.Quota < onsiteUsed && (oldQuota == null || newQuota.Quota < oldQuota.Quota))
                return Conflict(new
                {
                    code = OnsiteQuotaBelowUsedCode,
                    message = $"โควตา Onsite ใช้ไปแล้ว {onsiteUsed} ครั้ง ตั้งต่ำกว่านี้ไม่ได้",
                    used = onsiteUsed,
                    quota = newQuota.Quota,
                });
        }

        // ── validate ก่อนเขียน ──
        if (dto.Name != null)
        {
            var name = dto.Name.Trim();
            if (name.Length == 0) return BadRequest(new { message = "name is required" });
            if (name.Length > 500) return BadRequest(new { message = "name ยาวเกิน 500 ตัวอักษร" });
        }
        if (dto.StartDate != null && !string.IsNullOrWhiteSpace(dto.StartDate) && ParseDate(dto.StartDate) == null)
            return BadRequest(new { message = "startDate ต้องเป็นรูปแบบ yyyy-MM-dd" });
        if (dto.EndDate != null && !string.IsNullOrWhiteSpace(dto.EndDate) && ParseDate(dto.EndDate) == null)
            return BadRequest(new { message = "endDate ต้องเป็นรูปแบบ yyyy-MM-dd" });

        if (customerChanged)
        {
            var customerCode = (dto.CustomerCode ?? project.CustomerCode ?? string.Empty).Trim();
            // เหมือน CreateProject: ลูกค้าต้องมีใน master และเปิด flag QR
            var updatedCustomers = await _context.customers
                .Where(c => c.CmpId == project.CmpId && c.CustomerCode == customerCode)
                .ExecuteUpdateAsync(setters => setters.SetProperty(c => c.StateGenQRCode, 1));
            if (updatedCustomers == 0)
                return BadRequest(new { message = $"Customer '{dto.Customer ?? customerCode}' not found in master" });
        }

        // ── เขียนค่า ──
        if (dto.Name != null) project.Name = dto.Name.Trim();
        if (dto.Customer != null) project.Customer = dto.Customer.Trim();
        if (dto.CustomerCode != null) project.CustomerCode = dto.CustomerCode.Trim();
        if (dto.SoRef != null) project.SoRef = dto.SoRef.Trim();
        if (dto.Type != null) project.Type = dto.Type.Trim();
        if (dto.Priority != null && dto.Priority.Trim().Length > 0) project.Priority = dto.Priority.Trim();
        if (dto.StartDate != null) project.StartDate = ParseDate(dto.StartDate);
        if (dto.EndDate != null) project.EndDate = ParseDate(dto.EndDate);
        if (dto.Staff != null) project.Staff = dto.Staff.Trim();
        if (dto.Tags != null) project.TagsRaw = JoinTags(dto.Tags);
        if (dto.ServiceConditions != null) project.ServiceConditionsJson = SerializeJson(dto.ServiceConditions);
        if (dto.EquipmentIds != null)
            project.EquipmentIdsJson = dto.EquipmentIds.Count == 0 ? null : SerializeJson(dto.EquipmentIds);
        if (dto.Contact != null)
        {
            project.ContactName = dto.Contact.Name;
            project.ContactPhone = dto.Contact.Phone;
            project.ContactEmail = dto.Contact.Email;
        }
        if (dto.SalesPM != null)
        {
            project.SalesPMName = dto.SalesPM.Name;
            project.SalesPMNickname = dto.SalesPM.Nickname;
            project.SalesPMPhone = dto.SalesPM.Phone;
            project.SalesPMEmail = dto.SalesPM.Email;
            project.SalesPMRole = dto.SalesPM.Role;
        }
        if (dto.Engineer != null)
        {
            project.EngineerName = dto.Engineer.Name;
            project.EngineerNickname = dto.Engineer.Nickname;
            project.EngineerPhone = dto.Engineer.Phone;
        }

        // ── checklist ใหม่ → เฉพาะตั๋วที่ยังไม่เริ่มงาน ──
        if (dto.TicketChecklists != null)
        {
            foreach (var ticket in tickets)
            {
                if (IsTicketStarted(ticket) || IsTicketClosed(ticket) || IsWaitingApproval(ticket)) continue;
                // ใบรายวันงานติดตั้งใช้ checklist ของใบหลัก
                if (IsInstallDay(ticket)) continue;
                if (ticket.Type == null || !dto.TicketChecklists.TryGetValue(ticket.Type, out var items)) continue;

                var json = SerializeChecklist(items);
                if (string.Equals(json, ticket.ChecklistJson, StringComparison.Ordinal)) continue;

                ticket.ChecklistJson = json;
                ticket.UpdatedBy = dto.UpdatedBy ?? ticket.UpdatedBy;
                ticket.UpdatedDate = DateTime.Now;
                changedTickets.Add(ticket);
            }
        }

        return null;
    }
}
