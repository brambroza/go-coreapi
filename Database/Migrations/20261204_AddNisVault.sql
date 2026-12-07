-- ============================================================
-- Migration: NIS Vault — คลังรหัสผ่านอุปกรณ์ IT แยกตามลูกค้า (api/nis/vault)
--
--   dbo.NisVaultKeyState     กุญแจหลักของคลัง ต่อบริษัท (root key ห่อด้วย key pass กลาง + server key)
--   dbo.NisVaultCustomerKey  กุญแจต่อลูกค้า (ห่อด้วย root key) — ทำลายแล้วรหัสของลูกค้านั้นอ่านไม่ได้อีก
--   dbo.NisVaultItem         รายการบัญชีของอุปกรณ์ (ไม่มีรหัสผ่านในตารางนี้)
--   dbo.NisVaultSecret       รหัสผ่าน / TOTP secret / backup codes ที่เข้ารหัสแล้ว + ประวัติรุ่นเก่า
--   dbo.NisVaultAccess       สิทธิ์ผู้ใช้ต่อ ลูกค้า
--   dbo.NisVaultAccessLog    บันทึกการเข้าถึง — เพิ่มได้อย่างเดียว (trigger กัน UPDATE/DELETE) + hash ต่อเนื่อง
--
-- ไม่มีรหัสผ่านหรือ key pass เป็น plaintext ในตารางใดเลย
-- NisVaultItem.EquipmentId ชี้ไป dbo.NisEquipment.Id แบบไม่มี FK โดยตั้งใจ:
--   API บันทึกทะเบียนอุปกรณ์ลบแถวที่ไม่ได้ส่งมา ถ้ามี FK รหัสในคลังจะขวางหรือหายตาม
--   คลังจึงเก็บ Id ไว้เฉย ๆ แล้วแสดง "ไม่อยู่ในทะเบียนแล้ว" เมื่อหาแถวไม่เจอ
--
-- โครงสร้างตรงกับ EF entity ใน goalongapi.Models.Nis (NisVault.cs)
-- Idempotent: รันซ้ำได้
-- ============================================================
SET XACT_ABORT ON;

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.NisVaultKeyState', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.NisVaultKeyState
    (
        CmpId            nvarchar(50)      NOT NULL CONSTRAINT PK_NisVaultKeyState PRIMARY KEY,
        Salt             varbinary(32)     NOT NULL,
        ArgonMemoryKb    int               NOT NULL,
        ArgonIterations  int               NOT NULL,
        ArgonParallelism int               NOT NULL,
        WrappedRootKey   varbinary(200)    NOT NULL,
        KeyPassVersion   int               NOT NULL CONSTRAINT DF_NisVaultKeyState_KeyPassVersion DEFAULT (1),
        FailedUnlocks    int               NOT NULL CONSTRAINT DF_NisVaultKeyState_FailedUnlocks DEFAULT (0),
        LockedUntil      datetimeoffset(3) NULL,
        CreatedBy        nvarchar(100)     NOT NULL,
        CreatedDate      datetimeoffset(3) NOT NULL CONSTRAINT DF_NisVaultKeyState_CreatedDate DEFAULT (SYSDATETIMEOFFSET()),
        UpdatedBy        nvarchar(100)     NOT NULL,
        UpdatedDate      datetimeoffset(3) NOT NULL CONSTRAINT DF_NisVaultKeyState_UpdatedDate DEFAULT (SYSDATETIMEOFFSET())
    );
END;

