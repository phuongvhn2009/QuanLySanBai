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
}
