using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Areas.Admin.Controllers;

[Area("Admin"), Authorize(Roles = "ADMIN")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class VouchersController(QuanLySanBaiContext db, IVoucherService vouchers) : Controller
{
    private long Actor => AccessService.UserId(User);

    [HttpGet]
    public async Task<IActionResult> Index(string? scopeFilter = null, bool? activeFilter = null, string? keyword = null, long? editId = null)
    {
        var items = await vouchers.ListForAdminAsync(scopeFilter, activeFilter, keyword);
        var editItem = editId.HasValue ? items.FirstOrDefault(x => x.Id == editId.Value) : null;
        var now = VietnamTime.Now;

        ViewBag.ScopeFilter = scopeFilter;
        ViewBag.ActiveFilter = activeFilter;
        ViewBag.Keyword = keyword;
        ViewBag.Facilities = await db.CoSos.AsNoTracking().Where(c => c.TrangThaiDuyet == "DA_DUYET").OrderBy(c => c.TenCoSo).ToListAsync();
        ViewBag.FormModel = editItem is not null
            ? new VoucherForm
            {
                Id = editItem.Id,
                FacilityId = editItem.CoSoId,
                MaVoucher = editItem.MaVoucher,
                TieuDe = editItem.TieuDe,
                MoTa = editItem.MoTa,
                LoaiPhatHanh = editItem.LoaiPhatHanh,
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
                BenChiuGiam = editItem.BenChiuGiam
            }
            : new VoucherForm
            {
                LoaiPhatHanh = "TOAN_SAN",
                BenChiuGiam = "SAN",
                NgayBatDau = now.Date,
                NgayKetThuc = now.Date.AddDays(30).AddHours(23).AddMinutes(59),
                SoLuongTong = 100,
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
            await vouchers.SaveVoucherAsync(Actor, input, isAdminArea: true);
            TempData["SuccessMessage"] = input.Id > 0 ? "Đã cập nhật voucher hệ thống." : "Đã phát hành voucher mới.";
            return RedirectToAction(nameof(Index));
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            var items = await vouchers.ListForAdminAsync();
            ViewBag.Facilities = await db.CoSos.AsNoTracking().Where(c => c.TrangThaiDuyet == "DA_DUYET").OrderBy(c => c.TenCoSo).ToListAsync();
            ViewBag.FormModel = input;
            return View(nameof(Index), items);
        }
    }

    [HttpPost]
    public async Task<IActionResult> ToggleActive(long voucherId, bool active, string? scopeFilter = null, bool? activeFilter = null, string? keyword = null)
    {
        var isAjax = string.Equals(Request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase);
        try
        {
            await vouchers.ToggleActiveAsync(Actor, voucherId, active, isAdminArea: true);
            var okMsg = active ? "Đã mở lại voucher." : "Đã tạm khóa voucher.";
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
        return RedirectToAction(nameof(Index), new { scopeFilter, activeFilter, keyword });
    }

    [HttpGet]
    public async Task<IActionResult> Usage(long voucherId)
    {
        var voucher = await db.Vouchers.AsNoTracking().Include(v => v.CoSo).SingleOrDefaultAsync(v => v.Id == voucherId);
        var rows = await vouchers.GetUsageHistoryAsync(Actor, voucherId, isAdminArea: true);
        var statsQuery = db.LichSuDungVouchers.AsNoTracking().Where(x => x.VoucherId == voucherId);
        ViewBag.TotalUsageCount = await statsQuery.CountAsync();
        ViewBag.HoldingCount = await statsQuery.CountAsync(x => x.TrangThai == "GIU_CHO");
        ViewBag.AppliedCount = await statsQuery.CountAsync(x => x.TrangThai == "DA_AP_DUNG");
        ViewBag.TotalSubsidy = await statsQuery.Where(x => x.TrangThai == "DA_AP_DUNG").SumAsync(x => (decimal?)x.SoTienGiamThucTe) ?? 0m;
        ViewBag.Voucher = voucher;
        return View(rows);
    }
}

