using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace goalongapi.Models.Nis;

// ── NisEquipment ────────────────────────────────────────────────────────────
// Master ข้อมูลอุปกรณ์ในตู้ Rack ของลูกค้าแต่ละราย (dbo.NisEquipment) — ผูกกับ
// customerCode อย่างเดียว (ไม่แยกตาม location/สาขา) เลือกใช้ตอนสร้าง NIS Project
// ที่มีเงื่อนไข Preventive Maintenance (pmPerYear > 0)

public class NisEquipment
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [MaxLength(50)]
    public string CmpId { get; set; } = string.Empty;

    [MaxLength(50)]
    public string CustomerCode { get; set; } = string.Empty;

    [MaxLength(200)]
    public string RackName { get; set; } = string.Empty;

    /// ที่ตั้งของตู้ (เช่น "ห้อง IT ชั้น 2") — ซ้ำกันทุกแถวของตู้เดียวกัน (ตู้ = group by RackName)
    [MaxLength(200)]
    public string RackLocation { get; set; } = string.Empty;

    /// ตำแหน่ง U ในตู้ — null = ไม่ระบุ
    public int? UPosition { get; set; }

    [MaxLength(200)]
    public string DeviceName { get; set; } = string.Empty;

    [MaxLength(200)]
    public string SerialNo { get; set; } = string.Empty;

    [MaxLength(200)]
    public string Model { get; set; } = string.Empty;

    [MaxLength(200)]
    public string Brand { get; set; } = string.Empty;

    [MaxLength(1000)]
    public string Note { get; set; } = string.Empty;

    // ── ข้อมูลเครือข่าย / Backup (migration 20261211_AddNisEquipmentInventoryFields) ──
    // รูปแบบไฟล์ NIS-AutoBackup (docs/inventory-example.xlsx) — nullable ทั้งหมด
    // ⚠️ ห้ามใส่ช่องกลุ่มนี้ใน NisEquipmentDto ของ api/nis/equipment (NisController ไม่มี [Authorize])
    //    ส่งออกผ่าน api/nis/equipment-inventory ที่ต้องล็อกอินเท่านั้น

    /// <summary>รหัส site ใต้ลูกค้า (ข้อความ ไม่มี master) — null = ไม่แยก site</summary>
    [MaxLength(50)]
    public string? SiteCode { get; set; }

    /// <summary>ชื่อที่ตั้งในตัวอุปกรณ์ — คนละค่ากับ <see cref="DeviceName"/> (ชื่อที่ NIS ใช้เรียก)</summary>
    [MaxLength(200)]
    public string? Hostname { get; set; }

    /// <summary>ประเภทอุปกรณ์สำหรับจัดกลุ่มรายงาน — แนะนำค่าใน <see cref="NisEquipmentInventoryCatalog.Roles"/> แต่รับค่าอื่นได้</summary>
    [MaxLength(50)]
    public string? Role { get; set; }

    /// <summary>ความสูงของตู้เป็น U (1-60) — ซ้ำกันทุกแถวของตู้เดียวกัน เหมือน <see cref="RackLocation"/></summary>
    public int? RackSize { get; set; }

    /// <summary>
    /// U บนสุดของอุปกรณ์ที่สูงหลาย U — ไฟล์กรอก "5-6" → <see cref="UPosition"/> = 5, UPositionEnd = 6
    /// null = สูง 1U หรือไม่ระบุตำแหน่ง
    /// </summary>
    public int? UPositionEnd { get; set; }

    /// <summary>IP (หรือ hostname) ที่ใช้เข้าจัดการอุปกรณ์</summary>
    [MaxLength(255)]
    public string? MgmtIp { get; set; }

    /// <summary>ชนิดอุปกรณ์ของโปรแกรม backup — ค่าใน <see cref="NisEquipmentInventoryCatalog.Platforms"/></summary>
    [MaxLength(50)]
    public string? Platform { get; set; }

    /// <summary>วิธีเข้าอุปกรณ์ — ค่าใน <see cref="NisEquipmentInventoryCatalog.Protocols"/></summary>
    [MaxLength(10)]
    public string? Protocol { get; set; }

    /// <summary>พอร์ตที่ใช้เข้า — null = ค่ามาตรฐานของ protocol (<see cref="NisEquipmentInventoryCatalog.DefaultPort"/>)</summary>
    public int? Port { get; set; }

    /// <summary>ชื่อชุดรหัสผ่าน (เช่น "cisco-default") — เป็นชื่ออ้างอิงเท่านั้น ห้ามเก็บรหัสผ่านจริง</summary>
    [MaxLength(100)]
    public string? CredId { get; set; }

    /// <summary>คำสั่งเพิ่มเฉพาะเครื่อง คั่นด้วย ; — เฉพาะคำสั่งอ่านค่า (show/display/get)</summary>
    [MaxLength(2000)]
    public string? ExtraCommands { get; set; }

    /// <summary>รวมในการ backup หรือไม่ — null = yes (ค่าเริ่มต้นของไฟล์), false = ข้ามไว้ถาวร</summary>
    public bool? BackupEnabled { get; set; }

    [MaxLength(100)]
    public string CreatedBy { get; set; } = string.Empty;

    public DateTime CreatedDate { get; set; } = DateTime.Now;

    [MaxLength(100)]
    public string UpdatedBy { get; set; } = string.Empty;

    public DateTime UpdatedDate { get; set; } = DateTime.Now;
}

