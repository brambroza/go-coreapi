-- ============================================================
-- Migration: NIS Ticket — ลบแบบ soft delete + ปิดโดย Service Manager
--
--   IsDeleted     bit            NOT NULL DEFAULT 0 — 1 = ตั๋วถูกลบ (ไม่แสดงในทุก list / ทุก endpoint)
--   DeletedBy     nvarchar(100)  NULL — ผู้ลบ
--   DeletedDate   datetime       NULL — เวลาที่ลบ (เวลาไทย)
--   DeleteReason  nvarchar(500)  NULL — เหตุผลที่ลบ
--   CloseReason   nvarchar(500)  NULL — เหตุผลที่ SM ปิดตั๋วเอง (null = ปิดตาม flow ปกติของช่าง)
--   ClosedBy      nvarchar(100)  NULL — SM ผู้ปิดตั๋ว
--
--   เขียนผ่าน DELETE api/nis/tickets/{id} และ PUT api/nis/tickets/{id}/close
--   แถวที่ลบยังอยู่ในตารางเพื่อกัน TicketCode ถูกนำกลับมาใช้ซ้ำ (เลขรันนับรวมแถวที่ลบแล้ว)
--   และเก็บเป็นประวัติ — EF ใส่ global query filter IsDeleted = 0 ให้ทุก query ของ NisTicket
--
-- โครงสร้างตรงกับ EF entity goalongapi.Models.Nis.NisTicket
-- Idempotent: รันซ้ำได้
-- ต้องรันก่อน deploy โค้ดที่อ่านคอลัมน์นี้ — ไม่งั้นทุก query NisTicket จะ error "Invalid column name"
-- ============================================================
SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.NisTicket', N'U') IS NOT NULL
BEGIN
    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.NisTicket') AND name = N'IsDeleted')
        ALTER TABLE dbo.NisTicket ADD IsDeleted bit NOT NULL CONSTRAINT DF_NisTicket_IsDeleted DEFAULT (0);

    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.NisTicket') AND name = N'DeletedBy')
        ALTER TABLE dbo.NisTicket ADD DeletedBy nvarchar(100) NULL;

    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.NisTicket') AND name = N'DeletedDate')
        ALTER TABLE dbo.NisTicket ADD DeletedDate datetime NULL;

    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.NisTicket') AND name = N'DeleteReason')
        ALTER TABLE dbo.NisTicket ADD DeleteReason nvarchar(500) NULL;

    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.NisTicket') AND name = N'CloseReason')
        ALTER TABLE dbo.NisTicket ADD CloseReason nvarchar(500) NULL;

    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.NisTicket') AND name = N'ClosedBy')
        ALTER TABLE dbo.NisTicket ADD ClosedBy nvarchar(100) NULL;
END;

COMMIT TRANSACTION;
