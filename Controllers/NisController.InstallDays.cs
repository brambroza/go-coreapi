using System.Globalization;
using System.Text.Json;
using goalongapi.Dtos.Nis;
using goalongapi.Models.Nis;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace goalongapi.Controllers;

/// <summary>
/// NIS — งานติดตั้งหลายวัน: ใบหลัก (Install) 1 ใบ + ใบรายวัน N ใบ (NisTicket.ParentTicketId / DaySeq)
///
/// กติกา (backend เป็นผู้ตัดสิน):
///   ใบรายวัน → มอบหมาย / รับงาน / เช็คอิน / เช็คเอาท์ เหมือนตั๋วปกติ แล้วจบด้วย daily-close
///              (ไม่มีเลข SR · ไม่มีลายเซ็น · ไม่ส่งอีเมลลูกค้า · ไม่ต้องรอ SM อนุมัติ)
///   ใบหลัก  → ไม่มอบหมาย / ไม่รับงาน / ไม่เช็คอินเอง (ข้อยกเว้นของกฎ "ต้องเช็คอินก่อนเสมอ" — เวลามาจากใบรายวัน)
///              ปิดได้ทาง request-close เมื่อใบรายวันปิดครบทุกใบ → SR เลขเดียว + PDF ฉบับรวม
///   checklist → เก็บชุดเดียวที่ใบหลัก ทุกวันเห็นและติ๊กชุดเดียวกัน (ติ๊กแล้วไม่ถอย · จำว่าเสร็จวันไหน)
///   ใบที่ SM ปิดเองโดยไม่มีใครเช็คอิน = วันที่ยกเลิก ไม่นับในความคืบหน้าและไม่ขึ้นในรายงานรวม
/// </summary>
public partial class NisController
{
    private const string InstallTicketType = "Install";
    private const string InstallMasterCode = "INSTALL_MASTER";
    private const string InstallDaysOpenCode = "INSTALL_DAYS_OPEN";
    private const string InstallDayUseDailyCloseCode = "INSTALL_DAY_USE_DAILY_CLOSE";
    private const string InstallMasterFinishedCode = "INSTALL_MASTER_FINISHED";

    /// จำนวนวันติดตั้งสูงสุดต่อใบหลัก — ตรงกับ NIS_INSTALL_MAX_DAYS ฝั่ง CRM
    private const int InstallMaxDays = 30;

    /// สถานะของ NisOnsiteReport ที่เป็นบันทึกงานประจำวัน — ไม่โผล่ในรายการ Service Report (กรองเฉพาะ submitted)
    private const string DailyReportStatus = "daily";

    /// ใบรายวันของงานติดตั้ง
    private static bool IsInstallDay(NisTicket t) => !string.IsNullOrEmpty(t.ParentTicketId);

    /// วันที่ SM ยกเลิก — ปิดโดยผู้จัดการทั้งที่ยังไม่มีใครเช็คอิน
    private static bool IsCancelledInstallDay(NisTicket t) =>
        IsTicketClosed(t) && !string.IsNullOrEmpty(t.ClosedBy) && t.CheckInTime == null;

    /// รหัสใบรายวัน = รหัสใบหลัก + "-D01"
    private static string BuildInstallDayCode(string? masterCode, int daySeq) => $"{masterCode}-D{daySeq:D2}";

    /// <summary>ใบรายวันทั้งหมดของใบหลัก (tracked) เรียงตามวัน — ว่าง = ไม่ใช่ใบหลัก</summary>
    private async Task<List<NisTicket>> LoadInstallDaysAsync(string masterTicketId) =>
        await _context.NisTickets
            .Where(t => t.ParentTicketId == masterTicketId)
            .OrderBy(t => t.DaySeq)
            .ToListAsync();

