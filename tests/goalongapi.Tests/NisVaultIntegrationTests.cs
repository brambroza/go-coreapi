using System.Text;
using goalongapi.Data;
using goalongapi.DB;
using goalongapi.Dtos.Nis;
using goalongapi.Helpers;
using goalongapi.Models.Nis;
using goalongapi.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace goalongapi.Tests;

/// <summary>
/// ทดสอบคลังกับ SQL Server จริง: รัน migration 20261204_AddNisVault.sql ลงฐานชั่วคราว แล้วเดิน flow ผ่าน service ตัวจริง
/// ต้องตั้ง VAULT_TEST_SQL เป็น connection string ของ SQL Server ทดสอบ (ห้ามชี้ฐานจริง — เทสต์สร้างและลบฐานของตัวเอง) เช่น
/// <code>VAULT_TEST_SQL="Server=127.0.0.1,51439;User Id=sa;Password=...;TrustServerCertificate=true" dotnet test</code>
/// ไม่ตั้ง = ข้าม
/// </summary>
public sealed class NisVaultIntegrationTests : IAsyncLifetime
{
    private const string KeyPass = "central key pass 2026!";
    private const string CmpId = "230015";

    private readonly string? _serverConnection = Environment.GetEnvironmentVariable("VAULT_TEST_SQL");
    private readonly string _database = "vault_test_" + Guid.NewGuid().ToString("N")[..12];
    private IConfiguration _configuration = null!;
    private NisVaultOptions _options = null!;
    private NisVaultSessionStore _sessions = null!;

    private readonly NisVaultUser _manager = new(CmpId, "manager", true, "10.0.0.1", "test-agent");
    private readonly NisVaultUser _staff = new(CmpId, "staff", false, "10.0.0.2", "test-agent");

    private string DatabaseConnection => new SqlConnectionStringBuilder(_serverConnection) { InitialCatalog = _database }.ConnectionString;

