using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Konscious.Security.Cryptography;

namespace goalongapi.Helpers;

/// <summary>
/// การเข้ารหัสของ NIS Vault — ฟังก์ชันล้วน ไม่แตะฐานข้อมูลหรือ config เพื่อให้ทดสอบได้ตรง ๆ
///
/// ลำดับกุญแจ (ทุกชั้นเป็น AES-256-GCM):
/// <code>
/// key pass กลาง ──Argon2id──┐
///                           ├─HKDF──► KEK ──ห่อ──► root key ──ห่อ──► กุญแจลูกค้า ──ห่อ──► DEK ของรายการ ──เข้ารหัส──► ความลับ
/// server key (จาก env) ─────┘
/// </code>
/// key pass ไม่ถูกเก็บที่ใด · ขาด key pass หรือ server key อย่างใดอย่างหนึ่ง = เปิด root key ไม่ได้
/// ทุก ciphertext ผูกกับบริบท (AAD) จึงย้ายไปวางแทนแถวอื่นไม่ได้
/// </summary>
public static class NisVaultCrypto
{
    public const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>ค่า Argon2id เริ่มต้น — 64 MiB, 3 รอบ, 2 เธรด (ระดับที่ OWASP แนะนำขึ้นไป)</summary>
    public const int DefaultArgonMemoryKb = 64 * 1024;
    public const int DefaultArgonIterations = 3;
    public const int DefaultArgonParallelism = 2;

    /// <summary>สุ่มไบต์ด้วย CSPRNG</summary>
    public static byte[] RandomBytes(int length) => RandomNumberGenerator.GetBytes(length);

