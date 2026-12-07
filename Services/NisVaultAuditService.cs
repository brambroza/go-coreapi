using System.Data;
using goalongapi.Data;
using goalongapi.DB;
using goalongapi.Helpers;
using goalongapi.Models.Nis;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace goalongapi.Services;

/// <summary>หนึ่งเหตุการณ์ที่จะลงบันทึกการเข้าถึง — ห้ามใส่รหัสผ่าน, TOTP secret, key pass หรือ token ในช่องใดเลย</summary>
public sealed record NisVaultAuditEntry(
    string Action,
    bool Ok = true,
    Guid? ItemId = null,
    string ItemName = "",
    string CustomerCode = "",
    string CustomerName = "",
    string Reason = "",
    string Detail = "");

/// <summary>
/// บันทึกการเข้าถึงของคลัง — เพิ่มได้อย่างเดียว แต่ละแถวมี hash ที่ต่อจากแถวก่อน (ต่อบริษัท)
/// เขียนด้วย connection ของตัวเอง ไม่ร่วม transaction กับงานหลัก: งานหลักล้มแล้ว log "ถูกปฏิเสธ" ต้องยังอยู่
/// ไม่มี interface — register ใน Program.cs
/// </summary>
public class NisVaultAuditService(DbConnectionFactory connections, DatabaseContext db)
{
    /// <summary>ชื่อ action ทั้งหมด — frontend ใช้ชุดเดียวกันในการกรอง (go-crm-24v4 src/types/nis/vault.ts)</summary>
    public static class Actions
    {
        public const string Reveal = "reveal";
        public const string Copy = "copy";
        public const string TotpIssue = "totp.issue";
        public const string PasswordChange = "password.change";
        public const string ItemCreate = "item.create";
        public const string ItemUpdate = "item.update";
        public const string ItemDelete = "item.delete";
        public const string ItemImport = "item.import";
        public const string Device2FaSet = "device2fa.set";
        public const string Device2FaRemove = "device2fa.remove";
        public const string AccessGrant = "access.grant";
        public const string AccessRevoke = "access.revoke";
        public const string VaultSetup = "vault.setup";
        public const string VaultUnlock = "vault.unlock";
        public const string VaultLock = "vault.lock";
        public const string KeyPassChange = "keypass.change";
        public const string CustomerKeyRotate = "customerkey.rotate";
        public const string CustomerKeyDestroy = "customerkey.destroy";
        public const string MfaEnroll = "mfa.enroll";
        public const string MfaStepUp = "mfa.stepup";
        public const string MfaReset = "mfa.reset";
    }

    private static readonly byte[] Genesis = new byte[32];

