using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using goalongapi.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace goalongapi.Tests;

/// <summary>ตรวจ step-up token กับ auth service จำลอง — JWKS รูปแบบเดียวกับที่ auth-microservice ส่ง (EC P-256, ES256)</summary>
public class NisVaultAuthClientTests
{
    private const string Issuer = "https://auth.test";
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly NisVaultUser _user = new("230015", "somchai", false, "", "");
    private readonly FakeAuthHandler _handler;
    private readonly NisVaultAuthClient _client;

    public NisVaultAuthClientTests()
    {
        _handler = new FakeAuthHandler(Jwks(_key, "kid-1"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["NisVault:Auth:BaseUrl"] = Issuer,
            ["NisVault:Auth:Issuer"] = Issuer,
            ["NisVault:Auth:Audience"] = "goalong",
            ["NisVault:Auth:ClientName"] = "coreapi",
            ["NisVault:Auth:ClientSecret"] = "0123456789abcdef0123456789abcdef",
        }).Build();
        _client = new NisVaultAuthClient(new FakeFactory(_handler), new NisVaultOptions(configuration), NullLogger<NisVaultAuthClient>.Instance);
    }

    private static string Jwks(ECDsa key, string kid)
    {
        var p = key.ExportParameters(false);
        return JsonSerializer.Serialize(new
        {
            keys = new[]
            {
                new { kty = "EC", crv = "P-256", alg = "ES256", use = "sig", kid, x = Base64UrlEncoder.Encode(p.Q.X), y = Base64UrlEncoder.Encode(p.Q.Y) },
            },
        });
    }

