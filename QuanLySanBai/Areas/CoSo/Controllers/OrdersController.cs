using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;
namespace QuanLySanBai.Areas.CoSo.Controllers;
[Area("CoSo"),Authorize]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public class OrdersController(QuanLySanBaiContext db,OperationService service) : Controller
{
    private long Actor=>AccessService.UserId(User);
    public async Task<IActionResult> Index([FromServices] BookingService bookingService,long facilityId,DateOnly? date,string? status,string? phone,int page=1)
    {
        if(!ModelState.IsValid) return BadRequest();await service.Require(Actor,facilityId,"XEM_LICH");
        phone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        var q=db.DonDatSans.AsNoTracking().Where(d=>d.CoSoId==facilityId);
        if(date.HasValue) q=q.Where(d=>d.ChiTietDatSans.Any(c=>c.TrangThaiSlot!="DA_DOI" && c.NgaySuDung==date));
        if(!string.IsNullOrEmpty(status))q=q.Where(d=>d.TrangThai==status);
        if(phone is not null)q=q.Where(d=>d.SdtKhachHang.Contains(phone));
        var pages=Math.Max(1,(int)Math.Ceiling(await q.CountAsync()/20d));page=Math.Clamp(page,1,pages);
        var access = new AccessService(db);
        ViewBag.CanCreate = await db.CoSos.AnyAsync(c => c.Id == facilityId && c.ChuSoHuuId == Actor) || await access.HasPermission(Actor, facilityId, "TAO_DON");
        ViewBag.CanCheckIn = await access.HasOperationalPermission(Actor, facilityId, "CHECK_IN");
        ViewBag.CourtIds = await bookingService.PublicCourts.Where(s => s.CoSoId == facilityId).Select(s => s.Id).ToListAsync();
        return View(new OperationList(await q.Include(d=>d.ChiTietDatSans).ThenInclude(c=>c.San).OrderByDescending(d=>d.Id).Skip((page-1)*20).Take(20).ToListAsync(),facilityId,page,pages,date,status,phone));
    }
    public async Task<IActionResult> Details([FromServices] RefundService refunds, [FromServices] IRentalService rentals, [FromServices] IVoucherService vouchers, long id)
    {
        var model = await service.Details(Actor, id);
        var refundsList = await db.HoanTiens.AsNoTracking()
            .Where(h => h.ThanhToanDon.DonDatSanId == id)
            .OrderByDescending(h => h.Id)
            .ToListAsync();
        ViewBag.Refunds = refundsList;

        var activeSlot = model.Order.ChiTietDatSans.FirstOrDefault(c => c.TrangThaiSlot is not ("DA_DOI" or "DA_HUY"));
        var now = VietnamTime.Now;
        ViewBag.ServerNow = now;
        if (activeSlot is not null)
        {
            ViewBag.AvailableServices = await rentals.GetAvailableForSlotAsync(model.Order.CoSoId, activeSlot.NgaySuDung, activeSlot.GioBatDau, activeSlot.GioKetThuc, excludeOrderId: null);
            if (model.Order.NguoiDungId.HasValue && model.Order.TrangThai == "CHO_THANH_TOAN")
            {
                var eligible = Math.Max(0m, model.Order.TongTienSan + model.Order.TongTienDichVu);
                ViewBag.AvailableVouchers = await vouchers.GetAvailableForBookingAsync(model.Order.NguoiDungId.Value, model.Order.CoSoId, eligible, activeSlot.GioBatDau, activeSlot.GioKetThuc);
            }
        }
        ViewBag.RentalDetails = await db.ChiTietDichVuDons.AsNoTracking()
            .Include(x => x.DichVu)
            .Where(x => x.DonDatSanId == id)
            .OrderBy(x => x.Id)
            .ToListAsync();
        if (model.Cancel && model.Paid > 0 && model.Order.TrangThai is ("CHO_THANH_TOAN" or "DA_XAC_NHAN") && activeSlot is not null && VietnamTime.Start(activeSlot.NgaySuDung, activeSlot.GioBatDau) > now)
        {
            try { ViewBag.CancelPreview = await refunds.PreviewCancel(Actor, id); } catch { }
        }
        return View(model);
    }
    [HttpGet] public async Task<IActionResult> Counter(long facilityId)
    {
        await service.Require(Actor,facilityId,"TAO_DON");ViewBag.Courts=await db.Sans.Where(s=>s.CoSoId==facilityId && s.DangHoatDong && !s.DangBaoTri).ToListAsync();ViewBag.Slots=await db.KhungGioMacDinhs.Where(k=>k.CoSoId==facilityId).ToListAsync();return View(new CounterForm { FacilityId=facilityId });
    }
    [HttpPost] public async Task<IActionResult> Counter(CounterForm f) { if(!ModelState.IsValid) throw new BusinessException("Kiểm tra sân, ngày, tên và số điện thoại.");return RedirectToAction(nameof(Details),new { id=await service.Counter(Actor,f) }); }
    private IActionResult Done(long id) { TempData["SuccessMessage"]="Thao tác thành công.";return RedirectToAction(nameof(Details),new { id }); }
    [HttpPost] public async Task<IActionResult> Collect(CollectForm f) { if(!ModelState.IsValid) return BadRequest();await service.Collect(Actor,f);return Done(f.Id); }
    [HttpPost] public async Task<IActionResult> Confirm(OrderActionForm f) { if(!ModelState.IsValid)return BadRequest();await service.Confirm(Actor,f);return Done(f.Id); }
    [HttpPost] public async Task<IActionResult> CheckIn(OrderActionForm f) { if(!ModelState.IsValid)return BadRequest();await service.CheckIn(Actor,f);return Done(f.Id); }
    [HttpPost]
    public async Task<IActionResult> ScanCheckIn(long facilityId, string? code)
    {
        try
        {
            var orderId = await service.CheckInByCode(Actor, facilityId, code);
            TempData["SuccessMessage"] = "Check-in bằng QR thành công!";
            return RedirectToAction(nameof(Details), new { id = orderId });
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            return RedirectToAction(nameof(Index), new { facilityId });
        }
    }
    [HttpPost]
    public async Task<IActionResult> AddService([FromServices] IRentalService rentals, long id, List<OrderServiceSelection> services)
    {
        await rentals.AddServicesToExistingOrderAsync(Actor, id, services ?? []);
        TempData["SuccessMessage"] = "Đã thêm dịch vụ / đồ thuê vào đơn thành công.";
        return RedirectToAction(nameof(Details), new { id });
    }
    [HttpPost]
    public async Task<IActionResult> ApplyVoucher([FromServices] IVoucherService vouchers, long id, string code, string version)
    {
        try
        {
            var res = await vouchers.ApplyVoucherToExistingOrderAsync(Actor, id, code, version);
            TempData["SuccessMessage"] = $"Đã áp dụng voucher {res.MaVoucher} (giảm {res.DiscountAmount:N0} đ).";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id });
    }
    [HttpPost]
    public async Task<IActionResult> RemoveVoucher([FromServices] IVoucherService vouchers, long id, string version)
    {
        try
        {
            await vouchers.RemoveVoucherFromUnpaidOrderAsync(Actor, id, version);
            TempData["SuccessMessage"] = "Đã gỡ mã voucher khỏi đơn.";
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        return RedirectToAction(nameof(Details), new { id });
    }
    [HttpPost] public async Task<IActionResult> Complete(OrderActionForm f, bool confirmRentalsReturned = false, string depositRefundMethod = "VI") { if(!ModelState.IsValid)return BadRequest();await service.Complete(Actor,f,confirmRentalsReturned,depositRefundMethod);return Done(f.Id); }
    [HttpPost] public async Task<IActionResult> Cancel(OrderActionForm f) { if(!ModelState.IsValid)return BadRequest();await service.Cancel(Actor,f);return Done(f.Id); }
    [HttpPost] public async Task<IActionResult> CancelWithRefund([FromServices] RefundService refunds, OrderActionForm f) { if(!ModelState.IsValid)return BadRequest();await refunds.CancelWithRefund(Actor,f);return Done(f.Id); }
    [HttpPost] public async Task<IActionResult> CompleteManualRefund([FromServices] RefundService refunds, long orderId, long refundId, string? reference) { await refunds.CompleteManualRefund(Actor, refundId, reference); return Done(orderId); }
}
