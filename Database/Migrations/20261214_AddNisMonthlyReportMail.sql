-- ============================================================
-- Migration: NIS Monthly Report — ตั๋วประเภท Report ส่งเมลอย่างเดียว (แนบไฟล์ + To/CC)
--
--   dbo.NisMonthlyReportMail     ประวัติการส่งเมล 1 แถวต่อ 1 ครั้งที่ส่งสำเร็จ
--     MailId      nvarchar(50)   PK
--     CmpId       nvarchar(50)   NOT NULL
--     TicketId    nvarchar(50)   NOT NULL — NisTicket.TicketId
--     ProjectId   nvarchar(50)   NOT NULL
--     ToJson      nvarchar(max)  NOT NULL — ["a@x.com", ...]
--     CcJson      nvarchar(max)  NULL
--     Subject     nvarchar(500)  NOT NULL
--     Message     nvarchar(max)  NULL — ข้อความเพิ่มเติมที่ผู้ส่งพิมพ์ (plain text)
--     FilesJson   nvarchar(max)  NOT NULL — [{fileName, filePath, fileSize}]
--     SentBy      nvarchar(100)  NOT NULL
--     SentDate    datetime       NOT NULL — เวลาไทย
--
--   dbo.NisMonthlyReportSetting  ค่าตั้งต้นของเมล Monthly Report
--     CmpId       nvarchar(50)   PK
--     ScopeId     nvarchar(50)   PK — '' = ค่าของบริษัท (CC อัตโนมัติ/CC ประจำบริษัท/ขนาดไฟล์)
--                                     ProjectId = ผู้รับ + CC ที่จำไว้ของโครงการนั้น
--     SettingJson nvarchar(max)  NOT NULL
--     UpdatedBy   nvarchar(100)  NULL
--     UpdatedDate datetime       NOT NULL
--
--   เขียนผ่าน POST api/nis/tickets/{id}/monthly-report/send และ PUT api/nis/monthly-report/config
--   เป็นตารางใหม่ทั้งคู่ — ไม่แตะตารางเดิม: ยังไม่รัน = เฉพาะ endpoint monthly-report ใช้ไม่ได้ ส่วนอื่นทำงานปกติ
--
-- โครงสร้างตรงกับ EF entity goalongapi.Models.Nis.NisMonthlyReportMail / NisMonthlyReportSetting
-- Idempotent: รันซ้ำได้
-- ============================================================
SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.NisMonthlyReportMail', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.NisMonthlyReportMail
    (
        MailId    nvarchar(50)  NOT NULL CONSTRAINT PK_NisMonthlyReportMail PRIMARY KEY,
        CmpId     nvarchar(50)  NOT NULL,
        TicketId  nvarchar(50)  NOT NULL,
        ProjectId nvarchar(50)  NOT NULL,
        ToJson    nvarchar(max) NOT NULL,
        CcJson    nvarchar(max) NULL,
        Subject   nvarchar(500) NOT NULL,
        Message   nvarchar(max) NULL,
        FilesJson nvarchar(max) NOT NULL,
        SentBy    nvarchar(100) NOT NULL,
        SentDate  datetime      NOT NULL
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.NisMonthlyReportMail') AND name = N'IX_NisMonthlyReportMail_Cmp_Ticket')
    CREATE INDEX IX_NisMonthlyReportMail_Cmp_Ticket ON dbo.NisMonthlyReportMail (CmpId, TicketId, SentDate);

IF OBJECT_ID(N'dbo.NisMonthlyReportSetting', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.NisMonthlyReportSetting
    (
        CmpId       nvarchar(50)  NOT NULL,
        ScopeId     nvarchar(50)  NOT NULL,
        SettingJson nvarchar(max) NOT NULL,
        UpdatedBy   nvarchar(100) NULL,
        UpdatedDate datetime      NOT NULL,
        CONSTRAINT PK_NisMonthlyReportSetting PRIMARY KEY (CmpId, ScopeId)
    );
END;

COMMIT TRANSACTION;
