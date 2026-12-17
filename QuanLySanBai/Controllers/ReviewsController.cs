using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Controllers;

[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ReviewsController(IReviewService reviews) : Controller
{
    private long Actor => AccessService.UserId(User);

    [HttpPost]
    public async Task<IActionResult> Submit(CreateReviewInput input)
    {
        if (!ModelState.IsValid)
        {
            var err = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).FirstOrDefault(m => !string.IsNullOrWhiteSpace(m))
                ?? "Thông tin đánh giá chưa hợp lệ.";
            TempData["ErrorMessage"] = err;
            return Redirect($"/Bookings/Details/{input.OrderId}#danh-gia");
        }

        try
        {
            await reviews.SubmitReviewAsync(input, Actor);
            TempData["SuccessMessage"] = "Cảm ơn bạn đã gửi đánh giá cho cơ sở!";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return Redirect($"/Bookings/Details/{input.OrderId}#danh-gia");
    }

    [HttpPost]
    public async Task<IActionResult> Update(UpdateReviewInput input)
    {
        if (!ModelState.IsValid)
        {
            var err = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).FirstOrDefault(m => !string.IsNullOrWhiteSpace(m))
                ?? "Thông tin cập nhật đánh giá chưa hợp lệ.";
            TempData["ErrorMessage"] = err;
            return Redirect($"/Bookings/Details/{input.OrderId}#danh-gia");
        }

        try
        {
            await reviews.UpdateReviewAsync(input, Actor);
            TempData["SuccessMessage"] = "Đã cập nhật đánh giá của bạn.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return Redirect($"/Bookings/Details/{input.OrderId}#danh-gia");
    }
}

