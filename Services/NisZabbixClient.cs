using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using goalongapi.Dtos.Nis;

namespace goalongapi.Services;

/// <summary>ข้อผิดพลาดของงาน Zabbix — controller แปลงเป็น <c>{ error, message }</c> พร้อม HTTP status</summary>
public sealed class NisZabbixException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

/// <summary>
/// ค่า config ของ Zabbix กลาง (section <c>NisZabbix</c>) — มีเครื่องเดียวสำหรับทุกลูกค้า ลูกค้าแยกกันด้วย host group
/// · <c>ApiToken</c> ต้องมาจาก environment (<c>NisZabbix__ApiToken</c>) ไม่ใส่ใน appsettings ที่ commit
/// · URL มาจาก config เท่านั้น client ส่ง URL มาไม่ได้ จึงไม่มีช่องให้ยิงไปเครื่องอื่น (SSRF)
/// </summary>
public sealed class NisZabbixOptions
{
    public NisZabbixOptions(IConfiguration configuration)
    {
        var section = configuration.GetSection("NisZabbix");
        AllowHttp = section.GetValue<bool?>("AllowHttp") ?? false;
        ApiUrl = NormalizeApiUrl(section["Url"], AllowHttp);
        ApiToken = (section["ApiToken"] ?? "").Trim();
        TimeoutSeconds = Math.Clamp(section.GetValue<int?>("TimeoutSeconds") ?? 20, 5, 120);
    }

    /// <summary>URL เต็มของ <c>api_jsonrpc.php</c> · ว่าง = ยังไม่ตั้งหรือรูปแบบผิด</summary>
    public string ApiUrl { get; }
    public string ApiToken { get; }
    public int TimeoutSeconds { get; }
    /// <summary>true = ยอมให้ใช้ http:// (เฉพาะ Zabbix ในวง LAN ที่ไม่มี TLS) · ค่าเริ่มต้นบังคับ https</summary>
    public bool AllowHttp { get; }

    /// <summary>ตั้งค่าครบพอจะเรียก Zabbix ได้หรือยัง</summary>
    public bool Configured => ApiUrl != "" && ApiToken != "";

    /// <summary>ชื่อเครื่องของ Zabbix สำหรับแสดงผล (ไม่มี path)</summary>
    public string? ServerName => ApiUrl == "" ? null : new Uri(ApiUrl).Host;

    /// <summary>
    /// ตรวจและเติม URL ให้ลงท้าย <c>api_jsonrpc.php</c> — ต้องเป็น https (หรือ http เมื่อ <paramref name="allowHttp"/>)
    /// ไม่มี user:password, query หรือ fragment · ผิดรูปแบบคืนค่าว่าง
    /// </summary>
    public static string NormalizeApiUrl(string? raw, bool allowHttp)
    {
        var text = (raw ?? "").Trim();
        if (text == "" || !Uri.TryCreate(text, UriKind.Absolute, out var uri)) return "";
        if (uri.Scheme != Uri.UriSchemeHttps && !(allowHttp && uri.Scheme == Uri.UriSchemeHttp)) return "";
        if (uri.UserInfo != "") return "";
        var path = uri.AbsolutePath;
        if (!path.EndsWith("api_jsonrpc.php", StringComparison.Ordinal)) path = path.TrimEnd('/') + "/api_jsonrpc.php";
        return new UriBuilder(uri.Scheme, uri.Host, uri.Port, path).Uri.AbsoluteUri;
    }
}

/// <summary>
/// เรียก Zabbix JSON-RPC (อ่านอย่างเดียว) ให้ Zabbix Map Studio ใน CRM — token อยู่ที่ server เท่านั้น ไม่ส่งออกไปที่ browser และไม่ลง log
/// · <c>apiinfo.version</c> ต้องไม่ส่ง header Authorization (Zabbix ปฏิเสธ) · method อื่นใช้ <c>Bearer</c>
/// · register เป็น singleton ใน Program.cs
/// </summary>
public sealed class NisZabbixClient(IHttpClientFactory httpClientFactory, NisZabbixOptions options, ILogger<NisZabbixClient> logger)
{
    /// <summary>จำนวน host สูงสุดต่อคำขอ port หนึ่งครั้ง</summary>
    public const int MaxHostsPerRequest = 300;
    /// <summary>ความยาวสูงสุดของ technical name (Zabbix จำกัด 128)</summary>
    public const int MaxHostNameLength = 128;
    /// <summary>item key ขาเข้าเริ่มต้น ตรงกับ template SNMP interface ของ Zabbix</summary>
    public const string DefaultKeyPrefix = "net.if.in[ifHCInOctets.";

