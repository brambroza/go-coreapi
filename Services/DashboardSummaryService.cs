using System.Data;
using goalongapi.DB;
using goalongapi.Dtos.Dashboard;
using Microsoft.Data.SqlClient;

namespace goalongapi.Services;

/// <summary>
/// รวมข้อมูล dashboard ขาย / งานบริการไว้ในคำขอเดียว — เรียก stored procedure ชุดเดิมของ
/// <c>DashboardSaleController</c> / <c>DashboardServiceController</c> (ไม่แก้ SP) แต่:
///   • ส่งค่าเป็น <see cref="SqlParameter"/> ทั้งหมด (endpoint เดิมต่อ string → SQL injection)
///   • ยิง SP ขนานกันสูงสุด <see cref="MaxParallel"/> ตัว แต่ละตัวใช้ connection ของตัวเอง
///     (SqlConnection ใช้พร้อมกันหลาย command ไม่ได้)
/// SP ใดล้ม = ทั้งคำขอล้ม — client เดิมก็หยุดที่ตัวแรกที่ล้มเหมือนกัน
/// ลงทะเบียน AddScoped ใน Program.cs (ไม่มี interface จึงไม่ถูก Autofac auto-register)
/// </summary>
public class DashboardSummaryService
{
    /// <summary>จำนวน SP ที่ยิงพร้อมกันต่อคำขอ — กันกิน connection pool เมื่อหลายคนเปิด dashboard พร้อมกัน</summary>
    private const int MaxParallel = 4;

    /// <summary>timeout ต่อ SP (วินาที)</summary>
    private const int CommandTimeoutSeconds = 60;

    private readonly DbConnectionFactory _factory;

    /// <summary>สร้าง service</summary>
    public DashboardSummaryService(DbConnectionFactory factory)
    {
        _factory = factory;
    }

    /// <summary>
    /// ข้อมูล dashboard ขายทั้งหมดของปี — ทั้งแบบทั้งบริษัท (<c>All</c>) และเฉพาะผู้ใช้ (<c>Me</c>)
    /// </summary>
    /// <param name="cmpId">บริษัท (จากตารางบัญชี ไม่ใช่จาก client)</param>
    /// <param name="user">ชื่อผู้ใช้จาก token</param>
    /// <param name="year">ปี ค.ศ.</param>
    /// <param name="sdate">วันเริ่ม yyyy-MM-dd หรือ "-"</param>
    /// <param name="edate">วันสิ้นสุด yyyy-MM-dd หรือ "-"</param>
    /// <param name="ct">cancellation token</param>
    public async Task<DashboardSalesSummaryDto> GetSalesSummaryAsync(
        string cmpId, string user, int year, string sdate, string edate, CancellationToken ct)
    {
        var y = year.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var gate = new SemaphoreSlim(MaxParallel);

        Task<DataTable> Run(string sp, bool withYear = true, params (string name, string value)[] extra)
        {
            var args = new List<(string, string)> { ("@User", user), ("@CmpId", cmpId) };
            if (withYear) args.Add(("@Year", y));
            args.AddRange(extra);
            return ExecGatedAsync(gate, sp, args, ct);
        }

        var congratulations = Run("dbo.DashboardSale_Congratulations");
        var won = Run("dbo.DashboardSale_TotalSaleOrder_Won");
        var wonMe = Run("dbo.DashboardSale_TotalSaleOrder_Won_ByUser");
        var quo = Run("dbo.DashboardSale_TotalQuotation");
        var quoMe = Run("dbo.DashboardSale_TotalQuotation_ByUser");
        var opp = Run("dbo.DashboardSale_Opportunity");
        var oppMe = Run("dbo.DashboardSale_Opportunity_ByUser");
        var grp = Run("dbo.DashboardSale_SaleCustGroup");
        var grpMe = Run("dbo.DashboardSale_SaleCustGroup_ByUser");
        var top = Run("dbo.DashboardSale_SaleTopMonthly", true, ("@SDate", sdate), ("@EDate", edate));
        var overview = Run("dbo.DashboardSale_SaleOverView");
        var lastCustomer = Run("dbo.DashboardSale_SaleLastCustomer");
        var saleYear = Run("dbo.DashboardSale_SaleYear", withYear: false);
        var quotationAll = Run("dbo.getQuotationAll", withYear: false);

        await Task.WhenAll(congratulations, won, wonMe, quo, quoMe, opp, oppMe, grp, grpMe,
            top, overview, lastCustomer, saleYear, quotationAll);

        var quotations = ToQuotations(quotationAll.Result, year);

        return new DashboardSalesSummaryDto
        {
            Year = year,
            SDate = sdate,
            EDate = edate,
            All = new DashboardSalesScopeDto
            {
                TotalSaleOrderWon = ToRows(won.Result),
                TotalQuotation = ToRows(quo.Result),
                Opportunity = ToRows(opp.Result),
                SaleCustGroup = ToRows(grp.Result),
            },
            Me = new DashboardSalesScopeDto
            {
                TotalSaleOrderWon = ToRows(wonMe.Result),
                TotalQuotation = ToRows(quoMe.Result),
                Opportunity = ToRows(oppMe.Result),
                SaleCustGroup = ToRows(grpMe.Result),
            },
            Congratulations = ToRows(congratulations.Result),
            SaleTopMonthly = ToRows(top.Result),
            SaleOverview = ToRows(overview.Result),
            SaleLastCustomer = ToRows(lastCustomer.Result),
            SaleYear = GroupSaleYear(saleYear.Result),
            QuotationStatus = SummarizeQuotationStatus(quotations),
            Quotations = quotations,
        };
    }

