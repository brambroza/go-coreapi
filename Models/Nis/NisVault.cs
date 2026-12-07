using System.ComponentModel.DataAnnotations;

namespace goalongapi.Models.Nis;

// ── NIS Vault ───────────────────────────────────────────────────────────────
// คลังรหัสผ่านอุปกรณ์ IT แยกตามลูกค้า · ตารางสร้างโดย migration 20261204_AddNisVault.sql
// ไม่มี entity ใดเก็บรหัสผ่านหรือ key pass เป็น plaintext — ดู Helpers/NisVaultCrypto.cs

/// <summary>กุญแจหลักของคลังต่อบริษัท — root key ถูกห่อด้วยกุญแจที่ได้จาก key pass กลาง + server key</summary>
public class NisVaultKeyState
{
    [Key, MaxLength(50)]
    public string CmpId { get; set; } = string.Empty;

    public byte[] Salt { get; set; } = [];
    public int ArgonMemoryKb { get; set; }
    public int ArgonIterations { get; set; }
    public int ArgonParallelism { get; set; }
    public byte[] WrappedRootKey { get; set; } = [];
    public int KeyPassVersion { get; set; } = 1;

    /// <summary>จำนวนครั้งที่ใส่ key pass ผิดติดกัน — ครบเพดานแล้วล็อกถึง <see cref="LockedUntil"/></summary>
    public int FailedUnlocks { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }

