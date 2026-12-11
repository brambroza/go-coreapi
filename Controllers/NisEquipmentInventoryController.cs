using System.Security.Claims;
using goalongapi.Data;
using goalongapi.Dtos.Nis;
using goalongapi.Helpers;
using goalongapi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace goalongapi.Controllers;

/// <summary>
/// ทะเบียนอุปกรณ์พร้อมข้อมูลเครือข่าย / Backup — รูปแบบไฟล์ NIS-AutoBackup (CRM: Equipment Master)
///
/// แยกจาก <c>api/nis/equipment</c> ของ NisController เพราะข้อมูลชุดนี้ (IP จัดการ, platform, ชื่อชุดรหัส)
/// คือแผนผังเครือข่ายของลูกค้า: **ทุก action ต้องมี token** และ **ไม่รับ cmpid จาก client**
/// (บริษัทหาจากตารางบัญชีด้วย <c>sub</c> ใน token แบบเดียวกับ NisVaultController)
/// response: สำเร็จ = DTO ตรง ๆ · ผิดพลาด = <c>{ error, message }</c>
/// </summary>
[ApiController]
[Authorize]
[Route("api/nis/equipment-inventory")]
public class NisEquipmentInventoryController(
    DatabaseContext db,
    NisEquipmentInventoryService inventory,
    ILogger<NisEquipmentInventoryController> logger) : ControllerBase
{
    /// <summary>ขนาดไฟล์นำเข้าสูงสุด</summary>
    private const long MaxFileBytes = 5 * 1024 * 1024;

    /// <summary>ผู้ใช้ที่เรียก — ชื่อจาก claim <c>sub</c> · บริษัทจากตารางบัญชี · null = ไม่ผ่าน</summary>
    private async Task<(string cmpId, string username)?> CurrentUserAsync(CancellationToken ct)
    {
        var username = User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(username)) return null;

        var cmpId = await db.Accounts.AsNoTracking().Where(a => a.Username == username).Select(a => a.CmpId).FirstOrDefaultAsync(ct)
            ?? await db.AccountsGoogle.AsNoTracking().Where(a => a.Email == username).Select(a => a.CmpId).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(cmpId) || cmpId == "0") return null;

        return (cmpId, username);
    }

    private ObjectResult Forbidden() =>
        StatusCode(403, new { error = "forbidden", message = "บัญชีนี้ยังไม่ได้ผูกกับบริษัท" });

    /// <summary>
    /// GET api/nis/equipment-inventory?customerCode= — รายการอุปกรณ์ของลูกค้าพร้อมช่องเครือข่าย
    /// </summary>
    /// <param name="customerCode">รหัสลูกค้า</param>
    /// <param name="ct">cancellation token</param>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? customerCode, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        if (!NisEquipmentInventoryService.IsValidCustomerCode(customerCode))
            return BadRequest(new { error = "invalid_customer", message = "รหัสลูกค้าไม่ถูกต้อง" });

        var user = await CurrentUserAsync(ct);
        if (user == null) return Forbidden();

        return Ok(await inventory.ListAsync(user.Value.cmpId, customerCode!, ct));
    }

    /// <summary>
    /// POST api/nis/equipment-inventory/import (multipart: file, customerCode, validateOnly)
    /// นำเข้าไฟล์ .xlsx รูปแบบ NIS-AutoBackup — upsert ด้วยชื่ออุปกรณ์ต่อลูกค้า · ผิดแม้แถวเดียวไม่บันทึกเลย
    /// ตอบ 200 เสมอเมื่ออ่านไฟล์ได้: ดู <c>recognized</c> / <c>errors</c> / <c>saved</c> ใน body
    /// (<c>recognized = false</c> = ไม่ใช่รูปแบบนี้ ให้ CRM ใช้ import เดิมของ Equipment Master)
    /// </summary>
    /// <param name="file">ไฟล์ .xlsx</param>
    /// <param name="customerCode">รหัสลูกค้า</param>
    /// <param name="validateOnly">true = ตรวจอย่างเดียว ไม่บันทึก</param>
    /// <param name="ct">cancellation token</param>
    [HttpPost("import")]
    [RequestSizeLimit(MaxFileBytes + 64 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxFileBytes + 64 * 1024)]
    public async Task<IActionResult> Import(
        IFormFile? file,
        [FromForm] string? customerCode,
        [FromForm] bool validateOnly,
        CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        if (!NisEquipmentInventoryService.IsValidCustomerCode(customerCode))
            return BadRequest(new { error = "invalid_customer", message = "รหัสลูกค้าไม่ถูกต้อง" });
        if (file == null || file.Length == 0)
            return BadRequest(new { error = "file_required", message = "ไม่พบไฟล์" });
        if (file.Length > MaxFileBytes)
            return BadRequest(new { error = "file_too_large", message = "ไฟล์ใหญ่เกิน 5 MB" });
        if (!string.Equals(Path.GetExtension(file.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
            return Ok(new NisEquipmentInventoryImportResultDto { Recognized = false, ValidateOnly = validateOnly });

        var user = await CurrentUserAsync(ct);
        if (user == null) return Forbidden();

        NisEquipmentInventoryParseResult parsed;
        try
        {
            await using var stream = file.OpenReadStream();
            parsed = NisEquipmentInventoryParser.Parse(stream);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // log เฉพาะชนิดของ exception — เนื้อไฟล์อาจมีข้อมูลเครือข่ายของลูกค้า
            logger.LogWarning("NIS equipment inventory: อ่านไฟล์ไม่ได้ ({Type})", ex.GetType().Name);
            return BadRequest(new { error = "unreadable_file", message = "ไม่สามารถอ่านไฟล์ Excel ได้" });
        }

        try
        {
            var result = await inventory.ImportAsync(user.Value.cmpId, customerCode!, user.Value.username, parsed, validateOnly, ct);
            return Ok(result);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "NIS equipment inventory: นำเข้าไม่สำเร็จ (customer={Customer})", customerCode);
            return StatusCode(500, new { error = "internal_error", message = "นำเข้าไม่สำเร็จ ลองใหม่อีกครั้ง" });
        }
    }
}
