namespace goalongapi.Dtos.Nis;

// ── Shared nested DTOs (match frontend INisContact / INisSalesPM / INisEngineer) ──

public class NisContactDto
{
    public string Name { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
}

public class NisSalesPMDto
{
    public string Name { get; set; } = string.Empty;
    public string? Nickname { get; set; }
    public string? Phone { get; set; }
    /// อีเมลเซลผู้ดูแล — แสดงตามไปทุกหน้า ticket/project (CRM + RN)
    public string? Email { get; set; }
    public string? Role { get; set; }
}

public class NisEngineerDto
{
    public string Name { get; set; } = string.Empty;
    public string? Nickname { get; set; }
    public string? Phone { get; set; }
}

// ── Attachment DTOs (match frontend INisAttachment) ──────────────────────────
// File binary is uploaded separately via the shared /uploadallfile + /movefile
// endpoints; only this metadata is persisted against the project.

public class NisAttachmentDto
{
    public string? Id { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public int Seq { get; set; } = 1;
    public long FileSize { get; set; } = 0;
}

// ── Ticket DTOs ──────────────────────────────────────────────────────────────

public class NisTicketResponseDto
{
    public string Id { get; set; } = string.Empty;
    /// Human-readable code, e.g. TK-BK-0007-01
    public string? Code { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Assignee { get; set; } = "-";
    public string StartDate { get; set; } = string.Empty;
    public string EndDate { get; set; } = string.Empty;
    public string Due { get; set; } = string.Empty;
    public int Pct { get; set; }
    public string? Type { get; set; }
    public string? TicketType { get; set; }
    public string? Priority { get; set; }
    public List<string>? Tags { get; set; }
    /// รายละเอียดงานที่ระบุก่อนมอบหมาย
    public string? WorkDetail { get; set; }
    /// Checklist ก่อนมอบหมายงาน
    public List<NisChecklistItemDto> Checklist { get; set; } = new();
    /// วันเวลาที่สร้าง ticket (yyyy-MM-dd HH:mm) — ใช้ทำ badge "มาใหม่" บนบอร์ด
    public string CreatedDate { get; set; } = string.Empty;
    /// วันเวลาที่แก้ไขล่าสุด (yyyy-MM-dd HH:mm) — การมอบหมายงานเขียนค่านี้ทุกครั้ง
    /// แอปช่างใช้เป็นเวลา "เพิ่งได้รับมอบหมาย" สำหรับ badge งานใหม่ (ตั๋วที่ยังไม่กดรับ)
    public string UpdatedDate { get; set; } = string.Empty;
    /// วันเวลาที่ปิดงาน (yyyy-MM-dd HH:mm) — ค่าว่าง = ยังไม่ปิด · ใช้เรียงงานที่ปิดแล้วล่าสุดก่อน
    public string ClosedDate { get; set; } = string.Empty;
    /// วันเวลาที่ช่าง Check-in (yyyy-MM-dd HH:mm) — ค่าว่าง = ยังไม่เช็คอิน
    public string CheckInTime { get; set; } = string.Empty;
    public double? CheckInLat { get; set; }
    public double? CheckInLng { get; set; }
    public string? CheckInLocation { get; set; }
    public string? CheckInBy { get; set; }
    /// วันเวลาที่ช่าง Check-out (yyyy-MM-dd HH:mm) — ค่าว่าง = ยังไม่เช็คเอาท์
    public string CheckOutTime { get; set; } = string.Empty;
    public double? CheckOutLat { get; set; }
    public double? CheckOutLng { get; set; }
    public string? CheckOutLocation { get; set; }
    public string? CheckOutBy { get; set; }
    /// เลขเคส helpdesk (Problem.ProblemId) ที่เปิดตั๋วนี้ — ใช้กับตั๋ว MA Onsite ของโครงการ Accident
    public string? SourceProblemId { get; set; }
    /// ตั๋วนี้ถูกเปิดเกินโควตา Onsite Accident (ผู้ใช้ยืนยันเปิดต่อ)
    public bool OverQuota { get; set; }
    /// LINE userId / OA id ของลูกค้าที่แจ้งเคส (ตั๋วที่เปิดจาก helpdesk) — null = ไม่มี
    public string? CustomerLineUserId { get; set; }
    public string? CustomerOaLineId { get; set; }
    /// เหตุผลที่ SM ปิดตั๋วเอง (PUT tickets/{id}/close) — null = ปิดตาม flow ปกติของช่าง
    public string? CloseReason { get; set; }
    /// SM ผู้ปิดตั๋ว — null = ปิดตาม flow ปกติ
    public string? ClosedBy { get; set; }
    /// ไฟล์แนบระดับตั๋ว (NisTicketFile) — ว่าง = ไม่มี
    public List<NisAttachmentDto> Files { get; set; } = new();
    /// งานติดตั้งหลายวัน: id ใบหลักของใบรายวัน — null = ไม่ใช่ใบรายวัน
    public string? ParentTicketId { get; set; }
    /// ลำดับวันของใบรายวัน (1..N)
    public int? DaySeq { get; set; }
    /// ใบหลักเท่านั้น: จำนวนใบรายวัน (ไม่นับวันที่ยกเลิก) · null = ไม่ใช่ใบหลัก
    /// เติมเฉพาะ response ระดับโครงการ (GET/POST/PUT projects)
    public int? DayCount { get; set; }
    /// ใบหลักเท่านั้น: จำนวนใบรายวันที่ปิดแล้ว
    public int? DaysClosed { get; set; }
}

/// แก้ไขข้อมูลหลักของตั๋วโดย Service Manager (PUT api/nis/tickets/{id}) — ส่งเฉพาะ field ที่แก้ (null = ไม่แก้)
/// ตั๋วที่ช่างเริ่มงานแล้วแก้ Type ไม่ได้ (409 TICKET_TYPE_LOCKED) · ตั๋วปิดแล้วแก้ไม่ได้ (409 TICKET_CLOSED)
public class NisTicketEditDto
{
    public string? Title { get; set; }
    public string? Type { get; set; }
    public string? Priority { get; set; }
    /// yyyy-MM-dd
    public string? Due { get; set; }
    public string? CmpId { get; set; }
    public string? UpdatedBy { get; set; }
}

/// SM ปิดตั๋วเอง (PUT api/nis/tickets/{id}/close) — Note บังคับ อย่างน้อย 5 ตัวอักษร
public class NisTicketManagerCloseDto
{
    public string? Reason { get; set; }
    public string? Note { get; set; }
    public string? CmpId { get; set; }
    public string? ClosedBy { get; set; }
}

/// ลบตั๋ว (DELETE api/nis/tickets/{id}) — Reason บังคับ อย่างน้อย 5 ตัวอักษร
public class NisTicketDeleteDto
{
    public string? Reason { get; set; }
    public string? CmpId { get; set; }
    public string? DeletedBy { get; set; }
}

/// รายการ checklist หนึ่งข้อ (ก่อนมอบหมายงาน)
public class NisChecklistItemDto
{
    public string Id { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public bool Done { get; set; }
    /// งานติดตั้งหลายวัน: ข้อนี้เสร็จในวันที่เท่าไร (NisTicket.DaySeq) · null = ยังไม่เสร็จ / ตั๋วปกติ
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? DoneDay { get; set; }
}

/// อัปเดตรายละเอียดงาน + checklist ของ ticket (ก่อนมอบหมาย)
public class NisTicketTaskUpdateDto
{
    public string? WorkDetail { get; set; }
    public List<NisChecklistItemDto> Checklist { get; set; } = new();
    public string? CmpId { get; set; }
    public string? UpdatedBy { get; set; }
}

public class NisTicketCreateDto
{
    public string Title { get; set; } = string.Empty;
    public string Status { get; set; } = "Open";
    public string Assignee { get; set; } = "-";
    public string? StartDate { get; set; }
    public string? EndDate { get; set; }
    public string? Due { get; set; }
    public int Pct { get; set; } = 0;
    public string? Type { get; set; }
    public string? Priority { get; set; }
    public List<string>? Tags { get; set; }
    /// Checklist เตรียมไว้ก่อนมอบหมาย (resolve ตาม ticket type + customer ฝั่ง frontend)
    public List<NisChecklistItemDto> Checklist { get; set; } = new();
    public string? CmpId { get; set; }
    /// เลขเคส helpdesk ที่เป็นต้นทาง (ตัดโควตา Onsite Accident จากฟอร์ม Action) — ซ้ำในโครงการเดิม = คืนตั๋วเดิม
    public string? SourceProblemId { get; set; }
    /// true = ผู้ใช้ยืนยันเปิดตั๋ว MA Onsite ทั้งที่โควตา Accident หมดแล้ว (ไม่ส่ง/false → 409 เมื่อหมด)
    public bool AllowOverQuota { get; set; } = false;
    /// Accounts.Username ผู้สร้าง (optional — client เดิมไม่ส่ง)
    public string? CreatedBy { get; set; }
    /// งานติดตั้งหลายวัน (type Install เท่านั้น): 2 วันขึ้นไป = ตั๋วนี้เป็นใบหลัก + แตกใบรายวันตามรายการ
    /// null / 0-1 รายการ = ตั๋วใบเดียวแบบเดิม
    public List<NisInstallDayInputDto>? InstallDays { get; set; }
}

/// 1 วันของงานติดตั้งหลายวัน
public class NisInstallDayInputDto
{
    /// yyyy-MM-dd
    public string Date { get; set; } = string.Empty;
    /// ชื่อใบ — ว่าง = "{ชื่อใบหลัก} (วันที่ n)"
    public string? Title { get; set; }
}

/// SM เพิ่มวันให้งานติดตั้ง (POST api/nis/tickets/{id}/days)
public class NisInstallDaysAddDto
{
    public List<NisInstallDayInputDto>? Days { get; set; }
    public string? CmpId { get; set; }
    public string? CreatedBy { get; set; }
}

public class NisTicketAssignDto
{
    public string Assignee { get; set; } = string.Empty;
    public string? StartDate { get; set; }
    public string? EndDate { get; set; }
    public string? CmpId { get; set; }