    /// <summary>409 เมื่อสั่งงานที่ทำได้เฉพาะใบรายวันกับใบหลัก — null = ไม่ใช่ใบหลัก ทำต่อได้</summary>
    private async Task<ObjectResult?> RejectIfInstallMasterAsync(NisTicket ticket)
    {
        if (IsInstallDay(ticket) || ticket.Type != InstallTicketType) return null;
        if (!await _context.NisTickets.AnyAsync(t => t.ParentTicketId == ticket.TicketId)) return null;
        return Conflict(new
        {
            code = InstallMasterCode,
            message = "ตั๋วนี้เป็นใบหลักของงานติดตั้งหลายวัน — ทำรายการที่ใบรายวันแทน",
        });
    }

    /// <summary>
    /// 409 เมื่อใบหลักของใบรายวันนี้ส่งขออนุมัติ/ปิดไปแล้ว — กันเปิดวันกลับมาทำหลังสรุปแล้ว · null = ทำต่อได้
    /// </summary>
    private async Task<ObjectResult?> RejectIfInstallMasterFinishedAsync(NisTicket ticket)
    {
        if (!IsInstallDay(ticket)) return null;
        var finished = await _context.NisTickets.AnyAsync(t =>
            t.TicketId == ticket.ParentTicketId
            && (t.Status == "Waiting Close Approval" || t.Status == "Closed" || t.Status == "Done"));
        return finished
            ? Conflict(new { code = InstallMasterFinishedCode, message = "งานติดตั้งนี้สรุปปิดงานแล้ว แก้ใบรายวันไม่ได้" })
            : null;
    }

    /// <summary>
    /// gate ของการออก SR / ขออนุมัติปิด / ปิดงาน:
    ///   ใบรายวัน → ห้าม (ต้องใช้ daily-close) · ใบหลัก → ใบรายวันต้องปิดครบ และมีวันที่ทำงานจริงอย่างน้อย 1 วัน
    /// </summary>
    /// <returns>null = ผ่าน</returns>
    private async Task<ObjectResult?> ValidateInstallCloseAsync(NisTicket ticket)
    {
        if (IsInstallDay(ticket))
            return Conflict(new
            {
                code = InstallDayUseDailyCloseCode,
                message = "ใบรายวันใช้ \"ปิดงานประจำวัน\" — กรุณาอัปเดตแอปเป็นเวอร์ชันล่าสุด",
            });
        if (ticket.Type != InstallTicketType) return null;

        var days = await LoadInstallDaysAsync(ticket.TicketId);
        if (days.Count == 0) return null;

        var open = days.Where(d => !IsTicketClosed(d)).Select(d => d.TicketCode ?? d.TicketId).ToList();
        if (open.Count > 0)
            return Conflict(new
            {
                code = InstallDaysOpenCode,
                message = $"ยังมีใบรายวันที่ไม่ได้ปิด: {string.Join(", ", open)}",
                openDays = open,
            });
        if (days.All(IsCancelledInstallDay))
            return Conflict(new { code = InstallDaysOpenCode, message = "ไม่มีวันที่ปฏิบัติงานจริง สรุปปิดงานไม่ได้", openDays = open });
        return null;
    }

    /// <summary>
    /// สร้างใบรายวันใต้ใบหลัก (ยังไม่ Add เข้า context) — วันเดียวกันทั้ง StartDate / EndDate / Due
    /// </summary>
    /// <param name="master">ใบหลัก (มี TicketCode แล้ว)</param>
    /// <param name="daySeq">ลำดับวัน</param>
    /// <param name="date">วันปฏิบัติงาน</param>
    /// <param name="title">ชื่อใบ — ว่าง = "{ชื่อใบหลัก} (วันที่ n)"</param>
    /// <param name="createdBy">ผู้สร้าง</param>
    private static NisTicket BuildInstallDayTicket(NisTicket master, int daySeq, DateTime date, string? title, string? createdBy)
    {
        var now = BangkokNow();
        return new NisTicket
        {
            TicketId = Guid.NewGuid().ToString(),
            TicketCode = BuildInstallDayCode(master.TicketCode, daySeq),
            ProjectId = master.ProjectId,
            ParentTicketId = master.TicketId,
            DaySeq = daySeq,
            Title = TrimOrNull(title, 500) ?? TrimOrNull($"{master.Title} (วันที่ {daySeq})", 500)!,
            Status = "Open",
            Assignee = "-",
            StartDate = date,
            EndDate = date,
            Due = date,
            Pct = NIS_PCT_NOT_ACCEPTED,
            Type = InstallTicketType,
            Priority = master.Priority,
            TagsRaw = master.TagsRaw,
            CmpId = master.CmpId,
            CreatedBy = createdBy ?? string.Empty,
            CreatedDate = now,
            UpdatedDate = now,
        };
    }

