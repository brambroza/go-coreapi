using ClosedXML.Excel;
using goalongapi.Helpers;
using Xunit;

namespace goalongapi.Tests;

/// <summary>ตัวอ่านไฟล์รายการอุปกรณ์รูปแบบ NIS-AutoBackup — ไม่แตะฐานข้อมูล</summary>
public class NisEquipmentInventoryParserTests
{
    private static readonly string[] ThaiHeader =
    [
        "รหัส site", "ชื่ออุปกรณ์ *", "Hostname", "ยี่ห้อ", "รุ่น", "ประเภท", "สถานที่ติดตั้ง", "ตู้ Rack", "ขนาดตู้ (U)",
        "U ที่ติดตั้ง", "Serial Number", "IP Management *", "Platform *", "วิธีเข้า *", "Port", "ชุดรหัสผ่าน *",
        "คำสั่งเพิ่มเฉพาะเครื่อง", "รวมในการ backup", "หมายเหตุ",
    ];

    private static readonly string[] Keys =
    [
        "site_code", "device_name", "hostname", "vendor", "model", "role", "location", "rack", "rack_size",
        "rack_u", "serial_number", "mgmt_ip", "platform", "protocol", "port", "cred_id",
        "extra_commands", "enabled", "note",
    ];

    /// <summary>แถวข้อมูลที่ถูกต้อง — แก้ทีละช่องด้วย <paramref name="overrides"/> (key = ชื่อคอลัมน์อังกฤษ)</summary>
    private static string[] Row(params (string key, string value)[] overrides)
    {
        var values = new Dictionary<string, string>
        {
            ["site_code"] = "TEST-SITE", ["device_name"] = "CORE-SW-01", ["hostname"] = "", ["vendor"] = "Cisco",
            ["model"] = "Catalyst 9200-24T", ["role"] = "Core", ["location"] = "อาคาร A ชั้น 1", ["rack"] = "Rack 1",
            ["rack_size"] = "42", ["rack_u"] = "38", ["serial_number"] = "TEST-0001", ["mgmt_ip"] = "192.0.2.10",
            ["platform"] = "cisco_ios", ["protocol"] = "ssh", ["port"] = "22", ["cred_id"] = "cisco-default",
            ["extra_commands"] = "show spanning-tree summary;show etherchannel summary", ["enabled"] = "yes", ["note"] = "",
        };
        foreach (var (key, value) in overrides) values[key] = value;
        return Keys.Select(k => values[k]).ToArray();
    }

    /// <summary>สร้าง workbook แบบแม่แบบ: sheet วิธีกรอก + sheet รายการอุปกรณ์ (หัว 2 แถว)</summary>
    private static XLWorkbook Template(params string[][] dataRows)
    {
        var wb = new XLWorkbook();
        wb.AddWorksheet("วิธีกรอก").Cell(1, 1).Value = "NIS-AutoBackup — วิธีกรอกรายการอุปกรณ์";
        var ws = wb.AddWorksheet(NisEquipmentInventoryParser.DataSheetName);
        for (var c = 0; c < Keys.Length; c++)
        {
            ws.Cell(1, c + 1).Value = ThaiHeader[c];
            ws.Cell(2, c + 1).Value = Keys[c];
        }

        for (var r = 0; r < dataRows.Length; r++)
            for (var c = 0; c < dataRows[r].Length; c++)
                if (dataRows[r][c].Length > 0) ws.Cell(r + 3, c + 1).Value = dataRows[r][c];
        return wb;
    }

    [Fact]
    public void Reads_template_with_two_header_rows_from_second_sheet()
    {
        using var wb = Template(Row(), Row(("device_name", "NVR-01"), ("platform", "hikvision_nvr"), ("protocol", "https"),
            ("port", ""), ("rack_u", "3-4"), ("extra_commands", ""), ("enabled", "")));

        var result = NisEquipmentInventoryParser.Parse(wb);

        Assert.True(result.Recognized);
        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Rows.Count);

        var first = result.Rows[0];
        Assert.Equal(3, first.Row);
        Assert.Equal("CORE-SW-01", first.DeviceName);
        Assert.Equal("192.0.2.10", first.MgmtIp);
        Assert.Equal(22, first.Port);
        Assert.Equal(42, first.RackSize);
        Assert.Equal(38, first.UPosition);
        Assert.Null(first.UPositionEnd);
        Assert.True(first.Enabled);
        Assert.Null(first.Hostname);

