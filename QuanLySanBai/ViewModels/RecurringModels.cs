using System.ComponentModel.DataAnnotations;
using QuanLySanBai.Models.Entities;

namespace QuanLySanBai.ViewModels;

public class RecurringRuleInput
{
    public long FacilityId { get; set; }
    [Required(ErrorMessage = "Vui lòng chọn sân thi đấu.")]
    public long CourtId { get; set; }
    [Required(ErrorMessage = "Vui lòng chọn khung giờ.")]
    public int SlotId { get; set; }
    [Required(ErrorMessage = "Vui lòng chọn ngày bắt đầu.")]
    public DateOnly StartDate { get; set; }
    [Required(ErrorMessage = "Vui lòng chọn ngày kết thúc.")]
    public DateOnly EndDate { get; set; }
    public List<int> DaysOfWeek { get; set; } = [];
    [RegularExpression(@"^0[0-9]{9}$", ErrorMessage = "Số điện thoại gồm 10 chữ số, bắt đầu bằng 0."), StringLength(20, ErrorMessage = "Số điện thoại tối đa 20 ký tự.")]
    public string? CustomerPhone { get; set; }
    [StringLength(500, ErrorMessage = "Ghi chú tối đa 500 ký tự.")]
    public string? Note { get; set; }
    public bool SkipConflicts { get; set; } = true;
    public bool PayByWallet { get; set; }
    /// <summary>Optional overrides keyed by yyyy-MM-dd: "SKIP" or "{courtId}:{slotId}".</summary>
    public Dictionary<string, string> Overrides { get; set; } = new();
}

public class RecurringAlternateOption
{
    public long CourtId { get; set; }
    public string CourtName { get; set; } = "";
    public int SlotId { get; set; }
    public TimeOnly Start { get; set; }
    public TimeOnly End { get; set; }
    public decimal Price { get; set; }
    public decimal Deposit { get; set; }
    public string Key => $"{CourtId}:{SlotId}";
    public string Label => $"{CourtName} · {Start:HH:mm}–{(End == TimeOnly.MinValue ? "24:00" : End.ToString("HH:mm"))} ({Price:N0} đ)";
}

public class RecurringSessionPreviewVM
{
    public DateOnly NgaySuDung { get; set; }
    public int ThuTrongTuan { get; set; }
    public string ThuLabel => ThuTrongTuan switch
    {
        1 => "Thứ 2",
        2 => "Thứ 3",
        3 => "Thứ 4",
        4 => "Thứ 5",
        5 => "Thứ 6",
        6 => "Thứ 7",
        7 => "Chủ nhật",
        _ => ""
    };
    public long SanId { get; set; }
    public string TenSan { get; set; } = "";
    public int KhungGioId { get; set; }
    public TimeOnly GioBatDau { get; set; }
    public TimeOnly GioKetThuc { get; set; }
    public decimal GiaThue { get; set; }
    public decimal TienCoc { get; set; }
    public string TrangThai { get; set; } = "HOP_LE"; // HOP_LE, XUNG_DOT_DON, XUNG_DOT_KHOA, KHONG_HOP_LE
    public string? LyDoXungDot { get; set; }
    public bool IsConflict => TrangThai != "HOP_LE";
    public string SelectedOverride { get; set; } = "SKIP";
    public List<RecurringAlternateOption> CacLuaChonThayThe { get; set; } = [];
}

public class RecurringPreviewVM
{
    public RecurringRuleInput Input { get; set; } = new();
    public string TenCoSo { get; set; } = "";
    public string TenSan { get; set; } = "";
    public TimeOnly GioBatDau { get; set; }
    public TimeOnly GioKetThuc { get; set; }
    public string? TenKhachHang { get; set; }
    public string? SdtKhachHang { get; set; }
    public decimal WalletBalance { get; set; }
    public int TongSoBuoi { get; set; }
    public int SoBuoiHopLe { get; set; }
    public int SoBuoiXungDot { get; set; }
    public decimal TongTienDuKien { get; set; }
    public decimal TienCocDuKien { get; set; }
    public bool CanCreate => SoBuoiHopLe > 0;
    public string? ValidationError { get; set; }
    public List<RecurringSessionPreviewVM> DanhSachBuoi { get; set; } = [];
}

public class RecurringCreateResult
{
    public string MaNhom { get; set; } = "";
    public List<long> CreatedOrderIds { get; set; } = [];
    public int CreatedCount { get; set; }
    public int SkippedConflictCount { get; set; }
    public int SkippedExistingCount { get; set; }
    public decimal WalletPaidTotal { get; set; }
}

public class RecurringSeriesSummaryVM
{
    public string MaNhom { get; set; } = "";
    public long CoSoId { get; set; }
    public string TenCoSo { get; set; } = "";
    public string TenSan { get; set; } = "";
    public string TenKhachHang { get; set; } = "";
    public string SdtKhachHang { get; set; } = "";
    public List<int> DaysOfWeek { get; set; } = [];
    public TimeOnly GioBatDau { get; set; }
    public TimeOnly GioKetThuc { get; set; }
    public DateOnly NgayBatDau { get; set; }
    public DateOnly NgayKetThuc { get; set; }
    public bool DangKichHoat { get; set; }
    public int TongSoDon { get; set; }
    public int SoDonHoatDong { get; set; }
    public DateTime NgayTao { get; set; }
}

public class RecurringSeriesSessionVM
{
    public long OrderId { get; set; }
    public string MaDatSan { get; set; } = "";
    public long? LichDatCoDinhId { get; set; }
    public DateOnly NgaySuDung { get; set; }
    public TimeOnly GioBatDau { get; set; }
    public TimeOnly GioKetThuc { get; set; }
    public string TenSan { get; set; } = "";
    public string TrangThaiDon { get; set; } = "";
    public string TrangThaiSlot { get; set; } = "";
    public decimal TongTienPhaiTra { get; set; }
    public decimal TienCocYeuCau { get; set; }
    public decimal DaThanhToan { get; set; }
    public DateTime? ThoiGianHetHanGiuCho { get; set; }
    public bool IsHoldExpired { get; set; }
    public bool IsAlternateSlot { get; set; }
    public bool CanCancel { get; set; }
    public string? KhoaChongLap { get; set; }
}

public class RecurringCancelSeriesPreviewVM
{
    public string MaNhom { get; set; } = "";
    public int CancellableCount { get; set; }
    public decimal TotalPaid { get; set; }
    public decimal TotalPenalty { get; set; }
    public decimal TotalRefund { get; set; }
    public bool WillRefundToWallet { get; set; }
}

public class RecurringSeriesDetailsVM
{
    public RecurringSeriesSummaryVM Summary { get; set; } = new();
    public bool IsStaffView { get; set; }
    public bool CanGenerateMissing { get; set; } = true;
    public bool CanCancelSeries { get; set; } = true;
    public decimal WalletBalance { get; set; }
    public int PendingDepositOrderCount { get; set; }
    public decimal PendingDepositTotal { get; set; }
    public DateTime? SeriesHoldExpiresAt { get; set; }
    public bool HasExpiredSessions { get; set; }
    public DateTime ServerNow { get; set; }
    public RecurringCancelSeriesPreviewVM CancelPreview { get; set; } = new();
    public List<RecurringSeriesSessionVM> Sessions { get; set; } = [];
}

public record RecurringFacilityOptionVM(long Id, string TenCoSo, string DiaChi, int CourtCount);

