-- Additive update for Cluster G (Matchmaking & Elo: G01-G04).
-- Safe to run multiple times on an existing database.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

-- G02: Concurrency token for Phong_Ghep_Tran
IF COL_LENGTH(N'dbo.Phong_Ghep_Tran', N'row_version') IS NULL
    ALTER TABLE dbo.Phong_Ghep_Tran ADD row_version rowversion NOT NULL;
GO

-- G03: Wallet ledger links and reconciliation metadata for Dong_Gop_Phong
IF COL_LENGTH(N'dbo.Dong_Gop_Phong', N'giao_dich_vi_id') IS NULL
    ALTER TABLE dbo.Dong_Gop_Phong ADD giao_dich_vi_id bigint NULL;

IF COL_LENGTH(N'dbo.Dong_Gop_Phong', N'giao_dich_vi_nhan_id') IS NULL
    ALTER TABLE dbo.Dong_Gop_Phong ADD giao_dich_vi_nhan_id bigint NULL;

IF COL_LENGTH(N'dbo.Dong_Gop_Phong', N'nguoi_doi_chieu_id') IS NULL
    ALTER TABLE dbo.Dong_Gop_Phong ADD nguoi_doi_chieu_id bigint NULL;

IF COL_LENGTH(N'dbo.Dong_Gop_Phong', N'ngay_doi_chieu') IS NULL
    ALTER TABLE dbo.Dong_Gop_Phong ADD ngay_doi_chieu datetime2(0) NULL;
GO

IF OBJECT_ID(N'dbo.CK_Dong_Gop_Phong_phuong_thuc', N'C') IS NOT NULL
    ALTER TABLE dbo.Dong_Gop_Phong DROP CONSTRAINT CK_Dong_Gop_Phong_phuong_thuc;

ALTER TABLE dbo.Dong_Gop_Phong WITH CHECK ADD CONSTRAINT CK_Dong_Gop_Phong_phuong_thuc
    CHECK ([phuong_thuc] IN (N'TIEN_MAT', N'CHUYEN_KHOAN_NGOAI', N'VI'));

IF OBJECT_ID(N'dbo.CK_Dong_Gop_Phong_ViPhaiCoButToan', N'C') IS NULL
    ALTER TABLE dbo.Dong_Gop_Phong WITH CHECK ADD CONSTRAINT CK_Dong_Gop_Phong_ViPhaiCoButToan
        CHECK ([phuong_thuc] <> N'VI' OR ([giao_dich_vi_id] IS NOT NULL AND [giao_dich_vi_nhan_id] IS NOT NULL));

IF OBJECT_ID(N'dbo.FK_Dong_Gop_Phong_giao_dich_vi_id', N'F') IS NULL
    ALTER TABLE dbo.Dong_Gop_Phong WITH CHECK ADD CONSTRAINT FK_Dong_Gop_Phong_giao_dich_vi_id
        FOREIGN KEY (giao_dich_vi_id) REFERENCES dbo.Giao_Dich_Vi(id);

IF OBJECT_ID(N'dbo.FK_Dong_Gop_Phong_giao_dich_vi_nhan_id', N'F') IS NULL
    ALTER TABLE dbo.Dong_Gop_Phong WITH CHECK ADD CONSTRAINT FK_Dong_Gop_Phong_giao_dich_vi_nhan_id
        FOREIGN KEY (giao_dich_vi_nhan_id) REFERENCES dbo.Giao_Dich_Vi(id);

IF OBJECT_ID(N'dbo.FK_Dong_Gop_Phong_nguoi_doi_chieu_id', N'F') IS NULL
    ALTER TABLE dbo.Dong_Gop_Phong WITH CHECK ADD CONSTRAINT FK_Dong_Gop_Phong_nguoi_doi_chieu_id
        FOREIGN KEY (nguoi_doi_chieu_id) REFERENCES dbo.Nguoi_Dung(id);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Dong_Gop_Phong_giao_dich_vi_id' AND object_id = OBJECT_ID(N'dbo.Dong_Gop_Phong'))
    CREATE UNIQUE INDEX UX_Dong_Gop_Phong_giao_dich_vi_id ON dbo.Dong_Gop_Phong (giao_dich_vi_id) WHERE giao_dich_vi_id IS NOT NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Dong_Gop_Phong_giao_dich_vi_nhan_id' AND object_id = OBJECT_ID(N'dbo.Dong_Gop_Phong'))
    CREATE UNIQUE INDEX UX_Dong_Gop_Phong_giao_dich_vi_nhan_id ON dbo.Dong_Gop_Phong (giao_dich_vi_nhan_id) WHERE giao_dich_vi_nhan_id IS NOT NULL;
GO

-- G04: Dispute tracking and Admin resolution columns for Ket_Qua_Tran_Dau
IF COL_LENGTH(N'dbo.Ket_Qua_Tran_Dau', N'ly_do_tranh_chap') IS NULL
    ALTER TABLE dbo.Ket_Qua_Tran_Dau ADD ly_do_tranh_chap nvarchar(1000) NULL;

IF COL_LENGTH(N'dbo.Ket_Qua_Tran_Dau', N'nguoi_tranh_chap_id') IS NULL
    ALTER TABLE dbo.Ket_Qua_Tran_Dau ADD nguoi_tranh_chap_id bigint NULL;

IF COL_LENGTH(N'dbo.Ket_Qua_Tran_Dau', N'ngay_tranh_chap') IS NULL
    ALTER TABLE dbo.Ket_Qua_Tran_Dau ADD ngay_tranh_chap datetime2(0) NULL;

IF COL_LENGTH(N'dbo.Ket_Qua_Tran_Dau', N'nguoi_xu_ly_tranh_chap_id') IS NULL
    ALTER TABLE dbo.Ket_Qua_Tran_Dau ADD nguoi_xu_ly_tranh_chap_id bigint NULL;

IF COL_LENGTH(N'dbo.Ket_Qua_Tran_Dau', N'ngay_xu_ly_tranh_chap') IS NULL
    ALTER TABLE dbo.Ket_Qua_Tran_Dau ADD ngay_xu_ly_tranh_chap datetime2(0) NULL;

IF COL_LENGTH(N'dbo.Ket_Qua_Tran_Dau', N'ghi_chu_xu_ly') IS NULL
    ALTER TABLE dbo.Ket_Qua_Tran_Dau ADD ghi_chu_xu_ly nvarchar(1000) NULL;
GO

IF OBJECT_ID(N'dbo.FK_Ket_Qua_Tran_Dau_nguoi_tranh_chap_id', N'F') IS NULL
    ALTER TABLE dbo.Ket_Qua_Tran_Dau WITH CHECK ADD CONSTRAINT FK_Ket_Qua_Tran_Dau_nguoi_tranh_chap_id
        FOREIGN KEY (nguoi_tranh_chap_id) REFERENCES dbo.Nguoi_Dung(id);

IF OBJECT_ID(N'dbo.FK_Ket_Qua_Tran_Dau_nguoi_xu_ly_tranh_chap_id', N'F') IS NULL
    ALTER TABLE dbo.Ket_Qua_Tran_Dau WITH CHECK ADD CONSTRAINT FK_Ket_Qua_Tran_Dau_nguoi_xu_ly_tranh_chap_id
        FOREIGN KEY (nguoi_xu_ly_tranh_chap_id) REFERENCES dbo.Nguoi_Dung(id);
GO
