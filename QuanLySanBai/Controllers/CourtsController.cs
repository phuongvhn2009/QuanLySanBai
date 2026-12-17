using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Controllers;

public class CourtsController(QuanLySanBaiContext db, BookingService service) : Controller
{
    public async Task<IActionResult> Index(
        int? sportId,
        int? courtTypeId,
        long? facilityId,
        string? area,
        DateOnly? date,
        long? selectedCourtId = null,
        DateOnly? previewDate = null,
        string? sort = null,
        string? view = null,
        bool onlyAvailable = false,
        int page = 1)
    {
        if (!ModelState.IsValid || page < 1 || page > 10000) return BadRequest();

        var viewMode = string.Equals(view, "courts", StringComparison.OrdinalIgnoreCase)
            ? "courts"
            : "facilities";

        var query = service.PublicCourts
            .Include(s => s.CoSo)
            .Include(s => s.LoaiSan).ThenInclude(t => t.MonTheThao)
            .Include(s => s.HinhAnhSans)
            .AsQueryable();

        if (sportId.HasValue)
            query = query.Where(s => s.LoaiSan.MonTheThaoId == sportId);

        if (courtTypeId.HasValue)
            query = query.Where(s => s.LoaiSanId == courtTypeId.Value);

        if (facilityId.HasValue)
            query = query.Where(s => s.CoSoId == facilityId.Value);

        if (!string.IsNullOrWhiteSpace(area))
        {
            var term = area.Trim();
            query = query.Where(s =>
                s.CoSo.DiaChi.Contains(term)
                || s.CoSo.TenCoSo.Contains(term)
                || s.TenSan.Contains(term)
                || s.LoaiSan.TenLoai.Contains(term));
        }

        var candidates = await query.OrderBy(s => s.Id).ToListAsync();
        var refDate = date ?? VietnamTime.Today;
        var candidateIds = candidates.Select(c => c.Id).ToList();

        var minPrices = candidateIds.Count == 0
            ? new Dictionary<long, decimal>()
            : await db.BangGia.AsNoTracking()
                .Where(g => candidateIds.Contains(g.SanId)
                    && g.DangApDung
                    && g.NgayHieuLucTu <= refDate
                    && (g.NgayHieuLucDen == null || g.NgayHieuLucDen >= refDate))
                .GroupBy(g => g.SanId)
                .Select(g => new { SanId = g.Key, MinPrice = g.Min(x => x.GiaThue) })
                .ToDictionaryAsync(x => x.SanId, x => x.MinPrice);

        // Batch-load open slot counts & earliest slot labels in O(1) SQL queries regardless of court count.
        var summaries = await service.BatchDaySummaries(candidates, refDate);
        var openCounts = new Dictionary<long, int>(candidates.Count);
        var nextOpenTimes = new Dictionary<long, string>(candidates.Count);
        foreach (var (cid, info) in summaries)
        {
            openCounts[cid] = info.OpenCount;
            if (!string.IsNullOrEmpty(info.NextOpenTime))
                nextOpenTimes[cid] = info.NextOpenTime;
        }

        IEnumerable<Models.Entities.San> filtered = candidates;
        if (date.HasValue || onlyAvailable)
            filtered = filtered.Where(s => openCounts.GetValueOrDefault(s.Id, 0) > 0);

        var normalizedSort = (sort ?? "").Trim().ToLowerInvariant();
        filtered = normalizedSort switch
        {
            "price_asc" => filtered
                .OrderByDescending(s => !s.DangBaoTri && openCounts.GetValueOrDefault(s.Id, 0) > 0)
                .ThenBy(s => minPrices.TryGetValue(s.Id, out var p) ? p : decimal.MaxValue)
                .ThenBy(s => s.Id),
            "price_desc" => filtered
                .OrderByDescending(s => !s.DangBaoTri && openCounts.GetValueOrDefault(s.Id, 0) > 0)
                .ThenByDescending(s => minPrices.TryGetValue(s.Id, out var p) ? p : -1m)
                .ThenBy(s => s.Id),
            "rating_desc" => filtered
                .OrderByDescending(s => !s.DangBaoTri && openCounts.GetValueOrDefault(s.Id, 0) > 0)
                .ThenByDescending(s => s.CoSo.DiemDanhGiaTrungBinh)
                .ThenByDescending(s => s.CoSo.SoLuotDanhGia)
                .ThenBy(s => s.Id),
            _ => filtered
                .OrderByDescending(s => !s.DangBaoTri && openCounts.GetValueOrDefault(s.Id, 0) > 0)
                .ThenByDescending(s => openCounts.GetValueOrDefault(s.Id, 0))
                .ThenByDescending(s => s.CoSo.DiemDanhGiaTrungBinh)
                .ThenBy(s => s.Id)
        };

        var orderedList = filtered.ToList();
        var totalMatches = orderedList.Count;

        var facilityBuckets = orderedList
            .GroupBy(s => s.CoSoId)
            .Select(g => new
            {
                CoSoId = g.Key,
                CoSo = g.First().CoSo,
                Courts = g.ToList(),
                HasOpen = g.Any(s => !s.DangBaoTri && openCounts.GetValueOrDefault(s.Id, 0) > 0),
                TotalOpen = g.Sum(s => openCounts.GetValueOrDefault(s.Id, 0)),
                MinPrice = g.Select(s => minPrices.TryGetValue(s.Id, out var p) ? (decimal?)p : null)
                    .Where(p => p.HasValue)
                    .Min(),
                MaxPrice = g.Select(s => minPrices.TryGetValue(s.Id, out var p) ? (decimal?)p : null)
                    .Where(p => p.HasValue)
                    .Max()
            });

        facilityBuckets = normalizedSort switch
        {
            "price_asc" => facilityBuckets
                .OrderByDescending(f => f.HasOpen)
                .ThenBy(f => f.MinPrice ?? decimal.MaxValue)
                .ThenBy(f => f.CoSoId),
            "price_desc" => facilityBuckets
                .OrderByDescending(f => f.HasOpen)
                .ThenByDescending(f => f.MaxPrice ?? -1m)
                .ThenBy(f => f.CoSoId),
            "rating_desc" => facilityBuckets
                .OrderByDescending(f => f.HasOpen)
                .ThenByDescending(f => f.CoSo.DiemDanhGiaTrungBinh)
                .ThenByDescending(f => f.CoSo.SoLuotDanhGia)
                .ThenBy(f => f.CoSoId),
            _ => facilityBuckets
                .OrderByDescending(f => f.HasOpen)
                .ThenByDescending(f => f.TotalOpen)
                .ThenByDescending(f => f.CoSo.DiemDanhGiaTrungBinh)
                .ThenBy(f => f.CoSoId)
        };

        var orderedFacilities = facilityBuckets.ToList();
        var totalFacilities = orderedFacilities.Count;

        const int pageSize = 12;
        int totalPages;
        List<Models.Entities.San> courts;
        if (viewMode == "courts")
        {
            totalPages = Math.Max(1, (int)Math.Ceiling(totalMatches / (double)pageSize));
            if (page > totalPages) page = totalPages;
            courts = orderedList.Skip((page - 1) * pageSize).Take(pageSize).ToList();
            ViewBag.PagedFacilityOrder = new List<long>();
        }
        else
        {
            totalPages = Math.Max(1, (int)Math.Ceiling(totalFacilities / (double)pageSize));
            if (page > totalPages) page = totalPages;
            var pagedFacilities = orderedFacilities.Skip((page - 1) * pageSize).Take(pageSize).ToList();
            courts = pagedFacilities.SelectMany(f => f.Courts).ToList();
            ViewBag.PagedFacilityOrder = pagedFacilities.Select(f => f.CoSoId).ToList();
        }

        var now = VietnamTime.Now;
        var activeVouchers = await db.Vouchers.AsNoTracking()
            .Where(v => v.TrangThai
                && v.NgayBatDau <= now
                && v.NgayKetThuc >= now
                && v.SoLuongDaDung < v.SoLuongTong)
            .Select(v => new { v.LoaiPhatHanh, v.CoSoId })
            .ToListAsync();
        var hasGlobalVoucher = activeVouchers.Any(v => v.LoaiPhatHanh == "TOAN_SAN");
        var voucherFacilityIds = activeVouchers
            .Where(v => v.CoSoId.HasValue)
            .Select(v => v.CoSoId!.Value)
            .ToHashSet();

        var previewTarget = (selectedCourtId.HasValue ? courts.FirstOrDefault(c => c.Id == selectedCourtId.Value) : null) ?? courts.FirstOrDefault();
        var panelDate = previewDate ?? refDate;
        ViewBag.PreviewCalendar = previewTarget is not null
            ? await service.Calendar(previewTarget.Id, panelDate)
            : null;
        ViewBag.PreviewDate = panelDate;
        ViewBag.MinPrices = minPrices;
        ViewBag.OpenCounts = openCounts;
        ViewBag.NextOpenTimes = nextOpenTimes;
        ViewBag.HasGlobalVoucher = hasGlobalVoucher;
        ViewBag.VoucherFacilityIds = voucherFacilityIds;
        ViewBag.TotalMatches = totalMatches;
        ViewBag.TotalFacilities = totalFacilities;
        ViewBag.TotalPages = totalPages;
        ViewBag.PageSize = pageSize;
        ViewBag.RefDate = refDate;
        ViewBag.Sort = normalizedSort;
        ViewBag.ViewMode = viewMode;
        ViewBag.OnlyAvailable = onlyAvailable;
        ViewBag.FacilityId = facilityId;

        if (User.Identity?.IsAuthenticated == true)
        {
            var uid = AccessService.UserId(User);
            ViewBag.WalletBalance = await db.ViNguoiDungs.AsNoTracking()
                .Where(w => w.NguoiDungId == uid)
                .Select(w => (decimal?)w.SoDuKhaDung)
                .SingleOrDefaultAsync() ?? 0m;
            var isLocked = await db.NguoiDungs.AsNoTracking()
                .Where(u => u.Id == uid)
                .Select(u => u.BiKhoaDatSan)
                .SingleOrDefaultAsync();
            ViewBag.IsBookingLocked = isLocked;
            ViewBag.UnpaidNoShow = isLocked ? await OrderFinance.GetUnpaidNoShowOrderAsync(db, uid) : null;
        }
        ViewBag.Facilities = await db.CoSos.AsNoTracking()
            .Where(c => c.TrangThaiDuyet == "DA_DUYET"
                && c.DangHoatDong
                && c.Sans.Any(s => s.DangHoatDong))
            .OrderBy(c => c.TenCoSo)
            .ToListAsync();
        ViewBag.Sports = await db.MonTheThaos.AsNoTracking()
            .Where(m => m.TrangThai)
            .OrderBy(m => m.TenMon)
            .ToListAsync();
        ViewBag.CourtTypes = await db.LoaiSans.AsNoTracking()
            .Include(t => t.MonTheThao)
            .Where(t => t.MonTheThao.TrangThai)
            .OrderBy(t => t.MonTheThao.TenMon)
            .ThenBy(t => t.TenLoai)
            .ToListAsync();
        ViewBag.Date = date;
        ViewBag.Area = area;
        ViewBag.SportId = sportId;
        ViewBag.CourtTypeId = courtTypeId;
        ViewBag.Page = page;
        ViewBag.SelectedCourtId = previewTarget?.Id;
        return View(courts);
    }

