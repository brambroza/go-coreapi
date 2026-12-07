using System.Security.Cryptography;
using goalongapi.Data;
using goalongapi.Helpers;
using goalongapi.Models.Nis;
using Microsoft.EntityFrameworkCore;

namespace goalongapi.Services;

/// <summary>
/// กุญแจของคลัง: ตั้ง key pass ครั้งแรก · ปลดล็อก/ล็อก · เปลี่ยน key pass · กุญแจต่อลูกค้า (สร้าง/หมุน/ทำลาย)
/// root key อยู่ในหน่วยความจำเฉพาะช่วงที่ใช้ และพักแบบเข้ารหัสใน <see cref="NisVaultSessionStore"/> ระหว่างที่คลังปลดล็อก
/// ไม่มี interface — register ใน Program.cs
/// </summary>
public class NisVaultKeyService(DatabaseContext db, NisVaultOptions options, NisVaultSessionStore sessions)
{
    private const int MinKeyPassLength = 14;
    private const int MaxKeyPassLength = 200;

    /// <summary>สถานะกุญแจของบริษัท — null = ยังไม่เคยตั้ง key pass</summary>
    public Task<NisVaultKeyState?> StateAsync(string cmpId, CancellationToken ct) =>
        db.NisVaultKeyStates.AsNoTracking().FirstOrDefaultAsync(k => k.CmpId == cmpId, ct);

    /// <summary>คลังปลดล็อกอยู่ถึงเมื่อไร — null = ล็อก · ไม่เลื่อนเวลาล็อกอัตโนมัติ</summary>
    public async Task<DateTimeOffset?> UnlockedUntilAsync(string cmpId) =>
        (await sessions.GetAsync(cmpId, touch: false))?.ExpiresAt;

    /// <summary>root key สำหรับงานที่ต้องเข้ารหัส/ถอดรหัส — โยน 423 เมื่อคลังล็อก · เรียกแล้วเลื่อนเวลาล็อกอัตโนมัติ</summary>
    public async Task<byte[]> RequireRootKeyAsync(string cmpId) =>
        (await sessions.GetAsync(cmpId, touch: true))?.RootKey ?? throw NisVaultException.Locked();

    private static void ValidateKeyPass(string? keyPass)
    {
        if (string.IsNullOrEmpty(keyPass) || keyPass.Length < MinKeyPassLength)
            throw NisVaultException.Invalid($"key pass ต้องยาวอย่างน้อย {MinKeyPassLength} ตัวอักษร");
        if (keyPass.Length > MaxKeyPassLength)
            throw NisVaultException.Invalid($"key pass ยาวได้ไม่เกิน {MaxKeyPassLength} ตัวอักษร");
        if (keyPass.Distinct().Count() < 6)
            throw NisVaultException.Invalid("key pass เดาง่ายเกินไป ใช้วลีที่มีตัวอักษรหลากหลายกว่านี้");
    }

    /// <summary>
    /// ตั้ง key pass ครั้งแรกของบริษัท — สุ่ม root key แล้วห่อด้วยกุญแจจาก key pass + server key
    /// ผู้ตั้งกลายเป็นผู้ถือ key pass คนแรก · คลังอยู่ในสถานะปลดล็อกทันที
    /// </summary>
    public async Task SetupAsync(NisVaultUser user, string? keyPass, CancellationToken ct)
    {
        ValidateKeyPass(keyPass);
        var serverKey = options.ServerKey();
        if (await db.NisVaultKeyStates.AnyAsync(k => k.CmpId == user.CmpId, ct))
            throw new NisVaultException(409, "already_initialized", "คลังนี้ตั้ง key pass ไว้แล้ว");

        var salt = NisVaultCrypto.RandomBytes(16);
        var rootKey = NisVaultCrypto.RandomBytes(NisVaultCrypto.KeySize);
        var kek = NisVaultCrypto.DeriveKek(keyPass!, salt, serverKey,
            NisVaultCrypto.DefaultArgonMemoryKb, NisVaultCrypto.DefaultArgonIterations, NisVaultCrypto.DefaultArgonParallelism);
        try
        {
            db.NisVaultKeyStates.Add(new NisVaultKeyState
            {
                CmpId = user.CmpId,
                Salt = salt,
                ArgonMemoryKb = NisVaultCrypto.DefaultArgonMemoryKb,
                ArgonIterations = NisVaultCrypto.DefaultArgonIterations,
                ArgonParallelism = NisVaultCrypto.DefaultArgonParallelism,
                WrappedRootKey = NisVaultCrypto.Seal(kek, rootKey, NisVaultCrypto.RootContext(user.CmpId)),
                CreatedBy = user.Username,
                UpdatedBy = user.Username,
            });
            if (!await db.NisVaultAccesses.AnyAsync(a => a.CmpId == user.CmpId && a.Username == user.Username && a.AccessLevel == NisVaultKinds.KeyHolder, ct))
            {
                db.NisVaultAccesses.Add(new NisVaultAccess
                {
                    CmpId = user.CmpId,
                    Username = user.Username,
                    CustomerCode = NisVaultKinds.AllCustomers,
                    AccessLevel = NisVaultKinds.KeyHolder,
                    GrantedBy = user.Username,
                });
            }
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // อีก request ตั้งไปก่อนแล้ว (PK ชน)
                throw new NisVaultException(409, "already_initialized", "คลังนี้ตั้ง key pass ไว้แล้ว");
            }
            await sessions.SetAsync(user.CmpId, rootKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
            CryptographicOperations.ZeroMemory(rootKey);
        }
    }

