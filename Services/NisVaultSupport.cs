using System.Collections.Concurrent;
using goalongapi.Helpers;
using StackExchange.Redis;

namespace goalongapi.Services;

/// <summary>
/// ข้อผิดพลาดของคลังที่ต้องตอบผู้เรียกด้วยสถานะและรหัสที่กำหนด — controller แปลงเป็น <c>{ error, message }</c>
/// ข้อความเป็นภาษาไทยสำหรับผู้ใช้ ห้ามใส่ความลับหรือรายละเอียดภายใน
/// </summary>
public sealed class NisVaultException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;

    /// <summary>คลังยังล็อกอยู่ — ต้องใส่ key pass กลางก่อน</summary>
    public static NisVaultException Locked() => new(423, "vault_locked", "คลังล็อกอยู่ ให้ผู้ถือ key pass ปลดล็อกก่อน");

    /// <summary>ไม่มีสิทธิ์ — ใช้ข้อความเดียวกับ "ไม่พบ" ไม่ได้ เพราะผู้ใช้ต้องรู้ว่าต้องขอสิทธิ์</summary>
    public static NisVaultException Forbidden(string message = "ไม่มีสิทธิ์ทำรายการนี้") => new(403, "forbidden", message);

    /// <summary>ไม่พบรายการ (หรือไม่มีสิทธิ์เห็นรายการนั้น)</summary>
    public static NisVaultException NotFound(string message = "ไม่พบรายการ") => new(404, "not_found", message);

    /// <summary>ข้อมูลที่ส่งมาไม่ถูกต้อง</summary>
    public static NisVaultException Invalid(string message) => new(400, "bad_request", message);
}

/// <summary>ผู้ใช้ที่กำลังเรียกคลัง — ได้จาก token ของ CRM แล้วหา <c>CmpId</c> จากตารางบัญชี ไม่เชื่อค่าที่ client ส่งมา</summary>
public sealed record NisVaultUser(string CmpId, string Username, bool IsManager, string Ip, string UserAgent)
{
    /// <summary>
    /// key ของผู้ใช้คนนี้ที่ส่งให้ auth-microservice — <c>cmpid:username</c> ·
    /// ชื่อผู้ใช้ที่มีอักขระนอกชุดที่ auth service รับ จะถูกแปลงเป็น base64url
    /// </summary>
    public string Subject
    {
        get
        {
            var safe = Username.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '@' or '-');
            var name = safe ? Username : "b64." + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Username)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return $"{CmpId}:{name}";
        }
    }
}

/// <summary>ค่า config ของคลัง (section <c>NisVault</c>) — ค่าลับต้องมาจาก environment ไม่ใส่ใน appsettings ที่ commit</summary>
public sealed class NisVaultOptions
{
    public NisVaultOptions(IConfiguration configuration)
    {
        var section = configuration.GetSection("NisVault");
        ServerKeyBase64 = section["ServerKey"] ?? "";
        AutoLockMinutes = Math.Clamp(section.GetValue<int?>("AutoLockMinutes") ?? 15, 1, 240);
        MaxFailedUnlocks = Math.Clamp(section.GetValue<int?>("MaxFailedUnlocks") ?? 5, 3, 20);
        UnlockLockMinutes = Math.Clamp(section.GetValue<int?>("UnlockLockMinutes") ?? 15, 1, 1440);
        TrustProxy = section.GetValue<bool?>("TrustProxy") ?? false;
        AuthBaseUrl = (section["Auth:BaseUrl"] ?? "").TrimEnd('/');
        AuthIssuer = (section["Auth:Issuer"] ?? "").TrimEnd('/');
        AuthAudience = section["Auth:Audience"] ?? "goalong";
        AuthClientName = section["Auth:ClientName"] ?? "coreapi";
        AuthClientSecret = section["Auth:ClientSecret"] ?? "";
        RedisConfiguration = configuration["Redis:Configuration"] ?? "";
        RedisPrefix = configuration["Redis:ChannelPrefix"] ?? "goalongapi";
    }

    public string ServerKeyBase64 { get; }
    public int AutoLockMinutes { get; }
    public int MaxFailedUnlocks { get; }
    public int UnlockLockMinutes { get; }
    /// <summary>true = อ่าน IP ผู้ใช้จาก X-Forwarded-For (เปิดเฉพาะเมื่อเข้าถึง API ได้ผ่าน gateway ของเราเท่านั้น)</summary>
    public bool TrustProxy { get; }
    public string AuthBaseUrl { get; }
    public string AuthIssuer { get; }
    public string AuthAudience { get; }
    public string AuthClientName { get; }
    public string AuthClientSecret { get; }
    public string RedisConfiguration { get; }
    public string RedisPrefix { get; }

    /// <summary>ตั้งค่าต่อ auth-microservice ครบหรือยัง</summary>
    public bool AuthConfigured => AuthBaseUrl != "" && AuthIssuer != "" && AuthClientSecret != "";

