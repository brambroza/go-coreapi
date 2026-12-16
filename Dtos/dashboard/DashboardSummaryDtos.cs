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

/// <summary>ใบเสนอราคาหนึ่งใบ (จาก getQuotationAll — ชุดเดียวกับหน้าใบเสนอราคาของ CRM)</summary>
public class DashboardQuotationDto
{
    /// <summary>เลขที่ใบเสนอราคา</summary>
    public string QuotationNo { get; set; } = string.Empty;

    /// <summary>วันที่ใบเสนอราคา</summary>
    public DateTime? QuotationDate { get; set; }

    /// <summary>รหัสลูกค้า</summary>
    public string CustomerCode { get; set; } = string.Empty;

    /// <summary>ชื่อลูกค้า</summary>
    public string CustomerName { get; set; } = string.Empty;

    /// <summary>ชื่อโครงการ</summary>
    public string ProjectName { get; set; } = string.Empty;

    /// <summary>ประเภทงาน</summary>
    public string JobType { get; set; } = string.Empty;

    /// <summary>ยอดรวมสุทธิ (รวม VAT)</summary>
    public decimal QuotationGrandAmt { get; set; }

    /// <summary>สถานะ: pending | sendapprove | approve | saleorder | overdue | loststatus</summary>
    public string QuotationState { get; set; } = string.Empty;

    /// <summary>ผู้ออกใบ (username)</summary>
    public string QuotationBy { get; set; } = string.Empty;

    /// <summary>ชื่อผู้ออกใบ</summary>
    public string FullName { get; set; } = string.Empty;

    /// <summary>revision ปัจจุบัน</summary>
    public int RevNo { get; set; }

    /// <summary>อนุมัติแล้ว (1) / ยัง (0)</summary>
    public int StateApprove { get; set; }
}

/// <summary>สรุปใบเสนอราคาต่อสถานะ</summary>
public class DashboardQuotationStatusDto
{
    /// <summary>สถานะ (QuotationState)</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>จำนวนใบ</summary>
    public int Count { get; set; }

    /// <summary>ยอดรวม QuotationGrandAmt</summary>
    public decimal Amount { get; set; }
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

    /// <summary>จำนวน/ยอดใบเสนอราคาของปีแยกตามสถานะ (เรียงจำนวนมาก→น้อย)</summary>
    public List<DashboardQuotationStatusDto> QuotationStatus { get; set; } = new();

    /// <summary>ใบเสนอราคาของปี (ตามวันที่ใบ) เรียงใหม่→เก่า</summary>
    public List<DashboardQuotationDto> Quotations { get; set; } = new();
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

    /// <summary>จำนวน/ยอด GrandAmt ของคำขอจากลูกค้าของปีแยกตามสถานะ (เรียงจำนวนมาก→น้อย)</summary>
    public List<DashboardQuotationStatusDto> CustomerRequestStatus { get; set; } = new();

    /// <summary>คำขอจากลูกค้าของปี (หน้า /marketing/reqcustlist ตาม CreateAt) เรียงใหม่→เก่า</summary>
    public List<DashboardCustomerRequestDto> CustomerRequests { get; set; } = new();
}

/// <summary>หัวรายการคำขอจากลูกค้าหนึ่งใบ (จาก getReqFromCustomer — ชุดเดียวกับหน้า /marketing/reqcustlist)</summary>
public class DashboardCustomerRequestDto
{
    /// <summary>รหัสคำขอ</summary>
    public string TicketId { get; set; } = string.Empty;

    /// <summary>เลขอ้างอิงที่แสดงผล</summary>
    public string TicketIdRef { get; set; } = string.Empty;

    /// <summary>ประเภทบริการ (Cisco / Fortigate / Other ฯลฯ)</summary>
    public string ServiceType { get; set; } = string.Empty;

    /// <summary>ชื่อลูกค้า</summary>
    public string CustomerName { get; set; } = string.Empty;

    /// <summary>ชื่อผู้ติดต่อ</summary>
    public string ContactName { get; set; } = string.Empty;

    /// <summary>วันที่สร้างคำขอ</summary>
    public DateTime? CreateAt { get; set; }

    /// <summary>วันครบกำหนด</summary>
    public DateTime? DueDate { get; set; }

    /// <summary>สถานะ เช่น new | In Progress | completed</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>ความสำคัญ (low | medium | high ฯลฯ)</summary>
    public string Priority { get; set; } = string.Empty;

    /// <summary>ช่องทางที่สร้าง</summary>
    public string FromApp { get; set; } = string.Empty;

    /// <summary>หัวข้อ/รายละเอียด</summary>
    public string AdditionalDetail { get; set; } = string.Empty;

    /// <summary>ความคืบหน้า (%)</summary>
    public decimal CompletePercent { get; set; }

    /// <summary>รายได้ที่คาดว่าจะได้</summary>
    public decimal GrandAmt { get; set; }

    /// <summary>0 = มีงานต้องทำ (ตามเงื่อนไขของหน้า reqcustlist)</summary>
    public int TodoStatus { get; set; }

    /// <summary>จำนวนข้อความตอบกลับที่ยังไม่อ่าน</summary>
    public int TaskUnRead { get; set; }

    /// <summary>"statenoti" = มีแจ้งเตือน</summary>
    public string StateNotificationList { get; set; } = string.Empty;

    /// <summary>ผู้แก้ไขล่าสุด (username)</summary>
    public string UpdUser { get; set; } = string.Empty;
}
