using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using goalongapi.Data;
using goalongapi.Dtos.Nis;
using goalongapi.Helpers;
using goalongapi.Models.Nis;
using Microsoft.EntityFrameworkCore;
using Actions = goalongapi.Services.NisVaultAuditService.Actions;

namespace goalongapi.Services;

/// <summary>สิทธิ์ของผู้ใช้ในคลัง — role <c>mng</c> ดู/แก้ได้ทุกลูกค้า · คนอื่นตามแถวใน NisVaultAccess</summary>
public sealed class NisVaultPermissions(bool isManager, List<NisVaultAccess> rows)
{
    public bool IsManager { get; } = isManager;

    /// <summary>ถือ key pass — ปลดล็อก/ล็อก เปลี่ยน key pass และจัดการกุญแจลูกค้าได้</summary>
    public bool IsKeyHolder { get; } = rows.Any(r => r.AccessLevel == NisVaultKinds.KeyHolder);

    /// <summary>มีสิทธิ์เข้าคลังอย่างใดอย่างหนึ่ง</summary>
    public bool HasAny => IsManager || rows.Count > 0;

    private bool Has(string customerCode, params string[] levels) =>
        rows.Any(r => levels.Contains(r.AccessLevel) && (r.CustomerCode == NisVaultKinds.AllCustomers || r.CustomerCode == customerCode));

    /// <summary>เห็นรายการและขอดูรหัสของลูกค้านี้ได้</summary>
    public bool CanView(string customerCode) => IsManager || Has(customerCode, NisVaultKinds.View, NisVaultKinds.Edit);

    /// <summary>เพิ่ม/แก้ไข/เปลี่ยนรหัสของลูกค้านี้ได้</summary>
    public bool CanEdit(string customerCode) => IsManager || Has(customerCode, NisVaultKinds.Edit);

    /// <summary>เห็นทุกลูกค้า</summary>
    public bool ViewsAll => IsManager || Has(NisVaultKinds.AllCustomers, NisVaultKinds.View, NisVaultKinds.Edit);

    /// <summary>รหัสลูกค้าที่เห็นได้ เมื่อไม่ได้เห็นทั้งหมด</summary>
    public List<string> ViewableCustomers => rows
        .Where(r => r.AccessLevel is NisVaultKinds.View or NisVaultKinds.Edit)
        .Select(r => r.CustomerCode).Distinct().ToList();
}

/// <summary>
/// งานหลักของคลัง: รายการ · ความลับ (รหัสผ่าน / TOTP ของอุปกรณ์ / backup codes) · สิทธิ์ · log · ผูกทะเบียนอุปกรณ์
/// กฎที่บังคับที่นี่ ไม่ปล่อยให้หน้าจอตัดสิน: รายการ/รายละเอียดไม่มีความลับ · ทุกการเปิดเผยลง log ก่อนส่งค่าออก ·
/// ตรวจสิทธิ์ต่อ ลูกค้าทุกครั้ง · ผู้ที่ไม่มีสิทธิ์เห็นรายการได้ "ไม่พบ" (ไม่บอกว่ามีอยู่)
/// การตรวจ step-up token (2FA) ทำที่ controller ก่อนเรียก <see cref="RevealAsync"/> / <see cref="TotpAsync"/>
/// ไม่มี interface — register ใน Program.cs
/// </summary>
public partial class NisVaultService(DatabaseContext db, NisVaultKeyService keys, NisVaultAuditService audit)
{
    private const int MaxSecretLength = 4096;

    [GeneratedRegex(@"^[A-Za-z0-9_.\-]{1,50}$")]
    private static partial Regex CustomerCodeRegex();

    // ── สิทธิ์ ──

    /// <summary>โหลดสิทธิ์ของผู้ใช้</summary>
    public async Task<NisVaultPermissions> PermissionsAsync(NisVaultUser user, CancellationToken ct)
    {
        var rows = await db.NisVaultAccesses.AsNoTracking()
            .Where(a => a.CmpId == user.CmpId && a.Username == user.Username).ToListAsync(ct);
        return new NisVaultPermissions(user.IsManager, rows);
    }

