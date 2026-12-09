using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Services;
namespace QuanLySanBai.Controllers;
public class CourtsController(QuanLySanBaiContext db, BookingService service) : Controller
{
    public async Task<IActionResult> Index(int? sportId,int? courtTypeId,string? area,DateOnly? date,long? selectedCourtId=null,int page=1)
    {
        if(!ModelState.IsValid || page<1 || page>10000) return BadRequest();
        var query=service.PublicCourts
            .Include(s=>s.CoSo)
            .Include(s=>s.LoaiSan).ThenInclude(t=>t.MonTheThao)
            .Include(s=>s.HinhAnhSans)
            .AsQueryable();
        if(sportId.HasValue) query=query.Where(s=>s.LoaiSan.MonTheThaoId==sportId);
        if(courtTypeId.HasValue) query=query.Where(s=>s.LoaiSanId==courtTypeId);
        if(!string.IsNullOrWhiteSpace(area)) query=query.Where(s=>s.CoSo.DiaChi.Contains(area));
        List<Models.Entities.San> courts;
        if(date.HasValue)
        {
            // Filter availability before paging, so unavailable courts cannot hide later matches.
            var candidates=await query.OrderBy(s=>s.Id).ToListAsync();
            var filtered=new List<Models.Entities.San>();
            foreach(var s in candidates) if((await service.Calendar(s.Id,date.Value))?.Slots.Any(k=>k.CanBook)==true) filtered.Add(s);
            courts=filtered.Skip((page-1)*24).Take(24).ToList();
        }
        else courts=await query.OrderBy(s=>s.Id).Skip((page-1)*24).Take(24).ToListAsync();

        var courtIds = courts.Select(c => c.Id).ToList();
        var refDate = date ?? VietnamTime.Today;
        var minPrices = courtIds.Count == 0
            ? new Dictionary<long, decimal>()
            : await db.BangGia.AsNoTracking()
                .Where(g => courtIds.Contains(g.SanId) && g.DangApDung && g.NgayHieuLucTu <= refDate && (g.NgayHieuLucDen == null || g.NgayHieuLucDen >= refDate))
                .GroupBy(g => g.SanId)
                .Select(g => new { SanId = g.Key, MinPrice = g.Min(x => x.GiaThue) })
                .ToDictionaryAsync(x => x.SanId, x => x.MinPrice);

        var previewTarget = (selectedCourtId.HasValue ? courts.FirstOrDefault(c => c.Id == selectedCourtId.Value) : null) ?? courts.FirstOrDefault();
        ViewBag.PreviewCalendar = previewTarget is not null ? await service.Calendar(previewTarget.Id, refDate) : null;
        ViewBag.MinPrices = minPrices;
        if (User.Identity?.IsAuthenticated == true)
        {
            var uid = AccessService.UserId(User);
            ViewBag.WalletBalance = await db.ViNguoiDungs.AsNoTracking()
                .Where(w => w.NguoiDungId == uid)
                .Select(w => (decimal?)w.SoDuKhaDung)
                .SingleOrDefaultAsync() ?? 0m;
        }
        ViewBag.Sports=await db.MonTheThaos.AsNoTracking().Where(m=>m.TrangThai).OrderBy(m=>m.TenMon).ToListAsync();
        ViewBag.CourtTypes=await db.LoaiSans.AsNoTracking().Include(t=>t.MonTheThao).Where(t=>t.MonTheThao.TrangThai).OrderBy(t=>t.MonTheThao.TenMon).ThenBy(t=>t.TenLoai).ToListAsync();
        ViewBag.Date=date; ViewBag.Area=area; ViewBag.SportId=sportId; ViewBag.CourtTypeId=courtTypeId; ViewBag.Page=page; ViewBag.SelectedCourtId=previewTarget?.Id;
        return View(courts);
    }
    public async Task<IActionResult> Details([FromServices] IReviewService reviews, long id, DateOnly? date, int? star = null, int reviewPage = 1)
    {
        if(!ModelState.IsValid) return BadRequest();
        var calendar=await service.Calendar(id,date ?? VietnamTime.Today);
        if (calendar is null) return NotFound();
        ViewBag.ReviewsPage = await reviews.GetFacilityReviewsAsync(calendar.Court.CoSoId, id, star, reviewPage);
        if (User.Identity?.IsAuthenticated == true)
        {
            var uid = AccessService.UserId(User);
            ViewBag.WalletBalance = await db.ViNguoiDungs.AsNoTracking()
                .Where(w => w.NguoiDungId == uid)
                .Select(w => (decimal?)w.SoDuKhaDung)
                .SingleOrDefaultAsync() ?? 0m;
            var targetDate = calendar.Date;
            var mySlots = await db.ChiTietDatSans.AsNoTracking()
                .Where(c => c.SanId == id
                    && c.NgaySuDung == targetDate
                    && c.DonDatSan.NguoiDungId == uid
                    && c.TrangThaiSlot != "DA_HUY"
                    && c.TrangThaiSlot != "DA_DOI"
                    && c.DonDatSan.TrangThai != "DA_HUY"
                    && c.DonDatSan.TrangThai != "HET_HAN")
                .Select(c => new { c.KhungGioId, c.DonDatSanId, c.DonDatSan.TrangThai })
                .ToListAsync();
            ViewBag.MySlotOrders = mySlots
                .GroupBy(x => x.KhungGioId)
                .ToDictionary(g => g.Key, g => (g.First().DonDatSanId, g.First().TrangThai));
        }
        return View(calendar);
    }

