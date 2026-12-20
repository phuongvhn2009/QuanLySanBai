using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.Services;
namespace QuanLySanBai.Areas.Admin.Controllers;
[Area("Admin"), Authorize(Roles = "ADMIN")]
public class ManagementController(QuanLySanBaiContext db, RealtimeUpdates? updates = null, INotificationService? notifications = null) : Controller
{
    public async Task<IActionResult> Users(string? search, string? status, string? role)
    {
        var query = db.NguoiDungs.AsNoTracking()
            .Include(u => u.NguoiDungVaiTros).ThenInclude(r => r.VaiTro)
            .AsQueryable();

        ViewBag.TotalUsers = await db.NguoiDungs.AsNoTracking().CountAsync();
        ViewBag.ActiveUsers = await db.NguoiDungs.AsNoTracking().CountAsync(u => u.TrangThai);
        ViewBag.LockedUsers = await db.NguoiDungs.AsNoTracking().CountAsync(u => !u.TrangThai);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(u => u.HoVaTen.Contains(term) || u.SoDienThoai.Contains(term) || (u.Email != null && u.Email.Contains(term)));
        }
        if (status == "active") query = query.Where(u => u.TrangThai);
        else if (status == "locked") query = query.Where(u => !u.TrangThai);

        if (!string.IsNullOrWhiteSpace(role))
        {
            query = query.Where(u => u.NguoiDungVaiTros.Any(r => r.VaiTro.MaVaiTro == role));
        }

