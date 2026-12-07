using System.Security.Cryptography;
using System.Text;
using goalongapi.Helpers;
using goalongapi.Models.Nis;
using goalongapi.Services;
using Xunit;

namespace goalongapi.Tests;

public class NisVaultCryptoTests
{
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    // Argon2id ค่าเบาสำหรับเทสต์ — ค่าใช้งานจริงอยู่ใน NisVaultCrypto.DefaultArgon*
    private static byte[] Kek(string keyPass, byte[] salt, byte[] serverKey) => NisVaultCrypto.DeriveKek(keyPass, salt, serverKey, 8 * 1024, 1, 1);

    [Fact]
    public void Seal_then_Open_returns_plaintext()
    {
        var plaintext = Encoding.UTF8.GetBytes("P@ssw0rd-ภาษาไทย");
        var sealedData = NisVaultCrypto.Seal(Key, plaintext, "sec:1:password");

        Assert.Equal(plaintext, NisVaultCrypto.Open(Key, sealedData, "sec:1:password"));
        Assert.Equal(12 + plaintext.Length + 16, sealedData.Length);
    }

    [Fact]
    public void Seal_uses_a_fresh_nonce_every_time()
    {
        var plaintext = Encoding.UTF8.GetBytes("same");
        Assert.NotEqual(NisVaultCrypto.Seal(Key, plaintext, "c"), NisVaultCrypto.Seal(Key, plaintext, "c"));
    }

    [Fact]
    public void Open_rejects_wrong_context_wrong_key_and_tampering()
    {
        var sealedData = NisVaultCrypto.Seal(Key, Encoding.UTF8.GetBytes("secret"), "sec:1:password");

        // ciphertext ของแถวหนึ่งย้ายไปวางแทนอีกแถวไม่ได้
        Assert.ThrowsAny<CryptographicException>(() => NisVaultCrypto.Open(Key, sealedData, "sec:2:password"));

        var otherKey = (byte[])Key.Clone();
        otherKey[0] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => NisVaultCrypto.Open(otherKey, sealedData, "sec:1:password"));

        var tampered = (byte[])sealedData.Clone();
        tampered[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => NisVaultCrypto.Open(Key, tampered, "sec:1:password"));

