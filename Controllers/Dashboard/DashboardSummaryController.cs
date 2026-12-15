using System.Globalization;
using System.Security.Claims;
using goalongapi.Data;
using goalongapi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace goalongapi.Controllers;

/// <summary>
/// สรุป dashboard ขาย / งานบริการ — endpoint เดียวต่อหน้า แทนการยิง endpoint แยก 9 + 5 ตัว
/// (<c>DashboardSaleController</c> / <c>DashboardServiceController</c> เดิมยังอยู่ ไม่ได้ลบ)
///
/// **ไม่รับ user / cmpid จาก client** — ผู้ใช้จาก claim <c>sub</c> · บริษัทจากตารางบัญชี
/// (แบบเดียวกับ NisEquipmentInventoryController) endpoint เดิมเชื่อ query string ทำให้ดูข้อมูลบริษัท/คนอื่นได้
/// response: สำเร็จ = DTO ตรง ๆ · ผิดพลาด = <c>{ error, message }</c>
/// </summary>
[ApiController]
[Authorize]
[Route("api/dashboard")]
public class DashboardSummaryController(
    DatabaseContext db,
    DashboardSummaryService summary,
    ILogger<DashboardSummaryController> logger) : ControllerBase
{
    /// <summary>ปีต่ำสุด/สูงสุดที่รับ (ค.ศ.)</summary>
    private const int MinYear = 2000, MaxYear = 2100;

    /// <summary>
    /// GET api/dashboard/sales/summary?year=2026&amp;sdate=2026-01-01&amp;edate=2026-03-31
    /// — ข้อมูล dashboard ขายทั้งหมด ทั้งทั้งบริษัท (<c>all</c>) และเฉพาะผู้ใช้ (<c>me</c>)
    /// </summary>
    /// <param name="year">ปี ค.ศ. (ไม่ส่ง = ปีปัจจุบัน)</param>
    /// <param name="sdate">วันเริ่มของ top monthly yyyy-MM-dd (ไม่ส่ง = "-" ไม่กรอง)</param>
    /// <param name="edate">วันสิ้นสุดของ top monthly yyyy-MM-dd (ไม่ส่ง = "-" ไม่กรอง)</param>
    /// <param name="ct">cancellation token</param>
    [HttpGet("sales/summary")]
    public async Task<IActionResult> SalesSummary(
        [FromQuery] int? year, [FromQuery] string? sdate, [FromQuery] string? edate, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";

        var y = year ?? DateTime.Now.Year;
        if (y < MinYear || y > MaxYear)
            return BadRequest(new { error = "invalid_year", message = "ปีไม่ถูกต้อง" });

        if (!TryNormalizeDate(sdate, out var s) || !TryNormalizeDate(edate, out var e))
            return BadRequest(new { error = "invalid_date", message = "รูปแบบวันที่ต้องเป็น yyyy-MM-dd" });
        if (s != "-" && e != "-" && string.CompareOrdinal(s, e) > 0)
            return BadRequest(new { error = "invalid_range", message = "วันเริ่มต้องไม่หลังวันสิ้นสุด" });

        var user = await CurrentUserAsync(ct);
        if (user == null) return Forbidden();

        try
        {
            return Ok(await summary.GetSalesSummaryAsync(user.Value.cmpId, user.Value.username, y, s, e, ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "dashboard sales summary failed (year {Year})", y);
            return StatusCode(500, new { error = "summary_failed", message = "โหลดข้อมูล dashboard ขายไม่สำเร็จ" });
        }
    }

    /// <summary>
    /// GET api/dashboard/service/summary?year=2026 — ข้อมูล dashboard งานบริการทั้งหมด
    /// </summary>
    /// <param name="year">ปี ค.ศ. (ไม่ส่ง = ปีปัจจุบัน)</param>
    /// <param name="ct">cancellation token</param>
    [HttpGet("service/summary")]
    public async Task<IActionResult> ServiceSummary([FromQuery] int? year, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";

        var y = year ?? DateTime.Now.Year;
        if (y < MinYear || y > MaxYear)
            return BadRequest(new { error = "invalid_year", message = "ปีไม่ถูกต้อง" });

        var user = await CurrentUserAsync(ct);
        if (user == null) return Forbidden();

        try
        {
            return Ok(await summary.GetServiceSummaryAsync(user.Value.cmpId, user.Value.username, y, ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "dashboard service summary failed (year {Year})", y);
            return StatusCode(500, new { error = "summary_failed", message = "โหลดข้อมูล dashboard งานบริการไม่สำเร็จ" });
        }
    }

    /// <summary>
    /// ตรวจวันที่ — ว่าง / "-" = "-" (ไม่กรอง ตามค่าที่ SP เดิมรับ) · อย่างอื่นต้องเป็น yyyy-MM-dd ที่มีอยู่จริง
    /// </summary>
    /// <param name="input">ค่าจาก query</param>
    /// <param name="normalized">ค่าที่จะส่งเข้า SP</param>
    public static bool TryNormalizeDate(string? input, out string normalized)
    {
        normalized = "-";
        if (string.IsNullOrWhiteSpace(input) || input.Trim() == "-") return true;

        if (!DateTime.TryParseExact(input.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var d))
            return false;

        normalized = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return true;
    }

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
}
