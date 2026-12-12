using goalongapi.Models.Nis;
using Microsoft.EntityFrameworkCore;

namespace goalongapi.Controllers;

// ── แจ้งเตือน "งานใหม่" ไปแอปช่าง/SM (Expo push = ถึงแม้ปิดแอป · socket = แอปที่เปิดค้าง) ──────────
// รวมไว้ที่เดียวให้ทุกเส้นทางที่ทำให้ตั๋ว "ถูกมอบหมาย" หรือ "เกิดใหม่" แจ้งเหมือนกัน:
//   PUT tickets/{id}/assign · POST projects/{id}/tickets · POST projects · POST pending-requests/{id}/approve
// เดิมมีแค่ PUT assign + อนุมัติคำขอ helpdesk ที่ยิง push → ตั๋วที่สร้างพร้อมมอบหมายจาก CRM เงียบ
// และ Assignee หลายคน ("ก, ข") ถูกส่งเป็นชื่อเดียวจึงไม่ตรง token ของใครเลย
// แยกไฟล์ (partial) เพื่อไม่ให้ NisController.cs โตเพิ่ม

public partial class NisController
{
    private const string ASSIGN_PUSH_TITLE = "🔔 งานใหม่รอตอบรับ";
    private const string NEW_TICKET_PUSH_TITLE = "🆕 เคสใหม่รอมอบหมาย";
    private const string NEW_REQUEST_PUSH_TITLE = "📥 คำขอเปิดตั๋วใหม่รออนุมัติ";

    /// <summary>
    /// แยก NisTicket.Assignee เป็นรายชื่อช่าง — CRM เก็บหลายคนเป็น string เดียวคั่นด้วย ", "
    /// (กติกาเดียวกับ splitStaff ฝั่ง RN) · ตัด "-" (ยังไม่มอบหมาย) และชื่อซ้ำออก
    /// </summary>
    /// <param name="assignee">ค่า Assignee ดิบจากตั๋ว</param>
    /// <returns>รายชื่อ FullName ที่ไม่ว่างและไม่ซ้ำ</returns>
    private static List<string> SplitAssignees(string? assignee) =>
        (assignee ?? string.Empty)
            .Split(',')
            .Select(name => name.Trim())
            .Where(name => name.Length > 0 && name != "-")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// แจ้งช่างทุกคนที่ถูกมอบหมายว่ามีงานใหม่รอตอบรับ — Expo push + socket.io nis:notify type "assign"
    /// เฉพาะตั๋วสถานะ "Scheduled" (รอช่างกดรับ) · best-effort ไม่ throw
    /// dedupe วันละครั้งต่อ (ตั๋ว, ช่าง) — บันทึกซ้ำ/เพิ่มช่างคนใหม่ภายหลัง คนเดิมไม่โดนแจ้งซ้ำ
    /// </summary>
    /// <param name="ticket">ตั๋วหลัง save</param>
    private async Task NotifyTicketAssignedAsync(NisTicket ticket)
    {
        try
        {
            if (ticket.Status != "Scheduled") return;

            var assignees = SplitAssignees(ticket.Assignee);
            if (assignees.Count == 0) return;

            var cmpId = ticket.CmpId ?? string.Empty;
            var body = $"{ticket.TicketCode ?? ticket.TicketId} · {ticket.Title}";

            foreach (var name in assignees)
            {
                await _push.SendToStaffAsync(
                    cmpId,
                    name,
                    eventKey: $"assign:{ticket.TicketId}:{name}:{DateTime.Today:yyyyMMdd}",
                    title: ASSIGN_PUSH_TITLE,
                    body: body,
                    ticketId: ticket.TicketId,
                    data: new Dictionary<string, string> { ["type"] = "assign" });
            }

            // socket room ฝั่ง go-chat-api key ด้วย Accounts.Username ไม่ใช่ FullName ที่เก็บบนตั๋ว
            var usernames = await _context.Accounts
                .Where(a => a.CmpId == cmpId && a.FullName != null && assignees.Contains(a.FullName))
                .Select(a => a.Username)
                .ToListAsync();
            if (usernames.Count > 0)
            {
                await _nisRealtimeNotify.NotifyAsync(
                    cmpId,
                    users: usernames,
                    type: "assign",
                    ticketId: ticket.TicketId,
                    title: ASSIGN_PUSH_TITLE,
                    body: body);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "NIS assign notify ไม่สำเร็จ (ticket {TicketId})", ticket.TicketId);
        }
    }

