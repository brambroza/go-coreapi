namespace goalongapi.Helpers;

/// <summary>
/// กติกาการเปลี่ยนผู้รับผิดชอบตั๋ว NIS (ไม่แตะ DB) — ใช้โดย PUT tickets/{id}/assign และ PUT tickets/{id}/reject
/// </summary>
public static class NisAssignRules
{
    /// ความยาวสูงสุดของ NisTicket.Assignee (nvarchar(200))
    public const int AssigneeMaxLength = 200;

    /// <summary>
    /// แยก NisTicket.Assignee เป็นรายชื่อช่าง — CRM เก็บหลายคนเป็น string เดียวคั่นด้วย ", "
    /// (กติกาเดียวกับ splitStaff ฝั่ง CRM / RN) · ตัด "-" (ยังไม่มอบหมาย) และชื่อซ้ำออก
    /// </summary>
    /// <param name="assignee">ค่า Assignee ดิบจากตั๋ว</param>
    /// <returns>รายชื่อ FullName ที่ไม่ว่างและไม่ซ้ำ</returns>
    public static List<string> Split(string? assignee) =>
        (assignee ?? string.Empty)
            .Split(',')
            .Select(name => name.Trim())
            .Where(name => name.Length > 0 && name != "-")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>รวมรายชื่อกลับเป็นรูปแบบที่เก็บในตั๋ว · ไม่มีใครเลย = "-"</summary>
    /// <param name="names">รายชื่อ FullName</param>
    public static string Join(IReadOnlyCollection<string> names) => names.Count == 0 ? "-" : string.Join(", ", names);

    /// <summary>
    /// งานกำลังทำอยู่และมีทีมรับผิดชอบแล้ว → เพิ่ม / ถอด / เปลี่ยนคนได้โดยคงสถานะ, % และ check-in/out
    /// ตั๋วที่ยังไม่มีช่าง (เช่น ถูกลากไป In Progress ทั้งที่ยังไม่มอบหมาย) ไม่นับ — คนแรกต้องกดรับงานตามปกติ
    /// </summary>
    /// <param name="status">สถานะตั๋วก่อนเปลี่ยนคน</param>
    /// <param name="currentAssignee">ผู้รับผิดชอบก่อนเปลี่ยนคน</param>
    public static bool KeepsProgress(string? status, string? currentAssignee) =>
        status is "In Progress" or "Pending" or "Waiting Close Approval"
        && Split(currentAssignee).Count > 0;

    /// <summary>คนที่เพิ่มเข้ามาและคนที่ถูกถอดออก (เทียบชื่อแบบไม่สนตัวพิมพ์)</summary>
    /// <param name="before">ค่า Assignee เดิม</param>
    /// <param name="after">ค่า Assignee ใหม่</param>
    public static (List<string> Added, List<string> Removed) Diff(string? before, string? after)
    {
        var oldNames = Split(before);
        var newNames = Split(after);
        return (
            newNames.Except(oldNames, StringComparer.OrdinalIgnoreCase).ToList(),
            oldNames.Except(newNames, StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>
    /// วันเริ่ม/สิ้นสุดหลังมอบหมาย — วันที่ client ไม่ได้ส่งมาคงค่าเดิม (แอปช่างรุ่นเก่าไม่ส่งวัน · ปฏิทินส่งแค่วันสิ้นสุด)
    /// ส่งมาข้างเดียวแล้วช่วงกลับหัว → เลื่อนอีกข้างตามวันที่ส่งมา
    /// </summary>
    /// <param name="sentStart">วันเริ่มที่ client ส่ง (null = ไม่ส่ง)</param>
    /// <param name="sentEnd">วันสิ้นสุดที่ client ส่ง (null = ไม่ส่ง)</param>
    /// <param name="currentStart">วันเริ่มเดิมบนตั๋ว</param>
    /// <param name="currentEnd">วันสิ้นสุดเดิมบนตั๋ว</param>
    public static (DateTime? Start, DateTime? End) ResolveSchedule(
        DateTime? sentStart,
        DateTime? sentEnd,
        DateTime? currentStart,
        DateTime? currentEnd)
    {
        var start = sentStart ?? currentStart;
        var end = sentEnd ?? currentEnd;
        if (start > end)
        {
            if (sentStart == null) start = end;
            else if (sentEnd == null) end = start;
        }
        return (start, end);
    }
}
