-- 20261214_AddNisOnsiteReportIssuePhotos.sql
-- เพิ่มคอลัมน์เก็บรูปประกอบ "รายละเอียดปัญหา" ของใบรายงาน onsite (JSON array ของ URL รูป)
-- ใช้โดย: POST api/nis/onsite/submit · onsite/request-close (เขียน) · GET api/nis/onsite/reports (อ่าน)
-- Idempotent — รันซ้ำได้ · ต้องรันก่อน deploy coreapi (EF map คอลัมน์นี้ → ไม่รัน = query NisOnsiteReport พัง)

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.NisOnsiteReport', N'U') IS NOT NULL
BEGIN
    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.NisOnsiteReport') AND name = N'IssuePhotosJson')
        ALTER TABLE dbo.NisOnsiteReport ADD IssuePhotosJson nvarchar(max) NULL;
END;

COMMIT TRANSACTION;