    [MaxLength(100)]
    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedDate { get; set; } = DateTimeOffset.UtcNow;
    [MaxLength(100)]
    public string UpdatedBy { get; set; } = string.Empty;
    public DateTimeOffset UpdatedDate { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>กุญแจต่อลูกค้า — ห่อด้วย root key · ทำลายแล้ว (<c>WrappedKey = null</c>) รหัสของลูกค้านั้นอ่านไม่ได้อีก</summary>
public class NisVaultCustomerKey
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(50)]
    public string CmpId { get; set; } = string.Empty;
    [MaxLength(50)]
    public string CustomerCode { get; set; } = string.Empty;
    public byte[]? WrappedKey { get; set; }
    public int KeyVersion { get; set; } = 1;
    /// <summary>active | destroyed</summary>
    [MaxLength(20)]
    public string Status { get; set; } = "active";
    public DateTimeOffset CreatedDate { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? RotatedDate { get; set; }
    public DateTimeOffset? DestroyedDate { get; set; }
    [MaxLength(100)]
    public string? DestroyedBy { get; set; }
}

/// <summary>บัญชีหนึ่งบัญชีของอุปกรณ์หนึ่งเครื่อง (หรือบัญชี Cloud/Wi-Fi ที่ไม่ผูกอุปกรณ์)</summary>
public class NisVaultItem
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(50)]
    public string CmpId { get; set; } = string.Empty;
    [MaxLength(50)]
    public string CustomerCode { get; set; } = string.Empty;
    /// <summary>ชื่อลูกค้า ณ ตอนบันทึก — ใช้แสดงในรายการและ log โดยไม่ต้องเรียก SP ลูกค้า</summary>
    [MaxLength(300)]
    public string CustomerName { get; set; } = string.Empty;
    [MaxLength(200)]
    public string Name { get; set; } = string.Empty;
    /// <summary>ค่าใน <see cref="NisVaultKinds.Items"/></summary>
    [MaxLength(30)]
    public string Kind { get; set; } = string.Empty;
    [MaxLength(200)]
    public string Site { get; set; } = string.Empty;
    [MaxLength(300)]
    public string Host { get; set; } = string.Empty;
    [MaxLength(30)]
    public string Protocol { get; set; } = string.Empty;
    public int? Port { get; set; }
    [MaxLength(200)]
    public string Username { get; set; } = string.Empty;
    [MaxLength(1000)]
    public string Note { get; set; } = string.Empty;

    /// <summary>ชี้ไป <see cref="NisEquipment.Id"/> แบบไม่มี FK — แถวทะเบียนถูกลบได้ คลังต้องไม่หายตาม</summary>
    public Guid? EquipmentId { get; set; }

    /// <summary>เตือนเปลี่ยนรหัสทุกกี่วัน — null = ไม่เตือน</summary>
    public int? RotateDays { get; set; }
    public bool HasPassword { get; set; }
    public DateTimeOffset? PasswordChangedDate { get; set; }
    public bool HasTotp { get; set; }
    [MaxLength(50)]
    public string TotpBrand { get; set; } = string.Empty;
    public bool HasBackupCodes { get; set; }
    public bool IsDeleted { get; set; }

    [MaxLength(100)]
    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedDate { get; set; } = DateTimeOffset.UtcNow;
    [MaxLength(100)]
    public string UpdatedBy { get; set; } = string.Empty;
    public DateTimeOffset UpdatedDate { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>ความลับหนึ่งรุ่นของรายการ — เข้ารหัสด้วยกุญแจของตัวเอง (DEK) ซึ่งห่อด้วยกุญแจลูกค้า</summary>
public class NisVaultSecret
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ItemId { get; set; }
    [MaxLength(50)]
    public string CmpId { get; set; } = string.Empty;
    /// <summary>password | totp | backup_codes</summary>
    [MaxLength(20)]
    public string Kind { get; set; } = string.Empty;
    public int VersionNo { get; set; }
    public bool IsCurrent { get; set; }
    public byte[] WrappedDek { get; set; } = [];
    public byte[] CipherText { get; set; } = [];
    public int CustomerKeyVersion { get; set; }
    [MaxLength(100)]
    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedDate { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>สิทธิ์ของผู้ใช้ต่อ ลูกค้า — role <c>mng</c> เห็นทุกลูกค้าโดยไม่ต้องมีแถว</summary>
public class NisVaultAccess
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(50)]
    public string CmpId { get; set; } = string.Empty;
    [MaxLength(100)]
    public string Username { get; set; } = string.Empty;
    /// <summary>รหัสลูกค้า หรือ <c>*</c> = ทุกลูกค้า</summary>
    [MaxLength(50)]
    public string CustomerCode { get; set; } = string.Empty;
    /// <summary>view | edit | keyholder</summary>
    [MaxLength(20)]
    public string AccessLevel { get; set; } = string.Empty;
    [MaxLength(100)]
    public string GrantedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedDate { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>บันทึกการเข้าถึง — เพิ่มได้อย่างเดียว (trigger ในฐานข้อมูลกันแก้/ลบ) · เขียนผ่าน NisVaultAuditService เท่านั้น</summary>
public class NisVaultAccessLog
{
    [Key]
    public long Id { get; set; }
    [MaxLength(50)]
    public string CmpId { get; set; } = string.Empty;
    public DateTimeOffset At { get; set; }
    [MaxLength(100)]
    public string Username { get; set; } = string.Empty;
    [MaxLength(40)]
    public string Action { get; set; } = string.Empty;
    /// <summary>ok | denied</summary>
    [MaxLength(20)]
    public string Result { get; set; } = string.Empty;
    public Guid? ItemId { get; set; }
    [MaxLength(200)]
    public string ItemName { get; set; } = string.Empty;
    [MaxLength(50)]
    public string CustomerCode { get; set; } = string.Empty;
    [MaxLength(300)]
    public string CustomerName { get; set; } = string.Empty;
    [MaxLength(500)]
    public string Reason { get; set; } = string.Empty;
    [MaxLength(500)]
    public string Detail { get; set; } = string.Empty;
    [MaxLength(64)]
    public string Ip { get; set; } = string.Empty;
    [MaxLength(300)]
    public string UserAgent { get; set; } = string.Empty;
    public byte[] PrevHash { get; set; } = [];
    public byte[] RowHash { get; set; } = [];
}

/// <summary>ค่าคงที่ของคลัง — ชุดเดียวกับ frontend (go-crm-24v4 src/types/nis/vault.ts) ห้ามตั้งค่าใหม่ที่ฝั่งเดียว</summary>
public static class NisVaultKinds
{
    /// <summary>ประเภทรายการ</summary>
    public static readonly string[] Items = ["server", "pc", "network", "firewall", "nas", "cloud", "wifi", "database", "other"];

    /// <summary>ชนิดความลับ</summary>
    public const string Password = "password";
    public const string Totp = "totp";
    public const string BackupCodes = "backup_codes";

    /// <summary>ระดับสิทธิ์</summary>
    public const string View = "view";
    public const string Edit = "edit";
    public const string KeyHolder = "keyholder";

    /// <summary>รหัสลูกค้าแทน "ทุกลูกค้า" ในตารางสิทธิ์</summary>
    public const string AllCustomers = "*";

    /// <summary>รหัสลูกค้าของรายการภายในบริษัท (ไม่ใช่ของลูกค้ารายใด)</summary>
    public const string InternalCustomer = "_internal";
}
