using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Areas.CoSo.Controllers;

[Area("CoSo"), Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class VouchersController(QuanLySanBaiContext db, IVoucherService vouchers) : Controller
{
    private long Actor => AccessService.UserId(User);

    [HttpGet]
    public async Task<IActionResult> Index(long facilityId, long? editId = null)
    {
        var items = await vouchers.ListForFacilityAsync(Actor, facilityId);
        var facility = await db.CoSos.AsNoTracking().SingleOrDefaultAsync(c => c.Id == facilityId);
        var editItem = editId.HasValue ? items.FirstOrDefault(x => x.Id == editId.Value) : null;
        var now = VietnamTime.Now;

        ViewBag.Facility = facility;
        ViewBag.FormModel = editItem is not null
            ? new VoucherForm
            {
                Id = editItem.Id,
                FacilityId = facilityId,
                MaVoucher = editItem.MaVoucher,
                TieuDe = editItem.TieuDe,
                MoTa = editItem.MoTa,
                LoaiPhatHanh = "CO_SO",
                LoaiGiam = editItem.LoaiGiam,
                GiaTriGiam = editItem.GiaTriGiam,
                GiamToiDa = editItem.GiamToiDa,
                GiaTriDonToiThieu = editItem.GiaTriDonToiThieu,
                SoLuongTong = editItem.SoLuongTong,
                GioiHanMoiUser = editItem.GioiHanMoiUser,
                NgayBatDau = editItem.NgayBatDau,
                NgayKetThuc = editItem.NgayKetThuc,
                ChiApDungGioThapDiem = editItem.ChiApDungGioThapDiem,
                GioThapDiemTu = editItem.GioThapDiemTu,
                GioThapDiemDen = editItem.GioThapDiemDen,
                TrangThai = editItem.TrangThai,
                BenChiuGiam = "CO_SO"
            }
            : new VoucherForm
            {
                FacilityId = facilityId,
                LoaiPhatHanh = "CO_SO",
                BenChiuGiam = "CO_SO",
                NgayBatDau = now.Date,
                NgayKetThuc = now.Date.AddDays(30).AddHours(23).AddMinutes(59),
                SoLuongTong = 50,
                GioiHanMoiUser = 1,
                TrangThai = true
            };

        return View(items);
    }

    [HttpPost]
    public async Task<IActionResult> Save(VoucherForm input)
    {
        try
        {
            await vouchers.SaveVoucherAsync(Actor, input, isAdminArea: false);
            TempData["SuccessMessage"] = input.Id > 0 ? "Đã cập nhật voucher cơ sở." : "Đã phát hành voucher cơ sở mới.";
            return RedirectToAction(nameof(Index), new { facilityId = input.FacilityId });
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            var fid = input.FacilityId ?? 0;
            var items = await vouchers.ListForFacilityAsync(Actor, fid);
            ViewBag.Facility = await db.CoSos.AsNoTracking().SingleOrDefaultAsync(c => c.Id == fid);
            ViewBag.FormModel = input;
            return View(nameof(Index), items);
        }
    }

    [HttpPost]
    public async Task<IActionResult> ToggleActive(long facilityId, long voucherId, bool active)
    {
        var isAjax = string.Equals(Request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase);
        try
        {
            await vouchers.ToggleActiveAsync(Actor, voucherId, active, isAdminArea: false);
            var okMsg = active ? "Đã kích hoạt lại voucher." : "Đã tạm khóa voucher.";
            if (isAjax)
                return Json(new { ok = true, active, message = okMsg });
            TempData["SuccessMessage"] = okMsg;
        }
        catch (BusinessException ex)
        {
            if (isAjax)
                return BadRequest(new { ok = false, message = ex.Message });
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Index), new { facilityId });
    }

    [HttpGet]
    public async Task<IActionResult> Usage(long facilityId, long voucherId)
    {
        var facility = await db.CoSos.AsNoTracking().SingleOrDefaultAsync(c => c.Id == facilityId);
        var voucher = await db.Vouchers.AsNoTracking().SingleOrDefaultAsync(v => v.Id == voucherId);
        if (facility is null || voucher is null || voucher.LoaiPhatHanh != "CO_SO" || voucher.CoSoId != facilityId)
            return NotFound();
        var rows = await vouchers.GetUsageHistoryAsync(Actor, voucherId, isAdminArea: false);
        var statsQuery = db.LichSuDungVouchers.AsNoTracking().Where(x => x.VoucherId == voucherId);
        ViewBag.TotalUsageCount = await statsQuery.CountAsync();
        ViewBag.HoldingCount = await statsQuery.CountAsync(x => x.TrangThai == "GIU_CHO");
        ViewBag.AppliedCount = await statsQuery.CountAsync(x => x.TrangThai == "DA_AP_DUNG");
        ViewBag.TotalSubsidy = await statsQuery.Where(x => x.TrangThai == "DA_AP_DUNG").SumAsync(x => (decimal?)x.SoTienGiamThucTe) ?? 0m;
        ViewBag.Facility = facility;
        ViewBag.Voucher = voucher;
        return View(rows);
    }
}

