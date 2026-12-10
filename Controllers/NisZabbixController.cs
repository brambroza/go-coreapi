using System.Security.Claims;
using goalongapi.Dtos.Nis;
using goalongapi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace goalongapi.Controllers;

/// <summary>
/// Zabbix Map Studio (CRM: /productservice/zabbix-map) — proxy อ่านอย่างเดียวไป Zabbix กลางเครื่องเดียว
///
/// <list type="bullet">
/// <item>URL และ token มาจาก config ของ server เท่านั้น (<c>NisZabbix</c>) · browser ไม่เห็น token และส่ง URL มาไม่ได้</item>
/// <item>ทุก action ต้องมี token ของ CRM และ role claim = <c>mng</c> — ไม่ใช่ mng ได้ 403</item>
/// <item>ลูกค้าแต่ละรายแยกกันด้วย host group ของ Zabbix (เฟส 1 ยังไม่ผูก host group กับลูกค้าใน DB)</item>
/// </list>
/// response: สำเร็จ = DTO ตรง ๆ · ผิดพลาด = <c>{ error, message }</c> (message ภาษาไทยแสดงให้ผู้ใช้ได้)
/// </summary>
[ApiController]
[Authorize]
[Route("api/nis/zabbix")]
public class NisZabbixController(NisZabbixClient zabbix, NisZabbixOptions options) : ControllerBase
{
    /// <summary>
    /// GET api/nis/zabbix/status — ตั้งค่าแล้วหรือยัง และ version ของ Zabbix
    /// · ยังไม่ตั้งค่า = 200 พร้อม <c>configured=false</c> (หน้าจอแสดงข้อความ ไม่ใช่ error)
    /// </summary>
    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        if (!IsManager()) return Forbidden();
        if (!options.Configured) return Ok(new NisZabbixStatusDto(false, null, options.ServerName));
        return await Run(async () => Ok(new NisZabbixStatusDto(true, await zabbix.VersionAsync(ct), options.ServerName)));
    }

    /// <summary>GET api/nis/zabbix/hostgroups — host group ที่มี host อยู่ เรียงตามชื่อ</summary>
    [HttpGet("hostgroups")]
    public async Task<IActionResult> HostGroups(CancellationToken ct)
    {
        if (!IsManager()) return Forbidden();
        return await Run(async () => Ok(await zabbix.HostGroupsAsync(ct)));
    }

    /// <summary>GET api/nis/zabbix/hosts?groupid= — host ในกลุ่ม พร้อม IP และชื่อ template</summary>
    [HttpGet("hosts")]
    public async Task<IActionResult> Hosts([FromQuery] string? groupid, CancellationToken ct)
    {
        if (!IsManager()) return Forbidden();
        if (!NisZabbixClient.IsValidGroupId(groupid)) return Error(400, "invalid_groupid", "groupid ต้องเป็นตัวเลข");
        return await Run(async () => Ok(await zabbix.HostsAsync(groupid!, ct)));
    }

    /// <summary>
    /// POST api/nis/zabbix/ports — item traffic ขาเข้าของ host ที่ระบุ (ใช้เลือก port ให้เส้นบนผัง)
    /// · body <c>{ hosts: string[], keyPrefix?: string }</c> · host ไม่เกิน 300 ตัว ชื่อละไม่เกิน 128 ตัวอักษร
    /// </summary>
    /// <summary>
    /// GET api/nis/zabbix/vm-hypervisors?groupid= — VM แต่ละตัวอยู่บน hypervisor ไหน (จาก template VMware Guest)
    /// · ใช้วาดเส้น VM → ESXi โดยไม่ต้องเดา · ไม่มี item = รายการว่าง
    /// </summary>
    [HttpGet("vm-hypervisors")]
    public async Task<IActionResult> VmHypervisors([FromQuery] string? groupid, CancellationToken ct)
    {
        if (!IsManager()) return Forbidden();
        if (!NisZabbixClient.IsValidGroupId(groupid)) return Error(400, "invalid_groupid", "groupid ต้องเป็นตัวเลข");
        return await Run(async () => Ok(await zabbix.VmHypervisorsAsync(groupid!, ct)));
    }

    [HttpPost("ports")]
    public async Task<IActionResult> Ports([FromBody] NisZabbixPortsRequest? body, CancellationToken ct)
    {
        if (!IsManager()) return Forbidden();
        var hosts = NisZabbixClient.CleanHostNames(body?.Hosts);
        if (hosts is null)
            return Error(400, "invalid_hosts", $"รายชื่อ host ไม่ถูกต้อง (ไม่เกิน {NisZabbixClient.MaxHostsPerRequest} ตัว ชื่อละไม่เกิน {NisZabbixClient.MaxHostNameLength} ตัวอักษร)");
        var prefix = string.IsNullOrWhiteSpace(body?.KeyPrefix) ? NisZabbixClient.DefaultKeyPrefix : body!.KeyPrefix!.Trim();
        if (!NisZabbixClient.IsValidKeyPrefix(prefix)) return Error(400, "invalid_key_prefix", "item key มีตัวอักษรที่ใช้ไม่ได้");
        return await Run(async () => Ok(await zabbix.PortsAsync(hosts, prefix, ct)));
    }

    /// <summary>แปลง <see cref="NisZabbixException"/> เป็น response</summary>
    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (NisZabbixException ex)
        {
            return Error(ex.Status, ex.Code, ex.Message);
        }
    }

    private ObjectResult Error(int status, string code, string message) => StatusCode(status, new { error = code, message });

    private ObjectResult Forbidden() => Error(403, "forbidden", "เฉพาะ Service Manager (role mng) เท่านั้น");

    /// <summary>
    /// role claim จาก JWT — AccountService ใส่เป็น claim type "role" ค่า "mng" | "staff" · JwtBearer อาจ map เป็น ClaimTypes.Role จึงอ่านทั้งสองชื่อ
    /// </summary>
    private bool IsManager()
    {
        var role = User.FindFirst("role")?.Value ?? User.FindFirst(ClaimTypes.Role)?.Value;
        return string.Equals(role, "mng", StringComparison.OrdinalIgnoreCase);
    }
}