    /// <summary>
    /// ตรวจรายการวันติดตั้งที่ client ส่งมาตอนสร้างตั๋ว — วันต้องอ่านได้ ไม่เกิน InstallMaxDays และใช้กับ type Install เท่านั้น
    /// 0-1 วัน = ตั๋วปกติใบเดียว (ไม่แตกใบรายวัน)
    /// </summary>
    /// <returns>ข้อความ error · null = ผ่าน</returns>
    private static string? ValidateInstallDays(NisTicketCreateDto dto)
    {
        if (dto.InstallDays is not { Count: > 1 } days) return null;
        if (dto.Type != InstallTicketType) return "installDays ใช้ได้เฉพาะตั๋วประเภท Install";
        if (days.Count > InstallMaxDays) return $"จำนวนวันติดตั้งต้องไม่เกิน {InstallMaxDays} วัน";
        return days.Any(d => ParseDate(d.Date) == null) ? "วันที่ของใบรายวันต้องเป็นรูปแบบ yyyy-MM-dd" : null;
    }

    /// <summary>แตกใบรายวันจาก dto.InstallDays (ผ่าน ValidateInstallDays แล้ว) · ใบหลักกำหนดส่ง = วันสุดท้าย</summary>
    private static List<NisTicket> BuildInstallDayTickets(NisTicket master, NisTicketCreateDto dto, string? createdBy)
    {
        if (dto.InstallDays is not { Count: > 1 } input) return [];
        var days = input
            .Select((d, i) => BuildInstallDayTicket(master, i + 1, ParseDate(d.Date)!.Value, d.Title, createdBy))
            .ToList();
        ApplyInstallMasterSchedule(master, days);
        // ใบหลักไม่มีผู้รับผิดชอบของตัวเอง — ตามใบรายวัน (RecalcInstallMasterAsync)
        master.Assignee = "-";
        master.Status = "Open";
        master.Pct = NIS_PCT_NOT_ACCEPTED;
        return days;
    }

    /// ช่วงวันของใบหลัก = วันแรก..วันสุดท้ายของใบรายวันที่ไม่ได้ยกเลิก
    private static void ApplyInstallMasterSchedule(NisTicket master, IEnumerable<NisTicket> days)
    {
        var active = days.Where(d => !IsCancelledInstallDay(d)).ToList();
        if (active.Count == 0) return;
        master.StartDate = active.Min(d => d.StartDate ?? d.Due);
        master.EndDate = active.Max(d => d.EndDate ?? d.Due);
        master.Due = master.EndDate;
    }

