using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using goalongapi.Models.Nis;

namespace goalongapi.Helpers;

/// <summary>ปัญหาหนึ่งจุดในไฟล์นำเข้า — <see cref="Row"/> = เลขแถวใน Excel (0 = ปัญหาระดับไฟล์)</summary>
public sealed record NisEquipmentInventoryIssue(int Row, string Column, string Message);

/// <summary>หนึ่งแถวของ sheet "รายการอุปกรณ์" ที่ผ่านการตรวจรูปแบบแล้ว — null = เซลล์ว่าง</summary>
public sealed class NisEquipmentInventoryRow
{
    /// <summary>เลขแถวใน Excel (นับจาก 1) ใช้อ้างในข้อความผิดพลาด</summary>
    public int Row { get; init; }
    public string? SiteCode { get; init; }
    public string DeviceName { get; init; } = string.Empty;
    public string? Hostname { get; init; }
    public string? Vendor { get; init; }
    public string? Model { get; init; }
    public string? Role { get; init; }
    public string? Location { get; init; }
    public string? Rack { get; init; }
    public int? RackSize { get; init; }
    public int? UPosition { get; init; }
    public int? UPositionEnd { get; init; }
    public string? SerialNumber { get; init; }
    public string MgmtIp { get; init; } = string.Empty;
    public string Platform { get; init; } = string.Empty;
    public string Protocol { get; init; } = string.Empty;
    public int? Port { get; init; }
    public string CredId { get; init; } = string.Empty;
    public string? ExtraCommands { get; init; }
    public bool? Enabled { get; init; }
    public string? Note { get; init; }
}

/// <summary>ผลการอ่านไฟล์ — <see cref="Recognized"/> = false แปลว่าไม่ใช่ไฟล์รูปแบบ NIS-AutoBackup (ให้ผู้เรียกใช้ทาง import เดิม)</summary>
public sealed class NisEquipmentInventoryParseResult
{
    public bool Recognized { get; init; }
    public List<NisEquipmentInventoryRow> Rows { get; init; } = [];
    public List<NisEquipmentInventoryIssue> Errors { get; init; } = [];
}

/// <summary>
/// อ่านและตรวจไฟล์รายการอุปกรณ์รูปแบบ NIS-AutoBackup (docs/inventory-example.xlsx)
/// sheet "รายการอุปกรณ์" · หัว 2 แถว (ชื่อไทย + key อังกฤษ) · ข้อมูลเริ่มแถว 3
///
/// ไม่แตะฐานข้อมูล — กฎที่ต้องเทียบกับทะเบียนเดิม (ชื่อซ้ำกับของที่มีอยู่) อยู่ที่ NisEquipmentInventoryService
/// ข้อความผิดพลาด **ไม่มีค่าของเซลล์** ในช่อง cred_id / extra_commands เพราะผู้ใช้อาจใส่รหัสผ่านมาผิดช่อง
/// </summary>
public static partial class NisEquipmentInventoryParser
{
    /// <summary>ชื่อ sheet ข้อมูลของแม่แบบ</summary>
    public const string DataSheetName = "รายการอุปกรณ์";

    /// <summary>จำนวนแถวข้อมูลสูงสุดต่อไฟล์</summary>
    public const int MaxRows = 2000;

    private const int HeaderScanRows = 10;
    private const int MaxExtraCommands = 20;
    private const int MaxExtraCommandLength = 200;

    /// <summary>คอลัมน์ที่หัวตารางต้องมี (ตามแม่แบบ: ช่องหัวสีส้ม)</summary>
    private static readonly string[] RequiredColumns = ["device_name", "mgmt_ip", "platform", "protocol", "cred_id"];