    private static readonly Regex KeyPrefixPattern = new(@"^[A-Za-z0-9_.\-\[\],]{1,100}$", RegexOptions.Compiled);
    private static readonly Regex GroupIdPattern = new(@"^\d{1,20}$", RegexOptions.Compiled);

    /// <summary>version ของ Zabbix — ใช้ตรวจว่าเครื่องตอบ</summary>
    public async Task<string> VersionAsync(CancellationToken ct)
    {
        var result = await CallAsync("apiinfo.version", Array.Empty<object>(), ct);
        return result.ValueKind == JsonValueKind.String ? result.GetString() ?? "" : result.ToString();
    }

    /// <summary>host group ที่มี host อยู่ เรียงตามชื่อ</summary>
    public async Task<IReadOnlyList<NisZabbixHostGroupDto>> HostGroupsAsync(CancellationToken ct)
    {
        var result = await CallAsync("hostgroup.get", new { output = new[] { "groupid", "name" }, with_hosts = true, sortfield = "name" }, ct);
        return ParseHostGroups(result);
    }

    /// <summary>host ในกลุ่ม พร้อม IP และชื่อ template (ใช้เดาชนิดอุปกรณ์)</summary>
    public async Task<IReadOnlyList<NisZabbixHostDto>> HostsAsync(string groupId, CancellationToken ct)
    {
        if (!IsValidGroupId(groupId)) throw new NisZabbixException(400, "invalid_groupid", "groupid ต้องเป็นตัวเลข");
        var result = await CallAsync("host.get", new
        {
            groupids = new[] { groupId },
            output = new[] { "hostid", "host", "name", "status" },
            selectInterfaces = new[] { "ip", "main" },
            selectParentTemplates = new[] { "name" },
            sortfield = "name",
        }, ct);
        return ParseHosts(result);
    }

    /// <summary>item key ของชื่อ hypervisor ใน template VMware Guest (ค่าเป็นชื่อ hypervisor ตามที่ vCenter/ESXi รายงาน)</summary>
    public const string VmHypervisorKeyPrefix = "vmware.vm.hv.name[";

    /// <summary>
    /// ชื่อ hypervisor ของ VM ทุกตัวในกลุ่ม — อ่านค่าล่าสุดของ <c>vmware.vm.hv.name</c> (อ่านอย่างเดียว)
    /// · VM ที่ไม่มี item นี้หรือยังไม่มีค่า ไม่อยู่ในผล
    /// </summary>
    public async Task<IReadOnlyList<NisZabbixVmHypervisorDto>> VmHypervisorsAsync(string groupId, CancellationToken ct)
    {
        if (!IsValidGroupId(groupId)) throw new NisZabbixException(400, "invalid_groupid", "groupid ต้องเป็นตัวเลข");
        var result = await CallAsync("item.get", new
        {
            groupids = new[] { groupId },
            output = new[] { "hostid", "lastvalue" },
            selectHosts = new[] { "host", "name" },
            search = new Dictionary<string, string> { ["key_"] = VmHypervisorKeyPrefix },
            startSearch = true,
        }, ct);
        return ParseVmHypervisors(result);
    }

    /// <summary>item traffic ขาเข้าของ host ตามชื่อ technical name — 2 คำขอ: หา hostid ก่อน แล้วค่อยดึง item</summary>
    public async Task<IReadOnlyList<NisZabbixPortItemDto>> PortsAsync(IReadOnlyList<string> hosts, string keyPrefix, CancellationToken ct)
    {
        if (hosts.Count == 0) return [];
        var found = await CallAsync("host.get", new { output = new[] { "hostid", "host" }, filter = new { host = hosts } }, ct);
        var hostById = new Dictionary<string, string>();
        if (found.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in found.EnumerateArray())
            {
                var id = Str(row, "hostid");
                if (id != "") hostById[id] = Str(row, "host");
            }
        }
        if (hostById.Count == 0) return [];