    /// <summary>
    /// ปลดล็อกด้วย key pass กลาง — ผิดครบเพดานแล้วล็อกการลองทั้งบริษัทชั่วคราว (นับในฐานข้อมูล มีผลทุก replica)
    /// คืน false เมื่อ key pass ผิด
    /// </summary>
    public async Task<bool> UnlockAsync(NisVaultUser user, string? keyPass, CancellationToken ct)
    {
        var serverKey = options.ServerKey();
        var state = await db.NisVaultKeyStates.FirstOrDefaultAsync(k => k.CmpId == user.CmpId, ct)
            ?? throw new NisVaultException(409, "not_initialized", "คลังนี้ยังไม่ได้ตั้ง key pass");
        if (state.LockedUntil is { } until && until > DateTimeOffset.UtcNow)
            throw new NisVaultException(429, "unlock_locked", "ใส่ key pass ผิดหลายครั้ง ลองใหม่ภายหลัง");
        if (string.IsNullOrEmpty(keyPass) || keyPass.Length > MaxKeyPassLength)
            return await RecordFailureAsync(state, ct);

        var rootKey = TryOpenRoot(state, keyPass, serverKey);
        if (rootKey is null) return await RecordFailureAsync(state, ct);
        try
        {
            if (state.FailedUnlocks != 0 || state.LockedUntil != null)
            {
                state.FailedUnlocks = 0;
                state.LockedUntil = null;
                await db.SaveChangesAsync(ct);
            }
            await sessions.SetAsync(user.CmpId, rootKey);
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rootKey);
        }
    }

    private async Task<bool> RecordFailureAsync(NisVaultKeyState state, CancellationToken ct)
    {
        state.FailedUnlocks++;
        if (state.FailedUnlocks >= options.MaxFailedUnlocks)
        {
            state.FailedUnlocks = 0;
            state.LockedUntil = DateTimeOffset.UtcNow.AddMinutes(options.UnlockLockMinutes);
        }
        await db.SaveChangesAsync(ct);
        return false;
    }

    private static byte[]? TryOpenRoot(NisVaultKeyState state, string keyPass, byte[] serverKey)
    {
        var kek = NisVaultCrypto.DeriveKek(keyPass, state.Salt, serverKey, state.ArgonMemoryKb, state.ArgonIterations, state.ArgonParallelism);
        try
        {
            return NisVaultCrypto.Open(kek, state.WrappedRootKey, NisVaultCrypto.RootContext(state.CmpId));
        }
        catch (CryptographicException)
        {
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    /// <summary>ล็อกคลังทันที</summary>
    public Task LockAsync(string cmpId) => sessions.RemoveAsync(cmpId);

    /// <summary>
    /// เปลี่ยน key pass — ห่อ root key ใหม่ด้วย key pass ใหม่ (salt ใหม่) · root key เดิม จึงไม่ต้องเข้ารหัสรายการใหม่
    /// คืน false เมื่อ key pass ปัจจุบันผิด (นับเป็นการใส่ผิดเหมือนตอนปลดล็อก)
    /// </summary>
    public async Task<bool> ChangeKeyPassAsync(NisVaultUser user, string? current, string? next, CancellationToken ct)
    {
        ValidateKeyPass(next);
        if (current == next) throw NisVaultException.Invalid("key pass ใหม่ต้องไม่ซ้ำกับของเดิม");
        var serverKey = options.ServerKey();
        var state = await db.NisVaultKeyStates.FirstOrDefaultAsync(k => k.CmpId == user.CmpId, ct)
            ?? throw new NisVaultException(409, "not_initialized", "คลังนี้ยังไม่ได้ตั้ง key pass");
        if (state.LockedUntil is { } until && until > DateTimeOffset.UtcNow)
            throw new NisVaultException(429, "unlock_locked", "ใส่ key pass ผิดหลายครั้ง ลองใหม่ภายหลัง");

        var rootKey = string.IsNullOrEmpty(current) || current.Length > MaxKeyPassLength ? null : TryOpenRoot(state, current, serverKey);
        if (rootKey is null) return await RecordFailureAsync(state, ct);

        var salt = NisVaultCrypto.RandomBytes(16);
        var kek = NisVaultCrypto.DeriveKek(next!, salt, serverKey,
            NisVaultCrypto.DefaultArgonMemoryKb, NisVaultCrypto.DefaultArgonIterations, NisVaultCrypto.DefaultArgonParallelism);
        try
        {
            state.Salt = salt;
            state.ArgonMemoryKb = NisVaultCrypto.DefaultArgonMemoryKb;
            state.ArgonIterations = NisVaultCrypto.DefaultArgonIterations;
            state.ArgonParallelism = NisVaultCrypto.DefaultArgonParallelism;
            state.WrappedRootKey = NisVaultCrypto.Seal(kek, rootKey, NisVaultCrypto.RootContext(state.CmpId));
            state.KeyPassVersion++;
            state.FailedUnlocks = 0;
            state.LockedUntil = null;
            state.UpdatedBy = user.Username;
            state.UpdatedDate = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
            CryptographicOperations.ZeroMemory(rootKey);
        }
    }

    /// <summary>
    /// กุญแจของลูกค้า — สร้างให้เมื่อยังไม่มีและ <paramref name="createIfMissing"/> เป็น true
    /// กุญแจที่ถูกทำลายแล้ว = 410 (รหัสของลูกค้านั้นอ่านไม่ได้อีก และเพิ่มรหัสใหม่ไม่ได้จนกว่าจะสร้างกุญแจใหม่ผ่านการหมุน)
    /// ผู้เรียกต้องล้างค่ากุญแจที่ได้ (<see cref="CryptographicOperations.ZeroMemory"/>) เมื่อใช้เสร็จ
    /// </summary>
    public async Task<(byte[] Key, int Version)> CustomerKeyAsync(string cmpId, string customerCode, bool createIfMissing, CancellationToken ct)
    {
        var rootKey = await RequireRootKeyAsync(cmpId);
        try
        {
            var row = await db.NisVaultCustomerKeys.FirstOrDefaultAsync(k => k.CmpId == cmpId && k.CustomerCode == customerCode, ct);
            if (row is null)
            {
                if (!createIfMissing) throw NisVaultException.NotFound("ยังไม่มีกุญแจของลูกค้ารายนี้");
                var key = NisVaultCrypto.RandomBytes(NisVaultCrypto.KeySize);
                row = new NisVaultCustomerKey
                {
                    CmpId = cmpId,
                    CustomerCode = customerCode,
                    WrappedKey = NisVaultCrypto.Seal(rootKey, key, NisVaultCrypto.CustomerKeyContext(cmpId, customerCode, 1)),
                };
                db.NisVaultCustomerKeys.Add(row);
                try
                {
                    await db.SaveChangesAsync(ct);
                    return (key, row.KeyVersion);
                }
                catch (DbUpdateException)
                {
                    // อีก request สร้างไปก่อน (unique ชน) — ทิ้งของเราแล้วอ่านของที่ชนะ
                    CryptographicOperations.ZeroMemory(key);
                    db.Entry(row).State = EntityState.Detached;
                    row = await db.NisVaultCustomerKeys.FirstAsync(k => k.CmpId == cmpId && k.CustomerCode == customerCode, ct);
                }
            }
            if (row.Status != "active" || row.WrappedKey is null)
                throw new NisVaultException(410, "customer_key_destroyed", "กุญแจของลูกค้ารายนี้ถูกทำลายแล้ว รหัสที่เก็บไว้อ่านไม่ได้อีก");
            return (NisVaultCrypto.Open(rootKey, row.WrappedKey, NisVaultCrypto.CustomerKeyContext(cmpId, customerCode, row.KeyVersion)), row.KeyVersion);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rootKey);
        }
    }

    /// <summary>
    /// หมุนกุญแจลูกค้า — สร้างกุญแจใหม่แล้วห่อ DEK ของทุกความลับของลูกค้านั้นใหม่ใน transaction เดียว
    /// ตัวความลับไม่ถูกเข้ารหัสใหม่ (DEK เดิม) จึงเร็วและไม่เสี่ยงข้อมูลเสียกลางทาง · กุญแจที่ถูกทำลายแล้วหมุนเพื่อเริ่มใหม่ได้
    /// คืนจำนวนความลับที่ห่อใหม่
    /// </summary>
    public async Task<int> RotateCustomerKeyAsync(string cmpId, string customerCode, CancellationToken ct)
    {
        var rootKey = await RequireRootKeyAsync(cmpId);
        byte[]? oldKey = null;
        var newKey = NisVaultCrypto.RandomBytes(NisVaultCrypto.KeySize);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var row = await db.NisVaultCustomerKeys.FirstOrDefaultAsync(k => k.CmpId == cmpId && k.CustomerCode == customerCode, ct)
                ?? throw NisVaultException.NotFound("ยังไม่มีกุญแจของลูกค้ารายนี้");

            var newVersion = row.KeyVersion + 1;
            var rewrapped = 0;
            if (row.Status == "active" && row.WrappedKey is not null)
            {
                oldKey = NisVaultCrypto.Open(rootKey, row.WrappedKey, NisVaultCrypto.CustomerKeyContext(cmpId, customerCode, row.KeyVersion));
                var itemIds = db.NisVaultItems.Where(i => i.CmpId == cmpId && i.CustomerCode == customerCode).Select(i => i.Id);
                var secrets = await db.NisVaultSecrets.Where(s => s.CmpId == cmpId && itemIds.Contains(s.ItemId)).ToListAsync(ct);
                foreach (var secret in secrets)
                {
                    var dek = NisVaultCrypto.Open(oldKey, secret.WrappedDek, NisVaultCrypto.DekContext(secret.Id));
                    secret.WrappedDek = NisVaultCrypto.Seal(newKey, dek, NisVaultCrypto.DekContext(secret.Id));
                    secret.CustomerKeyVersion = newVersion;
                    CryptographicOperations.ZeroMemory(dek);
                    rewrapped++;
                }
            }

            row.WrappedKey = NisVaultCrypto.Seal(rootKey, newKey, NisVaultCrypto.CustomerKeyContext(cmpId, customerCode, newVersion));
            row.KeyVersion = newVersion;
            row.Status = "active";
            row.RotatedDate = DateTimeOffset.UtcNow;
            row.DestroyedDate = null;
            row.DestroyedBy = null;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return rewrapped;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rootKey);
            CryptographicOperations.ZeroMemory(newKey);
            if (oldKey is not null) CryptographicOperations.ZeroMemory(oldKey);
        }
    }

    /// <summary>
    /// ทำลายกุญแจลูกค้า (เช่น หมดสัญญา) — ลบกุญแจที่ห่อไว้ทิ้ง ทำให้รหัสทุกรายการของลูกค้านั้นอ่านไม่ได้ถาวร
    /// ย้อนกลับไม่ได้ · รายการและ log ยังอยู่ · คืนจำนวนรายการที่ได้รับผล
    /// </summary>
    public async Task<int> DestroyCustomerKeyAsync(NisVaultUser user, string customerCode, CancellationToken ct)
    {
        var row = await db.NisVaultCustomerKeys.FirstOrDefaultAsync(k => k.CmpId == user.CmpId && k.CustomerCode == customerCode, ct)
            ?? throw NisVaultException.NotFound("ยังไม่มีกุญแจของลูกค้ารายนี้");
        if (row.Status == "destroyed") throw new NisVaultException(409, "already_destroyed", "กุญแจของลูกค้ารายนี้ถูกทำลายไปแล้ว");

        var items = await db.NisVaultItems.Where(i => i.CmpId == user.CmpId && i.CustomerCode == customerCode && !i.IsDeleted).ToListAsync(ct);
        foreach (var item in items)
        {
            item.HasPassword = false;
            item.HasTotp = false;
            item.HasBackupCodes = false;
            item.TotpBrand = "";
            item.UpdatedBy = user.Username;
            item.UpdatedDate = DateTimeOffset.UtcNow;
        }
        // ลบ ciphertext ด้วย ไม่ปล่อยให้ค้างรอวันที่กุญแจอาจถูกกู้จาก backup
        var itemIds = db.NisVaultItems.Where(i => i.CmpId == user.CmpId && i.CustomerCode == customerCode).Select(i => i.Id);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.NisVaultSecrets.Where(s => s.CmpId == user.CmpId && itemIds.Contains(s.ItemId)).ExecuteDeleteAsync(ct);
        row.WrappedKey = null;
        row.Status = "destroyed";
        row.DestroyedDate = DateTimeOffset.UtcNow;
        row.DestroyedBy = user.Username;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return items.Count;
    }
}
