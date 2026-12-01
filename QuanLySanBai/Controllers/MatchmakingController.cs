using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Controllers;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class MatchmakingController(MatchmakingService service) : Controller
{
    private long? ViewerId => User.Identity?.IsAuthenticated == true ? AccessService.UserId(User) : null;
    private long Actor => AccessService.UserId(User);

    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] RoomFilterForm filter) =>
        View(await service.GetRoomsAsync(ViewerId, filter));

    [HttpGet]
    public async Task<IActionResult> Details(long id)
    {
        var model = await service.GetRoomDetailAsync(id, ViewerId, User.IsInRole("ADMIN"));
        if (model is null)
            return NotFound();
        return View(model);
    }

    [Authorize]
    [HttpGet]
    public async Task<IActionResult> Profile() =>
        View(await service.GetSkillProfilesAsync(Actor));

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveProfile(SkillProfileForm form)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Thông tin hồ sơ trình độ không hợp lệ.";
            return RedirectToAction(nameof(Profile));
        }

        try
        {
            await service.UpsertSkillProfileAsync(Actor, form);
            TempData["SuccessMessage"] = "Đã lưu hồ sơ trình độ theo môn thể thao.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Profile));
    }

    [Authorize]
    [HttpGet]
    public async Task<IActionResult> Create(long? slotId) =>
        View(await service.GetCreateRoomViewModelAsync(Actor, slotId));

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CreateRoomForm form)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Vui lòng kiểm tra lại thông tin phòng ghép trận.";
            return RedirectToAction(nameof(Create), new { slotId = form.ChiTietDatSanId });
        }

        try
        {
            var roomId = await service.CreateRoomAsync(Actor, form);
            TempData["SuccessMessage"] = "Đã mở phòng ghép trận thành công.";
            return RedirectToAction(nameof(Details), new { id = roomId });
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            return RedirectToAction(nameof(Create), new { slotId = form.ChiTietDatSanId });
        }
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Join(long roomId)
    {
        try
        {
            await service.JoinRoomAsync(Actor, roomId);
            TempData["SuccessMessage"] = "Bạn đã tham gia phòng ghép trận.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id = roomId });
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Leave(long roomId)
    {
        try
        {
            await service.LeaveRoomAsync(Actor, roomId);
            TempData["SuccessMessage"] = "Bạn đã rời khỏi phòng.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id = roomId });
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(CancelRoomForm form)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Vui lòng nhập lý do hủy phòng.";
            return RedirectToAction(nameof(Details), new { id = form.RoomId });
        }

        try
        {
            await service.CancelRoomAsync(Actor, form);
            TempData["SuccessMessage"] = "Đã hủy phòng ghép trận.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id = form.RoomId });
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AssignTeam(AssignTeamForm form)
    {
        try
        {
            await service.AssignTeamAsync(Actor, form);
            TempData["SuccessMessage"] = "Đã cập nhật đội cho thành viên.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id = form.RoomId });
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AutoBalance(long roomId)
    {
        try
        {
            await service.AutoBalanceTeamsAsync(Actor, roomId);
            TempData["SuccessMessage"] = "Đã chia đội cân bằng theo điểm Elo.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id = roomId });
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveMember(RemoveMemberForm form)
    {
        try
        {
            await service.RemoveMemberAsync(Actor, form);
            TempData["SuccessMessage"] = "Đã mời thành viên ra khỏi phòng.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id = form.RoomId });
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> StartMatch(long roomId)
    {
        try
        {
            await service.StartMatchAsync(Actor, roomId);
            TempData["SuccessMessage"] = "Trận đấu đã bắt đầu. Sau trận, đại diện 2 đội có thể ghi nhận và xác nhận kết quả.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id = roomId });
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RecordContribution(ManualContributionForm form)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Thông tin ghi nhận đóng góp không hợp lệ.";
            return RedirectToAction(nameof(Details), new { id = form.RoomId });
        }

        try
        {
            await service.RecordManualContributionAsync(Actor, form);
            TempData["SuccessMessage"] = "Đã ghi nhận bản ghi đóng góp (chờ chủ phòng đối chiếu, chưa tính là tiền đã thu).";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id = form.RoomId });
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReconcileContribution(ReconcileContributionForm form)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Thông tin đối chiếu không hợp lệ.";
            return RedirectToAction(nameof(Details), new { id = form.RoomId });
        }

        try
        {
            await service.ReconcileContributionAsync(Actor, form);
            TempData["SuccessMessage"] = form.Decision == "THANH_CONG"
                ? "Đã xác nhận đối chiếu bản ghi đóng góp ngoài hệ thống."
                : "Đã hủy bản ghi đóng góp không khớp.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id = form.RoomId });
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PayByWallet(WalletContributionForm form)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Số tiền đóng góp qua Ví không hợp lệ (tối thiểu 1.000 đ).";
            return RedirectToAction(nameof(Details), new { id = form.RoomId });
        }

        try
        {
            await service.PayContributionByWalletAsync(Actor, form);
            TempData["SuccessMessage"] = "Đã đóng góp chi phí phòng qua Ví và ghi sổ cái thành công.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id = form.RoomId });
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RefundWalletContribution(RefundWalletContributionForm form)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Thông tin hoàn tiền đóng góp qua Ví không hợp lệ.";
            return RedirectToAction(nameof(Details), new { id = form.RoomId });
        }

        try
        {
            await service.RefundWalletContributionAsync(Actor, form);
            TempData["SuccessMessage"] = "Đã hoàn tiền đóng góp qua Ví cho thành viên.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id = form.RoomId });
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SubmitResult(SubmitResultForm form)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Vui lòng nhập tỉ số và chọn kết quả hợp lệ.";
            return RedirectToAction(nameof(Details), new { id = form.RoomId });
        }

        try
        {
            await service.SubmitResultAsync(Actor, form);
            TempData["SuccessMessage"] = "Đã ghi nhận kết quả và xác nhận cho đội của bạn. Chờ đại diện đội còn lại xác nhận để cập nhật Elo.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id = form.RoomId });
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmResult(long roomId)
    {
        try
        {
            await service.ConfirmResultAsync(Actor, roomId);
            TempData["SuccessMessage"] = "Hai đội đã xác nhận kết quả và hệ thống đã cập nhật điểm Elo.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id = roomId });
    }

    [Authorize]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DisputeResult(DisputeResultForm form)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Vui lòng nhập lý do tranh chấp kết quả.";
            return RedirectToAction(nameof(Details), new { id = form.RoomId });
        }

        try
        {
            await service.DisputeResultAsync(Actor, form);
            TempData["SuccessMessage"] = "Đã gửi tranh chấp kết quả cho Quản trị viên phân xử (Elo tạm dừng cập nhật).";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id = form.RoomId });
    }
}
