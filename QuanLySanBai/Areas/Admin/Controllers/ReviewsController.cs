using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuanLySanBai.Services;

namespace QuanLySanBai.Areas.Admin.Controllers;

[Area("Admin"), Authorize(Roles = "ADMIN")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ReviewsController(IReviewService reviews) : Controller
{
    private long Actor => AccessService.UserId(User);

    [HttpGet]
    public async Task<IActionResult> Index(string? visibilityFilter = null, int? star = null, string? keyword = null)
    {
        var items = await reviews.ListForAdminAsync(visibilityFilter, star, keyword);
        ViewBag.VisibilityFilter = visibilityFilter;
        ViewBag.Star = star;
        ViewBag.Keyword = keyword;
        return View(items);
    }

    [HttpPost]
    public async Task<IActionResult> ToggleHide(long reviewId, bool hide, string? visibilityFilter = null, int? star = null, string? keyword = null)
    {
        try
        {
            await reviews.ToggleHideReviewAsync(reviewId, hide, Actor);
            TempData["SuccessMessage"] = hide
                ? "Đã ẩn đánh giá vi phạm và tính lại điểm trung bình cơ sở."
                : "Đã khôi phục hiển thị đánh giá và cập nhật lại điểm trung bình.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Index), new { visibilityFilter, star, keyword });
    }
}

