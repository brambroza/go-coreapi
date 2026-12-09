namespace goalongapi.Dtos.Nis;

/// POST api/nis/push/register-token — ลงทะเบียน/อัปเดต Expo Push token ของเครื่อง
public class NisPushRegisterDto
{
    public string CmpId { get; set; } = string.Empty;

    /// Account.FullName — ต้องตรงกับ NisTicket.Assignee (identity ที่ใช้ assign งาน)
    public string StaffName { get; set; } = string.Empty;

    public string? UserId { get; set; }

    /// ExponentPushToken[xxxx]
    public string ExpoPushToken { get; set; } = string.Empty;

    /// UUID ที่แอปสร้างครั้งแรกแล้วเก็บถาวร (คงที่ต่อเครื่อง)
    public string DeviceId { get; set; } = string.Empty;

    public string? Platform { get; set; }
    public string? AppVersion { get; set; }
}

/// POST api/nis/push/unregister — ถอนเครื่องออกตอน logout
public class NisPushUnregisterDto
{
    public string CmpId { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
}

/// body ของ POST api/nis/push/chat-message — sender มาจาก JWT ที่ go-chat-api ตรวจแล้ว
public class NisChatPushDto
{
    public string? CmpId { get; set; }
    public string? TicketId { get; set; }
    /// userlogin ของผู้ส่ง (JWT sub)
    public string? SenderUsername { get; set; }
    /// ชื่อแสดงผลของผู้ส่ง
    public string? SenderName { get; set; }
    public string? Text { get; set; }
    /// ข้อความนี้เป็นไฟล์แนบ (ไม่มี text) — ใช้แสดง "ส่งไฟล์แนบ" แทนเนื้อความ
    public bool HasAttachment { get; set; }
}
