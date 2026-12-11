using System.Text.RegularExpressions;
using goalongapi.Data;
using goalongapi.Dtos.Nis;
using goalongapi.Helpers;
using goalongapi.Models.Nis;
using Microsoft.EntityFrameworkCore;

namespace goalongapi.Services;

/// <summary>
/// ทะเบียนอุปกรณ์พร้อมช่องเครือข่าย / Backup (api/nis/equipment-inventory)
/// อ่านรายการ และนำเข้าไฟล์รูปแบบ NIS-AutoBackup แบบ upsert ด้วยชื่ออุปกรณ์ต่อลูกค้า
///
/// กฎที่บังคับที่นี่ (หน้าจอแค่แสดงผล):
/// <list type="bullet">
/// <item>ผิดแม้แถวเดียว = ไม่บันทึกทั้งไฟล์</item>
/// <item>ชื่ออุปกรณ์ตรงกับของเดิม 1 แถว = อัปเดต · ไม่มี = เพิ่ม · ตรงกับของเดิมมากกว่า 1 แถว = ผิดพลาด</item>
/// <item>เซลล์ว่างในไฟล์ไม่ล้างค่าเดิมของแถวที่อัปเดต</item>
/// </list>
/// ไม่มี interface — register ใน Program.cs
/// </summary>
public partial class NisEquipmentInventoryService(DatabaseContext db, NisCrmNotifyService crmNotify)
{
    [GeneratedRegex(@"^[A-Za-z0-9_.\-]{1,50}$")]
    private static partial Regex CustomerCodeRegex();

    /// <summary>ตรวจรูปแบบรหัสลูกค้าที่รับจาก client</summary>
    /// <param name="customerCode">รหัสลูกค้า</param>
    /// <returns>true เมื่อใช้ได้</returns>
    public static bool IsValidCustomerCode(string? customerCode) =>
        !string.IsNullOrWhiteSpace(customerCode) && CustomerCodeRegex().IsMatch(customerCode);

    /// <summary>รายการอุปกรณ์ของลูกค้าพร้อมช่องเครือข่าย เรียงตามตู้ → U → ชื่อ</summary>
    /// <param name="cmpId">บริษัทของผู้ใช้ (จาก token)</param>
    /// <param name="customerCode">รหัสลูกค้า</param>
    /// <param name="ct">cancellation token</param>
    /// <returns>รายการอุปกรณ์</returns>
    public async Task<List<NisEquipmentInventoryDto>> ListAsync(string cmpId, string customerCode, CancellationToken ct)
    {
        var rows = await db.NisEquipments.AsNoTracking()
            .Where(e => e.CmpId == cmpId && e.CustomerCode == customerCode)
            .OrderBy(e => e.RackName).ThenBy(e => e.UPosition).ThenBy(e => e.DeviceName)
            .ToListAsync(ct);
        return rows.Select(Map).ToList();
    }

