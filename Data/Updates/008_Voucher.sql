-- Additive update for X02 (Vouchers & Usage Quotas).
-- Safe to run multiple times on an existing database.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

-- 1. Extend dbo.Don_Dat_San with immutable voucher snapshot fields
IF COL_LENGTH(N'dbo.Don_Dat_San', N'voucher_id_snapshot') IS NULL
    ALTER TABLE dbo.Don_Dat_San ADD voucher_id_snapshot bigint NULL;

IF COL_LENGTH(N'dbo.Don_Dat_San', N'ma_voucher_snapshot') IS NULL
    ALTER TABLE dbo.Don_Dat_San ADD ma_voucher_snapshot nvarchar(30) NULL;

IF COL_LENGTH(N'dbo.Don_Dat_San', N'loai_giam_snapshot') IS NULL
    ALTER TABLE dbo.Don_Dat_San ADD loai_giam_snapshot nvarchar(20) NULL;

IF COL_LENGTH(N'dbo.Don_Dat_San', N'gia_tri_giam_snapshot') IS NULL
    ALTER TABLE dbo.Don_Dat_San ADD gia_tri_giam_snapshot decimal(14,2) NULL;

IF COL_LENGTH(N'dbo.Don_Dat_San', N'ben_chiu_giam_snapshot') IS NULL
    ALTER TABLE dbo.Don_Dat_San ADD ben_chiu_giam_snapshot nvarchar(20) NULL;
GO

IF OBJECT_ID(N'dbo.FK_Don_Dat_San_voucher_id_snapshot', N'F') IS NULL
    ALTER TABLE dbo.Don_Dat_San WITH CHECK ADD CONSTRAINT [FK_Don_Dat_San_voucher_id_snapshot]
        FOREIGN KEY ([voucher_id_snapshot]) REFERENCES dbo.Voucher([id]);

IF OBJECT_ID(N'dbo.CK_Don_Dat_San_loai_giam_snapshot', N'C') IS NULL
    ALTER TABLE dbo.Don_Dat_San WITH CHECK ADD CONSTRAINT [CK_Don_Dat_San_loai_giam_snapshot]
        CHECK (loai_giam_snapshot IS NULL OR loai_giam_snapshot IN (N'SO_TIEN', N'PHAN_TRAM'));

IF OBJECT_ID(N'dbo.CK_Don_Dat_San_ben_chiu_giam_snapshot', N'C') IS NULL
    ALTER TABLE dbo.Don_Dat_San WITH CHECK ADD CONSTRAINT [CK_Don_Dat_San_ben_chiu_giam_snapshot]
        CHECK (ben_chiu_giam_snapshot IS NULL OR ben_chiu_giam_snapshot IN (N'SAN', N'CO_SO'));
GO

-- 2. Extend dbo.Voucher with description, off-peak hours, and creator audit
IF COL_LENGTH(N'dbo.Voucher', N'mo_ta') IS NULL
    ALTER TABLE dbo.Voucher ADD mo_ta nvarchar(500) NULL;

IF COL_LENGTH(N'dbo.Voucher', N'gio_thap_diem_tu') IS NULL
    ALTER TABLE dbo.Voucher ADD gio_thap_diem_tu time(0) NULL;

IF COL_LENGTH(N'dbo.Voucher', N'gio_thap_diem_den') IS NULL
    ALTER TABLE dbo.Voucher ADD gio_thap_diem_den time(0) NULL;

IF COL_LENGTH(N'dbo.Voucher', N'nguoi_tao_id') IS NULL
    ALTER TABLE dbo.Voucher ADD nguoi_tao_id bigint NULL;
GO

IF OBJECT_ID(N'dbo.FK_Voucher_nguoi_tao_id', N'F') IS NULL
    ALTER TABLE dbo.Voucher WITH CHECK ADD CONSTRAINT [FK_Voucher_nguoi_tao_id]
        FOREIGN KEY ([nguoi_tao_id]) REFERENCES dbo.Nguoi_Dung([id]);

IF OBJECT_ID(N'dbo.CK_Voucher_GioThapDiem', N'C') IS NOT NULL
    ALTER TABLE dbo.Voucher DROP CONSTRAINT [CK_Voucher_GioThapDiem];
GO
ALTER TABLE dbo.Voucher WITH CHECK ADD CONSTRAINT [CK_Voucher_GioThapDiem]
    CHECK ((gio_thap_diem_tu IS NULL AND gio_thap_diem_den IS NULL)
        OR (gio_thap_diem_tu IS NOT NULL AND gio_thap_diem_den IS NOT NULL
            AND (gio_thap_diem_tu < gio_thap_diem_den
                 OR (gio_thap_diem_den = '00:00:00' AND gio_thap_diem_tu > '00:00:00'))));
GO

-- 3. Performance & quota safety indexes
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Lich_Su_Dung_Voucher_Quota' AND object_id = OBJECT_ID(N'dbo.Lich_Su_Dung_Voucher'))
    CREATE INDEX [IX_Lich_Su_Dung_Voucher_Quota]
        ON dbo.Lich_Su_Dung_Voucher ([voucher_id], [trang_thai])
        INCLUDE ([nguoi_dung_id], [giu_cho_den], [so_tien_giam_thuc_te]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Lich_Su_Dung_Voucher_GiuChoHetHan' AND object_id = OBJECT_ID(N'dbo.Lich_Su_Dung_Voucher'))
    CREATE INDEX [IX_Lich_Su_Dung_Voucher_GiuChoHetHan]
        ON dbo.Lich_Su_Dung_Voucher ([giu_cho_den])
        WHERE ([trang_thai] = N'GIU_CHO');

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Voucher_Nguoi_Dung_Unique' AND object_id = OBJECT_ID(N'dbo.Voucher_Nguoi_Dung'))
    CREATE UNIQUE INDEX [UX_Voucher_Nguoi_Dung_Unique]
        ON dbo.Voucher_Nguoi_Dung ([nguoi_dung_id], [voucher_id]);
GO

