-- Additive update for X04 (Facility Reviews & Ratings, Moderation & Rating Cache).
-- Safe to run multiple times on an existing database.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'dbo.Danh_Gia_Co_So', N'nguoi_dung_id') IS NULL
    ALTER TABLE dbo.Danh_Gia_Co_So ADD nguoi_dung_id bigint NULL;

IF COL_LENGTH(N'dbo.Danh_Gia_Co_So', N'co_so_id') IS NULL
    ALTER TABLE dbo.Danh_Gia_Co_So ADD co_so_id bigint NULL;

IF COL_LENGTH(N'dbo.Danh_Gia_Co_So', N'san_id') IS NULL
    ALTER TABLE dbo.Danh_Gia_Co_So ADD san_id bigint NULL;

IF COL_LENGTH(N'dbo.Danh_Gia_Co_So', N'diem_mat_san') IS NULL
    ALTER TABLE dbo.Danh_Gia_Co_So ADD diem_mat_san tinyint NULL;

IF COL_LENGTH(N'dbo.Danh_Gia_Co_So', N'diem_dich_vu') IS NULL
    ALTER TABLE dbo.Danh_Gia_Co_So ADD diem_dich_vu tinyint NULL;

IF COL_LENGTH(N'dbo.Danh_Gia_Co_So', N'diem_tien_ich') IS NULL
    ALTER TABLE dbo.Danh_Gia_Co_So ADD diem_tien_ich tinyint NULL;

IF COL_LENGTH(N'dbo.Danh_Gia_Co_So', N'da_an') IS NULL
    ALTER TABLE dbo.Danh_Gia_Co_So ADD da_an bit NOT NULL CONSTRAINT [DF_Danh_Gia_Co_So_da_an] DEFAULT (0);

IF COL_LENGTH(N'dbo.Danh_Gia_Co_So', N'nguoi_phan_hoi_id') IS NULL
    ALTER TABLE dbo.Danh_Gia_Co_So ADD nguoi_phan_hoi_id bigint NULL;

IF COL_LENGTH(N'dbo.Co_So', N'diem_danh_gia_trung_binh') IS NULL
    ALTER TABLE dbo.Co_So ADD diem_danh_gia_trung_binh decimal(3,2) NOT NULL CONSTRAINT [DF_Co_So_diem_danh_gia_trung_binh] DEFAULT (0.00);

IF COL_LENGTH(N'dbo.Co_So', N'so_luot_danh_gia') IS NULL
    ALTER TABLE dbo.Co_So ADD so_luot_danh_gia int NOT NULL CONSTRAINT [DF_Co_So_so_luot_danh_gia] DEFAULT (0);

IF COL_LENGTH(N'dbo.San', N'diem_danh_gia_trung_binh') IS NULL
    ALTER TABLE dbo.San ADD diem_danh_gia_trung_binh decimal(3,2) NOT NULL CONSTRAINT [DF_San_diem_danh_gia_trung_binh] DEFAULT (0.00);

IF COL_LENGTH(N'dbo.San', N'so_luot_danh_gia') IS NULL
    ALTER TABLE dbo.San ADD so_luot_danh_gia int NOT NULL CONSTRAINT [DF_San_so_luot_danh_gia] DEFAULT (0);
GO

-- Backfill legacy rows if any exist
UPDATE dg
SET dg.nguoi_dung_id = COALESCE(dg.nguoi_dung_id, d.nguoi_dung_id),
    dg.co_so_id = COALESCE(dg.co_so_id, d.co_so_id),
    dg.san_id = COALESCE(dg.san_id, (
        SELECT TOP 1 c.san_id
        FROM dbo.Chi_Tiet_Dat_San c
        WHERE c.don_dat_san_id = dg.don_dat_san_id
          AND c.trang_thai_slot NOT IN (N'DA_DOI', N'DA_HUY')
        ORDER BY c.id DESC
    ))
FROM dbo.Danh_Gia_Co_So dg
JOIN dbo.Don_Dat_San d ON d.id = dg.don_dat_san_id
WHERE dg.nguoi_dung_id IS NULL OR dg.co_so_id IS NULL OR dg.san_id IS NULL;
GO

