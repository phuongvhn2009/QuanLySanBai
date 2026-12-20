using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Controllers;

[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class WalletController(WalletService walletService) : Controller
{
    private long Actor => AccessService.UserId(User);

    [HttpGet]
    public async Task<IActionResult> Index(decimal? amount = null)
    {
        if (amount is >= 1000m and <= 100000000m)
            ViewBag.SuggestedAmount = decimal.Round(amount.Value, 0);
        return View(await walletService.GetWalletIndex(Actor));
    }

    [HttpPost]
    public async Task<IActionResult> NapTien(DepositForm form)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Số tiền nạp ví không hợp lệ (tối thiểu 1.000 đ).";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            var gatewayTxId = await walletService.CreateDepositQr(Actor, form.Amount);
            return RedirectToAction("Qr", "ThanhToan", new { id = gatewayTxId });
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            return RedirectToAction(nameof(Index));
        }
    }

    [HttpPost]
    public async Task<IActionResult> RutTien(WithdrawForm form)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Vui lòng kiểm tra số tiền rút (10.000 – 100.000.000 đ) và thông tin ngân hàng.";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            await walletService.RequestWithdrawal(Actor, form);
            TempData["SuccessMessage"] = "Đã tạo yêu cầu rút tiền và tạm giữ số dư chờ duyệt.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> CancelDeposit(long gatewayTxId)
    {
        try
        {
            await walletService.CancelDeposit(Actor, gatewayTxId);
            TempData["SuccessMessage"] = "Đã hủy yêu cầu nạp tiền chưa thanh toán.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> CancelWithdrawal(long requestId)
    {
        try
        {
            await walletService.CancelWithdrawal(Actor, requestId);
            TempData["SuccessMessage"] = "Đã hủy yêu cầu rút tiền và hoàn số dư tạm giữ về số dư khả dụng.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Index));
    }
}