    private async Task<NisVaultItem> RequireItemAsync(NisVaultUser user, Guid id, NisVaultPermissions permissions, bool forEdit, bool tracking, CancellationToken ct)
    {
        var query = tracking ? db.NisVaultItems : db.NisVaultItems.AsNoTracking();
        var item = await query.FirstOrDefaultAsync(i => i.Id == id && i.CmpId == user.CmpId && !i.IsDeleted, ct);
        if (item is null || !permissions.CanView(item.CustomerCode)) throw NisVaultException.NotFound();
        if (forEdit && !permissions.CanEdit(item.CustomerCode))
        {
            await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.ItemUpdate, false, item.Id, item.Name, item.CustomerCode, item.CustomerName, Detail: "ไม่มีสิทธิ์แก้ไข"), ct);
            throw NisVaultException.Forbidden("คุณดูรายการนี้ได้ แต่ไม่มีสิทธิ์แก้ไข");
        }
        return item;
    }

    // ── ตรวจข้อมูลเข้า ──

    private static string Clean(string? value, int max, string label, bool required = false)
    {
        var text = (value ?? "").Trim();
        if (required && text.Length == 0) throw NisVaultException.Invalid($"ต้องระบุ{label}");
        if (text.Length > max) throw NisVaultException.Invalid($"{label}ยาวได้ไม่เกิน {max} ตัวอักษร");
        if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) throw NisVaultException.Invalid($"{label}มีอักขระที่ไม่อนุญาต");
        return text;
    }

    private static string CleanReason(string? value)
    {
        var reason = Clean(value, 500, "เหตุผล", required: true);
        if (reason.Length < 3) throw NisVaultException.Invalid("ระบุเหตุผลอย่างน้อย 3 ตัวอักษร");
        return reason;
    }

    private static string CleanCustomerCode(string? value)
    {
        var code = (value ?? "").Trim();
        if (code != NisVaultKinds.InternalCustomer && !CustomerCodeRegex().IsMatch(code))
            throw NisVaultException.Invalid("รหัสลูกค้าไม่ถูกต้อง");
        return code;
    }

    private static string CleanSecret(string? value, string label)
    {
        if (string.IsNullOrEmpty(value)) throw NisVaultException.Invalid($"ต้องระบุ{label}");
        if (value.Length > MaxSecretLength) throw NisVaultException.Invalid($"{label}ยาวได้ไม่เกิน {MaxSecretLength} ตัวอักษร");
        return value;
    }

    // ── แปลงเป็น DTO ──

    private async Task<List<NisVaultItemDto>> ToDtosAsync(List<NisVaultItem> items, NisVaultPermissions permissions, string cmpId, CancellationToken ct)
    {
        var equipmentIds = items.Where(i => i.EquipmentId != null).Select(i => i.EquipmentId!.Value).Distinct().ToList();
        var equipment = equipmentIds.Count == 0
            ? new Dictionary<Guid, NisEquipment>()
            : await db.NisEquipments.AsNoTracking().Where(e => e.CmpId == cmpId && equipmentIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);

        var now = DateTimeOffset.UtcNow;
        return items.Select(item =>
        {
            NisEquipment? linked = null;
            if (item.EquipmentId is { } equipmentId) equipment.TryGetValue(equipmentId, out linked);
            var age = item.HasPassword && item.PasswordChangedDate is { } changed ? (int?)Math.Max(0, (int)(now - changed).TotalDays) : null;
            return new NisVaultItemDto
            {
                Id = item.Id,
                CustomerCode = item.CustomerCode,
                CustomerName = item.CustomerName,
                // ผูกทะเบียนไว้และแถวยังอยู่ = ใช้ชื่อจากทะเบียนเสมอ (แก้ที่ทะเบียนที่เดียว)
                Name = linked is not null && linked.DeviceName != "" ? linked.DeviceName : item.Name,
                Kind = item.Kind,
                Site = item.Site,
                Host = item.Host,
                Protocol = item.Protocol,
                Port = item.Port,
                Username = item.Username,
                Note = item.Note,
                RotateDays = item.RotateDays,
                HasPassword = item.HasPassword,
                PasswordChangedDate = item.PasswordChangedDate,
                PasswordAgeDays = age,
                RotationDue = age is { } days && item.RotateDays is { } every && days >= every,
                HasTotp = item.HasTotp,
                TotpBrand = item.TotpBrand,
                HasBackupCodes = item.HasBackupCodes,
                CanEdit = permissions.CanEdit(item.CustomerCode),
                EquipmentId = item.EquipmentId,
                EquipmentMissing = item.EquipmentId != null && linked is null,
                Equipment = linked is null ? null : new NisVaultEquipmentInfoDto
                {
                    Id = linked.Id,
                    DeviceName = linked.DeviceName,
                    Brand = linked.Brand,
                    Model = linked.Model,
                    SerialNo = linked.SerialNo,
                    RackName = linked.RackName,
                    RackLocation = linked.RackLocation,
                    UPosition = linked.UPosition,
                },
                UpdatedBy = item.UpdatedBy,
                UpdatedDate = item.UpdatedDate,
            };
        }).ToList();
    }

    private static NisVaultLogDto ToDto(NisVaultAccessLog l) => new()
    {
        Id = l.Id, At = l.At, Username = l.Username, Action = l.Action, Result = l.Result, ItemId = l.ItemId, ItemName = l.ItemName,
        CustomerCode = l.CustomerCode, CustomerName = l.CustomerName, Reason = l.Reason, Detail = l.Detail, Ip = l.Ip,
    };

    private static NisVaultAccessDto ToDto(NisVaultAccess a) => new()
    {
        Id = a.Id, Username = a.Username, CustomerCode = a.CustomerCode, AccessLevel = a.AccessLevel, GrantedBy = a.GrantedBy, CreatedDate = a.CreatedDate,
    };

    // ── รายการ ──

    private IQueryable<NisVaultItem> Visible(NisVaultUser user, NisVaultPermissions permissions)
    {
        var query = db.NisVaultItems.AsNoTracking().Where(i => i.CmpId == user.CmpId && !i.IsDeleted);
        if (permissions.ViewsAll) return query;
        var allowed = permissions.ViewableCustomers;
        return query.Where(i => allowed.Contains(i.CustomerCode));
    }

    /// <summary>ลูกค้าที่ผู้ใช้เห็นในคลัง พร้อมจำนวนรายการ / รอใส่รหัส / ถึงรอบเปลี่ยน</summary>
    public async Task<List<NisVaultCustomerDto>> CustomersAsync(NisVaultUser user, CancellationToken ct)
    {
        var permissions = await PermissionsAsync(user, ct);
        var items = await ToDtosAsync(await Visible(user, permissions).ToListAsync(ct), permissions, user.CmpId, ct);
        return items.GroupBy(i => i.CustomerCode).Select(g => new NisVaultCustomerDto
        {
            CustomerCode = g.Key,
            CustomerName = g.OrderByDescending(i => i.UpdatedDate).First().CustomerName,
            ItemCount = g.Count(),
            PendingCount = g.Count(i => !i.HasPassword),
            RotationDueCount = g.Count(i => i.RotationDue),
        }).OrderBy(c => c.CustomerCode == NisVaultKinds.InternalCustomer ? 0 : 1).ThenBy(c => c.CustomerName).ToList();
    }

    /// <summary>รายการที่ผู้ใช้เห็น — กรองตามลูกค้า ประเภท และคำค้น (ชื่อ / host / username / site) · ไม่มีความลับ</summary>
    public async Task<List<NisVaultItemDto>> ListAsync(NisVaultUser user, string? customerCode, string? kind, string? search, CancellationToken ct)
    {
        var permissions = await PermissionsAsync(user, ct);
        var query = Visible(user, permissions);
        if (!string.IsNullOrWhiteSpace(customerCode)) query = query.Where(i => i.CustomerCode == customerCode);
        if (!string.IsNullOrWhiteSpace(kind)) query = query.Where(i => i.Kind == kind);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            if (term.Length > 100) term = term[..100];
            query = query.Where(i => i.Name.Contains(term) || i.Host.Contains(term) || i.Username.Contains(term) || i.Site.Contains(term));
        }
        var items = await query.OrderBy(i => i.CustomerName).ThenBy(i => i.Name).Take(2000).ToListAsync(ct);
        return await ToDtosAsync(items, permissions, user.CmpId, ct);
    }

    /// <summary>รายละเอียดรายการ + ประวัติรุ่นรหัส (ไม่มีตัวรหัส) · ผู้จัดการ/ผู้ถือ key pass เห็นการเข้าถึงล่าสุดและรายชื่อผู้มีสิทธิ์ด้วย</summary>
    public async Task<NisVaultItemDetailDto> GetAsync(NisVaultUser user, Guid id, CancellationToken ct)
    {
        var permissions = await PermissionsAsync(user, ct);
        var item = await RequireItemAsync(user, id, permissions, forEdit: false, tracking: false, ct);
        var detail = new NisVaultItemDetailDto
        {
            Item = (await ToDtosAsync([item], permissions, user.CmpId, ct))[0],
            PasswordHistory = await db.NisVaultSecrets.AsNoTracking()
                .Where(s => s.ItemId == id && s.CmpId == user.CmpId && s.Kind == NisVaultKinds.Password)
                .OrderByDescending(s => s.VersionNo).Take(20)
                .Select(s => new NisVaultSecretVersionDto { VersionNo = s.VersionNo, IsCurrent = s.IsCurrent, CreatedBy = s.CreatedBy, CreatedDate = s.CreatedDate })
                .ToListAsync(ct),
        };
        if (permissions.IsManager || permissions.IsKeyHolder)
        {
            detail.RecentAccess = (await db.NisVaultAccessLogs.AsNoTracking()
                .Where(l => l.CmpId == user.CmpId && l.ItemId == id).OrderByDescending(l => l.Id).Take(10).ToListAsync(ct)).Select(ToDto).ToList();
            detail.Access = (await db.NisVaultAccesses.AsNoTracking()
                .Where(a => a.CmpId == user.CmpId && a.AccessLevel != NisVaultKinds.KeyHolder
                    && (a.CustomerCode == item.CustomerCode || a.CustomerCode == NisVaultKinds.AllCustomers))
                .OrderBy(a => a.Username).ToListAsync(ct)).Select(ToDto).ToList();
        }
        return detail;
    }

    private async Task ApplyAsync(NisVaultItem item, NisVaultItemRequest request, string cmpId, CancellationToken ct)
    {
        item.Name = Clean(request.Name, 200, "ชื่อรายการ", required: true);
        item.Kind = (request.Kind ?? "").Trim();
        if (!NisVaultKinds.Items.Contains(item.Kind)) throw NisVaultException.Invalid("ประเภทรายการไม่ถูกต้อง");
        item.Site = Clean(request.Site, 200, "สถานที่");
        item.Host = Clean(request.Host, 300, "ที่อยู่อุปกรณ์");
        item.Protocol = Clean(request.Protocol, 30, "วิธีเชื่อมต่อ");
        if (request.Port is < 1 or > 65535) throw NisVaultException.Invalid("พอร์ตต้องอยู่ระหว่าง 1 ถึง 65535");
        item.Port = request.Port;
        item.Username = Clean(request.Username, 200, "ชื่อผู้ใช้");
        item.Note = Clean(request.Note, 1000, "หมายเหตุ");
        if (request.RotateDays is < 1 or > 3650) throw NisVaultException.Invalid("รอบเปลี่ยนรหัสต้องอยู่ระหว่าง 1 ถึง 3650 วัน");
        item.RotateDays = request.RotateDays;
        if (!string.IsNullOrWhiteSpace(request.CustomerName)) item.CustomerName = Clean(request.CustomerName, 300, "ชื่อลูกค้า");

        if (request.EquipmentId is { } equipmentId)
        {
            // ทะเบียนต้องเป็นของบริษัทและลูกค้าเดียวกับรายการ — กันผูกข้ามลูกค้า
            var exists = await db.NisEquipments.AsNoTracking()
                .AnyAsync(e => e.Id == equipmentId && e.CmpId == cmpId && e.CustomerCode == item.CustomerCode, ct);
            if (!exists && item.EquipmentId != equipmentId) throw NisVaultException.Invalid("ไม่พบอุปกรณ์นี้ในทะเบียนของลูกค้ารายนี้");
        }
        item.EquipmentId = request.EquipmentId;
    }

    /// <summary>เพิ่มรายการ — ส่งรหัสผ่านมาด้วยได้ (คลังต้องปลดล็อก) หรือเว้นไว้เป็นสถานะ "รอใส่รหัส"</summary>
    public async Task<NisVaultItemDto> CreateAsync(NisVaultUser user, NisVaultItemRequest request, CancellationToken ct)
    {
        var permissions = await PermissionsAsync(user, ct);
        var customerCode = CleanCustomerCode(request.CustomerCode);
        if (!permissions.CanEdit(customerCode)) throw NisVaultException.Forbidden("ไม่มีสิทธิ์เพิ่มรายการของลูกค้ารายนี้");

        var item = new NisVaultItem { CmpId = user.CmpId, CustomerCode = customerCode, CreatedBy = user.Username, UpdatedBy = user.Username };
        item.CustomerName = Clean(request.CustomerName, 300, "ชื่อลูกค้า", required: true);
        await ApplyAsync(item, request, user.CmpId, ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.NisVaultItems.Add(item);
        // บันทึกรายการก่อน: ไม่มี navigation ระหว่าง item กับ secret ให้ EF เรียงลำดับ insert ตาม FK เอง
        await db.SaveChangesAsync(ct);
        if (!string.IsNullOrEmpty(request.Password))
            await StoreSecretAsync(user, item, NisVaultKinds.Password, Encoding.UTF8.GetBytes(CleanSecret(request.Password, "รหัสผ่าน")), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.ItemCreate, true, item.Id, item.Name, item.CustomerCode, item.CustomerName), ct);
        return (await ToDtosAsync([item], permissions, user.CmpId, ct))[0];
    }

    /// <summary>แก้ไขข้อมูลรายการ (ไม่รวมรหัสผ่าน) — ย้ายลูกค้าไม่ได้ เพราะความลับผูกกับกุญแจของลูกค้าเดิม</summary>
    public async Task<NisVaultItemDto> UpdateAsync(NisVaultUser user, Guid id, NisVaultItemRequest request, CancellationToken ct)
    {
        var permissions = await PermissionsAsync(user, ct);
        var item = await RequireItemAsync(user, id, permissions, forEdit: true, tracking: true, ct);
        if (!string.IsNullOrWhiteSpace(request.CustomerCode) && request.CustomerCode.Trim() != item.CustomerCode)
            throw NisVaultException.Invalid("ย้ายรายการไปลูกค้าอื่นไม่ได้ ให้สร้างรายการใหม่ที่ลูกค้าปลายทาง");

        await ApplyAsync(item, request, user.CmpId, ct);
        item.UpdatedBy = user.Username;
        item.UpdatedDate = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.ItemUpdate, true, item.Id, item.Name, item.CustomerCode, item.CustomerName), ct);
        return (await ToDtosAsync([item], permissions, user.CmpId, ct))[0];
    }

    /// <summary>ลบรายการ (ซ่อน ไม่ลบแถว) — ความลับที่เข้ารหัสไว้ยังอยู่ในฐานข้อมูลเผื่อกู้คืนโดยผู้ดูแล</summary>
    public async Task DeleteAsync(NisVaultUser user, Guid id, string? reason, CancellationToken ct)
    {
        var cleanReason = CleanReason(reason);
        var permissions = await PermissionsAsync(user, ct);
        var item = await RequireItemAsync(user, id, permissions, forEdit: true, tracking: true, ct);
        item.IsDeleted = true;
        item.UpdatedBy = user.Username;
        item.UpdatedDate = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.ItemDelete, true, item.Id, item.Name, item.CustomerCode, item.CustomerName, cleanReason), ct);
    }

    // ── ความลับ ──

    /// <summary>
    /// เข้ารหัสและเพิ่มความลับรุ่นใหม่ลง DbContext (ยังไม่ SaveChanges) — รุ่นก่อนหน้าถูกเก็บเป็นประวัติ
    /// คลังต้องปลดล็อก · กุญแจลูกค้าถูกสร้างให้เมื่อเป็นความลับแรกของลูกค้านั้น
    /// </summary>
    private async Task StoreSecretAsync(NisVaultUser user, NisVaultItem item, string kind, byte[] plaintext, CancellationToken ct)
    {
        var (customerKey, keyVersion) = await keys.CustomerKeyAsync(user.CmpId, item.CustomerCode, createIfMissing: true, ct);
        var dek = NisVaultCrypto.RandomBytes(NisVaultCrypto.KeySize);
        try
        {
            var previous = await db.NisVaultSecrets.Where(s => s.ItemId == item.Id && s.Kind == kind).ToListAsync(ct);
            var hadCurrent = false;
            foreach (var old in previous.Where(s => s.IsCurrent))
            {
                old.IsCurrent = false;
                hadCurrent = true;
            }
            // ปลด IsCurrent เดิมลงฐานก่อน ไม่งั้นชน unique index (ItemId, Kind) WHERE IsCurrent = 1
            if (hadCurrent) await db.SaveChangesAsync(ct);

            var secret = new NisVaultSecret
            {
                ItemId = item.Id,
                CmpId = user.CmpId,
                Kind = kind,
                VersionNo = previous.Count == 0 ? 1 : previous.Max(s => s.VersionNo) + 1,
                IsCurrent = true,
                CustomerKeyVersion = keyVersion,
                CreatedBy = user.Username,
            };
            secret.CipherText = NisVaultCrypto.Seal(dek, plaintext, NisVaultCrypto.SecretContext(secret.Id, kind));
            secret.WrappedDek = NisVaultCrypto.Seal(customerKey, dek, NisVaultCrypto.DekContext(secret.Id));
            db.NisVaultSecrets.Add(secret);

            var now = DateTimeOffset.UtcNow;
            switch (kind)
            {
                case NisVaultKinds.Password:
                    item.HasPassword = true;
                    item.PasswordChangedDate = now;
                    break;
                case NisVaultKinds.Totp:
                    item.HasTotp = true;
                    break;
                case NisVaultKinds.BackupCodes:
                    item.HasBackupCodes = true;
                    break;
            }
            item.UpdatedBy = user.Username;
            item.UpdatedDate = now;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(customerKey);
            CryptographicOperations.ZeroMemory(dek);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private async Task<(byte[] Plaintext, int VersionNo)> OpenSecretAsync(NisVaultUser user, NisVaultItem item, string kind, int? versionNo, CancellationToken ct)
    {
        var query = db.NisVaultSecrets.AsNoTracking().Where(s => s.ItemId == item.Id && s.CmpId == user.CmpId && s.Kind == kind);
        var secret = versionNo is { } version
            ? await query.FirstOrDefaultAsync(s => s.VersionNo == version, ct)
            : await query.FirstOrDefaultAsync(s => s.IsCurrent, ct);
        if (secret is null) throw NisVaultException.NotFound("รายการนี้ยังไม่มีข้อมูลที่ขอ");

        var (customerKey, _) = await keys.CustomerKeyAsync(user.CmpId, item.CustomerCode, createIfMissing: false, ct);
        byte[]? dek = null;
        try
        {
            dek = NisVaultCrypto.Open(customerKey, secret.WrappedDek, NisVaultCrypto.DekContext(secret.Id));
            return (NisVaultCrypto.Open(dek, secret.CipherText, NisVaultCrypto.SecretContext(secret.Id, kind)), secret.VersionNo);
        }
        catch (CryptographicException)
        {
            throw new NisVaultException(500, "decrypt_failed", "ถอดรหัสรายการนี้ไม่ได้ ข้อมูลอาจเสียหาย ติดต่อผู้ดูแลระบบ");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(customerKey);
            if (dek is not null) CryptographicOperations.ZeroMemory(dek);
        }
    }

    /// <summary>เปลี่ยนรหัสผ่านของรายการ (ผู้ใช้เปลี่ยนที่อุปกรณ์เองแล้วมาบันทึก) — รหัสเดิมเก็บเป็นประวัติ</summary>
    public async Task SetPasswordAsync(NisVaultUser user, Guid id, NisVaultPasswordRequest request, CancellationToken ct)
    {
        var password = CleanSecret(request.Password, "รหัสผ่าน");
        var reason = Clean(request.Reason, 500, "เหตุผล");
        var permissions = await PermissionsAsync(user, ct);
        var item = await RequireItemAsync(user, id, permissions, forEdit: true, tracking: true, ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await StoreSecretAsync(user, item, NisVaultKinds.Password, Encoding.UTF8.GetBytes(password), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.PasswordChange, true, item.Id, item.Name, item.CustomerCode, item.CustomerName, reason), ct);
    }

    /// <summary>
    /// เปิดเผยรหัสผ่านหรือ backup codes — ผู้เรียก (controller) ต้องตรวจ step-up token ก่อน
    /// ลง log ก่อนคืนค่าเสมอ: เขียน log ไม่ได้ = ไม่ได้รหัส
    /// </summary>
    public async Task<NisVaultRevealDto> RevealAsync(NisVaultUser user, Guid id, NisVaultRevealRequest request, CancellationToken ct)
    {
        var reason = CleanReason(request.Reason);
        var kind = string.IsNullOrWhiteSpace(request.Kind) ? NisVaultKinds.Password : request.Kind.Trim();
        if (kind is not (NisVaultKinds.Password or NisVaultKinds.BackupCodes))
            throw NisVaultException.Invalid("ชนิดข้อมูลที่ขอไม่ถูกต้อง"); // TOTP secret ไม่เปิดเผย ออกได้เฉพาะรหัส 6 หลัก
        var action = request.Intent == "copy" ? Actions.Copy : Actions.Reveal;

        var permissions = await PermissionsAsync(user, ct);
        var item = await RequireItemAsync(user, id, permissions, forEdit: false, tracking: false, ct);
        var (plaintext, versionNo) = await OpenSecretAsync(user, item, kind, request.VersionNo, ct);
        try
        {
            await audit.WriteAsync(user, new NisVaultAuditEntry(action, true, item.Id, item.Name, item.CustomerCode, item.CustomerName, reason,
                kind == NisVaultKinds.Password ? $"รหัสผ่าน รุ่น {versionNo}" : "รหัสสำรองของอุปกรณ์"), ct);
            return new NisVaultRevealDto { Value = Encoding.UTF8.GetString(plaintext), VersionNo = versionNo };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>ลง log ว่าคำขอถูกปฏิเสธ (เช่น ไม่ผ่าน 2FA) — ไม่เปิดเผยว่ารายการมีอยู่หรือไม่ถ้าผู้ใช้ไม่มีสิทธิ์เห็น</summary>
    public async Task LogDeniedAsync(NisVaultUser user, string action, Guid id, string detail, CancellationToken ct)
    {
        var item = await db.NisVaultItems.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id && i.CmpId == user.CmpId, ct);
        await audit.WriteAsync(user, new NisVaultAuditEntry(action, false, id, item?.Name ?? "", item?.CustomerCode ?? "", item?.CustomerName ?? "", Detail: detail), ct);
    }

    // ── 2FA ของอุปกรณ์ ──

    /// <summary>คำนวณรหัสจาก secret ที่ผู้ใช้เพิ่งได้จากอุปกรณ์ เพื่อกรอกยืนยันที่อุปกรณ์ก่อนบันทึก — ไม่เก็บ ไม่ลง log</summary>
    public static NisVaultTotpDto PreviewTotp(string? secret)
    {
        var parameters = NisVaultCrypto.ParseTotp(secret) ?? throw NisVaultException.Invalid("secret ไม่ถูกต้อง ต้องเป็น base32 หรือลิงก์ otpauth://");
        var (code, secondsLeft) = NisVaultCrypto.TotpCode(parameters, DateTimeOffset.UtcNow);
        return new NisVaultTotpDto { Code = code, SecondsLeft = secondsLeft, Period = parameters.Period };
    }

    /// <summary>
    /// บันทึก TOTP secret ของอุปกรณ์ (+ backup codes) — ต้องส่งรหัส 6 หลักที่ตรงกับช่วงเวลาปัจจุบันหรือก่อนหน้า
    /// เพื่อยืนยันว่า secret ที่จะเก็บใช้งานได้จริง กันเก็บ secret ผิดแล้วเข้าอุปกรณ์ไม่ได้ภายหลัง
    /// </summary>
    public async Task SetDevice2FaAsync(NisVaultUser user, Guid id, NisVaultDevice2FaRequest request, CancellationToken ct)
    {
        var brand = Clean(request.Brand, 50, "ยี่ห้อ", required: true);
        var parameters = NisVaultCrypto.ParseTotp(request.Secret) ?? throw NisVaultException.Invalid("secret ไม่ถูกต้อง ต้องเป็น base32 หรือลิงก์ otpauth://");
        var backupCodes = (request.BackupCodes ?? "").Trim();
        if (backupCodes.Length > MaxSecretLength) throw NisVaultException.Invalid("รหัสสำรองยาวเกินไป");

        var now = DateTimeOffset.UtcNow;
        var supplied = (request.VerifyCode ?? "").Replace(" ", "");
        var expected = new[] { now, now.AddSeconds(-parameters.Period) }.Select(t => NisVaultCrypto.TotpCode(parameters, t).Code);
        if (!expected.Any(code => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(code), Encoding.ASCII.GetBytes(supplied))))
            throw NisVaultException.Invalid("รหัสยืนยันไม่ตรงกับ secret นี้ ตรวจว่าคัดลอก secret ครบ และเวลาของอุปกรณ์ถูกต้อง");

        var permissions = await PermissionsAsync(user, ct);
        var item = await RequireItemAsync(user, id, permissions, forEdit: true, tracking: true, ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await StoreSecretAsync(user, item, NisVaultKinds.Totp, NisVaultCrypto.SerializeTotp(parameters), ct);
        if (backupCodes.Length > 0)
        {
            await db.SaveChangesAsync(ct);
            await StoreSecretAsync(user, item, NisVaultKinds.BackupCodes, Encoding.UTF8.GetBytes(backupCodes), ct);
        }
        item.TotpBrand = brand;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.Device2FaSet, true, item.Id, item.Name, item.CustomerCode, item.CustomerName,
            Clean(request.Reason, 500, "เหตุผล"), brand), ct);
    }

    /// <summary>ลบ 2FA ของอุปกรณ์ออกจากคลัง (เมื่อปิด 2FA ที่อุปกรณ์แล้ว) — ลบ secret และ backup codes ทุกรุ่น</summary>
    public async Task RemoveDevice2FaAsync(NisVaultUser user, Guid id, string? reason, CancellationToken ct)
    {
        var cleanReason = CleanReason(reason);
        var permissions = await PermissionsAsync(user, ct);
        var item = await RequireItemAsync(user, id, permissions, forEdit: true, tracking: true, ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.NisVaultSecrets.Where(s => s.ItemId == id && s.CmpId == user.CmpId && (s.Kind == NisVaultKinds.Totp || s.Kind == NisVaultKinds.BackupCodes)).ExecuteDeleteAsync(ct);
        item.HasTotp = false;
        item.HasBackupCodes = false;
        item.TotpBrand = "";
        item.UpdatedBy = user.Username;
        item.UpdatedDate = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.Device2FaRemove, true, item.Id, item.Name, item.CustomerCode, item.CustomerName, cleanReason), ct);
    }

    /// <summary>ออกรหัส 2FA ปัจจุบันของอุปกรณ์ — ผู้เรียก (controller) ต้องตรวจ step-up token (purpose totp) ก่อน · ลง log ก่อนคืนค่า</summary>
    public async Task<NisVaultTotpDto> TotpAsync(NisVaultUser user, Guid id, string? reason, CancellationToken ct)
    {
        var cleanReason = CleanReason(reason);
        var permissions = await PermissionsAsync(user, ct);
        var item = await RequireItemAsync(user, id, permissions, forEdit: false, tracking: false, ct);
        var (plaintext, _) = await OpenSecretAsync(user, item, NisVaultKinds.Totp, null, ct);
        try
        {
            var parameters = NisVaultCrypto.DeserializeTotp(plaintext);
            var (code, secondsLeft) = NisVaultCrypto.TotpCode(parameters, DateTimeOffset.UtcNow);
            await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.TotpIssue, true, item.Id, item.Name, item.CustomerCode, item.CustomerName, cleanReason), ct);
            return new NisVaultTotpDto { Code = code, SecondsLeft = secondsLeft, Period = parameters.Period };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    // ── log ──

    /// <summary>
    /// บันทึกการเข้าถึง ใหม่สุดก่อน — เฉพาะผู้จัดการหรือผู้ถือ key pass · <paramref name="beforeId"/> ใช้โหลดหน้าถัดไป
    /// <paramref name="group"/>: reveal | copy | change | access | denied | key (ว่าง = ทั้งหมด)
    /// </summary>
    public async Task<List<NisVaultLogDto>> LogAsync(NisVaultUser user, string? group, string? customerCode, Guid? itemId, string? username, long? beforeId, int take, CancellationToken ct)
    {
        var permissions = await PermissionsAsync(user, ct);
        if (!permissions.IsManager && !permissions.IsKeyHolder) throw NisVaultException.Forbidden("เฉพาะผู้จัดการหรือผู้ถือ key pass ดูบันทึกการเข้าถึงได้");

        var query = db.NisVaultAccessLogs.AsNoTracking().Where(l => l.CmpId == user.CmpId);
        query = group switch
        {
            "reveal" => query.Where(l => l.Action == Actions.Reveal || l.Action == Actions.TotpIssue),
            "copy" => query.Where(l => l.Action == Actions.Copy),
            "change" => query.Where(l => l.Action == Actions.PasswordChange || l.Action.StartsWith("item.") || l.Action.StartsWith("device2fa.")),
            "access" => query.Where(l => l.Action.StartsWith("access.") || l.Action.StartsWith("mfa.")),
            "key" => query.Where(l => l.Action.StartsWith("vault.") || l.Action.StartsWith("keypass.") || l.Action.StartsWith("customerkey.")),
            "denied" => query.Where(l => l.Result == "denied"),
            _ => query,
        };
        if (!string.IsNullOrWhiteSpace(customerCode)) query = query.Where(l => l.CustomerCode == customerCode);
        if (itemId is { } item) query = query.Where(l => l.ItemId == item);
        if (!string.IsNullOrWhiteSpace(username)) query = query.Where(l => l.Username == username);
        if (beforeId is { } before) query = query.Where(l => l.Id < before);

        var rows = await query.OrderByDescending(l => l.Id).Take(Math.Clamp(take, 1, 200)).ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    // ── สิทธิ์ผู้ใช้ ──

    /// <summary>รายการสิทธิ์ทั้งหมดของบริษัท — เฉพาะผู้จัดการ</summary>
    public async Task<List<NisVaultAccessDto>> AccessListAsync(NisVaultUser user, CancellationToken ct)
    {
        if (!user.IsManager) throw NisVaultException.Forbidden("เฉพาะผู้จัดการจัดการสิทธิ์ได้");
        return (await db.NisVaultAccesses.AsNoTracking().Where(a => a.CmpId == user.CmpId)
            .OrderBy(a => a.Username).ThenBy(a => a.CustomerCode).ToListAsync(ct)).Select(ToDto).ToList();
    }

    /// <summary>ให้สิทธิ์ผู้ใช้ — เฉพาะผู้จัดการ · ผู้ใช้ต้องเป็นบัญชีของบริษัทเดียวกัน</summary>
    public async Task<NisVaultAccessDto> GrantAsync(NisVaultUser user, NisVaultAccessRequest request, CancellationToken ct)
    {
        if (!user.IsManager) throw NisVaultException.Forbidden("เฉพาะผู้จัดการจัดการสิทธิ์ได้");
        var username = Clean(request.Username, 100, "ชื่อผู้ใช้", required: true);
        var level = (request.AccessLevel ?? "").Trim();
        if (level is not (NisVaultKinds.View or NisVaultKinds.Edit or NisVaultKinds.KeyHolder)) throw NisVaultException.Invalid("ระดับสิทธิ์ไม่ถูกต้อง");
        var customerCode = level == NisVaultKinds.KeyHolder || request.CustomerCode?.Trim() == NisVaultKinds.AllCustomers
            ? NisVaultKinds.AllCustomers
            : CleanCustomerCode(request.CustomerCode);

        var known = await db.Accounts.AsNoTracking().AnyAsync(a => a.Username == username && a.CmpId == user.CmpId, ct)
            || await db.AccountsGoogle.AsNoTracking().AnyAsync(a => a.Email == username && a.CmpId == user.CmpId, ct);
        if (!known) throw NisVaultException.Invalid("ไม่พบผู้ใช้นี้ในบริษัทของคุณ");

        var existing = await db.NisVaultAccesses.FirstOrDefaultAsync(a => a.CmpId == user.CmpId && a.Username == username && a.CustomerCode == customerCode && a.AccessLevel == level, ct);
        if (existing is not null) return ToDto(existing);

        var row = new NisVaultAccess { CmpId = user.CmpId, Username = username, CustomerCode = customerCode, AccessLevel = level, GrantedBy = user.Username };
        db.NisVaultAccesses.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.AccessGrant, true, CustomerCode: customerCode == NisVaultKinds.AllCustomers ? "" : customerCode,
            Detail: $"{username} · {level} · {(customerCode == NisVaultKinds.AllCustomers ? "ทุกลูกค้า" : customerCode)}"), ct);
        return ToDto(row);
    }

    /// <summary>ถอนสิทธิ์ — เฉพาะผู้จัดการ · ถอนผู้ถือ key pass คนสุดท้ายไม่ได้ (จะไม่มีใครปลดล็อกคลังได้)</summary>
    public async Task RevokeAsync(NisVaultUser user, Guid accessId, CancellationToken ct)
    {
        if (!user.IsManager) throw NisVaultException.Forbidden("เฉพาะผู้จัดการจัดการสิทธิ์ได้");
        var row = await db.NisVaultAccesses.FirstOrDefaultAsync(a => a.Id == accessId && a.CmpId == user.CmpId, ct) ?? throw NisVaultException.NotFound();
        if (row.AccessLevel == NisVaultKinds.KeyHolder
            && await db.NisVaultAccesses.CountAsync(a => a.CmpId == user.CmpId && a.AccessLevel == NisVaultKinds.KeyHolder, ct) <= 1)
            throw new NisVaultException(409, "last_key_holder", "ต้องมีผู้ถือ key pass อย่างน้อย 1 คน เพิ่มคนใหม่ก่อนถอนคนนี้");

        db.NisVaultAccesses.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.AccessRevoke, true, CustomerCode: row.CustomerCode == NisVaultKinds.AllCustomers ? "" : row.CustomerCode,
            Detail: $"{row.Username} · {row.AccessLevel} · {(row.CustomerCode == NisVaultKinds.AllCustomers ? "ทุกลูกค้า" : row.CustomerCode)}"), ct);
    }

    // ── กุญแจ (ภาพรวมสำหรับจอ "กุญแจและ key pass") ──

    /// <summary>ภาพรวมกุญแจ: รุ่น key pass · ผู้ถือ · กุญแจต่อลูกค้า · ประวัติล็อก/ปลดล็อก — เฉพาะผู้จัดการหรือผู้ถือ key pass</summary>
    public async Task<NisVaultKeysDto> KeysOverviewAsync(NisVaultUser user, CancellationToken ct)
    {
        var permissions = await PermissionsAsync(user, ct);
        if (!permissions.IsManager && !permissions.IsKeyHolder) throw NisVaultException.Forbidden("เฉพาะผู้จัดการหรือผู้ถือ key pass");
        var state = await keys.StateAsync(user.CmpId, ct) ?? throw new NisVaultException(409, "not_initialized", "คลังนี้ยังไม่ได้ตั้ง key pass");

        var items = await db.NisVaultItems.AsNoTracking().Where(i => i.CmpId == user.CmpId && !i.IsDeleted)
            .Select(i => new { i.CustomerCode, i.CustomerName, i.UpdatedDate }).ToListAsync(ct);
        var byCustomer = items.GroupBy(i => i.CustomerCode).ToDictionary(g => g.Key, g => (Count: g.Count(), Name: g.OrderByDescending(i => i.UpdatedDate).First().CustomerName));
        var customerKeys = await db.NisVaultCustomerKeys.AsNoTracking().Where(k => k.CmpId == user.CmpId).ToListAsync(ct);
        var lockActions = new[] { Actions.VaultSetup, Actions.VaultUnlock, Actions.VaultLock, Actions.KeyPassChange, Actions.CustomerKeyRotate, Actions.CustomerKeyDestroy };

        return new NisVaultKeysDto
        {
            KeyPassVersion = state.KeyPassVersion,
            KeyPassChangedDate = state.UpdatedDate,
            KeyPassChangedBy = state.UpdatedBy,
            Holders = (await db.NisVaultAccesses.AsNoTracking().Where(a => a.CmpId == user.CmpId && a.AccessLevel == NisVaultKinds.KeyHolder)
                .OrderBy(a => a.Username).ToListAsync(ct)).Select(ToDto).ToList(),
            CustomerKeys = customerKeys.Select(k => new NisVaultCustomerKeyDto
            {
                CustomerCode = k.CustomerCode,
                CustomerName = byCustomer.TryGetValue(k.CustomerCode, out var info) ? info.Name : "",
                ItemCount = byCustomer.TryGetValue(k.CustomerCode, out var count) ? count.Count : 0,
                KeyVersion = k.KeyVersion,
                Status = k.Status,
                CreatedDate = k.CreatedDate,
                RotatedDate = k.RotatedDate,
                DestroyedDate = k.DestroyedDate,
                DestroyedBy = k.DestroyedBy,
            }).OrderBy(k => k.CustomerName).ToList(),
            LockHistory = (await db.NisVaultAccessLogs.AsNoTracking().Where(l => l.CmpId == user.CmpId && lockActions.Contains(l.Action))
                .OrderByDescending(l => l.Id).Take(20).ToListAsync(ct)).Select(ToDto).ToList(),
        };
    }

    // ── ทะเบียนอุปกรณ์ (Equipment Master) ──

    /// <summary>อุปกรณ์ในทะเบียนของลูกค้า + จำนวนบัญชีในคลังที่ผูกกับแต่ละเครื่อง — อ่านอย่างเดียว ไม่แก้ทะเบียน</summary>
    public async Task<List<NisVaultEquipmentRowDto>> EquipmentAsync(NisVaultUser user, string? customerCode, CancellationToken ct)
    {
        var code = CleanCustomerCode(customerCode);
        var permissions = await PermissionsAsync(user, ct);
        if (!permissions.CanView(code)) throw NisVaultException.Forbidden("ไม่มีสิทธิ์ดูอุปกรณ์ของลูกค้ารายนี้");

        var equipment = await db.NisEquipments.AsNoTracking().Where(e => e.CmpId == user.CmpId && e.CustomerCode == code)
            .OrderBy(e => e.RackName).ThenByDescending(e => e.UPosition).ThenBy(e => e.DeviceName).ToListAsync(ct);
        var counts = await db.NisVaultItems.AsNoTracking()
            .Where(i => i.CmpId == user.CmpId && i.CustomerCode == code && !i.IsDeleted && i.EquipmentId != null)
            .GroupBy(i => i.EquipmentId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);

        return equipment.Select(e => new NisVaultEquipmentRowDto
        {
            Id = e.Id, DeviceName = e.DeviceName, Brand = e.Brand, Model = e.Model, SerialNo = e.SerialNo,
            RackName = e.RackName, RackLocation = e.RackLocation, UPosition = e.UPosition,
            VaultItemCount = counts.GetValueOrDefault(e.Id),
        }).ToList();
    }

    /// <summary>
    /// สร้างรายการในคลังจากอุปกรณ์ในทะเบียนที่เลือก สถานะ "รอใส่รหัส" — ข้ามเครื่องที่มีบัญชีในคลังอยู่แล้ว
    /// (เพิ่มบัญชีที่สองของเครื่องเดิมให้ทำจากฟอร์มเพิ่มรายการ) · คืนจำนวนที่สร้างและที่ข้าม
    /// </summary>
    public async Task<(int Created, int Skipped)> ImportEquipmentAsync(NisVaultUser user, NisVaultImportRequest request, CancellationToken ct)
    {
        var code = CleanCustomerCode(request.CustomerCode);
        var customerName = Clean(request.CustomerName, 300, "ชื่อลูกค้า", required: true);
        var rows = request.Rows ?? [];
        if (rows.Count == 0) throw NisVaultException.Invalid("เลือกอุปกรณ์อย่างน้อย 1 รายการ");
        if (rows.Count > 500) throw NisVaultException.Invalid("นำเข้าได้ครั้งละไม่เกิน 500 รายการ");
        if (rows.Any(r => !NisVaultKinds.Items.Contains((r.Kind ?? "other").Trim()))) throw NisVaultException.Invalid("ประเภทรายการไม่ถูกต้อง");

        var permissions = await PermissionsAsync(user, ct);
        if (!permissions.CanEdit(code)) throw NisVaultException.Forbidden("ไม่มีสิทธิ์เพิ่มรายการของลูกค้ารายนี้");

        var ids = rows.Select(r => r.EquipmentId).Distinct().ToList();
        var equipment = await db.NisEquipments.AsNoTracking()
            .Where(e => e.CmpId == user.CmpId && e.CustomerCode == code && ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
        if (equipment.Count != ids.Count) throw NisVaultException.Invalid("มีอุปกรณ์ที่ไม่อยู่ในทะเบียนของลูกค้ารายนี้ โหลดหน้าใหม่แล้วลองอีกครั้ง");

        var already = await db.NisVaultItems.AsNoTracking()
            .Where(i => i.CmpId == user.CmpId && !i.IsDeleted && i.EquipmentId != null && ids.Contains(i.EquipmentId.Value))
            .Select(i => i.EquipmentId!.Value).Distinct().ToListAsync(ct);

        var created = 0;
        foreach (var row in rows.DistinctBy(r => r.EquipmentId).Where(r => !already.Contains(r.EquipmentId)))
        {
            var device = equipment[row.EquipmentId];
            db.NisVaultItems.Add(new NisVaultItem
            {
                CmpId = user.CmpId,
                CustomerCode = code,
                CustomerName = customerName,
                Name = device.DeviceName == "" ? $"{device.Brand} {device.Model}".Trim() : device.DeviceName,
                Kind = (row.Kind ?? "other").Trim(),
                Site = device.RackLocation,
                EquipmentId = device.Id,
                CreatedBy = user.Username,
                UpdatedBy = user.Username,
            });
            created++;
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.ItemImport, true, CustomerCode: code, CustomerName: customerName,
            Detail: $"นำเข้าจากทะเบียน {created} รายการ ข้าม {ids.Count - created} รายการ"), ct);
        return (created, ids.Count - created);
    }
}
