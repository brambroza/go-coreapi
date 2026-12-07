using goalongapi.Helpers;
using goalongapi.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace goalongapi.Tests;

/// <summary>
/// ทดสอบ contract กับ auth-microservice ตัวจริง: เปิด 2FA → activate → step-up → ตรวจ token ด้วย JWKS จริง
/// ต้องรัน authd ไว้ แล้วตั้ง
/// <code>VAULT_TEST_AUTH_URL=http://127.0.0.1:5061  VAULT_TEST_AUTH_SECRET=&lt;secret ของ client "coreapi"&gt;</code>
/// (authd ต้องตั้ง AUTH_ISSUER เท่ากับ URL นี้) · ไม่ตั้ง = ข้าม
/// </summary>
public class NisVaultAuthInteropTests
{
    private readonly string? _url = Environment.GetEnvironmentVariable("VAULT_TEST_AUTH_URL");
    private readonly string? _secret = Environment.GetEnvironmentVariable("VAULT_TEST_AUTH_SECRET");

    [SkippableFact]
    public async Task Enroll_activate_step_up_and_validate_against_real_auth_service()
    {
        Skip.If(string.IsNullOrEmpty(_url) || string.IsNullOrEmpty(_secret), "VAULT_TEST_AUTH_URL / VAULT_TEST_AUTH_SECRET not set");
        var ct = CancellationToken.None;

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["NisVault:Auth:BaseUrl"] = _url,
            ["NisVault:Auth:Issuer"] = _url,
            ["NisVault:Auth:ClientSecret"] = _secret,
        }).Build();
        var factory = new ServiceCollection().AddHttpClient().BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
        var client = new NisVaultAuthClient(factory, new NisVaultOptions(configuration), NullLogger<NisVaultAuthClient>.Instance);

        // ผู้ใช้ใหม่ทุกครั้ง + ชื่อภาษาไทย เพื่อผ่านทางแปลง subject ด้วย
        var user = new NisVaultUser("230015", "ทดสอบ-" + Guid.NewGuid().ToString("N")[..8], false, "", "");
        var other = user with { Username = "somchai" };

        var status = await client.PostAsync("status", new { subject = user.Subject }, ct);
        Assert.True(status.Ok);
        Assert.False(status.Body.GetProperty("enrolled").GetBoolean());

        var notEnrolled = await client.PostAsync("step-up", new { subject = user.Subject, code = "123456", method = "totp", purpose = NisVaultAuthClient.PurposeReveal }, ct);
        Assert.Equal("not_enrolled", notEnrolled.Error);

        var enroll = await client.PostAsync("enroll", new { subject = user.Subject, label = "NIS Vault (test)" }, ct);
        Assert.True(enroll.Ok);
        var secret = enroll.Body.GetProperty("secret").GetString()!;
        Assert.StartsWith("otpauth://totp/", enroll.Body.GetProperty("otpauth_url").GetString());

        // รหัสที่ coreapi คำนวณเองต้องตรงกับที่ auth service ยอมรับ (TOTP สองฝั่งเข้ากันได้)
        var parameters = NisVaultCrypto.ParseTotp(secret)!;
        var wrong = await client.PostAsync("activate", new { subject = user.Subject, code = "000000" }, ct);
        Assert.Equal("invalid_code", wrong.Error);

        var activate = await client.PostAsync("activate", new { subject = user.Subject, code = NisVaultCrypto.TotpCode(parameters, DateTimeOffset.UtcNow).Code }, ct);
        Assert.True(activate.Ok, activate.Error);
        var recoveryCodes = activate.Body.GetProperty("recovery_codes").EnumerateArray().Select(c => c.GetString()!).ToArray();
        Assert.Equal(10, recoveryCodes.Length);

        // รหัส TOTP ของช่วงเวลานี้ถูกใช้ตอน activate ไปแล้ว — step-up ด้วยรหัสกู้คืนแทน
        var stepUp = await client.PostAsync("step-up", new { subject = user.Subject, code = recoveryCodes[0], method = "recovery_code", purpose = NisVaultAuthClient.PurposeReveal }, ct);
        Assert.True(stepUp.Ok, stepUp.Error);
        var token = stepUp.Body.GetProperty("step_up_token").GetString();
        Assert.Equal(300, stepUp.Body.GetProperty("expires_in").GetInt32());
        Assert.Equal(9, stepUp.Body.GetProperty("recovery_codes_left").GetInt32());

        Assert.True(await client.ValidateStepUpAsync(token, user, NisVaultAuthClient.PurposeReveal, ct));
        Assert.False(await client.ValidateStepUpAsync(token, user, NisVaultAuthClient.PurposeTotp, ct));
        Assert.False(await client.ValidateStepUpAsync(token, other, NisVaultAuthClient.PurposeReveal, ct));

        var reused = await client.PostAsync("step-up", new { subject = user.Subject, code = recoveryCodes[0], method = "recovery_code", purpose = NisVaultAuthClient.PurposeReveal }, ct);
        Assert.Equal("invalid_code", reused.Error);

        var reset = await client.PostAsync("reset", new { subject = user.Subject, label = other.Subject }, ct);
        Assert.True(reset.Ok);
        var after = await client.PostAsync("status", new { subject = user.Subject }, ct);
        Assert.False(after.Body.GetProperty("enrolled").GetBoolean());
    }
}
