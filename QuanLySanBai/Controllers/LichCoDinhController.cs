using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Controllers;

[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class LichCoDinhController(
    QuanLySanBaiContext db,
    BookingService bookingService,
    IRecurringBookingService recurring) : Controller
{
    private long Actor => AccessService.UserId(User);

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var items = await recurring.ListForCustomerAsync(Actor);
        ViewBag.IsStaffView = false;
        return View(items);
    }

    [HttpGet]
    public async Task<IActionResult> Create(long? courtId = null)
    {
        var today = DateOnly.FromDateTime(await bookingService.ServerNow());
        await PopulateOptionsAsync(null, courtId);
        var courts = (List<Models.Entities.San>)ViewBag.Courts;
        var slots = (List<Models.Entities.KhungGioMacDinh>)ViewBag.Slots;
        var selectedCourt = (courtId.HasValue ? courts.FirstOrDefault(c => c.Id == courtId.Value) : null) ?? courts.FirstOrDefault();
        var firstSlot = selectedCourt is not null ? slots.FirstOrDefault(s => s.CoSoId == selectedCourt.CoSoId) : slots.FirstOrDefault();

        var input = new RecurringRuleInput
        {
            FacilityId = selectedCourt?.CoSoId ?? 0,
            CourtId = selectedCourt?.Id ?? 0,
            SlotId = firstSlot?.Id ?? 0,
            StartDate = today.AddDays(1),
            EndDate = today.AddDays(14),
            DaysOfWeek = [VietnamTime.Weekday(today.AddDays(1))],
            SkipConflicts = true
        };
        ViewBag.IsStaffView = false;
        ViewBag.Preview = null;
        return View(input);
    }

    [HttpPost]
    public async Task<IActionResult> Preview(RecurringRuleInput input)
    {
        await PopulateOptionsAsync(null, input.CourtId);
        ViewBag.IsStaffView = false;
        try
        {
            ViewBag.Preview = await recurring.PreviewAsync(Actor, input, isStaffMode: false);
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            ViewBag.Preview = null;
        }
        return View(nameof(Create), input);
    }

    [HttpPost]
    public async Task<IActionResult> Create(RecurringRuleInput input)
    {
        try
        {
            var result = await recurring.CreateRecurringSeriesAsync(Actor, input, isStaffMode: false);
            TempData["SuccessMessage"] = $"Đã tạo chuỗi {result.MaNhom}: {result.CreatedCount} buổi đặt sân" +
                (result.SkippedConflictCount > 0 ? $" (bỏ qua {result.SkippedConflictCount} buổi xung đột)." : ".");
            return RedirectToAction(nameof(Details), new { maNhom = result.MaNhom });
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            await PopulateOptionsAsync(null, input.CourtId);
            ViewBag.IsStaffView = false;
            try { ViewBag.Preview = await recurring.PreviewAsync(Actor, input, isStaffMode: false); } catch { ViewBag.Preview = null; }
            return View(input);
        }
    }

    [HttpGet]
    public async Task<IActionResult> Details(string maNhom)
    {
        if (string.IsNullOrWhiteSpace(maNhom))
            return NotFound();
        var model = await recurring.GetSeriesDetailsAsync(Actor, maNhom.Trim(), isStaffMode: false);
        return View(model);
    }

    [HttpPost]
    public async Task<IActionResult> GenerateMissing(string maNhom)
    {
        try
        {
            var result = await recurring.GenerateMissingSessionsAsync(Actor, maNhom, isStaffMode: false);
            TempData["SuccessMessage"] = result.CreatedCount > 0
                ? $"Đã sinh bổ sung {result.CreatedCount} buổi còn thiếu (bỏ qua {result.SkippedExistingCount} buổi đã tồn tại)."
                : $"Không có buổi mới cần sinh (đã tồn tại {result.SkippedExistingCount}, xung đột {result.SkippedConflictCount}).";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { maNhom });
    }

    [HttpPost]
    public async Task<IActionResult> PayDepositSeries(string maNhom)
    {
        try
        {
            var (paidCount, totalPaid) = await recurring.PaySeriesDepositByWalletAsync(Actor, maNhom);
            TempData["SuccessMessage"] = $"Đã thanh toán cọc {totalPaid:N0} đ bằng Ví và xác nhận đồng loạt {paidCount} buổi trong chuỗi #{maNhom}.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { maNhom });
    }

    [HttpPost]
    public async Task<IActionResult> CancelSeries(string maNhom, string reason)
    {
        try
        {
            var (count, totalRefund, totalPenalty) = await recurring.CancelSeriesAsync(Actor, maNhom, reason, isStaffMode: false);
            TempData["SuccessMessage"] = $"Đã hủy {count} buổi trong chuỗi {maNhom}. Hoàn về ví: {totalRefund:N0} đ · Phí phạt: {totalPenalty:N0} đ.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { maNhom });
    }

    private async Task PopulateOptionsAsync(long? facilityId, long? selectedCourtId)
    {
        var courts = await bookingService.PublicCourts
            .Include(s => s.CoSo)
            .Where(s => !s.DangBaoTri && (!facilityId.HasValue || s.CoSoId == facilityId.Value))
            .OrderBy(s => s.CoSo.TenCoSo).ThenBy(s => s.TenSan)
            .ToListAsync();
        var coSoIds = courts.Select(c => c.CoSoId).Distinct().ToList();
        var slots = await db.KhungGioMacDinhs.AsNoTracking()
            .Where(k => coSoIds.Contains(k.CoSoId))
            .OrderBy(k => k.CoSoId).ThenBy(k => k.GioBatDau)
            .ToListAsync();

        ViewBag.Courts = courts;
        ViewBag.Slots = slots;
        ViewBag.SelectedCourtId = selectedCourtId;
    }
}

