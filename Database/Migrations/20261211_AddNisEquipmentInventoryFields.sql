-- ============================================================
-- Migration: NisEquipment — เพิ่มช่องข้อมูลเครือข่าย / Backup (รูปแบบไฟล์ NIS-AutoBackup)
--
-- ที่มา: docs/inventory-example.xlsx (sheet "รายการอุปกรณ์" 19 คอลัมน์) — 8 คอลัมน์มีอยู่แล้ว
-- (DeviceName, Brand, Model, SerialNo, RackName, RackLocation, UPosition, Note) เพิ่มอีก 12 ช่อง:
--   SiteCode       = site_code       รหัส site ใต้ลูกค้า (ข้อความ ไม่มี master) · NULL = ไม่แยก site
--   Hostname       = hostname        ชื่อที่ตั้งในตัวอุปกรณ์
--   Role           = role            Core / Distribution / Access / Firewall / Router / NVR / Wireless / Server หรือค่าอื่น
--   RackSize       = rack_size       ความสูงตู้เป็น U (1-60) — ซ้ำกันทุกแถวของตู้เดียวกัน
--   UPositionEnd   = rack_u (ปลายช่วง) "5-6" → UPosition = 5, UPositionEnd = 6 · NULL = สูง 1U / ไม่ระบุ
--   MgmtIp         = mgmt_ip         IP หรือ hostname ที่ใช้เข้าจัดการอุปกรณ์
--   Platform       = platform        ค่าใน NisEquipmentInventoryCatalog.Platforms
--   Protocol       = protocol        ssh / telnet / https / http
--   Port           = port            NULL = ค่ามาตรฐานของ protocol
--   CredId         = cred_id         "ชื่อชุดรหัส" เท่านั้น — ห้ามเก็บรหัสผ่านจริงในคอลัมน์นี้
--   ExtraCommands  = extra_commands  คั่นด้วย ; เฉพาะคำสั่งอ่านค่า (show/display/get)
--   BackupEnabled  = enabled         NULL = yes (ค่าเริ่มต้นของไฟล์)
--
-- ทุกคอลัมน์ NULL ได้ — แถวเดิมและ endpoint เดิม (api/nis/equipment) ไม่ได้รับผลกระทบ
-- ค่าที่รับได้ตรวจที่ NisEquipmentInventoryService (ไม่ใส่ CHECK constraint เพราะรายการ platform เพิ่มได้)
--
-- ⚠️ ต้องรันก่อน deploy coreapi รุ่นที่มี property ใหม่ใน Models/Nis/NisEquipment.cs
--    ไม่งั้นทุก query ที่อ่าน dbo.NisEquipment จะ 500 (Invalid column name)
-- ต้องรันหลัง 20261002_AddNisEquipmentUPositionRackLocation.sql
-- Idempotent: รันซ้ำได้
-- ============================================================
SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.NisEquipment', N'U') IS NOT NULL
BEGIN
    IF COL_LENGTH(N'dbo.NisEquipment', N'SiteCode') IS NULL
        ALTER TABLE dbo.NisEquipment ADD SiteCode nvarchar(50) NULL;

    IF COL_LENGTH(N'dbo.NisEquipment', N'Hostname') IS NULL
        ALTER TABLE dbo.NisEquipment ADD Hostname nvarchar(200) NULL;

    IF COL_LENGTH(N'dbo.NisEquipment', N'Role') IS NULL
        ALTER TABLE dbo.NisEquipment ADD [Role] nvarchar(50) NULL;

    IF COL_LENGTH(N'dbo.NisEquipment', N'RackSize') IS NULL
        ALTER TABLE dbo.NisEquipment ADD RackSize int NULL;

    IF COL_LENGTH(N'dbo.NisEquipment', N'UPositionEnd') IS NULL
        ALTER TABLE dbo.NisEquipment ADD UPositionEnd int NULL;

    IF COL_LENGTH(N'dbo.NisEquipment', N'MgmtIp') IS NULL
        ALTER TABLE dbo.NisEquipment ADD MgmtIp nvarchar(255) NULL;

    IF COL_LENGTH(N'dbo.NisEquipment', N'Platform') IS NULL
        ALTER TABLE dbo.NisEquipment ADD [Platform] nvarchar(50) NULL;

    IF COL_LENGTH(N'dbo.NisEquipment', N'Protocol') IS NULL
        ALTER TABLE dbo.NisEquipment ADD [Protocol] nvarchar(10) NULL;

    IF COL_LENGTH(N'dbo.NisEquipment', N'Port') IS NULL
        ALTER TABLE dbo.NisEquipment ADD [Port] int NULL;

    IF COL_LENGTH(N'dbo.NisEquipment', N'CredId') IS NULL
        ALTER TABLE dbo.NisEquipment ADD CredId nvarchar(100) NULL;

    IF COL_LENGTH(N'dbo.NisEquipment', N'ExtraCommands') IS NULL
        ALTER TABLE dbo.NisEquipment ADD ExtraCommands nvarchar(2000) NULL;

    IF COL_LENGTH(N'dbo.NisEquipment', N'BackupEnabled') IS NULL
        ALTER TABLE dbo.NisEquipment ADD BackupEnabled bit NULL;
END;

COMMIT TRANSACTION;