    /// <summary>
    /// ลง log หนึ่งแถว — โยน exception ถ้าเขียนไม่ได้ ผู้เรียกที่กำลังจะเปิดเผยความลับต้องเรียกก่อนส่งความลับออก
    /// เพื่อให้ "ไม่มี log = ไม่ได้รหัส"
    /// </summary>
    public async Task WriteAsync(NisVaultUser user, NisVaultAuditEntry entry, CancellationToken ct = default)
    {
        var at = DateTimeOffset.UtcNow;
        // ตัดให้เหลือ millisecond เท่ากับ datetimeoffset(3) ในฐาน ไม่งั้น hash ตอนตรวจย้อนหลังไม่ตรง
        at = new DateTimeOffset(at.Ticks - at.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
        var result = entry.Ok ? "ok" : "denied";

        await using var connection = connections.CreateConnection();
        await connection.OpenAsync(ct);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(ct);

        // เรียงการเขียนของทุก replica ต่อบริษัท ให้ hash ต่อกันเป็นสายเดียว
        await using (var lockCommand = new SqlCommand("sp_getapplock", connection, transaction) { CommandType = CommandType.StoredProcedure })
        {
            lockCommand.Parameters.AddWithValue("@Resource", "goalongapi:nisvault-log:" + user.CmpId);
            lockCommand.Parameters.AddWithValue("@LockMode", "Exclusive");
            lockCommand.Parameters.AddWithValue("@LockOwner", "Transaction");
            lockCommand.Parameters.AddWithValue("@LockTimeout", 5000);
            var returnValue = lockCommand.Parameters.Add("@ReturnValue", SqlDbType.Int);
            returnValue.Direction = ParameterDirection.ReturnValue;
            await lockCommand.ExecuteNonQueryAsync(ct);
            if ((int)returnValue.Value < 0)
                throw new NisVaultException(503, "audit_unavailable", "บันทึกการเข้าถึงไม่ว่าง ลองใหม่อีกครั้ง");
        }

        byte[] previous;
        await using (var last = new SqlCommand("SELECT TOP (1) RowHash FROM dbo.NisVaultAccessLog WHERE CmpId = @CmpId ORDER BY Id DESC", connection, transaction))
        {
            last.Parameters.Add("@CmpId", SqlDbType.NVarChar, 50).Value = user.CmpId;
            previous = await last.ExecuteScalarAsync(ct) as byte[] ?? Genesis;
        }

        var row = new NisVaultAccessLog
        {
            CmpId = user.CmpId,
            At = at,
            Username = Cut(user.Username, 100),
            Action = Cut(entry.Action, 40),
            Result = result,
            ItemId = entry.ItemId,
            ItemName = Cut(entry.ItemName, 200),
            CustomerCode = Cut(entry.CustomerCode, 50),
            CustomerName = Cut(entry.CustomerName, 300),
            Reason = Cut(entry.Reason, 500),
            Detail = Cut(entry.Detail, 500),
            Ip = Cut(user.Ip, 64),
            UserAgent = Cut(user.UserAgent, 300),
            PrevHash = previous,
        };
        row.RowHash = HashOf(row);

        const string insert = @"
INSERT INTO dbo.NisVaultAccessLog
    (CmpId, At, Username, Action, Result, ItemId, ItemName, CustomerCode, CustomerName, Reason, Detail, Ip, UserAgent, PrevHash, RowHash)
VALUES
    (@CmpId, @At, @Username, @Action, @Result, @ItemId, @ItemName, @CustomerCode, @CustomerName, @Reason, @Detail, @Ip, @UserAgent, @PrevHash, @RowHash);";
        await using (var command = new SqlCommand(insert, connection, transaction))
        {
            command.Parameters.Add("@CmpId", SqlDbType.NVarChar, 50).Value = row.CmpId;
            command.Parameters.Add("@At", SqlDbType.DateTimeOffset).Value = row.At;
            command.Parameters.Add("@Username", SqlDbType.NVarChar, 100).Value = row.Username;
            command.Parameters.Add("@Action", SqlDbType.NVarChar, 40).Value = row.Action;
            command.Parameters.Add("@Result", SqlDbType.NVarChar, 20).Value = row.Result;
            command.Parameters.Add("@ItemId", SqlDbType.UniqueIdentifier).Value = (object?)row.ItemId ?? DBNull.Value;
            command.Parameters.Add("@ItemName", SqlDbType.NVarChar, 200).Value = row.ItemName;
            command.Parameters.Add("@CustomerCode", SqlDbType.NVarChar, 50).Value = row.CustomerCode;
            command.Parameters.Add("@CustomerName", SqlDbType.NVarChar, 300).Value = row.CustomerName;
            command.Parameters.Add("@Reason", SqlDbType.NVarChar, 500).Value = row.Reason;
            command.Parameters.Add("@Detail", SqlDbType.NVarChar, 500).Value = row.Detail;
            command.Parameters.Add("@Ip", SqlDbType.NVarChar, 64).Value = row.Ip;
            command.Parameters.Add("@UserAgent", SqlDbType.NVarChar, 300).Value = row.UserAgent;
            command.Parameters.Add("@PrevHash", SqlDbType.VarBinary, 32).Value = row.PrevHash;
            command.Parameters.Add("@RowHash", SqlDbType.VarBinary, 32).Value = row.RowHash;
            await command.ExecuteNonQueryAsync(ct);
        }

        await transaction.CommitAsync(ct);
    }

    /// <summary>hash ของแถว — ลำดับช่องห้ามเปลี่ยน ไม่งั้น log เก่าทั้งหมดตรวจไม่ผ่าน</summary>
    public static byte[] HashOf(NisVaultAccessLog row) => NisVaultCrypto.ChainHash(
        row.PrevHash,
        row.CmpId,
        row.At.ToUnixTimeMilliseconds().ToString(),
        row.Username,
        row.Action,
        row.Result,
        row.ItemId?.ToString("N") ?? "",
        row.ItemName,
        row.CustomerCode,
        row.CustomerName,
        row.Reason,
        row.Detail,
        row.Ip,
        row.UserAgent);

    /// <summary>
    /// ตรวจสาย hash ทั้งบริษัท — คืนจำนวนแถวที่ตรวจ และ Id ของแถวแรกที่ผิด (null = ครบถ้วน)
    /// แถวที่ถูกลบหรือถูกแก้จะทำให้แถวนั้นหรือแถวถัดไปตรวจไม่ผ่าน
    /// </summary>
    public async Task<(int Checked, long? FirstBrokenId)> VerifyAsync(string cmpId, CancellationToken ct = default)
    {
        var previous = Genesis;
        var count = 0;
        await foreach (var row in db.NisVaultAccessLogs.AsNoTracking().Where(l => l.CmpId == cmpId).OrderBy(l => l.Id).AsAsyncEnumerable().WithCancellation(ct))
        {
            count++;
            if (!row.PrevHash.AsSpan().SequenceEqual(previous) || !HashOf(row).AsSpan().SequenceEqual(row.RowHash))
                return (count, row.Id);
            previous = row.RowHash;
        }
        return (count, null);
    }

    private static string Cut(string? value, int max)
    {
        value ??= "";
        return value.Length <= max ? value : value[..max];
    }
}
