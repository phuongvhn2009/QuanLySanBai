using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Areas.CoSo.Controllers;

[Area("CoSo"), Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ServicesController(QuanLySanBaiContext db, IRentalService rentals) : Controller
{
    private long Actor => AccessService.UserId(User);

    [HttpGet]
    public async Task<IActionResult> Index(long facilityId, long? editId = null)
    {
        var items = await rentals.ListCatalogForFacilityAsync(Actor, facilityId);
        var facility = await db.CoSos.AsNoTracking().SingleOrDefaultAsync(c => c.Id == facilityId);
        var editItem = editId.HasValue ? items.FirstOrDefault(x => x.Id == editId.Value) : null;

        ViewBag.Facility = facility;
        ViewBag.FormModel = editItem is not null
            ? new FacilityServiceForm
            {
                Id = editItem.Id,
                FacilityId = facilityId,
                TenDichVu = editItem.TenDichVu,
                LoaiDichVu = editItem.LoaiDichVu,
                HinhThucTinh = editItem.HinhThucTinh,
                DonGia = editItem.DonGia,
                DonViTinh = editItem.DonViTinh,
                SoLuongTonKho = editItem.SoLuongTonKho,
                TienCocDo = editItem.TienCocDo,
                MoTa = editItem.MoTa,
                ConHang = editItem.ConHang,
                DangKinhDoanh = editItem.DangKinhDoanh
            }
            : new FacilityServiceForm { FacilityId = facilityId };

        return View(items);
    }

    [HttpPost]
    public async Task<IActionResult> Save(FacilityServiceForm input)
    {
        try
        {
            await rentals.SaveServiceAsync(Actor, input);
            TempData["SuccessMessage"] = input.Id > 0 ? "Đã cập nhật dịch vụ / đồ thuê." : "Đã thêm dịch vụ / đồ thuê mới.";
            return RedirectToAction(nameof(Index), new { facilityId = input.FacilityId });
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            var items = await rentals.ListCatalogForFacilityAsync(Actor, input.FacilityId);
            ViewBag.Facility = await db.CoSos.AsNoTracking().SingleOrDefaultAsync(c => c.Id == input.FacilityId);
            ViewBag.FormModel = input;
            return View(nameof(Index), items);
        }
    }

    [HttpPost]
    public async Task<IActionResult> ToggleActive(long facilityId, long serviceId, bool active)
    {
        try
        {
            await rentals.ToggleServiceActiveAsync(Actor, serviceId, active);
            TempData["SuccessMessage"] = active ? "Đã mở bán dịch vụ." : "Đã tạm ngừng dịch vụ.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Index), new { facilityId });
    }
}