// ── NisEquipmentInventoryCatalog ────────────────────────────────────────────
// ค่าที่รับได้ของช่องเครือข่าย / Backup — ตรงกับ sheet "วิธีกรอก" ของ docs/inventory-example.xlsx
// เพิ่ม platform ใหม่ที่นี่จุดเดียว (CRM ต้อง sync รายการ dropdown ให้ตรง)

/// <summary>ค่าที่รับได้ของช่อง platform / protocol / role ของทะเบียนอุปกรณ์</summary>
public static class NisEquipmentInventoryCatalog
{
    /// <summary>platform → protocol ที่ platform นั้นใช้ได้</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Platforms =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["aruba_cx"] = ["ssh"],
            ["aruba_os"] = ["ssh", "telnet"],
            ["cisco_cbs"] = ["ssh", "telnet"],
            ["cisco_ios"] = ["ssh", "telnet"],
            ["cisco_wlc"] = ["ssh"],
            ["fortinet"] = ["ssh"],
            ["hikvision_nvr"] = ["https", "http"],
            ["hp_comware"] = ["ssh", "telnet"],
            ["mikrotik_routeros"] = ["ssh"],
            ["ruijie_os"] = ["ssh", "telnet"],
            ["synology_dsm"] = ["https", "http"],
            ["tplink_jetstream"] = ["ssh", "telnet"],
            ["tplink_omada_controller"] = ["https"],
        };

    /// <summary>protocol ที่รับได้ทั้งหมด</summary>
    public static readonly string[] Protocols = ["ssh", "telnet", "https", "http"];

    /// <summary>ค่า role ที่แนะนำ (dropdown) — ช่องนี้รับค่าอื่นได้</summary>
    public static readonly string[] Roles =
        ["Core", "Distribution", "Access", "Firewall", "Router", "NVR", "Wireless", "Server"];

    /// <summary>ความสูงตู้สูงสุดที่รับ (U)</summary>
    public const int MaxRackSize = 60;

    /// <summary>คืนพอร์ตมาตรฐานของ protocol — null เมื่อไม่รู้จัก protocol</summary>
    public static int? DefaultPort(string? protocol) => protocol?.Trim().ToLowerInvariant() switch
    {
        "ssh" => 22,
        "telnet" => 23,
        "https" => 443,
        "http" => 80,
        _ => null,
    };
}
