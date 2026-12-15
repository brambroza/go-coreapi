using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace goalongapi.Models.Nis;

// ── NisOnsiteReport ─────────────────────────────────────────────────────────────
// Stores an onsite service report filed against a NisTicket (NIS Service Portal).
// The ServiceTicket-based onsite flow writes to ServiceTicketSubTaskAction; NIS
// tickets have no such table, so their reports are persisted here.

public class NisOnsiteReport
{
    [Key]
    [MaxLength(50)]
    public string ReportId { get; set; } = Guid.NewGuid().ToString();

    /// NisTicket.TicketId this report belongs to.
    [MaxLength(50)]
    public string NisTicketId { get; set; } = string.Empty;

    [MaxLength(50)]
    public string? TicketCode { get; set; }

    [MaxLength(50)]
    public string? SrNumber { get; set; }

    [MaxLength(50)]
    public string CmpId { get; set; } = string.Empty;

    /// Engineer (userlogin) who filed the report.
    [MaxLength(200)]
    public string? Engineer { get; set; }

    /// Localized check-in/out timestamps as sent by the client (display strings).
    [MaxLength(100)]
    public string? CheckInTime { get; set; }

    [MaxLength(100)]
    public string? CheckOutTime { get; set; }

    [Column(TypeName = "decimal(10,6)")]
    public decimal? CheckInLatitude { get; set; }

    [Column(TypeName = "decimal(10,6)")]
    public decimal? CheckInLongitude { get; set; }

    [Column(TypeName = "decimal(10,6)")]
    public decimal? CheckOutLatitude { get; set; }

    [Column(TypeName = "decimal(10,6)")]
    public decimal? CheckOutLongitude { get; set; }

    // Free-text + JSON blobs (nvarchar(max) — no MaxLength).
    public string? WorkDetail { get; set; }
    public string? IssueDetail { get; set; }
    public string? ChecklistJson { get; set; }
    public string? PmItemsJson { get; set; }
    public string? DamagedProductJson { get; set; }
    public string? SupportCasesJson { get; set; }
    public string? PhotosJson { get; set; }
    /// รูปประกอบ "รายละเอียดปัญหา" (JSON array ของ URL) — null = ไม่มี/ใบเก่า
    public string? IssuePhotosJson { get; set; }
    public string? SignatureImageBase64 { get; set; }

    // รูปเดี่ยวระดับ report (ก่อน/ระหว่าง/หลังงาน) — คนละความหมายกับ NisOnsitePmItemDto.BeforePhoto/
    // AfterPhoto (รูปต่อ PM item ที่เก็บใน PmItemsJson)
    public string? BeforePhoto { get; set; }
    public string? DuringPhoto { get; set; }
    public string? AfterPhoto { get; set; }

    public bool SkipSignature { get; set; }

    // ── Persisted Service Report PDF (client-generated, attached to the closing email) ──
    // The blob itself is written to disk/storage (NisOnsite:ReportPdfDir); only a reference is
    // kept here so the row stays small. Enables resend/audit with the exact file the customer signed.
    /// Storage path (relative to the configured report-pdf directory), null when no PDF was attached.
    [MaxLength(400)]
    public string? ReportPdfPath { get; set; }

    /// Size of the stored PDF in bytes.
    public long? ReportPdfSize { get; set; }

    /// SHA-256 (hex) of the stored PDF — integrity/audit trail.
    [MaxLength(64)]
    public string? ReportPdfSha256 { get; set; }

    /// ข้อมูลอีเมลปิดงานที่ช่างกรอกตอน request-close (JSON ของ NisOnsiteStoredCloseEmailDto) —
    /// เก็บไว้ให้ตอน SM อนุมัติ (close-approve) ส่งอีเมลลูกค้าพร้อม PDF ได้ด้วย code path เดียวกับ onsite/submit
    /// Migration: Database/Migrations/20261019_AddNisOnsiteReportCloseEmail.sql
    public string? CloseEmailJson { get; set; }

    /// เหตุผลที่ SM ตีกลับคำขอปิดงาน (close-reject) — แสดงให้ช่างเห็นตอนตั๋วกลับเป็น In Progress
    [MaxLength(500)]
    public string? RejectReason { get; set; }

    /// reserved (จองเลข SR ก่อน render PDF) | pending_approval | rejected | submitted
    /// | daily (บันทึกงานประจำวันของใบรายวันงานติดตั้ง — ไม่มีเลข SR)
    /// รายการ Service Report แสดงเฉพาะ submitted — reserved/rejected/pending_approval ห้ามโผล่ในลิสต์
    [MaxLength(30)]
    public string Status { get; set; } = "submitted";

    public DateTime CreatedDate { get; set; } = DateTime.Now;
}