        var second = result.Rows[1];
        Assert.Equal(3, second.UPosition);
        Assert.Equal(4, second.UPositionEnd);
        Assert.Null(second.Port);
        Assert.Null(second.Enabled);
        Assert.Null(second.ExtraCommands);
    }

    [Fact]
    public void Old_equipment_master_file_is_not_recognized()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Sheet1");
        string[] header = ["Rack", "Device", "SN", "Model", "Brand", "Note"];
        for (var c = 0; c < header.Length; c++) ws.Cell(1, c + 1).Value = header[c];
        ws.Cell(2, 1).Value = "Rack 1";
        ws.Cell(2, 2).Value = "Switch";

        Assert.False(NisEquipmentInventoryParser.Parse(wb).Recognized);
    }

    [Fact]
    public void Duplicate_device_name_is_rejected_case_insensitively()
    {
        using var wb = Template(Row(("device_name", "HPE")), Row(("device_name", "hpe"), ("mgmt_ip", "192.0.2.11")));

        var result = NisEquipmentInventoryParser.Parse(wb);

        var error = Assert.Single(result.Errors);
        Assert.Equal(4, error.Row);
        Assert.Equal("device_name", error.Column);
        Assert.Single(result.Rows);
    }

    [Fact]
    public void Credentials_in_extra_commands_are_rejected_without_echoing_the_value()
    {
        const string secret = "admin > S3cret-Value";
        using var wb = Template(Row(("extra_commands", secret)));

        var result = NisEquipmentInventoryParser.Parse(wb);

        var error = Assert.Single(result.Errors);
        Assert.Equal("extra_commands", error.Column);
        Assert.DoesNotContain("S3cret-Value", error.Message);
        Assert.DoesNotContain("admin", error.Message);
        Assert.Empty(result.Rows);
    }

    [Theory]
    [InlineData("extra_commands", "show version;configure terminal")]
    [InlineData("cred_id", "password=abc123")]
    [InlineData("cred_id", "")]
    [InlineData("device_name", "")]
    [InlineData("mgmt_ip", "")]
    [InlineData("mgmt_ip", "10.0.0.1 or 10.0.0.2")]
    [InlineData("platform", "juniper_junos")]
    [InlineData("protocol", "ftp")]
    [InlineData("protocol", "https")] // cisco_ios ใช้ได้แค่ ssh / telnet
    [InlineData("port", "70000")]
    [InlineData("port", "abc")]
    [InlineData("rack_size", "61")]
    [InlineData("rack_u", "top")]
    [InlineData("rack_u", "43")] // เกินขนาดตู้ 42U
    [InlineData("enabled", "maybe")]
    public void Invalid_cell_produces_one_error_on_that_column(string column, string value)
    {
        using var wb = Template(Row((column, value)));

        var result = NisEquipmentInventoryParser.Parse(wb);

        var error = Assert.Single(result.Errors);
        Assert.Equal(3, error.Row);
        Assert.Equal(column, error.Column);
        Assert.Empty(result.Rows);
    }

    [Fact]
    public void Missing_required_header_column_is_a_file_level_error()
    {
        using var wb = Template(Row());
        wb.Worksheet(NisEquipmentInventoryParser.DataSheetName).Column(16).Delete(); // cred_id

        var result = NisEquipmentInventoryParser.Parse(wb);

        Assert.True(result.Recognized);
        var error = Assert.Single(result.Errors);
        Assert.Equal(0, error.Row);
        Assert.Equal("cred_id", error.Column);
    }

    [Fact]
    public void Template_without_data_rows_reports_no_data()
    {
        using var wb = Template();

        var result = NisEquipmentInventoryParser.Parse(wb);

        Assert.True(result.Recognized);
        Assert.Single(result.Errors);
        Assert.Empty(result.Rows);
    }

    [Fact]
    public void Platform_is_normalized_and_numeric_cells_are_read()
    {
        using var wb = Template(Row(("platform", "Cisco_IOS"), ("protocol", "SSH")));
        var ws = wb.Worksheet(NisEquipmentInventoryParser.DataSheetName);
        ws.Cell(3, 9).Value = 42; // rack_size เป็นเซลล์ตัวเลข
        ws.Cell(3, 15).Value = 22; // port เป็นเซลล์ตัวเลข

        var result = NisEquipmentInventoryParser.Parse(wb);

        Assert.Empty(result.Errors);
        var row = Assert.Single(result.Rows);
        Assert.Equal("cisco_ios", row.Platform);
        Assert.Equal("ssh", row.Protocol);
        Assert.Equal(42, row.RackSize);
        Assert.Equal(22, row.Port);
    }

    [Fact]
    public void Example_file_in_docs_parses_ten_devices()
    {
        var path = FindRepoFile(Path.Combine("docs", "inventory-example.xlsx"));
        if (path == null) return; // ไฟล์ตัวอย่างไม่ได้อยู่ใน checkout นี้

        using var stream = File.OpenRead(path);
        var result = NisEquipmentInventoryParser.Parse(stream);

        Assert.True(result.Recognized);
        Assert.Empty(result.Errors);
        Assert.Equal(10, result.Rows.Count);
        Assert.Equal("FW-01", result.Rows[0].DeviceName);
        Assert.Equal(3, result.Rows[7].UPosition);
        Assert.Equal(4, result.Rows[7].UPositionEnd);
        Assert.False(result.Rows[9].Enabled);
    }

    /// <summary>ไล่ขึ้นจากโฟลเดอร์ของเทสต์จนเจอ goalongapi.csproj แล้วต่อ path ที่ขอ</summary>
    private static string? FindRepoFile(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "goalongapi.csproj"))) continue;
            var path = Path.Combine(dir.FullName, relative);
            return File.Exists(path) ? path : null;
        }

        return null;
    }
}
