-- Additive update for X05 (In-app real-time notifications & idempotency).
-- Safe to run multiple times on an existing database.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'dbo.Thong_Bao', N'duong_dan_dieu_huong') IS NULL
    ALTER TABLE dbo.Thong_Bao ADD duong_dan_dieu_huong nvarchar(500) NULL;

IF COL_LENGTH(N'dbo.Thong_Bao', N'khoa_chong_lap') IS NULL
    ALTER TABLE dbo.Thong_Bao ADD khoa_chong_lap nvarchar(150) NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Thong_Bao_nguoi_dung_id_ngay_tao' AND object_id = OBJECT_ID(N'dbo.Thong_Bao'))
    CREATE INDEX IX_Thong_Bao_nguoi_dung_id_ngay_tao ON dbo.Thong_Bao (nguoi_dung_id, ngay_tao DESC);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Thong_Bao_khoa_chong_lap' AND object_id = OBJECT_ID(N'dbo.Thong_Bao'))
    CREATE UNIQUE INDEX UX_Thong_Bao_khoa_chong_lap ON dbo.Thong_Bao (khoa_chong_lap) WHERE khoa_chong_lap IS NOT NULL;
GO

