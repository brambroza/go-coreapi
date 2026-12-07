using System.Security.Claims;
using System.Text.Json;
using goalongapi.Data;
using goalongapi.Dtos.Nis;
using goalongapi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Actions = goalongapi.Services.NisVaultAuditService.Actions;

namespace goalongapi.Controllers;

/// <summary>
/// NIS Vault — คลังรหัสผ่านอุปกรณ์ IT แยกตามลูกค้า (CRM: /productservice/vault)
///
/// ต่างจาก NisController ตรงที่ **ทุก action ต้องมี token** และ **ไม่รับ cmpid จาก client**:
/// บริษัทของผู้ใช้หาจากตารางบัญชีด้วย <c>sub</c> ใน token เท่านั้น
///
/// ด่านที่บังคับที่ backend (หน้าจอแค่แสดงตาม):
/// <list type="bullet">
/// <item>รายการ/รายละเอียดไม่มีรหัสผ่าน — รหัสออกจาก <c>items/{id}/reveal</c> ที่เดียว</item>
/// <item>reveal และ totp ต้องมี step-up token (ผ่าน 2FA ภายใน 5 นาที) ใน header <c>X-Vault-StepUp</c> และ purpose ต้องตรงกับงาน</item>
/// <item>อ่าน/เขียนความลับได้เฉพาะตอนคลังปลดล็อกด้วย key pass กลาง (ล็อกเองเมื่อไม่ใช้งาน)</item>
/// <item>ทุกการดู คัดลอก เปลี่ยน และทุกครั้งที่ถูกปฏิเสธ ลง log ที่แก้/ลบไม่ได้</item>
/// </list>
/// response: สำเร็จ = DTO ตรง ๆ · ผิดพลาด = <c>{ error, message }</c> (message ภาษาไทยแสดงให้ผู้ใช้ได้)
/// </summary>
[ApiController]
[Authorize]
[Route("api/nis/vault")]
public class NisVaultController(
    DatabaseContext db,
    NisVaultService vault,
    NisVaultKeyService keys,
    NisVaultAuditService audit,
    NisVaultAuthClient auth,
    NisVaultOptions options,
    ILogger<NisVaultController> logger) : ControllerBase
{
    private const string StepUpHeader = "X-Vault-StepUp";

    // ── ตัวช่วย ──

    /// <summary>
    /// ผู้ใช้ที่เรียก — ชื่อจาก claim <c>sub</c>, role จาก claim <c>role</c>, บริษัทจากตารางบัญชี
    /// (JwtBearer อาจ map ชื่อ claim เป็นแบบยาว จึงอ่านทั้งสองชื่อ)
    /// </summary>
    private async Task<NisVaultUser> CurrentUserAsync(CancellationToken ct)
    {
        var username = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(username)) throw new NisVaultException(401, "unauthorized", "ไม่พบผู้ใช้ใน token");

        var cmpId = await db.Accounts.AsNoTracking().Where(a => a.Username == username).Select(a => a.CmpId).FirstOrDefaultAsync(ct)
            ?? await db.AccountsGoogle.AsNoTracking().Where(a => a.Email == username).Select(a => a.CmpId).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(cmpId) || cmpId == "0") throw NisVaultException.Forbidden("บัญชีนี้ยังไม่ได้ผูกกับบริษัท");

        var role = User.FindFirst("role")?.Value ?? User.FindFirst(ClaimTypes.Role)?.Value;
        var userAgent = Request.Headers.UserAgent.ToString();
        return new NisVaultUser(cmpId, username, string.Equals(role, "mng", StringComparison.OrdinalIgnoreCase), ClientIp(),
            userAgent.Length > 300 ? userAgent[..300] : userAgent);
    }

    private string ClientIp()
    {
        if (options.TrustProxy)
        {
            // ตัวขวาสุดคือค่าที่ gateway ของเราเติมเอง
            var forwarded = Request.Headers["X-Forwarded-For"].ToString().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (forwarded.Length > 0) return forwarded[^1];
        }
        return HttpContext.Connection.RemoteIpAddress?.ToString() ?? "";
    }

    /// <summary>รัน action แล้วแปลง <see cref="NisVaultException"/> เป็น <c>{ error, message }</c> — ห้ามให้ความลับหลุดไปกับ exception อื่น</summary>
    private async Task<IActionResult> RunAsync(Func<NisVaultUser, Task<IActionResult>> action, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            return await action(await CurrentUserAsync(ct));
        }
        catch (NisVaultException ex)
        {
            return StatusCode(ex.Status, new { error = ex.Code, message = ex.Message });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // log เฉพาะชนิดและข้อความของ exception — body ของ request (ที่อาจมีรหัสผ่าน) ไม่ถูก log
            logger.LogError(ex, "NIS Vault: unhandled error at {Path}", Request.Path.Value);
            return StatusCode(500, new { error = "internal_error", message = "เกิดข้อผิดพลาด ลองใหม่อีกครั้ง" });
        }
    }

    private async Task RequireKeyHolderAsync(NisVaultUser user, string action, CancellationToken ct)
    {
        var permissions = await vault.PermissionsAsync(user, ct);
        if (permissions.IsKeyHolder) return;
        await audit.WriteAsync(user, new NisVaultAuditEntry(action, false, Detail: "ไม่ใช่ผู้ถือ key pass"), ct);
        throw NisVaultException.Forbidden("เฉพาะผู้ถือ key pass ทำรายการนี้ได้");
    }

    /// <summary>ตรวจ step-up token ใน header — ไม่ผ่านให้ลง log ว่าถูกปฏิเสธแล้วตอบ 428 ให้หน้าจอเปิดกล่องถามรหัส 2FA</summary>
    private async Task RequireStepUpAsync(NisVaultUser user, string purpose, string action, Guid itemId, CancellationToken ct)
    {
        var token = Request.Headers[StepUpHeader].ToString();
        if (await auth.ValidateStepUpAsync(token, user, purpose, ct)) return;
        await vault.LogDeniedAsync(user, action, itemId, string.IsNullOrEmpty(token) ? "ยังไม่ได้ยืนยัน 2FA" : "การยืนยัน 2FA หมดอายุหรือไม่ถูกต้อง", ct);
        throw new NisVaultException(428, "step_up_required", "ยืนยันตัวตนด้วยรหัส 6 หลักก่อน");
    }

    /// <summary>แปลงผลจาก auth service เป็น response — ไม่ส่ง 401 ต่อให้ CRM (จะถูกตีความว่า session หมดอายุแล้วเด้งออก)</summary>
    private IActionResult MfaResult(NisVaultAuthClient.Result result, Func<JsonElement, object> onOk)
    {
        if (result.Ok) return Ok(onOk(result.Body));
        var (status, message) = result.Error switch
        {
            "invalid_code" => (400, "รหัสไม่ถูกต้อง"),
            "account_locked" => (429, "ใส่รหัสผิดหลายครั้ง บัญชีถูกพักชั่วคราว ลองใหม่ภายหลัง"),
            "rate_limited" => (429, "ลองถี่เกินไป รอสักครู่แล้วลองใหม่"),
            "not_enrolled" => (409, "ยังไม่ได้เปิดใช้ 2FA"),
            "already_enabled" => (409, "เปิดใช้ 2FA ไว้แล้ว"),
            _ => (400, "ทำรายการไม่สำเร็จ"),
        };
        return StatusCode(status, new { error = result.Error == "" ? "mfa_failed" : result.Error, message });
    }

    private static string[] RecoveryCodes(JsonElement body) =>
        body.TryGetProperty("recovery_codes", out var codes) ? codes.EnumerateArray().Select(c => c.GetString() ?? "").ToArray() : [];

    // ── สถานะ / key pass ──

    /// <summary>GET api/nis/vault/status — คลังตั้งค่าแล้วหรือยัง ล็อกอยู่ไหม ผู้ใช้เปิด 2FA แล้วหรือยัง และมีสิทธิ์อะไร</summary>
    [HttpGet("status")]
    public Task<IActionResult> Status(CancellationToken ct) => RunAsync(async user =>
    {
        var permissions = await vault.PermissionsAsync(user, ct);
        var dto = new NisVaultStatusDto
        {
            Configured = options.AuthConfigured && options.ServerKeyBase64 != "",
            AutoLockMinutes = options.AutoLockMinutes,
            IsManager = user.IsManager,
            IsKeyHolder = permissions.IsKeyHolder,
            HasAccess = permissions.HasAny,
        };
        if (!dto.Configured) return Ok(dto);

        dto.Initialized = await keys.StateAsync(user.CmpId, ct) is not null;
        dto.UnlockedUntil = dto.Initialized ? await keys.UnlockedUntilAsync(user.CmpId) : null;
        dto.Unlocked = dto.UnlockedUntil is not null;
        dto.SharedUnlock = HttpContext.RequestServices.GetRequiredService<NisVaultSessionStore>().IsShared;

        var mfa = await auth.PostAsync("status", new { subject = user.Subject }, ct);
        if (mfa.Ok)
        {
            dto.MfaEnrolled = mfa.Body.GetProperty("enrolled").GetBoolean();
            dto.RecoveryCodesLeft = mfa.Body.GetProperty("recovery_codes_left").GetInt32();
        }
        return Ok(dto);
    }, ct);

    /// <summary>POST api/nis/vault/setup — ตั้ง key pass กลางครั้งแรก (เฉพาะผู้จัดการ) · ผู้ตั้งเป็นผู้ถือ key pass คนแรก</summary>
    [HttpPost("setup")]
    public Task<IActionResult> Setup([FromBody] NisVaultKeyPassRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        if (!user.IsManager) throw NisVaultException.Forbidden("เฉพาะผู้จัดการตั้ง key pass ครั้งแรกได้");
        await keys.SetupAsync(user, request.KeyPass, ct);
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.VaultSetup), ct);
        return NoContent();
    }, ct);

    /// <summary>POST api/nis/vault/unlock — ปลดล็อกคลังด้วย key pass กลาง (เฉพาะผู้ถือ key pass) · ผิดซ้ำครบเพดาน = 429</summary>
    [HttpPost("unlock")]
    public Task<IActionResult> Unlock([FromBody] NisVaultKeyPassRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        await RequireKeyHolderAsync(user, Actions.VaultUnlock, ct);
        if (!await keys.UnlockAsync(user, request.KeyPass, ct))
        {
            await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.VaultUnlock, false, Detail: "key pass ไม่ถูกต้อง"), ct);
            return BadRequest(new { error = "invalid_key_pass", message = "key pass ไม่ถูกต้อง" });
        }
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.VaultUnlock), ct);
        return Ok(new { unlockedUntil = await keys.UnlockedUntilAsync(user.CmpId) });
    }, ct);

    /// <summary>POST api/nis/vault/lock — ล็อกคลังทันที · ผู้มีสิทธิ์เข้าคลังทุกคนกดได้ (ล็อกไว้ปลอดภัยกว่าเสมอ)</summary>
    [HttpPost("lock")]
    public Task<IActionResult> Lock(CancellationToken ct) => RunAsync(async user =>
    {
        if (!(await vault.PermissionsAsync(user, ct)).HasAny) throw NisVaultException.Forbidden();
        await keys.LockAsync(user.CmpId);
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.VaultLock), ct);
        return NoContent();
    }, ct);

    /// <summary>GET api/nis/vault/keys — ภาพรวมกุญแจ: รุ่น key pass, ผู้ถือ, กุญแจต่อลูกค้า, ประวัติล็อก/ปลดล็อก</summary>
    [HttpGet("keys")]
    public Task<IActionResult> Keys(CancellationToken ct) => RunAsync(async user => Ok(await vault.KeysOverviewAsync(user, ct)), ct);

    /// <summary>POST api/nis/vault/keys/change-key-pass — เปลี่ยน key pass กลาง (เฉพาะผู้ถือ key pass) · ไม่ต้องเข้ารหัสรายการใหม่</summary>
    [HttpPost("keys/change-key-pass")]
    public Task<IActionResult> ChangeKeyPass([FromBody] NisVaultChangeKeyPassRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        await RequireKeyHolderAsync(user, Actions.KeyPassChange, ct);
        if (!await keys.ChangeKeyPassAsync(user, request.Current, request.Next, ct))
        {
            await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.KeyPassChange, false, Detail: "key pass ปัจจุบันไม่ถูกต้อง"), ct);
            return BadRequest(new { error = "invalid_key_pass", message = "key pass ปัจจุบันไม่ถูกต้อง" });
        }
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.KeyPassChange), ct);
        return NoContent();
    }, ct);

    /// <summary>POST api/nis/vault/keys/customers/{customerCode}/rotate — หมุนกุญแจของลูกค้า (เฉพาะผู้ถือ key pass, คลังต้องปลดล็อก)</summary>
    [HttpPost("keys/customers/{customerCode}/rotate")]
    public Task<IActionResult> RotateCustomerKey(string customerCode, CancellationToken ct) => RunAsync(async user =>
    {
        await RequireKeyHolderAsync(user, Actions.CustomerKeyRotate, ct);
        var rewrapped = await keys.RotateCustomerKeyAsync(user.CmpId, customerCode, ct);
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.CustomerKeyRotate, CustomerCode: customerCode, Detail: $"ห่อกุญแจใหม่ {rewrapped} รายการ"), ct);
        return Ok(new { rewrapped });
    }, ct);

    /// <summary>
    /// POST api/nis/vault/keys/customers/{customerCode}/destroy — ทำลายกุญแจของลูกค้า: รหัสทุกรายการของลูกค้านั้นอ่านไม่ได้ถาวร
    /// ย้อนกลับไม่ได้ · ต้องเป็นทั้งผู้จัดการและผู้ถือ key pass และพิมพ์รหัสลูกค้ายืนยันใน <c>confirm</c> พร้อมเหตุผล
    /// </summary>
    [HttpPost("keys/customers/{customerCode}/destroy")]
    public Task<IActionResult> DestroyCustomerKey(string customerCode, [FromBody] NisVaultConfirmRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        await RequireKeyHolderAsync(user, Actions.CustomerKeyDestroy, ct);
        if (!user.IsManager) throw NisVaultException.Forbidden("การทำลายกุญแจต้องเป็นผู้จัดการที่ถือ key pass");
        if (request.Confirm != customerCode) throw NisVaultException.Invalid("พิมพ์รหัสลูกค้าให้ตรงเพื่อยืนยัน");
        var reason = (request.Reason ?? "").Trim();
        if (reason.Length is < 3 or > 500) throw NisVaultException.Invalid("ระบุเหตุผล 3 ถึง 500 ตัวอักษร");

        var affected = await keys.DestroyCustomerKeyAsync(user, customerCode, ct);
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.CustomerKeyDestroy, CustomerCode: customerCode, Reason: reason, Detail: $"กระทบ {affected} รายการ"), ct);
        return Ok(new { affected });
    }, ct);

    // ── 2FA ของผู้ใช้ (ผ่าน auth-microservice) ──

    /// <summary>POST api/nis/vault/mfa/enroll — เริ่มเปิด 2FA: ได้ secret และลิงก์ otpauth สำหรับทำ QR (ยังไม่มีผลจนกว่าจะ activate)</summary>
    [HttpPost("mfa/enroll")]
    public Task<IActionResult> MfaEnroll(CancellationToken ct) => RunAsync(async user =>
    {
        var result = await auth.PostAsync("enroll", new { subject = user.Subject, label = $"NIS Vault ({user.Username})" }, ct);
        return MfaResult(result, body => new { secret = body.GetProperty("secret").GetString(), otpauthUrl = body.GetProperty("otpauth_url").GetString() });
    }, ct);

    /// <summary>POST api/nis/vault/mfa/activate — ยืนยันรหัสแรก: ได้รหัสกู้คืน 10 ชุด (แสดงครั้งเดียว)</summary>
    [HttpPost("mfa/activate")]
    public Task<IActionResult> MfaActivate([FromBody] NisVaultCodeRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        var result = await auth.PostAsync("activate", new { subject = user.Subject, code = request.Code ?? "" }, ct);
        if (result.Ok) await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.MfaEnroll), ct);
        return MfaResult(result, body => new { recoveryCodes = RecoveryCodes(body) });
    }, ct);

    /// <summary>
    /// POST api/nis/vault/mfa/step-up — ยืนยันรหัส 6 หลัก (หรือรหัสกู้คืน) แลก step-up token อายุ 5 นาที
    /// <c>purpose</c>: <c>reveal</c> = ดู/คัดลอกรหัสผ่าน · <c>totp</c> = ออกรหัส 2FA ของอุปกรณ์ (ต้องยืนยันแยกกัน)
    /// หน้าจอเก็บ token ในหน่วยความจำเท่านั้น แล้วส่งกลับใน header <c>X-Vault-StepUp</c>
    /// </summary>
    [HttpPost("mfa/step-up")]
    public Task<IActionResult> MfaStepUp([FromBody] NisVaultCodeRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        var purpose = request.Purpose switch
        {
            "reveal" => NisVaultAuthClient.PurposeReveal,
            "totp" => NisVaultAuthClient.PurposeTotp,
            _ => throw NisVaultException.Invalid("purpose ต้องเป็น reveal หรือ totp"),
        };
        if (!(await vault.PermissionsAsync(user, ct)).HasAny) throw NisVaultException.Forbidden("คุณยังไม่มีสิทธิ์เข้าคลัง");

        var method = request.Method == "recovery_code" ? "recovery_code" : "totp";
        var result = await auth.PostAsync("step-up", new { subject = user.Subject, code = request.Code ?? "", method, purpose }, ct);
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.MfaStepUp, result.Ok,
            Detail: $"{request.Purpose} · {(method == "totp" ? "รหัส 6 หลัก" : "รหัสกู้คืน")}{(result.Ok ? "" : " · " + result.Error)}"), ct);
        return MfaResult(result, body => new
        {
            stepUpToken = body.GetProperty("step_up_token").GetString(),
            expiresIn = body.GetProperty("expires_in").GetInt32(),
            recoveryCodesLeft = body.GetProperty("recovery_codes_left").GetInt32(),
            purpose = request.Purpose,
        });
    }, ct);

    /// <summary>POST api/nis/vault/mfa/recovery-codes — ออกรหัสกู้คืนชุดใหม่ (ต้องใส่รหัส 6 หลักปัจจุบัน) ชุดเก่าใช้ไม่ได้ทันที</summary>
    [HttpPost("mfa/recovery-codes")]
    public Task<IActionResult> MfaRecoveryCodes([FromBody] NisVaultCodeRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        var result = await auth.PostAsync("recovery-codes", new { subject = user.Subject, code = request.Code ?? "" }, ct);
        return MfaResult(result, body => new { recoveryCodes = RecoveryCodes(body) });
    }, ct);

    /// <summary>POST api/nis/vault/mfa/reset — ล้าง 2FA ของผู้ใช้อื่นในบริษัท (มือถือหาย) เฉพาะผู้จัดการ · ผู้ใช้นั้นต้องเปิด 2FA ใหม่</summary>
    [HttpPost("mfa/reset")]
    public Task<IActionResult> MfaReset([FromBody] NisVaultUsernameRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        if (!user.IsManager) throw NisVaultException.Forbidden("เฉพาะผู้จัดการล้าง 2FA ของผู้ใช้ได้");
        var username = (request.Username ?? "").Trim();
        var known = username.Length is > 0 and <= 100
            && (await db.Accounts.AsNoTracking().AnyAsync(a => a.Username == username && a.CmpId == user.CmpId, ct)
                || await db.AccountsGoogle.AsNoTracking().AnyAsync(a => a.Email == username && a.CmpId == user.CmpId, ct));
        if (!known) throw NisVaultException.Invalid("ไม่พบผู้ใช้นี้ในบริษัทของคุณ");

        var target = user with { Username = username };
        var result = await auth.PostAsync("reset", new { subject = target.Subject, label = user.Subject }, ct);
        await audit.WriteAsync(user, new NisVaultAuditEntry(Actions.MfaReset, result.Ok, Detail: username), ct);
        return result.Ok ? NoContent() : MfaResult(result, _ => new { });
    }, ct);

    // ── รายการ ──

    /// <summary>GET api/nis/vault/customers — ลูกค้าที่ผู้ใช้เห็นในคลัง + จำนวนรายการ</summary>
    [HttpGet("customers")]
    public Task<IActionResult> Customers(CancellationToken ct) => RunAsync(async user => Ok(await vault.CustomersAsync(user, ct)), ct);

    /// <summary>GET api/nis/vault/items?customerCode=&amp;kind=&amp;q= — รายการที่ผู้ใช้เห็น (ไม่มีรหัสผ่าน)</summary>
    [HttpGet("items")]
    public Task<IActionResult> Items([FromQuery] string? customerCode, [FromQuery] string? kind, [FromQuery] string? q, CancellationToken ct) =>
        RunAsync(async user => Ok(await vault.ListAsync(user, customerCode, kind, q, ct)), ct);

    /// <summary>GET api/nis/vault/items/{id} — รายละเอียด + ประวัติรุ่นรหัส (ไม่มีตัวรหัส)</summary>
    [HttpGet("items/{id:guid}")]
    public Task<IActionResult> Item(Guid id, CancellationToken ct) => RunAsync(async user => Ok(await vault.GetAsync(user, id, ct)), ct);

    /// <summary>POST api/nis/vault/items — เพิ่มรายการ · ส่ง <c>password</c> มาด้วยได้เมื่อคลังปลดล็อก หรือเว้นไว้เป็น "รอใส่รหัส"</summary>
    [HttpPost("items")]
    public Task<IActionResult> CreateItem([FromBody] NisVaultItemRequest request, CancellationToken ct) =>
        RunAsync(async user => Ok(await vault.CreateAsync(user, request, ct)), ct);

    /// <summary>PUT api/nis/vault/items/{id} — แก้ไขข้อมูลรายการ (ไม่รวมรหัสผ่าน ย้ายลูกค้าไม่ได้)</summary>
    [HttpPut("items/{id:guid}")]
    public Task<IActionResult> UpdateItem(Guid id, [FromBody] NisVaultItemRequest request, CancellationToken ct) =>
        RunAsync(async user => Ok(await vault.UpdateAsync(user, id, request, ct)), ct);

    /// <summary>POST api/nis/vault/items/{id}/delete — ลบรายการ (ซ่อน) ต้องระบุเหตุผล · ใช้ POST เพราะมี body</summary>
    [HttpPost("items/{id:guid}/delete")]
    public Task<IActionResult> DeleteItem(Guid id, [FromBody] NisVaultReasonRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        await vault.DeleteAsync(user, id, request.Reason, ct);
        return NoContent();
    }, ct);

    /// <summary>PUT api/nis/vault/items/{id}/password — บันทึกรหัสผ่านใหม่ (เปลี่ยนที่อุปกรณ์เองแล้ว) รหัสเดิมเก็บเป็นประวัติ</summary>
    [HttpPut("items/{id:guid}/password")]
    public Task<IActionResult> SetPassword(Guid id, [FromBody] NisVaultPasswordRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        await vault.SetPasswordAsync(user, id, request, ct);
        return NoContent();
    }, ct);

    /// <summary>
    /// POST api/nis/vault/items/{id}/reveal — ดูหรือคัดลอกรหัสผ่าน / รหัสสำรองของอุปกรณ์
    /// ต้องมี header <c>X-Vault-StepUp</c> (purpose reveal) + เหตุผล · ไม่มี/หมดอายุ = 428 <c>step_up_required</c>
    /// </summary>
    [HttpPost("items/{id:guid}/reveal")]
    public Task<IActionResult> Reveal(Guid id, [FromBody] NisVaultRevealRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        await RequireStepUpAsync(user, NisVaultAuthClient.PurposeReveal, request.Intent == "copy" ? Actions.Copy : Actions.Reveal, id, ct);
        return Ok(await vault.RevealAsync(user, id, request, ct));
    }, ct);

    // ── 2FA ของอุปกรณ์ ──

    /// <summary>POST api/nis/vault/device-2fa/preview — คำนวณรหัสจาก secret ที่เพิ่งได้จากอุปกรณ์ เพื่อกรอกยืนยันที่อุปกรณ์ก่อนบันทึก (ไม่เก็บ)</summary>
    [HttpPost("device-2fa/preview")]
    public Task<IActionResult> PreviewDevice2Fa([FromBody] NisVaultTotpPreviewRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        if (!(await vault.PermissionsAsync(user, ct)).HasAny) throw NisVaultException.Forbidden();
        return Ok(NisVaultService.PreviewTotp(request.Secret));
    }, ct);

    /// <summary>PUT api/nis/vault/items/{id}/device-2fa — เก็บ TOTP secret ของอุปกรณ์ (+ รหัสสำรอง) หลังยืนยันว่ารหัสใช้ได้จริง</summary>
    [HttpPut("items/{id:guid}/device-2fa")]
    public Task<IActionResult> SetDevice2Fa(Guid id, [FromBody] NisVaultDevice2FaRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        await vault.SetDevice2FaAsync(user, id, request, ct);
        return NoContent();
    }, ct);

    /// <summary>POST api/nis/vault/items/{id}/device-2fa/remove — ลบ 2FA ของอุปกรณ์ออกจากคลัง ต้องระบุเหตุผล</summary>
    [HttpPost("items/{id:guid}/device-2fa/remove")]
    public Task<IActionResult> RemoveDevice2Fa(Guid id, [FromBody] NisVaultReasonRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        await vault.RemoveDevice2FaAsync(user, id, request.Reason, ct);
        return NoContent();
    }, ct);

    /// <summary>
    /// POST api/nis/vault/items/{id}/totp — ออกรหัส 2FA ปัจจุบันของอุปกรณ์
    /// ต้องมี header <c>X-Vault-StepUp</c> (purpose totp — คนละใบกับตอนดูรหัสผ่าน) + เหตุผล
    /// </summary>
    [HttpPost("items/{id:guid}/totp")]
    public Task<IActionResult> Totp(Guid id, [FromBody] NisVaultReasonRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        await RequireStepUpAsync(user, NisVaultAuthClient.PurposeTotp, Actions.TotpIssue, id, ct);
        return Ok(await vault.TotpAsync(user, id, request.Reason, ct));
    }, ct);

    // ── log / สิทธิ์ ──

    /// <summary>GET api/nis/vault/log?group=&amp;customerCode=&amp;itemId=&amp;username=&amp;beforeId=&amp;take= — บันทึกการเข้าถึง ใหม่สุดก่อน</summary>
    [HttpGet("log")]
    public Task<IActionResult> Log([FromQuery] string? group, [FromQuery] string? customerCode, [FromQuery] Guid? itemId,
        [FromQuery] string? username, [FromQuery] long? beforeId, [FromQuery] int take = 50, CancellationToken ct = default) =>
        RunAsync(async user => Ok(await vault.LogAsync(user, group, customerCode, itemId, username, beforeId, take, ct)), ct);

    /// <summary>GET api/nis/vault/log/verify — ตรวจสาย hash ของ log ทั้งบริษัท (เฉพาะผู้จัดการ) · <c>firstBrokenId</c> = null คือครบถ้วน</summary>
    [HttpGet("log/verify")]
    public Task<IActionResult> VerifyLog(CancellationToken ct) => RunAsync(async user =>
    {
        if (!user.IsManager) throw NisVaultException.Forbidden("เฉพาะผู้จัดการ");
        var (checkedRows, firstBrokenId) = await audit.VerifyAsync(user.CmpId, ct);
        return Ok(new { checkedRows, firstBrokenId, intact = firstBrokenId is null });
    }, ct);

    /// <summary>GET api/nis/vault/access — สิทธิ์ทั้งหมดของบริษัท (เฉพาะผู้จัดการ)</summary>
    [HttpGet("access")]
    public Task<IActionResult> Access(CancellationToken ct) => RunAsync(async user => Ok(await vault.AccessListAsync(user, ct)), ct);

    /// <summary>POST api/nis/vault/access — ให้สิทธิ์ผู้ใช้ต่อ ลูกค้า (view | edit) หรือให้เป็นผู้ถือ key pass (keyholder)</summary>
    [HttpPost("access")]
    public Task<IActionResult> Grant([FromBody] NisVaultAccessRequest request, CancellationToken ct) =>
        RunAsync(async user => Ok(await vault.GrantAsync(user, request, ct)), ct);

    /// <summary>DELETE api/nis/vault/access/{id} — ถอนสิทธิ์ · ถอนผู้ถือ key pass คนสุดท้ายไม่ได้</summary>
    [HttpDelete("access/{id:guid}")]
    public Task<IActionResult> Revoke(Guid id, CancellationToken ct) => RunAsync(async user =>
    {
        await vault.RevokeAsync(user, id, ct);
        return NoContent();
    }, ct);

    // ── ทะเบียนอุปกรณ์ ──

    /// <summary>GET api/nis/vault/equipment?customerCode= — อุปกรณ์ในทะเบียนของลูกค้า + จำนวนบัญชีในคลังที่ผูกอยู่</summary>
    [HttpGet("equipment")]
    public Task<IActionResult> Equipment([FromQuery] string? customerCode, CancellationToken ct) =>
        RunAsync(async user => Ok(await vault.EquipmentAsync(user, customerCode, ct)), ct);

    /// <summary>POST api/nis/vault/import-equipment — สร้างรายการ "รอใส่รหัส" จากอุปกรณ์ในทะเบียนที่เลือก (ข้ามเครื่องที่มีบัญชีแล้ว)</summary>
    [HttpPost("import-equipment")]
    public Task<IActionResult> ImportEquipment([FromBody] NisVaultImportRequest request, CancellationToken ct) => RunAsync(async user =>
    {
        var (created, skipped) = await vault.ImportEquipmentAsync(user, request, ct);
        return Ok(new { created, skipped });
    }, ct);
}