        var items = await CallAsync("item.get", new
        {
            output = new[] { "hostid", "key_", "name" },
            hostids = hostById.Keys.ToArray(),
            search = new Dictionary<string, string> { ["key_"] = keyPrefix },
            startSearch = true,
        }, ct);
        return ParsePortItems(items, hostById);
    }

    // ── ตรวจ input ──────────────────────────────────────────────────────────

    /// <summary>groupid ต้องเป็นตัวเลขล้วน</summary>
    public static bool IsValidGroupId(string? value) => value is not null && GroupIdPattern.IsMatch(value);

    /// <summary>ส่วนต้นของ item key — ตัวอักษรที่ใช้ใน key ของ Zabbix เท่านั้น ยาวไม่เกิน 100</summary>
    public static bool IsValidKeyPrefix(string? value) => value is not null && KeyPrefixPattern.IsMatch(value);

    /// <summary>
    /// ตัดช่องว่าง เอาค่าว่างและซ้ำออก · คืน null ถ้ามีชื่อยาวเกินหรือมีตัวควบคุม หรือจำนวนเกิน <see cref="MaxHostsPerRequest"/>
    /// </summary>
    public static List<string>? CleanHostNames(IEnumerable<string?>? hosts)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in hosts ?? [])
        {
            var name = (raw ?? "").Trim();
            if (name == "") continue;
            if (name.Length > MaxHostNameLength || name.Any(char.IsControl)) return null;
            if (seen.Add(name)) list.Add(name);
        }
        return list.Count > MaxHostsPerRequest ? null : list;
    }

    // ── อ่านผลจาก Zabbix (ฟังก์ชันล้วน ทดสอบได้ตรง ๆ) ───────────────────────────

    /// <summary>แปลงผล <c>hostgroup.get</c></summary>
    public static IReadOnlyList<NisZabbixHostGroupDto> ParseHostGroups(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Array) return [];
        return result.EnumerateArray()
            .Select(row => new NisZabbixHostGroupDto(Str(row, "groupid"), Str(row, "name")))
            .Where(group => group.GroupId != "")
            .ToList();
    }

    /// <summary>แปลงผล <c>host.get</c> — IP = interface ตัวแรกที่ IP ไม่ว่าง (ให้ interface หลักมาก่อน)</summary>
    public static IReadOnlyList<NisZabbixHostDto> ParseHosts(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Array) return [];
        var hosts = new List<NisZabbixHostDto>();
        foreach (var row in result.EnumerateArray())
        {
            var host = Str(row, "host");
            if (host == "") continue;
            var ip = "";
            if (row.TryGetProperty("interfaces", out var interfaces) && interfaces.ValueKind == JsonValueKind.Array)
            {
                ip = interfaces.EnumerateArray()
                    .OrderByDescending(item => Str(item, "main") == "1")
                    .Select(item => Str(item, "ip"))
                    .FirstOrDefault(value => value != "") ?? "";
            }
            var templates = new List<string>();
            if (row.TryGetProperty("parentTemplates", out var parents) && parents.ValueKind == JsonValueKind.Array)
                templates.AddRange(parents.EnumerateArray().Select(item => Str(item, "name")).Where(name => name != ""));
            var name = Str(row, "name");
            hosts.Add(new NisZabbixHostDto(Str(row, "hostid"), host, name == "" ? host : name, Str(row, "status"), ip, templates));
        }
        return hosts;
    }

    /// <summary>แปลงผล <c>item.get</c> แนบ technical name ของ host · item ของ host ที่ไม่ได้ขอถูกตัดทิ้ง</summary>
    public static IReadOnlyList<NisZabbixPortItemDto> ParsePortItems(JsonElement result, IReadOnlyDictionary<string, string> hostById)
    {
        if (result.ValueKind != JsonValueKind.Array) return [];
        var items = new List<NisZabbixPortItemDto>();
        foreach (var row in result.EnumerateArray())
        {
            var hostId = Str(row, "hostid");
            if (!hostById.TryGetValue(hostId, out var host)) continue;
            items.Add(new NisZabbixPortItemDto(hostId, host, Str(row, "key_"), Str(row, "name")));
        }
        return items;
    }

    /// <summary>แปลงผล <c>item.get</c> ของ <c>vmware.vm.hv.name</c> · ไม่มีชื่อ host หรือค่าว่าง = ตัดทิ้ง · ค่ายาวเกิน 255 ตัด</summary>
    public static IReadOnlyList<NisZabbixVmHypervisorDto> ParseVmHypervisors(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Array) return [];
        var rows = new List<NisZabbixVmHypervisorDto>();
        foreach (var row in result.EnumerateArray())
        {
            var hv = Str(row, "lastvalue").Trim();
            if (hv == "" || !row.TryGetProperty("hosts", out var hosts) || hosts.ValueKind != JsonValueKind.Array) continue;
            var first = hosts.EnumerateArray().FirstOrDefault();
            var host = Str(first, "host");
            if (host == "") continue;
            var name = Str(first, "name");
            rows.Add(new NisZabbixVmHypervisorDto(host, name == "" ? host : name, hv.Length > 255 ? hv[..255] : hv));
        }
        return rows;
    }

    /// <summary>ค่าของ property เป็น string — ตัวเลขแปลงเป็นข้อความ ไม่มี/null = ""</summary>
    private static string Str(JsonElement row, string name)
    {
        if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty(name, out var value)) return "";
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            _ => "",
        };
    }

    // ── JSON-RPC ─────────────────────────────────────────────────────────────

    /// <summary>
    /// เรียก method หนึ่งตัว คืน <c>result</c> · ยังไม่ตั้งค่า = 503 · ติดต่อไม่ได้/ตอบผิดรูปแบบ = 502
    /// · Zabbix ตอบ <c>error</c> = 502 พร้อมข้อความจาก <c>error.data</c> (เช่น token หมดอายุ)
    /// </summary>
    private async Task<JsonElement> CallAsync(string method, object @params, CancellationToken ct)
    {
        if (!options.Configured)
            throw new NisZabbixException(503, "not_configured", "ยังไม่ได้ตั้งค่าการเชื่อมต่อ Zabbix (NisZabbix:Url, NisZabbix:ApiToken) ติดต่อผู้ดูแลระบบ");

        var body = JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params, id = 1 });
        using var request = new HttpRequestMessage(HttpMethod.Post, options.ApiUrl)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json-rpc"),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json-rpc");
        if (method != "apiinfo.version") request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiToken);

        string text;
        int status;
        try
        {
            var client = httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
            using var response = await client.SendAsync(request, ct);
            status = (int)response.StatusCode;
            text = await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Zabbix {Method}: cannot reach server ({Error})", method, ex.GetType().Name);
            throw new NisZabbixException(502, "zabbix_unreachable", "ติดต่อ Zabbix ไม่ได้ ลองใหม่อีกครั้ง หรือแจ้งผู้ดูแลระบบ");
        }

        return ReadResult(method, status, text);
    }

    /// <summary>อ่านคำตอบ JSON-RPC — แยกออกมาเพื่อทดสอบได้โดยไม่ต้องมี server</summary>
    public JsonElement ReadResult(string method, int status, string text)
    {
        if (status is < 200 or >= 300)
        {
            logger.LogWarning("Zabbix {Method}: HTTP {Status}", method, status);
            throw new NisZabbixException(502, "zabbix_http", $"Zabbix ตอบ HTTP {status}");
        }
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                var detail = Str(error, "data");
                if (detail == "") detail = Str(error, "message");
                logger.LogWarning("Zabbix {Method}: API error {Detail}", method, detail);
                throw new NisZabbixException(502, "zabbix_error", "Zabbix ปฏิเสธคำขอ: " + (detail == "" ? "ไม่ทราบสาเหตุ" : detail));
            }
            if (!root.TryGetProperty("result", out var result))
                throw new NisZabbixException(502, "zabbix_bad_response", "Zabbix ตอบกลับในรูปแบบที่อ่านไม่ได้");
            return result.Clone();
        }
        catch (JsonException)
        {
            throw new NisZabbixException(502, "zabbix_bad_response", "Zabbix ตอบกลับในรูปแบบที่อ่านไม่ได้");
        }
    }
}
