namespace goalongapi.Dtos.Dashboard;

/// <summary>
/// แถวผลลัพธ์จาก stored procedure ของ dashboard — คีย์ = ชื่อคอลัมน์ของ SP ตรงตัว (ไม่แปลง camelCase)
/// เพื่อให้ client ใช้ type เดิมของ endpoint แยก (getTotalSaleOrderWon ฯลฯ) ได้ทันที
/// </summary>
public class DashboardRow : Dictionary<string, object?>
{
}

/// <summary>ชุดตัวเลขขายที่มีทั้งแบบทั้งบริษัทและแบบเฉพาะผู้ใช้ (SP คู่ปกติ / _ByUser)</summary>
public class DashboardSalesScopeDto
{
    /// <summary>ยอดใบสั่งขายที่ปิดได้ (DashboardSale_TotalSaleOrder_Won[_ByUser])</summary>
    public List<DashboardRow> TotalSaleOrderWon { get; set; } = new();

    /// <summary>ยอดใบเสนอราคา (DashboardSale_TotalQuotation[_ByUser])</summary>
    public List<DashboardRow> TotalQuotation { get; set; } = new();

    /// <summary>โอกาสขาย (DashboardSale_Opportunity[_ByUser])</summary>
    public List<DashboardRow> Opportunity { get; set; } = new();

    /// <summary>ยอดขายแยกกลุ่มลูกค้า (DashboardSale_SaleCustGroup[_ByUser])</summary>
    public List<DashboardRow> SaleCustGroup { get; set; } = new();
}

/// <summary>ซีรีส์รายเดือนของประเภทงานหนึ่งในปีหนึ่ง (รูปแบบเดียวกับ getSaleYear)</summary>
public class DashboardSaleYearJobDto
{
    /// <summary>ชื่อประเภทงาน (JobTypeName)</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>ยอดใบเสนอราคา ม.ค.–ธ.ค. (12 ช่อง)</summary>
    public decimal[] Data { get; set; } = Array.Empty<decimal>();
}

/// <summary>ยอดใบเสนอราคารายปี แยกประเภทงาน (รูปแบบเดียวกับ getSaleYear)</summary>
public class DashboardSaleYearDto
{
    /// <summary>ปี ค.ศ. เป็นข้อความ</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>ซีรีส์ต่อประเภทงาน</summary>
    public List<DashboardSaleYearJobDto> Data { get; set; } = new();
}

/// <summary>
/// GET api/dashboard/sales/summary — รวมข้อมูล dashboard ขายทุกชิ้นไว้ในคำขอเดียว
/// </summary>
public class DashboardSalesSummaryDto
{
    /// <summary>ปีที่ขอ</summary>
    public int Year { get; set; }

    /// <summary>วันเริ่มของ top monthly ("-" = ไม่กรอง)</summary>
    public string SDate { get; set; } = "-";

    /// <summary>วันสิ้นสุดของ top monthly ("-" = ไม่กรอง)</summary>
    public string EDate { get; set; } = "-";

    /// <summary>ตัวเลขทั้งบริษัท</summary>
    public DashboardSalesScopeDto All { get; set; } = new();

    /// <summary>ตัวเลขเฉพาะผู้ใช้ที่ล็อกอิน</summary>
    public DashboardSalesScopeDto Me { get; set; } = new();

    /// <summary>DashboardSale_Congratulations</summary>
    public List<DashboardRow> Congratulations { get; set; } = new();

    /// <summary>DashboardSale_SaleTopMonthly</summary>
    public List<DashboardRow> SaleTopMonthly { get; set; } = new();

    /// <summary>DashboardSale_SaleOverView</summary>
    public List<DashboardRow> SaleOverview { get; set; } = new();

    /// <summary>DashboardSale_SaleLastCustomer</summary>
    public List<DashboardRow> SaleLastCustomer { get; set; } = new();

    /// <summary>DashboardSale_SaleYear (ทุกปี ไม่ขึ้นกับ year)</summary>
    public List<DashboardSaleYearDto> SaleYear { get; set; } = new();
}

/// <summary>
/// GET api/dashboard/service/summary — รวมข้อมูล dashboard งานบริการทุกชิ้นไว้ในคำขอเดียว
/// </summary>
public class DashboardServiceSummaryDto
{
    /// <summary>ปีที่ขอ</summary>
    public int Year { get; set; }

    /// <summary>DashboardService_TotalCase</summary>
    public List<DashboardRow> TotalCase { get; set; } = new();

    /// <summary>DashboardService_InprogressCase</summary>
    public List<DashboardRow> CaseInprogress { get; set; } = new();

    /// <summary>DashboardService_FinishCase</summary>
    public List<DashboardRow> CaseFinish { get; set; } = new();

    /// <summary>DashboardService_TopProblemCase</summary>
    public List<DashboardRow> TopProblemCase { get; set; } = new();

    /// <summary>DashboardService_TopFixCase</summary>
    public List<DashboardRow> TopFixCase { get; set; } = new();

    /// <summary>DashboardService_TodoTaskCase</summary>
    public List<DashboardRow> TodoTask { get; set; } = new();
}