    /// <summary>
    /// คำนวณใบหลักใหม่จากใบรายวันแล้ว save — เรียกหลัง save ใบรายวันทุกครั้งที่สถานะ/วัน/ผู้รับผิดชอบเปลี่ยน
    ///   Pct = วันที่ปิดแล้ว ÷ วันทั้งหมด (ไม่นับวันยกเลิก) สูงสุด 90 · Status = In Progress เมื่อมีวันที่เริ่มแล้ว
    ///   Assignee = ช่างของวันล่าสุดที่มอบหมายแล้ว (ผู้สรุปงาน + ผู้รับแจ้งเตือนเมื่อ SM ตีกลับ)
    /// ใบหลักที่ขออนุมัติ/ปิดแล้วไม่แตะ · ตั๋วที่ไม่ใช่ใบรายวัน = no-op
    /// </summary>
    private async Task RecalcInstallMasterAsync(NisTicket day)
    {
        if (!IsInstallDay(day)) return;
        var master = await _context.NisTickets.FirstOrDefaultAsync(t => t.TicketId == day.ParentTicketId);
        if (master == null || IsTicketClosed(master) || master.Status == "Waiting Close Approval") return;

        var days = (await LoadInstallDaysAsync(master.TicketId)).Where(d => !IsCancelledInstallDay(d)).ToList();
        ApplyInstallMasterSchedule(master, days);

        var closed = days.Count(IsTicketClosed);
        master.Pct = days.Count == 0 ? NIS_PCT_NOT_ACCEPTED : NIS_PCT_CHECKED_OUT * closed / days.Count;

        var started = days.Any(d => IsTicketStarted(d) || IsTicketClosed(d));
        master.Status = started ? "In Progress" : "Open";
        var lastAssigned = days.LastOrDefault(d => IsAssigned(d.Assignee));
        master.Assignee = started && lastAssigned != null ? lastAssigned.Assignee : "-";
        master.AssignedBy = started ? lastAssigned?.AssignedBy : null;
        master.UpdatedDate = DateTime.Now;

        await _context.SaveChangesAsync();
    }

    /// <summary>
    /// ตั๋วเจ้าของ checklist — ใบรายวันใช้ชุดของใบหลัก · ตั๋วอื่นใช้ของตัวเอง
    /// </summary>
    private async Task<NisTicket> ResolveChecklistOwnerAsync(NisTicket ticket)
    {
        if (!IsInstallDay(ticket)) return ticket;
        return await _context.NisTickets.FirstOrDefaultAsync(t => t.TicketId == ticket.ParentTicketId) ?? ticket;
    }

    /// <summary>
    /// map ตั๋วทั้งโครงการ + เติมข้อมูลงานติดตั้งหลายวัน (จำนวนวันของใบหลัก / checklist กลางของใบรายวัน)
    /// </summary>
    private static List<NisTicketResponseDto> MapTickets(IEnumerable<NisTicket> tickets)
    {
        var all = tickets.ToList();
        var byId = all.ToDictionary(t => t.TicketId);
        var daysByMaster = all.Where(IsInstallDay).ToLookup(t => t.ParentTicketId!);

        return all.Select(t =>
        {
            var dto = MapTicket(t);
            if (IsInstallDay(t))
            {
                if (byId.TryGetValue(t.ParentTicketId!, out var master))
                    dto.Checklist = ParseChecklist(master.ChecklistJson);
            }
            else
            {
                var days = daysByMaster[t.TicketId].Where(d => !IsCancelledInstallDay(d)).ToList();
                if (daysByMaster.Contains(t.TicketId))
                {
                    dto.DayCount = days.Count;
                    dto.DaysClosed = days.Count(IsTicketClosed);
                }
            }
            return dto;
        }).ToList();
    }

    // ── POST api/nis/tickets/{id}/days ───────────────────────────────────────

