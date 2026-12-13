using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;
namespace QuanLySanBai.Areas.CoSo.Controllers;
[Area("CoSo"), Authorize]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public class HomeController(QuanLySanBaiContext db, AccessService access) : Controller
{
    private static readonly string[] RevenueStatuses = ["HOAN_THANH", "DA_XAC_NHAN", "DANG_SU_DUNG"];

    public async Task<IActionResult> Index(long? coSoId)
    {
        var id = AccessService.UserId(User);
        var facilities = await db.CoSos.AsNoTracking()
            .Where(c => c.ChuSoHuuId == id || (c.TrangThaiDuyet == "DA_DUYET" && c.ThanhVienCoSos.Any(m => m.NguoiDungId == id && m.TrangThaiHoatDong)))
            .OrderBy(c => c.Id)
            .ToListAsync();
        var managedIds = new List<long>();
        foreach (var facility in facilities)
            if (await access.CanManage(id, facility.Id)) managedIds.Add(facility.Id);
        ViewBag.ManagedIds = managedIds;

        var facilityIds = facilities.Select(f => f.Id).ToList();
        var stats = facilityIds.ToDictionary(fid => fid, _ => new CoSoSummaryStat());
        if (facilityIds.Count > 0)
        {
            var today = VietnamTime.Today;
            var monthStart = new DateTime(today.Year, today.Month, 1);
            var tomorrowStart = today.ToDateTime(TimeOnly.MinValue).AddDays(1);

            var courtStats = await db.Sans.AsNoTracking()
                .Where(s => facilityIds.Contains(s.CoSoId))
                .GroupBy(s => s.CoSoId)
                .Select(g => new
                {
                    CoSoId = g.Key,
                    Total = g.Count(),
                    Active = g.Count(s => s.DangHoatDong && !s.DangBaoTri)
                })
                .ToListAsync();
            foreach (var cs in courtStats)
            {
                stats[cs.CoSoId].TotalCourts = cs.Total;
                stats[cs.CoSoId].ActiveCourts = cs.Active;
            }

            var todaySlots = await db.ChiTietDatSans.AsNoTracking()
                .Where(c => facilityIds.Contains(c.DonDatSan.CoSoId)
                    && c.NgaySuDung == today
                    && c.TrangThaiSlot != "DA_HUY"
                    && c.TrangThaiSlot != "DA_DOI"
                    && c.DonDatSan.TrangThai != "DA_HUY"
                    && c.DonDatSan.TrangThai != "HET_HAN")
                .GroupBy(c => c.DonDatSan.CoSoId)
                .Select(g => new
                {
                    CoSoId = g.Key,
                    OrdersCount = g.Select(x => x.DonDatSanId).Distinct().Count()
                })
                .ToListAsync();
            foreach (var ts in todaySlots)
                stats[ts.CoSoId].TodayOrders = ts.OrdersCount;

            var pendingCounts = await db.DonDatSans.AsNoTracking()
                .Where(d => facilityIds.Contains(d.CoSoId) && d.TrangThai == "CHO_THANH_TOAN")
                .GroupBy(d => d.CoSoId)
                .Select(g => new { CoSoId = g.Key, Count = g.Count() })
                .ToListAsync();
            foreach (var pc in pendingCounts)
                stats[pc.CoSoId].PendingOrders = pc.Count;

            var revenueRows = await db.DonDatSans.AsNoTracking()
                .Where(d => facilityIds.Contains(d.CoSoId)
                    && d.NgayTao >= monthStart
                    && d.NgayTao < tomorrowStart
                    && RevenueStatuses.Contains(d.TrangThai))
                .GroupBy(d => d.CoSoId)
                .Select(g => new { CoSoId = g.Key, Total = g.Sum(x => (decimal?)x.TongTienPhaiTra) ?? 0m })
                .ToListAsync();
            foreach (var rr in revenueRows)
                stats[rr.CoSoId].MonthlyRevenue = rr.Total;
        }
        ViewBag.Stats = stats;

        if (coSoId.HasValue)
        {
            if (!await access.HasPermission(id, coSoId.Value, "XEM_LICH")) return Forbid();
            return View("Index");
        }
        return View("Facilities", facilities);
    }
}
