using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuanLySanBai.Services;

namespace QuanLySanBai.Controllers;

[Authorize]
public class ThongBaoController(INotificationService notifications) : Controller
{
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Index(int page = 1, string? filter = null, string? type = null)
    {
        var userId = AccessService.UserId(User);
        var model = await notifications.LayDanhSachAsync(userId, page, 15, filter, type);
        return View(model);
    }

    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> TomTat()
    {
        var userId = AccessService.UserId(User);
        var unreadCount = await notifications.DemChuaDocAsync(userId);
        var items = await notifications.LayMoiNhatAsync(userId, 8);
        return Json(new
        {
            unreadCount,
            items = items.Select(i => new
            {
                i.Id,
                i.TieuDe,
                i.NoiDung,
                i.LoaiThongBao,
                i.NhanLoai,
                i.DuongDanDieuHuong,
                i.DaDoc,
                i.ThoiGianHienThi,
                i.ThoiGianTuongDoi
            })
        });
    }

    [HttpPost]
    public async Task<IActionResult> Doc(long id, string? returnUrl = null)
    {
        var userId = AccessService.UserId(User);
        var ok = await notifications.DanhDauDaDocAsync(id, userId);
        if (!ok)
            return NotFound();

        if (IsAjaxRequest())
        {
            var unreadCount = await notifications.DemChuaDocAsync(userId);
            return Json(new { ok = true, unreadCount });
        }

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> DocTatCa(string? returnUrl = null)
    {
        var userId = AccessService.UserId(User);
        await notifications.DanhDauTatCaDaDocAsync(userId);

        if (IsAjaxRequest())
            return Json(new { ok = true, unreadCount = 0 });

        TempData["SuccessMessage"] = "Đã đánh dấu tất cả thông báo là đã đọc.";
        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);

        return RedirectToAction(nameof(Index));
    }

    private bool IsAjaxRequest() =>
        string.Equals(Request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase)
        || Request.Headers.Accept.ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase);
}

