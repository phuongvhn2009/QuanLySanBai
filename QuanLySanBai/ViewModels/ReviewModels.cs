using System.ComponentModel.DataAnnotations;

namespace QuanLySanBai.ViewModels;

public class CreateReviewInput
{
    public long OrderId { get; set; }

    [Range(1, 5, ErrorMessage = "Vui lòng chọn số sao từ 1 đến 5.")]
    public byte SoSao { get; set; }

    [Range(1, 5, ErrorMessage = "Điểm mặt sân phải từ 1 đến 5.")]
    public byte? DiemMatSan { get; set; }

    [Range(1, 5, ErrorMessage = "Điểm dịch vụ phải từ 1 đến 5.")]
    public byte? DiemDichVu { get; set; }

    [Range(1, 5, ErrorMessage = "Điểm tiện ích phải từ 1 đến 5.")]
    public byte? DiemTienIch { get; set; }

    [Required(ErrorMessage = "Vui lòng nhập nội dung nhận xét.")]
    [StringLength(1000, MinimumLength = 10, ErrorMessage = "Nhận xét phải có từ 10 đến 1.000 ký tự.")]
    public string NhanXet { get; set; } = "";
}

public class UpdateReviewInput
{
    public long ReviewId { get; set; }
    public long OrderId { get; set; }

    [Range(1, 5, ErrorMessage = "Vui lòng chọn số sao từ 1 đến 5.")]
    public byte SoSao { get; set; }

    [Range(1, 5, ErrorMessage = "Điểm mặt sân phải từ 1 đến 5.")]
    public byte? DiemMatSan { get; set; }

    [Range(1, 5, ErrorMessage = "Điểm dịch vụ phải từ 1 đến 5.")]
    public byte? DiemDichVu { get; set; }

    [Range(1, 5, ErrorMessage = "Điểm tiện ích phải từ 1 đến 5.")]
    public byte? DiemTienIch { get; set; }

    [Required(ErrorMessage = "Vui lòng nhập nội dung nhận xét.")]
    [StringLength(1000, MinimumLength = 10, ErrorMessage = "Nhận xét phải có từ 10 đến 1.000 ký tự.")]
    public string NhanXet { get; set; } = "";
}

public class ReviewDetailVM
{
    public long Id { get; set; }
    public long DonDatSanId { get; set; }
    public string MaDatSan { get; set; } = "";
    public long? NguoiDungId { get; set; }
    public long CoSoId { get; set; }
    public string TenCoSo { get; set; } = "";
    public long? SanId { get; set; }
    public string TenSan { get; set; } = "";
    public string MaskedAuthorName { get; set; } = "";
    public string AuthorInitial { get; set; } = "K";
    public byte SoSao { get; set; }
    public byte? DiemMatSan { get; set; }
    public byte? DiemDichVu { get; set; }
    public byte? DiemTienIch { get; set; }
    public string NhanXet { get; set; } = "";
    public string? PhanHoiChuSan { get; set; }
    public DateTime? NgayPhanHoi { get; set; }
    public bool DaAn { get; set; }
    public DateTime NgayTao { get; set; }
    public DateTime NgayCapNhat { get; set; }
    public DateTime EditDeadline { get; set; }
    public bool CanEdit { get; set; }
    public int RemainingEditDays { get; set; }
}

public class CanReviewResult
{
    public bool HasOrder { get; set; }
    public bool CanCreate { get; set; }
    public bool CanEdit { get; set; }
    public string? BlockedReason { get; set; }
    public DateTime? EditDeadline { get; set; }
    public int RemainingEditDays { get; set; }
    public DateTime ServerNow { get; set; }
    public ReviewDetailVM? ExistingReview { get; set; }
}

public class RatingBreakdownItem
{
    public int Star { get; set; }
    public int Count { get; set; }
    public int Percentage { get; set; }
}

public class FacilityReviewsPageVM
{
    public long CoSoId { get; set; }
    public string TenCoSo { get; set; } = "";
    public long? SanId { get; set; }
    public decimal DiemTrungBinh { get; set; }
    public int SoLuotDanhGia { get; set; }
    public int? SelectedStar { get; set; }
    public int CurrentPage { get; set; }
    public int TotalPages { get; set; }
    public int TotalFilteredCount { get; set; }
    public List<RatingBreakdownItem> Breakdown { get; set; } = [];
    public List<ReviewDetailVM> Items { get; set; } = [];
}

public class ReviewManageItemVM
{
    public long Id { get; set; }
    public long DonDatSanId { get; set; }
    public string MaDatSan { get; set; } = "";
    public long CoSoId { get; set; }
    public string TenCoSo { get; set; } = "";
    public long? SanId { get; set; }
    public string TenSan { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string CustomerPhone { get; set; } = "";
    public byte SoSao { get; set; }
    public byte? DiemMatSan { get; set; }
    public byte? DiemDichVu { get; set; }
    public byte? DiemTienIch { get; set; }
    public string NhanXet { get; set; } = "";
    public string? PhanHoiChuSan { get; set; }
    public DateTime? NgayPhanHoi { get; set; }
    public string? NguoiPhanHoiName { get; set; }
    public bool DaAn { get; set; }
    public DateTime NgayTao { get; set; }
    public DateTime NgayCapNhat { get; set; }
}

