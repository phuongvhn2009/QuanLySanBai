-- Additive update for X01 (Add-on Services, Equipment Rentals, Slot Stock & Rental Deposits).
-- Safe to run multiple times on an existing database.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

-- 1. Extend dbo.Dich_Vu
IF COL_LENGTH(N'dbo.Dich_Vu', N'hinh_thuc_tinh') IS NULL
    ALTER TABLE dbo.Dich_Vu ADD hinh_thuc_tinh nvarchar(20) NOT NULL CONSTRAINT [DF_Dich_Vu_hinh_thuc_tinh] DEFAULT (N'THEO_LUOT');

IF COL_LENGTH(N'dbo.Dich_Vu', N'so_luong_ton_kho') IS NULL
    ALTER TABLE dbo.Dich_Vu ADD so_luong_ton_kho int NULL;

IF COL_LENGTH(N'dbo.Dich_Vu', N'tien_coc_do') IS NULL
    ALTER TABLE dbo.Dich_Vu ADD tien_coc_do decimal(14,2) NOT NULL CONSTRAINT [DF_Dich_Vu_tien_coc_do] DEFAULT (0.00);

IF COL_LENGTH(N'dbo.Dich_Vu', N'mo_ta') IS NULL
    ALTER TABLE dbo.Dich_Vu ADD mo_ta nvarchar(500) NULL;

IF COL_LENGTH(N'dbo.Dich_Vu', N'ngay_tao') IS NULL
    ALTER TABLE dbo.Dich_Vu ADD ngay_tao datetime2(0) NULL CONSTRAINT [DF_Dich_Vu_ngay_tao] DEFAULT (DATEADD(HOUR, 7, SYSUTCDATETIME()));

IF COL_LENGTH(N'dbo.Dich_Vu', N'ngay_cap_nhat') IS NULL
    ALTER TABLE dbo.Dich_Vu ADD ngay_cap_nhat datetime2(0) NULL CONSTRAINT [DF_Dich_Vu_ngay_cap_nhat] DEFAULT (DATEADD(HOUR, 7, SYSUTCDATETIME()));
GO

IF OBJECT_ID(N'dbo.CK_Dich_Vu_hinh_thuc_tinh', N'C') IS NULL
    ALTER TABLE dbo.Dich_Vu WITH CHECK ADD CONSTRAINT [CK_Dich_Vu_hinh_thuc_tinh]
        CHECK (hinh_thuc_tinh IN (N'THEO_LUOT', N'THEO_GIO'));

IF OBJECT_ID(N'dbo.CK_Dich_Vu_so_luong_ton_kho', N'C') IS NULL
    ALTER TABLE dbo.Dich_Vu WITH CHECK ADD CONSTRAINT [CK_Dich_Vu_so_luong_ton_kho]
        CHECK (so_luong_ton_kho IS NULL OR so_luong_ton_kho >= 0);

IF OBJECT_ID(N'dbo.CK_Dich_Vu_tien_coc_do', N'C') IS NULL
    ALTER TABLE dbo.Dich_Vu WITH CHECK ADD CONSTRAINT [CK_Dich_Vu_tien_coc_do]
        CHECK (tien_coc_do >= 0);
GO

-- 2. Extend dbo.Chi_Tiet_Dich_Vu_Don (preserving persisted computed column thanh_tien)
IF COL_LENGTH(N'dbo.Chi_Tiet_Dich_Vu_Don', N'ten_dich_vu_snapshot') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don ADD ten_dich_vu_snapshot nvarchar(100) NULL;

IF COL_LENGTH(N'dbo.Chi_Tiet_Dich_Vu_Don', N'loai_dich_vu_snapshot') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don ADD loai_dich_vu_snapshot nvarchar(50) NULL;

IF COL_LENGTH(N'dbo.Chi_Tiet_Dich_Vu_Don', N'don_vi_tinh_snapshot') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don ADD don_vi_tinh_snapshot nvarchar(30) NULL;

IF COL_LENGTH(N'dbo.Chi_Tiet_Dich_Vu_Don', N'hinh_thuc_tinh') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don ADD hinh_thuc_tinh nvarchar(20) NOT NULL CONSTRAINT [DF_Chi_Tiet_Dich_Vu_Don_hinh_thuc_tinh] DEFAULT (N'THEO_LUOT');