    public async Task<IActionResult> Details([FromServices] IReviewService reviews, long id, DateOnly? date, int? star = null, int reviewPage = 1)
    {
        if (!ModelState.IsValid) return BadRequest();
        var calendar = await service.Calendar(id, date ?? VietnamTime.Today);
        if (calendar is null) return NotFound();
        ViewBag.ReviewsPage = await reviews.GetFacilityReviewsAsync(calendar.Court.CoSoId, id, star, reviewPage);
        if (User.Identity?.IsAuthenticated == true)
        {
            var uid = AccessService.UserId(User);
            ViewBag.WalletBalance = await db.ViNguoiDungs.AsNoTracking()
                .Where(w => w.NguoiDungId == uid)
                .Select(w => (decimal?)w.SoDuKhaDung)
                .SingleOrDefaultAsync() ?? 0m;
            var isLocked = await db.NguoiDungs.AsNoTracking()
                .Where(u => u.Id == uid)
                .Select(u => u.BiKhoaDatSan)
                .SingleOrDefaultAsync();
            ViewBag.IsBookingLocked = isLocked;
            ViewBag.UnpaidNoShow = isLocked ? await OrderFinance.GetUnpaidNoShowOrderAsync(db, uid) : null;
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

    private async Task<List<Models.Entities.KhungGioMacDinh>?> ResolveSlotsAsync(long coSoId, int? slotId, string? slotIds)
    {
        var ids = new List<int>();
        if (!string.IsNullOrWhiteSpace(slotIds))
        {
            foreach (var part in slotIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(part, out var parsed) && parsed > 0 && !ids.Contains(parsed))
                    ids.Add(parsed);
            }
        }
        if (ids.Count == 0 && slotId is > 0)
            ids.Add(slotId.Value);
        if (ids.Count == 0 || ids.Count > BookingService.MaxSlotsPerOrder)
            return null;

        var slots = await db.KhungGioMacDinhs.AsNoTracking()
            .Where(k => k.CoSoId == coSoId && ids.Contains(k.Id))
            .OrderBy(k => k.GioBatDau)
            .ToListAsync();
        return slots.Count == ids.Count ? slots : null;
    }

    [HttpGet]
    public async Task<IActionResult> AvailableServices([FromServices] IRentalService rentals, long courtId, DateOnly date, int? slotId = null, string? slotIds = null)
    {
        var court = await service.PublicCourts.AsNoTracking().SingleOrDefaultAsync(s => s.Id == courtId);
        if (court is null) return NotFound();
        var slots = await ResolveSlotsAsync(court.CoSoId, slotId, slotIds);
        if (slots is null) return BadRequest();
        var items = await rentals.GetAvailableForSlotAsync(court.CoSoId, date, slots[0].GioBatDau, slots[^1].GioKetThuc);
        return Json(items);
    }

    [HttpGet]
    public async Task<IActionResult> AvailableVouchers([FromServices] IVoucherService vouchers, long courtId, DateOnly date, int? slotId = null, string? slotIds = null, decimal serviceAmount = 0m)
    {
        var court = await service.PublicCourts.AsNoTracking().SingleOrDefaultAsync(s => s.Id == courtId);
        if (court is null) return NotFound();
        var slots = await ResolveSlotsAsync(court.CoSoId, slotId, slotIds);
        if (slots is null) return BadRequest();
        var weekday = VietnamTime.Weekday(date);
        var ids = slots.Select(s => s.Id).ToList();
        var prices = await db.BangGia.AsNoTracking().Where(p =>
            p.SanId == courtId && ids.Contains(p.KhungGioId) && p.ThuTrongTuan == weekday && p.DangApDung &&
            p.NgayHieuLucTu <= date && (p.NgayHieuLucDen == null || p.NgayHieuLucDen >= date)).ToListAsync();
        var eligible = Math.Max(0m, prices.Sum(p => p.GiaThue) + Math.Max(0m, serviceAmount));
        var uid = User.Identity?.IsAuthenticated == true ? AccessService.UserId(User) : 0;
        var list = await vouchers.GetAvailableForBookingAsync(uid, court.CoSoId, eligible, slots[0].GioBatDau, slots[^1].GioKetThuc);
        return Json(list);
    }

    [HttpPost]
    public async Task<IActionResult> PreviewVoucher([FromServices] IVoucherService vouchers, long courtId, DateOnly date, int? slotId = null, string? slotIds = null, string? code = null, decimal serviceAmount = 0m, decimal rentalDeposit = 0m)
    {
        var court = await service.PublicCourts.AsNoTracking().SingleOrDefaultAsync(s => s.Id == courtId);
        if (court is null) return NotFound();
        var slots = await ResolveSlotsAsync(court.CoSoId, slotId, slotIds);
        if (slots is null) return BadRequest();
        var weekday = VietnamTime.Weekday(date);
        var ids = slots.Select(s => s.Id).ToList();
        var prices = await db.BangGia.AsNoTracking().Where(p =>
            p.SanId == courtId && ids.Contains(p.KhungGioId) && p.ThuTrongTuan == weekday && p.DangApDung &&
            p.NgayHieuLucTu <= date && (p.NgayHieuLucDen == null || p.NgayHieuLucDen >= date)).ToListAsync();
        var courtAmount = prices.Sum(p => p.GiaThue);
        var courtDeposit = prices.Sum(p => p.TienCocToiThieu);
        var uid = User.Identity?.IsAuthenticated == true ? AccessService.UserId(User) : 0;
        var res = await vouchers.ValidateVoucherAsync(
            uid,
            court.CoSoId,
            code,
            courtAmount,
            Math.Max(0m, serviceAmount),
            courtDeposit,
            Math.Max(0m, rentalDeposit),
            slots[0].GioBatDau,
            slots[^1].GioKetThuc);
        return Json(res);
    }
}