        ViewBag.Search = search;
        ViewBag.StatusFilter = status;
        ViewBag.RoleFilter = role;
        return View(await query.OrderBy(u => u.Id).Take(200).ToListAsync());
    }

    [HttpPost] public async Task<IActionResult> SetActive(long id, bool active, string? search = null, string? status = null, string? role = null)
    {
        if (id == AccessService.UserId(User)) return BadRequest("Không thể tự khóa tài khoản quản trị đang sử dụng.");
        var user = await db.NguoiDungs.FindAsync(id);
        if (user is null) return NotFound();
        if (!active && await db.NguoiDungVaiTros.AnyAsync(r => r.NguoiDungId == id && r.VaiTro.MaVaiTro == "ADMIN"))
        {
            TempData["ErrorMessage"] = "Không thể khóa tài khoản Quản trị viên (Admin) khác.";
            return RedirectToAction(nameof(Users), new { search, status, role });
        }
        user.TrangThai = active; user.NgayCapNhat = VietnamTime.Now;
        await db.SaveChangesAsync();
        TempData["SuccessMessage"] = active
            ? $"Đã mở khóa tài khoản {user.HoVaTen} ({user.SoDienThoai})."
            : $"Đã khóa tài khoản {user.HoVaTen} ({user.SoDienThoai}).";
        return RedirectToAction(nameof(Users), new { search, status, role });
    }

    [HttpPost]
    public async Task<IActionResult> UpdateReputation(long id, int score, string? reason, string? search = null, string? status = null, string? role = null)
    {
        if (score is < 0 or > 100)
        {
            TempData["ErrorMessage"] = "Điểm uy tín phải nằm trong khoảng từ 0 đến 100.";
            return RedirectToAction(nameof(Users), new { search, status, role });
        }

        var cleanReason = reason?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(cleanReason) || cleanReason.Length > 300)
        {
            TempData["ErrorMessage"] = "Vui lòng nhập lý do điều chỉnh uy tín (tối đa 300 ký tự).";
            return RedirectToAction(nameof(Users), new { search, status, role });
        }

        var user = await db.NguoiDungs.FindAsync(id);
        if (user is null) return NotFound();

        if (user.DiemUyTin == score)
        {
            TempData["SuccessMessage"] = $"Điểm uy tín của {user.HoVaTen} hiện đã là {score}/100.";
            return RedirectToAction(nameof(Users), new { search, status, role });
        }

        var now = VietnamTime.Now;
        var oldScore = user.DiemUyTin;
        user.DiemUyTin = score;
        user.NgayCapNhat = now;

        if (score < oldScore)
        {
            db.NhatKyViPhams.Add(new NhatKyViPham
            {
                NguoiDungId = user.Id,
                LoaiViPham = "ADMIN_DIEU_CHINH",
                DiemUyTinBiTru = oldScore - score,
                NoiDungViPham = $"Quản trị viên điều chỉnh uy tín ({oldScore} → {score}): {cleanReason}",
                NgayGhiNhan = now
            });
        }

        await db.SaveChangesAsync();

        if (notifications is not null)
        {
            await notifications.TaoThongBaoAsync(
                user.Id,
                "Điểm uy tín đã được cập nhật",
                $"Quản trị viên đã điều chỉnh điểm uy tín của bạn từ {oldScore}/100 thành {score}/100. Lý do: {cleanReason}.",
                NotificationTypes.HeThong,
                "/Bookings",
                $"NOTIF:ADMIN_REP:{user.Id}:{now:yyyyMMddHHmmssfff}",
                user.Id,
                "NGUOI_DUNG");
        }

        TempData["SuccessMessage"] = $"Đã cập nhật điểm uy tín của {user.HoVaTen} ({oldScore} → {score}/100).";
        return RedirectToAction(nameof(Users), new { search, status, role });
    }

    public async Task<IActionResult> Facilities(string? status, string? search)
    {
        var all = await db.CoSos.AsNoTracking()
            .Include(c => c.ChuSoHuu)
            .Include(c => c.Sans).ThenInclude(s => s.HinhAnhSans)
            .Include(c => c.Sans).ThenInclude(s => s.LoaiSan).ThenInclude(t => t.MonTheThao)
            .OrderBy(c => c.Id)
            .Take(200)
            .ToListAsync();
        ViewBag.PendingCount = all.Count(c => c.TrangThaiDuyet == "CHO_DUYET");
        ViewBag.ApprovedCount = all.Count(c => c.TrangThaiDuyet == "DA_DUYET");
        ViewBag.RejectedCount = all.Count(c => c.TrangThaiDuyet == "TU_CHOI");
        ViewBag.TotalCount = all.Count;
        ViewBag.StatusFilter = status;
        ViewBag.Search = search;

        var filtered = all.AsEnumerable();
        if (!string.IsNullOrEmpty(status))
            filtered = filtered.Where(c => c.TrangThaiDuyet == status);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            filtered = filtered.Where(c =>
                c.TenCoSo.Contains(term, StringComparison.OrdinalIgnoreCase)
                || c.DiaChi.Contains(term, StringComparison.OrdinalIgnoreCase)
                || c.ChuSoHuu.HoVaTen.Contains(term, StringComparison.OrdinalIgnoreCase)
                || c.ChuSoHuu.SoDienThoai.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        return View(filtered.ToList());
    }

    [HttpPost] public async Task<IActionResult> Review(long id, string decision, string? status = null, string? search = null)
    {
        if (decision is not ("DA_DUYET" or "TU_CHOI")) return BadRequest();
        var facility = await db.CoSos.FindAsync(id);
        if (facility is null) return NotFound();
        facility.TrangThaiDuyet = decision; facility.NgayCapNhat = VietnamTime.Now;
        await db.SaveChangesAsync();
        if(updates is not null) {
            var users=await db.ThanhVienCoSos.Where(m=>m.CoSoId==id).Select(m=>m.NguoiDungId).ToListAsync();
            foreach(var userId in users.Append(facility.ChuSoHuuId).Distinct()) await updates.Permissions(userId);
        }
        TempData["SuccessMessage"] = decision == "DA_DUYET"
            ? $"Đã duyệt cơ sở \"{facility.TenCoSo}\". Cơ sở hiện có thể nhận đặt sân trực tuyến."
            : $"Đã từ chối cơ sở \"{facility.TenCoSo}\". Các đơn đã đặt trước đó không bị hủy; cơ sở tạm ẩn khỏi tìm kiếm mới.";
        return RedirectToAction(nameof(Facilities), new { status, search });
    }
}
