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
        if (input.CourtId > 0 && input.SlotId > 0)
        {
            try { ViewBag.Preview = await recurring.PreviewAsync(Actor, input, isStaffMode: false); }
            catch { ViewBag.Preview = null; }
        }
        else
        {
            ViewBag.Preview = null;
        }
        return View(input);
    }

    [HttpPost]
    public async Task<IActionResult> Preview(RecurringRuleInput input)
    {
        await PopulateOptionsAsync(input.FacilityId > 0 ? input.FacilityId : null, input.CourtId);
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
            await PopulateOptionsAsync(input.FacilityId > 0 ? input.FacilityId : null, input.CourtId);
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

    [HttpGet]
    public async Task<IActionResult> FacilityOptions(long facilityId)
    {
        if (facilityId <= 0)
            return Json(new { facilityId, courts = Array.Empty<object>(), slots = Array.Empty<object>() });

        var courts = await bookingService.PublicCourts
            .Where(s => s.CoSoId == facilityId && !s.DangBaoTri)
            .OrderBy(s => s.TenSan)
            .Select(s => new
            {
                id = s.Id,
                name = s.TenSan,
                sportId = s.LoaiSan.MonTheThaoId,
                sportName = s.LoaiSan.MonTheThao.TenMon,
                courtTypeName = s.LoaiSan.TenLoai,
                capacity = s.LoaiSan.SucChuaNguoi
            })
            .ToListAsync();

        var slots = courts.Count == 0
            ? []
            : await db.KhungGioMacDinhs.AsNoTracking()
                .Where(k => k.CoSoId == facilityId)
                .OrderBy(k => k.GioBatDau)
                .Select(k => new
                {
                    id = k.Id,
                    label = VietnamTime.FormatSlot(k.GioBatDau, k.GioKetThuc)
                })
                .ToListAsync();

        return Json(new { facilityId, courts, slots });
    }

    private async Task PopulateOptionsAsync(long? facilityId, long? selectedCourtId)
    {
        var facilities = await bookingService.PublicCourts
            .Where(s => !s.DangBaoTri)
            .GroupBy(s => new { s.CoSoId, s.CoSo.TenCoSo, s.CoSo.DiaChi })
            .OrderBy(g => g.Key.TenCoSo)
            .Select(g => new RecurringFacilityOptionVM(g.Key.CoSoId, g.Key.TenCoSo, g.Key.DiaChi, g.Count()))
            .ToListAsync();

        long targetFacilityId = 0;
        if (selectedCourtId is > 0)
        {
            targetFacilityId = await bookingService.PublicCourts
                .Where(s => s.Id == selectedCourtId.Value && !s.DangBaoTri)
                .Select(s => s.CoSoId)
                .SingleOrDefaultAsync();
        }
        if (targetFacilityId == 0 && facilityId is > 0 && facilities.Any(f => f.Id == facilityId.Value))
        {
            targetFacilityId = facilityId.Value;
        }
        if (targetFacilityId == 0)
        {
            targetFacilityId = facilities.FirstOrDefault()?.Id ?? 0;
        }

        var courts = targetFacilityId == 0
            ? []
            : await bookingService.PublicCourts
                .Include(s => s.CoSo)
                .Include(s => s.LoaiSan).ThenInclude(l => l.MonTheThao)
                .Where(s => s.CoSoId == targetFacilityId && !s.DangBaoTri)
                .OrderBy(s => s.TenSan)
                .ToListAsync();

        var slots = targetFacilityId == 0
            ? []
            : await db.KhungGioMacDinhs.AsNoTracking()
                .Where(k => k.CoSoId == targetFacilityId)
                .OrderBy(k => k.GioBatDau)
                .ToListAsync();

        ViewBag.Facilities = facilities;
        ViewBag.SelectedFacilityId = targetFacilityId;
        ViewBag.Courts = courts;
        ViewBag.Slots = slots;
        ViewBag.SelectedCourtId = selectedCourtId;
    }
}

