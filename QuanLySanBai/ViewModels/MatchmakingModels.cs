using System.ComponentModel.DataAnnotations;
using QuanLySanBai.Models.Entities;

namespace QuanLySanBai.ViewModels;

public class SkillProfileForm
{
    [Range(1, int.MaxValue, ErrorMessage = "Vui lòng chọn môn thể thao.")]
    public int SportId { get; set; }

    [Required(ErrorMessage = "Vui lòng chọn trình độ."), StringLength(50, ErrorMessage = "Trình độ tối đa 50 ký tự.")]
    public string SelfLevel { get; set; } = "Phong trào";
}

public class SkillProfilePageVM
{
    public NguoiDung Account { get; set; } = null!;
    public DateTime ServerNow { get; set; }
    public bool IsMatchmakingBlocked { get; set; }
    public string? BlockReason { get; set; }
    public List<MonTheThao> Sports { get; set; } = [];
    public List<HoSoTrinhDo> Profiles { get; set; } = [];
    public List<LichSuElo> RecentEloHistory { get; set; } = [];
}

public class RoomFilterForm
{
    public int? SportId { get; set; }
    [StringLength(30)] public string? RoomType { get; set; }
    [StringLength(30)] public string? Status { get; set; }
    public bool OnlyMine { get; set; }
}

public class RoomCardVM
{
    public PhongGhepTran Room { get; set; } = null!;
    public int ActiveMemberCount { get; set; }
    public bool ViewerJoined { get; set; }
    public bool ViewerIsHost { get; set; }
}

public class RoomListVM
{
    public RoomFilterForm Filter { get; set; } = new();
    public List<MonTheThao> Sports { get; set; } = [];
    public List<RoomCardVM> Rooms { get; set; } = [];
    public bool IsSignedIn { get; set; }
    public bool IsMatchmakingBlocked { get; set; }
    public string? BlockReason { get; set; }
}

public class EligibleBookingOption
{
    public long SlotId { get; set; }
    public long OrderId { get; set; }
    public string OrderCode { get; set; } = "";
    public string FacilityName { get; set; } = "";
    public string CourtName { get; set; } = "";
    public string CourtTypeName { get; set; } = "";
    public int SportId { get; set; }
    public string SportCode { get; set; } = "";
    public string SportName { get; set; } = "";
    public int CourtCapacity { get; set; }
    public DateOnly Date { get; set; }
    public TimeOnly Start { get; set; }
    public TimeOnly End { get; set; }
    public decimal SlotPrice { get; set; }
}

public class CreateRoomForm
{
    [Range(1, long.MaxValue, ErrorMessage = "Vui lòng chọn lịch đặt sân.")]
    public long ChiTietDatSanId { get; set; }

    [Range(1, int.MaxValue, ErrorMessage = "Vui lòng chọn môn thể thao.")]
    public int MonTheThaoId { get; set; }

    [Required(ErrorMessage = "Vui lòng nhập tiêu đề phòng."), StringLength(150, ErrorMessage = "Tiêu đề tối đa 150 ký tự.")]
    public string TieuDe { get; set; } = "";

    [Required(ErrorMessage = "Vui lòng chọn thể loại."), StringLength(30, ErrorMessage = "Thể loại tối đa 30 ký tự.")]
    public string TheLoai { get; set; } = "GHEP_NGUOI";

    [Range(0, 3000, ErrorMessage = "Điểm Elo tối thiểu từ 0 đến 3000.")]
    public int DiemEloToiThieu { get; set; } = 0;

    [Range(0, 3000, ErrorMessage = "Điểm Elo tối đa từ 0 đến 3000.")]
    public int DiemEloToiDa { get; set; } = 3000;

    [Range(2, 50, ErrorMessage = "Số lượng tối đa từ 2 đến 50 người.")]
    public int SoLuongToiDa { get; set; } = 4;

    [Range(0, 100000000, ErrorMessage = "Số tiền chia mỗi người không hợp lệ.")]
    public decimal TienChiaMoiNguoi { get; set; } = 0m;

    [StringLength(1000, ErrorMessage = "Ghi chú tối đa 1000 ký tự.")]
    public string? GhiChu { get; set; }
}

public class CreateRoomVM
{
    public CreateRoomForm Form { get; set; } = new();
    public List<EligibleBookingOption> EligibleBookings { get; set; } = [];
    public bool IsMatchmakingBlocked { get; set; }
    public string? BlockReason { get; set; }
}

public class RoomMemberRow
{
    public ThanhVienPhong Member { get; set; } = null!;
    public int Elo { get; set; } = 1000;
    public string RankLabel { get; set; } = "Phong trào";
    public decimal WalletNetContributed { get; set; }
    public decimal ExternalReconciled { get; set; }
    public decimal PendingAmount { get; set; }
}

