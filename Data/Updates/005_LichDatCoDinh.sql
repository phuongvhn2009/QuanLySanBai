-- Additive update for X03 (Recurring / Fixed booking schedule, idempotency & series grouping).
-- Safe to run multiple times on an existing database.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'dbo.Lich_Dat_Co_Dinh', N'ma_nhom') IS NULL
    ALTER TABLE dbo.Lich_Dat_Co_Dinh ADD ma_nhom nvarchar(64) NULL;

IF COL_LENGTH(N'dbo.Lich_Dat_Co_Dinh', N'nguoi_tao_id') IS NULL
    ALTER TABLE dbo.Lich_Dat_Co_Dinh ADD nguoi_tao_id bigint NULL;

IF COL_LENGTH(N'dbo.Lich_Dat_Co_Dinh', N'ghi_chu') IS NULL
    ALTER TABLE dbo.Lich_Dat_Co_Dinh ADD ghi_chu nvarchar(500) NULL;

IF COL_LENGTH(N'dbo.Lich_Dat_Co_Dinh', N'khoa_chong_lap') IS NULL
    ALTER TABLE dbo.Lich_Dat_Co_Dinh ADD khoa_chong_lap nvarchar(150) NULL;

IF COL_LENGTH(N'dbo.Chi_Tiet_Dat_San', N'khoa_chong_lap') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dat_San ADD khoa_chong_lap nvarchar(150) NULL;

IF COL_LENGTH(N'dbo.Chi_Tiet_Dat_San', N'ma_nhom_co_dinh') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dat_San ADD ma_nhom_co_dinh nvarchar(64) NULL;
GO

IF OBJECT_ID(N'dbo.FK_Lich_Dat_Co_Dinh_nguoi_tao_id', N'F') IS NULL
    ALTER TABLE dbo.Lich_Dat_Co_Dinh WITH CHECK ADD CONSTRAINT FK_Lich_Dat_Co_Dinh_nguoi_tao_id
        FOREIGN KEY (nguoi_tao_id) REFERENCES dbo.Nguoi_Dung(id);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Lich_Dat_Co_Dinh_ma_nhom' AND object_id = OBJECT_ID(N'dbo.Lich_Dat_Co_Dinh'))
    CREATE INDEX IX_Lich_Dat_Co_Dinh_ma_nhom ON dbo.Lich_Dat_Co_Dinh (ma_nhom) WHERE ma_nhom IS NOT NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Lich_Dat_Co_Dinh_khoa_chong_lap' AND object_id = OBJECT_ID(N'dbo.Lich_Dat_Co_Dinh'))
    CREATE UNIQUE INDEX UX_Lich_Dat_Co_Dinh_khoa_chong_lap ON dbo.Lich_Dat_Co_Dinh (khoa_chong_lap) WHERE khoa_chong_lap IS NOT NULL;

IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Chi_Tiet_Dat_San_khoa_chong_lap' AND object_id = OBJECT_ID(N'dbo.Chi_Tiet_Dat_San') AND ISNULL(filter_definition, N'') NOT LIKE N'%HET_HAN%')
    DROP INDEX UX_Chi_Tiet_Dat_San_khoa_chong_lap ON dbo.Chi_Tiet_Dat_San;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Chi_Tiet_Dat_San_khoa_chong_lap' AND object_id = OBJECT_ID(N'dbo.Chi_Tiet_Dat_San'))
    CREATE UNIQUE INDEX UX_Chi_Tiet_Dat_San_khoa_chong_lap ON dbo.Chi_Tiet_Dat_San (khoa_chong_lap) WHERE khoa_chong_lap IS NOT NULL AND trang_thai_slot <> N'HET_HAN';

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Chi_Tiet_Dat_San_ma_nhom_co_dinh' AND object_id = OBJECT_ID(N'dbo.Chi_Tiet_Dat_San'))
    CREATE INDEX IX_Chi_Tiet_Dat_San_ma_nhom_co_dinh ON dbo.Chi_Tiet_Dat_San (ma_nhom_co_dinh) WHERE ma_nhom_co_dinh IS NOT NULL;
GO