    /// <summary>ข้อมูล dashboard งานบริการทั้งหมดของปี</summary>
    /// <param name="cmpId">บริษัท (จากตารางบัญชี ไม่ใช่จาก client)</param>
    /// <param name="user">ชื่อผู้ใช้จาก token</param>
    /// <param name="year">ปี ค.ศ.</param>
    /// <param name="ct">cancellation token</param>
    public async Task<DashboardServiceSummaryDto> GetServiceSummaryAsync(
        string cmpId, string user, int year, CancellationToken ct)
    {
        var y = year.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var gate = new SemaphoreSlim(MaxParallel);

        Task<DataTable> Run(string sp) =>
            ExecGatedAsync(gate, sp, new List<(string, string)> { ("@User", user), ("@CmpId", cmpId), ("@Year", y) }, ct);

        var total = Run("dbo.DashboardService_TotalCase");
        var inprogress = Run("dbo.DashboardService_InprogressCase");
        var finish = Run("dbo.DashboardService_FinishCase");
        var topProblem = Run("dbo.DashboardService_TopProblemCase");
        var topFix = Run("dbo.DashboardService_TopFixCase");
        var todo = Run("dbo.DashboardService_TodoTaskCase");
        // คำขอจากลูกค้า (หน้า /marketing/reqcustlist) — SP เดียวกับ CrmController.getreqfromcustlistNew
        // ชื่อพารามิเตอร์เป็นตัวเล็กตาม call เดิม และไม่รับปี
        var customerReq = ExecGatedAsync(gate, "dbo.getReqFromCustomer",
            new List<(string, string)> { ("@user", user), ("@cmpid", cmpId) }, ct);

        await Task.WhenAll(total, inprogress, finish, topProblem, topFix, todo, customerReq);

        var customerRequests = ToCustomerRequests(customerReq.Result, year);

        return new DashboardServiceSummaryDto
        {
            Year = year,
            TotalCase = ToRows(total.Result),
            CaseInprogress = ToRows(inprogress.Result),
            CaseFinish = ToRows(finish.Result),
            TopProblemCase = ToRows(topProblem.Result),
            TopFixCase = ToRows(topFix.Result),
            TodoTask = ToRows(todo.Result),
            CustomerRequestStatus = SummarizeCustomerRequestStatus(customerRequests),
            CustomerRequests = customerRequests,
        };
    }