public class RoomDetailVM
{
    public PhongGhepTran Room { get; set; } = null!;
    public DateTime ServerNow { get; set; }
    public long? ViewerId { get; set; }
    public bool ViewerIsHost { get; set; }
    public bool ViewerIsAdmin { get; set; }
    public ThanhVienPhong? ViewerMember { get; set; }
    public int? ViewerElo { get; set; }
    public bool IsMatchmakingBlocked { get; set; }
    public string? BlockReason { get; set; }
    public List<RoomMemberRow> ActiveMembers { get; set; } = [];
    public List<ThanhVienPhong> PastMembers { get; set; } = [];
    public bool CanJoin { get; set; }
    public string? JoinDisabledReason { get; set; }
    public bool CanLeave { get; set; }
    public bool CanHostManage { get; set; }
    public bool CanStartMatch { get; set; }
    public bool CanCancelRoom { get; set; }
    public List<DongGopPhong> Contributions { get; set; } = [];
    public decimal TotalWalletNetCollected { get; set; }
    public decimal TotalExternalReconciled { get; set; }
    public decimal TotalPendingRecords { get; set; }
    public decimal? ViewerWalletBalance { get; set; }
    public bool CanPayByWallet { get; set; }
    public bool CanRecordManualContribution { get; set; }
    public List<RoomMemberRow> RefundableWalletMembers { get; set; } = [];
    public bool CanSubmitResult { get; set; }
    public bool CanConfirmResult { get; set; }
    public bool CanDisputeResult { get; set; }
    public int? EloDeltaIfTeam1Wins { get; set; }
    public int? EloDeltaIfTeam2Wins { get; set; }
    public int? EloDeltaIfDraw { get; set; }
}

public class SubmitResultForm
{
    [Range(1, long.MaxValue)] public long RoomId { get; set; }
    [Required(ErrorMessage = "Vui lòng nhập tỉ số trận đấu."), StringLength(50, ErrorMessage = "Tỉ số tối đa 50 ký tự.")] public string Score { get; set; } = "";
    [Range(0, 2, ErrorMessage = "Đội thắng không hợp lệ.")] public int WinningTeam { get; set; }
}

public class DisputeResultForm
{
    [Range(1, long.MaxValue)] public long RoomId { get; set; }
    [Required(ErrorMessage = "Vui lòng nhập lý do khiếu nại."), StringLength(1000, ErrorMessage = "Lý do khiếu nại tối đa 1000 ký tự.")] public string Reason { get; set; } = "";
}

public class ResolveDisputeForm
{
    [Range(1, long.MaxValue)] public long RoomId { get; set; }
    [Required, StringLength(20)] public string Action { get; set; } = "CONFIRM";
    [StringLength(50)] public string? Score { get; set; }
    [Range(0, 2)] public int? WinningTeam { get; set; }
    [Required, StringLength(1000)] public string AdminNote { get; set; } = "";
}

public class AdminDisputeListVM
{
    public List<KetQuaTranDau> OpenDisputes { get; set; } = [];
    public List<KetQuaTranDau> ResolvedDisputes { get; set; } = [];
}

public class ManualContributionForm
{
    [Range(1, long.MaxValue)] public long RoomId { get; set; }
    [Range(1, long.MaxValue)] public long MemberId { get; set; }
    [Range(1, 100000000)] public decimal Amount { get; set; }
    [Required, StringLength(20)] public string TransactionType { get; set; } = "THU";
    [Required, StringLength(30)] public string Method { get; set; } = "TIEN_MAT";
    [StringLength(100)] public string? ReferenceCode { get; set; }
    [StringLength(500)] public string? Note { get; set; }
}

public class ReconcileContributionForm
{
    [Range(1, long.MaxValue)] public long RoomId { get; set; }
    [Range(1, long.MaxValue)] public long ContributionId { get; set; }
    [Required, StringLength(30)] public string Decision { get; set; } = "THANH_CONG";
    [StringLength(500)] public string? Note { get; set; }
}

public class WalletContributionForm
{
    [Range(1, long.MaxValue)] public long RoomId { get; set; }
    [Range(1000, 100000000)] public decimal Amount { get; set; }
    [Required, StringLength(80)] public string Key { get; set; } = Guid.NewGuid().ToString("N");
    [StringLength(500)] public string? Note { get; set; }
}

public class RefundWalletContributionForm
{
    [Range(1, long.MaxValue)] public long RoomId { get; set; }
    [Range(1, long.MaxValue)] public long MemberId { get; set; }
    [Range(1000, 100000000)] public decimal Amount { get; set; }
    [Required, StringLength(80)] public string Key { get; set; } = Guid.NewGuid().ToString("N");
    [StringLength(500)] public string? Note { get; set; }
}

public class AssignTeamForm
{
    [Range(1, long.MaxValue)] public long RoomId { get; set; }
    [Range(1, long.MaxValue)] public long MemberId { get; set; }
    public int? TeamNo { get; set; }
}

public class RemoveMemberForm
{
    [Range(1, long.MaxValue)] public long RoomId { get; set; }
    [Range(1, long.MaxValue)] public long MemberId { get; set; }
}

public class CancelRoomForm
{
    [Range(1, long.MaxValue)] public long RoomId { get; set; }
    [Required(ErrorMessage = "Vui lòng nhập lý do hủy phòng."), StringLength(500, ErrorMessage = "Lý do hủy phòng tối đa 500 ký tự.")] public string Reason { get; set; } = "";
}