IF COL_LENGTH(N'dbo.Chi_Tiet_Dich_Vu_Don', N'don_gia_goc') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don ADD don_gia_goc decimal(14,2) NOT NULL CONSTRAINT [DF_Chi_Tiet_Dich_Vu_Don_don_gia_goc] DEFAULT (0.00);

IF COL_LENGTH(N'dbo.Chi_Tiet_Dich_Vu_Don', N'so_gio_ap_dung') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don ADD so_gio_ap_dung decimal(6,2) NOT NULL CONSTRAINT [DF_Chi_Tiet_Dich_Vu_Don_so_gio_ap_dung] DEFAULT (1.00);

IF COL_LENGTH(N'dbo.Chi_Tiet_Dich_Vu_Don', N'tien_coc_do_don_vi') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don ADD tien_coc_do_don_vi decimal(14,2) NOT NULL CONSTRAINT [DF_Chi_Tiet_Dich_Vu_Don_tien_coc_do_don_vi] DEFAULT (0.00);

IF COL_LENGTH(N'dbo.Chi_Tiet_Dich_Vu_Don', N'tong_coc_do') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don ADD tong_coc_do decimal(14,2) NOT NULL CONSTRAINT [DF_Chi_Tiet_Dich_Vu_Don_tong_coc_do] DEFAULT (0.00);

IF COL_LENGTH(N'dbo.Chi_Tiet_Dich_Vu_Don', N'nguon_them') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don ADD nguon_them nvarchar(20) NOT NULL CONSTRAINT [DF_Chi_Tiet_Dich_Vu_Don_nguon_them] DEFAULT (N'ONLINE');

IF COL_LENGTH(N'dbo.Chi_Tiet_Dich_Vu_Don', N'trang_thai_thu_hoi') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don ADD trang_thai_thu_hoi nvarchar(30) NOT NULL CONSTRAINT [DF_Chi_Tiet_Dich_Vu_Don_trang_thai_thu_hoi] DEFAULT (N'CHUA_BAN_GIAO');

IF COL_LENGTH(N'dbo.Chi_Tiet_Dich_Vu_Don', N'nguoi_them_id') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don ADD nguoi_them_id bigint NULL;

IF COL_LENGTH(N'dbo.Chi_Tiet_Dich_Vu_Don', N'ngay_tao') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don ADD ngay_tao datetime2(0) NOT NULL CONSTRAINT [DF_Chi_Tiet_Dich_Vu_Don_ngay_tao] DEFAULT (DATEADD(HOUR, 7, SYSUTCDATETIME()));

IF COL_LENGTH(N'dbo.Chi_Tiet_Dich_Vu_Don', N'ngay_cap_nhat') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don ADD ngay_cap_nhat datetime2(0) NOT NULL CONSTRAINT [DF_Chi_Tiet_Dich_Vu_Don_ngay_cap_nhat] DEFAULT (DATEADD(HOUR, 7, SYSUTCDATETIME()));
GO

IF OBJECT_ID(N'dbo.FK_Chi_Tiet_Dich_Vu_Don_nguoi_them_id', N'F') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don WITH CHECK ADD CONSTRAINT [FK_Chi_Tiet_Dich_Vu_Don_nguoi_them_id]
        FOREIGN KEY (nguoi_them_id) REFERENCES dbo.Nguoi_Dung(id);

IF OBJECT_ID(N'dbo.CK_Chi_Tiet_Dich_Vu_Don_hinh_thuc_tinh', N'C') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don WITH CHECK ADD CONSTRAINT [CK_Chi_Tiet_Dich_Vu_Don_hinh_thuc_tinh]
        CHECK (hinh_thuc_tinh IN (N'THEO_LUOT', N'THEO_GIO'));

IF OBJECT_ID(N'dbo.CK_Chi_Tiet_Dich_Vu_Don_so_gio_ap_dung', N'C') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don WITH CHECK ADD CONSTRAINT [CK_Chi_Tiet_Dich_Vu_Don_so_gio_ap_dung]
        CHECK (so_gio_ap_dung > 0);

IF OBJECT_ID(N'dbo.CK_Chi_Tiet_Dich_Vu_Don_trang_thai_thu_hoi', N'C') IS NULL
    ALTER TABLE dbo.Chi_Tiet_Dich_Vu_Don WITH CHECK ADD CONSTRAINT [CK_Chi_Tiet_Dich_Vu_Don_trang_thai_thu_hoi]
        CHECK (trang_thai_thu_hoi IN (N'CHUA_BAN_GIAO', N'DA_BAN_GIAO', N'DA_THU_HOI', N'HU_HONG_MAT', N'KHONG_CAN_THU_HOI'));
