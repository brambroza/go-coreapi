using System.ComponentModel.DataAnnotations;

namespace goalongapi.Models.Nis;

/// <summary>
/// ประวัติการส่งเมล Monthly Report ของตั๋วประเภท Report — 1 แถวต่อ 1 ครั้งที่ส่งสำเร็จ
/// (dbo.NisMonthlyReportMail · migration 20261214_AddNisMonthlyReportMail.sql)
/// </summary>
public class NisMonthlyReportMail
{
    [Key]
    [MaxLength(50)]
    public string MailId { get; set; } = Guid.NewGuid().ToString();

    [MaxLength(50)]
    public string CmpId { get; set; } = string.Empty;

    /// NisTicket.TicketId
    [MaxLength(50)]
    public string TicketId { get; set; } = string.Empty;

    [MaxLength(50)]
    public string ProjectId { get; set; } = string.Empty;

    /// JSON array ของอีเมลผู้รับ (To)
    public string ToJson { get; set; } = "[]";

    /// JSON array ของอีเมลสำเนา (CC)
    public string? CcJson { get; set; }

    [MaxLength(500)]
    public string Subject { get; set; } = string.Empty;

    /// ข้อความเพิ่มเติมที่ผู้ส่งพิมพ์ (plain text)
    public string? Message { get; set; }

    /// JSON array ของไฟล์แนบ [{fileName, filePath, fileSize}]
    public string FilesJson { get; set; } = "[]";

    [MaxLength(100)]
    public string SentBy { get; set; } = string.Empty;

    /// เวลาไทย
    public DateTime SentDate { get; set; }
}

/// <summary>
/// ค่าตั้งต้นของเมล Monthly Report — ScopeId ว่าง = ค่าของบริษัท · ScopeId = ProjectId = ผู้รับที่จำไว้ของโครงการ
/// (dbo.NisMonthlyReportSetting)
/// </summary>
public class NisMonthlyReportSetting
{
    [MaxLength(50)]
    public string CmpId { get; set; } = string.Empty;

    [MaxLength(50)]
    public string ScopeId { get; set; } = string.Empty;

    public string SettingJson { get; set; } = "{}";

    [MaxLength(100)]
    public string? UpdatedBy { get; set; }

    public DateTime UpdatedDate { get; set; }
}
