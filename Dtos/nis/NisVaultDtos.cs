namespace goalongapi.Dtos.Nis;

// DTO ของ api/nis/vault — frontend คู่กันอยู่ที่ go-crm-24v4 src/types/nis/vault.ts (เปลี่ยนช่องต้องแก้ทั้งสองฝั่ง)
// ไม่มี DTO ขาออกตัวใดมีรหัสผ่าน ยกเว้น NisVaultRevealDto ซึ่งออกจาก endpoint reveal เท่านั้น

/// <summary>สถานะคลังของผู้ใช้ที่เรียก — หน้าแรกใช้ตัดสินว่าจะพาไปตั้ง key pass / ปลดล็อก / เปิด 2FA หรือเข้าใช้ได้เลย</summary>
public sealed class NisVaultStatusDto
{
    public bool Configured { get; set; }
    public bool Initialized { get; set; }
    public bool Unlocked { get; set; }
    public DateTimeOffset? UnlockedUntil { get; set; }
    public int AutoLockMinutes { get; set; }
    public bool MfaEnrolled { get; set; }
    public int RecoveryCodesLeft { get; set; }
    public bool IsManager { get; set; }
    public bool IsKeyHolder { get; set; }
    public bool HasAccess { get; set; }
    /// <summary>false = สถานะปลดล็อกอยู่ในเครื่องเดียว (ไม่ได้ตั้ง Redis) ใช้กับหลาย replica ไม่ได้</summary>
    public bool SharedUnlock { get; set; }
}

public sealed class NisVaultKeyPassRequest
{
    public string? KeyPass { get; set; }
}

public sealed class NisVaultChangeKeyPassRequest
{
    public string? Current { get; set; }
    public string? Next { get; set; }
}

public sealed class NisVaultCodeRequest
{
    public string? Code { get; set; }
    /// <summary>totp | recovery_code</summary>
    public string? Method { get; set; }
    /// <summary>reveal | totp</summary>
    public string? Purpose { get; set; }
}

public sealed class NisVaultUsernameRequest
{
    public string? Username { get; set; }
}

public sealed class NisVaultConfirmRequest
{
    /// <summary>ต้องพิมพ์รหัสลูกค้าซ้ำเพื่อยืนยันการทำลายกุญแจ</summary>
    public string? Confirm { get; set; }
    public string? Reason { get; set; }
}