    /// <summary>เข้ารหัส คืน <c>nonce || ciphertext || tag</c> · <paramref name="context"/> ต้องส่งค่าเดิมตอนถอดรหัส</summary>
    public static byte[] Seal(ReadOnlySpan<byte> key, ReadOnlySpan<byte> plaintext, string context)
    {
        if (key.Length != KeySize) throw new ArgumentException("key must be 32 bytes", nameof(key));
        var output = new byte[NonceSize + plaintext.Length + TagSize];
        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintext, output.AsSpan(NonceSize, plaintext.Length), output.AsSpan(NonceSize + plaintext.Length), Encoding.UTF8.GetBytes(context));
        return output;
    }

    /// <summary>ถอดรหัสสิ่งที่ <see cref="Seal"/> สร้าง · กุญแจผิด บริบทผิด หรือข้อมูลถูกแก้ = โยน <see cref="CryptographicException"/></summary>
    public static byte[] Open(ReadOnlySpan<byte> key, ReadOnlySpan<byte> sealedData, string context)
    {
        if (key.Length != KeySize) throw new ArgumentException("key must be 32 bytes", nameof(key));
        if (sealedData.Length < NonceSize + TagSize) throw new CryptographicException("ciphertext too short");
        var cipherLength = sealedData.Length - NonceSize - TagSize;
        var plaintext = new byte[cipherLength];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(sealedData[..NonceSize], sealedData.Slice(NonceSize, cipherLength), sealedData[(NonceSize + cipherLength)..], plaintext, Encoding.UTF8.GetBytes(context));
        return plaintext;
    }

    /// <summary>
    /// สร้าง KEK จาก key pass กลาง + server key — Argon2id ทำให้เดา key pass ช้า · HKDF ผสม server key
    /// ทำให้ฐานข้อมูลที่หลุดไปอย่างเดียวเดา key pass แบบ offline ไม่ได้
    /// </summary>
    public static byte[] DeriveKek(string keyPass, byte[] salt, byte[] serverKey, int memoryKb, int iterations, int parallelism)
    {
        if (serverKey.Length != KeySize) throw new ArgumentException("server key must be 32 bytes", nameof(serverKey));
        var passBytes = Encoding.UTF8.GetBytes(keyPass.Normalize(NormalizationForm.FormKC));
        try
        {
            using var argon = new Argon2id(passBytes)
            {
                Salt = salt,
                MemorySize = memoryKb,
                Iterations = iterations,
                DegreeOfParallelism = parallelism,
            };
            var stretched = argon.GetBytes(KeySize);
            try
            {
                return HKDF.DeriveKey(HashAlgorithmName.SHA256, stretched, KeySize, serverKey, "nisvault-kek-v1"u8.ToArray());
            }
            finally
            {
                CryptographicOperations.ZeroMemory(stretched);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passBytes);
        }
    }

    /// <summary>กุญแจย่อยจาก server key สำหรับงานเฉพาะ (เช่น เข้ารหัส root key ที่พักใน Redis ระหว่างปลดล็อก)</summary>
    public static byte[] DeriveSubKey(byte[] serverKey, string purpose) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, serverKey, KeySize, null, Encoding.UTF8.GetBytes("nisvault-" + purpose));

    // ── บริบท (AAD) ของแต่ละชั้น — รวมไว้ที่เดียวเพื่อไม่ให้ฝั่งเข้ารหัสกับถอดรหัสเขียนไม่ตรงกัน ──

    /// <summary>บริบทของ root key ที่ห่อด้วย KEK</summary>
    public static string RootContext(string cmpId) => $"root:{cmpId}";

    /// <summary>บริบทของกุญแจลูกค้าที่ห่อด้วย root key</summary>
    public static string CustomerKeyContext(string cmpId, string customerCode, int version) => $"ck:{cmpId}:{customerCode}:{version}";

    /// <summary>บริบทของ DEK ที่ห่อด้วยกุญแจลูกค้า</summary>
    public static string DekContext(Guid secretId) => $"dek:{secretId:N}";

    /// <summary>บริบทของตัวความลับที่เข้ารหัสด้วย DEK</summary>
    public static string SecretContext(Guid secretId, string kind) => $"sec:{secretId:N}:{kind}";

    // ── TOTP (RFC 6238) ──

    /// <summary>พารามิเตอร์ TOTP ของอุปกรณ์ — เก็บเป็น JSON ทั้งก้อนในความลับชนิด totp</summary>
    public sealed record TotpParams(string Secret, int Digits = 6, int Period = 30, string Algorithm = "SHA1");

    /// <summary>
    /// รับได้ทั้ง base32 ล้วน และลิงก์ <c>otpauth://totp/...</c> ที่ได้จาก QR · คืน null เมื่อรูปแบบไม่ถูก
    /// </summary>
    public static TotpParams? ParseTotp(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        input = input.Trim();
        var result = new TotpParams(input);
        if (input.StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || !uri.Host.Equals("totp", StringComparison.OrdinalIgnoreCase)) return null;
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
            var secret = query.TryGetValue("secret", out var s) ? s.ToString() : "";
            var digits = query.TryGetValue("digits", out var d) && int.TryParse(d, out var dn) ? dn : 6;
            var period = query.TryGetValue("period", out var p) && int.TryParse(p, out var pn) ? pn : 30;
            var algorithm = query.TryGetValue("algorithm", out var a) ? a.ToString().ToUpperInvariant() : "SHA1";
            result = new TotpParams(secret, digits, period, algorithm);
        }
        var normalized = result.Secret.Replace(" ", "").Replace("-", "").TrimEnd('=').ToUpperInvariant();
        if (normalized.Length < 16 || Base32Decode(normalized) is null) return null;
        if (result.Digits is not (6 or 7 or 8) || result.Period is < 15 or > 120) return null;
        if (result.Algorithm is not ("SHA1" or "SHA256" or "SHA512")) return null;
        return result with { Secret = normalized };
    }

    /// <summary>รหัส ณ เวลา <paramref name="at"/> พร้อมจำนวนวินาทีที่เหลือก่อนรหัสเปลี่ยน</summary>
    public static (string Code, int SecondsLeft) TotpCode(TotpParams p, DateTimeOffset at)
    {
        var key = Base32Decode(p.Secret) ?? throw new FormatException("TOTP secret is not valid base32");
        var unix = at.ToUnixTimeSeconds();
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, unix / p.Period);
        byte[] mac = p.Algorithm switch
        {
            "SHA256" => HMACSHA256.HashData(key, counter),
            "SHA512" => HMACSHA512.HashData(key, counter),
            _ => HMACSHA1.HashData(key, counter),
        };
        var offset = mac[^1] & 0x0f;
        var binary = BinaryPrimitives.ReadUInt32BigEndian(mac.AsSpan(offset, 4)) & 0x7fffffff;
        var modulus = (uint)Math.Pow(10, p.Digits);
        var code = (binary % modulus).ToString().PadLeft(p.Digits, '0');
        return (code, p.Period - (int)(unix % p.Period));
    }

    /// <summary>แปลงพารามิเตอร์ TOTP เป็นไบต์สำหรับเข้ารหัส</summary>
    public static byte[] SerializeTotp(TotpParams p) => JsonSerializer.SerializeToUtf8Bytes(p);

    /// <summary>อ่านพารามิเตอร์ TOTP จากไบต์ที่ถอดรหัสแล้ว</summary>
    public static TotpParams DeserializeTotp(byte[] data) =>
        JsonSerializer.Deserialize<TotpParams>(data) ?? throw new FormatException("stored TOTP parameters are unreadable");

    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>ถอด base32 (RFC 4648, ไม่มี padding) — คืน null เมื่อมีอักขระนอกชุด</summary>
    public static byte[]? Base32Decode(string input)
    {
        var output = new byte[input.Length * 5 / 8];
        int buffer = 0, bits = 0, index = 0;
        foreach (var ch in input)
        {
            var value = Base32Alphabet.IndexOf(ch);
            if (value < 0) return null;
            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                output[index++] = (byte)(buffer >> bits);
                buffer &= (1 << bits) - 1;
            }
        }
        return output;
    }

    // ── hash ต่อเนื่องของบันทึกการเข้าถึง ──

    /// <summary>
    /// hash ของแถว log = SHA-256(hash แถวก่อนหน้า || เนื้อหาแถว) — แก้หรือลบแถวใดแถวหนึ่งจะทำให้ทุกแถวหลังจากนั้นตรวจไม่ผ่าน
    /// </summary>
    public static byte[] ChainHash(byte[] previousHash, params string?[] fields)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(previousHash);
        Span<byte> lengthPrefix = stackalloc byte[4];
        foreach (var field in fields)
        {
            // นำหน้าด้วยความยาว กันสองชุดค่าที่ต่อกันแล้วได้ข้อความเดียวกัน
            var bytes = Encoding.UTF8.GetBytes(field ?? "");
            BinaryPrimitives.WriteInt32BigEndian(lengthPrefix, bytes.Length);
            hash.AppendData(lengthPrefix);
            hash.AppendData(bytes);
        }
        return hash.GetHashAndReset();
    }
}