    private string Token(ECDsa? key = null, string kid = "kid-1", string subject = "230015:somchai", string client = "coreapi",
        string purpose = NisVaultAuthClient.PurposeReveal, string audience = "goalong:step-up", string issuer = Issuer,
        string[]? amr = null, int expiresInSeconds = 300)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = now.AddSeconds(Math.Min(0, expiresInSeconds - 1)),
            NotBefore = now.AddSeconds(Math.Min(0, expiresInSeconds - 1)),
            Expires = now.AddSeconds(expiresInSeconds),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = subject, ["client"] = client, ["purpose"] = purpose, ["amr"] = amr ?? ["otp", "mfa"], ["auth_time"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            },
            SigningCredentials = new SigningCredentials(new ECDsaSecurityKey(key ?? _key) { KeyId = kid }, SecurityAlgorithms.EcdsaSha256),
        });
    }

    private Task<bool> Validate(string? token, string purpose = NisVaultAuthClient.PurposeReveal) =>
        _client.ValidateStepUpAsync(token, _user, purpose, CancellationToken.None);

    [Fact]
    public async Task Accepts_a_fresh_token_for_this_user_and_purpose() => Assert.True(await Validate(Token()));

    [Fact]
    public async Task Rejects_missing_or_garbage_tokens()
    {
        Assert.False(await Validate(null));
        Assert.False(await Validate(""));
        Assert.False(await Validate("not.a.jwt"));
        Assert.False(await Validate(new string('a', 5000)));
    }

    [Fact]
    public async Task Rejects_a_token_issued_for_another_purpose()
    {
        // ยืนยันเพื่อดูรหัสผ่านแล้ว จะเอาใบเดียวกันไปออกรหัส 2FA ของอุปกรณ์ไม่ได้ และกลับกัน
        Assert.False(await Validate(Token(purpose: NisVaultAuthClient.PurposeReveal), NisVaultAuthClient.PurposeTotp));
        Assert.False(await Validate(Token(purpose: NisVaultAuthClient.PurposeTotp), NisVaultAuthClient.PurposeReveal));
    }

    [Fact]
    public async Task Rejects_a_token_of_another_user_or_company()
    {
        Assert.False(await Validate(Token(subject: "230015:somsak")));
        Assert.False(await Validate(Token(subject: "999999:somchai")));
    }

    [Fact]
    public async Task Rejects_tokens_for_another_client_audience_or_issuer()
    {
        Assert.False(await Validate(Token(client: "chat-api")));
        Assert.False(await Validate(Token(audience: "goalong"))); // access token ธรรมดาใช้แทน step-up ไม่ได้
        Assert.False(await Validate(Token(issuer: "https://evil.test")));
    }

    [Fact]
    public async Task Rejects_expired_tokens_and_tokens_without_mfa()
    {
        Assert.False(await Validate(Token(expiresInSeconds: -60)));
        Assert.False(await Validate(Token(amr: ["pwd"])));
    }

    [Fact]
    public async Task Rejects_tokens_signed_with_an_unpublished_key()
    {
        Assert.False(await Validate(Token(key: _otherKey)));
        Assert.False(await Validate(Token(key: _otherKey, kid: "kid-unknown")));
    }

    [Fact]
    public async Task Reloads_keys_when_the_auth_service_rotates_them()
    {
        Assert.True(await Validate(Token()));
        _handler.Jwks = Jwks(_otherKey, "kid-2");

        // ภายในช่วงกันโหลดถี่ (ค่าเริ่มต้น 10 วินาที) ยังใช้ key ชุดเดิม
        Assert.False(await Validate(Token(key: _otherKey, kid: "kid-2")));

        _client.MinForcedReloadInterval = TimeSpan.Zero;
        Assert.True(await Validate(Token(key: _otherKey, kid: "kid-2")));
    }

    [Fact]
    public async Task Post_sends_basic_credentials_and_passes_user_errors_through()
    {
        _handler.Respond = _ => (HttpStatusCode.Unauthorized, """{"error":"invalid_code","message":"the code is incorrect"}""");
        var result = await _client.PostAsync("step-up", new { subject = _user.Subject, code = "000000" }, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal("invalid_code", result.Error);
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("coreapi:0123456789abcdef0123456789abcdef")), _handler.LastAuthorization);
        Assert.Equal("/v1/ext/mfa/step-up", _handler.LastPath);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":"unauthorized","message":"x"}""")]
    [InlineData(HttpStatusCode.NotFound, """{"error":"not_found","message":"x"}""")]
    [InlineData(HttpStatusCode.InternalServerError, """{"error":"internal_error","message":"x"}""")]
    [InlineData(HttpStatusCode.OK, "<html>not json</html>")]
    public async Task Post_reports_auth_service_problems_as_502(HttpStatusCode status, string body)
    {
        _handler.Respond = _ => (status, body);
        var exception = await Assert.ThrowsAsync<NisVaultException>(() => _client.PostAsync("status", new { subject = "x" }, CancellationToken.None));
        Assert.Equal(502, exception.Status);
    }

    [Fact]
    public async Task Unconfigured_auth_is_a_503_not_a_silent_pass()
    {
        var client = new NisVaultAuthClient(new FakeFactory(_handler), new NisVaultOptions(new ConfigurationBuilder().Build()), NullLogger<NisVaultAuthClient>.Instance);
        var exception = await Assert.ThrowsAsync<NisVaultException>(() => client.ValidateStepUpAsync(Token(), _user, NisVaultAuthClient.PurposeReveal, CancellationToken.None));
        Assert.Equal(503, exception.Status);
    }

    private sealed class FakeFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FakeAuthHandler(string jwks) : HttpMessageHandler
    {
        public string Jwks { get; set; } = jwks;
        public Func<HttpRequestMessage, (HttpStatusCode, string)>? Respond { get; set; }
        public string? LastAuthorization { get; private set; }
        public string? LastPath { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/.well-known/jwks.json")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Jwks, Encoding.UTF8, "application/json") });

            LastAuthorization = request.Headers.Authorization?.ToString();
            LastPath = path;
            var (status, body) = Respond?.Invoke(request) ?? (HttpStatusCode.OK, "{}");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