/// <summary>รายการในคลัง (ไม่มีความลับ)</summary>
public sealed class NisVaultItemDto
{
    public Guid Id { get; set; }
    public string CustomerCode { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Site { get; set; } = "";
    public string Host { get; set; } = "";
    public string Protocol { get; set; } = "";
    public int? Port { get; set; }
    public string Username { get; set; } = "";
    public string Note { get; set; } = "";
    public int? RotateDays { get; set; }
    public bool HasPassword { get; set; }
    public DateTimeOffset? PasswordChangedDate { get; set; }
    /// <summary>อายุรหัสเป็นวัน — null เมื่อยังไม่มีรหัส</summary>
    public int? PasswordAgeDays { get; set; }
    /// <summary>ถึงรอบเปลี่ยนรหัสแล้ว (ตาม RotateDays)</summary>
    public bool RotationDue { get; set; }
    public bool HasTotp { get; set; }
    public string TotpBrand { get; set; } = "";
    public bool HasBackupCodes { get; set; }
    public bool CanEdit { get; set; }
    public Guid? EquipmentId { get; set; }
    /// <summary>ข้อมูลจากทะเบียนอุปกรณ์ — null เมื่อไม่ได้ผูก หรือแถวทะเบียนถูกลบไปแล้ว</summary>
    public NisVaultEquipmentInfoDto? Equipment { get; set; }
    /// <summary>ผูกกับทะเบียนไว้ แต่แถวทะเบียนไม่อยู่แล้ว</summary>
    public bool EquipmentMissing { get; set; }
    public string UpdatedBy { get; set; } = "";
    public DateTimeOffset UpdatedDate { get; set; }
}

public sealed class NisVaultEquipmentInfoDto
{
    public Guid Id { get; set; }
    public string DeviceName { get; set; } = "";
    public string Brand { get; set; } = "";
    public string Model { get; set; } = "";
    public string SerialNo { get; set; } = "";
    public string RackName { get; set; } = "";
    public string RackLocation { get; set; } = "";
    public int? UPosition { get; set; }
}

/// <summary>รายละเอียดรายการ + ประวัติรุ่นรหัส (เฉพาะวันที่และผู้เปลี่ยน ไม่มีตัวรหัส)</summary>
public sealed class NisVaultItemDetailDto
{
    public NisVaultItemDto Item { get; set; } = new();
    public List<NisVaultSecretVersionDto> PasswordHistory { get; set; } = [];
    public List<NisVaultLogDto> RecentAccess { get; set; } = [];
    public List<NisVaultAccessDto> Access { get; set; } = [];
}

public sealed class NisVaultSecretVersionDto
{
    public int VersionNo { get; set; }
    public bool IsCurrent { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset CreatedDate { get; set; }
}

/// <summary>สร้าง/แก้ไขรายการ — <c>Password</c> ส่งมาเฉพาะตอนสร้าง (แก้รหัสใช้ endpoint password แยก)</summary>
public sealed class NisVaultItemRequest
{
    public string? CustomerCode { get; set; }
    public string? CustomerName { get; set; }
    public string? Name { get; set; }
    public string? Kind { get; set; }
    public string? Site { get; set; }
    public string? Host { get; set; }
    public string? Protocol { get; set; }
    public int? Port { get; set; }
    public string? Username { get; set; }
    public string? Note { get; set; }
    public Guid? EquipmentId { get; set; }
    public int? RotateDays { get; set; }
    public string? Password { get; set; }
}

public sealed class NisVaultPasswordRequest
{
    public string? Password { get; set; }
    public string? Reason { get; set; }
}

public sealed class NisVaultRevealRequest
{
    public string? Reason { get; set; }
    /// <summary>password | backup_codes</summary>
    public string? Kind { get; set; }
    /// <summary>view | copy — ลง log ต่างกัน</summary>
    public string? Intent { get; set; }
    /// <summary>รุ่นของรหัส — null = รุ่นปัจจุบัน</summary>
    public int? VersionNo { get; set; }
}

/// <summary>ผลจาก reveal — ที่เดียวที่ความลับออกจาก API</summary>
public sealed class NisVaultRevealDto
{
    public string Value { get; set; } = "";
    public int VersionNo { get; set; }
    /// <summary>ให้ frontend ซ่อนค่าเองหลังกี่วินาที</summary>
    public int HideAfterSeconds { get; set; } = 30;
}

public sealed class NisVaultDevice2FaRequest
{
    /// <summary>ยี่ห้อ/ระบบที่ตั้งค่า เช่น synology, qnap, proxmox, aws, m365, firewall</summary>
    public string? Brand { get; set; }
    /// <summary>base32 secret หรือลิงก์ otpauth://</summary>
    public string? Secret { get; set; }
    /// <summary>รหัสสำรองของอุปกรณ์ (บรรทัดละรหัส) — ไม่บังคับ</summary>
    public string? BackupCodes { get; set; }
    /// <summary>รหัส 6 หลักที่อุปกรณ์รับแล้ว — ต้องตรงกับที่คลังคำนวณได้ จึงจะบันทึก</summary>
    public string? VerifyCode { get; set; }
    public string? Reason { get; set; }
}

public sealed class NisVaultTotpPreviewRequest
{
    public string? Secret { get; set; }
}

public sealed class NisVaultTotpDto
{
    public string Code { get; set; } = "";
    public int SecondsLeft { get; set; }
    public int Period { get; set; }
}

public sealed class NisVaultReasonRequest
{
    public string? Reason { get; set; }
}

public sealed class NisVaultLogDto
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    public string Username { get; set; } = "";
    public string Action { get; set; } = "";
    public string Result { get; set; } = "";
    public Guid? ItemId { get; set; }
    public string ItemName { get; set; } = "";
    public string CustomerCode { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Ip { get; set; } = "";
}

public sealed class NisVaultAccessDto
{
    public Guid Id { get; set; }
    public string Username { get; set; } = "";
    public string CustomerCode { get; set; } = "";
    public string AccessLevel { get; set; } = "";
    public string GrantedBy { get; set; } = "";
    public DateTimeOffset CreatedDate { get; set; }
}

public sealed class NisVaultAccessRequest
{
    public string? Username { get; set; }
    /// <summary>รหัสลูกค้า หรือ <c>*</c> = ทุกลูกค้า</summary>
    public string? CustomerCode { get; set; }
    /// <summary>view | edit | keyholder</summary>
    public string? AccessLevel { get; set; }
}

/// <summary>ลูกค้าที่ผู้ใช้เห็นในคลัง + จำนวนรายการ</summary>
public sealed class NisVaultCustomerDto
{
    public string CustomerCode { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public int ItemCount { get; set; }
    public int PendingCount { get; set; }
    public int RotationDueCount { get; set; }
}

public sealed class NisVaultCustomerKeyDto
{
    public string CustomerCode { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public int KeyVersion { get; set; }
    public string Status { get; set; } = "";
    public int ItemCount { get; set; }
    public DateTimeOffset CreatedDate { get; set; }
    public DateTimeOffset? RotatedDate { get; set; }
    public DateTimeOffset? DestroyedDate { get; set; }
    public string? DestroyedBy { get; set; }
}

public sealed class NisVaultKeysDto
{
    public int KeyPassVersion { get; set; }
    public DateTimeOffset KeyPassChangedDate { get; set; }
    public string KeyPassChangedBy { get; set; } = "";
    public List<NisVaultAccessDto> Holders { get; set; } = [];
    public List<NisVaultCustomerKeyDto> CustomerKeys { get; set; } = [];
    public List<NisVaultLogDto> LockHistory { get; set; } = [];
}

/// <summary>อุปกรณ์ในทะเบียนของลูกค้า + จำนวนบัญชีในคลังที่ผูกอยู่ (จอนำเข้าจากทะเบียน)</summary>
public sealed class NisVaultEquipmentRowDto
{
    public Guid Id { get; set; }
    public string DeviceName { get; set; } = "";
    public string Brand { get; set; } = "";
    public string Model { get; set; } = "";
    public string SerialNo { get; set; } = "";
    public string RackName { get; set; } = "";
    public string RackLocation { get; set; } = "";
    public int? UPosition { get; set; }
    public int VaultItemCount { get; set; }
}

public sealed class NisVaultImportRequest
{
    public string? CustomerCode { get; set; }
    public string? CustomerName { get; set; }
    public List<NisVaultImportRow>? Rows { get; set; }
}

public sealed class NisVaultImportRow
{
    public Guid EquipmentId { get; set; }
    public string? Kind { get; set; }
}