GO

-- 3. Extend dbo.Don_Dat_San for Rental Deposit Tracking
IF COL_LENGTH(N'dbo.Don_Dat_San', N'tong_tien_coc_do') IS NULL
    ALTER TABLE dbo.Don_Dat_San ADD tong_tien_coc_do decimal(14,2) NOT NULL CONSTRAINT [DF_Don_Dat_San_tong_tien_coc_do] DEFAULT (0.00);

IF COL_LENGTH(N'dbo.Don_Dat_San', N'tien_coc_do_da_thu') IS NULL
    ALTER TABLE dbo.Don_Dat_San ADD tien_coc_do_da_thu decimal(14,2) NOT NULL CONSTRAINT [DF_Don_Dat_San_tien_coc_do_da_thu] DEFAULT (0.00);

IF COL_LENGTH(N'dbo.Don_Dat_San', N'tien_coc_do_da_hoan') IS NULL
    ALTER TABLE dbo.Don_Dat_San ADD tien_coc_do_da_hoan decimal(14,2) NOT NULL CONSTRAINT [DF_Don_Dat_San_tien_coc_do_da_hoan] DEFAULT (0.00);

IF COL_LENGTH(N'dbo.Don_Dat_San', N'trang_thai_coc_do') IS NULL
    ALTER TABLE dbo.Don_Dat_San ADD trang_thai_coc_do nvarchar(30) NOT NULL CONSTRAINT [DF_Don_Dat_San_trang_thai_coc_do] DEFAULT (N'KHONG_CO');
GO

IF OBJECT_ID(N'dbo.CK_Don_Dat_San_trang_thai_coc_do', N'C') IS NULL
    ALTER TABLE dbo.Don_Dat_San WITH CHECK ADD CONSTRAINT [CK_Don_Dat_San_trang_thai_coc_do]
        CHECK (trang_thai_coc_do IN (N'KHONG_CO', N'CHO_THU', N'DA_THU', N'DA_HOAN_VI', N'DA_HOAN_TIEN_MAT', N'DA_GIU_BOI_THUONG'));
GO

-- 4. Indexes
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Dich_Vu_co_so_id_kinh_doanh' AND object_id = OBJECT_ID(N'dbo.Dich_Vu'))
    CREATE INDEX [IX_Dich_Vu_co_so_id_kinh_doanh] ON dbo.Dich_Vu (co_so_id, dang_kinh_doanh, con_hang);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Chi_Tiet_Dich_Vu_Don_don_dat_san_id_dich_vu_id' AND object_id = OBJECT_ID(N'dbo.Chi_Tiet_Dich_Vu_Don'))
    CREATE INDEX [IX_Chi_Tiet_Dich_Vu_Don_don_dat_san_id_dich_vu_id] ON dbo.Chi_Tiet_Dich_Vu_Don (don_dat_san_id, dich_vu_id);
GO

CREATE OR ALTER VIEW dbo.v_CongNoDon
AS
SELECT d.id AS don_dat_san_id, d.ma_dat_san, d.co_so_id, d.nguoi_dung_id,
       d.tong_tien_phai_tra, ISNULL(t.da_thu, CONVERT(decimal(38,2),0)) AS tong_da_thu,
       ISNULL(h.da_hoan, CONVERT(decimal(38,2),0)) AS tong_da_hoan,
       d.tong_tien_phai_tra + d.tong_tien_coc_do - ISNULL(t.da_thu,0) + ISNULL(h.da_hoan,0) AS so_tien_con_phai_thu
FROM dbo.Don_Dat_San d
OUTER APPLY (SELECT SUM(p.so_tien) AS da_thu FROM dbo.Thanh_Toan_Don p
             WHERE p.don_dat_san_id = d.id AND p.trang_thai = N'THANH_CONG') t
OUTER APPLY (SELECT SUM(r.so_tien) AS da_hoan FROM dbo.Hoan_Tien r
             JOIN dbo.Thanh_Toan_Don p ON p.id = r.thanh_toan_don_id
             WHERE p.don_dat_san_id = d.id AND p.trang_thai = N'THANH_CONG' AND r.trang_thai = N'THANH_CONG') h;
GO

