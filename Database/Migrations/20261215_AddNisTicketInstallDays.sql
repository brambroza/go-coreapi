-- 20261215_AddNisTicketInstallDays.sql
-- งานติดตั้งหลายวัน: ใบหลัก (Install) 1 ใบ + ใบรายวัน N ใบ ผูกด้วย ParentTicketId
--   ParentTicketId = TicketId ของใบหลัก (NULL = ตั๋วปกติ / ใบหลัก)
--   DaySeq         = ลำดับวัน 1..N (NULL = ไม่ใช่ใบรายวัน)
-- บันทึกงานประจำวันเก็บใน NisOnsiteReport เดิมด้วย Status = 'daily' (ไม่ต้องเพิ่มคอลัมน์)
-- ใช้โดย: ทุก query ของ NisTicket (EF map คอลัมน์นี้ → ไม่รัน = query NisTicket พังทั้งระบบ)
-- Idempotent — รันซ้ำได้ · ต้องรันก่อน deploy coreapi

IF OBJECT_ID(N'dbo.NisTicket', N'U') IS NOT NULL
BEGIN
    IF COL_LENGTH(N'dbo.NisTicket', N'ParentTicketId') IS NULL
        ALTER TABLE dbo.NisTicket ADD ParentTicketId nvarchar(50) NULL;

    IF COL_LENGTH(N'dbo.NisTicket', N'DaySeq') IS NULL
        ALTER TABLE dbo.NisTicket ADD DaySeq int NULL;
END;
GO

IF OBJECT_ID(N'dbo.NisTicket', N'U') IS NOT NULL
   AND NOT EXISTS (
       SELECT 1 FROM sys.indexes
       WHERE object_id = OBJECT_ID(N'dbo.NisTicket') AND name = N'IX_NisTicket_ParentTicketId')
    CREATE INDEX IX_NisTicket_ParentTicketId ON dbo.NisTicket (ParentTicketId);
GO