    /// <summary>
    /// Service Manager เพิ่มวันให้งานติดตั้ง (งานช้ากว่าแผน) — เลขวันต่อจากวันล่าสุดรวมใบที่ลบแล้ว
    /// ตั๋ว Install ใบเดียวที่ยังไม่เริ่มงาน: ส่งตั้งแต่ 2 วันขึ้นไปเพื่อแตกเป็นใบหลัก + ใบรายวัน
    /// Matches frontend addNisInstallDays.
    /// </summary>
    /// <response code="403">ไม่ใช่ role mng</response>
    /// <response code="409">INSTALL_MASTER_FINISHED / TICKET_ALREADY_STARTED</response>
    [Authorize]
    [HttpPost("tickets/{id}/days")]
    public async Task<IActionResult> AddInstallDays(string id, [FromBody] NisInstallDaysAddDto dto)
    {
        if (!IsNisManager()) return ManagerOnlyForbidden();

        var master = await ResolveNisOnsiteTicketAsync(id);
        if (master == null)
            return NotFound(new { message = $"Ticket {id} not found" });
        if (!string.IsNullOrWhiteSpace(dto.CmpId) && master.CmpId != dto.CmpId)
            return Forbid();
        if (master.Type != InstallTicketType || IsInstallDay(master))
            return BadRequest(new { message = "เพิ่มวันได้เฉพาะใบหลักของงานติดตั้ง" });
        if (IsTicketClosed(master) || master.Status == "Waiting Close Approval")
            return Conflict(new { code = InstallMasterFinishedCode, message = "งานติดตั้งนี้สรุปปิดงานแล้ว เพิ่มวันไม่ได้" });

        var input = dto.Days ?? new();
        if (input.Count == 0 || input.Any(d => ParseDate(d.Date) == null))
            return BadRequest(new { message = "days ต้องมีอย่างน้อย 1 วัน รูปแบบ yyyy-MM-dd" });

        var existing = await _context.NisTickets
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(t => t.ParentTicketId == master.TicketId)
            .Select(t => new { t.DaySeq, t.IsDeleted })
            .ToListAsync();
        var activeCount = existing.Count(d => !d.IsDeleted);

        if (activeCount == 0)
        {
            if (IsTicketStarted(master))
                return Conflict(new { code = TicketAlreadyStartedCode, message = "ช่างเริ่มงานตั๋วนี้แล้ว แตกเป็นรายวันไม่ได้" });
            if (input.Count < 2)
                return BadRequest(new { message = "แตกงานเป็นรายวันต้องมีอย่างน้อย 2 วัน" });
        }
        if (activeCount + input.Count > InstallMaxDays)
            return BadRequest(new { message = $"จำนวนวันติดตั้งต้องไม่เกิน {InstallMaxDays} วัน" });

        var nextSeq = existing.Max(d => d.DaySeq) ?? 0;
        var created = input
            .Select((d, i) => BuildInstallDayTicket(master, nextSeq + i + 1, ParseDate(d.Date)!.Value, d.Title, dto.CreatedBy))
            .ToList();

        _context.NisTickets.AddRange(created);
        if (activeCount == 0)
        {
            // ใบเดียวที่มอบหมายไว้แล้วกลายเป็นใบหลัก → นัดปฏิทินของใบเดิมไม่ใช้แล้ว (แต่ละวันมีนัดของตัวเอง)
            await RemoveTicketCalendarEventAsync(master);
        }
        await _context.SaveChangesAsync();
        await RecalcInstallMasterAsync(created[0]);
        await NotifyTicketChangedAsync(master, "install_days_added", dto.CreatedBy);

        return Ok(created.Select(MapTicket).ToList());
    }

    /// <summary>ตั๋วมีช่างรับผิดชอบแล้ว ("-" = ยังไม่มอบหมาย)</summary>
    private static bool IsAssigned(string? assignee) => !string.IsNullOrWhiteSpace(assignee) && assignee != "-";

    // ── POST api/nis/onsite/{id}/daily-close ─────────────────────────────────

