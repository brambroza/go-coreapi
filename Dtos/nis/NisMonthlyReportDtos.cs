using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace goalongapi.Dtos.Nis;

// ── Monthly Report (ตั๋วประเภท Report) — ส่งเมลอย่างเดียว ──────────────────────

/// <summary>ค่าตั้งต้นของเมล Monthly Report ระดับบริษัท (GET/PUT api/nis/monthly-report/config)</summary>
public class NisMonthlyReportConfigDto
{
    /// CC เซลผู้ดูแลโครงการ (NisProject.SalesPMEmail) อัตโนมัติ
    public bool CcSales { get; set; } = true;

    /// CC Service Manager ของบริษัท (บัญชีที่ Username เป็นอีเมล) อัตโนมัติ
    public bool CcManager { get; set; } = true;

    /// CC ประจำบริษัท — ใส่ในทุกเมล Monthly Report
    public List<string> CompanyCc { get; set; } = new();

    /// ขนาดไฟล์แนบรวมสูงสุด (MB) — 1..25
    public int MaxAttachmentMb { get; set; } = 20;
}

/// <summary>body ของ PUT api/nis/monthly-report/config</summary>
public class NisMonthlyReportConfigSaveDto : NisMonthlyReportConfigDto
{
    public string? CmpId { get; set; }
    public string? UpdatedBy { get; set; }
}

/// <summary>CC ประจำโครงการของเมล Monthly Report (GET/PUT api/nis/projects/{id}/monthly-report-cc)</summary>
public class NisMonthlyReportProjectCcDto
{
    public string ProjectId { get; set; } = string.Empty;
    public List<string> Cc { get; set; } = new();
}

/// <summary>body ของ PUT api/nis/projects/{id}/monthly-report-cc</summary>
public class NisMonthlyReportProjectCcSaveDto
{
    public List<string>? Cc { get; set; }
    public string? UpdatedBy { get; set; }
}

/// <summary>ผู้รับ 1 คน พร้อมที่มา (customer | sales | manager | company | project | saved | manual)</summary>
public class NisMonthlyReportRecipientDto
{
    public string Email { get; set; } = string.Empty;
    public string Source { get; set; } = "manual";
}

/// <summary>ไฟล์แนบที่ส่งไปแล้ว</summary>
public class NisMonthlyReportFileDto
{
    public string FileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public long FileSize { get; set; }
}

/// <summary>ประวัติการส่ง 1 ครั้ง</summary>
public class NisMonthlyReportMailDto
{
    public string MailId { get; set; } = string.Empty;
    public List<string> To { get; set; } = new();
    public List<string> Cc { get; set; } = new();
    public string Subject { get; set; } = string.Empty;
    public string? Message { get; set; }
    public List<NisMonthlyReportFileDto> Files { get; set; } = new();
    public string SentBy { get; set; } = string.Empty;
    /// 'yyyy-MM-dd HH:mm' เวลาไทย
    public string SentDate { get; set; } = string.Empty;
}

/// <summary>ข้อมูลหน้าส่งเมลของตั๋ว Report (GET api/nis/tickets/{id}/monthly-report)</summary>
public class NisMonthlyReportStateDto
{
    public string TicketId { get; set; } = string.Empty;
    public string? TicketCode { get; set; }
    public string Status { get; set; } = string.Empty;
    /// ส่งเมลแล้ว/ตั๋วปิดแล้ว → หน้าเป็นอ่านอย่างเดียว
    public bool Sent { get; set; }
    public string DefaultSubject { get; set; } = string.Empty;
    public List<NisMonthlyReportRecipientDto> To { get; set; } = new();
    public List<NisMonthlyReportRecipientDto> Cc { get; set; } = new();
    public NisMonthlyReportConfigDto Config { get; set; } = new();
    /// ประวัติการส่งล่าสุด (null = ยังไม่เคยส่ง)
    public NisMonthlyReportMailDto? LastMail { get; set; }
}

/// <summary>multipart form ของ POST api/nis/tickets/{id}/monthly-report/send</summary>
public class NisMonthlyReportSendForm
{
    [FromForm(Name = "files")]
    public List<IFormFile>? Files { get; set; }

    [FromForm(Name = "to")]
    public List<string>? To { get; set; }

    [FromForm(Name = "cc")]
    public List<string>? Cc { get; set; }

    [FromForm(Name = "subject")]
    public string? Subject { get; set; }

    [FromForm(Name = "message")]
    public string? Message { get; set; }

    [FromForm(Name = "cmpId")]
    public string? CmpId { get; set; }

    /// userlogin ของผู้ส่ง
    [FromForm(Name = "sentBy")]
    public string? SentBy { get; set; }

    /// จำ To/CC ชุดนี้ไว้ใช้กับ Monthly Report รอบถัดไปของโครงการ
    [FromForm(Name = "remember")]
    public bool Remember { get; set; }

    [FromForm(Name = "senderPosition")]
    public string? SenderPosition { get; set; }

    [FromForm(Name = "senderMobile")]
    public string? SenderMobile { get; set; }
}
