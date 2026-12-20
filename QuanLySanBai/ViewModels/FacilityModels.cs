using System.ComponentModel.DataAnnotations;
using QuanLySanBai.Models.Entities;
namespace QuanLySanBai.ViewModels;

public class FacilityForm
{
    public long Id { get; set; }
    [Required(ErrorMessage = "Vui lòng nhập tên cơ sở."), StringLength(150, ErrorMessage = "Tên cơ sở tối đa 150 ký tự."), Display(Name="Tên cơ sở")] public string Name { get; set; } = "";
    [Required(ErrorMessage = "Vui lòng nhập địa chỉ cơ sở."), StringLength(255, ErrorMessage = "Địa chỉ tối đa 255 ký tự."), Display(Name="Địa chỉ")] public string Address { get; set; } = "";
    [Required(ErrorMessage = "Vui lòng nhập số điện thoại hotline."), RegularExpression(@"^0[0-9]{8,10}$", ErrorMessage = "Hotline chỉ gồm 9-11 chữ số, bắt đầu bằng 0."), StringLength(20, ErrorMessage = "Hotline tối đa 20 ký tự."), Display(Name="Hotline")] public string? Phone { get; set; }
    [Display(Name="Giờ mở cửa")] public TimeOnly Open { get; set; } = new(6,0);
    [Display(Name="Giờ đóng cửa (00:00 = 24:00)")] public TimeOnly Close { get; set; } = new(22,0);
    [Display(Name="Đang hoạt động")] public bool Active { get; set; } = true;
}
public class CourtForm
{
    public long Id { get; set; }
    public long FacilityId { get; set; }
    [Required(ErrorMessage = "Vui lòng nhập tên sân."), StringLength(100, ErrorMessage = "Tên sân tối đa 100 ký tự."), Display(Name="Tên sân")] public string Name { get; set; } = "";
    [Range(1, int.MaxValue, ErrorMessage = "Vui lòng chọn loại sân."), Display(Name="Loại sân")] public int TypeId { get; set; }
    [Display(Name="Đang hoạt động")] public bool Active { get; set; } = true;
    [Display(Name="Đang bảo trì")] public bool Maintenance { get; set; }
}
public class HoursForm
{
    public long FacilityId { get; set; }
    [Range(1, 7, ErrorMessage = "Thứ không hợp lệ."), Display(Name="Thứ (Hai = 1, Chủ nhật = 7)")] public int Weekday { get; set; } = 1;
    public TimeOnly Open { get; set; } = new(6,0);
    public TimeOnly Close { get; set; } = new(22,0);
    [Display(Name="Nghỉ cả ngày")] public bool Closed { get; set; }
}
public class SlotForm
{
    public long FacilityId { get; set; }
    public TimeOnly Start { get; set; } = new(6,0);
    public TimeOnly End { get; set; } = new(7,0);
}
public class PriceForm
{
    public long FacilityId { get; set; }
    public long CourtId { get; set; }
    public int SlotId { get; set; }
    [Range(1,7)] public int Weekday { get; set; } = 1;
    public List<int>? Weekdays { get; set; }
    public bool ReplaceExisting { get; set; }
    [Range(typeof(decimal), "0", "999999999999.99", ParseLimitsInInvariantCulture = true, ErrorMessage = "Giá thuê không hợp lệ.")] public decimal Price { get; set; }
    [Range(typeof(decimal), "0", "999999999999.99", ParseLimitsInInvariantCulture = true, ErrorMessage = "Tiền cọc không hợp lệ.")] public decimal Deposit { get; set; }
    public DateOnly From { get; set; } = VietnamDate();
    public DateOnly? Until { get; set; }
    private static DateOnly VietnamDate() => Services.VietnamTime.Today;
}
public class FeeForm
{
    public decimal From { get; set; }
    public decimal? Until { get; set; }
    public decimal CancelPercent { get; set; }
    public decimal ChangePercent { get; set; }
}
public class PolicyForm
{
    public long FacilityId { get; set; }
    [Required(ErrorMessage = "Vui lòng nhập tên chính sách."), StringLength(150, ErrorMessage = "Tên chính sách tối đa 150 ký tự.")] public string Name { get; set; } = "";
    public DateOnly From { get; set; } = Services.VietnamTime.Today;
    public DateOnly? Until { get; set; }
    public bool AllowChange { get; set; }
    public List<FeeForm> Fees { get; set; } = [new()];
}
public class LockForm
{
    public long FacilityId { get; set; }
    public long CourtId { get; set; }
    public DateTime Start { get; set; } = Services.VietnamTime.Now;
    public DateTime End { get; set; } = Services.VietnamTime.Now.AddHours(1);
    [Required(ErrorMessage = "Vui lòng nhập lý do khóa sân."), StringLength(500, ErrorMessage = "Lý do khóa sân tối đa 500 ký tự.")] public string Reason { get; set; } = "";
}
public class FacilityDashboard
{
    public CoSo Facility { get; set; } = null!;
    public bool IsOwner { get; set; } = true;
    public bool CanManagePrices { get; set; } = true;
    public List<string> ReadinessWarnings { get; set; } = [];
    public List<San> Courts { get; set; } = [];
    public List<KhungGioMacDinh> Slots { get; set; } = [];
    public List<LichHoatDongCoSo> Hours { get; set; } = [];
    public List<BangGium> Prices { get; set; } = [];
    public List<ChinhSachHuyDoi> Policies { get; set; } = [];
    public List<LichKhoaSan> Locks { get; set; } = [];
}

public class CoSoSummaryStat
{
    public int TotalCourts { get; set; }
    public int ActiveCourts { get; set; }
    public int TodayOrders { get; set; }
    public int PendingOrders { get; set; }
    public decimal MonthlyRevenue { get; set; }
}

public class AdminPendingFacilityItem
{
    public long Id { get; set; }
    public string TenCoSo { get; set; } = "";
    public string DiaChi { get; set; } = "";
    public string OwnerName { get; set; } = "";
    public string OwnerPhone { get; set; } = "";
    public int CourtCount { get; set; }
    public int PhotoCount { get; set; }
}

public class AdminPendingWithdrawalItem
{
    public long Id { get; set; }
    public string UserName { get; set; } = "";
    public string UserPhone { get; set; } = "";
    public string BankName { get; set; } = "";
    public string AccountNumber { get; set; } = "";
    public decimal Amount { get; set; }
}

public class AdminDashboardVM
{
    public int PendingFacilities { get; set; }
    public int ApprovedFacilities { get; set; }
    public int RejectedFacilities { get; set; }
    public int TotalFacilities { get; set; }

    public int TotalUsers { get; set; }
    public int ActiveUsers { get; set; }
    public int LockedUsers { get; set; }

    public int ActiveSports { get; set; }
    public int TotalSports { get; set; }
    public int TotalCourtTypes { get; set; }

    public int PendingWithdrawals { get; set; }
    public decimal PendingWithdrawalsAmount { get; set; }
    public int WebhookIssueCount { get; set; }
    public int TotalWebhookLogs { get; set; }

    public int VisibleReviews { get; set; }
    public int HiddenReviews { get; set; }
    public int LowStarReviews { get; set; }

    public int ActiveVouchers { get; set; }
    public int TotalVouchers { get; set; }
    public int OpenDisputes { get; set; }

    public List<AdminPendingFacilityItem> PendingFacilityQueue { get; set; } = [];
    public List<AdminPendingWithdrawalItem> PendingWithdrawalQueue { get; set; } = [];
}