IF OBJECT_ID(N'dbo.NisVaultCustomerKey', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.NisVaultCustomerKey
    (
        Id            uniqueidentifier  NOT NULL CONSTRAINT PK_NisVaultCustomerKey PRIMARY KEY,
        CmpId         nvarchar(50)      NOT NULL,
        CustomerCode  nvarchar(50)      NOT NULL,
        WrappedKey    varbinary(200)    NULL,      -- NULL หลังทำลายกุญแจ
        KeyVersion    int               NOT NULL CONSTRAINT DF_NisVaultCustomerKey_KeyVersion DEFAULT (1),
        Status        nvarchar(20)      NOT NULL CONSTRAINT DF_NisVaultCustomerKey_Status DEFAULT (N'active'),
        CreatedDate   datetimeoffset(3) NOT NULL CONSTRAINT DF_NisVaultCustomerKey_CreatedDate DEFAULT (SYSDATETIMEOFFSET()),
        RotatedDate   datetimeoffset(3) NULL,
        DestroyedDate datetimeoffset(3) NULL,
        DestroyedBy   nvarchar(100)     NULL,
        CONSTRAINT UQ_NisVaultCustomerKey_Cmp_Customer UNIQUE (CmpId, CustomerCode),
        CONSTRAINT CK_NisVaultCustomerKey_Status CHECK (Status IN (N'active', N'destroyed'))
    );
END;

IF OBJECT_ID(N'dbo.NisVaultItem', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.NisVaultItem
    (
        Id                  uniqueidentifier  NOT NULL CONSTRAINT PK_NisVaultItem PRIMARY KEY,
        CmpId               nvarchar(50)      NOT NULL,
        CustomerCode        nvarchar(50)      NOT NULL,
        CustomerName        nvarchar(300)     NOT NULL CONSTRAINT DF_NisVaultItem_CustomerName DEFAULT (N''),
        Name                nvarchar(200)     NOT NULL,
        Kind                nvarchar(30)      NOT NULL,
        Site                nvarchar(200)     NOT NULL CONSTRAINT DF_NisVaultItem_Site DEFAULT (N''),
        Host                nvarchar(300)     NOT NULL CONSTRAINT DF_NisVaultItem_Host DEFAULT (N''),
        Protocol            nvarchar(30)      NOT NULL CONSTRAINT DF_NisVaultItem_Protocol DEFAULT (N''),
        Port                int               NULL,
        Username            nvarchar(200)     NOT NULL CONSTRAINT DF_NisVaultItem_Username DEFAULT (N''),
        Note                nvarchar(1000)    NOT NULL CONSTRAINT DF_NisVaultItem_Note DEFAULT (N''),
        EquipmentId         uniqueidentifier  NULL,
        RotateDays          int               NULL,
        HasPassword         bit               NOT NULL CONSTRAINT DF_NisVaultItem_HasPassword DEFAULT (0),
        PasswordChangedDate datetimeoffset(3) NULL,
        HasTotp             bit               NOT NULL CONSTRAINT DF_NisVaultItem_HasTotp DEFAULT (0),
        TotpBrand           nvarchar(50)      NOT NULL CONSTRAINT DF_NisVaultItem_TotpBrand DEFAULT (N''),
        HasBackupCodes      bit               NOT NULL CONSTRAINT DF_NisVaultItem_HasBackupCodes DEFAULT (0),
        IsDeleted           bit               NOT NULL CONSTRAINT DF_NisVaultItem_IsDeleted DEFAULT (0),
        CreatedBy           nvarchar(100)     NOT NULL,
        CreatedDate         datetimeoffset(3) NOT NULL CONSTRAINT DF_NisVaultItem_CreatedDate DEFAULT (SYSDATETIMEOFFSET()),
        UpdatedBy           nvarchar(100)     NOT NULL,
        UpdatedDate         datetimeoffset(3) NOT NULL CONSTRAINT DF_NisVaultItem_UpdatedDate DEFAULT (SYSDATETIMEOFFSET())
    );

    CREATE INDEX IX_NisVaultItem_Cmp_Customer ON dbo.NisVaultItem (CmpId, CustomerCode) WHERE IsDeleted = 0;
    CREATE INDEX IX_NisVaultItem_Equipment ON dbo.NisVaultItem (EquipmentId) WHERE EquipmentId IS NOT NULL;
END;

IF OBJECT_ID(N'dbo.NisVaultSecret', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.NisVaultSecret
    (
        Id                 uniqueidentifier  NOT NULL CONSTRAINT PK_NisVaultSecret PRIMARY KEY,
        ItemId             uniqueidentifier  NOT NULL CONSTRAINT FK_NisVaultSecret_Item REFERENCES dbo.NisVaultItem (Id),
        CmpId              nvarchar(50)      NOT NULL,
        Kind               nvarchar(20)      NOT NULL,
        VersionNo          int               NOT NULL,
        IsCurrent          bit               NOT NULL,
        WrappedDek         varbinary(200)    NOT NULL,   -- กุญแจของรายการนี้ ห่อด้วยกุญแจลูกค้า
        CipherText         varbinary(max)    NOT NULL,   -- nonce || ciphertext || tag (AES-256-GCM)
        CustomerKeyVersion int               NOT NULL,
        CreatedBy          nvarchar(100)     NOT NULL,
        CreatedDate        datetimeoffset(3) NOT NULL CONSTRAINT DF_NisVaultSecret_CreatedDate DEFAULT (SYSDATETIMEOFFSET()),
        CONSTRAINT CK_NisVaultSecret_Kind CHECK (Kind IN (N'password', N'totp', N'backup_codes'))
    );

    CREATE INDEX IX_NisVaultSecret_Item ON dbo.NisVaultSecret (ItemId, Kind, VersionNo DESC);
    CREATE UNIQUE INDEX UQ_NisVaultSecret_Current ON dbo.NisVaultSecret (ItemId, Kind) WHERE IsCurrent = 1;
END;

IF OBJECT_ID(N'dbo.NisVaultAccess', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.NisVaultAccess
    (
        Id           uniqueidentifier  NOT NULL CONSTRAINT PK_NisVaultAccess PRIMARY KEY,
        CmpId        nvarchar(50)      NOT NULL,
        Username     nvarchar(100)     NOT NULL,
        CustomerCode nvarchar(50)      NOT NULL,   -- '*' = ทุกลูกค้า
        AccessLevel  nvarchar(20)      NOT NULL,   -- view | edit | keyholder
        GrantedBy    nvarchar(100)     NOT NULL,
        CreatedDate  datetimeoffset(3) NOT NULL CONSTRAINT DF_NisVaultAccess_CreatedDate DEFAULT (SYSDATETIMEOFFSET()),
        CONSTRAINT UQ_NisVaultAccess UNIQUE (CmpId, Username, CustomerCode, AccessLevel),
        CONSTRAINT CK_NisVaultAccess_Level CHECK (AccessLevel IN (N'view', N'edit', N'keyholder'))
    );
END;

IF OBJECT_ID(N'dbo.NisVaultAccessLog', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.NisVaultAccessLog
    (
        Id           bigint IDENTITY(1, 1) NOT NULL CONSTRAINT PK_NisVaultAccessLog PRIMARY KEY,
        CmpId        nvarchar(50)      NOT NULL,
        At           datetimeoffset(3) NOT NULL,
        Username     nvarchar(100)     NOT NULL,
        Action       nvarchar(40)      NOT NULL,
        Result       nvarchar(20)      NOT NULL,   -- ok | denied
        ItemId       uniqueidentifier  NULL,
        ItemName     nvarchar(200)     NOT NULL CONSTRAINT DF_NisVaultAccessLog_ItemName DEFAULT (N''),
        CustomerCode nvarchar(50)      NOT NULL CONSTRAINT DF_NisVaultAccessLog_CustomerCode DEFAULT (N''),
        CustomerName nvarchar(300)     NOT NULL CONSTRAINT DF_NisVaultAccessLog_CustomerName DEFAULT (N''),
        Reason       nvarchar(500)     NOT NULL CONSTRAINT DF_NisVaultAccessLog_Reason DEFAULT (N''),
        Detail       nvarchar(500)     NOT NULL CONSTRAINT DF_NisVaultAccessLog_Detail DEFAULT (N''),
        Ip           nvarchar(64)      NOT NULL CONSTRAINT DF_NisVaultAccessLog_Ip DEFAULT (N''),
        UserAgent    nvarchar(300)     NOT NULL CONSTRAINT DF_NisVaultAccessLog_UserAgent DEFAULT (N''),
        PrevHash     varbinary(32)     NOT NULL,
        RowHash      varbinary(32)     NOT NULL
    );

    CREATE INDEX IX_NisVaultAccessLog_Cmp_At ON dbo.NisVaultAccessLog (CmpId, At DESC);
    CREATE INDEX IX_NisVaultAccessLog_Item ON dbo.NisVaultAccessLog (ItemId, At DESC) WHERE ItemId IS NOT NULL;
END;

COMMIT TRANSACTION;
GO

-- บันทึกการเข้าถึงแก้และลบไม่ได้ แม้จากโค้ดของระบบเอง
CREATE OR ALTER TRIGGER dbo.TR_NisVaultAccessLog_Immutable
ON dbo.NisVaultAccessLog
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51000, N'NisVaultAccessLog is append-only.', 1;
END;
GO

-- ============================================================
-- Rollback (manual — ลบรหัสผ่านทั้งคลังถาวร ต้องได้รับอนุมัติก่อน):
--   DROP TRIGGER IF EXISTS dbo.TR_NisVaultAccessLog_Immutable;
--   DROP TABLE IF EXISTS dbo.NisVaultAccessLog, dbo.NisVaultAccess, dbo.NisVaultSecret,
--                        dbo.NisVaultItem, dbo.NisVaultCustomerKey, dbo.NisVaultKeyState;
-- ============================================================
