# คู่มือ API: `GET /api/dashboard/sales/summary`

สรุปข้อมูล dashboard ขายทั้งหน้าในคำขอเดียว ใช้แทนการยิง endpoint แยกของ `DashboardSaleController` 13 ตัว
และเพิ่มข้อมูลใบเสนอราคาพร้อมสรุปตามสถานะ

> **สำหรับ AI agent:** อ่าน [ส่วนที่ 9 กติกาที่ห้ามละเมิด](#9-กติกาที่ห้ามละเมิด) ก่อนแก้ endpoint นี้
> ข้อมูลในไฟล์นี้ตรงกับโค้ด ณ 2026-12-16 ถ้าไม่ตรงกับโค้ด ให้เชื่อโค้ด และแก้ไฟล์นี้ตาม

---

## 1. สรุปสั้น

| หัวข้อ | ค่า |
| --- | --- |
| Method / Path | `GET /api/dashboard/sales/summary` |
| Auth | ต้องมี JWT (`Authorization: Bearer <token>`) |
| ผู้ใช้ / บริษัท | backend หาเองจาก token **ไม่รับจาก client** |
| Query | `year`, `sdate`, `edate` (ไม่บังคับทั้งหมด) |
| Response | JSON object ก้อนเดียว (`DashboardSalesSummaryDto`) |
| Cache | `Cache-Control: no-store` |
| Endpoint เดิม | `DashboardSaleController` ยังอยู่ ไม่ได้ลบ |
| Migration | ไม่มี ใช้ stored procedure ชุดเดิม ไม่แก้ SP |

ไฟล์ที่เกี่ยวข้อง

| ส่วน | ไฟล์ |
| --- | --- |
| Controller | `Controllers/Dashboard/DashboardSummaryController.cs` |
| Service | `Services/DashboardSummaryService.cs` (ลงทะเบียน `AddScoped` ใน `Program.cs`) |
| DTO | `Dtos/dashboard/DashboardSummaryDtos.cs` |
| CRM: URL | `go-crm-24v4/src/utils/axios.ts` → `endpoints.dashboard.sales.summary` |
| CRM: เรียก API | `go-crm-24v4/src/hooks/store/dashboard/sales/store-sale.ts` → `fetchSalesSummary` |
| CRM: type | `go-crm-24v4/src/types/dashboard/sales.ts` → `IDashSalesSummary` |
| CRM: หน้าที่ใช้ | `src/sections/overview/crm/view/overview-crm-view.tsx` (ใช้ `all`), `src/sections/overview/app/view/overview-app-view.tsx` (ใช้ `me`) |

---

## 2. Request

### Header

```
Authorization: Bearer <JWT จาก POST /Account/Login>
```

### Query parameters

| ชื่อ | ชนิด | บังคับ | ค่าเริ่มต้น | ความหมาย |
| --- | --- | --- | --- | --- |
| `year` | int (ค.ศ.) | ไม่ | ปีปัจจุบันของ server | ปีของตัวเลขเกือบทุกชุด รับ 2000–2100 |
| `sdate` | `yyyy-MM-dd` | ไม่ | `-` (ไม่กรอง) | วันเริ่ม ใช้กับ `saleTopMonthly` เท่านั้น |
| `edate` | `yyyy-MM-dd` | ไม่ | `-` (ไม่กรอง) | วันสิ้นสุด ใช้กับ `saleTopMonthly` เท่านั้น |

- ส่งค่าว่างหรือ `-` ให้ `sdate` / `edate` = ไม่กรอง
- ส่ง `sdate` อย่างเดียวได้ (อีกฝั่งเป็น `-`)
- ไม่มีพารามิเตอร์ `user` / `cmpid` ถ้าส่งมาจะถูกเมิน

### ตัวอย่าง

```
GET /api/dashboard/sales/summary
GET /api/dashboard/sales/summary?year=2026
GET /api/dashboard/sales/summary?year=2026&sdate=2026-01-01&edate=2026-03-31
```

---

## 3. Response สำเร็จ (200)

### 3.1 รูปร่าง

ชื่อ property ระดับ DTO เป็น **camelCase** แต่คีย์ในแถวที่มาจาก SP (`DashboardRow`) เป็น **ชื่อคอลัมน์ของ SP ตรงตัว**
(เช่น `amt`, `ImgPath`, `QuotationGrandAmt`) ไม่ถูกแปลงตัวพิมพ์

```jsonc
{
  "year": 2026,
  "sDate": "-",                 // ค่าที่ใช้จริงหลัง normalize
  "eDate": "-",
  "all": {                      // ทั้งบริษัท
    "totalSaleOrderWon": [ { "amt": 0, "lastweek": 0, "lastweek1": 0 } ],
    "totalQuotation":    [ { "amt": 0, "lastweek": 0, "lastweek1": 0 } ],
    "opportunity":       [ { "amt": 0, "lastweek": 0, "lastweek1": 0 } ],
    "saleCustGroup":     [ { "name": "กลุ่ม A", "amt": 0, "amt_percent": 0 } ]
  },
  "me": { /* รูปเดียวกับ all แต่เฉพาะผู้ใช้ที่ล็อกอิน */ },
  "congratulations":  [ { "name": "...", "imgPath": "...", "lastweek": 0, "amt": 0 } ],
  "saleTopMonthly":   [ { "ImgPath": "...", "FullName": "...", "JobTypeName": "...", "CustomerName": "...",
                          "BusinessGrpCode": "...", "QuotationGrandAmt": 0, "RankNo": "1" } ],
  "saleOverview":     [ { "label": "...", "totalAmount": 0, "value": 0 } ],
  "saleLastCustomer": [ { "CustomerName": "...", "BusinessGrpCode": "...", "QuotationGrandAmt": 0,
                          "CountSale": 0, "JobType": "...", "ImgPath": "..." } ],
  "saleYear": [
    { "name": "2026", "data": [ { "name": "<JobTypeName>", "data": [0,0,0,0,0,0,0,0,0,0,0,0] } ] }
  ],
  "quotationStatus": [
    { "status": "pending", "count": 12, "amount": 350000.00 },
    { "status": "approve", "count": 5,  "amount": 120000.00 }
  ],
  "quotations": [
    {
      "quotationNo": "QT2612-0001",
      "quotationDate": "2026-12-15T00:00:00",
      "customerCode": "C0001",
      "customerName": "...",
      "projectName": "...",
      "jobType": "...",
      "quotationGrandAmt": 53500.00,
      "quotationState": "pending",
      "quotationBy": "<username>",
      "fullName": "...",
      "revNo": 0,
      "stateApprove": 0
    }
  ]
}
```

ค่าในตัวอย่างเป็นค่าสมมติ คอลัมน์ในแถว SP อ้างจาก type ฝั่ง CRM (`src/types/dashboard/sales.ts`)
ถ้า SP เปลี่ยนคอลัมน์ คีย์ใน response จะเปลี่ยนตามทันที เพราะ backend ไม่ได้ map ทีละช่อง

### 3.2 ความหมายแต่ละ field

| Field | ที่มา (SP) | ขึ้นกับ `year` | ขอบเขต | หมายเหตุ |
| --- | --- | --- | --- | --- |
| `all.totalSaleOrderWon` | `DashboardSale_TotalSaleOrder_Won` | ใช่ | บริษัท | ปกติ 1 แถว |
| `all.totalQuotation` | `DashboardSale_TotalQuotation` | ใช่ | บริษัท | |
| `all.opportunity` | `DashboardSale_Opportunity` | ใช่ | บริษัท | |
| `all.saleCustGroup` | `DashboardSale_SaleCustGroup` | ใช่ | บริษัท | ใช้ทำกราฟวงกลม |
| `me.*` | SP เดียวกันที่ลงท้าย `_ByUser` | ใช่ | ผู้ใช้ | |
| `congratulations` | `DashboardSale_Congratulations` | ใช่ | ตาม SP | |
| `saleTopMonthly` | `DashboardSale_SaleTopMonthly` | ใช่ | ตาม SP | กรองด้วย `sdate`/`edate` ด้วย |
| `saleOverview` | `DashboardSale_SaleOverView` | ใช่ | ตาม SP | |
| `saleLastCustomer` | `DashboardSale_SaleLastCustomer` | ใช่ | ตาม SP | |
| `saleYear` | `DashboardSale_SaleYear` | **ไม่** | ตาม SP | ทุกปีที่มีข้อมูล จัดกลุ่ม ปี → ประเภทงาน → ยอด 12 เดือน (index 0 = ม.ค.) |
| `quotations` | `dbo.getQuotationAll` | ใช่ (กรองใน backend) | ตามสิทธิ์ของ SP | ดูข้อ 3.3 |
| `quotationStatus` | คำนวณจาก `quotations` | ใช่ | เหมือน `quotations` | ดูข้อ 3.3 |

"ตาม SP" = SP ได้ `@User` และ `@CmpId` ทุกตัว แต่ขอบเขตจริง (บริษัทหรือรายคน) ขึ้นกับตัว SP ซึ่งไม่ได้อยู่ใน repo

### 3.3 ใบเสนอราคา (`quotations`, `quotationStatus`)

- ที่มาเป็น SP ตัวเดียวกับหน้ารายการใบเสนอราคาของ CRM (`getQuotationAll`) จึงเห็นชุดเดียวกับหน้านั้น
  ไม่แยก `all` / `me`
- SP ไม่รับปี backend จึงดึงทั้งหมดแล้วกรอง `QuotationDate` ให้อยู่ใน `year` ที่ขอ
  ใบที่ `QuotationDate` เป็น NULL จะไม่ถูกนับ
- เรียง `quotationDate` ใหม่ไปเก่า แล้วตาม `quotationNo` มากไปน้อย
- คอลัมน์ที่ SP ไม่ส่งหรือเป็น NULL จะได้ `""` (ข้อความ) หรือ `0` (ตัวเลข)
- `quotationStatus` จัดกลุ่มตาม `quotationState`
  - `count` = จำนวนใบ, `amount` = ผลรวม `quotationGrandAmt` (รวม VAT)
  - สถานะว่างนับเป็น `"unknown"`
  - เรียง `count` มากไปน้อย
  - มีเฉพาะสถานะที่เจอจริง สถานะที่เป็น 0 ใบจะไม่มีแถว

ค่า `quotationState` ที่ระบบใช้

| ค่า | ความหมาย |
| --- | --- |
| `pending` | รอดำเนินการ |
| `sendapprove` | ส่งขออนุมัติ |
| `approve` | อนุมัติแล้ว |
| `saleorder` | เปิดใบสั่งขายแล้ว |
| `overdue` | เกินกำหนด |
| `loststatus` | เสียงาน |
| `unknown` | ไม่มีสถานะ (เฉพาะใน `quotationStatus`) |

ห้ามตั้งค่าสถานะใหม่ที่ client ถ้าต้องเพิ่มสถานะ ต้องแก้ที่ backend และทุก client พร้อมกัน

---

## 4. Response ผิดพลาด

ทุก error มีรูป `{ "error": "<code>", "message": "<ข้อความไทย>" }`

| HTTP | `error` | เกิดเมื่อ | แก้ |
| --- | --- | --- | --- |
| 400 | `invalid_year` | `year` นอกช่วง 2000–2100 หรือไม่ใช่ตัวเลข | ส่งปี ค.ศ. 4 หลัก |
| 400 | `invalid_date` | `sdate`/`edate` ไม่ใช่ `yyyy-MM-dd` หรือไม่มีวันนั้นจริง | ใช้รูปแบบ `2026-01-31` |
| 400 | `invalid_range` | `sdate` อยู่หลัง `edate` | สลับค่า |
| 401 | (ไม่มี body) | ไม่มี token / token หมดอายุ / ถูก login ทับ | login ใหม่ |
| 403 | `forbidden` | token ถูกต้อง แต่บัญชีไม่ผูกบริษัท (`CmpId` ว่างหรือ `0`) | ผูกบัญชีกับบริษัทในตาราง `Accounts` |
| 500 | `summary_failed` | SP ตัวใดตัวหนึ่งล้มหรือ timeout | ดู log ของ coreapi ข้อความ `dashboard sales summary failed` |

SP ตัวใดล้ม = ทั้งคำขอล้ม ไม่มีผลบางส่วน

---

## 5. ตัวอย่างการเรียก

### curl (zsh)

```zsh
BASE=https://api.nisolution.co.th
# TOKEN ได้จาก POST $BASE/Account/Login

curl -sS -G "$BASE/api/dashboard/sales/summary" \
  -H "Authorization: Bearer $TOKEN" \
  --data-urlencode "year=2026" \
  --data-urlencode "sdate=2026-01-01" \
  --data-urlencode "edate=2026-03-31" | jq '{year, quotationStatus, quotations: (.quotations | length)}'
```

ตรวจว่ามีใบเสนอราคาซ้ำ (เช่น SP คืนหนึ่งแถวต่อ revision) หรือไม่

```zsh
curl -sS -G "$BASE/api/dashboard/sales/summary" -H "Authorization: Bearer $TOKEN" --data-urlencode "year=2026" \
  | jq '[.quotations[].quotationNo] | group_by(.) | map(select(length > 1)) | length'
# 0 = ไม่ซ้ำ
```

### CRM (React + TypeScript)

ใช้ hook ที่มีอยู่ ห้ามยิง axios ตรงจาก component

```tsx
import useDashboardSale from 'src/hooks/store/dashboard/sales/store-sale';
import type { IDashSalesSummary } from 'src/types/dashboard/sales';

const { fetchSalesSummary } = useDashboardSale();

const loadSummary = useCallback(async (year: string) => {
  const data: IDashSalesSummary = await fetchSalesSummary(year); // sdate, edate ไม่บังคับ
  setWon(data.all.totalSaleOrderWon[0]);       // หน้าทั้งบริษัทใช้ all
  setQuotationStatus(data.quotationStatus);
  setQuotations(data.quotations);
}, [fetchSalesSummary]);
```

---

## 6. การทำงานภายใน

```
client ──GET──► DashboardSummaryController.SalesSummary
                 1. ตรวจ year / sdate / edate
                 2. username จาก claim "sub" (หรือ NameIdentifier)
                 3. CmpId จากตาราง Accounts (Username) แล้วค่อย AccountsGoogle (Email)
                 4. DashboardSummaryService.GetSalesSummaryAsync
                      - ยิง 14 SP ขนานกัน สูงสุดครั้งละ 4 ตัว (SemaphoreSlim)
                      - SP ละ 1 connection, timeout 60 วินาที
                      - ทุกค่าเป็น SqlParameter NVarChar(100): @User, @CmpId, @Year
                        (+ @SDate, @EDate เฉพาะ SaleTopMonthly; SaleYear และ getQuotationAll ไม่ส่ง @Year)
                      - แปลง DataTable เป็นแถว (DBNull เป็น null), จัดกลุ่ม saleYear,
                        กรองปีใบเสนอราคาและสรุปสถานะ
                 5. 200 + JSON
```

ทำไมไม่รับ `user` / `cmpid` จาก client: endpoint เดิมรับจาก query string และต่อ SQL เป็น string
จึงดูข้อมูลของคนอื่นหรือบริษัทอื่นได้ และเสี่ยง SQL injection endpoint นี้ปิดทั้งสองจุด

---

## 7. เทียบกับ endpoint เดิม

| ข้อมูล | endpoint เดิม (`DashboardSaleController`) | ใน summary |
| --- | --- | --- |
| Congratulations | `getCongratulations` | `congratulations` |
| ยอดปิดขาย | `getTotalSaleOrderWon` / `getTotalSaleOrderWonByUser` | `all.totalSaleOrderWon` / `me.totalSaleOrderWon` |
| ยอดใบเสนอราคา | `getTotalQuotation` / `getTotalQuotationByUser` | `all.totalQuotation` / `me.totalQuotation` |
| โอกาสขาย | `getOpportunity` / `getOpportunityByUser` | `all.opportunity` / `me.opportunity` |
| กลุ่มลูกค้า | `getSaleCustGroup` / `getSaleCustGroupByUser` | `all.saleCustGroup` / `me.saleCustGroup` |
| ยอดรายปี | `getSaleYear` | `saleYear` (รูปเดียวกัน) |
| Top รายเดือน | `getSaleBestTopMonthly` | `saleTopMonthly` |
| Overview | `getSaleOverviewMonthly` | `saleOverview` |
| ลูกค้าล่าสุด | `getSaleLastCustomer` | `saleLastCustomer` |
| รายการใบเสนอราคา | (ไม่มีใน dashboard เดิม) | `quotations`, `quotationStatus` |

route เดิมอยู่ใน `Controllers/Dashboard/DashboardSaleController.cs` (ตรวจ ณ 2026-12-16)

ข้อแตกต่างที่ต้องรู้: หน้า CRM ยังเรียก `fetchsalebesttopmonthlyData` (endpoint เดิม) ตอนเปลี่ยนช่วงวันที่
(`handleFilterEndDate`) จะย้ายมาใช้ summary ก็ได้ แต่จะดึงทุก SP ใหม่ทั้งชุด

---

## 8. สิ่งที่ยังไม่ได้ยืนยัน

- ค่า claim `sub` ใน token ตรงกับค่า `userlogin` ที่ CRM เคยส่งให้ endpoint เดิมหรือไม่
  ถ้าไม่ตรง ตัวเลขใน `me` จะว่างหรือไม่ตรงกับของเดิม
- `getQuotationAll` คืนหนึ่งแถวต่อใบ หรือหนึ่งแถวต่อ revision (ตรวจด้วยคำสั่ง jq ในข้อ 5)
- ยังไม่ได้ทดสอบกับฐานข้อมูลจริงครบทุกชุด

---

## 9. กติกาที่ห้ามละเมิด

สำหรับคนและ AI ที่จะแก้ endpoint นี้

1. **ห้ามรับ `user` / `cmpid` จาก client** ให้หาจาก token และตารางบัญชีเท่านั้น
2. **ทุกค่าที่ส่งเข้า SP ต้องเป็น `SqlParameter`** ห้ามต่อ string
3. **ห้ามเปลี่ยนชื่อ field หรือรูป response** โดยไม่แก้ `go-crm-24v4` (type + view) ใน change เดียวกัน
   ถ้าเพิ่ม field ใหม่ ให้เพิ่มทั้ง DTO (C#) และ `IDashSalesSummary` (TS)
4. **ห้ามแก้หรือลบ `DashboardSaleController` เดิม** ยังมีหน้าที่เรียกอยู่
5. เพิ่ม SP ใหม่: เรียกผ่าน `Run(...)` ใน `GetSalesSummaryAsync` เพื่อให้อยู่ใต้ limit ขนาน 4 ตัว
   ห้ามใช้ `DBConn` static และห้ามใช้ connection เดียวร่วมกันหลาย command
6. ใช้ `DateTime.Now` เป็นค่า default ของปีเท่านั้น (server อยู่เวลาไทย) ถ้าต้องคำนวณขอบวัน ให้ใช้ helper เวลาไทยของระบบ
7. ทุก method public ใหม่ต้องมี XML doc (`/// <summary>`)
8. แก้แล้วต้อง `dotnet build` ผ่าน (SDK 9.0.101 ตาม `global.json`)

### ขั้นตอนเพิ่ม field ใหม่ (ตัวอย่าง)

1. `Dtos/dashboard/DashboardSummaryDtos.cs`: เพิ่ม property ใน `DashboardSalesSummaryDto` พร้อม `/// <summary>`
2. `Services/DashboardSummaryService.cs`: `var x = Run("dbo.<SP>");` → ใส่ใน `Task.WhenAll(...)` → map ใส่ DTO
3. `go-crm-24v4/src/types/dashboard/sales.ts`: เพิ่ม field (camelCase) ใน `IDashSalesSummary`
4. ใช้ใน view ผ่าน `fetchSalesSummary`
5. `dotnet build` และ `yarn lint` / `yarn test` ฝั่ง CRM
6. อัปเดตไฟล์นี้ (ตารางข้อ 3.2 และข้อ 7)
