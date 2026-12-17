using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Controllers;

[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ThanhToanController(
    PaymentService paymentService) : Controller
{
    private long Actor => AccessService.UserId(User);

    [HttpGet]
    public async Task<IActionResult> Index(long id)
    {
        var model = await paymentService.GetPaymentSelection(Actor, id);
        return View(model);
    }

    [HttpPost]
    public async Task<IActionResult> TaoQr(CreateQrForm form)
    {
        if (!ModelState.IsValid || form.OrderId <= 0)
        {
            TempData["ErrorMessage"] = "Yêu cầu tạo mã QR không hợp lệ.";
            return form.OrderId > 0 ? RedirectToAction(nameof(Index), new { id = form.OrderId }) : RedirectToAction("Index", "Bookings");
        }

        try
        {
            var gatewayTxId = await paymentService.CreateBookingQr(Actor, form.OrderId, form.Purpose);
            return RedirectToAction(nameof(Qr), new { id = gatewayTxId });
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            return RedirectToAction(nameof(Index), new { id = form.OrderId });
        }
    }

    [HttpGet]
    public async Task<IActionResult> Qr(long id)
    {
        var model = await paymentService.GetQrDetails(Actor, id);
        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> TrangThai(long id)
    {
        var model = await paymentService.GetQrDetails(Actor, id);
        return Json(new
        {
            status = model.Status,
            orderStatus = model.OrderStatus,
            paymentId = model.PaymentId,
            isExpired = model.IsExpired
        });
    }

    [HttpPost]
    public async Task<IActionResult> ThanhToanVi(PayWalletForm form)
    {
        if (!ModelState.IsValid || form.OrderId <= 0)
        {
            TempData["ErrorMessage"] = "Thông tin thanh toán ví không hợp lệ.";
            return form.OrderId > 0 ? RedirectToAction(nameof(Index), new { id = form.OrderId }) : RedirectToAction("Index", "Bookings");
        }

        try
        {
            var result = await paymentService.PayWithWalletOrQrAsync(Actor, form);
            if (result.PaymentId.HasValue)
            {
                TempData["SuccessMessage"] = "Thanh toán bằng ví thành công.";
                return RedirectToAction(nameof(HoaDon), new { id = result.PaymentId.Value });
            }

            TempData["InfoMessage"] = result.InfoMessage;
            return RedirectToAction(nameof(Qr), new { id = result.GatewayTxId!.Value });
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            return RedirectToAction(nameof(Index), new { id = form.OrderId });
        }
    }

    [HttpPost]
    public async Task<IActionResult> TienMat(ThanhToanTienMatVM form)
    {
        if (!ModelState.IsValid || form.OrderId <= 0)
        {
            TempData["ErrorMessage"] = "Vui lòng nhập đầy đủ số tiền thu và tiền khách đưa hợp lệ.";
            return form.OrderId > 0 ? RedirectToAction(nameof(Index), new { id = form.OrderId }) : RedirectToAction("Index", "Bookings");
        }

        try
        {
            var paymentId = await paymentService.CollectCash(Actor, form);
            TempData["SuccessMessage"] = "Thu tiền mặt thành công.";
            return RedirectToAction(nameof(HoaDon), new { id = paymentId });
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            return RedirectToAction(nameof(Index), new { id = form.OrderId });
        }
    }

    [HttpPost]
    public async Task<IActionResult> XacNhanMienPhi(long orderId)
    {
        if (orderId <= 0)
        {
            TempData["ErrorMessage"] = "Mã đơn không hợp lệ.";
            return RedirectToAction("Index", "Bookings");
        }

        try
        {
            await paymentService.ConfirmZeroTotalOrderAsync(Actor, orderId);
            TempData["SuccessMessage"] = "Đơn 0 đ đã được xác nhận thành công!";
            return RedirectToAction("Details", "Bookings", new { id = orderId });
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            return RedirectToAction(nameof(Index), new { id = orderId });
        }
    }

    [HttpGet]
    public async Task<IActionResult> HoaDon(long id)
    {
        var model = await paymentService.GetReceipt(Actor, id);
        return View(model);
    }
}
