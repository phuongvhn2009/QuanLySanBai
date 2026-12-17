using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Services;

namespace QuanLySanBai.Areas.CoSo.Controllers;

[Area("CoSo"), Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ReviewsController(
    QuanLySanBaiContext db,
    AccessService access,
    IReviewService reviews) : Controller
{
    private long Actor => AccessService.UserId(User);

    [HttpGet]
    public async Task<IActionResult> Index(long? facilityId = null, string? replyFilter = null)
    {
        var items = await reviews.ListForFacilityAsync(Actor, facilityId, replyFilter);
        var facilities = await db.CoSos.AsNoTracking()
            .Where(c => c.ChuSoHuuId == Actor || c.ThanhVienCoSos.Any(m => m.NguoiDungId == Actor && m.TrangThaiHoatDong))
            .OrderBy(c => c.TenCoSo)
            .ToListAsync();

        var allowedFacilities = new List<Models.Entities.CoSo>();
        foreach (var f in facilities)
        {
            if (f.ChuSoHuuId == Actor
                || await access.HasOperationalPermission(Actor, f.Id, "XEM_LICH")
                || await access.HasOperationalPermission(Actor, f.Id, "CHECK_IN")
                || await access.HasOperationalPermission(Actor, f.Id, "DOI_HUY_DON")
                || await access.HasPermission(Actor, f.Id, "QUAN_LY_THANH_VIEN"))
            {
                allowedFacilities.Add(f);
            }
        }

        ViewBag.Facilities = allowedFacilities;
        ViewBag.SelectedFacilityId = facilityId;
        ViewBag.ReplyFilter = replyFilter;
        return View(items);
    }

    [HttpPost]
    public async Task<IActionResult> Reply(long reviewId, string replyContent, long? facilityId = null, string? replyFilter = null)
    {
        try
        {
            await reviews.ReplyReviewAsync(reviewId, replyContent, Actor);
            TempData["SuccessMessage"] = "Đã gửi phản hồi chính thức tới khách hàng.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Index), new { facilityId, replyFilter });
    }
}

