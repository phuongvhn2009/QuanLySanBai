using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using QuanLySanBai.Models.Entities;

namespace QuanLySanBai.Data;

public partial class QuanLySanBaiContext
{
    public virtual DbSet<NhatKyWebhook> NhatKyWebhooks { get; set; } = null!;
    public virtual DbSet<HinhAnhSan> HinhAnhSans { get; set; } = null!;

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DonDatSan>().Property(d => d.RowVersion).IsRowVersion().HasColumnName("row_version");
        modelBuilder.Entity<PhongGhepTran>().Property(p => p.RowVersion).IsRowVersion().HasColumnName("row_version");

        modelBuilder.Entity<DongGopPhong>(entity =>
        {
            entity.Property(e => e.GiaoDichViId).HasColumnName("giao_dich_vi_id");
            entity.Property(e => e.GiaoDichViNhanId).HasColumnName("giao_dich_vi_nhan_id");
            entity.Property(e => e.NguoiDoiChieuId).HasColumnName("nguoi_doi_chieu_id");
            entity.Property(e => e.NgayDoiChieu).HasPrecision(0).HasColumnName("ngay_doi_chieu");

            entity.HasIndex(e => e.GiaoDichViId, "UX_Dong_Gop_Phong_giao_dich_vi_id")
                .IsUnique()
                .HasFilter("([giao_dich_vi_id] IS NOT NULL)");
            entity.HasIndex(e => e.GiaoDichViNhanId, "UX_Dong_Gop_Phong_giao_dich_vi_nhan_id")
                .IsUnique()
                .HasFilter("([giao_dich_vi_nhan_id] IS NOT NULL)");

            entity.HasOne(e => e.GiaoDichVi)
                .WithMany()
                .HasForeignKey(e => e.GiaoDichViId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_Dong_Gop_Phong_giao_dich_vi_id");

            entity.HasOne(e => e.GiaoDichViNhan)
                .WithMany()
                .HasForeignKey(e => e.GiaoDichViNhanId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_Dong_Gop_Phong_giao_dich_vi_nhan_id");

            entity.HasOne(e => e.NguoiDoiChieu)
                .WithMany()
                .HasForeignKey(e => e.NguoiDoiChieuId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_Dong_Gop_Phong_nguoi_doi_chieu_id");
        });

        modelBuilder.Entity<KetQuaTranDau>(entity =>
        {
            entity.Property(e => e.LyDoTranhChap).HasMaxLength(1000).HasColumnName("ly_do_tranh_chap");
            entity.Property(e => e.NguoiTranhChapId).HasColumnName("nguoi_tranh_chap_id");
            entity.Property(e => e.NgayTranhChap).HasPrecision(0).HasColumnName("ngay_tranh_chap");
            entity.Property(e => e.NguoiXuLyTranhChapId).HasColumnName("nguoi_xu_ly_tranh_chap_id");
            entity.Property(e => e.NgayXuLyTranhChap).HasPrecision(0).HasColumnName("ngay_xu_ly_tranh_chap");
            entity.Property(e => e.GhiChuXuLy).HasMaxLength(1000).HasColumnName("ghi_chu_xu_ly");

            entity.HasOne(e => e.NguoiTranhChap)
                .WithMany()
                .HasForeignKey(e => e.NguoiTranhChapId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_Ket_Qua_Tran_Dau_nguoi_tranh_chap_id");

            entity.HasOne(e => e.NguoiXuLyTranhChap)
                .WithMany()
                .HasForeignKey(e => e.NguoiXuLyTranhChapId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_Ket_Qua_Tran_Dau_nguoi_xu_ly_tranh_chap_id");
        });

        modelBuilder.Entity<ThanhToanDon>(entity =>
        {
            entity.Property(e => e.SoTienKhachDua).HasColumnType("decimal(18, 2)").HasColumnName("so_tien_khach_dua");
            entity.Property(e => e.TienThua).HasColumnType("decimal(18, 2)").HasColumnName("tien_thua");
        });

        modelBuilder.Entity<GiaoDichCongThanhToan>(entity =>
        {
            entity.Property(e => e.DonDatSanId).HasColumnName("don_dat_san_id");
            entity.Property(e => e.ThoiGianHetHanQr).HasPrecision(0).HasColumnName("thoi_gian_het_han_qr");
            entity.Property(e => e.NoiDungChuyenKhoan).HasMaxLength(200).HasColumnName("noi_dung_chuyen_khoan");
            entity.Property(e => e.SepayTransactionId).HasColumnName("sepay_transaction_id");

            entity.HasIndex(e => e.DonDatSanId, "IX_Giao_Dich_Cong_Thanh_Toan_don_dat_san_id")
                .HasFilter("([don_dat_san_id] IS NOT NULL)");

            entity.HasIndex(e => e.SepayTransactionId, "UX_Giao_Dich_Cong_Thanh_Toan_sepay_transaction_id")
                .IsUnique()
                .HasFilter("([sepay_transaction_id] IS NOT NULL)");

            entity.HasOne(e => e.DonDatSan)
                .WithMany(d => d.GiaoDichCongThanhToans)
                .HasForeignKey(e => e.DonDatSanId)
                .HasConstraintName("FK_Giao_Dich_Cong_Thanh_Toan_don_dat_san_id");
        });

        modelBuilder.Entity<NhatKyWebhook>(entity =>
        {
            entity.ToTable("Nhat_Ky_Webhook");
            entity.HasKey(e => e.Id).HasName("PK_Nhat_Ky_Webhook");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.CongThanhToan).HasMaxLength(30).HasColumnName("cong_thanh_toan");
            entity.Property(e => e.SepayTransactionId).HasColumnName("sepay_transaction_id");
            entity.Property(e => e.MaThanhToan).HasMaxLength(100).HasColumnName("ma_thanh_toan");
            entity.Property(e => e.GiaoDichCongId).HasColumnName("giao_dich_cong_id");
            entity.Property(e => e.LoaiChuyenTien).HasMaxLength(20).HasColumnName("loai_chuyen_tien");
            entity.Property(e => e.SoTaiKhoanNhan).HasMaxLength(50).HasColumnName("so_tai_khoan_nhan");
            entity.Property(e => e.SoTien).HasColumnType("decimal(18, 2)").HasColumnName("so_tien");
            entity.Property(e => e.NoiDung).HasColumnName("noi_dung");
            entity.Property(e => e.TrangThaiXuLy).HasMaxLength(50).HasColumnName("trang_thai_xu_ly");
            entity.Property(e => e.GhiChu).HasMaxLength(500).HasColumnName("ghi_chu");
            entity.Property(e => e.DuLieuGoc).HasColumnName("du_lieu_goc");
            entity.Property(e => e.NgayTao).HasColumnName("ngay_tao")
                .HasDefaultValueSql("(dateadd(hour,(7),sysutcdatetime()))", "DF_Nhat_Ky_Webhook_ngay_tao");

            entity.HasIndex(e => e.SepayTransactionId, "IX_Nhat_Ky_Webhook_sepay_transaction_id")
                .HasFilter("([sepay_transaction_id] IS NOT NULL)");
            entity.HasIndex(e => e.NgayTao, "IX_Nhat_Ky_Webhook_ngay_tao");

            entity.HasOne(e => e.GiaoDichCong)
                .WithMany(g => g.NhatKyWebhooks)
                .HasForeignKey(e => e.GiaoDichCongId)
                .HasConstraintName("FK_Nhat_Ky_Webhook_giao_dich_cong_id");
        });

        modelBuilder.Entity<HinhAnhSan>(entity =>
        {
            entity.ToTable("Hinh_Anh_San");
            entity.HasKey(e => e.Id).HasName("PK_Hinh_Anh_San");

            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.SanId).HasColumnName("san_id");
            entity.Property(e => e.DuongDan).HasMaxLength(500).HasColumnName("duong_dan");
            entity.Property(e => e.LaAnhDaiDien).HasColumnName("la_anh_dai_dien");
            entity.Property(e => e.ThuTuHienThi).HasColumnName("thu_tu_hien_thi");
            entity.Property(e => e.NgayTao).HasPrecision(0).HasColumnName("ngay_tao")
                .HasDefaultValueSql("(dateadd(hour,(7),sysutcdatetime()))", "DF_Hinh_Anh_San_ngay_tao");
            entity.Property(e => e.NgayCapNhat).HasPrecision(0).HasColumnName("ngay_cap_nhat")
                .HasDefaultValueSql("(dateadd(hour,(7),sysutcdatetime()))", "DF_Hinh_Anh_San_ngay_cap_nhat");

            entity.HasIndex(e => new { e.SanId, e.LaAnhDaiDien, e.ThuTuHienThi, e.Id }, "IX_Hinh_Anh_San_san_id_thu_tu");
            entity.HasIndex(e => e.SanId, "UX_Hinh_Anh_San_san_id_dai_dien")
                .IsUnique()
                .HasFilter("([la_anh_dai_dien]=(1))");

            entity.HasOne(e => e.San)
                .WithMany(s => s.HinhAnhSans)
                .HasForeignKey(e => e.SanId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_Hinh_Anh_San_san_id");
        });

        modelBuilder.Entity<ThongBao>(entity =>
        {
            entity.Property(e => e.DuongDanDieuHuong)
                .HasMaxLength(500)
                .HasColumnName("duong_dan_dieu_huong");

            entity.Property(e => e.KhoaChongLap)
                .HasMaxLength(150)
                .HasColumnName("khoa_chong_lap");

            entity.HasIndex(e => new { e.NguoiDungId, e.NgayTao }, "IX_Thong_Bao_nguoi_dung_id_ngay_tao")
                .IsDescending(false, true);

            entity.HasIndex(e => e.KhoaChongLap, "UX_Thong_Bao_khoa_chong_lap")
                .IsUnique()
                .HasFilter("([khoa_chong_lap] IS NOT NULL)");
        });

        modelBuilder.Entity<LichDatCoDinh>(entity =>
        {
            entity.Property(e => e.MaNhom).HasMaxLength(64).HasColumnName("ma_nhom");
            entity.Property(e => e.NguoiTaoId).HasColumnName("nguoi_tao_id");
            entity.Property(e => e.GhiChu).HasMaxLength(500).HasColumnName("ghi_chu");
            entity.Property(e => e.KhoaChongLap).HasMaxLength(150).HasColumnName("khoa_chong_lap");

            entity.HasIndex(e => e.MaNhom, "IX_Lich_Dat_Co_Dinh_ma_nhom")
                .HasFilter("([ma_nhom] IS NOT NULL)");
            entity.HasIndex(e => e.KhoaChongLap, "UX_Lich_Dat_Co_Dinh_khoa_chong_lap")
                .IsUnique()
                .HasFilter("([khoa_chong_lap] IS NOT NULL)");
        });

        modelBuilder.Entity<ChiTietDatSan>(entity =>
        {
            entity.Property(e => e.KhoaChongLap).HasMaxLength(150).HasColumnName("khoa_chong_lap");
            entity.Property(e => e.MaNhomCoDinh).HasMaxLength(64).HasColumnName("ma_nhom_co_dinh");

            entity.HasIndex(e => e.KhoaChongLap, "UX_Chi_Tiet_Dat_San_khoa_chong_lap")
                .IsUnique()
                .HasFilter("([khoa_chong_lap] IS NOT NULL AND [trang_thai_slot]<>N'HET_HAN')");
            entity.HasIndex(e => e.MaNhomCoDinh, "IX_Chi_Tiet_Dat_San_ma_nhom_co_dinh")
                .HasFilter("([ma_nhom_co_dinh] IS NOT NULL)");
        });

        modelBuilder.Entity<CoSo>(entity =>
        {
            entity.Property(e => e.DiemDanhGiaTrungBinh)
                .HasColumnType("decimal(3, 2)")
                .HasDefaultValue(0.00m)
                .HasColumnName("diem_danh_gia_trung_binh");
            entity.Property(e => e.SoLuotDanhGia)
                .HasDefaultValue(0)
                .HasColumnName("so_luot_danh_gia");
        });

        modelBuilder.Entity<San>(entity =>
        {
            entity.Property(e => e.DiemDanhGiaTrungBinh)
                .HasColumnType("decimal(3, 2)")
                .HasDefaultValue(0.00m)
                .HasColumnName("diem_danh_gia_trung_binh");
            entity.Property(e => e.SoLuotDanhGia)
                .HasDefaultValue(0)
                .HasColumnName("so_luot_danh_gia");
        });

        modelBuilder.Entity<DanhGiaCoSo>(entity =>
        {
            entity.Property(e => e.NguoiDungId).HasColumnName("nguoi_dung_id");
            entity.Property(e => e.CoSoId).HasColumnName("co_so_id");
            entity.Property(e => e.SanId).HasColumnName("san_id");
            entity.Property(e => e.DiemMatSan).HasColumnName("diem_mat_san");
            entity.Property(e => e.DiemDichVu).HasColumnName("diem_dich_vu");
            entity.Property(e => e.DiemTienIch).HasColumnName("diem_tien_ich");
            entity.Property(e => e.DaAn).HasDefaultValue(false).HasColumnName("da_an");
            entity.Property(e => e.NguoiPhanHoiId).HasColumnName("nguoi_phan_hoi_id");

            entity.HasIndex(e => new { e.CoSoId, e.DaAn, e.NgayTao }, "IX_Danh_Gia_Co_So_co_so_id_da_an_ngay_tao")
                .IsDescending(false, false, true);
            entity.HasIndex(e => new { e.SanId, e.DaAn }, "IX_Danh_Gia_Co_So_san_id_da_an")
                .HasFilter("([san_id] IS NOT NULL)");

            entity.HasOne(d => d.NguoiDung)
                .WithMany()
                .HasForeignKey(d => d.NguoiDungId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_Danh_Gia_Co_So_nguoi_dung_id");

            entity.HasOne(d => d.CoSo)
                .WithMany(c => c.DanhGiaCoSos)
                .HasForeignKey(d => d.CoSoId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_Danh_Gia_Co_So_co_so_id");

            entity.HasOne(d => d.San)
                .WithMany(s => s.DanhGiaCoSos)
                .HasForeignKey(d => d.SanId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_Danh_Gia_Co_So_san_id");

            entity.HasOne(d => d.NguoiPhanHoi)
                .WithMany()
                .HasForeignKey(d => d.NguoiPhanHoiId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_Danh_Gia_Co_So_nguoi_phan_hoi_id");
        });

        modelBuilder.Entity<DichVu>(entity =>
        {
            entity.Property(e => e.HinhThucTinh)
                .HasMaxLength(20)
                .HasDefaultValue("THEO_LUOT")
                .HasColumnName("hinh_thuc_tinh");
            entity.Property(e => e.SoLuongTonKho).HasColumnName("so_luong_ton_kho");
            entity.Property(e => e.TienCocDo)
                .HasColumnType("decimal(14, 2)")
                .HasDefaultValue(0.00m)
                .HasColumnName("tien_coc_do");
            entity.Property(e => e.MoTa)
                .HasMaxLength(500)
                .HasColumnName("mo_ta");
            entity.Property(e => e.NgayTao)
                .HasPrecision(0)
                .HasColumnName("ngay_tao");
            entity.Property(e => e.NgayCapNhat)
                .HasPrecision(0)
                .HasColumnName("ngay_cap_nhat");

            entity.HasIndex(e => new { e.CoSoId, e.DangKinhDoanh, e.ConHang }, "IX_Dich_Vu_co_so_id_kinh_doanh");
        });

        modelBuilder.Entity<ChiTietDichVuDon>(entity =>
        {
            // BẪY 1: Bảo vệ PERSISTED computed column thanh_tien để EF Core không bao giờ gán giá trị
            var thanhTienProp = entity.Property(e => e.ThanhTien).ValueGeneratedOnAddOrUpdate();
            thanhTienProp.Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
            thanhTienProp.Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);

            entity.Property(e => e.TenDichVuSnapshot).HasMaxLength(100).HasColumnName("ten_dich_vu_snapshot");
            entity.Property(e => e.LoaiDichVuSnapshot).HasMaxLength(50).HasColumnName("loai_dich_vu_snapshot");
            entity.Property(e => e.DonViTinhSnapshot).HasMaxLength(30).HasColumnName("don_vi_tinh_snapshot");
            entity.Property(e => e.HinhThucTinh).HasMaxLength(20).HasDefaultValue("THEO_LUOT").HasColumnName("hinh_thuc_tinh");
            entity.Property(e => e.DonGiaGoc).HasColumnType("decimal(14, 2)").HasDefaultValue(0.00m).HasColumnName("don_gia_goc");
            entity.Property(e => e.SoGioApDung).HasColumnType("decimal(6, 2)").HasDefaultValue(1.00m).HasColumnName("so_gio_ap_dung");
            entity.Property(e => e.TienCocDoDonVi).HasColumnType("decimal(14, 2)").HasDefaultValue(0.00m).HasColumnName("tien_coc_do_don_vi");
            entity.Property(e => e.TongCocDo).HasColumnType("decimal(14, 2)").HasDefaultValue(0.00m).HasColumnName("tong_coc_do");
            entity.Property(e => e.NguonThem).HasMaxLength(20).HasDefaultValue("ONLINE").HasColumnName("nguon_them");
            entity.Property(e => e.TrangThaiThuHoi).HasMaxLength(30).HasDefaultValue("CHUA_BAN_GIAO").HasColumnName("trang_thai_thu_hoi");
            entity.Property(e => e.NguoiThemId).HasColumnName("nguoi_them_id");
            entity.Property(e => e.NgayTao).HasPrecision(0).HasColumnName("ngay_tao");
            entity.Property(e => e.NgayCapNhat).HasPrecision(0).HasColumnName("ngay_cap_nhat");

            entity.HasIndex(e => new { e.DonDatSanId, e.DichVuId }, "IX_Chi_Tiet_Dich_Vu_Don_don_dat_san_id_dich_vu_id");

            entity.HasOne(e => e.NguoiThem)
                .WithMany()
                .HasForeignKey(e => e.NguoiThemId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_Chi_Tiet_Dich_Vu_Don_nguoi_them_id");
        });

        modelBuilder.Entity<DonDatSan>(entity =>
        {
            entity.Property(e => e.TongTienCocDo).HasColumnType("decimal(14, 2)").HasDefaultValue(0.00m).HasColumnName("tong_tien_coc_do");
            entity.Property(e => e.TienCocDoDaThu).HasColumnType("decimal(14, 2)").HasDefaultValue(0.00m).HasColumnName("tien_coc_do_da_thu");
            entity.Property(e => e.TienCocDoDaHoan).HasColumnType("decimal(14, 2)").HasDefaultValue(0.00m).HasColumnName("tien_coc_do_da_hoan");
            entity.Property(e => e.TrangThaiCocDo).HasMaxLength(30).HasDefaultValue("KHONG_CO").HasColumnName("trang_thai_coc_do");

            entity.Property(e => e.VoucherIdSnapshot).HasColumnName("voucher_id_snapshot");
            entity.Property(e => e.MaVoucherSnapshot).HasMaxLength(30).HasColumnName("ma_voucher_snapshot");
            entity.Property(e => e.LoaiGiamSnapshot).HasMaxLength(20).HasColumnName("loai_giam_snapshot");
            entity.Property(e => e.GiaTriGiamSnapshot).HasColumnType("decimal(14, 2)").HasColumnName("gia_tri_giam_snapshot");
            entity.Property(e => e.BenChiuGiamSnapshot).HasMaxLength(20).HasColumnName("ben_chiu_giam_snapshot");

            entity.HasOne(e => e.VoucherSnapshot)
                .WithMany()
                .HasForeignKey(e => e.VoucherIdSnapshot)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_Don_Dat_San_voucher_id_snapshot");
        });

        modelBuilder.Entity<Voucher>(entity =>
        {
            entity.Property(e => e.MoTa).HasMaxLength(500).HasColumnName("mo_ta");
            entity.Property(e => e.GioThapDiemTu).HasPrecision(0).HasColumnName("gio_thap_diem_tu");
            entity.Property(e => e.GioThapDiemDen).HasPrecision(0).HasColumnName("gio_thap_diem_den");
            entity.Property(e => e.NguoiTaoId).HasColumnName("nguoi_tao_id");

            entity.HasOne(e => e.NguoiTao)
                .WithMany()
                .HasForeignKey(e => e.NguoiTaoId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_Voucher_nguoi_tao_id");
        });

        modelBuilder.Entity<LichSuDungVoucher>(entity =>
        {
            entity.HasIndex(e => new { e.VoucherId, e.TrangThai }, "IX_Lich_Su_Dung_Voucher_Quota");
            entity.HasIndex(e => e.GiuChoDen, "IX_Lich_Su_Dung_Voucher_GiuChoHetHan")
                .HasFilter("([trang_thai]=N'GIU_CHO')");
        });

        modelBuilder.Entity<VoucherNguoiDung>(entity =>
        {
            entity.HasIndex(e => new { e.NguoiDungId, e.VoucherId }, "UX_Voucher_Nguoi_Dung_Unique")
                .IsUnique();
        });

        // Keep scaffold-generated files untouched. SQL OUTPUT is incompatible with these triggers.
        foreach (var entity in modelBuilder.Model.GetEntityTypes().Where(e => e.GetDeclaredTriggers().Any()))
            entity.UseSqlOutputClause(false);
    }
}
