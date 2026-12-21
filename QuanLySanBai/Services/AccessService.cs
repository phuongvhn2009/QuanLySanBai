using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;

namespace QuanLySanBai.Services;

public class AccessService(QuanLySanBaiContext db)
{
    public static long UserId(ClaimsPrincipal user) => long.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : 0;
    public Task<bool> CanManage(long userId, long facilityId) =>
        HasPermission(userId, facilityId, "QUAN_LY_THANH_VIEN");

    public Task<bool> HasPermission(long userId, long facilityId, string permission) =>
        HasPermissionInternal(userId, facilityId, permission, allowPendingApproval: false);

    /// <summary>Allows operational rights on existing orders when an approved facility temporarily returns to CHO_DUYET.</summary>
    public Task<bool> HasOperationalPermission(long userId, long facilityId, string permission) =>
        HasPermissionInternal(userId, facilityId, permission,
            allowPendingApproval: permission is "XEM_LICH" or "THU_TIEN" or "CHECK_IN" or "DOI_HUY_DON");

    /// <summary>Allows viewing reports/reconciliation periods even if a facility with existing history is no longer DA_DUYET.</summary>
    public Task<bool> HasReportPermission(long userId, long facilityId) =>
        db.CoSos.AnyAsync(c => c.Id == facilityId &&
            (c.TrangThaiDuyet == "DA_DUYET" || c.KyDoiSoats.Any() || c.DonDatSans.Any()) &&
            (c.ChuSoHuuId == userId || c.ThanhVienCoSos.Any(m => m.NguoiDungId == userId && m.TrangThaiHoatDong &&
                m.PhanQuyenThanhViens.Any(p => p.QuyenHan.MaQuyen == "XEM_DOI_SOAT"))));

    private Task<bool> HasPermissionInternal(long userId, long facilityId, string permission, bool allowPendingApproval) =>
        db.CoSos.AnyAsync(c => c.Id == facilityId &&
            (c.TrangThaiDuyet == "DA_DUYET" || (allowPendingApproval && c.TrangThaiDuyet == "CHO_DUYET" && c.DonDatSans.Any())) &&
            (c.ChuSoHuuId == userId || c.ThanhVienCoSos.Any(m => m.NguoiDungId == userId && m.TrangThaiHoatDong &&
                m.PhanQuyenThanhViens.Any(p => p.QuyenHan.MaQuyen == permission))));

    public static ClaimsPrincipal Principal(NguoiDung user) => new(new ClaimsIdentity(
        new[] { new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Name, user.HoVaTen) }
        .Concat(user.NguoiDungVaiTros.Select(r => new Claim(ClaimTypes.Role, r.VaiTro.MaVaiTro))), CookieAuthenticationDefaults.AuthenticationScheme));
}

public class LiveCookieEvents(QuanLySanBaiContext db) : CookieAuthenticationEvents
{
    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var id = AccessService.UserId(context.Principal!);
        var user = await db.NguoiDungs.Include(u => u.NguoiDungVaiTros).ThenInclude(r => r.VaiTro).SingleOrDefaultAsync(u => u.Id == id);
        if (user is null || !user.TrangThai)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync();
            return;
        }
        context.ReplacePrincipal(AccessService.Principal(user));
    }
}