    /// <summary>
    /// นำแถวที่ parser ตรวจแล้วเข้าทะเบียน — เทียบกับของเดิมด้วยชื่ออุปกรณ์ (ไม่แยกตัวพิมพ์) ในลูกค้าเดียวกัน
    /// </summary>
    /// <param name="cmpId">บริษัทของผู้ใช้ (จาก token)</param>
    /// <param name="customerCode">รหัสลูกค้า</param>
    /// <param name="username">ผู้ทำรายการ</param>
    /// <param name="parsed">ผลจาก <see cref="NisEquipmentInventoryParser"/></param>
    /// <param name="validateOnly">true = ตรวจและนับอย่างเดียว ไม่บันทึก</param>
    /// <param name="ct">cancellation token</param>
    /// <returns>สรุปผล + รายการปัญหา</returns>
    public async Task<NisEquipmentInventoryImportResultDto> ImportAsync(
        string cmpId, string customerCode, string username,
        NisEquipmentInventoryParseResult parsed, bool validateOnly, CancellationToken ct)
    {
        var result = new NisEquipmentInventoryImportResultDto
        {
            Recognized = parsed.Recognized,
            ValidateOnly = validateOnly,
            Total = parsed.Rows.Count,
            Errors = parsed.Errors.Select(ToDto).ToList(),
        };
        if (!parsed.Recognized) return result;

        var existing = await db.NisEquipments
            .Where(e => e.CmpId == cmpId && e.CustomerCode == customerCode)
            .ToListAsync(ct);
        var byName = existing
            .Where(e => !string.IsNullOrWhiteSpace(e.DeviceName))
            .GroupBy(e => e.DeviceName.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var updates = new List<(NisEquipment target, NisEquipmentInventoryRow row)>();
        var creates = new List<NisEquipmentInventoryRow>();
        foreach (var row in parsed.Rows)
        {
            if (!byName.TryGetValue(row.DeviceName, out var matches)) creates.Add(row);
            else if (matches.Count == 1) updates.Add((matches[0], row));
            else
                result.Errors.Add(new NisEquipmentInventoryImportIssueDto
                {
                    Row = row.Row,
                    Column = "device_name",
                    Message = $"ชื่ออุปกรณ์นี้มีในทะเบียนอยู่แล้ว {matches.Count} แถว แก้ทะเบียนให้เหลือแถวเดียวก่อนนำเข้า",
                });
        }

        result.ToCreate = creates.Count;
        result.ToUpdate = updates.Count;
        result.Errors = result.Errors.OrderBy(e => e.Row).ToList();
        if (validateOnly || result.Errors.Count > 0) return result;

        var now = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).DateTime;
        foreach (var (target, row) in updates)
        {
            Apply(target, row);
            target.UpdatedBy = username;
            target.UpdatedDate = now;
        }

        foreach (var row in creates)
        {
            var entity = new NisEquipment
            {
                Id = Guid.NewGuid(),
                CmpId = cmpId,
                CustomerCode = customerCode,
                CreatedBy = username,
                CreatedDate = now,
                UpdatedBy = username,
                UpdatedDate = now,
            };
            Apply(entity, row);
            db.NisEquipments.Add(entity);
        }

        // SaveChanges ครั้งเดียว = transaction เดียว (สำเร็จทั้งหมดหรือไม่บันทึกเลย)
        await db.SaveChangesAsync(ct);
        result.Saved = true;

        await crmNotify.BroadcastEquipmentChangedAsync(cmpId, customerCode);
        return result;
    }

    /// <summary>เขียนค่าจากแถวของไฟล์ลง entity — เซลล์ว่าง (null) ไม่ทับค่าเดิม</summary>
    private static void Apply(NisEquipment e, NisEquipmentInventoryRow row)
    {
        e.DeviceName = row.DeviceName;
        e.MgmtIp = row.MgmtIp;
        e.Platform = row.Platform;
        e.Protocol = row.Protocol;
        e.CredId = row.CredId;

        if (row.Vendor != null) e.Brand = row.Vendor;
        if (row.Model != null) e.Model = row.Model;
        if (row.SerialNumber != null) e.SerialNo = row.SerialNumber;
        if (row.Rack != null) e.RackName = row.Rack;
        if (row.Location != null) e.RackLocation = row.Location;
        if (row.Note != null) e.Note = row.Note;
        if (row.UPosition != null)
        {
            e.UPosition = row.UPosition;
            e.UPositionEnd = row.UPositionEnd;
        }

        if (row.SiteCode != null) e.SiteCode = row.SiteCode;
        if (row.Hostname != null) e.Hostname = row.Hostname;
        if (row.Role != null) e.Role = row.Role;
        if (row.RackSize != null) e.RackSize = row.RackSize;
        if (row.Port != null) e.Port = row.Port;
        if (row.ExtraCommands != null) e.ExtraCommands = row.ExtraCommands;
        if (row.Enabled != null) e.BackupEnabled = row.Enabled;
    }

    private static NisEquipmentInventoryImportIssueDto ToDto(NisEquipmentInventoryIssue issue) => new()
    {
        Row = issue.Row,
        Column = issue.Column,
        Message = issue.Message,
    };

    private static NisEquipmentInventoryDto Map(NisEquipment e) => new()
    {
        Id = e.Id.ToString(),
        RackName = e.RackName,
        RackLocation = e.RackLocation,
        UPosition = e.UPosition,
        DeviceName = e.DeviceName,
        SerialNo = e.SerialNo,
        Model = e.Model,
        Brand = e.Brand,
        Note = e.Note,
        SiteCode = e.SiteCode,
        Hostname = e.Hostname,
        Role = e.Role,
        RackSize = e.RackSize,
        UPositionEnd = e.UPositionEnd,
        MgmtIp = e.MgmtIp,
        Platform = e.Platform,
        Protocol = e.Protocol,
        Port = e.Port,
        CredId = e.CredId,
        ExtraCommands = e.ExtraCommands,
        BackupEnabled = e.BackupEnabled,
    };
}