    [HttpGet]
    public async Task<IActionResult> AvailableServices([FromServices] IRentalService rentals, long courtId, DateOnly date, int slotId)
    {
        var court = await service.PublicCourts.AsNoTracking().SingleOrDefaultAsync(s => s.Id == courtId);
        if (court is null) return NotFound();
        var slot = await db.KhungGioMacDinhs.AsNoTracking().SingleOrDefaultAsync(k => k.Id == slotId && k.CoSoId == court.CoSoId);
        if (slot is null) return BadRequest();
        var items = await rentals.GetAvailableForSlotAsync(court.CoSoId, date, slot.GioBatDau, slot.GioKetThuc);
        return Json(items);
    }

    [HttpGet]
    public async Task<IActionResult> AvailableVouchers([FromServices] IVoucherService vouchers, long courtId, DateOnly date, int slotId, decimal serviceAmount = 0m)
    {
        var court = await service.PublicCourts.AsNoTracking().SingleOrDefaultAsync(s => s.Id == courtId);
        if (court is null) return NotFound();
        var slot = await db.KhungGioMacDinhs.AsNoTracking().SingleOrDefaultAsync(k => k.Id == slotId && k.CoSoId == court.CoSoId);
        if (slot is null) return BadRequest();
        var weekday = VietnamTime.Weekday(date);
        var price = await db.BangGia.AsNoTracking().SingleOrDefaultAsync(p =>
            p.SanId == courtId && p.KhungGioId == slotId && p.ThuTrongTuan == weekday && p.DangApDung &&
            p.NgayHieuLucTu <= date && (p.NgayHieuLucDen == null || p.NgayHieuLucDen >= date));
        var eligible = Math.Max(0m, (price?.GiaThue ?? 0m) + Math.Max(0m, serviceAmount));
        var uid = User.Identity?.IsAuthenticated == true ? AccessService.UserId(User) : 0;
        var list = await vouchers.GetAvailableForBookingAsync(uid, court.CoSoId, eligible, slot.GioBatDau, slot.GioKetThuc);
        return Json(list);
    }

    [HttpPost]
    public async Task<IActionResult> PreviewVoucher([FromServices] IVoucherService vouchers, long courtId, DateOnly date, int slotId, string? code, decimal serviceAmount = 0m, decimal rentalDeposit = 0m)
    {
        var court = await service.PublicCourts.AsNoTracking().SingleOrDefaultAsync(s => s.Id == courtId);
        if (court is null) return NotFound();
        var slot = await db.KhungGioMacDinhs.AsNoTracking().SingleOrDefaultAsync(k => k.Id == slotId && k.CoSoId == court.CoSoId);
        if (slot is null) return BadRequest();
        var weekday = VietnamTime.Weekday(date);
        var price = await db.BangGia.AsNoTracking().SingleOrDefaultAsync(p =>
            p.SanId == courtId && p.KhungGioId == slotId && p.ThuTrongTuan == weekday && p.DangApDung &&
            p.NgayHieuLucTu <= date && (p.NgayHieuLucDen == null || p.NgayHieuLucDen >= date));
        var courtAmount = price?.GiaThue ?? 0m;
        var courtDeposit = price?.TienCocToiThieu ?? 0m;
        var uid = User.Identity?.IsAuthenticated == true ? AccessService.UserId(User) : 0;
        var res = await vouchers.ValidateVoucherAsync(
            uid,
            court.CoSoId,
            code,
            courtAmount,
            Math.Max(0m, serviceAmount),
            courtDeposit,
            Math.Max(0m, rentalDeposit),
            slot.GioBatDau,
            slot.GioKetThuc);
        return Json(res);
    }
}
