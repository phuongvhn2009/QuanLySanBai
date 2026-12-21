using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Services;

public static class NotificationTypes
{
    public const string DatSan = "DAT_SAN";
    public const string XacNhan = "XAC_NHAN";
    public const string HuyDon = "HUY_DON";
    public const string DoiLich = "DOI_LICH";
    public const string CheckIn = "CHECK_IN";
    public const string HoanTat = "HOAN_TAT";
    public const string DanhGia = "DANH_GIA";
    public const string HeThong = "HE_THONG";
}

public interface INotificationService
{
    Task TaoThongBaoAsync(
        long nguoiDungId,
        string tieuDe,
        string noiDung,
        string loai,
        string? url = null,
        string? khoaChongLap = null,
        long? maThamChieuId = null,
        string? loaiThamChieu = null);

    Task<int> DemChuaDocAsync(long nguoiDungId);
    Task<DanhSachThongBaoVM> LayDanhSachAsync(long nguoiDungId, int page = 1, int pageSize = 15, string? filter = null, string? loai = null);
    Task<List<ThongBaoItemVM>> LayMoiNhatAsync(long nguoiDungId, int take = 5);
    Task<bool> DanhDauDaDocAsync(long thongBaoId, long nguoiDungId);
    Task<int> DanhDauTatCaDaDocAsync(long nguoiDungId);
}

