using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Areas.Admin.Controllers;

[Area("Admin"), Microsoft.AspNetCore.Authorization.Authorize(Roles = "ADMIN")]
public class HomeController(QuanLySanBaiContext db) : Controller
{
    public async Task<IActionResult> Index()
    {
        var now = VietnamTime.Now;
        var vm = new AdminDashboardVM
        {
            PendingFacilities = await db.CoSos.AsNoTracking().CountAsync(c => c.TrangThaiDuyet == "CHO_DUYET"),
            ApprovedFacilities = await db.CoSos.AsNoTracking().CountAsync(c => c.TrangThaiDuyet == "DA_DUYET"),
            RejectedFacilities = await db.CoSos.AsNoTracking().CountAsync(c => c.TrangThaiDuyet == "TU_CHOI"),
            TotalFacilities = await db.CoSos.AsNoTracking().CountAsync(),

            TotalUsers = await db.NguoiDungs.AsNoTracking().CountAsync(),
            ActiveUsers = await db.NguoiDungs.AsNoTracking().CountAsync(u => u.TrangThai),
            LockedUsers = await db.NguoiDungs.AsNoTracking().CountAsync(u => !u.TrangThai),

            ActiveSports = await db.MonTheThaos.AsNoTracking().CountAsync(s => s.TrangThai),
            TotalSports = await db.MonTheThaos.AsNoTracking().CountAsync(),
            TotalCourtTypes = await db.LoaiSans.AsNoTracking().CountAsync(),

            PendingWithdrawals = await db.YeuCauRutTiens.AsNoTracking().CountAsync(w => w.TrangThai == "CHO_DUYET"),
            PendingWithdrawalsAmount = await db.YeuCauRutTiens.AsNoTracking()
                .Where(w => w.TrangThai == "CHO_DUYET")
                .SumAsync(w => (decimal?)w.SoTien) ?? 0m,
            TotalWebhookLogs = await db.NhatKyWebhooks.AsNoTracking().CountAsync(),
            WebhookIssueCount = await db.NhatKyWebhooks.AsNoTracking()
                .CountAsync(l => l.TrangThaiXuLy != "HOP_LE_DA_XU_LY"
                    && l.TrangThaiXuLy != "DA_XU_LY"
                    && l.TrangThaiXuLy != "THUA_TIEN_DA_XU_LY"
                    && l.TrangThaiXuLy != "TRUNG_LAP"
                    && l.TrangThaiXuLy != "BO_QUA_TIEN_RA"
                    && l.TrangThaiXuLy != "CHUYEN_KHOAN_RA"),

            VisibleReviews = await db.DanhGiaCoSos.AsNoTracking().CountAsync(r => !r.DaAn),
            HiddenReviews = await db.DanhGiaCoSos.AsNoTracking().CountAsync(r => r.DaAn),
            LowStarReviews = await db.DanhGiaCoSos.AsNoTracking().CountAsync(r => !r.DaAn && r.SoSao <= 2),

            ActiveVouchers = await db.Vouchers.AsNoTracking()
                .CountAsync(v => v.TrangThai && v.NgayBatDau <= now && v.NgayKetThuc >= now),
            TotalVouchers = await db.Vouchers.AsNoTracking().CountAsync(),
            OpenDisputes = await db.KetQuaTranDaus.AsNoTracking()
                .CountAsync(k => k.TrangThaiXacNhan == "TRANH_CHAP" && k.NguoiXuLyTranhChapId == null),

            PendingFacilityQueue = await db.CoSos.AsNoTracking()
                .Where(c => c.TrangThaiDuyet == "CHO_DUYET")
                .OrderByDescending(c => c.Id)
                .Take(5)
                .Select(c => new AdminPendingFacilityItem
                {
                    Id = c.Id,
                    TenCoSo = c.TenCoSo,
                    DiaChi = c.DiaChi,
                    OwnerName = c.ChuSoHuu.HoVaTen,
                    OwnerPhone = c.ChuSoHuu.SoDienThoai,
                    CourtCount = c.Sans.Count,
                    PhotoCount = c.Sans.SelectMany(s => s.HinhAnhSans).Count()
                })
                .ToListAsync(),

            PendingWithdrawalQueue = await db.YeuCauRutTiens.AsNoTracking()
                .Where(w => w.TrangThai == "CHO_DUYET")
                .OrderByDescending(w => w.Id)
                .Take(5)
                .Select(w => new AdminPendingWithdrawalItem
                {
                    Id = w.Id,
                    UserName = w.Vi.NguoiDung.HoVaTen,
                    UserPhone = w.Vi.NguoiDung.SoDienThoai,
                    BankName = w.TenNganHang,
                    AccountNumber = w.SoTaiKhoan,
                    Amount = w.SoTien
                })
                .ToListAsync()
        };

        return View(vm);
    }
}
