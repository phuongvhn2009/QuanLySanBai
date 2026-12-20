using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Areas.CoSo.Controllers;

[Area("CoSo")]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class RecurringController(
    QuanLySanBaiContext db,
    OperationService operations,
    BookingService bookingService,
    IRecurringBookingService recurring) : Controller
{
    private long Actor => AccessService.UserId(User);

    [HttpGet]
    public async Task<IActionResult> Index(long facilityId)
    {
        var items = await recurring.ListForFacilityAsync(Actor, facilityId);
        ViewBag.IsStaffView = true;
        ViewBag.FacilityId = facilityId;
        var access = new AccessService(db);
        ViewBag.CanCreate = await db.CoSos.AnyAsync(c => c.Id == facilityId && c.ChuSoHuuId == Actor)
            || await access.HasPermission(Actor, facilityId, "TAO_DON");
        return View(items);
    }

    [HttpGet]
    public async Task<IActionResult> Create(long facilityId)
    {
        await operations.Require(Actor, facilityId, "TAO_DON");
        await PopulateFacilityOptionsAsync(facilityId);
        var courts = (List<Models.Entities.San>)ViewBag.Courts;
        var slots = (List<Models.Entities.KhungGioMacDinh>)ViewBag.Slots;
        var today = DateOnly.FromDateTime(await bookingService.ServerNow());

        var input = new RecurringRuleInput
        {
            FacilityId = facilityId,
            CourtId = courts.FirstOrDefault()?.Id ?? 0,
            SlotId = slots.FirstOrDefault()?.Id ?? 0,
            StartDate = today.AddDays(1),
            EndDate = today.AddDays(14),
            DaysOfWeek = [VietnamTime.Weekday(today.AddDays(1))],
            SkipConflicts = true
        };
        ViewBag.IsStaffView = true;
        ViewBag.FacilityId = facilityId;
        ViewBag.Preview = null;
        return View(input);
    }

    [HttpPost]
    public async Task<IActionResult> Preview(RecurringRuleInput input)
    {
        await operations.Require(Actor, input.FacilityId, "TAO_DON");
        await PopulateFacilityOptionsAsync(input.FacilityId);
        ViewBag.IsStaffView = true;
        ViewBag.FacilityId = input.FacilityId;
        try
        {
            ViewBag.Preview = await recurring.PreviewAsync(Actor, input, isStaffMode: true);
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
            var result = await recurring.CreateRecurringSeriesAsync(Actor, input, isStaffMode: true);
            TempData["SuccessMessage"] = $"Đã tạo chuỗi {result.MaNhom}: {result.CreatedCount} buổi đặt sân" +
                (result.SkippedConflictCount > 0 ? $" (bỏ qua {result.SkippedConflictCount} buổi xung đột)." : ".");
            return RedirectToAction(nameof(Details), new { maNhom = result.MaNhom });
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            await PopulateFacilityOptionsAsync(input.FacilityId);
            ViewBag.IsStaffView = true;
            ViewBag.FacilityId = input.FacilityId;
            try { ViewBag.Preview = await recurring.PreviewAsync(Actor, input, isStaffMode: true); } catch { ViewBag.Preview = null; }
            return View(input);
        }
    }

    [HttpGet]
    public async Task<IActionResult> Details(string maNhom)
    {
        if (string.IsNullOrWhiteSpace(maNhom))
            return NotFound();
        var model = await recurring.GetSeriesDetailsAsync(Actor, maNhom.Trim(), isStaffMode: true);
        return View(model);
    }

    [HttpPost]
    public async Task<IActionResult> GenerateMissing(string maNhom)
    {
        try
        {
            var result = await recurring.GenerateMissingSessionsAsync(Actor, maNhom, isStaffMode: true);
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
    public async Task<IActionResult> CancelSeries(string maNhom, string reason)
    {
        try
        {
            var (count, totalRefund, totalPenalty) = await recurring.CancelSeriesAsync(Actor, maNhom, reason, isStaffMode: true);
            TempData["SuccessMessage"] = $"Đã hủy {count} buổi trong chuỗi {maNhom}. Tổng hoàn: {totalRefund:N0} đ · Phí phạt: {totalPenalty:N0} đ.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { maNhom });
    }

    [HttpGet]
    public async Task<IActionResult> LookupCustomer(long facilityId, string? phone)
    {
        await operations.Require(Actor, facilityId, "TAO_DON");
        var normalized = phone?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
            return Json(new { found = false });

        var user = await db.NguoiDungs.AsNoTracking()
            .Where(u => u.SoDienThoai == normalized)
            .Select(u => new { u.HoVaTen, u.TrangThai, u.BiKhoaDatSan })
            .SingleOrDefaultAsync();

        if (user is null)
            return Json(new { found = false, message = "Chưa tìm thấy tài khoản khớp SĐT này." });

        return Json(new
        {
            found = true,
            name = user.HoVaTen,
            active = user.TrangThai,
            lockedBooking = user.BiKhoaDatSan
        });
    }

    private async Task PopulateFacilityOptionsAsync(long facilityId)
    {
        var courts = await db.Sans.AsNoTracking()
            .Include(s => s.CoSo)
            .Include(s => s.LoaiSan).ThenInclude(l => l.MonTheThao)
            .Where(s => s.CoSoId == facilityId && s.DangHoatDong && !s.DangBaoTri)
            .OrderBy(s => s.TenSan)
            .ToListAsync();
        var slots = await db.KhungGioMacDinhs.AsNoTracking()
            .Where(k => k.CoSoId == facilityId)
            .OrderBy(k => k.GioBatDau)
            .ToListAsync();
        var facInfo = await db.CoSos.AsNoTracking()
            .Where(c => c.Id == facilityId)
            .Select(c => new RecurringFacilityOptionVM(c.Id, c.TenCoSo, c.DiaChi, courts.Count))
            .SingleOrDefaultAsync();
        ViewBag.Facilities = facInfo is null ? new List<RecurringFacilityOptionVM>() : new List<RecurringFacilityOptionVM> { facInfo };
        ViewBag.SelectedFacilityId = facilityId;
        ViewBag.Courts = courts;
        ViewBag.Slots = slots;
    }
}