public class NotificationService(
    QuanLySanBaiContext db,
    ILogger<NotificationService> logger,
    RealtimeUpdates? updates = null) : INotificationService
{
    private Task<DateTime> ServerNowAsync() =>
        db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync();

    public static string? NormalizeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var trimmed = url.Trim();
        var qIdx = trimmed.IndexOf('?');
        var pathPart = qIdx >= 0 ? trimmed[..qIdx] : trimmed;
        var queryPart = qIdx >= 0 ? trimmed[(qIdx + 1)..] : "";

        string? targetBase = pathPart.TrimEnd('/') switch
        {
            var p when string.Equals(p, "/CoSo/Reports/Reconciliation", StringComparison.OrdinalIgnoreCase) => "/CoSo/Reports",
            var p when string.Equals(p, "/Admin/Reports/Reconciliation", StringComparison.OrdinalIgnoreCase) => "/Admin/Reports",
            _ => null
        };
        if (targetBase is null) return trimmed;

        var qs = new List<string>();
        var hasTab = false;
        if (!string.IsNullOrEmpty(queryPart))
        {
            foreach (var part in queryPart.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.StartsWith("tab=", StringComparison.OrdinalIgnoreCase))
                {
                    hasTab = true;
                    qs.Add("tab=reconciliation");
                }
                else
                {
                    qs.Add(part);
                }
            }
        }
        if (!hasTab) qs.Add("tab=reconciliation");
        return $"{targetBase}?{string.Join("&", qs)}";
    }

    public async Task TaoThongBaoAsync(
        long nguoiDungId,
        string tieuDe,
        string noiDung,
        string loai,
        string? url = null,
        string? khoaChongLap = null,
        long? maThamChieuId = null,
        string? loaiThamChieu = null)
    {
        if (nguoiDungId <= 0 || string.IsNullOrWhiteSpace(tieuDe) || string.IsNullOrWhiteSpace(noiDung))
            return;

        try
        {
            if (db.ChangeTracker.HasChanges())
                db.ChangeTracker.Clear();

            var safeTitle = Truncate(tieuDe.Trim(), 150);
            var safeType = Truncate(string.IsNullOrWhiteSpace(loai) ? NotificationTypes.HeThong : loai.Trim(), 50);
            var safeUrl = NormalizeUrl(url) is { } nu ? Truncate(nu, 500) : null;
            var safeKey = string.IsNullOrWhiteSpace(khoaChongLap) ? null : Truncate(khoaChongLap.Trim(), 150);
            var safeRefType = string.IsNullOrWhiteSpace(loaiThamChieu) ? null : Truncate(loaiThamChieu.Trim(), 50);

            if (safeKey is not null && await db.ThongBaos.AsNoTracking().AnyAsync(t => t.KhoaChongLap == safeKey))
                return;

            var now = await ServerNowAsync();
            var entity = new ThongBao
            {
                NguoiDungId = nguoiDungId,
                TieuDe = safeTitle,
                NoiDung = noiDung.Trim(),
                LoaiThongBao = safeType,
                MaThamChieuId = maThamChieuId,
                LoaiThamChieu = safeRefType,
                DuongDanDieuHuong = safeUrl,
                KhoaChongLap = safeKey,
                DaDoc = false,
                NgayTao = now
            };

            db.ThongBaos.Add(entity);
            await db.SaveChangesAsync();

            var unreadCount = await DemChuaDocAsync(nguoiDungId);
            if (updates is not null)
            {
                await updates.Notification(nguoiDungId, new NotificationPushDto
                {
                    Id = entity.Id,
                    TieuDe = entity.TieuDe,
                    NoiDung = entity.NoiDung,
                    LoaiThongBao = entity.LoaiThongBao,
                    NhanLoai = OrderLabels.NotificationType(entity.LoaiThongBao),
                    DuongDanDieuHuong = entity.DuongDanDieuHuong,
                    DaDoc = entity.DaDoc,
                    ThoiGianHienThi = entity.NgayTao.ToString("dd/MM/yyyy HH:mm"),
                    ThoiGianTuongDoi = "Vừa xong",
                    UnreadCount = unreadCount
                });
            }
        }
        catch (DbUpdateException ex) when (IsUniqueKeyViolation(ex))
        {
            db.ChangeTracker.Clear();
            logger.LogDebug("Duplicate notification suppressed by key {Key}", khoaChongLap);
        }
        catch (Exception ex)
        {
            db.ChangeTracker.Clear();
            logger.LogWarning(ex, "Failed to create notification for user {UserId} with key {Key}", nguoiDungId, khoaChongLap);
        }
    }

    public async Task<int> DemChuaDocAsync(long nguoiDungId)
    {
        if (nguoiDungId <= 0)
            return 0;

        return await db.ThongBaos.AsNoTracking()
            .CountAsync(t => t.NguoiDungId == nguoiDungId && !t.DaDoc);
    }

    public async Task<List<ThongBaoItemVM>> LayMoiNhatAsync(long nguoiDungId, int take = 5)
    {
        if (nguoiDungId <= 0)
            return [];

        var limit = Math.Clamp(take, 1, 20);
        var list = await db.ThongBaos.AsNoTracking()
            .Where(t => t.NguoiDungId == nguoiDungId)
            .OrderByDescending(t => t.NgayTao)
            .ThenByDescending(t => t.Id)
            .Take(limit)
            .Select(t => new ThongBaoItemVM
            {
                Id = t.Id,
                TieuDe = t.TieuDe,
                NoiDung = t.NoiDung,
                LoaiThongBao = t.LoaiThongBao,
                NhanLoai = OrderLabels.NotificationType(t.LoaiThongBao),
                DuongDanDieuHuong = t.DuongDanDieuHuong,
                DaDoc = t.DaDoc,
                NgayTao = t.NgayTao
            })
            .ToListAsync();
        foreach (var item in list) item.DuongDanDieuHuong = NormalizeUrl(item.DuongDanDieuHuong);
        return list;
    }

    public async Task<DanhSachThongBaoVM> LayDanhSachAsync(long nguoiDungId, int page = 1, int pageSize = 15, string? filter = null, string? loai = null)
    {
        if (nguoiDungId <= 0)
            return new DanhSachThongBaoVM();

        var safeSize = Math.Clamp(pageSize, 5, 50);
        var normalizedFilter = string.Equals(filter, "unread", StringComparison.OrdinalIgnoreCase) ? "unread" : "all";
        var normalizedType = string.IsNullOrWhiteSpace(loai) ? null : loai.Trim().ToUpperInvariant();

        var baseQuery = db.ThongBaos.AsNoTracking().Where(t => t.NguoiDungId == nguoiDungId);
        var totalAllCount = await baseQuery.CountAsync();
        var query = baseQuery;
        if (normalizedFilter == "unread")
            query = query.Where(t => !t.DaDoc);
        if (normalizedType is not null)
            query = query.Where(t => t.LoaiThongBao == normalizedType);

        var total = await query.CountAsync();
        var totalPages = total <= 0 ? 1 : (int)Math.Ceiling((double)total / safeSize);
        var safePage = Math.Clamp(page, 1, totalPages);

        var items = await query
            .OrderByDescending(t => t.NgayTao)
            .ThenByDescending(t => t.Id)
            .Skip((safePage - 1) * safeSize)
            .Take(safeSize)
            .Select(t => new ThongBaoItemVM
            {
                Id = t.Id,
                TieuDe = t.TieuDe,
                NoiDung = t.NoiDung,
                LoaiThongBao = t.LoaiThongBao,
                NhanLoai = OrderLabels.NotificationType(t.LoaiThongBao),
                DuongDanDieuHuong = t.DuongDanDieuHuong,
                DaDoc = t.DaDoc,
                NgayTao = t.NgayTao
            })
            .ToListAsync();
        foreach (var item in items) item.DuongDanDieuHuong = NormalizeUrl(item.DuongDanDieuHuong);

        var unreadCount = await DemChuaDocAsync(nguoiDungId);
        return new DanhSachThongBaoVM
        {
            Items = items,
            UnreadCount = unreadCount,
            TotalAllCount = totalAllCount,
            Page = safePage,
            PageSize = safeSize,
            TotalCount = total,
            Filter = normalizedFilter,
            Loai = normalizedType
        };
    }

    public async Task<bool> DanhDauDaDocAsync(long thongBaoId, long nguoiDungId)
    {
        if (thongBaoId <= 0 || nguoiDungId <= 0)
            return false;

        var entity = await db.ThongBaos
            .SingleOrDefaultAsync(t => t.Id == thongBaoId && t.NguoiDungId == nguoiDungId);
        if (entity is null)
            return false;

        if (!entity.DaDoc)
        {
            entity.DaDoc = true;
            entity.NgayDoc = await ServerNowAsync();
            await db.SaveChangesAsync();
        }
        return true;
    }

    public async Task<int> DanhDauTatCaDaDocAsync(long nguoiDungId)
    {
        if (nguoiDungId <= 0)
            return 0;

        var now = await ServerNowAsync();
        var unread = await db.ThongBaos
            .Where(t => t.NguoiDungId == nguoiDungId && !t.DaDoc)
            .ToListAsync();

        if (unread.Count == 0)
            return 0;

        foreach (var item in unread)
        {
            item.DaDoc = true;
            item.NgayDoc = now;
        }

        await db.SaveChangesAsync();
        return unread.Count;
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private static bool IsUniqueKeyViolation(DbUpdateException ex) =>
        ex.InnerException is SqlException sqlEx && sqlEx.Number is 2601 or 2627;
}

