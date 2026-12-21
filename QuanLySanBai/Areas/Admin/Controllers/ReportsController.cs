using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Areas.Admin.Controllers;

[Area("Admin"), Authorize(Roles = "ADMIN")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ReportsController(ReconciliationService reconciliation) : Controller
{
    private long Actor => AccessService.UserId(User);

    [HttpGet]
    public async Task<IActionResult> Index(
        long? facilityId = null,
        DateOnly? from = null,
        DateOnly? to = null,
        string tab = "dashboard",
        long? editCommissionId = null)
    {
        var activeTab = string.Equals(tab, "reconciliation", StringComparison.OrdinalIgnoreCase)
            ? "reconciliation"
            : "dashboard";

        var dashboard = await reconciliation.GetDashboardAsync(Actor, facilityId, from, to);
        var recon = await reconciliation.GetReconciliationIndexAsync(Actor, facilityId);

        var editCfg = editCommissionId.HasValue
            ? recon.CommissionConfigs.FirstOrDefault(c => c.Id == editCommissionId.Value)
            : null;

        ViewBag.Tab = activeTab;
        ViewBag.Dashboard = dashboard;
        ViewBag.Reconciliation = recon;
        ViewBag.CommissionForm = editCfg is not null
            ? new CommissionConfigForm
            {
                Id = editCfg.Id,
                CoSoId = editCfg.CoSoId,
                TiLeHoaHong = editCfg.TiLeHoaHong,
                PhiCoDinhMoiDon = editCfg.PhiCoDinhMoiDon,
                NgayApDung = editCfg.NgayApDung,
                NgayHetHieuLuc = editCfg.NgayHetHieuLuc,
                TrangThai = editCfg.TrangThai
            }
            : new CommissionConfigForm
            {
                CoSoId = facilityId ?? recon.Facilities.FirstOrDefault()?.Id ?? 0,
                TiLeHoaHong = 10m,
                PhiCoDinhMoiDon = 0m,
                NgayApDung = VietnamTime.Today,
                TrangThai = true
            };

        return View(dashboard);
    }

    [HttpGet]
    public IActionResult Reconciliation(long? facilityId = null, DateOnly? from = null, DateOnly? to = null) =>
        RedirectToAction(nameof(Index), new { facilityId, from, to, tab = "reconciliation" });

    [HttpGet]
    public async Task<IActionResult> ExportDashboard(long? facilityId = null, DateOnly? from = null, DateOnly? to = null)
    {
        var (bytes, fileName) = await reconciliation.ExportDashboardCsvAsync(Actor, facilityId, from, to);
        return File(bytes, "text/csv; charset=utf-8", fileName);
    }

    [HttpPost]
    public async Task<IActionResult> SaveCommission(CommissionConfigForm form)
    {
        if (!ModelState.IsValid)
            throw new BusinessException("Dữ liệu cấu hình hoa hồng không hợp lệ.");

        await reconciliation.SaveCommissionConfigAsync(Actor, form);
        TempData["SuccessMessage"] = form.Id > 0
            ? "Đã cập nhật cấu hình hoa hồng."
            : "Đã thêm cấu hình hoa hồng mới.";
        return RedirectToAction(nameof(Index), new { facilityId = form.CoSoId, tab = "reconciliation" });
    }

    [HttpPost]
    public async Task<IActionResult> CreatePeriod(CreatePeriodForm form)
    {
        var periodId = await reconciliation.CreatePeriodAsync(Actor, form);
        TempData["SuccessMessage"] = "Đã tạo kỳ đối soát và tổng hợp các đơn đủ điều kiện.";
        return RedirectToAction(nameof(Period), new { id = periodId });
    }

    [HttpGet]
    public async Task<IActionResult> Period(long id)
    {
        var vm = await reconciliation.GetPeriodDetailAsync(Actor, id);
        return View(vm);
    }

    [HttpPost]
    public async Task<IActionResult> RefreshPeriod(long id)
    {
        await reconciliation.RefreshPeriodAsync(Actor, id);
        TempData["SuccessMessage"] = "Đã tính lại số liệu kỳ đối soát.";
        return RedirectToAction(nameof(Period), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> ClosePeriod(long id)
    {
        await reconciliation.ClosePeriodAsync(Actor, id);
        TempData["SuccessMessage"] = "Đã chốt kỳ đối soát. Số liệu đơn trong kỳ đã được đóng băng.";
        return RedirectToAction(nameof(Period), new { id });
    }

    [HttpPost]
    public async Task<IActionResult> MarkPaid(MarkPeriodPaidForm form)
    {
        await reconciliation.MarkPeriodPaidAsync(Actor, form);
        TempData["SuccessMessage"] = "Đã ghi nhận thanh toán quyết toán kỳ đối soát.";
        return RedirectToAction(nameof(Period), new { id = form.PeriodId });
    }

    [HttpPost]
    public async Task<IActionResult> DeletePeriod(long id, long? facilityId = null)
    {
        await reconciliation.DeleteDraftPeriodAsync(Actor, id);
        TempData["SuccessMessage"] = "Đã xóa kỳ đối soát đang lập.";
        return RedirectToAction(nameof(Index), new { facilityId, tab = "reconciliation" });
    }

    [HttpPost]
    public async Task<IActionResult> AddAdjustment(CreateAdjustmentForm form)
    {
        if (!ModelState.IsValid)
            throw new BusinessException("Thông tin điều chỉnh sau hoàn không hợp lệ.");

        await reconciliation.AddAdjustmentAsync(Actor, form);
        TempData["SuccessMessage"] = "Đã thêm bút toán điều chỉnh vào kỳ đối soát đang lập.";
        return RedirectToAction(nameof(Period), new { id = form.TargetPeriodId });
    }

    [HttpPost]
    public async Task<IActionResult> RemoveAdjustment(long id, long periodId)
    {
        await reconciliation.RemoveAdjustmentAsync(Actor, id);
        TempData["SuccessMessage"] = "Đã xóa bút toán điều chỉnh.";
        return RedirectToAction(nameof(Period), new { id = periodId });
    }

    [HttpGet]
    public async Task<IActionResult> ExportPeriod(long id)
    {
        var (bytes, fileName) = await reconciliation.ExportPeriodCsvAsync(Actor, id);
        return File(bytes, "text/csv; charset=utf-8", fileName);
    }
}
