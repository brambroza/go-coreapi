namespace goalongapi.Dtos.Nis;

// ── Equipment inventory DTOs (api/nis/equipment-inventory) ──────────────────
// ทะเบียนอุปกรณ์ (dbo.NisEquipment) พร้อมช่องเครือข่าย / Backup รูปแบบ NIS-AutoBackup
// แยกจาก NisEquipmentDto ของ api/nis/equipment โดยตั้งใจ: endpoint เดิมไม่มี [Authorize]
// จึงห้ามมี IP / platform / ชื่อชุดรหัสอยู่ใน DTO เดิม · Matches frontend INisEquipmentInventory

/// <summary>อุปกรณ์หนึ่งรายการพร้อมช่องเครือข่าย — ช่องกลุ่มหลัง null = ยังไม่เคยกรอก</summary>
public class NisEquipmentInventoryDto
{
    public string Id { get; set; } = string.Empty;
    public string RackName { get; set; } = string.Empty;
    public string RackLocation { get; set; } = string.Empty;
    public int? UPosition { get; set; }
    public string DeviceName { get; set; } = string.Empty;
    public string SerialNo { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string Brand { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;

    public string? SiteCode { get; set; }
    public string? Hostname { get; set; }
    public string? Role { get; set; }
    public int? RackSize { get; set; }
    /// <summary>U บนสุดของอุปกรณ์ที่สูงหลาย U — null = สูง 1U</summary>
    public int? UPositionEnd { get; set; }
    public string? MgmtIp { get; set; }
    public string? Platform { get; set; }
    public string? Protocol { get; set; }
    public int? Port { get; set; }
    /// <summary>ชื่อชุดรหัสผ่าน — ไม่ใช่รหัสผ่าน</summary>
    public string? CredId { get; set; }
    public string? ExtraCommands { get; set; }
    /// <summary>null = ยังไม่ระบุ (ถือเป็น yes)</summary>
    public bool? BackupEnabled { get; set; }
}

/// <summary>ปัญหาหนึ่งจุดของไฟล์นำเข้า — Row = เลขแถวใน Excel (0 = ทั้งไฟล์)</summary>
public class NisEquipmentInventoryImportIssueDto
{
    public int Row { get; set; }
    public string Column { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

/// <summary>
/// ผลของ POST api/nis/equipment-inventory/import
/// Recognized = false → ไม่ใช่ไฟล์รูปแบบ NIS-AutoBackup (CRM ส่งต่อไป import เดิม) · Errors ไม่ว่าง → ไม่มีแถวใดถูกบันทึก
/// </summary>
public class NisEquipmentInventoryImportResultDto
{
    public bool Recognized { get; set; }
    /// <summary>true = ตรวจอย่างเดียว ยังไม่บันทึก</summary>
    public bool ValidateOnly { get; set; }
    /// <summary>true = บันทึกลงทะเบียนแล้ว</summary>
    public bool Saved { get; set; }
    /// <summary>จำนวนแถวอุปกรณ์ที่อ่านได้และผ่านการตรวจ</summary>
    public int Total { get; set; }
    /// <summary>แถวที่จะเพิ่มใหม่ (ชื่ออุปกรณ์ยังไม่มีในทะเบียนของลูกค้านี้)</summary>
    public int ToCreate { get; set; }
    /// <summary>แถวที่จะอัปเดตของเดิม (ชื่ออุปกรณ์ตรงกับในทะเบียน)</summary>
    public int ToUpdate { get; set; }
    public List<NisEquipmentInventoryImportIssueDto> Errors { get; set; } = new();
}