    /// <summary>server key 32 ไบต์ — ไม่ตั้งหรือรูปแบบผิดถือว่าคลังยังใช้งานไม่ได้ (503) ไม่มีค่า default</summary>
    public byte[] ServerKey()
    {
        try
        {
            var key = Convert.FromBase64String(ServerKeyBase64);
            if (key.Length == NisVaultCrypto.KeySize) return key;
        }
        catch (FormatException)
        {
            // ตกไปโยนข้อความเดียวกันด้านล่าง
        }
        throw new NisVaultException(503, "vault_not_configured", "ยังไม่ได้ตั้งค่า server key ของคลัง (NisVault:ServerKey) ติดต่อผู้ดูแลระบบ");
    }
}

/// <summary>
/// ที่พัก root key ระหว่างที่คลังปลดล็อก — เก็บแบบเข้ารหัสด้วยกุญแจย่อยของ server key เสมอ และหมดอายุเองเมื่อไม่มีการใช้งาน
/// ตั้ง <c>Redis:Configuration</c> = ใช้ Redis (ทุก replica เห็นสถานะเดียวกัน) · ไม่ตั้ง = หน่วยความจำของโปรเซส (dev / replica เดียว)
/// singleton — register ใน Program.cs
/// </summary>
public sealed class NisVaultSessionStore(NisVaultOptions options, ILogger<NisVaultSessionStore> logger)
{
    private readonly ConcurrentDictionary<string, (byte[] Sealed, DateTimeOffset ExpiresAt)> _memory = new();
    private readonly Lazy<IConnectionMultiplexer?> _redis = new(() =>
    {
        if (string.IsNullOrWhiteSpace(options.RedisConfiguration)) return null;
        var config = ConfigurationOptions.Parse(options.RedisConfiguration);
        config.AbortOnConnectFail = false;
        return ConnectionMultiplexer.Connect(config);
    });

    private TimeSpan Ttl => TimeSpan.FromMinutes(options.AutoLockMinutes);
    private string RedisKey(string cmpId) => $"{options.RedisPrefix}:nisvault:unlocked:{cmpId}";
    private static string Context(string cmpId) => $"session:{cmpId}";
    private byte[] SessionKey() => NisVaultCrypto.DeriveSubKey(options.ServerKey(), "session-v1");

    /// <summary>true = สถานะปลดล็อกแชร์ข้าม replica (Redis) · false = อยู่ในโปรเซสนี้เท่านั้น</summary>
    public bool IsShared => _redis.Value is not null;

    /// <summary>บันทึกว่าคลังของบริษัทนี้ปลดล็อกแล้ว</summary>
    public async Task SetAsync(string cmpId, byte[] rootKey)
    {
        var sealedKey = NisVaultCrypto.Seal(SessionKey(), rootKey, Context(cmpId));
        if (_redis.Value is { } redis)
            await redis.GetDatabase().StringSetAsync(RedisKey(cmpId), sealedKey, Ttl);
        else
            _memory[cmpId] = (sealedKey, DateTimeOffset.UtcNow.Add(Ttl));
    }

    /// <summary>
    /// คืน root key ถ้าคลังยังปลดล็อกอยู่ และเลื่อนเวลาล็อกอัตโนมัติออกไป (<paramref name="touch"/>) · null = ล็อกอยู่
    /// </summary>
    public async Task<(byte[] RootKey, DateTimeOffset ExpiresAt)?> GetAsync(string cmpId, bool touch)
    {
        byte[]? sealedKey;
        DateTimeOffset expiresAt;
        if (_redis.Value is { } redis)
        {
            var db = redis.GetDatabase();
            var key = RedisKey(cmpId);
            var value = await db.StringGetAsync(key);
            if (value.IsNull) return null;
            sealedKey = (byte[]?)value;
            if (touch)
            {
                await db.KeyExpireAsync(key, Ttl);
                expiresAt = DateTimeOffset.UtcNow.Add(Ttl);
            }
            else
            {
                expiresAt = DateTimeOffset.UtcNow.Add(await db.KeyTimeToLiveAsync(key) ?? TimeSpan.Zero);
            }
        }
        else
        {
            if (!_memory.TryGetValue(cmpId, out var entry)) return null;
            if (entry.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                _memory.TryRemove(cmpId, out _);
                return null;
            }
            sealedKey = entry.Sealed;
            expiresAt = entry.ExpiresAt;
            if (touch)
            {
                expiresAt = DateTimeOffset.UtcNow.Add(Ttl);
                _memory[cmpId] = (entry.Sealed, expiresAt);
            }
        }

        try
        {
            return (NisVaultCrypto.Open(SessionKey(), sealedKey!, Context(cmpId)), expiresAt);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // server key ถูกเปลี่ยน หรือค่าใน Redis ถูกแก้ — ถือว่าล็อก
            logger.LogWarning("NIS Vault: unlocked-session entry for {CmpId} could not be opened; treating vault as locked", cmpId);
            await RemoveAsync(cmpId);
            return null;
        }
    }

    /// <summary>ล็อกคลังทันที</summary>
    public async Task RemoveAsync(string cmpId)
    {
        if (_redis.Value is { } redis)
            await redis.GetDatabase().KeyDeleteAsync(RedisKey(cmpId));
        else
            _memory.TryRemove(cmpId, out _);
    }
}