    /// <summary>ชื่อหัวคอลัมน์ (ตัวพิมพ์เล็ก ตัด * ท้าย) → key ของคอลัมน์</summary>
    private static readonly Dictionary<string, string> HeaderAliases = new(StringComparer.Ordinal)
    {
        ["site_code"] = "site_code", ["รหัส site"] = "site_code", ["รหัสลูกค้า"] = "site_code",
        ["device_name"] = "device_name", ["ชื่ออุปกรณ์"] = "device_name",
        ["hostname"] = "hostname",
        ["vendor"] = "vendor", ["ยี่ห้อ"] = "vendor",
        ["model"] = "model", ["รุ่น"] = "model",
        ["role"] = "role", ["ประเภท"] = "role",
        ["location"] = "location", ["สถานที่ติดตั้ง"] = "location",
        ["rack"] = "rack", ["ตู้ rack"] = "rack",
        ["rack_size"] = "rack_size", ["ขนาดตู้ (u)"] = "rack_size",
        ["rack_u"] = "rack_u", ["u ที่ติดตั้ง"] = "rack_u",
        ["serial_number"] = "serial_number", ["serial number"] = "serial_number",
        ["mgmt_ip"] = "mgmt_ip", ["ip management"] = "mgmt_ip",
        ["platform"] = "platform",
        ["protocol"] = "protocol", ["วิธีเข้า"] = "protocol",
        ["port"] = "port",
        ["cred_id"] = "cred_id", ["ชุดรหัสผ่าน"] = "cred_id",
        ["extra_commands"] = "extra_commands", ["คำสั่งเพิ่มเฉพาะเครื่อง"] = "extra_commands",
        ["enabled"] = "enabled", ["รวมในการ backup"] = "enabled",
        ["note"] = "note", ["หมายเหตุ"] = "note",
    };

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.\-:_]*$")]
    private static partial Regex HostRegex();

    [GeneratedRegex(@"^(show|display|get)(\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ReadOnlyCommandRegex();

    [GeneratedRegex(@"^(pass|pwd|password|secret)\s*[:=]", RegexOptions.IgnoreCase)]
    private static partial Regex LooksLikeSecretRegex();

    [GeneratedRegex(@"^[Uu]?\s*(\d{1,3})(?:\s*-\s*[Uu]?\s*(\d{1,3}))?$")]
    private static partial Regex RackURegex();

    /// <summary>อ่านไฟล์ .xlsx จาก stream แล้วตรวจทุกแถว</summary>
    /// <param name="stream">เนื้อไฟล์ Excel</param>
    /// <returns>แถวที่อ่านได้ + รายการปัญหา · ไม่ใช่รูปแบบนี้คืน Recognized = false</returns>
    public static NisEquipmentInventoryParseResult Parse(Stream stream)
    {
        using var workbook = new XLWorkbook(stream);
        return Parse(workbook);
    }

    /// <summary>ตรวจ workbook ที่เปิดแล้ว (แยกไว้ให้เทสต์สร้าง workbook ในหน่วยความจำได้)</summary>
    /// <param name="workbook">workbook ที่เปิดแล้ว</param>
    /// <returns>ผลการอ่าน</returns>
    public static NisEquipmentInventoryParseResult Parse(XLWorkbook workbook)
    {
        // sheet ชื่อ "รายการอุปกรณ์" ก่อน · ไม่มีจึงไล่ทุก sheet หาแถวหัวที่เข้ารูปแบบ
        var named = workbook.Worksheets.FirstOrDefault(w =>
            string.Equals(w.Name.Trim(), DataSheetName, StringComparison.OrdinalIgnoreCase));
        var candidates = named != null ? new[] { named } : workbook.Worksheets.ToArray();

        foreach (var ws in candidates)
        {
            var header = FindHeader(ws);
            if (header == null) continue;
            return ParseSheet(ws, header.Value.row, header.Value.columns);
        }

        return new NisEquipmentInventoryParseResult { Recognized = false };
    }

    /// <summary>ตัดช่องว่าง + * ท้ายชื่อ ("ชื่ออุปกรณ์ *") แล้วทำเป็นตัวพิมพ์เล็ก</summary>
    private static string NormalizeHeader(string raw) =>
        raw.Trim().TrimEnd('*').Trim().ToLowerInvariant();

    /// <summary>
    /// หาแถวหัวใน 10 แถวแรกที่มีข้อมูล — ถือว่าเป็นรูปแบบนี้เมื่อมีทั้ง device_name, mgmt_ip และ platform
    /// (ไฟล์ import แบบเดิมของ Equipment Master ไม่มี mgmt_ip / platform จึงไม่ถูกจับผิดรูปแบบ)
    /// </summary>
    private static (int row, Dictionary<string, int> columns)? FindHeader(IXLWorksheet ws)
    {
        var first = ws.FirstRowUsed()?.RowNumber();
        var last = ws.LastRowUsed()?.RowNumber();
        if (first == null || last == null) return null;

        for (var r = first.Value; r <= Math.Min(last.Value, first.Value + HeaderScanRows - 1); r++)
        {
            var columns = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var cell in ws.Row(r).CellsUsed())
            {
                if (HeaderAliases.TryGetValue(NormalizeHeader(cell.GetString()), out var key))
                    columns.TryAdd(key, cell.Address.ColumnNumber);
            }

            if (columns.ContainsKey("device_name") && columns.ContainsKey("mgmt_ip") && columns.ContainsKey("platform"))
                return (r, columns);
        }

        return null;
    }

    private static NisEquipmentInventoryParseResult ParseSheet(IXLWorksheet ws, int headerRow, Dictionary<string, int> columns)
    {
        var rows = new List<NisEquipmentInventoryRow>();
        var errors = new List<NisEquipmentInventoryIssue>();

        foreach (var missing in RequiredColumns.Where(c => !columns.ContainsKey(c)))
            errors.Add(new NisEquipmentInventoryIssue(0, missing, $"ไม่พบคอลัมน์ {missing} ในแถวหัวตาราง"));
        if (errors.Count > 0)
            return new NisEquipmentInventoryParseResult { Recognized = true, Errors = errors };

        string Cell(IXLRow row, string key) =>
            columns.TryGetValue(key, out var col) ? row.Cell(col).GetString().Trim() : string.Empty;

        var seenNames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var lastRow = ws.LastRowUsed()?.RowNumber() ?? headerRow;

        for (var r = headerRow + 1; r <= lastRow; r++)
        {
            var row = ws.Row(r);
            var values = columns.Keys.ToDictionary(k => k, k => Cell(row, k));
            if (values.Values.All(string.IsNullOrEmpty)) continue; // แถวว่าง

            // แถว key อังกฤษ (แถวที่ 2 ของแม่แบบ) — เป็นหัวอีกแถว ไม่ใช่ข้อมูล
            if (HeaderAliases.TryGetValue(NormalizeHeader(values["device_name"]), out var k1) && k1 == "device_name")
                continue;

            if (rows.Count >= MaxRows)
            {
                errors.Add(new NisEquipmentInventoryIssue(0, "", $"ไฟล์มีอุปกรณ์เกิน {MaxRows} แถว แบ่งไฟล์แล้วนำเข้าทีละส่วน"));
                break;
            }

            var before = errors.Count;
            void Fail(string column, string message) => errors.Add(new NisEquipmentInventoryIssue(r, column, message));

            string? Text(string key, int maxLength)
            {
                var v = values.GetValueOrDefault(key, string.Empty);
                if (v.Length == 0) return null;
                if (v.Length > maxLength) Fail(key, $"ยาวเกิน {maxLength} ตัวอักษร");
                return v;
            }

            // ── ช่องบังคับ ──
            var deviceName = Text("device_name", 200);
            if (deviceName == null) Fail("device_name", "ต้องกรอกชื่ออุปกรณ์");
            else if (!seenNames.TryAdd(deviceName, r))
                Fail("device_name", $"ชื่ออุปกรณ์ซ้ำกับแถว {seenNames[deviceName]} — ชื่อห้ามซ้ำในลูกค้าเดียวกัน");

            var mgmtIp = Text("mgmt_ip", 255);
            if (mgmtIp == null) Fail("mgmt_ip", "ต้องกรอก IP Management");
            else if (!HostRegex().IsMatch(mgmtIp)) Fail("mgmt_ip", "รูปแบบ IP / hostname ไม่ถูกต้อง");

            var platformRaw = values["platform"];
            string? platform = null;
            if (platformRaw.Length == 0) Fail("platform", "ต้องเลือก Platform");
            else
            {
                platform = NisEquipmentInventoryCatalog.Platforms.Keys
                    .FirstOrDefault(p => string.Equals(p, platformRaw, StringComparison.OrdinalIgnoreCase));
                if (platform == null) Fail("platform", "ไม่รู้จัก Platform นี้ เลือกจากรายการใน sheet วิธีกรอก");
            }

            var protocolRaw = values["protocol"].ToLowerInvariant();
            string? protocol = null;
            if (protocolRaw.Length == 0) Fail("protocol", "ต้องเลือกวิธีเข้า (ssh / telnet / https / http)");
            else if (!NisEquipmentInventoryCatalog.Protocols.Contains(protocolRaw))
                Fail("protocol", "วิธีเข้าต้องเป็น ssh, telnet, https หรือ http");
            else
            {
                protocol = protocolRaw;
                if (platform != null && !NisEquipmentInventoryCatalog.Platforms[platform].Contains(protocol))
                    Fail("protocol", $"Platform {platform} ใช้ได้เฉพาะ {string.Join(", ", NisEquipmentInventoryCatalog.Platforms[platform])}");
            }

            // cred_id — ชื่อชุดรหัสเท่านั้น · ข้อความผิดพลาดไม่มีค่าของเซลล์
            var credId = values["cred_id"];
            if (credId.Length == 0) Fail("cred_id", "ต้องกรอกชื่อชุดรหัสผ่าน");
            else if (credId.Length > 100) Fail("cred_id", "ยาวเกิน 100 ตัวอักษร");
            else if (LooksLikeSecretRegex().IsMatch(credId))
                Fail("cred_id", "ใส่ได้เฉพาะชื่อชุดรหัสผ่าน ห้ามใส่รหัสผ่านจริง");

            // ── ช่องไม่บังคับ ──
            int? port = null;
            var portRaw = values.GetValueOrDefault("port", string.Empty);
            if (portRaw.Length > 0)
            {
                if (TryInt(portRaw, out var p) && p is >= 1 and <= 65535) port = p;
                else Fail("port", "Port ต้องเป็นตัวเลข 1-65535");
            }

            int? rackSize = null;
            var rackSizeRaw = values.GetValueOrDefault("rack_size", string.Empty);
            if (rackSizeRaw.Length > 0)
            {
                if (TryInt(rackSizeRaw, out var s) && s >= 1 && s <= NisEquipmentInventoryCatalog.MaxRackSize) rackSize = s;
                else Fail("rack_size", $"ขนาดตู้ต้องเป็นตัวเลข 1-{NisEquipmentInventoryCatalog.MaxRackSize}");
            }

            int? uStart = null, uEnd = null;
            var rackURaw = values.GetValueOrDefault("rack_u", string.Empty);
            if (rackURaw.Length > 0)
            {
                var m = RackURegex().Match(rackURaw);
                if (!m.Success) Fail("rack_u", "U ที่ติดตั้งต้องเป็นตัวเลข หรือช่วง เช่น 5-6");
                else
                {
                    var a = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    var b = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : a;
                    if (a < 1 || b < 1) Fail("rack_u", "U ที่ติดตั้งต้องเริ่มจาก 1");
                    else
                    {
                        uStart = Math.Min(a, b);
                        var top = Math.Max(a, b);
                        uEnd = top > uStart ? top : null;
                        if (rackSize != null && top > rackSize) Fail("rack_u", $"U ที่ติดตั้งเกินขนาดตู้ ({rackSize}U)");
                    }
                }
            }

            var extraCommands = ParseExtraCommands(values.GetValueOrDefault("extra_commands", string.Empty), Fail);

            bool? enabled = null;
            var enabledRaw = values.GetValueOrDefault("enabled", string.Empty).ToLowerInvariant();
            if (enabledRaw.Length > 0)
            {
                if (enabledRaw is "yes" or "y" or "true" or "1") enabled = true;
                else if (enabledRaw is "no" or "n" or "false" or "0") enabled = false;
                else Fail("enabled", "รวมในการ backup ต้องเป็น yes หรือ no");
            }

            var siteCode = Text("site_code", 50);
            var hostname = Text("hostname", 200);
            var vendor = Text("vendor", 200);
            var model = Text("model", 200);
            var role = Text("role", 50);
            var location = Text("location", 200);
            var rack = Text("rack", 200);
            var serial = Text("serial_number", 200);
            var note = Text("note", 1000);

            if (errors.Count > before) continue;

            rows.Add(new NisEquipmentInventoryRow
            {
                Row = r,
                SiteCode = siteCode,
                DeviceName = deviceName!,
                Hostname = hostname,
                Vendor = vendor,
                Model = model,
                Role = role,
                Location = location,
                Rack = rack,
                RackSize = rackSize,
                UPosition = uStart,
                UPositionEnd = uEnd,
                SerialNumber = serial,
                MgmtIp = mgmtIp!,
                Platform = platform!,
                Protocol = protocol!,
                Port = port,
                CredId = credId,
                ExtraCommands = extraCommands,
                Enabled = enabled,
                Note = note,
            });
        }

        if (rows.Count == 0 && errors.Count == 0)
            errors.Add(new NisEquipmentInventoryIssue(0, "", "ไม่พบแถวข้อมูลอุปกรณ์ในไฟล์ (ข้อมูลเริ่มที่แถว 3)"));

        return new NisEquipmentInventoryParseResult { Recognized = true, Rows = rows, Errors = errors };
    }

    /// <summary>
    /// ตรวจ extra_commands — คั่นด้วย ; · รับเฉพาะคำสั่งอ่านค่าที่ขึ้นต้นด้วย show / display / get (ตาม sheet วิธีกรอก)
    /// คืนข้อความที่จัดรูปแล้ว (คั่น ;) หรือ null เมื่อว่าง/ไม่ผ่าน · ข้อความผิดพลาดไม่มีเนื้อคำสั่ง
    /// </summary>
    private static string? ParseExtraCommands(string raw, Action<string, string> fail)
    {
        if (raw.Length == 0) return null;

        var commands = raw.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (commands.Length == 0) return null;
        if (commands.Length > MaxExtraCommands)
        {
            fail("extra_commands", $"คำสั่งเพิ่มมีได้ไม่เกิน {MaxExtraCommands} คำสั่ง");
            return null;
        }

        for (var i = 0; i < commands.Length; i++)
        {
            if (commands[i].Length > MaxExtraCommandLength)
            {
                fail("extra_commands", $"คำสั่งที่ {i + 1} ยาวเกิน {MaxExtraCommandLength} ตัวอักษร");
                return null;
            }

            if (!ReadOnlyCommandRegex().IsMatch(commands[i]))
            {
                fail("extra_commands",
                    $"คำสั่งที่ {i + 1} ไม่ใช่คำสั่งอ่านค่า (ต้องขึ้นต้นด้วย show / display / get) — ช่องนี้ห้ามใส่ชื่อผู้ใช้หรือรหัสผ่าน");
                return null;
            }
        }

        return string.Join(";", commands);
    }

    /// <summary>แปลงข้อความเป็นจำนวนเต็ม — รับ "22" และ "22.0" (เซลล์ตัวเลขของ Excel)</summary>
    private static bool TryInt(string raw, out int value)
    {
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return true;
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d == Math.Floor(d)
            && d is >= int.MinValue and <= int.MaxValue)
        {
            value = (int)d;
            return true;
        }

        value = 0;
        return false;
    }
}