    public async Task InitializeAsync()
    {
        if (_serverConnection is null) return;

        await ExecuteAsync(_serverConnection, $"CREATE DATABASE [{_database}]");
        var migration = await File.ReadAllTextAsync(Path.Combine(RepoRoot(), "Database", "Migrations", "20261204_AddNisVault.sql"));
        // รันสองรอบ: script ต้อง idempotent
        for (var round = 0; round < 2; round++)
            foreach (var batch in SplitBatches(migration))
                await ExecuteAsync(DatabaseConnection, batch);

        // ทะเบียนอุปกรณ์เป็นของ migration อื่น — สร้างเท่าที่ entity NisEquipment ใช้
        await ExecuteAsync(DatabaseConnection, @"
CREATE TABLE dbo.NisEquipment (
    Id uniqueidentifier NOT NULL PRIMARY KEY, CmpId nvarchar(50) NOT NULL, CustomerCode nvarchar(50) NOT NULL,
    RackName nvarchar(200) NOT NULL, RackLocation nvarchar(200) NOT NULL, UPosition int NULL, DeviceName nvarchar(200) NOT NULL,
    SerialNo nvarchar(200) NOT NULL, Model nvarchar(200) NOT NULL, Brand nvarchar(200) NOT NULL, Note nvarchar(1000) NOT NULL,
    CreatedBy nvarchar(100) NOT NULL, CreatedDate datetime NOT NULL, UpdatedBy nvarchar(100) NOT NULL, UpdatedDate datetime NOT NULL);");

        _configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:ConnectionSQLServer"] = DatabaseConnection,
            ["NisVault:ServerKey"] = Convert.ToBase64String(Enumerable.Repeat((byte)5, 32).ToArray()),
            ["NisVault:MaxFailedUnlocks"] = "3",
        }).Build();
        _options = new NisVaultOptions(_configuration);
        _sessions = new NisVaultSessionStore(_options, NullLogger<NisVaultSessionStore>.Instance);
    }

    public async Task DisposeAsync()
    {
        if (_serverConnection is null) return;
        SqlConnection.ClearAllPools();
        await ExecuteAsync(_serverConnection, $"ALTER DATABASE [{_database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_database}]");
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "goalongapi.csproj"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("goalongapi.csproj not found above the test directory");
    }

    private static IEnumerable<string> SplitBatches(string script)
    {
        var batch = new StringBuilder();
        foreach (var line in script.Split('\n'))
        {
            if (line.Trim().Equals("GO", StringComparison.OrdinalIgnoreCase))
            {
                if (batch.ToString().Trim().Length > 0) yield return batch.ToString();
                batch.Clear();
            }
            else
            {
                batch.Append(line).Append('\n');
            }
        }
        if (batch.ToString().Trim().Length > 0) yield return batch.ToString();
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>ชุด service ใหม่บน DbContext ใหม่ — เหมือนหนึ่ง HTTP request · สถานะปลดล็อกแชร์ผ่าน session store ตัวเดียว</summary>
    private (DatabaseContext Db, NisVaultKeyService Keys, NisVaultService Vault, NisVaultAuditService Audit) Scope()
    {
        var db = new DatabaseContext(new DbContextOptionsBuilder<DatabaseContext>().UseSqlServer(DatabaseConnection).Options);
        var audit = new NisVaultAuditService(new DbConnectionFactory(_configuration), db);
        var keys = new NisVaultKeyService(db, _options, _sessions);
        return (db, keys, new NisVaultService(db, keys, audit), audit);
    }

    private static NisVaultItemRequest ItemRequest(string name, string? password = null) => new()
    {
        CustomerCode = "C001", CustomerName = "โรงพยาบาลเมืองใหม่", Name = name, Kind = "server", Host = "10.10.1.5", Protocol = "ssh", Port = 22,
        Username = "root", RotateDays = 90, Password = password,
    };

    private static NisVaultRevealRequest Reveal(int? version = null) => new() { Reason = "ตรวจ backup ประจำเดือน", VersionNo = version };

    private static async Task<NisVaultException> ThrowsVaultAsync(Func<Task> action, int status)
    {
        var exception = await Assert.ThrowsAsync<NisVaultException>(action);
        Assert.Equal(status, exception.Status);
        return exception;
    }

    [SkippableFact]
    public async Task Vault_end_to_end()
    {
        Skip.If(_serverConnection is null, "VAULT_TEST_SQL not set");
        var ct = CancellationToken.None;

        // ── ตั้ง key pass ──
        await ThrowsVaultAsync(() => Scope().Keys.SetupAsync(_manager, "short", ct), 400);
        await Scope().Keys.SetupAsync(_manager, KeyPass, ct);
        await ThrowsVaultAsync(() => Scope().Keys.SetupAsync(_manager, KeyPass, ct), 409);
        Assert.NotNull(await Scope().Keys.UnlockedUntilAsync(CmpId));
        Assert.True((await Scope().Vault.PermissionsAsync(_manager, ct)).IsKeyHolder);

        // ── เพิ่มรายการ + รหัสผ่าน: ในฐานต้องไม่มี plaintext ──
        var created = await Scope().Vault.CreateAsync(_manager, ItemRequest("SRV-DB-01", "Sup3r-Secret-ภาษาไทย"), ct);
        Assert.True(created.HasPassword);
        Assert.Equal(0, created.PasswordAgeDays);
        Assert.False(created.RotationDue);
        await using (var db = Scope().Db)
        {
            var stored = await db.NisVaultSecrets.AsNoTracking().SingleAsync(s => s.ItemId == created.Id, ct);
            Assert.DoesNotContain("Sup3r-Secret", Encoding.UTF8.GetString(stored.CipherText));
            Assert.DoesNotContain("Sup3r-Secret", Encoding.Unicode.GetString(stored.CipherText));
            var state = await db.NisVaultKeyStates.AsNoTracking().SingleAsync(ct);
            Assert.DoesNotContain(KeyPass, Encoding.UTF8.GetString(state.WrappedRootKey));
        }

        // รายการ/รายละเอียดไม่มีช่องรหัสผ่าน (ตรวจที่ระดับ type ของ DTO)
        Assert.DoesNotContain(typeof(NisVaultItemDto).GetProperties(), p => p.Name.Contains("Password", StringComparison.OrdinalIgnoreCase) && p.PropertyType == typeof(string));

        // ── เปิดเผย: ได้ค่าเดิม และมี log ──
        var revealed = await Scope().Vault.RevealAsync(_manager, created.Id, Reveal(), ct);
        Assert.Equal("Sup3r-Secret-ภาษาไทย", revealed.Value);
        Assert.Equal(1, revealed.VersionNo);
        await ThrowsVaultAsync(() => Scope().Vault.RevealAsync(_manager, created.Id, new NisVaultRevealRequest { Reason = "" }, ct), 400);
        await ThrowsVaultAsync(() => Scope().Vault.RevealAsync(_manager, created.Id, new NisVaultRevealRequest { Reason = "ดู", Kind = "totp" }, ct), 400);

        // ── ล็อก: อ่าน/เขียนความลับไม่ได้ ──
        await Scope().Keys.LockAsync(CmpId);
        await ThrowsVaultAsync(() => Scope().Vault.RevealAsync(_manager, created.Id, Reveal(), ct), 423);
        await ThrowsVaultAsync(() => Scope().Vault.SetPasswordAsync(_manager, created.Id, new NisVaultPasswordRequest { Password = "x" }, ct), 423);
        Assert.Equal("SRV-DB-01", (await Scope().Vault.ListAsync(_manager, null, null, null, ct)).Single().Name); // รายการยังดูได้ตอนล็อก

        Assert.False(await Scope().Keys.UnlockAsync(_manager, "wrong key pass 12345", ct));
        Assert.True(await Scope().Keys.UnlockAsync(_manager, KeyPass, ct));

        // ── เปลี่ยนรหัส: รุ่นเก่าเก็บเป็นประวัติ ──
        await Scope().Vault.SetPasswordAsync(_manager, created.Id, new NisVaultPasswordRequest { Password = "New-Passw0rd", Reason = "ครบรอบ 90 วัน" }, ct);
        Assert.Equal("New-Passw0rd", (await Scope().Vault.RevealAsync(_manager, created.Id, Reveal(), ct)).Value);
        Assert.Equal("Sup3r-Secret-ภาษาไทย", (await Scope().Vault.RevealAsync(_manager, created.Id, Reveal(1), ct)).Value);
        var detail = await Scope().Vault.GetAsync(_manager, created.Id, ct);
        Assert.Equal([2, 1], detail.PasswordHistory.Select(h => h.VersionNo));
        Assert.True(detail.PasswordHistory[0].IsCurrent);

        // ── สิทธิ์ staff ──
        await ThrowsVaultAsync(() => Scope().Vault.GetAsync(_staff, created.Id, ct), 404);
        Assert.Empty(await Scope().Vault.ListAsync(_staff, null, null, null, ct));
        await ThrowsVaultAsync(() => Scope().Vault.CreateAsync(_staff, ItemRequest("X"), ct), 403);
        await ThrowsVaultAsync(() => Scope().Vault.LogAsync(_staff, null, null, null, null, null, 50, ct), 403);

        await using (var db = Scope().Db)
        {
            db.NisVaultAccesses.Add(new NisVaultAccess { CmpId = CmpId, Username = "staff", CustomerCode = "C001", AccessLevel = NisVaultKinds.View, GrantedBy = "manager" });
            await db.SaveChangesAsync(ct);
        }
        Assert.Equal("New-Passw0rd", (await Scope().Vault.RevealAsync(_staff, created.Id, Reveal(), ct)).Value);
        await ThrowsVaultAsync(() => Scope().Vault.SetPasswordAsync(_staff, created.Id, new NisVaultPasswordRequest { Password = "hacked" }, ct), 403);
        Assert.False((await Scope().Vault.GetAsync(_staff, created.Id, ct)).Item.CanEdit);
        Assert.Empty((await Scope().Vault.GetAsync(_staff, created.Id, ct)).RecentAccess); // staff ไม่เห็นว่าใครเข้าถึง

        // ผู้ใช้บริษัทอื่นมองไม่เห็นแม้รู้ Id
        var outsider = new NisVaultUser("999999", "manager", true, "", "");
        await ThrowsVaultAsync(() => Scope().Vault.GetAsync(outsider, created.Id, ct), 404);
        await ThrowsVaultAsync(() => Scope().Vault.RevealAsync(outsider, created.Id, Reveal(), ct), 404);

        // ── 2FA ของอุปกรณ์ ──
        const string totpSecret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
        var preview = NisVaultService.PreviewTotp(totpSecret);
        await ThrowsVaultAsync(() => Scope().Vault.SetDevice2FaAsync(_manager, created.Id,
            new NisVaultDevice2FaRequest { Brand = "synology", Secret = totpSecret, VerifyCode = "000000" }, ct), 400);
        await Scope().Vault.SetDevice2FaAsync(_manager, created.Id,
            new NisVaultDevice2FaRequest { Brand = "synology", Secret = totpSecret, VerifyCode = preview.Code, BackupCodes = "AAAA-1111\nBBBB-2222" }, ct);

        var issued = await Scope().Vault.TotpAsync(_manager, created.Id, "เข้า DSM", ct);
        var expectedNow = NisVaultCrypto.TotpCode(new NisVaultCrypto.TotpParams(totpSecret), DateTimeOffset.UtcNow).Code;
        var expectedBefore = NisVaultCrypto.TotpCode(new NisVaultCrypto.TotpParams(totpSecret), DateTimeOffset.UtcNow.AddSeconds(-30)).Code;
        Assert.Contains(issued.Code, new[] { expectedNow, expectedBefore });
        Assert.Equal("AAAA-1111\nBBBB-2222", (await Scope().Vault.RevealAsync(_manager, created.Id,
            new NisVaultRevealRequest { Reason = "มือถือหาย", Kind = NisVaultKinds.BackupCodes }, ct)).Value);
        var withTotp = (await Scope().Vault.GetAsync(_manager, created.Id, ct)).Item;
        Assert.True(withTotp.HasTotp && withTotp.HasBackupCodes);
        Assert.Equal("synology", withTotp.TotpBrand);

        // ── หมุนกุญแจลูกค้า: ทุกความลับยังอ่านได้ ──
        var rewrapped = await Scope().Keys.RotateCustomerKeyAsync(CmpId, "C001", ct);
        Assert.Equal(4, rewrapped); // รหัสผ่าน 2 รุ่น + totp + backup codes
        Assert.Equal("New-Passw0rd", (await Scope().Vault.RevealAsync(_manager, created.Id, Reveal(), ct)).Value);
        Assert.Equal("Sup3r-Secret-ภาษาไทย", (await Scope().Vault.RevealAsync(_manager, created.Id, Reveal(1), ct)).Value);

        // ── เปลี่ยน key pass ──
        Assert.False(await Scope().Keys.ChangeKeyPassAsync(_manager, "not the key pass 1234", "brand new key pass 2027", ct));
        Assert.True(await Scope().Keys.ChangeKeyPassAsync(_manager, KeyPass, "brand new key pass 2027", ct));
        await Scope().Keys.LockAsync(CmpId);
        Assert.False(await Scope().Keys.UnlockAsync(_manager, KeyPass, ct));
        Assert.True(await Scope().Keys.UnlockAsync(_manager, "brand new key pass 2027", ct));
        Assert.Equal("New-Passw0rd", (await Scope().Vault.RevealAsync(_manager, created.Id, Reveal(), ct)).Value);

        // ── ทะเบียนอุปกรณ์ ──
        var equipmentId = Guid.NewGuid();
        await ExecuteAsync(DatabaseConnection, $@"
INSERT INTO dbo.NisEquipment (Id, CmpId, CustomerCode, RackName, RackLocation, UPosition, DeviceName, SerialNo, Model, Brand, Note, CreatedBy, CreatedDate, UpdatedBy, UpdatedDate)
VALUES ('{equipmentId}', '{CmpId}', 'C001', N'Rack A', N'ห้อง IT ชั้น 2', 16, N'NAS-HOSP-01', N'21A0QRN88421', N'RS1221+', N'Synology', N'', N't', GETDATE(), N't', GETDATE());");
        var registry = await Scope().Vault.EquipmentAsync(_manager, "C001", ct);
        Assert.Equal(0, registry.Single().VaultItemCount);

        var import = new NisVaultImportRequest { CustomerCode = "C001", CustomerName = "โรงพยาบาลเมืองใหม่", Rows = [new NisVaultImportRow { EquipmentId = equipmentId, Kind = "nas" }] };
        Assert.Equal((1, 0), await Scope().Vault.ImportEquipmentAsync(_manager, import, ct));
        Assert.Equal((0, 1), await Scope().Vault.ImportEquipmentAsync(_manager, import, ct));
        await ThrowsVaultAsync(() => Scope().Vault.ImportEquipmentAsync(_manager,
            new NisVaultImportRequest { CustomerCode = "C002", CustomerName = "อื่น", Rows = import.Rows }, ct), 400); // ผูกข้ามลูกค้าไม่ได้

        var imported = (await Scope().Vault.ListAsync(_manager, "C001", "nas", null, ct)).Single();
        Assert.False(imported.HasPassword);
        Assert.Equal("NAS-HOSP-01", imported.Name);
        Assert.Equal("Synology", imported.Equipment!.Brand);
        Assert.False(imported.EquipmentMissing);

        // แถวทะเบียนถูกลบ: รายการในคลังยังอยู่ และถูกติดป้าย
        await ExecuteAsync(DatabaseConnection, $"DELETE FROM dbo.NisEquipment WHERE Id = '{equipmentId}'");
        var orphan = (await Scope().Vault.ListAsync(_manager, "C001", "nas", null, ct)).Single();
        Assert.True(orphan.EquipmentMissing);
        Assert.Null(orphan.Equipment);
        Assert.Equal("NAS-HOSP-01", orphan.Name);

        // ── log: ครบ ตรวจสาย hash ผ่าน และแก้/ลบไม่ได้ ──
        var log = await Scope().Vault.LogAsync(_manager, null, null, null, null, null, 200, ct);
        Assert.Contains(log, l => l.Action == "reveal" && l.Result == "ok" && l.Username == "staff" && l.Reason == "ตรวจ backup ประจำเดือน");
        Assert.Contains(log, l => l.Action == "item.update" && l.Result == "denied" && l.Username == "staff");
        Assert.Contains(log, l => l.Action == "password.change" && l.Reason == "ครบรอบ 90 วัน");
        Assert.Contains(log, l => l.Action == "totp.issue");
        Assert.All(log, l => Assert.DoesNotContain("Passw0rd", l.Detail + l.Reason + l.ItemName));
        Assert.NotEmpty(await Scope().Vault.LogAsync(_manager, "denied", null, null, null, null, 50, ct));

        var (checkedRows, firstBroken) = await Scope().Audit.VerifyAsync(CmpId, ct);
        Assert.True(checkedRows >= log.Count);
        Assert.Null(firstBroken);

        await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(DatabaseConnection, "UPDATE dbo.NisVaultAccessLog SET Username = N'someone-else'"));
        await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(DatabaseConnection, "DELETE FROM dbo.NisVaultAccessLog"));

        // ถ้ามีคนปิด trigger แล้วแก้ log — การตรวจสาย hash ต้องจับได้
        await ExecuteAsync(DatabaseConnection, "DISABLE TRIGGER dbo.TR_NisVaultAccessLog_Immutable ON dbo.NisVaultAccessLog");
        await ExecuteAsync(DatabaseConnection, "UPDATE dbo.NisVaultAccessLog SET Username = N'someone-else' WHERE Id = (SELECT MIN(Id) + 2 FROM dbo.NisVaultAccessLog)");
        await ExecuteAsync(DatabaseConnection, "ENABLE TRIGGER dbo.TR_NisVaultAccessLog_Immutable ON dbo.NisVaultAccessLog");
        Assert.NotNull((await Scope().Audit.VerifyAsync(CmpId, ct)).FirstBrokenId);

        // ── ลบรายการ ──
        await ThrowsVaultAsync(() => Scope().Vault.DeleteAsync(_manager, imported.Id, "", ct), 400);
        await Scope().Vault.DeleteAsync(_manager, imported.Id, "เลิกใช้เครื่องนี้", ct);
        await ThrowsVaultAsync(() => Scope().Vault.GetAsync(_manager, imported.Id, ct), 404);

        // ── ทำลายกุญแจลูกค้า: รหัสอ่านไม่ได้อีก และ ciphertext ถูกลบ ──
        Assert.Equal(1, await Scope().Keys.DestroyCustomerKeyAsync(_manager, "C001", ct));
        await Assert.ThrowsAsync<NisVaultException>(() => Scope().Vault.RevealAsync(_manager, created.Id, Reveal(), ct));
        await using (var db = Scope().Db)
        {
            Assert.Equal(0, await db.NisVaultSecrets.CountAsync(ct));
            Assert.False((await db.NisVaultItems.AsNoTracking().SingleAsync(i => i.Id == created.Id, ct)).HasPassword);
        }
        await ThrowsVaultAsync(() => Scope().Vault.SetPasswordAsync(_manager, created.Id, new NisVaultPasswordRequest { Password = "again" }, ct), 410);

        // ── ใส่ key pass ผิดซ้ำ: ล็อกการลองทั้งบริษัท แม้ใส่ถูกในครั้งถัดไป ──
        await Scope().Keys.LockAsync(CmpId);
        for (var attempt = 0; attempt < 3; attempt++)
            Assert.False(await Scope().Keys.UnlockAsync(_manager, "wrong key pass 12345", ct));
        await ThrowsVaultAsync(() => Scope().Keys.UnlockAsync(_manager, "brand new key pass 2027", ct), 429);
    }
}