    /// <summary>
    /// ช่างปิดงานประจำวันของใบรายวัน — เก็บบันทึกงาน (NisOnsiteReport Status = daily ไม่มีเลข SR) แล้วปิดใบ
    /// ไม่ส่งอีเมลลูกค้า ไม่ต้องมีลายเซ็น ไม่ต้องรออนุมัติ · ต้องเช็คอินและเช็คเอาท์แล้ว
    /// เวลาและพิกัดใช้ค่าบนตั๋ว (server) · checklist ที่ติ๊กเพิ่มวันนี้รวมเข้าชุดกลางที่ใบหลัก
    /// กดซ้ำหลังปิดแล้ว = 200 (idempotent)
    /// </summary>
    [HttpPost("onsite/{id}/daily-close")]
    public async Task<IActionResult> CloseInstallDay(string id, [FromBody] NisOnsiteReportBaseDto dto)
    {
        var localPhotoField = FindLocalPhotoField(dto);
        if (localPhotoField != null)
            return BadRequest(new { message = "รูปยังอัปโหลดไม่สำเร็จ", field = localPhotoField });

        var day = await ResolveNisOnsiteTicketAsync(id);
        if (day == null)
            return NotFound(new { message = $"Ticket {id} not found" });
        if (!string.IsNullOrWhiteSpace(dto.CmpId) && !string.IsNullOrWhiteSpace(day.CmpId) && dto.CmpId != day.CmpId)
            return NotFound(new { message = $"Ticket {id} not found" });
        if (!IsInstallDay(day))
            return BadRequest(new { message = "ตั๋วนี้ไม่ใช่ใบรายวันของงานติดตั้ง" });
        if (IsTicketClosed(day))
            return Ok(new { message = "Day already closed", ticketId = day.TicketId, status = day.Status });
        if (day.CheckInTime == null || day.CheckOutTime == null)
            return Conflict(new { message = "ต้อง Check-in และ Check-out ก่อนปิดงานประจำวัน" });
        if (string.IsNullOrWhiteSpace(dto.WorkDetail))
            return BadRequest(new { message = "กรุณากรอกบันทึกงานของวันนี้" });

        var report = BuildNisOnsiteReport(day, dto, day.CmpId, DailyReportStatus);
        report.SrNumber = null;
        report.SignatureImageBase64 = null;
        // ชื่อนี้ขึ้นในเอกสารลูกค้า — ใช้ชื่อช่างที่มอบหมายก่อน (dto.User เป็น username)
        report.Engineer = IsAssigned(day.Assignee) ? day.Assignee : TrimOrNull(dto.User, 200);
        report.CheckInTime = FormatDateTime(day.CheckInTime);
        report.CheckOutTime = FormatDateTime(day.CheckOutTime);
        report.CheckInLatitude = (decimal?)day.CheckInLat;
        report.CheckInLongitude = (decimal?)day.CheckInLng;
        report.CheckOutLatitude = (decimal?)day.CheckOutLat;
        report.CheckOutLongitude = (decimal?)day.CheckOutLng;
        _context.NisOnsiteReports.Add(report);

        var owner = await ResolveChecklistOwnerAsync(day);
        if (owner.TicketId != day.TicketId)
            owner.ChecklistJson = MergeInstallChecklist(owner.ChecklistJson, dto.Checklist, day.DaySeq ?? 0);

        day.Status = "Closed";
        day.Pct = NIS_PCT_CLOSED;
        ApplyClosedDate(day);
        day.UpdatedBy = TrimOrNull(dto.User, 100) ?? day.UpdatedBy;
        day.UpdatedDate = DateTime.Now;

        await _context.SaveChangesAsync();
        await RecalcInstallMasterAsync(day);
        await NotifyTicketChangedAsync(day, "day_closed", dto.User);

        return Ok(new { message = "Day closed", ticketId = day.TicketId, status = day.Status });
    }

