namespace goalongapi.Dtos.Nis;

/// <summary>สถานะการเชื่อมต่อ Zabbix กลาง — <see cref="Server"/> เป็นชื่อเครื่องอย่างเดียว ไม่ส่ง URL เต็มหรือ token</summary>
public sealed record NisZabbixStatusDto(bool Configured, string? Version, string? Server);

/// <summary>host group ใน Zabbix (เฉพาะกลุ่มที่มี host)</summary>
public sealed record NisZabbixHostGroupDto(string GroupId, string Name);

/// <summary>
/// host ใน Zabbix · <see cref="Host"/> = technical name (ใช้ผูก element ในไฟล์ import และใน macro) ·
/// <see cref="Name"/> = ชื่อที่แสดง · <see cref="Ip"/> = IP ตัวแรกที่ไม่ว่างของ interface
/// </summary>
public sealed record NisZabbixHostDto(string HostId, string Host, string Name, string Status, string Ip, IReadOnlyList<string> Templates);

/// <summary>item traffic ขาเข้าของ port หนึ่ง — frontend แยก ifIndex / ชื่อ port / alias จาก <see cref="Key"/> และ <see cref="Name"/></summary>
public sealed record NisZabbixPortItemDto(string HostId, string Host, string Key, string Name);

/// <summary>คำขอรายการ port ของ host หลายตัว</summary>
public sealed class NisZabbixPortsRequest
{
    /// <summary>technical name ของ host (ไม่เกิน <c>NisZabbixClient.MaxHostsPerRequest</c> ตัว)</summary>
    public List<string>? Hosts { get; set; }

    /// <summary>ส่วนต้นของ item key ขาเข้าก่อน <c>{i}</c> เช่น <c>net.if.in[ifHCInOctets.</c> · ว่าง = ค่าเริ่มต้น</summary>
    public string? KeyPrefix { get; set; }
}

/// <summary>VM (host จาก template VMware Guest) กับชื่อ hypervisor ที่ Zabbix เก็บไว้ใน item <c>vmware.vm.hv.name</c></summary>
public sealed record NisZabbixVmHypervisorDto(string Host, string Name, string Hypervisor);
