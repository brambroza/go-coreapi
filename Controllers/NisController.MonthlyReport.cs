using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using goalongapi.Dtos.Nis;
using goalongapi.Helpers;
using goalongapi.Models.Nis;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace goalongapi.Controllers;

/// <summary>
/// Monthly Report — ตั๋วประเภท "Report" เท่านั้น: แนบไฟล์รายงาน + ผู้รับ/CC แล้วส่งเมล · ส่งสำเร็จ = ปิดตั๋ว
/// (PO 2026-12-14: ไม่ต้องรับงาน/Check-in/checklist/ลายเซ็น/ขออนุมัติปิด — เฉพาะ type Report ห้ามกระทบ type อื่น)
///
/// แยกไฟล์ (partial) + ใช้ตารางใหม่ (NisMonthlyReportMail / NisMonthlyReportSetting) และ method ส่งเมลของตัวเอง
/// จึงไม่แตะ flow ปิดงาน onsite/submit · request-close · close-approve ของตั๋วประเภทอื่นเลย
///
/// Auth: [Authorize] ทุก endpoint (ต่างจากส่วนอื่นของ NisController) — ส่งเมลออกนอกบริษัท + เขียนไฟล์ลง disk
/// </summary>
public partial class NisController
{
    private const string MonthlyReportTicketType = "Report";
    private const string NotMonthlyReportCode = "NOT_MONTHLY_REPORT";
    private const string MonthlyReportSendFailedCode = "MONTHLY_REPORT_SEND_FAILED";

    private const int MonthlyReportMaxTo = 10;
    private const int MonthlyReportMaxCc = 20;
    private const int MonthlyReportMaxFiles = 10;
    private const int MonthlyReportMaxSubject = 300;
    private const int MonthlyReportMaxMessage = 4000;
    private const int MonthlyReportDefaultMaxMb = 20;
    /// เพดานแข็งของไฟล์แนบรวม (MB) — Gmail รับได้ 25 MB ต่อฉบับ
    private const int MonthlyReportHardMaxMb = 25;
    private const long MonthlyReportRequestLimit = (MonthlyReportHardMaxMb + 2) * 1024L * 1024L;