    /// <summary>
    /// รวม checklist ที่ติ๊กวันนี้เข้าชุดกลาง — จับคู่ด้วย id แล้วค่อยข้อความ · ข้อที่เสร็จแล้วไม่ถอย
    /// ข้อที่ช่างเพิ่มเองหน้างาน (ไม่มีในชุดกลาง) ต่อท้ายให้วันถัดไปเห็นด้วย
    /// </summary>
    private static string? MergeInstallChecklist(string? masterJson, List<NisOnsiteChecklistItemDto>? today, int daySeq)
    {
        var items = ParseChecklist(masterJson);
        foreach (var input in today ?? new())
        {
            var label = input.Label?.Trim() ?? string.Empty;
            if (label.Length == 0) continue;

            var match = items.FirstOrDefault(c => !string.IsNullOrEmpty(input.Id) && c.Id == input.Id)
                ?? items.FirstOrDefault(c => string.Equals(c.Text.Trim(), label, StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                match = new NisChecklistItemDto { Id = Guid.NewGuid().ToString(), Text = label };
                items.Add(match);
            }
            if (input.Checked && !match.Done)
            {
                match.Done = true;
                match.DoneDay = daySeq;
            }
        }
        return items.Count == 0 ? null : JsonSerializer.Serialize(items);
    }

    // ── GET api/nis/onsite/tickets/{id}/install-summary ──────────────────────

    /// <summary>
    /// รวมข้อมูลทุกวันของงานติดตั้งสำหรับฟอร์มสรุปปิดงานและ PDF ฉบับรวม · {id} = ใบหลักหรือใบรายวันใบใดก็ได้
    /// ไม่รวมวันที่ SM ยกเลิก · ready = ใบรายวันปิดครบ สรุปได้แล้ว
    /// </summary>
    [HttpGet("onsite/tickets/{id}/install-summary")]
    public async Task<ActionResult<NisInstallSummaryDto>> GetInstallSummary(string id, [FromQuery] string? cmpid)
    {
        if (string.IsNullOrWhiteSpace(cmpid))
            return BadRequest(new { message = "cmpid is required" });

        var ticket = await ResolveNisOnsiteTicketAsync(id);
        if (ticket == null || ticket.CmpId != cmpid)
            return NotFound(new { message = $"Ticket {id} not found" });

        var master = await ResolveChecklistOwnerAsync(ticket);
        var allDays = await LoadInstallDaysAsync(master.TicketId);
        if (allDays.Count == 0)
            return NotFound(new { message = "ตั๋วนี้ไม่ใช่งานติดตั้งหลายวัน" });

        var days = allDays.Where(d => !IsCancelledInstallDay(d)).ToList();
        var dayIds = days.Select(d => d.TicketId).ToList();
        var reports = (await _context.NisOnsiteReports
                .AsNoTracking()
                .Where(r => dayIds.Contains(r.NisTicketId) && r.Status == DailyReportStatus)
                .ToListAsync())
            .GroupBy(r => r.NisTicketId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.CreatedDate).First());

        return Ok(new NisInstallSummaryDto
        {
            TicketId = master.TicketId,
            TicketCode = master.TicketCode,
            Title = master.Title,
            Status = master.Status,
            Ready = days.Count > 0 && days.All(IsTicketClosed),
            Checklist = ParseChecklist(master.ChecklistJson),
            Days = days.Select(d =>
            {
                reports.TryGetValue(d.TicketId, out var r);
                var damaged = ParseJson<NisOnsiteDamagedProductDto?>(r?.DamagedProductJson, null);
                return new NisInstallDaySummaryDto
                {
                    TicketId = d.TicketId,
                    TicketCode = d.TicketCode,
                    DaySeq = d.DaySeq ?? 0,
                    Title = d.Title,
                    Date = FormatDate(d.CheckInTime ?? d.StartDate ?? d.Due),
                    Status = d.Status,
                    Engineer = !IsAssigned(d.Assignee) && !string.IsNullOrWhiteSpace(r?.Engineer) ? r!.Engineer! : d.Assignee,
                    CheckInTime = FormatDateTime(d.CheckInTime),
                    CheckOutTime = FormatDateTime(d.CheckOutTime),
                    WorkMinutes = d.CheckInTime.HasValue && d.CheckOutTime.HasValue
                        ? Math.Max(0, (int)(d.CheckOutTime.Value - d.CheckInTime.Value).TotalMinutes)
                        : null,
                    WorkDetail = r?.WorkDetail,
                    IssueDetail = r?.IssueDetail,
                    Photos = ParseJson<List<string>?>(r?.PhotosJson, null) ?? new(),
                    IssuePhotos = ParseJson<List<string>?>(r?.IssuePhotosJson, null) ?? new(),
                    SupportCases = ParseJson<List<NisOnsiteSupportCaseDto>?>(r?.SupportCasesJson, null) ?? new(),
                    DamageReports = damaged?.Reports ?? new(),
                };
            }).ToList(),
        });
    }
}
