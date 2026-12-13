using System.ComponentModel.DataAnnotations;
using QuanLySanBai.Models.Entities;

namespace QuanLySanBai.ViewModels;

public class FacilityOptionVM
{
    public long Id { get; set; }
    public string TenCoSo { get; set; } = "";
}

public class CourtOccupancyRowVM
{
    public long SanId { get; set; }
    public string TenCoSo { get; set; } = "";
    public string TenSan { get; set; } = "";
    public string TenLoaiSan { get; set; } = "";
    public int TongSlotKhaDung { get; set; }
    public int SoSlotDaDat { get; set; }
    public int SoSlotTrong { get; set; }
    public int SoSlotHuy { get; set; }
    public decimal TyLeLapDay { get; set; }
    public decimal DoanhThuSan { get; set; }
}

public class DashboardReportVM
{
    public long? FacilityId { get; set; }
    public string ScopeTitle { get; set; } = "";
    public DateOnly FromDate { get; set; }
    public DateOnly ToDate { get; set; }
    public bool IsAdmin { get; set; }
    public List<FacilityOptionVM> Facilities { get; set; } = [];

    // Nhóm 1: Giá trị đơn phát sinh
    public int ActiveOrderCount { get; set; }
    public int CancelledWithFeeOrderCount { get; set; }
    public int CancelledFreeOrderCount { get; set; }
    public decimal TongTienSan { get; set; }
    public decimal TongTienDichVu { get; set; }
    public decimal TongPhiPhat { get; set; }
    public decimal TongGiamGiaVoucher { get; set; }
    public decimal TongGiaTriDon { get; set; }
    public decimal TongCongNoConPhaiThu { get; set; }

    // Nhóm 2: Tiền thực thu
    public int PaymentTxCount { get; set; }
    public decimal TongTienThucThu { get; set; }
    public decimal TienThuQuaApp { get; set; }
    public decimal TienThuTaiQuay { get; set; }

    // Nhóm 3: Hoàn tiền & Thực thu ròng
    public int RefundTxCount { get; set; }
    public decimal TongTienHoan { get; set; }
    public decimal TienHoanQuaAppVi { get; set; }
    public decimal TienHoanTaiQuay { get; set; }
    public decimal TienHoanChoXuLy { get; set; }
    public decimal ThucThuRong { get; set; }

    // Nhóm 4: Công suất & Hiệu suất sân
    public string OccupancyFormulaText { get; set; } =
        "Tỷ lệ lấp đầy (%) = (Tổng khung giờ đã đặt / Tổng khung giờ mở bán khả dụng đã trừ ngày nghỉ & lịch khóa bảo trì) × 100%";
    public int TongSlotKhaDung { get; set; }
    public int TongSlotDaDat { get; set; }
    public int TongSlotTrong { get; set; }
    public int TongSlotHuy { get; set; }
    public decimal TyLeLapDayPhanTram { get; set; }
    public decimal TongDoanhThuKhungGio { get; set; }
    public List<CourtOccupancyRowVM> CourtRows { get; set; } = [];
}

public class CommissionConfigForm
{
    public long Id { get; set; }
    public long CoSoId { get; set; }

    [Range(typeof(decimal), "0", "100", ParseLimitsInInvariantCulture = true, ErrorMessage = "Tỷ lệ hoa hồng phải từ 0% đến 100%.")]
    public decimal TiLeHoaHong { get; set; }

    [Range(typeof(decimal), "0", "999999999999.99", ParseLimitsInInvariantCulture = true, ErrorMessage = "Phí cố định mỗi đơn không hợp lệ.")]
    public decimal PhiCoDinhMoiDon { get; set; }

    public DateOnly NgayApDung { get; set; }
    public DateOnly? NgayHetHieuLuc { get; set; }
    public bool TrangThai { get; set; } = true;
}

public class CreatePeriodForm
{
    public long CoSoId { get; set; }
    public DateOnly NgayBatDau { get; set; }
    public DateOnly NgayKetThuc { get; set; }
}

public class MarkPeriodPaidForm
{
    public long PeriodId { get; set; }

    [Required, StringLength(20)]
    public string PayoutMethod { get; set; } = "BANK";

    [StringLength(100)]
    public string? MaChuyenKhoan { get; set; }
}

public class CreateAdjustmentForm
{
    public long TargetPeriodId { get; set; }
    public long ChiTietDoiSoatGocId { get; set; }
    public long? HoanTienId { get; set; }
    public decimal SoTienDieuChinh { get; set; }

    [Required(ErrorMessage = "Vui lòng nhập lý do điều chỉnh."), StringLength(1000)]
    public string LyDo { get; set; } = "";
}

public class PeriodSummaryRowVM
{
    public long Id { get; set; }
    public string MaKyDoiSoat { get; set; } = "";
    public long CoSoId { get; set; }
    public string TenCoSo { get; set; } = "";
    public DateOnly NgayBatDau { get; set; }
    public DateOnly NgayKetThuc { get; set; }
    public decimal TongDoanhThuApp { get; set; }
    public decimal TongDoanhThuTaiQuay { get; set; }
    public decimal TongTienHoanApp { get; set; }
    public decimal TongVoucherSanTroGia { get; set; }
    public decimal TongPhiHoaHong { get; set; }
    public decimal SoTienThucChuyen { get; set; }
    public string TrangThai { get; set; } = "DANG_LAP";
    public int SoLuongDon { get; set; }
    public decimal TongDieuChinh { get; set; }
    public DateTime? NgayChot { get; set; }
    public DateTime? NgayThanhToan { get; set; }
    public string? NguoiChot { get; set; }
    public string? MaChuyenKhoan { get; set; }
}

public class ReconciliationIndexVM
{
    public long? FacilityId { get; set; }
    public bool IsAdmin { get; set; }
    public List<FacilityOptionVM> Facilities { get; set; } = [];
    public List<CauHinhHoaHong> CommissionConfigs { get; set; } = [];
    public List<PeriodSummaryRowVM> Periods { get; set; } = [];
}

public class UnadjustedRefundCandidateVM
{
    public long HoanTienId { get; set; }
    public string MaHoanTien { get; set; } = "";
    public long DonDatSanId { get; set; }
    public string MaDatSan { get; set; } = "";
    public long ChiTietDoiSoatGocId { get; set; }
    public string MaKyGoc { get; set; } = "";
    public decimal SoTienHoan { get; set; }
    public string PhuongThuc { get; set; } = "";
    public DateTime NgayHoan { get; set; }
    public string LyDo { get; set; } = "";
}

public class ClosedOrderLineCandidateVM
{
    public long ChiTietDoiSoatGocId { get; set; }
    public long DonDatSanId { get; set; }
    public string MaDatSan { get; set; } = "";
    public string MaKyGoc { get; set; } = "";
    public decimal SoTienQuyetToan { get; set; }
}

public class ReconciliationPeriodDetailVM
{
    public KyDoiSoat Period { get; set; } = null!;
    public bool IsAdmin { get; set; }
    public List<ChiTietDoiSoatDon> OrderLines { get; set; } = [];
    public List<DieuChinhDoiSoat> Adjustments { get; set; } = [];
    public decimal TongQuyetToanDon { get; set; }
    public decimal TongDieuChinh { get; set; }
    public List<UnadjustedRefundCandidateVM> PendingPostSettlementRefunds { get; set; } = [];
    public List<ClosedOrderLineCandidateVM> ClosedOrderCandidates { get; set; } = [];
}