        Assert.ThrowsAny<CryptographicException>(() => NisVaultCrypto.Open(Key, new byte[10], "sec:1:password"));
    }

    [Fact]
    public void Seal_rejects_keys_that_are_not_32_bytes()
    {
        Assert.Throws<ArgumentException>(() => NisVaultCrypto.Seal(new byte[16], [1], "c"));
        Assert.Throws<ArgumentException>(() => NisVaultCrypto.Open(new byte[16], new byte[40], "c"));
    }

    [Fact]
    public void DeriveKek_needs_both_the_key_pass_and_the_server_key()
    {
        var salt = Enumerable.Repeat((byte)9, 16).ToArray();
        var serverKey = Enumerable.Repeat((byte)7, 32).ToArray();
        var otherServerKey = Enumerable.Repeat((byte)8, 32).ToArray();
        var otherSalt = Enumerable.Repeat((byte)10, 16).ToArray();

        var kek = Kek("correct horse battery staple", salt, serverKey);

        Assert.Equal(32, kek.Length);
        Assert.Equal(kek, Kek("correct horse battery staple", salt, serverKey));
        Assert.NotEqual(kek, Kek("correct horse battery stapl3", salt, serverKey));
        Assert.NotEqual(kek, Kek("correct horse battery staple", salt, otherServerKey));
        Assert.NotEqual(kek, Kek("correct horse battery staple", otherSalt, serverKey));
    }

    [Fact]
    public void Key_hierarchy_round_trips_and_a_wrong_key_pass_cannot_open_the_root_key()
    {
        var salt = NisVaultCrypto.RandomBytes(16);
        var serverKey = NisVaultCrypto.RandomBytes(32);
        var rootKey = NisVaultCrypto.RandomBytes(32);
        var customerKey = NisVaultCrypto.RandomBytes(32);
        var dek = NisVaultCrypto.RandomBytes(32);
        var secretId = Guid.NewGuid();

        var wrappedRoot = NisVaultCrypto.Seal(Kek("central key pass 2026", salt, serverKey), rootKey, NisVaultCrypto.RootContext("230015"));
        var wrappedCustomerKey = NisVaultCrypto.Seal(rootKey, customerKey, NisVaultCrypto.CustomerKeyContext("230015", "C001", 1));
        var wrappedDek = NisVaultCrypto.Seal(customerKey, dek, NisVaultCrypto.DekContext(secretId));
        var cipher = NisVaultCrypto.Seal(dek, Encoding.UTF8.GetBytes("device-password"), NisVaultCrypto.SecretContext(secretId, "password"));

        var openedRoot = NisVaultCrypto.Open(Kek("central key pass 2026", salt, serverKey), wrappedRoot, NisVaultCrypto.RootContext("230015"));
        var openedCustomerKey = NisVaultCrypto.Open(openedRoot, wrappedCustomerKey, NisVaultCrypto.CustomerKeyContext("230015", "C001", 1));
        var openedDek = NisVaultCrypto.Open(openedCustomerKey, wrappedDek, NisVaultCrypto.DekContext(secretId));
        Assert.Equal("device-password", Encoding.UTF8.GetString(NisVaultCrypto.Open(openedDek, cipher, NisVaultCrypto.SecretContext(secretId, "password"))));

        Assert.ThrowsAny<CryptographicException>(() =>
            NisVaultCrypto.Open(Kek("central key pass 2027", salt, serverKey), wrappedRoot, NisVaultCrypto.RootContext("230015")));
        // กุญแจของลูกค้าหนึ่งใช้เปิดในชื่อลูกค้าอื่นหรือบริษัทอื่นไม่ได้
        Assert.ThrowsAny<CryptographicException>(() => NisVaultCrypto.Open(rootKey, wrappedCustomerKey, NisVaultCrypto.CustomerKeyContext("230015", "C002", 1)));
        Assert.ThrowsAny<CryptographicException>(() => NisVaultCrypto.Open(rootKey, wrappedCustomerKey, NisVaultCrypto.CustomerKeyContext("999999", "C001", 1)));
        // ความลับชนิดหนึ่งอ่านเป็นอีกชนิดไม่ได้
        Assert.ThrowsAny<CryptographicException>(() => NisVaultCrypto.Open(dek, cipher, NisVaultCrypto.SecretContext(secretId, "totp")));
    }

    // เวกเตอร์ทดสอบจาก RFC 6238 ภาคผนวก B (8 หลัก) — secret ASCII "12345678901234567890" / 32 ไบต์ / 64 ไบต์
    [Theory]
    [InlineData("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", "SHA1", 59, "94287082")]
    [InlineData("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", "SHA1", 1111111109, "07081804")]
    [InlineData("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", "SHA1", 20000000000, "65353130")]
    [InlineData("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZA", "SHA256", 59, "46119246")]
    [InlineData("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNA", "SHA512", 59, "90693936")]
    public void TotpCode_matches_RFC_6238_vectors(string secret, string algorithm, long unixTime, string expected)
    {
        var (code, _) = NisVaultCrypto.TotpCode(new NisVaultCrypto.TotpParams(secret, 8, 30, algorithm), DateTimeOffset.FromUnixTimeSeconds(unixTime));
        Assert.Equal(expected, code);
    }

    [Fact]
    public void TotpCode_reports_seconds_left_in_the_period()
    {
        var parameters = new NisVaultCrypto.TotpParams("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ");
        var (code, secondsLeft) = NisVaultCrypto.TotpCode(parameters, DateTimeOffset.FromUnixTimeSeconds(59));

        Assert.Equal("287082", code);
        Assert.Equal(1, secondsLeft);
        Assert.Equal(30, NisVaultCrypto.TotpCode(parameters, DateTimeOffset.FromUnixTimeSeconds(60)).SecondsLeft);
    }

    [Fact]
    public void ParseTotp_accepts_base32_and_otpauth_links()
    {
        var plain = NisVaultCrypto.ParseTotp(" gezd gnbv gy3t qojq gezd gnbv gy3t qojq ");
        Assert.NotNull(plain);
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", plain!.Secret);
        Assert.Equal((6, 30, "SHA1"), (plain.Digits, plain.Period, plain.Algorithm));

        var link = NisVaultCrypto.ParseTotp("otpauth://totp/Synology:admin?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&issuer=Synology&algorithm=sha256&digits=8&period=60");
        Assert.NotNull(link);
        Assert.Equal(("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", 8, 60, "SHA256"), (link!.Secret, link.Digits, link.Period, link.Algorithm));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("SHORT")]
    [InlineData("not-base32-0189-0189-0189")]
    [InlineData("otpauth://hotp/x?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ")]
    [InlineData("otpauth://totp/x?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&digits=4")]
    [InlineData("otpauth://totp/x?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&algorithm=MD5")]
    [InlineData("otpauth://totp/x?issuer=NoSecret")]
    public void ParseTotp_rejects_bad_input(string? input) => Assert.Null(NisVaultCrypto.ParseTotp(input));

    [Fact]
    public void Totp_parameters_survive_serialization()
    {
        var parameters = new NisVaultCrypto.TotpParams("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", 8, 60, "SHA256");
        Assert.Equal(parameters, NisVaultCrypto.DeserializeTotp(NisVaultCrypto.SerializeTotp(parameters)));
    }

    [Fact]
    public void ChainHash_changes_with_any_field_and_does_not_confuse_field_boundaries()
    {
        var previous = new byte[32];
        var hash = NisVaultCrypto.ChainHash(previous, "ab", "c");

        Assert.Equal(32, hash.Length);
        Assert.Equal(hash, NisVaultCrypto.ChainHash(previous, "ab", "c"));
        Assert.NotEqual(hash, NisVaultCrypto.ChainHash(previous, "a", "bc"));
        Assert.NotEqual(hash, NisVaultCrypto.ChainHash(previous, "ab", "d"));
        Assert.NotEqual(hash, NisVaultCrypto.ChainHash(Enumerable.Repeat((byte)1, 32).ToArray(), "ab", "c"));
    }

    [Fact]
    public void Audit_row_hash_covers_every_recorded_field()
    {
        NisVaultAccessLog Row() => new()
        {
            CmpId = "230015", At = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_123), Username = "somchai", Action = "reveal", Result = "ok",
            ItemId = Guid.Parse("11111111-2222-3333-4444-555555555555"), ItemName = "SRV-DB-01", CustomerCode = "C001", CustomerName = "ลูกค้า",
            Reason = "ตรวจ backup", Detail = "รหัสผ่าน รุ่น 2", Ip = "10.0.0.5", UserAgent = "ua", PrevHash = new byte[32],
        };
        var baseline = NisVaultAuditService.HashOf(Row());
        Assert.Equal(baseline, NisVaultAuditService.HashOf(Row()));

        var mutations = new Action<NisVaultAccessLog>[]
        {
            r => r.CmpId = "x", r => r.At = r.At.AddMilliseconds(1), r => r.Username = "x", r => r.Action = "copy", r => r.Result = "denied",
            r => r.ItemId = null, r => r.ItemName = "x", r => r.CustomerCode = "x", r => r.CustomerName = "x", r => r.Reason = "x",
            r => r.Detail = "x", r => r.Ip = "x", r => r.UserAgent = "x", r => r.PrevHash = Enumerable.Repeat((byte)1, 32).ToArray(),
        };
        foreach (var mutate in mutations)
        {
            var row = Row();
            mutate(row);
            Assert.NotEqual(baseline, NisVaultAuditService.HashOf(row));
        }
    }
}