    /// Accounts.Username ของผู้กดมอบหมาย (CRM ส่ง userlogin · RN ส่ง username จาก session)
    /// เก็บลง NisTicket.AssignedBy → ใช้เป็นผู้รับแจ้งเตือนตอนช่างกดรับงาน
    public string? UpdatedBy { get; set; }
}

/// ช่างปฏิเสธงานที่ได้รับมอบหมาย (PUT tickets/{id}/reject) — ถอดเฉพาะชื่อผู้ปฏิเสธ
public class NisTicketRejectDto
{
    /// Username หรือ FullName ของช่างที่ปฏิเสธ
    public string? RejectedBy { get; set; }
    public string? CmpId { get; set; }
}

public class NisTicketStatusDto
{
    public string Status { get; set; } = string.Empty;
    public string? CmpId { get; set; }
    public string? UpdatedBy { get; set; }
}

/// % ความคืบหน้าที่แอปช่างคำนวณเอง (milestone: รับงาน 10 · เช็คอิน 25 · checklist 25→85 · เช็คเอาท์ 90)
public class NisTicketProgressDto
{
    public int Pct { get; set; }
    public string? CmpId { get; set; }
    public string? UpdatedBy { get; set; }
}

/// ช่าง Check-in (PUT tickets/{id}/checkin) — เวลาเช็คอินใช้เวลา server เสมอ (client ส่งแค่พิกัด/สถานที่)
public class NisTicketCheckInDto
{
    public string? CmpId { get; set; }
    /// ผู้เช็คอิน (username หรือ FullName ของช่าง)
    public string? CheckInBy { get; set; }
    /// null = เช็คอินโดยไม่มีพิกัด GPS
    public double? Lat { get; set; }
    public double? Lng { get; set; }
    /// ชื่อสถานที่ที่ช่างยืนเช็คอิน (reverse geocode)
    public string? Location { get; set; }
}

/// ช่าง Check-out จากหน้างาน (RN / CRM) — PUT tickets/{id}/checkout
public class NisTicketCheckOutDto
{
    public string? CmpId { get; set; }
    /// ผู้เช็คเอาท์ (username หรือ FullName ของช่าง)
    public string? CheckOutBy { get; set; }
    /// null = เช็คเอาท์โดยไม่มีพิกัด GPS
    public double? Lat { get; set; }
    public double? Lng { get; set; }
    /// ชื่อสถานที่ที่ช่างยืนเช็คเอาท์ (reverse geocode)
    public string? Location { get; set; }
}

/// ช่างกดรับงาน (accept) จากแอปหน้างาน — Scheduled → In Progress + แจ้งเตือน SM
public class NisTicketAcceptDto
{
    /// FullName ของช่างที่กดรับ (ใช้ยืนยันว่าเป็นผู้รับผิดชอบตั๋ว + แสดงในข้อความแจ้งเตือน)
    public string? AcceptedBy { get; set; }
    public string? CmpId { get; set; }
}

/// Manager decision on a ticket's close-approval request (from the onsite form).
public class NisTicketCloseDto
{
    public bool Approved { get; set; }
    public string? Reason { get; set; }
    public string? CmpId { get; set; }
    public string? ApprovedBy { get; set; }
    public string? RejectedBy { get; set; }
}

// ── Project DTOs ─────────────────────────────────────────────────────────────

public class NisProjectResponseDto
{
    public string Id { get; set; } = string.Empty;
    /// Yearly running number per company, e.g. "NIS-2600001"
    public string? ProjectNo { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Customer { get; set; } = string.Empty;
    public string? CustomerCode { get; set; }
    public string Type { get; set; } = string.Empty;
    public string Priority { get; set; } = string.Empty;
    public int Progress { get; set; }
    public string Status { get; set; } = string.Empty;
    public string StartDate { get; set; } = string.Empty;
    public string EndDate { get; set; } = string.Empty;
    public string Staff { get; set; } = string.Empty;
    public string SoRef { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = new();
    public NisContactDto? Contact { get; set; }
    public NisSalesPMDto? SalesPM { get; set; }
    public NisEngineerDto? Engineer { get; set; }
    public string? Location { get; set; }
    /// วันที่สร้างโครงการ (yyyy-MM-dd HH:mm)
    public string CreatedDate { get; set; } = string.Empty;
    /// เงื่อนไขบริการ (สัญญา) ที่เลือกตอนสร้างโครงการ — null สำหรับโครงการเก่า
    public NisServiceConditionsDto? ServiceConditions { get; set; }
    /// โควตา Onsite Accident ทั้งสัญญา (null = ไม่ใช่โครงการเคส Accident)
    public NisOnsiteQuotaDto? OnsiteQuota { get; set; }
    /// NisEquipment.Id ที่เลือกไว้ตอนสร้างโครงการ (PM) — ว่าง = ไม่ได้เลือก/โครงการเก่า
    public List<string> EquipmentIds { get; set; } = new();
    public List<NisTicketResponseDto> Tickets { get; set; } = new();
    public List<NisAttachmentDto> Attachments { get; set; } = new();
}

/// โควตา Onsite ของโครงการเคส Accident — นับทั้งสัญญาตามระยะโครงการ ไม่รีเซ็ตรายปี
/// quota = onsitePerYear × serviceYears · used = จำนวนตั๋ว MA Onsite ในโครงการ · remaining ติดลบได้ (เปิดเกินโควตา)
public class NisOnsiteQuotaDto
{
    public int Quota { get; set; }
    /// ตั๋ว MA Onsite ทั้งหมดของโครงการ — รวมตั๋ว 'Waiting Approval' (ตัดโควตาทันทีตอนขอ)
    public int Used { get; set; }
    public int Remaining { get; set; }
    /// จำนวนใน Used ที่ยังรอ SM อนุมัติ (ตั๋วสถานะ 'Waiting Approval') — UI แสดง "รออนุมัติ n"
    public int WaitingApproval { get; set; }
}

/// เงื่อนไขบริการของโครงการ (สัญญา) — เก็บเป็น JSON บน NisProject.ServiceConditionsJson
public class NisServiceConditionsDto
{
    public string ServiceYears { get; set; } = string.Empty;
    public string OnsitePerYear { get; set; } = string.Empty;
    public string PmPerYear { get; set; } = string.Empty;
    public string Sla { get; set; } = string.Empty;
    public string ServiceReplacement { get; set; } = string.Empty;
    public string RemoteBackup { get; set; } = string.Empty;
    public string MonthlyReport { get; set; } = string.Empty;
    public string MonthlyReportDay { get; set; } = string.Empty;
    public string DeliveryType { get; set; } = string.Empty;
    public string DeliveryBy { get; set; } = string.Empty;
    /// เคส Accident — ไม่สร้างตั๋ว onsite ล่วงหน้า (SM เปิดตั๋วเองเมื่อมีเหตุ)
    public bool OnsiteAccident { get; set; } = false;
    /// งาน Implement: จำนวนวันติดตั้ง — ว่าง/"1" = ใบติดตั้งใบเดียวแบบเดิม
    public string InstallDays { get; set; } = string.Empty;
    /// งาน Implement: วันเริ่มติดตั้ง (yyyy-MM-dd)
    public string InstallStartDate { get; set; } = string.Empty;
}

public class NisProjectCreateDto
{
    public string Name { get; set; } = string.Empty;
    public string Customer { get; set; } = string.Empty;
    public string CustomerCode { get; set; } = string.Empty;
    public string Type { get; set; } = "Implement";
    public string Priority { get; set; } = "Medium";
    public int Progress { get; set; } = 0;
    public string Status { get; set; } = "Active";
    public string? StartDate { get; set; }
    public string? EndDate { get; set; }
    public string Staff { get; set; } = string.Empty;
    public string SoRef { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = new();
    public NisContactDto? Contact { get; set; }
    public NisSalesPMDto? SalesPM { get; set; }
    public NisEngineerDto? Engineer { get; set; }
    public string? Location { get; set; }
    /// เงื่อนไขบริการ (สัญญา) — client เก่าไม่ส่งได้ (null = ไม่บันทึก)
    public NisServiceConditionsDto? ServiceConditions { get; set; }
    /// NisEquipment.Id ที่เลือกไว้ตอนสร้างโครงการ (PM) — client เก่าไม่ส่งได้
    public List<string> EquipmentIds { get; set; } = new();
    public List<NisTicketCreateDto> Tickets { get; set; } = new();
    public string? CmpId { get; set; }
    public string? CreatedBy { get; set; }
}

/// <summary>
/// Partial update for an existing NIS project. Only non-null fields are applied,
/// so the client can PUT just the changed field (e.g. Location) without resending
/// the whole project. Matches frontend updateNisProjectLocation.
/// </summary>
public class NisProjectUpdateDto
{
    public string? Location { get; set; }

    // ── ช่องจาก wizard โหมดแก้ไข — null = ไม่แก้ · ส่งช่องใดช่องหนึ่งมา ต้องเป็น role mng ──
    public string? Name { get; set; }
    /// แก้ได้เมื่อยังไม่มีตั๋วเริ่มงาน/ปิดงาน (409 PROJECT_FIELD_LOCKED)
    public string? Customer { get; set; }
    public string? CustomerCode { get; set; }
    public string? SoRef { get; set; }
    /// แก้ได้เมื่อโครงการยังไม่มีตั๋ว (409 PROJECT_FIELD_LOCKED)
    public string? Type { get; set; }
    public string? Priority { get; set; }
    public string? StartDate { get; set; }
    public string? EndDate { get; set; }
    public string? Staff { get; set; }
    public List<string>? Tags { get; set; }
    public NisContactDto? Contact { get; set; }
    public NisSalesPMDto? SalesPM { get; set; }
    public NisEngineerDto? Engineer { get; set; }
    /// ลดโควตา Onsite Incident case ต่ำกว่าที่ใช้ไปแล้วไม่ได้ (409 ONSITE_QUOTA_BELOW_USED)
    public NisServiceConditionsDto? ServiceConditions { get; set; }
    public List<string>? EquipmentIds { get; set; }
    /// checklist ใหม่ต่อประเภทตั๋ว (key = NisTicket.Type) — เขียนทับเฉพาะตั๋วที่ยังไม่เริ่มงาน
    public Dictionary<string, List<NisChecklistItemDto>>? TicketChecklists { get; set; }

    /// true เมื่อ body มีช่องของ wizard โหมดแก้ไข (ไม่ใช่แก้ Location อย่างเดียวจากหน้ารายการ)
    public bool HasEditFields() =>
        Name != null || Customer != null || CustomerCode != null || SoRef != null || Type != null
        || Priority != null || StartDate != null || EndDate != null || Staff != null || Tags != null
        || Contact != null || SalesPM != null || Engineer != null || ServiceConditions != null
        || EquipmentIds != null || TicketChecklists != null;

    public string? CmpId { get; set; }
    public string? UpdatedBy { get; set; }
}

// ── System Config DTOs ───────────────────────────────────────────────────────

public class NisWarningDaysDto
{
    public int Service { get; set; } = 60;
    public int Product { get; set; } = 30;
}

/// Template อีเมลของระบบ NIS — Id เป็นคีย์คงที่ที่ฝั่ง client ใช้ค้นหา (เช่น "close-job")
public class NisEmailTemplateDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    /// HTML body — ใส่ตัวแปรรูปแบบ [TK_NUMBER] ได้
    public string Body { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

/// ลายเซ็นอีเมล — ชื่อ/ตำแหน่ง/มือถือ ปล่อยว่างได้เมื่อ UseLoginName = true (client เติมจากผู้ล็อกอิน)
public class NisEmailSignatureDto
{
    public bool Enabled { get; set; } = true;
    public bool UseLoginName { get; set; } = true;
    public string SenderName { get; set; } = string.Empty;
    public string Position { get; set; } = string.Empty;
    public string Mobile { get; set; } = string.Empty;
    public string CompanyNameTh { get; set; } = string.Empty;
    public string CompanyNameEn { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Website { get; set; } = string.Empty;
    public string LogoUrl { get; set; } = string.Empty;
    public string QrUrl { get; set; } = string.Empty;
}

/// ตัวเลือกแบบ value/label สำหรับ select (deliveryType ฯลฯ)
public class NisOptionItemDto
{
    public string Value { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
}

/// ค่า default ของฟอร์มเงื่อนไขในหน้า New Project
/// quota ตั้งต้นเป็น "ไม่มี" ("0") ทั้งหมด — ผู้ใช้เลือกเองตามสัญญา ระบบไม่ auto ตั๋วให้โดยปริยาย
/// (ต้องตรงกับ NIS_DEFAULT_SERVICE_CONDITION_OPTIONS.defaults ฝั่ง CRM)
public class NisServiceCondDefaultsDto
{
    public string ServiceYears { get; set; } = "1";
    public string OnsitePerYear { get; set; } = "0";
    public string PmPerYear { get; set; } = "0";
    public string Sla { get; set; } = "8x5xNBD";
    public string ServiceReplacement { get; set; } = "company";
    public string RemoteBackup { get; set; } = "0";
    public string MonthlyReport { get; set; } = "0";
    public string MonthlyReportDay { get; set; } = "5";
    public string DeliveryType { get; set; } = "onsite_install";
    public string DeliveryBy { get; set; } = "nis_team";
    /// ค่าเริ่มต้นของ checkbox "เคส Accident" ใน wizard สร้างโครงการ
    public bool OnsiteAccident { get; set; } = false;
}

/// คลัง WMS (mWareHouse.WareHouseId) ที่ใช้กับการเบิกของหน้างาน — JSON บน NisSystemConfig.StockWarehousesJson.
/// default ตรงกับคลังจริงของ NIS: 1 = สินค้าสำหรับขาย, 2 = Spare ลูกค้า, 2600002 = ของใน Stock
public class NisStockWarehousesDto
{
    /// คลัง 1 สินค้าสำหรับขาย — นำของออกได้เฉพาะตามรายการสินค้าของโครงการ Implement
    public int SaleWhId { get; set; } = 1;
    /// คลัง 2 Spare ลูกค้า — ช่างเบิกเองได้
    public int SpareWhId { get; set; } = 2;
    /// คลัง 3 ของใน Stock (อุปกรณ์ปฏิบัติงาน) — ช่างเบิกเองได้
    public int StockWhId { get; set; } = 2600002;
}

/// ตัวเลือกเงื่อนไขงานของ wizard สร้างโครงการ — JSON บน NisSystemConfig.ServiceConditionOptionsJson
public class NisServiceConditionOptionsDto
{
    public List<string> ServiceYears { get; set; } = new();
    public List<string> OnsitePerYearImplement { get; set; } = new();
    public List<string> OnsitePerYearMa { get; set; } = new();
    public List<string> PmPerYearImplement { get; set; } = new();
    public List<string> PmPerYearMa { get; set; } = new();
    public List<string> RemoteBackupImplement { get; set; } = new();
    public List<string> RemoteBackupMa { get; set; } = new();
    public List<string> MonthlyReport { get; set; } = new();
    public List<NisOptionItemDto> ServiceReplacement { get; set; } = new();
    public List<NisOptionItemDto> DeliveryType { get; set; } = new();
    public List<NisOptionItemDto> DeliveryBy { get; set; } = new();
    public NisServiceCondDefaultsDto Defaults { get; set; } = new();
}

public class NisSystemConfigResponseDto
{
    public List<string> JobTypes { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    public List<string> ImplementChecklist { get; set; } = new();
    public List<string> MaChecklist { get; set; } = new();
    public List<string> PmChecklist { get; set; } = new();
    /// checklist มาตรฐานตามประเภท ticket — ticketType → items
    public Dictionary<string, List<string>> ChecklistByTicketType { get; set; } = new();
    /// checklist เฉพาะลูกค้า — customerCode → (ticketType → items)
    public Dictionary<string, Dictionary<string, List<string>>> ChecklistByCustomer { get; set; } = new();
    public List<string> SlaOptions { get; set; } = new();
    public NisWarningDaysDto WarningDays { get; set; } = new();
    /// template อีเมลของระบบ (ปิดงาน / ใบเสนอราคา / ต่ออายุ MA / รับงาน)
    public List<NisEmailTemplateDto> EmailTemplates { get; set; } = new();
    /// ลายเซ็นที่ต่อท้าย body ของทุก template
    public NisEmailSignatureDto EmailSignature { get; set; } = new();
    /// ตัวเลือกเงื่อนไขงานของ wizard สร้างโครงการ — GET เติม default เสมอ
    public NisServiceConditionOptionsDto ServiceConditionOptions { get; set; } = new();
    /// คลังที่ใช้กับการเบิกของหน้างาน — GET เติม default เสมอ
    public NisStockWarehousesDto StockWarehouses { get; set; } = new();
}

public class NisSystemConfigSaveDto
{
    public List<string> JobTypes { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    public List<string> ImplementChecklist { get; set; } = new();
    public List<string> MaChecklist { get; set; } = new();
    public List<string> PmChecklist { get; set; } = new();
    /// checklist มาตรฐานตามประเภท ticket — ticketType → items
    public Dictionary<string, List<string>> ChecklistByTicketType { get; set; } = new();
    /// checklist เฉพาะลูกค้า — customerCode → (ticketType → items)
    public Dictionary<string, Dictionary<string, List<string>>> ChecklistByCustomer { get; set; } = new();
    public List<string> SlaOptions { get; set; } = new();
    public NisWarningDaysDto WarningDays { get; set; } = new();
    /// template อีเมลของระบบ (ปิดงาน / ใบเสนอราคา / ต่ออายุ MA / รับงาน)
    public List<NisEmailTemplateDto> EmailTemplates { get; set; } = new();
    /// ลายเซ็นที่ต่อท้าย body ของทุก template
    public NisEmailSignatureDto EmailSignature { get; set; } = new();
    /// nullable โดยตั้งใจ — client เก่าที่ PUT โดยไม่มี field นี้ต้องไม่ลบค่าที่บันทึกไว้ (null-preserve)
    public NisServiceConditionOptionsDto? ServiceConditionOptions { get; set; }
    /// nullable โดยตั้งใจ (null-preserve) — client เก่าไม่ส่ง field นี้
    public NisStockWarehousesDto? StockWarehouses { get; set; }
    public string CmpId { get; set; } = string.Empty;
    public string UpdatedBy { get; set; } = string.Empty;
}

// ── Sales Order DTOs ─────────────────────────────────────────────────────────

public class NisSalesOrderResponseDto
{
    public string Id { get; set; } = string.Empty;
    public string QuoteRef { get; set; } = string.Empty;
    public string Customer { get; set; } = string.Empty;
    public string Date { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public decimal Value { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Project { get; set; }
    public string? PoNumber { get; set; }
    public string? PoDate { get; set; }
    public string? SalesName { get; set; }
}

// ── Pending Request DTOs (Staff "open ticket" request → manager approve/reject) ──

public class NisPendingRequestResponseDto
{
    public string Id { get; set; } = string.Empty;
    public string RequestedBy { get; set; } = string.Empty;
    /// Accounts.FullName ของผู้ขอ (RequestedBy อาจเป็น Username/email) — null ถ้าหาไม่เจอ
    public string? RequestedByName { get; set; }
    /// Accounts.imgPath ของผู้ขอ (relative — client ต่อ /images/ เอง) — null ถ้าไม่มีรูป
    public string? RequestedByImgPath { get; set; }
    public string Title { get; set; } = string.Empty;
    public string TicketType { get; set; } = string.Empty;
    public string Due { get; set; } = string.Empty;
    public string ProjectId { get; set; } = string.Empty;
    public string? Location { get; set; }
    public string? Detail { get; set; }
    public bool NoOnsite { get; set; }
    public bool SkipSignature { get; set; }
    public bool RequireCloseApproval { get; set; }
    public string? RequestTime { get; set; }
    public string? SupportMethod { get; set; }
    public string? ParentTicketId { get; set; }
    /// Pending | Approved | Rejected
    public string? Status { get; set; }

    // ── คำขอจากเคส helpdesk ("เปิดเคส Onsite") — null/ว่างสำหรับคำขอแบบเดิม ──
    /// เลขเคส helpdesk ต้นทาง
    public string? SourceProblemId { get; set; }
    public string? CustomerCode { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerLineUserId { get; set; }
    public string? CustomerOaLineId { get; set; }
    public bool AllowOverQuota { get; set; }
    public string? Priority { get; set; }
    /// ตั๋วที่ผูกกับคำขอ — คำขอจาก helpdesk มีตั้งแต่สร้าง ('Waiting Approval') · คำขอเดิมมีหลังอนุมัติ
    public string? CreatedTicketId { get; set; }
    public string? CreatedTicketCode { get; set; }
    public string? ApprovedBy { get; set; }
    public string? RejectedBy { get; set; }
    public string? RejectReason { get; set; }
    /// ไฟล์แนบของตั๋วที่ผูก (NisTicketFile)
    public List<NisAttachmentDto> Attachments { get; set; } = new();
    /// โควตา Onsite Accident ของโครงการ ณ ตอนอ่าน (null = โครงการไม่ใช่เคส Accident / ไม่มีโครงการ)
    public NisOnsiteQuotaDto? OnsiteQuota { get; set; }
    /// ตั๋วที่ผูกถูกเปิดเกินโควตา
    public bool OverQuota { get; set; }
}

public class NisPendingRequestCreateDto
{
    public string Title { get; set; } = string.Empty;
    public string TicketType { get; set; } = string.Empty;
    public string SupportMethod { get; set; } = string.Empty;
    public string? ProjectId { get; set; }
    public string? Location { get; set; }
    public string Due { get; set; } = string.Empty;
    public string? Detail { get; set; }
    public string? CmpId { get; set; }
    public string? RequestedBy { get; set; }

    // ── เปิดเคส Onsite จาก helpdesk — ส่ง SourceProblemId แล้ว backend สร้างตั๋ว 'Waiting Approval' ทันที ──
    /// เลขเคส helpdesk (STProblem.ProblemId) · มีค่า = โหมด helpdesk (ProjectId บังคับ, TicketType ต้องเป็น 'MA Onsite')
    public string? SourceProblemId { get; set; }
    public string? CustomerCode { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerLineUserId { get; set; }
    public string? CustomerOaLineId { get; set; }
    /// true = ผู้ขอยืนยันเปิดเกินโควตา Onsite Accident (ไม่ส่ง/false → 409 ONSITE_QUOTA_EXCEEDED เมื่อหมด)
    public bool AllowOverQuota { get; set; } = false;
    /// High | Medium | Low (ว่าง = ใช้ของโครงการ)
    public string? Priority { get; set; }
    /// Checklist ของตั๋ว (resolve ตาม ticket type + ลูกค้า ฝั่ง frontend เหมือน wizard สร้างโครงการ)
    public List<NisChecklistItemDto> Checklist { get; set; } = new();
    /// ไฟล์แนบ (metadata — ตัวไฟล์ upload ผ่าน /uploadallfile + /movefile แล้ว)
    public List<NisAttachmentDto> Attachments { get; set; } = new();
}

public class NisApprovePendingDto
{
    public string SupportMethod { get; set; } = string.Empty;
    public string? Location { get; set; }
    public bool NoOnsite { get; set; }
    public bool SkipSignature { get; set; }
    /// Engineer the created ticket is assigned to. "-" leaves it unassigned.
    public string Assignee { get; set; } = "-";
    public string? StartDate { get; set; }
    public string? EndDate { get; set; }
    public string? CmpId { get; set; }
    public string? ApprovedBy { get; set; }

    // ── SM แก้รายละเอียดคำขอได้ตอนอนุมัติ (optional — client เดิมไม่ส่ง = คงค่าเดิม) ──
    /// หัวข้องาน (ว่าง = คงเดิม)
    public string? Title { get; set; }
    /// รายละเอียด (null = คงเดิม, "" = ล้าง)
    public string? Detail { get; set; }
    /// วันครบกำหนด yyyy-MM-dd (ว่าง = คงเดิม)
    public string? Due { get; set; }
    /// ไฟล์แนบที่ SM เพิ่มตอนอนุมัติ — ต่อท้ายไฟล์เดิมของตั๋ว (upload ไปแล้วที่ {cmpId}/nis/{projectNo}/tickets)
    public List<NisAttachmentDto>? Attachments { get; set; }
}

public class NisRejectPendingDto
{
    public string? CmpId { get; set; }
    public string? RejectedBy { get; set; }
    /// เหตุผลที่ปฏิเสธ (optional — client เดิมไม่ส่ง)
    public string? Reason { get; set; }
}

// ── Customer directory DTOs (Service Board → Customer tab) ───────────────────
// Matches frontend INisBoardCustomer / INisCustomerContact / INisCustomerLocation.

public class NisCustomerContactDto
{
    public string Name { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
}

public class NisCustomerLocationDto
{
    public string Label { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public List<string> AssignedStaff { get; set; } = new();
    /// "lat,lon"
    public string? Coordinates { get; set; }
    /// Google Maps link (mCustomerLocations.LocationURL)
    public string? LocationUrl { get; set; }
}

/// Save payload for the Customer tab — writes contacts (dbo.Contact) + locations
/// (msb.mCustomerLocations) for an existing master customer. Does NOT touch
/// msb.mCustomer or mCustomerAssignEmp.
public class NisCustomerSaveDto
{
    /// CustomerCode of the (already existing) master customer.
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? TaxId { get; set; }
    /// null = ไม่แตะผู้ติดต่อ (dbo.Contact) เลย — ใช้ตอนบันทึกเฉพาะสถานที่
    /// ส่ง list มา = แทนที่ผู้ติดต่อทั้งชุดตามเดิม
    public List<NisCustomerContactDto>? Contacts { get; set; }
    public List<NisCustomerLocationDto> Locations { get; set; } = new();
    public string? Cmpid { get; set; }
    public string? CreatedBy { get; set; }
    public string? UpdatedBy { get; set; }
}

public class NisBoardCustomerDto
{
    /// CustomerCode
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string TaxId { get; set; } = string.Empty;
    /// Customer-level caretakers from msb.mCustomerAssignEmp (→ Account.FullName).
    public List<string> AssignedStaff { get; set; } = new();
    public List<NisCustomerContactDto> Contacts { get; set; } = new();
    public List<NisCustomerLocationDto> Locations { get; set; } = new();
}

// ── Equipment master DTOs (dbo.NisEquipment) — อุปกรณ์ใน Rack ต่อลูกค้า ──────────
// Matches frontend INisEquipment. ผูกกับ customerCode อย่างเดียว ไม่แยกตาม location.

public class NisEquipmentDto
{
    /// null/ว่าง เมื่อเป็นแถวใหม่ที่ยังไม่บันทึก
    public string? Id { get; set; }
    public string RackName { get; set; } = string.Empty;
    /// ที่ตั้งของตู้ — ซ้ำกันทุกแถวของตู้เดียวกัน
    public string RackLocation { get; set; } = string.Empty;
    /// ตำแหน่ง U ในตู้ — null = ไม่ระบุ
    public int? UPosition { get; set; }
    public string DeviceName { get; set; } = string.Empty;
    public string SerialNo { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string Brand { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
}

/// Save payload สำหรับหน้า master — replace-all รายการอุปกรณ์ทั้งชุดของลูกค้ารายนี้
public class NisEquipmentSaveDto
{
    public string? Cmpid { get; set; }
    public string CustomerCode { get; set; } = string.Empty;
    public string? UpdatedBy { get; set; }
    public List<NisEquipmentDto> Items { get; set; } = new();
}

/// ผลลัพธ์ import Excel — เพิ่มเข้าไปในของเดิม (append) ไม่ลบของเก่า
public class NisEquipmentImportResultDto
{
    public int Imported { get; set; }
    public List<NisEquipmentDto> Items { get; set; } = new();
}

/// สรุปจำนวนอุปกรณ์ต่อลูกค้า — ใช้แสดงหน้าแรกของ Equipment Master ว่าลูกค้าเจ้าไหนบันทึกไว้แล้วบ้าง
public class NisEquipmentCustomerSummaryDto
{
    public string CustomerCode { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public int Count { get; set; }
}

// ── Equipment change request DTOs (dbo.NisEquipmentChangeRequest) ──────────────
// ช่างแจ้งแก้ทะเบียนตู้ Rack จากหน้า onsite (PM) → SM อนุมัติใน Service Board
// ทะเบียน NisEquipment ไม่เปลี่ยนจนกว่าจะอนุมัติ

/// แถวคำขอแก้ทะเบียน + ชื่อลูกค้า/รหัสตั๋ว (join ตอนอ่าน)
public class NisEquipmentChangeRequestDto
{
    public string RequestId { get; set; } = string.Empty;
    public string CmpId { get; set; } = string.Empty;
    public string CustomerCode { get; set; } = string.Empty;
    public string? CustomerName { get; set; }
    public string? TicketId { get; set; }
    public string? TicketCode { get; set; }
    public string RackName { get; set; } = string.Empty;
    /// missing_in_registry | not_in_rack | incorrect_info
    public string Reason { get; set; } = string.Empty;
    /// NisEquipment.Id เป้าหมาย — บังคับเมื่อ Reason ≠ missing_in_registry
    public string? EquipmentId { get; set; }
    public string DeviceName { get; set; } = string.Empty;
    public string Brand { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string SerialNo { get; set; } = string.Empty;
    public int? UPosition { get; set; }
    /// ตำแหน่งตู้ (ห้อง/ชั้น) — NisEquipment.RackLocation
    public string RackLocation { get; set; } = string.Empty;
    /// หมายเหตุของอุปกรณ์ — NisEquipment.Note
    public string? EquipmentNote { get; set; }
    /// เหตุผล/รายละเอียดถึงผู้อนุมัติ
    public string Note { get; set; } = string.Empty;
    public string RequestedBy { get; set; } = string.Empty;
    /// Accounts.FullName ของผู้ขอ — null ถ้าหาไม่เจอ
    public string? RequestedByName { get; set; }
    /// Accounts.imgPath ของผู้ขอ (relative — client ต่อ /images/ เอง)
    public string? RequestedByImgPath { get; set; }
    /// Pending | Approved | Rejected
    public string Status { get; set; } = "Pending";
    public string? ApprovedBy { get; set; }
    public string? RejectedBy { get; set; }
    public string? RejectReason { get; set; }
    public DateTime CreatedDate { get; set; }
    public DateTime UpdatedDate { get; set; }
}

/// Payload POST api/nis/equipment-change-requests
public class NisEquipmentChangeRequestCreateDto
{
    public string? CmpId { get; set; }
    public string CustomerCode { get; set; } = string.Empty;
    public string? TicketId { get; set; }
    public string RackName { get; set; } = string.Empty;
    /// missing_in_registry | not_in_rack | incorrect_info
    public string Reason { get; set; } = string.Empty;
    public string? EquipmentId { get; set; }
    public string DeviceName { get; set; } = string.Empty;
    public string Brand { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string SerialNo { get; set; } = string.Empty;
    public int? UPosition { get; set; }
    /// ตำแหน่งตู้ (ห้อง/ชั้น) — NisEquipment.RackLocation
    public string RackLocation { get; set; } = string.Empty;
    /// หมายเหตุของอุปกรณ์ — NisEquipment.Note
    public string? EquipmentNote { get; set; }
    /// เหตุผล/รายละเอียดถึงผู้อนุมัติ
    public string Note { get; set; } = string.Empty;
    public string RequestedBy { get; set; } = string.Empty;
}

/// Payload PUT api/nis/equipment-change-requests/{id}/approve
public class NisEquipmentChangeRequestApproveDto
{
    public string? CmpId { get; set; }
    public string ApprovedBy { get; set; } = string.Empty;
}

/// Payload PUT api/nis/equipment-change-requests/{id}/reject
public class NisEquipmentChangeRequestRejectDto
{
    public string? CmpId { get; set; }
    public string RejectedBy { get; set; } = string.Empty;
    public string? RejectReason { get; set; }
}

// ── Stock transfer request DTOs (dbo.NisStockTransferRequest) ──────────────────
// ช่างขอโยกย้ายคลังจากหน้าเบิกของ → SM โยกผ่าน WMS แล้วกด "โยกแล้ว" / "ปฏิเสธ"

/// แถวคำขอโยกย้ายคลัง + รหัสตั๋ว/ลูกค้า (join ตอนอ่าน)
public class NisStockTransferRequestDto
{
    public string RequestId { get; set; } = string.Empty;
    public string CmpId { get; set; } = string.Empty;
    public string? TicketId { get; set; }
    public string? TicketCode { get; set; }
    public string? CustomerName { get; set; }
    public string ProdCode { get; set; } = string.Empty;
    public string ProdName { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;
    public decimal Qty { get; set; }
    /// mWareHouse.WareHouseId ปลายทาง
    public int ToWhId { get; set; }
    public string Note { get; set; } = string.Empty;
    public string RequestedBy { get; set; } = string.Empty;
    /// Accounts.FullName ของผู้ขอ — null ถ้าหาไม่เจอ
    public string? RequestedByName { get; set; }
    /// Pending | Done | Rejected
    public string Status { get; set; } = "Pending";
    public string? HandledBy { get; set; }
    public string? TransferDocNo { get; set; }
    public string? RejectReason { get; set; }
    public DateTime CreatedDate { get; set; }
    public DateTime UpdatedDate { get; set; }
}

/// Payload POST api/nis/stock-transfer-requests
public class NisStockTransferRequestCreateDto
{
    public string? CmpId { get; set; }
    public string? TicketId { get; set; }
    public string ProdCode { get; set; } = string.Empty;
    public string ProdName { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;
    public decimal Qty { get; set; }
    public int ToWhId { get; set; }
    public string Note { get; set; } = string.Empty;
    public string RequestedBy { get; set; } = string.Empty;
}

/// Payload PUT api/nis/stock-transfer-requests/{id}/done
public class NisStockTransferRequestDoneDto
{
    public string? CmpId { get; set; }
    public string HandledBy { get; set; } = string.Empty;
    /// เลขใบโอนย้ายคลังใน WMS — optional
    public string? TransferDocNo { get; set; }
}

/// Payload PUT api/nis/stock-transfer-requests/{id}/reject
public class NisStockTransferRequestRejectDto
{
    public string? CmpId { get; set; }
    public string HandledBy { get; set; } = string.Empty;
    public string? RejectReason { get; set; }
}

// ── Project item DTOs (dbo.NisProjectItem) ─────────────────────────────────────
// รายการสินค้าขายของโครงการ (จาก SO) — งาน Implement นำของออกจากคลัง 1 ได้ไม่เกิน Qty

/// รายการสินค้า 1 บรรทัด + คงเหลือที่นำออกได้
public class NisProjectItemDto
{
    public string Id { get; set; } = string.Empty;
    public string SoNo { get; set; } = string.Empty;
    public string ProdCode { get; set; } = string.Empty;
    public string ProdName { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;
    public decimal Qty { get; set; }
    public decimal QtyIssued { get; set; }
    /// Qty − QtyIssued (ไม่ต่ำกว่า 0)
    public decimal QtyRemaining { get; set; }
}

/// ผล sync รายการจาก SO
public class NisProjectItemSyncResultDto
{
    public List<NisProjectItemDto> Items { get; set; } = new();
    /// เลข SO ใน SoRef ที่หารายการไม่เจอ (ยังไม่มี / ถูกลบ / ไม่มีสิทธิ์เห็น)
    public List<string> MissingSoNos { get; set; } = new();
}

/// 1 บรรทัดที่นำออก (qty ติดลบ = คืนยอด เช่น สร้างใบเบิกไม่สำเร็จ)
public class NisProjectItemIssueLineDto
{
    public string ItemId { get; set; } = string.Empty;
    public decimal Qty { get; set; }
    public string? IssueDocNo { get; set; }
}

/// Payload PUT api/nis/projects/{id}/items/issued
public class NisProjectItemIssueDto
{
    public string? CmpId { get; set; }
    public string? TicketId { get; set; }
    public string UpdatedBy { get; set; } = string.Empty;
    public List<NisProjectItemIssueLineDto> Lines { get; set; } = new();
}