    /// <summary>
    /// ตั๋วเกิดใหม่ → แจ้งผู้เกี่ยวข้อง · best-effort ไม่ throw
    /// - มอบหมายแล้ว (Scheduled) → ช่างผู้รับงาน ("งานใหม่รอตอบรับ")
    /// - ยังไม่มอบหมาย (Open)    → SM ทุกคนของบริษัท ยกเว้นผู้สร้างเอง ("เคสใหม่รอมอบหมาย")
    /// แล้วยิง ticket_update action "created" ให้ CRM/RN ที่เปิดค้างรีเฟรชรายการ
    /// </summary>
    /// <param name="ticket">ตั๋วหลัง save</param>
    /// <param name="createdBy">ผู้สร้าง — Username หรือ FullName</param>
    private async Task NotifyTicketCreatedAsync(NisTicket ticket, string? createdBy)
    {
        await NotifyTicketAssignedAsync(ticket);
        await NotifyUnassignedTicketCreatedAsync(ticket, createdBy);
        await NotifyTicketChangedAsync(ticket, "created", createdBy);
    }

    /// <summary>
    /// ตั๋วใหม่ที่ยังไม่มีผู้รับงาน (Open) → Expo push หา SM ให้มอบหมาย (ยกเว้น SM ที่เป็นคนสร้างเอง)
    /// socket ไม่ยิงที่นี่ — NotifyTicketChangedAsync ครอบ SM ทุกคนอยู่แล้ว
    /// </summary>
    /// <param name="ticket">ตั๋วหลัง save</param>
    /// <param name="createdBy">ผู้สร้าง — Username หรือ FullName</param>
    private async Task NotifyUnassignedTicketCreatedAsync(NisTicket ticket, string? createdBy)
    {
        try
        {
            if (ticket.Status != "Open" || SplitAssignees(ticket.Assignee).Count > 0) return;

            var cmpId = ticket.CmpId ?? string.Empty;
            var body = $"{ticket.TicketCode ?? ticket.TicketId} · {ticket.Title}";

            foreach (var manager in await GetManagersExceptAsync(cmpId, createdBy))
            {
                await _push.SendToStaffAsync(
                    cmpId,
                    manager.FullName,
                    eventKey: $"new-ticket:{ticket.TicketId}:{manager.FullName}",
                    title: NEW_TICKET_PUSH_TITLE,
                    body: body,
                    ticketId: ticket.TicketId,
                    data: new Dictionary<string, string> { ["type"] = "new_ticket" });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "NIS new ticket notify ไม่สำเร็จ (ticket {TicketId})", ticket.TicketId);
        }
    }

    /// <summary>
    /// คำขอเปิดตั๋วจาก Staff Portal / แอปช่าง (ยังไม่มีตั๋ว) → แจ้ง SM ให้อนุมัติ
    /// Expo push + socket.io nis:notify type "pending_request" (type เดิมของคำขอ helpdesk) · best-effort
    /// </summary>
    /// <param name="request">คำขอหลัง save</param>
    private async Task NotifyPlainPendingRequestCreatedAsync(NisPendingRequest request)
    {
        try
        {
            var managers = await GetManagersExceptAsync(request.CmpId, request.RequestedBy);
            if (managers.Count == 0) return;

            var requester = string.IsNullOrWhiteSpace(request.RequestedBy) ? string.Empty : $" · โดย {request.RequestedBy}";
            var body = $"{request.Title}{requester}";

            foreach (var manager in managers)
            {
                await _push.SendToStaffAsync(
                    request.CmpId,
                    manager.FullName,
                    eventKey: $"pending:{request.RequestId}:{manager.FullName}",
                    title: NEW_REQUEST_PUSH_TITLE,
                    body: body,
                    data: new Dictionary<string, string> { ["type"] = "pending_request", ["requestId"] = request.RequestId });
            }

            await _nisRealtimeNotify.NotifyAsync(
                request.CmpId,
                users: managers.Select(m => m.Username),
                type: "pending_request",
                title: NEW_REQUEST_PUSH_TITLE,
                body: body);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "NIS pending request: แจ้งเตือน SM ไม่สำเร็จ (request {RequestId})", request.RequestId);
        }
    }

    /// <summary>SM ของบริษัทที่มีชื่อ (FullName) ยกเว้นผู้ทำรายการเอง — ไม่ต้องแจ้งเตือนสิ่งที่ตัวเองเพิ่งทำ</summary>
    /// <param name="cmpId">รหัสบริษัท</param>
    /// <param name="actor">ผู้ทำรายการ — Username หรือ FullName (ว่าง = ไม่ตัดใครออก)</param>
    /// <returns>รายชื่อ SM ที่ต้องแจ้ง</returns>
    private async Task<List<NisNotifyTarget>> GetManagersExceptAsync(string cmpId, string? actor)
    {
        var self = actor?.Trim() ?? string.Empty;
        return (await GetNisManagersAsync(cmpId))
            .Where(m => !string.IsNullOrWhiteSpace(m.FullName))
            .Where(m => self.Length == 0
                        || (!string.Equals(m.Username, self, StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(m.FullName, self, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }
}
