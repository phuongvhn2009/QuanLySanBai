using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Areas.CoSo.Controllers;

[Area("CoSo"), Authorize]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public class ThongKeController(QuanLySanBaiContext db, AccessService access) : Controller
{
    private static readonly string[] ValidRevenueStatuses = ["HOAN_THANH", "DA_XAC_NHAN", "DANG_SU_DUNG"];

    [HttpGet("/CoSo/ThongKe")]
    [HttpGet("/Admin/ThongKe")]
    public async Task<IActionResult> Index(DateTime? fromDate, DateTime? toDate, long? facilityId)
    {
        var isAdmin = User.IsInRole("ADMIN");
        var userId = AccessService.UserId(User);

        long? coSoId = null;
        List<Models.Entities.CoSo> facilities;

        if (isAdmin)
        {
            facilities = await db.CoSos.AsNoTracking()
                .OrderBy(c => c.TenCoSo)
                .ToListAsync();
            if (facilityId.HasValue)
            {
                if (!facilities.Any(f => f.Id == facilityId.Value))
                    return NotFound();
                coSoId = facilityId.Value;
            }
        }
        else
        {
            var candidates = await db.CoSos.AsNoTracking()
                .Where(c => c.ChuSoHuuId == userId ||
                    (c.TrangThaiDuyet == "DA_DUYET" && c.ThanhVienCoSos.Any(m => m.NguoiDungId == userId && m.TrangThaiHoatDong)))
                .OrderBy(c => c.TenCoSo)
                .ToListAsync();

            facilities = [];
            foreach (var c in candidates)
            {
                if (c.ChuSoHuuId == userId || await access.HasPermission(userId, c.Id, "XEM_LICH"))
                    facilities.Add(c);
            }

            if (facilities.Count == 0)
                return Forbid();

            if (facilityId.HasValue)
            {
                if (!facilities.Any(f => f.Id == facilityId.Value))
                    return Forbid();
                coSoId = facilityId.Value;
            }
            else
            {
                coSoId = facilities[0].Id;
            }
        }

        DateTime start = (fromDate ?? DateTime.Today.AddDays(-30)).Date;
        DateTime endDate = (toDate ?? DateTime.Today).Date;
        DateTime endExclusive = endDate.AddDays(1);

        ViewBag.FromDate = start.ToString("yyyy-MM-dd");
        ViewBag.ToDate = endDate.ToString("yyyy-MM-dd");
        ViewBag.SelectedFacilityId = coSoId;
        ViewBag.Facilities = facilities;
        ViewBag.IsAdmin = isAdmin;

        if (start > endDate)
        {
            ViewBag.DateRangeError = "Khoảng ngày không hợp lệ: Từ ngày không được lớn hơn Đến ngày.";
            ViewBag.TotalRevenue = 0m;
            ViewBag.TotalOrders = 0;
            ViewBag.Labels = new List<string>();
            ViewBag.Values = new List<int>();
            ViewBag.TopCourts = new List<TopCourtStatVM>();
            return View();
        }

        // Query 1 - Doanh thu theo khoảng thời gian (Bài 2)
        var orderQuery = db.DonDatSans.AsNoTracking()
            .Where(d => d.NgayTao >= start && d.NgayTao < endExclusive
                && ValidRevenueStatuses.Contains(d.TrangThai));

        if (coSoId.HasValue)
            orderQuery = orderQuery.Where(d => d.CoSoId == coSoId.Value);

        decimal totalRevenue = await orderQuery.SumAsync(d => (decimal?)d.TongTienPhaiTra) ?? 0m;
        int totalOrders = await orderQuery.CountAsync();
        ViewBag.TotalRevenue = totalRevenue;
        ViewBag.TotalOrders = totalOrders;

        // Query 2 - Top 5 sân được đặt nhiều nhất (Bài 2 & Chart.js Bài 3)
        var slotQuery = db.ChiTietDatSans.AsNoTracking()
            .Where(c => c.DonDatSan.NgayTao >= start && c.DonDatSan.NgayTao < endExclusive
                && ValidRevenueStatuses.Contains(c.DonDatSan.TrangThai)
                && c.TrangThaiSlot != "DA_HUY");

        if (coSoId.HasValue)
            slotQuery = slotQuery.Where(c => c.DonDatSan.CoSoId == coSoId.Value);

        var top5 = await slotQuery
            .GroupBy(c => new { c.SanId, c.San.TenSan })
            .Select(g => new TopCourtStatVM
            {
                SanId = g.Key.SanId,
                TenSan = g.Key.TenSan,
                SoLuotDat = g.Count()
            })
            .OrderByDescending(x => x.SoLuotDat)
            .ThenBy(x => x.TenSan)
            .Take(5)
            .ToListAsync();

        ViewBag.Labels = top5.Select(x => x.TenSan).ToList();
        ViewBag.Values = top5.Select(x => x.SoLuotDat).ToList();
        ViewBag.TopCourts = top5;

        return View();
    }
}

