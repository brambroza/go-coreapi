using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace goalongapi.Services;

/// <summary>
/// ต่อ auth-microservice เพื่อใช้ 2FA (TOTP) กับผู้ใช้ CRM — ผู้ใช้ไม่มีบัญชีที่ auth service · coreapi ยืนยันตัวผู้ใช้เองจาก token ของ CRM
/// แล้วเรียก <c>/v1/ext/mfa/*</c> ด้วย service credential (HTTP Basic) จากฝั่ง server เท่านั้น
///
/// หลักฐานว่าเพิ่งผ่าน 2FA คือ step-up token (ES256) ที่ auth service เซ็น — ตรวจด้วย public key จาก JWKS
/// config: <c>NisVault:Auth:{BaseUrl,Issuer,Audience,ClientName,ClientSecret}</c> · singleton (ถือ cache ของ JWKS) — register ใน Program.cs
/// </summary>
public sealed class NisVaultAuthClient(IHttpClientFactory httpClientFactory, NisVaultOptions options, ILogger<NisVaultAuthClient> logger)
{
    /// <summary>purpose ของ step-up token — ดูรหัสผ่าน กับ ออกรหัส 2FA ของอุปกรณ์ ต้องยืนยันแยกกัน</summary>
    public const string PurposeReveal = "vault.reveal";
    public const string PurposeTotp = "vault.totp";

    private static readonly TimeSpan JwksLifetime = TimeSpan.FromMinutes(5);

    /// <summary>
    /// เมื่อเจอ token ที่เซ็นด้วย key ที่ยังไม่รู้จัก จะโหลด JWKS ใหม่ไม่ถี่กว่าค่านี้ —
    /// กัน token ปลอมจำนวนมากทำให้ยิง auth service รัว ๆ · ผลข้างเคียง: หลังหมุน key อาจต้องรอสูงสุดเท่านี้
    /// </summary>
    public TimeSpan MinForcedReloadInterval { get; set; } = TimeSpan.FromSeconds(10);
    private readonly SemaphoreSlim _jwksGate = new(1, 1);
    private IList<SecurityKey> _keys = [];
    private DateTimeOffset _keysLoadedAt = DateTimeOffset.MinValue;

    /// <summary>ผลจาก auth service — <see cref="Error"/> ว่างเมื่อสำเร็จ</summary>
    public sealed record Result(int Status, JsonElement Body, string Error, string Message)
    {
        public bool Ok => Status is >= 200 and < 300;
    }

    private void EnsureConfigured()
    {
        if (!options.AuthConfigured)
            throw new NisVaultException(503, "auth_not_configured", "ยังไม่ได้ตั้งค่าการเชื่อมต่อระบบยืนยันตัวตน (NisVault:Auth) ติดต่อผู้ดูแลระบบ");
    }

    /// <summary>
    /// POST ไป <c>/v1/ext/mfa/{action}</c> · ระบบยืนยันตัวตนล่มหรือ credential ผิด = 502 (ไม่ใช่ความผิดของผู้ใช้)
    /// </summary>
    public async Task<Result> PostAsync(string action, object payload, CancellationToken ct)
    {
        EnsureConfigured();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{options.AuthBaseUrl}/v1/ext/mfa/{action}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{options.AuthClientName}:{options.AuthClientSecret}")));
        request.Content = JsonContent.Create(payload);

        try
        {
            var client = httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(10);
            using var response = await client.SendAsync(request, ct);
            var status = (int)response.StatusCode;
            var text = await response.Content.ReadAsStringAsync(ct);
            JsonElement body = default;
            if (!string.IsNullOrWhiteSpace(text))
            {
                using var document = JsonDocument.Parse(text);
                body = document.RootElement.Clone();
            }

            if (status is 401 or 404 && ErrorOf(body) is "unauthorized" or "not_found")
            {
                // credential ของ coreapi ผิด หรือ auth service ยังไม่เปิด service client
                logger.LogError("NIS Vault: auth service rejected the service client (HTTP {Status})", status);
                throw new NisVaultException(502, "auth_unavailable", "เชื่อมต่อระบบยืนยันตัวตนไม่ได้ ติดต่อผู้ดูแลระบบ");
            }
            if (status >= 500)
                throw new NisVaultException(502, "auth_unavailable", "ระบบยืนยันตัวตนขัดข้อง ลองใหม่อีกครั้ง");

            return new Result(status, body, status < 300 ? "" : ErrorOf(body), status < 300 ? "" : MessageOf(body));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (ct.IsCancellationRequested) throw;
            logger.LogError(ex, "NIS Vault: auth service call failed ({Action})", action);
            throw new NisVaultException(502, "auth_unavailable", "เชื่อมต่อระบบยืนยันตัวตนไม่ได้ ลองใหม่อีกครั้ง");
        }
    }

