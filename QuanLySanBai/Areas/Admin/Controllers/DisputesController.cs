using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Areas.Admin.Controllers;

[Area("Admin"), Authorize(Roles = "ADMIN")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class DisputesController(MatchmakingService service) : Controller
{
    private long Actor => AccessService.UserId(User);

    [HttpGet]
    public async Task<IActionResult> Index() =>
        View(await service.GetDisputesForAdminAsync(Actor));

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Resolve(ResolveDisputeForm form)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Vui lòng nhập đầy đủ ghi chú và thông tin phân xử.";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            await service.ResolveDisputeAsync(Actor, form);
            TempData["SuccessMessage"] = form.Action == "CONFIRM"
                ? "Đã chốt kết quả tranh chấp và cập nhật Elo một lần cho các thành viên."
                : "Đã hủy trận tranh chấp và không cập nhật Elo.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Index));
    }
}