    /// <summary>
    /// จัดกลุ่มผล DashboardSale_SaleYear เป็น ปี → ประเภทงาน → ยอด 12 เดือน
    /// (logic เดียวกับ <c>DashboardSaleController.SaleYear</c>)
    /// </summary>
    /// <param name="dt">ผลของ SP — คอลัมน์ QuoYear, QuoMonth, JobTypeName, QuotationGrandAmt</param>
    public static List<DashboardSaleYearDto> GroupSaleYear(DataTable dt)
    {
        return dt.AsEnumerable()
            .GroupBy(row => Convert.ToInt32(row["QuoYear"]))
            .Select(yearGroup => new DashboardSaleYearDto
            {
                Name = yearGroup.Key.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Data = yearGroup
                    .GroupBy(row => row["JobTypeName"] is DBNull ? string.Empty : Convert.ToString(row["JobTypeName"]) ?? string.Empty)
                    .Select(jobGroup => new DashboardSaleYearJobDto
                    {
                        Name = jobGroup.Key,
                        Data = Enumerable.Range(1, 12)
                            .Select(month => jobGroup
                                .Where(row => Convert.ToInt32(row["QuoMonth"]) == month)
                                .Sum(row => row["QuotationGrandAmt"] is DBNull ? 0m : Convert.ToDecimal(row["QuotationGrandAmt"])))
                            .ToArray(),
                    })
                    .ToList(),
            })
            .ToList();
    }

