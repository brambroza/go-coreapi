using goalongapi.Dtos.Nis;
using goalongapi.Helpers;
using goalongapi.Models.Nis;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace goalongapi.Controllers;

// ── เปลี่ยนทีมผู้รับผิดชอบตั๋ว ───────────────────────────────────────────────
// Assignee เก็บหลายคนใน string เดียว ("ก, ข") · กติกาอยู่ที่ Helpers/NisAssignRules.cs
// - งานกำลังทำ: เพิ่ม/ถอด/เปลี่ยนคน ไม่รีเซ็ตสถานะ, %, check-in/out (PUT tickets/{id}/assign ใน NisController.cs)
// - ช่างปฏิเสธงาน: ถอดเฉพาะตัวเอง คนอื่นในทีมอยู่ครบ (PUT tickets/{id}/reject ด้านล่าง)

public partial class NisController
{
    private const string TicketPendingCloseCode = "TICKET_PENDING_CLOSE";
    private const string NotTicketAssigneeCode = "NOT_TICKET_ASSIGNEE";

    /// ไม่เหลือผู้รับผิดชอบ → กลับไปรอมอบหมาย (ยังไม่ save)
    private static void ResetToUnassigned(NisTicket ticket)
    {
        ticket.Assignee = "-";
        ticket.Status = "Open";
        ticket.Pct = NIS_PCT_NOT_ACCEPTED;
        // การมอบหมายรอบเก่าจบแล้ว — ล้างผู้มอบหมายทิ้ง กันแจ้งเตือนไปหาคนที่ไม่ได้มอบหมายรอบใหม่
        ticket.AssignedBy = null;
        ResetCheckInIfNotStarted(ticket);
    }

    /// <summary>
    /// ทีมเปลี่ยนระหว่างงานกำลังทำ → push หาเฉพาะคนที่ถูกเพิ่มและคนที่ถูกถอด (คนเดิมแค่รีเฟรชจอผ่าน ticket_update)
    /// NotifyTicketAssignedAsync ใช้ไม่ได้เพราะส่งเฉพาะตั๋ว Scheduled ที่รอกดรับ · best-effort ไม่ throw
    /// </summary>
    /// <param name="ticket">ตั๋วหลัง save</param>
    /// <param name="added">FullName ของคนที่เพิ่มเข้ามา</param>
    /// <param name="removed">FullName ของคนที่ถูกถอด</param>
    private async Task NotifyTeamChangedAsync(NisTicket ticket, List<string> added, List<string> removed)
    {
        const string addedTitle = "👥 คุณถูกเพิ่มเข้าทีมงาน";
        const string removedTitle = "➖ คุณถูกถอดจากงานนี้";
        try
        {
            var cmpId = ticket.CmpId ?? string.Empty;
            var body = $"{ticket.TicketCode ?? ticket.TicketId} · {ticket.Title}";
            // dedupe ระดับนาที — ถอดแล้วเพิ่มกลับภายในวันเดียวยังต้องแจ้งอีกรอบ
            var stamp = BangkokNow().ToString("yyyyMMddHHmm", System.Globalization.CultureInfo.InvariantCulture);

            foreach (var name in added)
            {
                await _push.SendToStaffAsync(
                    cmpId,
                    name,
                    eventKey: $"team-add:{ticket.TicketId}:{name}:{stamp}",
                    title: addedTitle,
                    body: body,
                    ticketId: ticket.TicketId,
                    data: new Dictionary<string, string> { ["type"] = "assign" });
            }
            foreach (var name in removed)
            {
                await _push.SendToStaffAsync(
                    cmpId,
                    name,
                    eventKey: $"team-remove:{ticket.TicketId}:{name}:{stamp}",
                    title: removedTitle,
                    body: body,
                    ticketId: ticket.TicketId,
                    data: new Dictionary<string, string> { ["type"] = "unassign" });
            }

            if (added.Count == 0) return;
            // socket type "assign" → แอปของคนใหม่ join ห้องแชทของตั๋ว (คนที่ถูกถอดได้ ticket_update อยู่แล้ว)
            var usernames = await _context.Accounts
                .Where(a => a.CmpId == cmpId && a.FullName != null && added.Contains(a.FullName))
                .Select(a => a.Username)
                .ToListAsync();
            if (usernames.Count > 0)
            {
                await _nisRealtimeNotify.NotifyAsync(
                    cmpId,
                    users: usernames,
                    type: "assign",
                    ticketId: ticket.TicketId,
                    title: addedTitle,
                    body: body);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "NIS team change notify ไม่สำเร็จ (ticket {TicketId})", ticket.TicketId);
        }
    }