public class NisVaultAccessTests
{
    private static NisVaultAccess Row(string customerCode, string level) => new() { CmpId = "230015", Username = "u", CustomerCode = customerCode, AccessLevel = level };

    [Fact]
    public void Manager_sees_and_edits_every_customer_but_is_not_a_key_holder_by_default()
    {
        var permissions = new NisVaultPermissions(isManager: true, []);

        Assert.True(permissions.HasAny);
        Assert.True(permissions.ViewsAll);
        Assert.True(permissions.CanView("C001"));
        Assert.True(permissions.CanEdit("C001"));
        Assert.False(permissions.IsKeyHolder);
    }

    [Fact]
    public void Staff_without_rows_has_no_access()
    {
        var permissions = new NisVaultPermissions(isManager: false, []);

        Assert.False(permissions.HasAny);
        Assert.False(permissions.ViewsAll);
        Assert.False(permissions.CanView("C001"));
        Assert.False(permissions.CanEdit("C001"));
    }

    [Fact]
    public void Staff_is_limited_to_granted_customers_and_levels()
    {
        var permissions = new NisVaultPermissions(isManager: false, [Row("C001", NisVaultKinds.View), Row("C002", NisVaultKinds.Edit)]);

        Assert.True(permissions.CanView("C001"));
        Assert.False(permissions.CanEdit("C001"));
        Assert.True(permissions.CanView("C002"));
        Assert.True(permissions.CanEdit("C002"));
        Assert.False(permissions.CanView("C003"));
        Assert.False(permissions.ViewsAll);
        Assert.Equal(["C001", "C002"], permissions.ViewableCustomers.Order());
    }

    [Fact]
    public void Wildcard_row_covers_every_customer()
    {
        var permissions = new NisVaultPermissions(isManager: false, [Row(NisVaultKinds.AllCustomers, NisVaultKinds.View)]);

        Assert.True(permissions.ViewsAll);
        Assert.True(permissions.CanView("ANY"));
        Assert.False(permissions.CanEdit("ANY"));
    }

    [Fact]
    public void Key_holder_row_alone_does_not_grant_access_to_passwords()
    {
        var permissions = new NisVaultPermissions(isManager: false, [Row(NisVaultKinds.AllCustomers, NisVaultKinds.KeyHolder)]);

        Assert.True(permissions.IsKeyHolder);
        Assert.True(permissions.HasAny);
        Assert.False(permissions.CanView("C001"));
        Assert.False(permissions.ViewsAll);
    }

    [Theory]
    [InlineData("somchai", "230015:somchai")]
    [InlineData("som.chai@nis.co.th", "230015:som.chai@nis.co.th")]
    public void Subject_keeps_plain_usernames_readable(string username, string expected) =>
        Assert.Equal(expected, new NisVaultUser("230015", username, false, "", "").Subject);

    [Fact]
    public void Subject_encodes_usernames_the_auth_service_would_reject()
    {
        var subject = new NisVaultUser("230015", "สมชาย ใจดี", false, "", "").Subject;

        Assert.StartsWith("230015:b64.", subject);
        Assert.Matches(@"^[A-Za-z0-9._:@|/-]{1,200}$", subject);
        Assert.NotEqual(subject, new NisVaultUser("230015", "สมชาย ใจดี2", false, "", "").Subject);
    }
}
