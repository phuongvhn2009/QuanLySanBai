using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Services;

namespace QuanLySanBai.Areas.CoSo.Controllers;

[Area("CoSo"), Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ReportsController(
    QuanLySanBaiContext db,
    AccessService access,
    ReconciliationService reconciliation) : Controller
{
    private long Actor => AccessService.UserId(User);

    private async Task<long> ResolveFacilityIdAsync(long? facilityId)
    {
        var uid = Actor;
        if (facilityId.HasValue)
        {
            if (!await access.HasReportPermission(uid, facilityId.Value))
                throw new FacilityAccessException();
            return facilityId.Value;
        }

        var firstAllowed = await db.CoSos.AsNoTracking()
            .Where(c => (c.TrangThaiDuyet == "DA_DUYET" || c.KyDoiSoats.Any() || c.DonDatSans.Any())
                && (c.ChuSoHuuId == uid
                    || c.ThanhVienCoSos.Any(m => m.NguoiDungId == uid
                        && m.TrangThaiHoatDong
                        && m.PhanQuyenThanhViens.Any(p => p.QuyenHan.MaQuyen == "XEM_DOI_SOAT"))))
            .OrderByDescending(c => c.TrangThaiDuyet == "DA_DUYET")
            .ThenBy(c => c.Id)
            .Select(c => (long?)c.Id)
            .FirstOrDefaultAsync();

        if (!firstAllowed.HasValue)
            throw new FacilityAccessException();

        return firstAllowed.Value;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        long? facilityId = null,
        DateOnly? from = null,
        DateOnly? to = null,
        string tab = "dashboard")
    {
        var fid = await ResolveFacilityIdAsync(facilityId);
        var activeTab = string.Equals(tab, "reconciliation", StringComparison.OrdinalIgnoreCase)
            ? "reconciliation"
            : "dashboard";

        var dashboard = await reconciliation.GetDashboardAsync(Actor, fid, from, to);
        var recon = await reconciliation.GetReconciliationIndexAsync(Actor, fid);

        ViewBag.Tab = activeTab;
        ViewBag.Dashboard = dashboard;
        ViewBag.Reconciliation = recon;
        return View(dashboard);
    }

    [HttpGet]
    public IActionResult Reconciliation(long? facilityId = null, DateOnly? from = null, DateOnly? to = null) =>
        RedirectToAction(nameof(Index), new { facilityId, from, to, tab = "reconciliation" });

    [HttpGet]
    public async Task<IActionResult> ExportDashboard(long facilityId, DateOnly? from = null, DateOnly? to = null)
    {
        var fid = await ResolveFacilityIdAsync(facilityId);
        var (bytes, fileName) = await reconciliation.ExportDashboardCsvAsync(Actor, fid, from, to);
        return File(bytes, "text/csv; charset=utf-8", fileName);
    }

    [HttpGet]
    public async Task<IActionResult> Period(long id)
    {
        var vm = await reconciliation.GetPeriodDetailAsync(Actor, id);
        return View(vm);
    }

    [HttpGet]
    public async Task<IActionResult> ExportPeriod(long id)
    {
        var (bytes, fileName) = await reconciliation.ExportPeriodCsvAsync(Actor, id);
        return File(bytes, "text/csv; charset=utf-8", fileName);
    }
}