IF OBJECT_ID(N'dbo.CK_Danh_Gia_Co_So_DiemMatSan', N'C') IS NULL
    ALTER TABLE dbo.Danh_Gia_Co_So WITH CHECK ADD CONSTRAINT [CK_Danh_Gia_Co_So_DiemMatSan]
        CHECK (diem_mat_san IS NULL OR diem_mat_san BETWEEN 1 AND 5);

IF OBJECT_ID(N'dbo.CK_Danh_Gia_Co_So_DiemDichVu', N'C') IS NULL
    ALTER TABLE dbo.Danh_Gia_Co_So WITH CHECK ADD CONSTRAINT [CK_Danh_Gia_Co_So_DiemDichVu]
        CHECK (diem_dich_vu IS NULL OR diem_dich_vu BETWEEN 1 AND 5);

IF OBJECT_ID(N'dbo.CK_Danh_Gia_Co_So_DiemTienIch', N'C') IS NULL
    ALTER TABLE dbo.Danh_Gia_Co_So WITH CHECK ADD CONSTRAINT [CK_Danh_Gia_Co_So_DiemTienIch]
        CHECK (diem_tien_ich IS NULL OR diem_tien_ich BETWEEN 1 AND 5);

IF OBJECT_ID(N'dbo.FK_Danh_Gia_Co_So_nguoi_dung_id', N'F') IS NULL
    ALTER TABLE dbo.Danh_Gia_Co_So WITH CHECK ADD CONSTRAINT [FK_Danh_Gia_Co_So_nguoi_dung_id]
        FOREIGN KEY (nguoi_dung_id) REFERENCES dbo.Nguoi_Dung(id);

IF OBJECT_ID(N'dbo.FK_Danh_Gia_Co_So_co_so_id', N'F') IS NULL
    ALTER TABLE dbo.Danh_Gia_Co_So WITH CHECK ADD CONSTRAINT [FK_Danh_Gia_Co_So_co_so_id]
        FOREIGN KEY (co_so_id) REFERENCES dbo.Co_So(id);

IF OBJECT_ID(N'dbo.FK_Danh_Gia_Co_So_san_id', N'F') IS NULL
    ALTER TABLE dbo.Danh_Gia_Co_So WITH CHECK ADD CONSTRAINT [FK_Danh_Gia_Co_So_san_id]
        FOREIGN KEY (san_id) REFERENCES dbo.San(id);

IF OBJECT_ID(N'dbo.FK_Danh_Gia_Co_So_nguoi_phan_hoi_id', N'F') IS NULL
    ALTER TABLE dbo.Danh_Gia_Co_So WITH CHECK ADD CONSTRAINT [FK_Danh_Gia_Co_So_nguoi_phan_hoi_id]
        FOREIGN KEY (nguoi_phan_hoi_id) REFERENCES dbo.Nguoi_Dung(id);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Danh_Gia_Co_So_don_dat_san_id' AND object_id = OBJECT_ID(N'dbo.Danh_Gia_Co_So'))
    CREATE UNIQUE INDEX [UX_Danh_Gia_Co_So_don_dat_san_id] ON dbo.Danh_Gia_Co_So (don_dat_san_id);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Danh_Gia_Co_So_co_so_id_da_an_ngay_tao' AND object_id = OBJECT_ID(N'dbo.Danh_Gia_Co_So'))
    CREATE INDEX [IX_Danh_Gia_Co_So_co_so_id_da_an_ngay_tao] ON dbo.Danh_Gia_Co_So (co_so_id, da_an, ngay_tao DESC) INCLUDE (san_id, so_sao, nguoi_dung_id);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Danh_Gia_Co_So_san_id_da_an' AND object_id = OBJECT_ID(N'dbo.Danh_Gia_Co_So'))
    CREATE INDEX [IX_Danh_Gia_Co_So_san_id_da_an] ON dbo.Danh_Gia_Co_So (san_id, da_an) WHERE san_id IS NOT NULL;
GO

