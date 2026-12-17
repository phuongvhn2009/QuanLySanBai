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
        var baseQuery = db.DonDatSans.AsNoTracking().Where(d => d.CoSoId == facilityId);
        var q = baseQuery;
        if(date.HasValue) q=q.Where(d=>d.ChiTietDatSans.Any(c=>c.TrangThaiSlot!="DA_DOI" && c.NgaySuDung==date));
        if(!string.IsNullOrEmpty(status))q=q.Where(d=>d.TrangThai==status);
        if(phone is not null)q=q.Where(d=>d.SdtKhachHang.Contains(phone) || d.MaDatSan.Contains(phone) || d.TenKhachHang.Contains(phone));
        var pages=Math.Max(1,(int)Math.Ceiling(await q.CountAsync()/20d));page=Math.Clamp(page,1,pages);
        var orders = await q.Include(d => d.ChiTietDatSans).ThenInclude(c => c.San)
            .OrderByDescending(d => d.Id).Skip((page - 1) * 20).Take(20).ToListAsync();

        var access = new AccessService(db);
        ViewBag.CanCreate = await db.CoSos.AnyAsync(c => c.Id == facilityId && c.ChuSoHuuId == Actor) || await access.HasPermission(Actor, facilityId, "TAO_DON");
        ViewBag.CanCheckIn = await access.HasOperationalPermission(Actor, facilityId, "CHECK_IN");
        ViewBag.CourtIds = await bookingService.PublicCourts.Where(s => s.CoSoId == facilityId).Select(s => s.Id).ToListAsync();
        ViewBag.Facility = await db.CoSos.AsNoTracking().SingleOrDefaultAsync(c => c.Id == facilityId);

        var orderIds = orders.Select(o => o.Id).ToList();
        var paidMap = orderIds.Count == 0
            ? new Dictionary<long, decimal>()
            : await db.ThanhToanDons.AsNoTracking()
                .Where(t => orderIds.Contains(t.DonDatSanId) && t.TrangThai == "THANH_CONG")
                .GroupBy(t => t.DonDatSanId)
                .Select(g => new { OrderId = g.Key, Paid = g.Sum(x => x.SoTien) })
                .ToDictionaryAsync(x => x.OrderId, x => x.Paid);
        ViewBag.PaidMap = paidMap;

        var statusCounts = await baseQuery
            .GroupBy(d => d.TrangThai)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count);
        ViewBag.StatusCounts = statusCounts;
        ViewBag.TotalOrdersAll = statusCounts.Values.Sum();

        var scheduleDate = date ?? VietnamTime.Today;
        var weekday = VietnamTime.Weekday(scheduleDate);
        var dayHours = await db.LichHoatDongCoSos.AsNoTracking()
            .SingleOrDefaultAsync(h => h.CoSoId == facilityId && h.ThuTrongTuan == weekday);
        var now = VietnamTime.Now;
        var dayStart = scheduleDate.ToDateTime(TimeOnly.MinValue);
        var dayEnd = dayStart.AddDays(1);
        var activeSlotStatuses = new[] { "DA_XAC_NHAN", "DA_CHECK_IN", "HOAN_THANH", "VANG_MAT", "GIU_CHO" };
        var scheduleBookings = await db.ChiTietDatSans.AsNoTracking()
            .Where(c => c.DonDatSan.CoSoId == facilityId
                && c.NgaySuDung == scheduleDate
                && activeSlotStatuses.Contains(c.TrangThaiSlot)
                && (c.TrangThaiSlot != "GIU_CHO" || (c.DonDatSan.TrangThai == "CHO_THANH_TOAN" && c.DonDatSan.ThoiGianHetHanGiuCho > now)))
            .Select(c => new ScheduleCellBookingVM
            {
                SanId = c.SanId,
                KhungGioId = c.KhungGioId,
                DonDatSanId = c.DonDatSanId,
                MaDatSan = c.DonDatSan.MaDatSan,
                TenKhachHang = c.DonDatSan.TenKhachHang,
                SdtKhachHang = c.DonDatSan.SdtKhachHang,
                TrangThaiDon = c.DonDatSan.TrangThai,
                TrangThaiSlot = c.TrangThaiSlot
            })
            .ToListAsync();

        var scheduleLocks = await db.LichKhoaSans.AsNoTracking()
            .Where(l => l.San.CoSoId == facilityId && l.TrangThai == "DANG_AP_DUNG" && l.BatDauLuc < dayEnd && l.KetThucLuc > dayStart)
            .ToListAsync();

        ViewBag.ScheduleGrid = new FacilityScheduleGridVM
        {
            Date = scheduleDate,
            IsClosedDay = dayHours?.NghiCaNgay == true,
            Courts = await db.Sans.AsNoTracking().Where(s => s.CoSoId == facilityId && s.DangHoatDong).OrderBy(s => s.TenSan).ToListAsync(),
            Slots = await db.KhungGioMacDinhs.AsNoTracking().Where(k => k.CoSoId == facilityId).OrderBy(k => k.GioBatDau).ToListAsync(),
            Bookings = scheduleBookings,
            Locks = scheduleLocks
        };

        return View(new OperationList(orders, facilityId, page, pages, date, status, phone));
    }
    public async Task<IActionResult> Details([FromServices] RefundService refunds, [FromServices] IRentalService rentals, [FromServices] IVoucherService vouchers, long id)
    {
        var model = await service.Details(Actor, id);
        var refundsList = await db.HoanTiens.AsNoTracking()
            .Where(h => h.ThanhToanDon.DonDatSanId == id)
            .OrderByDescending(h => h.Id)
            .ToListAsync();
        ViewBag.Refunds = refundsList;

        var activeSlots = OrderFinance.ActiveSlotsOrdered(model.Order.ChiTietDatSans);
        var activeSlot = activeSlots.FirstOrDefault();
        var lastActiveSlot = activeSlots.LastOrDefault();
        var now = VietnamTime.Now;
        ViewBag.ServerNow = now;
        var access = new AccessService(db);
        var isHoldExpired = model.Order.TrangThai == "CHO_THANH_TOAN" && (!model.Order.ThoiGianHetHanGiuCho.HasValue || model.Order.ThoiGianHetHanGiuCho.Value <= now);
        var canCounterService = model.Collect
            || await access.HasOperationalPermission(Actor, model.Order.CoSoId, "TAO_DON")
            || await access.HasOperationalPermission(Actor, model.Order.CoSoId, "CHECK_IN");
        ViewBag.CanAddService = canCounterService
            && !isHoldExpired
            && model.Order.TrangThai is ("CHO_THANH_TOAN" or "DA_XAC_NHAN" or "DANG_SU_DUNG");
        ViewBag.CanReschedule = activeSlot is not null
            && !isHoldExpired
            && model.Order.TrangThai is ("CHO_THANH_TOAN" or "DA_XAC_NHAN")
            && activeSlot.ChinhSachHuyDoi?.ChoPhepDoiLich == true
            && VietnamTime.Start(activeSlot.NgaySuDung, activeSlot.GioBatDau) > now
            && await access.HasOperationalPermission(Actor, model.Order.CoSoId, "DOI_HUY_DON");
        if (activeSlot is not null && lastActiveSlot is not null)
        {
            ViewBag.AvailableServices = await rentals.GetAvailableForSlotAsync(model.Order.CoSoId, activeSlot.NgaySuDung, activeSlot.GioBatDau, lastActiveSlot.GioKetThuc, excludeOrderId: null);
            if (model.Order.NguoiDungId.HasValue && model.Order.TrangThai == "CHO_THANH_TOAN")
            {
                var eligible = Math.Max(0m, model.Order.TongTienSan + model.Order.TongTienDichVu);
                ViewBag.AvailableVouchers = await vouchers.GetAvailableForBookingAsync(model.Order.NguoiDungId.Value, model.Order.CoSoId, eligible, activeSlot.GioBatDau, lastActiveSlot.GioKetThuc);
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
    [HttpGet] public async Task<IActionResult> Counter(long facilityId, long? courtId = null, int? slotId = null, DateOnly? date = null)
    {
        await service.Require(Actor,facilityId,"TAO_DON");
        ViewBag.Courts=await db.Sans.Where(s=>s.CoSoId==facilityId && s.DangHoatDong && !s.DangBaoTri).OrderBy(s=>s.TenSan).ToListAsync();
        ViewBag.Slots=await db.KhungGioMacDinhs.Where(k=>k.CoSoId==facilityId).OrderBy(k=>k.GioBatDau).ToListAsync();
        var form = new CounterForm { FacilityId = facilityId };
        if (courtId.HasValue) form.CourtId = courtId.Value;
        if (slotId.HasValue) form.SlotId = slotId.Value;
        if (date.HasValue && date.Value >= VietnamTime.Today) form.Date = date.Value;
        return View(form);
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

    [HttpGet]
    public async Task<IActionResult> DoiLich([FromServices] RescheduleService reschedules, long id, DateOnly? date)
    {
        try
        {
            var model = await reschedules.GetRescheduleOptions(Actor, id, date);
            return View(model);
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            return RedirectToAction(nameof(Details), new { id });
        }
    }

    [HttpPost]
    public async Task<IActionResult> DoiLich([FromServices] RescheduleService reschedules, RescheduleForm f)
    {
        if (f.OrderId <= 0)
            return RedirectToAction("Index", "Home", new { area = "CoSo" });
        if (!ModelState.IsValid || f.NewCourtId <= 0 || (f.NewSlotId <= 0 && f.NewSlotIds.Count == 0))
        {
            TempData["ErrorMessage"] = "Thông tin đổi lịch không hợp lệ.";
            return RedirectToAction(nameof(DoiLich), new { id = f.OrderId, date = f.NewDate });
        }
        try
        {
            await reschedules.ExecuteReschedule(Actor, f);
            TempData["SuccessMessage"] = "Đổi lịch cho đơn thành công!";
            return RedirectToAction(nameof(Details), new { id = f.OrderId });
        }
        catch (BusinessException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            return RedirectToAction(nameof(DoiLich), new { id = f.OrderId, date = f.NewDate });
        }
    }
}