    private static string ErrorOf(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty("error", out var e) ? e.GetString() ?? "" : "";

    private static string MessageOf(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";

    /// <summary>
    /// ตรวจ step-up token: ลายเซ็น ES256, issuer, audience <c>&lt;aud&gt;:step-up</c>, อายุ, client เป็นของเรา,
    /// เป็นของผู้ใช้คนนี้, purpose ตรงกับรายการที่กำลังทำ และผ่านสองปัจจัยจริง (<c>amr</c> มี <c>mfa</c>)
    /// </summary>
    public async Task<bool> ValidateStepUpAsync(string? token, NisVaultUser user, string purpose, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 4096) return false;
        EnsureConfigured();

        var handler = new JsonWebTokenHandler { MapInboundClaims = false };
        var result = await ValidateWithKeysAsync(handler, token, await KeysAsync(false, ct));
        if (!result.IsValid && result.Exception is SecurityTokenSignatureKeyNotFoundException)
            result = await ValidateWithKeysAsync(handler, token, await KeysAsync(true, ct)); // key เพิ่งถูกหมุน

        if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt) return false;
        if (jwt.Subject != user.Subject) return false;
        if (!jwt.TryGetPayloadValue<string>("client", out var client) || client != options.AuthClientName) return false;
        if (!jwt.TryGetPayloadValue<string>("purpose", out var tokenPurpose) || tokenPurpose != purpose) return false;
        return jwt.TryGetPayloadValue<string[]>("amr", out var amr) && amr.Contains("mfa");
    }

    private Task<TokenValidationResult> ValidateWithKeysAsync(JsonWebTokenHandler handler, string token, IList<SecurityKey> keys) =>
        handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = options.AuthIssuer,
            ValidateAudience = true,
            ValidAudience = options.AuthAudience + ":step-up",
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromSeconds(5),
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = keys,
            ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
        });

    private async Task<IList<SecurityKey>> KeysAsync(bool force, CancellationToken ct)
    {
        if (!force && _keys.Count > 0 && DateTimeOffset.UtcNow - _keysLoadedAt < JwksLifetime) return _keys;
        await _jwksGate.WaitAsync(ct);
        try
        {
            // อีก request อาจโหลดเสร็จไปแล้วระหว่างรอ
            var age = DateTimeOffset.UtcNow - _keysLoadedAt;
            if (_keys.Count > 0 && (force ? age < MinForcedReloadInterval : age < JwksLifetime)) return _keys;

            var client = httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(10);
            var json = await client.GetStringAsync($"{options.AuthBaseUrl}/.well-known/jwks.json", ct);
            _keys = new JsonWebKeySet(json).GetSigningKeys();
            _keysLoadedAt = DateTimeOffset.UtcNow;
            return _keys;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            logger.LogError(ex, "NIS Vault: could not load JWKS from auth service");
            throw new NisVaultException(502, "auth_unavailable", "เชื่อมต่อระบบยืนยันตัวตนไม่ได้ ลองใหม่อีกครั้ง");
        }
        finally
        {
            _jwksGate.Release();
        }
    }
}