    // ── PUT api/nis/tickets/{id}/reject ──────────────────────────────────────

    /// <summary>
    /// ช่างปฏิเสธงานที่ยังไม่มีใครกดรับ — ถอดเฉพาะชื่อผู้ปฏิเสธ คนอื่นในทีมยังรอรับงานตามเดิม
    /// ปฏิเสธเป็นคนสุดท้าย = ตั๋วกลับไปรอมอบหมาย (Open) · Matches frontend rejectNisTicket (Staff Portal)
    /// </summary>
    /// <response code="409">
    /// TICKET_ALREADY_STARTED / TICKET_CLOSED / NOT_TICKET_ASSIGNEE / TICKET_WAITING_APPROVAL
    /// </response>
    [HttpPut("tickets/{id}/reject")]
    public async Task<IActionResult> RejectTicketAssignment(string id, [FromBody] NisTicketRejectDto dto)
    {
        var rejectedBy = dto.RejectedBy?.Trim();
        if (string.IsNullOrEmpty(rejectedBy))
            return BadRequest(new { message = "rejectedBy is required" });

        var ticket = await _context.NisTickets.FindAsync(id);
        if (ticket == null)
            return NotFound(new { message = $"Ticket {id} not found" });
        if (!string.IsNullOrWhiteSpace(dto.CmpId) && ticket.CmpId != dto.CmpId)
            return Forbid();
        if (IsWaitingApproval(ticket))
            return WaitingApprovalConflict(ticket);

        var installConflict = await RejectIfInstallMasterAsync(ticket) ?? await RejectIfInstallMasterFinishedAsync(ticket);
        if (installConflict != null) return installConflict;

        if (IsTicketClosed(ticket))
            return Conflict(new { code = TicketClosedCode, message = "ตั๋วนี้ปิดงานแล้ว" });
        if (NisAssignRules.KeepsProgress(ticket.Status, ticket.Assignee))
            return Conflict(new
            {
                code = TicketAlreadyStartedCode,
                message = "งานนี้มีคนในทีมรับแล้ว ปฏิเสธไม่ได้ — แจ้งผู้จัดการให้ถอดชื่อแทน",
            });

        // client ส่ง Username มา แต่ตั๋วเก็บ FullName — เทียบทั้งสองค่า
        var fullName = await _context.Accounts
            .Where(a => a.CmpId == ticket.CmpId && (a.Username == rejectedBy || a.FullName == rejectedBy))
            .Select(a => a.FullName)
            .FirstOrDefaultAsync();
        var team = NisAssignRules.Split(ticket.Assignee);
        var remaining = team
            .Where(name => !string.Equals(name, rejectedBy, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(name, fullName?.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (remaining.Count == team.Count)
            return Conflict(new { code = NotTicketAssigneeCode, message = "คุณไม่ได้เป็นผู้รับผิดชอบตั๋วนี้แล้ว" });

        var previousAssignee = ticket.Assignee;
        if (remaining.Count == 0) ResetToUnassigned(ticket);
        else ticket.Assignee = NisAssignRules.Join(remaining);

        ticket.UpdatedBy = TrimOrNull(rejectedBy, 100);
        ticket.UpdatedDate = DateTime.Now;

        await _context.SaveChangesAsync();
        await RecalcInstallMasterAsync(ticket);
        await NotifyTicketChangedAsync(
            ticket,
            "assign",
            rejectedBy,
            body: $"{fullName ?? rejectedBy} ปฏิเสธงานนี้",
            extraAssignee: previousAssignee);

        return Ok(new { message = "Assignment rejected", assignee = ticket.Assignee, status = ticket.Status });
    }
}
