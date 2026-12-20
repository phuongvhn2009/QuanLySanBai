using System.ComponentModel.DataAnnotations;

namespace QuanLySanBai.ViewModels;

public class VoucherValidationResult
{
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public long VoucherId { get; set; }
    public string MaVoucher { get; set; } = "";
    public string TieuDe { get; set; } = "";
    public string LoaiPhatHanh { get; set; } = "";
    public string LoaiGiam { get; set; } = "";
    public decimal GiaTriGiam { get; set; }
    public decimal? GiamToiDa { get; set; }
    public string BenChiuGiam { get; set; } = "";
    public decimal CourtAmount { get; set; }
    public decimal ServiceAmount { get; set; }
    public decimal OriginalEligibleTotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal RentalDeposit { get; set; }
    public decimal NewTotalDue { get; set; }
    public decimal AdjustedCourtDeposit { get; set; }
    public decimal AdjustedTotalDeposit { get; set; }
    public decimal AdjustedGrandTotal { get; set; }
    public int RemainingQuota { get; set; }
    public int UserRemainingQuota { get; set; }
}

public class VoucherApplyResult
{
    public long VoucherId { get; set; }
    public string MaVoucher { get; set; } = "";
    public decimal DiscountAmount { get; set; }
    public decimal NewTotalDue { get; set; }
    public decimal AdjustedDeposit { get; set; }
    public long LichSuId { get; set; }
}

public class VoucherCardVM
{
    public long VoucherId { get; set; }
    public string MaVoucher { get; set; } = "";
    public string TieuDe { get; set; } = "";
    public string? MoTa { get; set; }
    public string LoaiPhatHanh { get; set; } = "";
    public long? CoSoId { get; set; }
    public string? TenCoSo { get; set; }
    public string LoaiGiam { get; set; } = "";
    public decimal GiaTriGiam { get; set; }
    public decimal? GiamToiDa { get; set; }
    public decimal GiaTriDonToiThieu { get; set; }
    public int SoLuongTong { get; set; }
    public int SoLuongConLai { get; set; }
    public int GioiHanMoiUser { get; set; }
    public int UserRemainingQuota { get; set; }
    public DateTime NgayBatDau { get; set; }
    public DateTime NgayKetThuc { get; set; }
    public bool ChiApDungGioThapDiem { get; set; }
    public TimeOnly? GioThapDiemTu { get; set; }
    public TimeOnly? GioThapDiemDen { get; set; }
    public string BenChiuGiam { get; set; } = "";
    public bool DaLuu { get; set; }
    public decimal? EstimatedDiscount { get; set; }
    public bool EligibleForCurrentContext { get; set; }
    public string? IneligibleReason { get; set; }
}

public class VoucherAdminItemVM
{
    public long Id { get; set; }
    public string MaVoucher { get; set; } = "";
    public string TieuDe { get; set; } = "";
    public string? MoTa { get; set; }
    public long? CoSoId { get; set; }
    public string? TenCoSo { get; set; }
    public string LoaiPhatHanh { get; set; } = "";
    public string LoaiGiam { get; set; } = "";
    public decimal GiaTriGiam { get; set; }
    public decimal? GiamToiDa { get; set; }
    public decimal GiaTriDonToiThieu { get; set; }
    public int SoLuongTong { get; set; }
    public int SoLuongDaDung { get; set; }
    public int ActiveHoldCount { get; set; }
    public int AppliedCount { get; set; }
    public int ReleasedCount { get; set; }
    public int GioiHanMoiUser { get; set; }
    public DateTime NgayBatDau { get; set; }
    public DateTime NgayKetThuc { get; set; }
    public bool ChiApDungGioThapDiem { get; set; }
    public TimeOnly? GioThapDiemTu { get; set; }
    public TimeOnly? GioThapDiemDen { get; set; }
    public bool TrangThai { get; set; }
    public string BenChiuGiam { get; set; } = "";
    public decimal TongTienTroGia { get; set; }
    public DateTime NgayTao { get; set; }
}

public class VoucherForm
{
    public long Id { get; set; }
    public long? FacilityId { get; set; }
    [Required(ErrorMessage = "Vui lòng nhập mã voucher."), StringLength(30, ErrorMessage = "Mã voucher tối đa 30 ký tự.")] public string MaVoucher { get; set; } = "";
    [Required(ErrorMessage = "Vui lòng nhập tiêu đề voucher."), StringLength(150, ErrorMessage = "Tiêu đề tối đa 150 ký tự.")] public string TieuDe { get; set; } = "";
    [StringLength(500)] public string? MoTa { get; set; }
    [StringLength(20)] public string LoaiPhatHanh { get; set; } = "CO_SO";
    [StringLength(20)] public string LoaiGiam { get; set; } = "SO_TIEN";
    public decimal GiaTriGiam { get; set; }
    public decimal? GiamToiDa { get; set; }
    public decimal GiaTriDonToiThieu { get; set; }
    public int SoLuongTong { get; set; } = 50;
    public int GioiHanMoiUser { get; set; } = 1;
    public DateTime NgayBatDau { get; set; }
    public DateTime NgayKetThuc { get; set; }
    public bool ChiApDungGioThapDiem { get; set; }
    public TimeOnly? GioThapDiemTu { get; set; }
    public TimeOnly? GioThapDiemDen { get; set; }
    public bool TrangThai { get; set; } = true;
    [StringLength(20)] public string BenChiuGiam { get; set; } = "CO_SO";
}

public class VoucherUsageRowVM
{
    public long Id { get; set; }
    public long DonDatSanId { get; set; }
    public string MaDatSan { get; set; } = "";
    public string TenKhachHang { get; set; } = "";
    public string SdtKhachHang { get; set; } = "";
    public decimal SoTienGiamThucTe { get; set; }
    public string TrangThai { get; set; } = "";
    public DateTime? NgayApDung { get; set; }
    public DateTime? GiuChoDen { get; set; }
    public DateTime? NgayGiaiToa { get; set; }
}

