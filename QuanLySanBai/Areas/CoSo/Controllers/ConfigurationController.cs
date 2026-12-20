using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;
namespace QuanLySanBai.Areas.CoSo.Controllers;

[Area("CoSo"), Authorize]
public class ConfigurationController(QuanLySanBaiContext db, FacilityService service, CourtImageService courtImages) : Controller
{
    private long Actor => AccessService.UserId(User);
    private IActionResult Done(long id) { TempData["SuccessMessage"] = "Đã lưu cấu hình."; return RedirectToAction(nameof(Index), new { id }); }
    private IActionResult Invalid() => throw new BusinessException("Dữ liệu biểu mẫu không hợp lệ. Hãy quay lại và kiểm tra các trường.");
    public async Task<IActionResult> Index(long id, string? tab = null)
    {
        ViewBag.RequestedTab = tab;
        return View(await service.Dashboard(Actor, id));
    }
    [HttpGet] public async Task<IActionResult> Facility(long id=0)
    {
        if (id==0) return View(new FacilityForm());
        var c=await service.Owned(Actor,id,registrationOnly: true);
        ViewBag.CanOpenConfig = c.TrangThaiDuyet == "DA_DUYET";
        return View(new FacilityForm { Id=c.Id, Name=c.TenCoSo, Address=c.DiaChi, Phone=c.SoDienThoaiHotline, Open=c.GioMoCua, Close=c.GioDongCua, Active=c.DangHoatDong });
    }
    [HttpPost] public async Task<IActionResult> Facility(FacilityForm model) { if(!ModelState.IsValid) return View(model); await service.SaveFacility(Actor,model); return RedirectToAction("Index","Home",new { area="CoSo" }); }
    [HttpPost]
    public async Task<IActionResult> DeleteFacility(long id)
    {
        try
        {
            await service.DeletePendingFacility(Actor, id);
            TempData["SuccessMessage"] = "Đã hủy đơn đăng ký cơ sở.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction("Index", "Home", new { area = "CoSo" });
    }
    private async Task<QuanLySanBai.Models.Entities.San?> PopulateCourtViewBag(long facilityId, long id)
    {
        var types = await db.LoaiSans.Include(t=>t.MonTheThao).Where(t=>t.MonTheThao.TrangThai).ToListAsync();
        ViewBag.Types = types;
        ViewBag.MaxImages = courtImages.Options.MaxImagesPerCourt;
        ViewBag.MaxFileSizeMb = Math.Round(courtImages.Options.MaxFileSizeBytes / (1024d * 1024d), 1);
        if(id==0)
        {
            ViewBag.CourtImages = new List<QuanLySanBai.Models.Entities.HinhAnhSan>();
            ViewBag.DefaultTypeImage = CourtImageResolver.ForCourtType(types.FirstOrDefault());
            return null;
        }
        var s=await db.Sans.Include(x=>x.LoaiSan).ThenInclude(t=>t.MonTheThao).SingleOrDefaultAsync(s=>s.Id==id && s.CoSoId==facilityId) ?? throw new FacilityAccessException();
        ViewBag.CourtImages = await courtImages.ListForOwnerAsync(Actor, facilityId, id);
        ViewBag.DefaultTypeImage = CourtImageResolver.ForCourtType(s.LoaiSan, s.LoaiSan.MonTheThao);
        return s;
    }
    [HttpGet] public async Task<IActionResult> Court(long facilityId, long id=0)
    {
        await service.Owned(Actor,facilityId);
        var s = await PopulateCourtViewBag(facilityId, id);
        if (s is null) return View(new CourtForm { FacilityId=facilityId });
        return View(new CourtForm { Id=id, FacilityId=facilityId, Name=s.TenSan, TypeId=s.LoaiSanId, Active=s.DangHoatDong, Maintenance=s.DangBaoTri });
    }
    [HttpPost] public async Task<IActionResult> Court(CourtForm model)
    {
        if (!ModelState.IsValid)
        {
            await service.Owned(Actor, model.FacilityId);
            await PopulateCourtViewBag(model.FacilityId, model.Id);
            return View(model);
        }
        try
        {
            await service.SaveCourt(Actor, model);
            return Done(model.FacilityId);
        }
        catch (BusinessException ex)
        {
            ModelState.AddModelError("", ex.Message);
            await PopulateCourtViewBag(model.FacilityId, model.Id);
            return View(model);
        }
    }
    [HttpPost]
    public async Task<IActionResult> DeleteCourt(long facilityId, long id)
    {
        try
        {
            await service.DeleteCourt(Actor, facilityId, id);
            TempData["SuccessMessage"] = "Đã xóa sân.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Index), new { id = facilityId, tab = "courts" });
    }
    [HttpPost, RequestSizeLimit(55_000_000)]
    public async Task<IActionResult> UploadCourtImages(long facilityId, long courtId, List<IFormFile> files)
    {
        bool isAjax = string.Equals(Request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase);
        try
        {
            var created = await courtImages.UploadManyAsync(Actor, facilityId, courtId, files, HttpContext.RequestAborted);
            var msg = $"Đã tải lên thành công {created.Count} ảnh cho sân.";
            if (isAjax) return Json(new { ok = true, count = created.Count, message = msg });
            TempData["SuccessMessage"] = msg;
        }
        catch (BusinessException ex)
        {
            if (isAjax) return BadRequest(new { ok = false, message = ex.Message });
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Court), new { facilityId, id = courtId });
    }
    [HttpPost]
    public async Task<IActionResult> SetPrimaryCourtImage(long facilityId, long courtId, long imageId)
    {
        await courtImages.SetPrimaryAsync(Actor, facilityId, courtId, imageId);
        TempData["SuccessMessage"] = "Đã cập nhật ảnh đại diện cho sân.";
        return RedirectToAction(nameof(Court), new { facilityId, id = courtId });
    }
    [HttpPost]
    public async Task<IActionResult> MoveCourtImage(long facilityId, long courtId, long imageId, int direction)
    {
        await courtImages.MoveOrderAsync(Actor, facilityId, courtId, imageId, direction);
        TempData["SuccessMessage"] = "Đã cập nhật thứ tự hiển thị ảnh.";
        return RedirectToAction(nameof(Court), new { facilityId, id = courtId });
    }
    [HttpPost, RequestSizeLimit(10_000_000)]
    public async Task<IActionResult> ReplaceCourtImage(long facilityId, long courtId, long imageId, IFormFile file)
    {
        try
        {
            await courtImages.ReplaceAsync(Actor, facilityId, courtId, imageId, file, HttpContext.RequestAborted);
            TempData["SuccessMessage"] = "Đã thay ảnh mới thành công.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Court), new { facilityId, id = courtId });
    }
    [HttpPost]
    public async Task<IActionResult> DeleteCourtImage(long facilityId, long courtId, long imageId)
    {
        await courtImages.DeleteAsync(Actor, facilityId, courtId, imageId);
        TempData["SuccessMessage"] = "Đã xóa ảnh khỏi thư viện sân.";
        return RedirectToAction(nameof(Court), new { facilityId, id = courtId });
    }
    [HttpPost] public async Task<IActionResult> Hours(HoursForm model) { if(!ModelState.IsValid) return Invalid(); await service.SaveHours(Actor,model); TempData["SuccessMessage"] = "Đã lưu giờ hoạt động."; return RedirectToAction(nameof(Index), new { id = model.FacilityId, tab = "hours" }); }
    [HttpPost] public async Task<IActionResult> Slot(SlotForm model) { if(!ModelState.IsValid) return Invalid(); await service.AddSlot(Actor,model); TempData["SuccessMessage"] = "Đã thêm khung giờ mới."; return RedirectToAction(nameof(Index), new { id = model.FacilityId, tab = "hours" }); }
    [HttpPost] public async Task<IActionResult> DeleteSlot(long facilityId, int id) { await service.DeleteSlot(Actor, facilityId, id); TempData["SuccessMessage"] = "Đã xóa khung giờ mặc định."; return RedirectToAction(nameof(Index), new { id = facilityId, tab = "hours" }); }
    [HttpPost] public async Task<IActionResult> DeleteUnusedSlots(long facilityId) { var (deleted, kept) = await service.DeleteUnusedSlots(Actor, facilityId); TempData["SuccessMessage"] = kept > 0 ? $"Đã xóa {deleted} khung giờ trống (giữ lại {kept} khung đã có đơn)." : $"Đã xóa {deleted} khung giờ trống."; return RedirectToAction(nameof(Index), new { id = facilityId, tab = "hours" }); }
    [HttpPost] public async Task<IActionResult> GenerateSlots(long facilityId, TimeOnly start, TimeOnly end, int stepMinutes = 60) { var added = await service.GenerateSlots(Actor, facilityId, start, end, stepMinutes); TempData["SuccessMessage"] = $"Đã tạo tự động {added} khung giờ mới."; return RedirectToAction(nameof(Index), new { id = facilityId, tab = "hours" }); }
    [HttpPost] public async Task<IActionResult> Price(PriceForm model) { if(!ModelState.IsValid) return Invalid(); await service.AddPrice(Actor,model); TempData["SuccessMessage"] = "Đã lưu bảng giá thành công."; return RedirectToAction(nameof(Index), new { id = model.FacilityId }); }
    [HttpPost] public async Task<IActionResult> StopPrice(long facilityId,long id) { await service.StopPrice(Actor,facilityId,id); TempData["SuccessMessage"] = "Đã tạm tắt mức giá. Dòng giá cũ vẫn được giữ để đối soát đơn trước đó."; return RedirectToAction(nameof(Index), new { id = facilityId }); }
    [HttpPost] public async Task<IActionResult> ResumePrice(long facilityId,long id) { await service.ResumePrice(Actor,facilityId,id); TempData["SuccessMessage"] = "Đã bật áp dụng lại mức giá thành công."; return RedirectToAction(nameof(Index), new { id = facilityId }); }
    [HttpGet] public async Task<IActionResult> Policy(long facilityId)
    {
        await service.Owned(Actor, facilityId);
        var today = VietnamTime.Today;
        var latestFiniteEnd = await db.ChinhSachHuyDois.AsNoTracking()
            .Where(p => p.CoSoId == facilityId && p.NgayHieuLucDen != null)
            .MaxAsync(p => (DateOnly?)p.NgayHieuLucDen);
        var suggestedFrom = latestFiniteEnd is DateOnly end && end >= today ? end.AddDays(1) : today;
        return View(new PolicyForm { FacilityId = facilityId, From = suggestedFrom });
    }
    [HttpPost] public async Task<IActionResult> Policy(PolicyForm model)
    {
        if (!ModelState.IsValid) return View(model);
        try
        {
            await service.AddPolicy(Actor, model);
            TempData["SuccessMessage"] = "Đã lưu chính sách hủy/đổi mới.";
            return RedirectToAction(nameof(Index), new { id = model.FacilityId, tab = "policies" });
        }
        catch (BusinessException ex)
        {
            ModelState.AddModelError("", ex.Message);
            return View(model);
        }
    }
    [HttpPost] public async Task<IActionResult> ClosePolicy(long facilityId,long id,DateOnly until) { if(!ModelState.IsValid) return Invalid(); await service.ClosePolicy(Actor,facilityId,id,until); return Done(facilityId); }
    [HttpPost] public async Task<IActionResult> Lock(LockForm model) { if(!ModelState.IsValid) return Invalid(); await service.AddLock(Actor,model); return Done(model.FacilityId); }
    [HttpPost] public async Task<IActionResult> CancelLock(long facilityId,long id) { await service.CancelLock(Actor,facilityId,id); return Done(facilityId); }
}