    /// นามสกุลไฟล์ที่แนบได้ → content type (PDF / Excel / Word)
    private static readonly Dictionary<string, string> MonthlyReportFileTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".xls"] = "application/vnd.ms-excel",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".doc"] = "application/msword",
    };

    private static readonly Regex MonthlyReportEmailRegex =
        new(@"^[^\s@<>,;""]+@[^\s@<>,;""]+\.[^\s@<>,;""]+$", RegexOptions.Compiled, TimeSpan.FromMilliseconds(200));

    /// ที่อยู่อีเมลรูปแบบถูกต้องและยาวไม่เกิน 320
    private static bool IsValidMonthlyReportEmail(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 320 && MonthlyReportEmailRegex.IsMatch(value);

    /// <summary>ตัดช่องว่าง + ตัวพิมพ์เล็ก + ตัดซ้ำ (คงลำดับเดิม) · ค่าว่างถูกทิ้ง</summary>
    private static List<string> NormalizeEmails(IEnumerable<string>? values) =>
        (values ?? Enumerable.Empty<string>())
            .Select(v => (v ?? string.Empty).Trim().ToLowerInvariant())
            .Where(v => v.Length > 0)
            .Distinct()
            .ToList();

    /// <summary>ตรวจ magic bytes ให้ตรงกับนามสกุล — กันไฟล์ปลอมนามสกุล</summary>
    private static bool MonthlyReportContentMatches(string ext, ReadOnlySpan<byte> head)
    {
        var isPdf = head.Length >= 4 && head[0] == 0x25 && head[1] == 0x50 && head[2] == 0x44 && head[3] == 0x46;
        var isZip = head.Length >= 4 && head[0] == 0x50 && head[1] == 0x4B && head[2] == 0x03 && head[3] == 0x04;
        var isOle = head.Length >= 4 && head[0] == 0xD0 && head[1] == 0xCF && head[2] == 0x11 && head[3] == 0xE0;
        return ext.ToLowerInvariant() switch
        {
            ".pdf" => isPdf,
            ".xlsx" or ".docx" => isZip,
            ".xls" or ".doc" => isOle,
            _ => false,
        };
    }

    /// ชื่อไฟล์สำหรับแสดง/แนบเมล — ตัด path, อักขระควบคุม และเครื่องหมายคำพูด
    private static string SafeMonthlyReportFileName(string? raw, string ext)
    {
        var name = Path.GetFileName(raw ?? string.Empty);
        name = new string(name.Where(c => !char.IsControl(c) && c != '"' && c != '\\' && c != '/').ToArray()).Trim();
        if (name.Length > 200) name = name[..(200 - ext.Length)] + ext;
        return string.IsNullOrWhiteSpace(name) ? $"monthly-report{ext}" : name;
    }

    /// <summary>ค่าตั้งต้นระดับบริษัท — ไม่มีแถว/JSON เสีย = default · clamp ค่าให้อยู่ในช่วงที่รับได้</summary>
    private async Task<NisMonthlyReportConfigDto> LoadMonthlyReportConfigAsync(string cmpId)
    {
        var json = await _context.NisMonthlyReportSettings
            .AsNoTracking()
            .Where(s => s.CmpId == cmpId && s.ScopeId == string.Empty)
            .Select(s => s.SettingJson)
            .FirstOrDefaultAsync();
        return SanitizeMonthlyReportConfig(ParseJson(json, new NisMonthlyReportConfigDto()));
    }

    private static NisMonthlyReportConfigDto SanitizeMonthlyReportConfig(NisMonthlyReportConfigDto raw) => new()
    {
        CcSales = raw.CcSales,
        CcManager = raw.CcManager,
        CompanyCc = NormalizeEmails(raw.CompanyCc).Where(IsValidMonthlyReportEmail).Take(MonthlyReportMaxCc).ToList(),
        MaxAttachmentMb = Math.Clamp(raw.MaxAttachmentMb <= 0 ? MonthlyReportDefaultMaxMb : raw.MaxAttachmentMb, 1, MonthlyReportHardMaxMb),
    };

    /// ผู้รับที่จำไว้ของโครงการ (To/CC) — ไม่มี = null
    private sealed class MonthlyReportSavedRecipients
    {
        public List<string> To { get; set; } = new();
        public List<string> Cc { get; set; } = new();

        /// CC ประจำโครงการ — กำหนดจาก wizard สร้าง/แก้ไขโครงการ · ใส่เพิ่มเสมอ ไม่ว่าจะมีชุดที่จำไว้หรือไม่
        /// ใช้กับเมล Monthly Report และเมลปิดงานของตั๋วทุกประเภท (LoadProjectMailCcAsync)
        public List<string> ProjectCc { get; set; } = new();
    }

    /// <summary>
    /// ทำความสะอาด CC ของเมลปิดงานที่ client ส่งมา: ตัดช่องว่าง/ตัวพิมพ์เล็ก/ตัดซ้ำ, ทิ้งอีเมลผิดรูปแบบ
    /// และอีเมลที่ซ้ำผู้รับหลัก, จำกัดไม่เกินเพดาน CC · null = client ไม่ได้ส่ง (ให้ผู้เรียก fallback CC ประจำโครงการ)
    /// </summary>
    /// <param name="ccEmails">รายการ CC จาก payload (null = ไม่ได้ส่ง)</param>
    /// <param name="recipientEmail">ผู้รับหลัก (To) — ไม่ใส่ซ้ำใน CC</param>
    /// <returns>รายการ CC ที่ใช้ได้ หรือ null เมื่อ client ไม่ได้ส่ง</returns>
    private static List<string>? SanitizeOnsiteCloseCc(IEnumerable<string>? ccEmails, string? recipientEmail)
    {
        if (ccEmails == null) return null;
        var exclude = (recipientEmail ?? string.Empty).Trim().ToLowerInvariant();
        return NormalizeEmails(ccEmails)
            .Where(IsValidMonthlyReportEmail)
            .Where(e => e != exclude)
            .Take(MonthlyReportMaxCc)
            .ToList();
    }

    /// <summary>
    /// CC ประจำโครงการสำหรับเมลถึงลูกค้าของตั๋วทุกประเภท (เมลปิดงาน) — ตั้งจาก wizard โครงการ
    /// อ่านไม่ได้ (เช่น ยังไม่รัน migration ตาราง NisMonthlyReportSetting) = คืนรายการว่าง เมลยังส่งได้ตามเดิม
    /// </summary>
    /// <param name="cmpId">รหัสบริษัท</param>
    /// <param name="projectId">ProjectId ของตั๋ว</param>
    /// <param name="excludeEmail">ผู้รับหลัก (To) — ไม่ใส่ซ้ำใน CC</param>
    private async Task<List<string>> LoadProjectMailCcAsync(string cmpId, string? projectId, string? excludeEmail)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return new List<string>();
        try
        {
            var json = await _context.NisMonthlyReportSettings
                .AsNoTracking()
                .Where(s => s.CmpId == cmpId && s.ScopeId == projectId)
                .Select(s => s.SettingJson)
                .FirstOrDefaultAsync();
            var saved = ParseJson<MonthlyReportSavedRecipients?>(json, null);
            var exclude = (excludeEmail ?? string.Empty).Trim().ToLowerInvariant();
            return NormalizeEmails(saved?.ProjectCc)
                .Where(IsValidMonthlyReportEmail)
                .Where(e => e != exclude)
                .Take(MonthlyReportMaxCc)
                .ToList();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "NIS project CC load failed for company {CmpId}, project {ProjectId}", cmpId, projectId);
            return new List<string>();
        }
    }

    /// <summary>
    /// ผู้รับตั้งต้นของตั๋ว: โครงการเคยจำไว้ → ใช้ชุดนั้น · ไม่เคย → To = ผู้ติดต่อลูกค้า,
    /// CC = เซลผู้ดูแล + Service Manager (Username ที่เป็นอีเมล) + CC ประจำบริษัท ตาม config
    /// </summary>
    private async Task<(List<NisMonthlyReportRecipientDto> To, List<NisMonthlyReportRecipientDto> Cc)> BuildMonthlyReportRecipientsAsync(
        NisTicket ticket, NisProject? project, NisMonthlyReportConfigDto config)
    {
        var savedJson = await _context.NisMonthlyReportSettings
            .AsNoTracking()
            .Where(s => s.CmpId == ticket.CmpId && s.ScopeId == ticket.ProjectId)
            .Select(s => s.SettingJson)
            .FirstOrDefaultAsync();
        var saved = ParseJson<MonthlyReportSavedRecipients?>(savedJson, null);
        var projectCc = NormalizeEmails(saved?.ProjectCc).Where(IsValidMonthlyReportEmail).ToList();
        if (saved != null && saved.To.Count > 0)
        {
            var savedTo = NormalizeEmails(saved.To).Where(IsValidMonthlyReportEmail).ToList();
            var savedCc = NormalizeEmails(saved.Cc).Where(IsValidMonthlyReportEmail).Except(savedTo).ToList();
            if (savedTo.Count > 0)
            {
                var savedCcRows = savedCc
                    .Select(e => new NisMonthlyReportRecipientDto { Email = e, Source = projectCc.Contains(e) ? "project" : "saved" })
                    .ToList();
                savedCcRows.AddRange(projectCc
                    .Where(e => !savedTo.Contains(e) && !savedCc.Contains(e))
                    .Select(e => new NisMonthlyReportRecipientDto { Email = e, Source = "project" }));
                return (
                    savedTo.Select(e => new NisMonthlyReportRecipientDto { Email = e, Source = "saved" }).ToList(),
                    savedCcRows.Take(MonthlyReportMaxCc).ToList());
            }
        }

        var to = new List<NisMonthlyReportRecipientDto>();
        var contact = (project?.ContactEmail ?? string.Empty).Trim().ToLowerInvariant();
        if (IsValidMonthlyReportEmail(contact))
            to.Add(new NisMonthlyReportRecipientDto { Email = contact, Source = "customer" });

        var cc = new List<NisMonthlyReportRecipientDto>();
        void AddCc(string? email, string source)
        {
            var e = (email ?? string.Empty).Trim().ToLowerInvariant();
            if (!IsValidMonthlyReportEmail(e)) return;
            if (to.Any(x => x.Email == e) || cc.Any(x => x.Email == e)) return;
            cc.Add(new NisMonthlyReportRecipientDto { Email = e, Source = source });
        }

        // CC ประจำโครงการมาก่อน — ไม่โดนตัดทิ้งเมื่อ CC รวมเกินเพดาน
        foreach (var email in projectCc) AddCc(email, "project");
        if (config.CcSales) AddCc(project?.SalesPMEmail, "sales");
        if (config.CcManager)
            foreach (var manager in await GetNisManagersAsync(ticket.CmpId))
                AddCc(manager.Username, "manager");
        foreach (var email in config.CompanyCc) AddCc(email, "company");

        return (to, cc.Take(MonthlyReportMaxCc).ToList());
    }

    private static NisMonthlyReportMailDto MapMonthlyReportMail(NisMonthlyReportMail m) => new()
    {
        MailId = m.MailId,
        To = ParseJson(m.ToJson, new List<string>()),
        Cc = ParseJson(m.CcJson, new List<string>()),
        Subject = m.Subject,
        Message = m.Message,
        Files = ParseJson(m.FilesJson, new List<NisMonthlyReportFileDto>()),
        SentBy = m.SentBy,
        SentDate = m.SentDate.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
    };

    /// หัวเรื่องตั้งต้น = "ชื่องาน - ชื่อลูกค้า" (รูปแบบเดียวกับเมลปิดงาน)
    private static string MonthlyReportDefaultSubject(NisTicket ticket, NisProject? project) =>
        string.Join(" - ", new[] { ticket.Title, project?.Customer }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!.Trim()));

    private static ObjectResult NotMonthlyReport() => new(new
    {
        code = NotMonthlyReportCode,
        message = "ใช้ได้เฉพาะตั๋วประเภท Monthly Report (Report) เท่านั้น",
    })
    { StatusCode = StatusCodes.Status409Conflict };

    // ── GET api/nis/monthly-report/config ────────────────────────────────────

    /// <summary>ค่าตั้งต้นของเมล Monthly Report ของบริษัท (ยังไม่เคยบันทึก = default)</summary>
    /// <param name="cmpid">รหัสบริษัท</param>
    [Authorize]
    [HttpGet("monthly-report/config")]
    public async Task<ActionResult<NisMonthlyReportConfigDto>> GetMonthlyReportConfig([FromQuery] string? cmpid)
    {
        if (string.IsNullOrWhiteSpace(cmpid))
            return BadRequest(new { message = "cmpid is required" });
        return Ok(await LoadMonthlyReportConfigAsync(cmpid));
    }

    // ── PUT api/nis/monthly-report/config ────────────────────────────────────

    /// <summary>บันทึกค่าตั้งต้นของเมล Monthly Report — เฉพาะ Service Manager (role mng)</summary>
    /// <response code="400">อีเมลใน CC ประจำบริษัทผิดรูปแบบ</response>
    /// <response code="403">ไม่ใช่ role mng</response>
    [Authorize]
    [HttpPut("monthly-report/config")]
    public async Task<ActionResult<NisMonthlyReportConfigDto>> SaveMonthlyReportConfig([FromBody] NisMonthlyReportConfigSaveDto? dto)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.CmpId))
            return BadRequest(new { message = "cmpId is required" });
        if (!IsNisManager()) return ManagerOnlyForbidden();

        var companyCc = NormalizeEmails(dto.CompanyCc);
        var invalid = companyCc.FirstOrDefault(e => !IsValidMonthlyReportEmail(e));
        if (invalid != null)
            return BadRequest(new { message = $"รูปแบบอีเมลไม่ถูกต้อง: {invalid}" });
        if (companyCc.Count > MonthlyReportMaxCc)
            return BadRequest(new { message = $"CC ประจำบริษัทได้ไม่เกิน {MonthlyReportMaxCc} อีเมล" });
        if (dto.MaxAttachmentMb < 1 || dto.MaxAttachmentMb > MonthlyReportHardMaxMb)
            return BadRequest(new { message = $"ขนาดไฟล์แนบรวมต้องอยู่ระหว่าง 1–{MonthlyReportHardMaxMb} MB" });

        var config = new NisMonthlyReportConfigDto
        {
            CcSales = dto.CcSales,
            CcManager = dto.CcManager,
            CompanyCc = companyCc,
            MaxAttachmentMb = dto.MaxAttachmentMb,
        };

        var row = await _context.NisMonthlyReportSettings
            .FirstOrDefaultAsync(s => s.CmpId == dto.CmpId && s.ScopeId == string.Empty);
        if (row == null)
        {
            row = new NisMonthlyReportSetting { CmpId = dto.CmpId, ScopeId = string.Empty };
            _context.NisMonthlyReportSettings.Add(row);
        }
        row.SettingJson = SerializeJson(config);
        row.UpdatedBy = TruncateLogValue(dto.UpdatedBy, 100);
        row.UpdatedDate = BangkokNow();
        await _context.SaveChangesAsync();

        return Ok(config);
    }

    // ── GET/PUT api/nis/projects/{id}/monthly-report-cc ──────────────────────

    /// <summary>CC ประจำโครงการของเมล Monthly Report (กำหนดจาก wizard สร้าง/แก้ไขโครงการ) — ยังไม่เคยตั้ง = รายการว่าง</summary>
    /// <param name="id">ProjectId หรือ ProjectNo</param>
    /// <response code="404">ไม่พบโครงการ</response>
    [Authorize]
    [HttpGet("projects/{id}/monthly-report-cc")]
    public async Task<ActionResult<NisMonthlyReportProjectCcDto>> GetMonthlyReportProjectCc(string id)
    {
        var project = await _context.NisProjects.AsNoTracking()
            .FirstOrDefaultAsync(p => p.ProjectId == id || p.ProjectNo == id);
        if (project == null)
            return NotFound(new { message = $"Project {id} not found" });

        var json = await _context.NisMonthlyReportSettings.AsNoTracking()
            .Where(s => s.CmpId == project.CmpId && s.ScopeId == project.ProjectId)
            .Select(s => s.SettingJson)
            .FirstOrDefaultAsync();
        var saved = ParseJson<MonthlyReportSavedRecipients?>(json, null);
        return Ok(new NisMonthlyReportProjectCcDto
        {
            ProjectId = project.ProjectId,
            Cc = NormalizeEmails(saved?.ProjectCc).Where(IsValidMonthlyReportEmail).ToList(),
        });
    }

    /// <summary>
    /// บันทึก CC ประจำโครงการของเมล Monthly Report — แทนที่ทั้งรายการ (ส่งรายการว่าง = ล้าง)
    /// ไม่แตะชุดผู้รับที่ "จำไว้" จากหน้าส่งเมล
    /// </summary>
    /// <param name="id">ProjectId หรือ ProjectNo</param>
    /// <response code="400">อีเมลผิดรูปแบบ / เกินจำนวน</response>
    /// <response code="404">ไม่พบโครงการ</response>
    [Authorize]
    [HttpPut("projects/{id}/monthly-report-cc")]
    public async Task<ActionResult<NisMonthlyReportProjectCcDto>> SaveMonthlyReportProjectCc(
        string id, [FromBody] NisMonthlyReportProjectCcSaveDto? dto)
    {
        if (dto == null)
            return BadRequest(new { message = "body is required" });

        var project = await _context.NisProjects.AsNoTracking()
            .FirstOrDefaultAsync(p => p.ProjectId == id || p.ProjectNo == id);
        if (project == null)
            return NotFound(new { message = $"Project {id} not found" });

        var cc = NormalizeEmails(dto.Cc);
        var invalid = cc.FirstOrDefault(e => !IsValidMonthlyReportEmail(e));
        if (invalid != null)
            return BadRequest(new { message = $"รูปแบบอีเมลไม่ถูกต้อง: {invalid}" });
        if (cc.Count > MonthlyReportMaxCc)
            return BadRequest(new { message = $"CC ประจำโครงการได้ไม่เกิน {MonthlyReportMaxCc} อีเมล" });

        var row = await _context.NisMonthlyReportSettings
            .FirstOrDefaultAsync(s => s.CmpId == project.CmpId && s.ScopeId == project.ProjectId);
        if (row == null)
        {
            row = new NisMonthlyReportSetting { CmpId = project.CmpId, ScopeId = project.ProjectId };
            _context.NisMonthlyReportSettings.Add(row);
        }
        var saved = ParseJson<MonthlyReportSavedRecipients?>(row.SettingJson, null) ?? new MonthlyReportSavedRecipients();
        saved.ProjectCc = cc;
        row.SettingJson = SerializeJson(saved);
        row.UpdatedBy = TruncateLogValue(dto.UpdatedBy, 100);
        row.UpdatedDate = BangkokNow();
        await _context.SaveChangesAsync();

        return Ok(new NisMonthlyReportProjectCcDto { ProjectId = project.ProjectId, Cc = cc });
    }

    // ── GET api/nis/tickets/{id}/monthly-report ──────────────────────────────

    /// <summary>
    /// ข้อมูลหน้าส่งเมลของตั๋ว Report: ผู้รับ/CC ตั้งต้น, หัวเรื่องตั้งต้น, config และประวัติการส่งล่าสุด
    /// </summary>
    /// <param name="id">TicketId หรือ TicketCode</param>
    /// <response code="404">ไม่พบตั๋ว</response>
    /// <response code="409">NOT_MONTHLY_REPORT — ตั๋วไม่ใช่ประเภท Report</response>
    [Authorize]
    [HttpGet("tickets/{id}/monthly-report")]
    public async Task<ActionResult<NisMonthlyReportStateDto>> GetMonthlyReportState(string id)
    {
        var ticket = await ResolveNisOnsiteTicketAsync(id);
        if (ticket == null)
            return NotFound(new { message = $"Ticket {id} not found" });
        if (!string.Equals(ticket.Type, MonthlyReportTicketType, StringComparison.Ordinal))
            return NotMonthlyReport();

        var project = await _context.NisProjects.AsNoTracking()
            .FirstOrDefaultAsync(p => p.ProjectId == ticket.ProjectId);
        var config = await LoadMonthlyReportConfigAsync(ticket.CmpId);
        var (to, cc) = await BuildMonthlyReportRecipientsAsync(ticket, project, config);
        var lastMail = await _context.NisMonthlyReportMails.AsNoTracking()
            .Where(m => m.CmpId == ticket.CmpId && m.TicketId == ticket.TicketId)
            .OrderByDescending(m => m.SentDate)
            .FirstOrDefaultAsync();

        return Ok(new NisMonthlyReportStateDto
        {
            TicketId = ticket.TicketId,
            TicketCode = ticket.TicketCode,
            Status = ticket.Status,
            Sent = lastMail != null || IsTicketClosed(ticket),
            DefaultSubject = MonthlyReportDefaultSubject(ticket, project),
            To = to,
            Cc = cc,
            Config = config,
            LastMail = lastMail == null ? null : MapMonthlyReportMail(lastMail),
        });
    }

    // ── POST api/nis/tickets/{id}/monthly-report/send ────────────────────────

    /// <summary>
    /// ส่งเมล Monthly Report พร้อมไฟล์แนบถึงผู้รับ + CC แล้วปิดตั๋ว (Status Closed, Pct 100)
    /// ลำดับ: ตรวจ input ทั้งหมด → ส่งเมล → (สำเร็จ) เขียนไฟล์ + ประวัติ + ปิดตั๋ว · ส่งไม่สำเร็จ = ไม่เปลี่ยนอะไรเลย
    /// </summary>
    /// <param name="id">TicketId หรือ TicketCode</param>
    /// <param name="form">multipart: files, to, cc, subject, message, cmpId, sentBy, remember</param>
    /// <response code="400">input ไม่ผ่าน (ไฟล์/อีเมล/หัวเรื่อง)</response>
    /// <response code="404">ไม่พบตั๋ว</response>
    /// <response code="409">NOT_MONTHLY_REPORT / TICKET_CLOSED / TICKET_WAITING_APPROVAL</response>
    /// <response code="502">MONTHLY_REPORT_SEND_FAILED — ส่งเมลไม่สำเร็จ ตั๋วยังไม่ปิด</response>
    [Authorize]
    [HttpPost("tickets/{id}/monthly-report/send")]
    [RequestSizeLimit(MonthlyReportRequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = MonthlyReportRequestLimit)]
    public async Task<ActionResult<NisMonthlyReportStateDto>> SendMonthlyReport(string id, [FromForm] NisMonthlyReportSendForm form)
    {
        var ticket = await ResolveNisOnsiteTicketAsync(id);
        if (ticket == null)
            return NotFound(new { message = $"Ticket {id} not found" });
        if (!string.Equals(ticket.Type, MonthlyReportTicketType, StringComparison.Ordinal))
            return NotMonthlyReport();
        if (!string.IsNullOrWhiteSpace(form.CmpId) && !string.Equals(form.CmpId, ticket.CmpId, StringComparison.OrdinalIgnoreCase))
            return NotFound(new { message = $"Ticket {id} not found" });
        if (IsTicketClosed(ticket))
            return Conflict(new { code = TicketClosedCode, message = "ตั๋วนี้ปิดแล้ว ส่งเมลซ้ำไม่ได้" });
        if (IsWaitingApproval(ticket))
            return Conflict(new { code = "TICKET_WAITING_APPROVAL", message = "ตั๋วนี้ยังรออนุมัติคำขอเปิดเคส" });

        var sentBy = (form.SentBy ?? string.Empty).Trim();
        if (sentBy.Length == 0 || sentBy.Length > 100)
            return BadRequest(new { message = "sentBy is required" });

        // ── ผู้รับ ──
        var to = NormalizeEmails(form.To);
        var cc = NormalizeEmails(form.Cc).Except(to).ToList();
        if (to.Count == 0)
            return BadRequest(new { message = "ต้องมีผู้รับ (To) อย่างน้อย 1 คน" });
        if (to.Count > MonthlyReportMaxTo)
            return BadRequest(new { message = $"ผู้รับ (To) ได้ไม่เกิน {MonthlyReportMaxTo} คน" });
        if (cc.Count > MonthlyReportMaxCc)
            return BadRequest(new { message = $"สำเนา (CC) ได้ไม่เกิน {MonthlyReportMaxCc} คน" });
        var badEmail = to.Concat(cc).FirstOrDefault(e => !IsValidMonthlyReportEmail(e));
        if (badEmail != null)
            return BadRequest(new { message = $"รูปแบบอีเมลไม่ถูกต้อง: {badEmail}" });

        // ── หัวเรื่อง / ข้อความ ──
        var subject = (form.Subject ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        if (subject.Length == 0)
            return BadRequest(new { message = "กรุณากรอกหัวข้ออีเมล" });
        if (subject.Length > MonthlyReportMaxSubject)
            return BadRequest(new { message = $"หัวข้ออีเมลยาวได้ไม่เกิน {MonthlyReportMaxSubject} ตัวอักษร" });
        var message = (form.Message ?? string.Empty).Trim();
        if (message.Length > MonthlyReportMaxMessage)
            return BadRequest(new { message = $"ข้อความยาวได้ไม่เกิน {MonthlyReportMaxMessage} ตัวอักษร" });

        // ── ไฟล์แนบ — ตรวจทุกไฟล์ก่อน แล้วอ่านเข้า memory (ยังไม่เขียน disk จนกว่าเมลจะออก) ──
        var config = await LoadMonthlyReportConfigAsync(ticket.CmpId);
        var files = form.Files ?? new List<IFormFile>();
        if (files.Count == 0)
            return BadRequest(new { message = "ต้องแนบไฟล์รายงานอย่างน้อย 1 ไฟล์" });
        if (files.Count > MonthlyReportMaxFiles)
            return BadRequest(new { message = $"แนบได้สูงสุด {MonthlyReportMaxFiles} ไฟล์" });
        var maxBytes = config.MaxAttachmentMb * 1024L * 1024L;
        if (files.Sum(f => f.Length) > maxBytes)
            return BadRequest(new { message = $"ไฟล์แนบรวมเกิน {config.MaxAttachmentMb} MB" });

        var loaded = new List<(string FileName, string Ext, byte[] Content)>();
        foreach (var file in files)
        {
            var ext = Path.GetExtension(file.FileName ?? string.Empty).ToLowerInvariant();
            var displayName = SafeMonthlyReportFileName(file.FileName, ext);
            if (!MonthlyReportFileTypes.ContainsKey(ext))
                return BadRequest(new { message = $"รองรับเฉพาะไฟล์ PDF, Excel, Word: {displayName}" });
            if (file.Length <= 0)
                return BadRequest(new { message = $"ไฟล์ว่าง: {displayName}" });

            using var buffer = new MemoryStream((int)file.Length);
            await using (var source = file.OpenReadStream())
                await source.CopyToAsync(buffer);
            var content = buffer.ToArray();
            if (!MonthlyReportContentMatches(ext, content.AsSpan(0, Math.Min(content.Length, 8))))
                return BadRequest(new { message = $"เนื้อหาไฟล์ไม่ตรงกับนามสกุล: {displayName}" });
            loaded.Add((displayName, ext, content));
        }

        var project = await _context.NisProjects.AsNoTracking()
            .FirstOrDefaultAsync(p => p.ProjectId == ticket.ProjectId);

        // ── ส่งเมล — ล้ม = 502 และไม่เปลี่ยนสถานะตั๋ว ──
        var body = await BuildMonthlyReportEmailBodyAsync(ticket, project, message, sentBy, form.SenderPosition, form.SenderMobile);
        var attachments = loaded
            .Select(f => new EmailAttachment(f.FileName, f.Content, MonthlyReportFileTypes[f.Ext]))
            .ToList();
        try
        {
            await SendMonthlyReportEmailAsync(ticket.CmpId, to, cc, subject, body, attachments);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "NIS monthly report email send failed (ticket {TicketId})", ticket.TicketId);
            await SaveEmailFailureLogAsync(ticket.CmpId, to[0], subject, "MonthlyReport", ex);
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                code = MonthlyReportSendFailedCode,
                message = "ส่งเมลไม่สำเร็จ — ตั๋วยังไม่ถูกปิด กรุณาลองใหม่ หรือแจ้งผู้ดูแลระบบตรวจการตั้งค่าอีเมล",
            });
        }

        // ── เมลออกแล้ว: เก็บไฟล์ + ประวัติ + ปิดตั๋ว ──
        var now = BangkokNow();
        var storedFiles = SaveMonthlyReportFiles(ticket, project, loaded);
        _context.NisMonthlyReportMails.Add(new NisMonthlyReportMail
        {
            MailId = Guid.NewGuid().ToString(),
            CmpId = ticket.CmpId,
            TicketId = ticket.TicketId,
            ProjectId = ticket.ProjectId,
            ToJson = SerializeJson(to),
            CcJson = SerializeJson(cc),
            Subject = subject,
            Message = message.Length == 0 ? null : message,
            FilesJson = SerializeJson(storedFiles),
            SentBy = sentBy,
            SentDate = now,
        });

        if (form.Remember)
        {
            var saved = await _context.NisMonthlyReportSettings
                .FirstOrDefaultAsync(s => s.CmpId == ticket.CmpId && s.ScopeId == ticket.ProjectId);
            if (saved == null)
            {
                saved = new NisMonthlyReportSetting { CmpId = ticket.CmpId, ScopeId = ticket.ProjectId };
                _context.NisMonthlyReportSettings.Add(saved);
            }
            // คง CC ประจำโครงการ (จาก wizard) ไว้ — "จำผู้รับ" แก้เฉพาะ To/Cc
            var keptProjectCc = ParseJson<MonthlyReportSavedRecipients?>(saved.SettingJson, null)?.ProjectCc ?? new List<string>();
            saved.SettingJson = SerializeJson(new MonthlyReportSavedRecipients { To = to, Cc = cc, ProjectCc = keptProjectCc });
            saved.UpdatedBy = sentBy;
            saved.UpdatedDate = now;
        }

        ticket.Status = "Closed";
        ticket.Pct = NIS_PCT_CLOSED;
        ApplyClosedDate(ticket);
        ticket.UpdatedBy = sentBy;
        ticket.UpdatedDate = DateTime.Now;

        try
        {
            await _context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            // เมลถึงลูกค้าแล้วแต่บันทึกไม่ได้ — บอกตรง ๆ ให้ไม่กดส่งซ้ำ
            _logger.LogError(ex, "NIS monthly report sent but persist failed (ticket {TicketId})", ticket.TicketId);
            return StatusCode(StatusCodes.Status500InternalServerError, new
            {
                code = "MONTHLY_REPORT_SAVE_FAILED",
                message = "เมลถูกส่งแล้ว แต่บันทึกการปิดตั๋วไม่สำเร็จ — อย่ากดส่งซ้ำ กรุณาแจ้งผู้ดูแลระบบ",
            });
        }

        await NotifyTicketChangedAsync(ticket, "closed", sentBy);

        return await GetMonthlyReportState(ticket.TicketId);
    }

    /// <summary>
    /// เนื้อความ HTML ของเมล Monthly Report — ข้อความตั้งต้น + ข้อความเพิ่มเติม (encode แล้ว) + ลายเซ็นจาก System Config
    /// </summary>
    private async Task<string> BuildMonthlyReportEmailBodyAsync(
        NisTicket ticket, NisProject? project, string message, string sentBy, string? senderPosition, string? senderMobile)
    {
        var contactName = WebUtility.HtmlEncode((project?.ContactName ?? string.Empty).Trim());
        var greeting = contactName.Length == 0 ? "เรียน ท่านผู้เกี่ยวข้อง" : $"เรียน คุณ{contactName}";
        var title = WebUtility.HtmlEncode(ticket.Title ?? string.Empty);
        var projectName = WebUtility.HtmlEncode(project?.Name ?? string.Empty);
        var projectPart = projectName.Length == 0 ? string.Empty : $" ของโครงการ {projectName}";

        var html = new System.Text.StringBuilder();
        html.Append("<div style=\"font-family:Arial,Helvetica,sans-serif;font-size:14px;line-height:1.7;color:#1f2933\">");
        html.Append($"<p>{greeting}</p>");
        html.Append($"<p>บริษัทขอนำส่งรายงานประจำเดือน (Monthly Report) — {title}{projectPart} ตามไฟล์แนบ</p>");
        if (message.Length > 0)
            html.Append($"<p>{WebUtility.HtmlEncode(message).Replace("\r\n", "<br>").Replace("\n", "<br>")}</p>");
        html.Append("</div>");

        var signatureJson = await _context.NisSystemConfigs.AsNoTracking()
            .Where(c => c.CmpId == ticket.CmpId)
            .Select(c => c.EmailSignatureJson)
            .FirstOrDefaultAsync();
        var signature = ParseJson(signatureJson, new NisEmailSignatureDto());
        var senderName = await _context.Accounts.AsNoTracking()
            .Where(a => a.CmpId == ticket.CmpId && a.Username == sentBy)
            .Select(a => a.FullName)
            .FirstOrDefaultAsync();
        var sender = new NisEmailTemplateRenderer.NisEmailSender(
            string.IsNullOrWhiteSpace(senderName) ? sentBy : senderName, senderPosition, senderMobile);
        var company = await LoadEmailSignatureCompanyAsync(ticket.CmpId);
        html.Append(NisEmailTemplateRenderer.BuildSignatureHtml(signature, sender, company));
        return html.ToString();
    }

    /// <summary>
    /// ส่งเมลถึงผู้รับหลายคน + CC ด้วย mail setting ของ tenant (settingName "nis" → "default")
    /// Google OAuth ก่อน แล้วจึง SMTP — method ของ Monthly Report เอง ไม่ใช้ร่วมกับเมลปิดงานประเภทอื่น
    /// </summary>
    private async Task SendMonthlyReportEmailAsync(
        string cmpId, IReadOnlyList<string> to, IReadOnlyList<string> cc, string subject, string htmlBody,
        IReadOnlyList<EmailAttachment> attachments)
    {
        var setting = await _emailRepo.GetActiveAsync(cmpId, "nis")
            ?? await _emailRepo.GetActiveAsync(cmpId, "default")
            ?? throw new InvalidOperationException($"Email SMTP setting not found for company '{cmpId}' (settingName 'nis' or 'default').");

        if (setting.GoogleOAuthRefreshTokenEnc.Length > 0)
        {
            await _googleOAuthMail.SendToManyAsync(setting, to, cc, subject, htmlBody, attachments);
            return;
        }

        using var smtpClient = new System.Net.Mail.SmtpClient(setting.SmtpHost, setting.SmtpPort)
        {
            EnableSsl = setting.EnableSsl,
            UseDefaultCredentials = false,
            DeliveryMethod = System.Net.Mail.SmtpDeliveryMethod.Network,
            Timeout = 100000,
        };
        if (setting.PasswordEnc.Length > 0)
        {
            var appPassword = _crypto.Decrypt(setting.PasswordEnc, setting.PasswordIv);
            smtpClient.Credentials = new NetworkCredential(setting.Username, appPassword);
        }

        using var mailMsg = new System.Net.Mail.MailMessage
        {
            From = new System.Net.Mail.MailAddress(setting.FromEmail, setting.FromName ?? "GoAlong Support"),
            Subject = subject,
            Body = htmlBody,
            IsBodyHtml = true,
        };
        foreach (var email in to) mailMsg.To.Add(new System.Net.Mail.MailAddress(email));
        foreach (var email in cc) mailMsg.CC.Add(new System.Net.Mail.MailAddress(email));

        var streams = new List<MemoryStream>();
        try
        {
            foreach (var att in attachments)
            {
                var ms = new MemoryStream(att.Content);
                streams.Add(ms);
                mailMsg.Attachments.Add(new System.Net.Mail.Attachment(ms, att.FileName, att.ContentType));
            }
            await smtpClient.SendMailAsync(mailMsg);
        }
        finally
        {
            foreach (var ms in streams) ms.Dispose();
        }
    }

    /// <summary>
    /// เก็บไฟล์ที่ส่งไปแล้วไว้ที่ wwwroot/{cmpId}/nis/{projectNo}/tickets/{ticketId}/monthly-report/{guid}{ext}
    /// (โครงเดียวกับรูปหน้างาน) — best-effort: เขียนไม่ได้ก็ยังบันทึกชื่อไฟล์ในประวัติ (FilePath ว่าง)
    /// </summary>
    private List<NisMonthlyReportFileDto> SaveMonthlyReportFiles(
        NisTicket ticket, NisProject? project, List<(string FileName, string Ext, byte[] Content)> files)
    {
        var result = new List<NisMonthlyReportFileDto>();
        string? absDir = null;
        string relDir = string.Empty;
        try
        {
            var cmpSeg = SafePathSegment(ticket.CmpId);
            var projectSeg = SafePathSegment(string.IsNullOrWhiteSpace(project?.ProjectNo) ? ticket.ProjectId : project!.ProjectNo);
            var ticketSeg = SafePathSegment(ticket.TicketId);
            relDir = $"{cmpSeg}/nis/{projectSeg}/tickets/{ticketSeg}/monthly-report";

            var webRoot = Path.GetFullPath(_webHostEnvironment.WebRootPath
                ?? Path.Combine(_webHostEnvironment.ContentRootPath, "wwwroot"));
            var candidate = Path.GetFullPath(Path.Combine(webRoot, relDir));
            var rootPrefix = webRoot.EndsWith(Path.DirectorySeparatorChar) ? webRoot : webRoot + Path.DirectorySeparatorChar;
            if (candidate.StartsWith(rootPrefix, StringComparison.Ordinal))
            {
                Directory.CreateDirectory(candidate);
                absDir = candidate;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "NIS monthly report: เตรียมโฟลเดอร์เก็บไฟล์ไม่ได้ (ticket {TicketId})", ticket.TicketId);
        }

        var baseUrl = PublicBaseUrl();
        foreach (var (fileName, ext, content) in files)
        {
            var url = string.Empty;
            if (absDir != null)
            {
                try
                {
                    var storedName = $"{Guid.NewGuid():N}{ext}";
                    System.IO.File.WriteAllBytes(Path.Combine(absDir, storedName), content);
                    url = $"{baseUrl}/{relDir}/{storedName}";
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "NIS monthly report: เก็บไฟล์ไม่ได้ (ticket {TicketId})", ticket.TicketId);
                }
            }
            result.Add(new NisMonthlyReportFileDto { FileName = fileName, FilePath = url, FileSize = content.LongLength });
        }
        return result;
    }
}
