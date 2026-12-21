using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Controllers;

public class HomeController : Controller
{
    private readonly ILogger<HomeController> _logger;

    public HomeController(ILogger<HomeController> logger)
    {
        _logger = logger;
    }

    public async Task<IActionResult> Index([FromServices] QuanLySanBai.Data.QuanLySanBaiContext db)
    {
        if(User.IsInRole("ADMIN")) return RedirectToAction("Index","Home",new { area="Admin" });
        var id=QuanLySanBai.Services.AccessService.UserId(User);
        if(id>0 && await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(db.CoSos,c=>c.ChuSoHuuId==id || c.ThanhVienCoSos.Any(m=>m.NguoiDungId==id && m.TrangThaiHoatDong))) return RedirectToAction("Index","Home",new { area="CoSo" });
        return RedirectToAction("Index","Courts");
    }

    public IActionResult Privacy()
    {
        return View();
    }

    [HttpGet]
    public async Task<IActionResult> Rules(
        [FromServices] IConfiguration config,
        [FromServices] QuanLySanBai.Data.QuanLySanBaiContext db)
    {
        ViewBag.SupportEmail = config["Support:Email"] ?? "support@quanlysanbai.vn";
        ViewBag.SupportPhone = config["Support:Phone"] ?? "1900 6868";
        ViewBag.SupportZalo = config["Support:ZaloUrl"] ?? "";

        var model = new BugReportModel();
        var uid = QuanLySanBai.Services.AccessService.UserId(User);
        if (uid > 0)
        {
            var user = await db.NguoiDungs.FindAsync(uid);
            if (user is not null)
            {
                model.HoVaTen = user.HoVaTen;
                model.LienHe = !string.IsNullOrWhiteSpace(user.SoDienThoai) ? user.SoDienThoai : user.Email;
            }
        }
        return View(model);
    }

    [HttpPost]
    public async Task<IActionResult> ReportIssue(
        BugReportModel model,
        [FromServices] QuanLySanBai.Data.QuanLySanBaiContext db,
        [FromServices] QuanLySanBai.Services.INotificationService notifications)
    {
        if (!ModelState.IsValid)
        {
            TempData["ErrorMessage"] = "Vui lòng điền đầy đủ họ tên, tiêu đề và mô tả chi tiết lỗi.";
            return Redirect("/Home/Rules#lien-he");
        }

        var adminIds = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
            System.Linq.Queryable.Select(
                System.Linq.Queryable.Where(db.NguoiDungs, u => u.TrangThai && u.NguoiDungVaiTros.Any(r => r.VaiTro.MaVaiTro == "ADMIN")),
                u => u.Id));

        var contactText = string.IsNullOrWhiteSpace(model.LienHe) ? "Không để lại" : model.LienHe.Trim();
        var body = $"[{model.DanhMuc.Trim()}] Từ {model.HoVaTen.Trim()} ({contactText}): {model.NoiDung.Trim()}";
        var keyPrefix = $"NOTIF:BUG_REPORT:{DateTime.UtcNow:yyyyMMddHHmmssfff}";
        foreach (var adminId in adminIds)
        {
            await notifications.TaoThongBaoAsync(
                adminId,
                $"[Báo lỗi] {model.TieuDe.Trim()}",
                body,
                QuanLySanBai.Services.NotificationTypes.HeThong,
                "/Admin",
                $"{keyPrefix}:{adminId}");
        }

        TempData["SuccessMessage"] = "Đã gửi báo lỗi / góp ý tới quản trị viên. Cảm ơn bạn đã phản hồi!";
        return Redirect("/Home/Rules#lien-he");
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public new IActionResult StatusCode(int code)
    {
        var reExec = HttpContext.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodeReExecuteFeature>();
        var origPath = reExec?.OriginalPath ?? "";
        if (origPath.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
            || origPath.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase)
            || origPath.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase)
            || origPath.StartsWith("/css/", StringComparison.OrdinalIgnoreCase)
            || origPath.StartsWith("/js/", StringComparison.OrdinalIgnoreCase)
            || origPath.StartsWith("/lib/", StringComparison.OrdinalIgnoreCase))
        {
            return new StatusCodeResult(code);
        }

        Response.StatusCode = code;
        return View("StatusCodePage", code);
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}