    /// <summary>
    /// ใบเสนอราคาของปีจากผล getQuotationAll — กรองตามปีของ QuotationDate (แบบเดียวกับการนับในหน้าใบเสนอราคาของ CRM)
    /// เรียงวันที่ใหม่→เก่า · คอลัมน์ที่ไม่มีหรือเป็น NULL ได้ค่าว่าง/0
    /// </summary>
    /// <param name="dt">ผลของ getQuotationAll</param>
    /// <param name="year">ปี ค.ศ.</param>
    public static List<DashboardQuotationDto> ToQuotations(DataTable dt, int year)
    {
        return dt.AsEnumerable()
            .Select(r => new DashboardQuotationDto
            {
                QuotationNo = Str(r, "QuotationNo"),
                QuotationDate = Date(r, "QuotationDate"),
                CustomerCode = Str(r, "CustomerCode"),
                CustomerName = Str(r, "CustomerName"),
                ProjectName = Str(r, "ProjectName"),
                JobType = Str(r, "JobType"),
                QuotationGrandAmt = Dec(r, "QuotationGrandAmt"),
                QuotationState = Str(r, "QuotationState"),
                QuotationBy = Str(r, "QuotationBy"),
                FullName = Str(r, "FullName"),
                RevNo = (int)Dec(r, "RevNo"),
                StateApprove = (int)Dec(r, "StateApprove"),
            })
            .Where(q => q.QuotationDate?.Year == year)
            .OrderByDescending(q => q.QuotationDate)
            .ThenByDescending(q => q.QuotationNo, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>นับจำนวน/ยอดรวมต่อสถานะ — สถานะว่างนับเป็น "unknown" · เรียงจำนวนมาก→น้อย</summary>
    /// <param name="quotations">ใบเสนอราคาที่กรองปีแล้ว</param>
    public static List<DashboardQuotationStatusDto> SummarizeQuotationStatus(IEnumerable<DashboardQuotationDto> quotations)
    {
        return quotations
            .GroupBy(q => string.IsNullOrWhiteSpace(q.QuotationState) ? "unknown" : q.QuotationState.Trim())
            .Select(g => new DashboardQuotationStatusDto
            {
                Status = g.Key,
                Count = g.Count(),
                Amount = g.Sum(q => q.QuotationGrandAmt),
            })
            .OrderByDescending(s => s.Count)
            .ThenBy(s => s.Status, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// คำขอจากลูกค้าของปีจากผล getReqFromCustomer — กรองตามปีของ CreateAt (แบบเดียวกับหน้า /marketing/reqcustlist)
    /// เรียงวันที่สร้างใหม่→เก่า · เฉพาะหัวรายการ ไม่รวม route/comment/item
    /// </summary>
    /// <param name="dt">ผลของ getReqFromCustomer</param>
    /// <param name="year">ปี ค.ศ.</param>
    public static List<DashboardCustomerRequestDto> ToCustomerRequests(DataTable dt, int year)
    {
        return dt.AsEnumerable()
            .Select(r => new DashboardCustomerRequestDto
            {
                TicketId = Str(r, "TicketId"),
                TicketIdRef = Str(r, "TicketIdRef"),
                ServiceType = Str(r, "ServiceType"),
                CustomerName = Str(r, "CustomerName"),
                ContactName = Str(r, "ContactName"),
                CreateAt = Date(r, "CreateAt"),
                DueDate = Date(r, "DueDate"),
                Status = Str(r, "Status"),
                Priority = Str(r, "Priority"),
                FromApp = Str(r, "FromApp"),
                AdditionalDetail = Str(r, "AdditionalDetail"),
                CompletePercent = Dec(r, "completepercent"),
                GrandAmt = Dec(r, "GrandAmt"),
                TodoStatus = (int)Dec(r, "TodoStatus"),
                TaskUnRead = (int)Dec(r, "taskUnRead"),
                StateNotificationList = Str(r, "StateNotificationList"),
                UpdUser = Str(r, "updUser"),
            })
            .Where(q => q.CreateAt?.Year == year)
            .OrderByDescending(q => q.CreateAt)
            .ThenByDescending(q => q.TicketId, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>นับจำนวน/ยอด GrandAmt ของคำขอจากลูกค้าต่อสถานะ — สถานะว่างนับเป็น "unknown" · เรียงจำนวนมาก→น้อย</summary>
    /// <param name="requests">คำขอที่กรองปีแล้ว</param>
    public static List<DashboardQuotationStatusDto> SummarizeCustomerRequestStatus(IEnumerable<DashboardCustomerRequestDto> requests)
    {
        return requests
            .GroupBy(q => string.IsNullOrWhiteSpace(q.Status) ? "unknown" : q.Status.Trim())
            .Select(g => new DashboardQuotationStatusDto
            {
                Status = g.Key,
                Count = g.Count(),
                Amount = g.Sum(q => q.GrandAmt),
            })
            .OrderByDescending(s => s.Count)
            .ThenBy(s => s.Status, StringComparer.Ordinal)
            .ToList();
    }

    private static string Str(DataRow r, string col) =>
        r.Table.Columns.Contains(col) && r[col] is not DBNull
            ? Convert.ToString(r[col], System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty
            : string.Empty;

    private static decimal Dec(DataRow r, string col) =>
        r.Table.Columns.Contains(col) && r[col] is not DBNull
            ? Convert.ToDecimal(r[col], System.Globalization.CultureInfo.InvariantCulture)
            : 0m;

    private static DateTime? Date(DataRow r, string col) =>
        r.Table.Columns.Contains(col) && r[col] is DateTime d ? d : null;

    /// <summary>แปลง DataTable เป็นรายการแถว — DBNull → null, คีย์ = ชื่อคอลัมน์ตรงตัว</summary>
    /// <param name="dt">ผลของ SP</param>
    public static List<DashboardRow> ToRows(DataTable dt)
    {
        var rows = new List<DashboardRow>(dt.Rows.Count);
        foreach (DataRow r in dt.Rows)
        {
            var row = new DashboardRow();
            foreach (DataColumn c in dt.Columns)
                row[c.ColumnName] = r[c] is DBNull ? null : r[c];
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>รอคิวใน <paramref name="gate"/> แล้วเรียก SP ด้วย connection ใหม่</summary>
    private async Task<DataTable> ExecGatedAsync(
        SemaphoreSlim gate, string sp, IReadOnlyList<(string name, string value)> args, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            await using var conn = _factory.CreateConnection();
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sp;
            cmd.CommandType = CommandType.StoredProcedure;
            cmd.CommandTimeout = CommandTimeoutSeconds;
            foreach (var (name, value) in args)
                cmd.Parameters.Add(new SqlParameter(name, SqlDbType.NVarChar, 100) { Value = value });

            var table = new DataTable();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            table.Load(reader);
            return table;
        }
        finally
        {
            gate.Release();
        }
    }
}
