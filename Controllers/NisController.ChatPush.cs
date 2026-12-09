using System.Security.Cryptography;
using System.Text;
using goalongapi.Dtos.Nis;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace goalongapi.Controllers;

// ── POST api/nis/push/chat-message (internal) ─────────────────────────────────
// go-chat-api เรียกหลังบันทึกข้อความแชทตั๋ว (nis:chat:send) → ส่ง Expo push ให้ช่างผู้รับงาน + SM
// (ยกเว้นผู้ส่ง) เพื่อให้รู้ว่ามีข้อความใหม่แม้ปิดแอปอยู่ — socket ส่งได้เฉพาะตอนเปิดแอป
// auth: header x-internal-secret = NisRealtime:InternalSecret (secret เดียวกับที่ coreapi ใช้เรียก
// go-chat-api /api/nis/realtime/notify) — ไม่ใช่ JWT ผู้ใช้; ไม่ได้ตั้ง secret = ปิด endpoint (503)
// แยกไฟล์ (partial) เพื่อไม่ให้ NisController.cs โตเพิ่ม

public partial class NisController
{
    private const int CHAT_PUSH_PREVIEW_LEN = 100;

    /// <summary>
    /// ส่ง push แจ้งข้อความแชทใหม่ของตั๋ว — ผู้รับ = ช่างที่รับงาน (Assignee) + SM ทุกคนของบริษัท ยกเว้นผู้ส่ง
    /// dedupe ต่อ (ตั๋ว, ผู้รับ, นาที) — ข้อความรัว ๆ ในนาทีเดียวแจ้งครั้งเดียว
    /// best-effort: push ล้มไม่ error (ข้อความถูกบันทึกและส่งผ่าน socket ไปแล้ว)
    /// </summary>
    /// <param name="dto">ข้อมูลข้อความแชท</param>
    /// <param name="configuration">อ่าน NisRealtime:InternalSecret</param>
    /// <returns>จำนวนผู้รับที่พยายามส่ง</returns>
    [HttpPost("push/chat-message")]
    public async Task<IActionResult> PushChatMessage(
        [FromBody] NisChatPushDto dto,
        [FromServices] IConfiguration configuration)
    {
        var secret = configuration["NisRealtime:InternalSecret"];
        if (string.IsNullOrWhiteSpace(secret))
            return StatusCode(503, new { message = "chat push disabled (NisRealtime:InternalSecret not set)" });

        var provided = Request.Headers["x-internal-secret"].ToString();
        if (!FixedTimeEquals(provided, secret))
            return Unauthorized(new { message = "invalid internal secret" });

        if (dto == null
            || string.IsNullOrWhiteSpace(dto.CmpId) || dto.CmpId.Length > 20
            || string.IsNullOrWhiteSpace(dto.TicketId) || dto.TicketId.Length > 50
            || string.IsNullOrWhiteSpace(dto.SenderUsername))
            return BadRequest(new { message = "cmpId, ticketId, senderUsername are required" });

        var ticket = await _context.NisTickets
            .AsNoTracking()
            .Where(t => t.TicketId == dto.TicketId && t.CmpId == dto.CmpId)
            .Select(t => new { t.TicketId, t.TicketCode, t.Title, t.Assignee })
            .FirstOrDefaultAsync();
        if (ticket == null) return NotFound(new { message = "ticket not found" });

        // ผู้รับ: SM ทุกคน + ช่างที่รับงาน — push registry ผูกด้วย FullName (StaffName)
        var recipients = (await GetNisManagersAsync(dto.CmpId))
            .Where(m => !string.IsNullOrWhiteSpace(m.FullName))
            .ToList();
        if (!string.IsNullOrWhiteSpace(ticket.Assignee) && ticket.Assignee != "-")
        {
            var assigneeUsername = await ResolveUsernameAsync(dto.CmpId, ticket.Assignee) ?? string.Empty;
            recipients.Add(new NisNotifyTarget(assigneeUsername, ticket.Assignee));
        }

        var senderName = (dto.SenderName ?? string.Empty).Trim();
        var targets = recipients
            .Where(r => !string.Equals(r.Username, dto.SenderUsername, StringComparison.OrdinalIgnoreCase)
                        && !(senderName.Length > 0 && string.Equals(r.FullName.Trim(), senderName, StringComparison.OrdinalIgnoreCase)))
            .Select(r => r.FullName.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var title = $"💬 {(senderName.Length > 0 ? senderName : dto.SenderUsername)}";
        var preview = string.IsNullOrWhiteSpace(dto.Text)
            ? (dto.HasAttachment ? "📎 ส่งไฟล์แนบ" : "ข้อความใหม่")
            : Truncate(dto.Text.Trim().ReplaceLineEndings(" "), CHAT_PUSH_PREVIEW_LEN);
        var body = $"{ticket.TicketCode ?? ticket.TicketId} · {preview}";
        var stamp = BangkokNow().ToString("yyyyMMddHHmm");

        foreach (var staffName in targets)
        {
            await _push.SendToStaffAsync(
                dto.CmpId,
                staffName,
                eventKey: $"chat:{ticket.TicketId}:{staffName}:{stamp}",
                title: title,
                body: body,
                ticketId: ticket.TicketId,
                data: new Dictionary<string, string> { ["type"] = "chat" });
        }

        return Ok(new { recipients = targets.Count });
    }

    /// เทียบ secret แบบเวลาคงที่ (กัน timing attack)
    private static bool FixedTimeEquals(string provided, string expected)
    {
        var a = Encoding.UTF8.GetBytes(provided ?? string.Empty);
        var b = Encoding.UTF8.GetBytes(expected);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    /// ตัดข้อความให้ไม่เกิน max ตัวอักษร (เติม … ถ้าถูกตัด)
    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";
}
