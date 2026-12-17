using System.Data;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Services;

public interface IReviewService
{
    Task<CanReviewResult> CheckCanReviewAsync(long orderId, long currentUserId);
    Task<ReviewDetailVM> SubmitReviewAsync(CreateReviewInput input, long currentUserId);
    Task<ReviewDetailVM> UpdateReviewAsync(UpdateReviewInput input, long currentUserId);
    Task ReplyReviewAsync(long reviewId, string replyContent, long currentUserId);
    Task ToggleHideReviewAsync(long reviewId, bool hide, long adminUserId);
    Task RecalculateFacilityRatingAsync(long facilityId, long? courtId = null);
    Task<FacilityReviewsPageVM> GetFacilityReviewsAsync(long facilityId, long? courtId = null, int? starFilter = null, int page = 1, int pageSize = 8);
    Task<List<ReviewManageItemVM>> ListForFacilityAsync(long actorUserId, long? facilityId = null, string? replyFilter = null);
    Task<List<ReviewManageItemVM>> ListForAdminAsync(string? visibilityFilter = null, int? starFilter = null, string? keyword = null);
}

public partial class ReviewService(
    QuanLySanBaiContext db,
    AccessService access,
    ILogger<ReviewService> logger,
    INotificationService? notifications = null) : IReviewService
{
    private const int EditWindowDays = 7;

    private Task<DateTime> ServerNowAsync() =>
        db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync();

    public async Task<CanReviewResult> CheckCanReviewAsync(long orderId, long currentUserId)
    {
        var now = await ServerNowAsync();
        if (orderId <= 0 || currentUserId <= 0)
            return new CanReviewResult { HasOrder = false, CanCreate = false, BlockedReason = "Đơn đặt sân không hợp lệ.", ServerNow = now };

        var order = await db.DonDatSans.AsNoTracking()
            .Include(d => d.CoSo)
            .Include(d => d.NguoiDung)
            .Include(d => d.ChiTietDatSans).ThenInclude(c => c.San)
            .Include(d => d.DanhGiaCoSo)
            .SingleOrDefaultAsync(d => d.Id == orderId);

        if (order is null)
            return new CanReviewResult { HasOrder = false, CanCreate = false, BlockedReason = "Không tìm thấy đơn đặt sân.", ServerNow = now };

        return EvaluateEligibility(order, currentUserId, now);
    }

    public async Task<ReviewDetailVM> SubmitReviewAsync(CreateReviewInput input, long currentUserId)
    {
        if (currentUserId <= 0)
            throw new FacilityAccessException();

        ValidateStar(input.SoSao, "Số sao đánh giá tổng quan", required: true);
        ValidateStar(input.DiemMatSan, "Điểm chất lượng mặt sân", required: false);
        ValidateStar(input.DiemDichVu, "Điểm dịch vụ & thái độ", required: false);
        ValidateStar(input.DiemTienIch, "Điểm vệ sinh & tiện ích", required: false);
        var cleanComment = SanitizeAndValidateText(input.NhanXet, minLen: 10, maxLen: 1000, label: "Nhận xét", rejectSpamRepeats: true);

        long createdId = 0;
        long? targetSanId = null;
        long facilityId = 0;

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        try
        {
            var now = await ServerNowAsync();
            var order = await db.DonDatSans
                .Include(d => d.CoSo)
                .Include(d => d.NguoiDung)
                .Include(d => d.ChiTietDatSans).ThenInclude(c => c.San)
                .Include(d => d.DanhGiaCoSo)
                .SingleOrDefaultAsync(d => d.Id == input.OrderId);

            if (order is null)
                throw new BusinessException("Không tìm thấy đơn đặt sân.");

            if (!order.NguoiDungId.HasValue || order.NguoiDungId.Value != currentUserId)
                throw new FacilityAccessException();

            var eligibility = EvaluateEligibility(order, currentUserId, now);
            if (!eligibility.CanCreate)
                throw new BusinessException(eligibility.BlockedReason ?? "Đơn đặt sân hiện không đủ điều kiện đánh giá.");

            var activeSlot = order.ChiTietDatSans
                .Where(c => c.TrangThaiSlot is not ("DA_DOI" or "DA_HUY"))
                .OrderByDescending(c => c.Id)
                .FirstOrDefault();

            facilityId = order.CoSoId;
            targetSanId = activeSlot?.SanId;

            await AcquireFacilityReviewLockAsync(facilityId);

            if (await db.DanhGiaCoSos.AnyAsync(r => r.DonDatSanId == order.Id))
                throw new BusinessException("Đơn đặt sân này đã được đánh giá trước đó.");

            var review = new DanhGiaCoSo
            {
                DonDatSanId = order.Id,
                NguoiDungId = currentUserId,
                CoSoId = facilityId,
                SanId = targetSanId,
                SoSao = input.SoSao,
                DiemMatSan = input.DiemMatSan,
                DiemDichVu = input.DiemDichVu,
                DiemTienIch = input.DiemTienIch,
                NhanXet = cleanComment,
                DaAn = false,
                NgayTao = now,
                NgayCapNhat = now
            };

            db.DanhGiaCoSos.Add(review);
            await db.SaveChangesAsync();
            createdId = review.Id;

            await RecalculateLockedAsync(facilityId, targetSanId, now);
            await tx.CommitAsync();
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            await tx.RollbackAsync();
            throw new BusinessException("Đơn đặt sân này đã được đánh giá trước đó.");
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }

        return await LoadDetailAsync(createdId, currentUserId);
    }

    public async Task<ReviewDetailVM> UpdateReviewAsync(UpdateReviewInput input, long currentUserId)
    {
        if (currentUserId <= 0)
            throw new FacilityAccessException();

        ValidateStar(input.SoSao, "Số sao đánh giá tổng quan", required: true);
        ValidateStar(input.DiemMatSan, "Điểm chất lượng mặt sân", required: false);
        ValidateStar(input.DiemDichVu, "Điểm dịch vụ & thái độ", required: false);
        ValidateStar(input.DiemTienIch, "Điểm vệ sinh & tiện ích", required: false);
        var cleanComment = SanitizeAndValidateText(input.NhanXet, minLen: 10, maxLen: 1000, label: "Nhận xét", rejectSpamRepeats: true);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        try
        {
            var now = await ServerNowAsync();
            var review = await db.DanhGiaCoSos
                .Include(r => r.DonDatSan)
                .SingleOrDefaultAsync(r => r.Id == input.ReviewId || (input.ReviewId <= 0 && r.DonDatSanId == input.OrderId));

            if (review is null)
                throw new BusinessException("Không tìm thấy đánh giá cần chỉnh sửa.");

            var ownerUserId = review.NguoiDungId ?? review.DonDatSan.NguoiDungId;
            if (!ownerUserId.HasValue || ownerUserId.Value != currentUserId)
                throw new FacilityAccessException();

            if (review.DaAn)
                throw new BusinessException("Đánh giá này đã bị quản trị viên ẩn và không thể chỉnh sửa.");

            if (now > review.NgayTao.AddDays(EditWindowDays))
                throw new BusinessException($"Đã hết thời hạn {EditWindowDays} ngày chỉnh sửa đánh giá.");

            var facilityId = review.CoSoId ?? review.DonDatSan.CoSoId;
            await AcquireFacilityReviewLockAsync(facilityId);

            review.SoSao = input.SoSao;
            review.DiemMatSan = input.DiemMatSan;
            review.DiemDichVu = input.DiemDichVu;
            review.DiemTienIch = input.DiemTienIch;
            review.NhanXet = cleanComment;
            review.NgayCapNhat = now;
            // Tuyệt đối giữ nguyên NgayTao để không làm mới cửa sổ chỉnh sửa 7 ngày.

            await db.SaveChangesAsync();
            await RecalculateLockedAsync(facilityId, review.SanId, now);
            await tx.CommitAsync();

            return await LoadDetailAsync(review.Id, currentUserId);
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task ReplyReviewAsync(long reviewId, string replyContent, long currentUserId)
    {
        if (currentUserId <= 0)
            throw new FacilityAccessException();

        var cleanReply = SanitizeAndValidateText(replyContent, minLen: 5, maxLen: 1000, label: "Nội dung phản hồi", rejectSpamRepeats: true);

        long? customerId = null;
        long orderId = 0;
        string facilityName = "";
        string orderCode = "";

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        try
        {
            var now = await ServerNowAsync();
            var review = await db.DanhGiaCoSos
                .Include(r => r.DonDatSan).ThenInclude(d => d.CoSo)
                .SingleOrDefaultAsync(r => r.Id == reviewId);

            if (review is null)
                throw new BusinessException("Không tìm thấy đánh giá cần phản hồi.");

            var facilityId = review.CoSoId ?? review.DonDatSan.CoSoId;
            var hasRight = await HasFacilityReviewManageAccessAsync(currentUserId, facilityId);
            if (!hasRight)
                throw new FacilityAccessException();

            await AcquireFacilityReviewLockAsync(facilityId);

            if (!string.IsNullOrWhiteSpace(review.PhanHoiChuSan))
                throw new BusinessException("Đánh giá này đã được phản hồi trước đó.");

            review.PhanHoiChuSan = cleanReply;
            review.NgayPhanHoi = now;
            review.NguoiPhanHoiId = currentUserId;
            review.NgayCapNhat = now;

            await db.SaveChangesAsync();
            await tx.CommitAsync();

            customerId = review.NguoiDungId ?? review.DonDatSan.NguoiDungId;
            orderId = review.DonDatSanId;
            facilityName = review.DonDatSan.CoSo?.TenCoSo ?? "Cơ sở";
            orderCode = review.DonDatSan.MaDatSan;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }

        if (notifications is not null && customerId.HasValue && customerId.Value > 0)
        {
            try
            {
                await notifications.TaoThongBaoAsync(
                    customerId.Value,
                    $"{facilityName} đã phản hồi đánh giá của bạn",
                    $"Cơ sở {facilityName} vừa gửi phản hồi chính thức cho đánh giá đơn #{orderCode}.",
                    NotificationTypes.DanhGia,
                    $"/Bookings/Details/{orderId}#danh-gia",
                    $"NOTIF:REVIEW_REPLIED:{reviewId}",
                    reviewId,
                    "DANH_GIA");
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Không thể gửi thông báo X05 cho phản hồi đánh giá #{ReviewId}", reviewId);
            }
        }
    }

    public async Task ToggleHideReviewAsync(long reviewId, bool hide, long adminUserId)
    {
        if (adminUserId <= 0)
            throw new FacilityAccessException();

        var isAdmin = await db.NguoiDungVaiTros.AnyAsync(r => r.NguoiDungId == adminUserId && r.VaiTro.MaVaiTro == "ADMIN")
            && await db.NguoiDungs.AnyAsync(u => u.Id == adminUserId && u.TrangThai);
        if (!isAdmin)
            throw new FacilityAccessException();

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        try
        {
            var now = await ServerNowAsync();
            var review = await db.DanhGiaCoSos
                .Include(r => r.DonDatSan)
                .SingleOrDefaultAsync(r => r.Id == reviewId);

            if (review is null)
                throw new BusinessException("Không tìm thấy đánh giá.");

            var facilityId = review.CoSoId ?? review.DonDatSan.CoSoId;
            await AcquireFacilityReviewLockAsync(facilityId);

            review.DaAn = hide;
            review.NgayCapNhat = now;
            await db.SaveChangesAsync();

            await RecalculateLockedAsync(facilityId, review.SanId, now);
            await tx.CommitAsync();
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task RecalculateFacilityRatingAsync(long facilityId, long? courtId = null)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        try
        {
            var now = await ServerNowAsync();
            await AcquireFacilityReviewLockAsync(facilityId);
            await RecalculateLockedAsync(facilityId, courtId, now);
            await tx.CommitAsync();
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    public async Task<FacilityReviewsPageVM> GetFacilityReviewsAsync(
        long facilityId,
        long? courtId = null,
        int? starFilter = null,
        int page = 1,
        int pageSize = 8)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);
        if (starFilter is < 1 or > 5)
            starFilter = null;

        var now = await ServerNowAsync();
        var facility = await db.CoSos.AsNoTracking()
            .Where(c => c.Id == facilityId)
            .Select(c => new { c.Id, c.TenCoSo, c.DiemDanhGiaTrungBinh, c.SoLuotDanhGia })
            .SingleOrDefaultAsync();

        if (facility is null)
            return new FacilityReviewsPageVM { CoSoId = facilityId };

        var visibleQuery = db.DanhGiaCoSos.AsNoTracking()
            .Where(r => !r.DaAn && (r.CoSoId == facilityId || (r.CoSoId == null && r.DonDatSan.CoSoId == facilityId)));

        var countsByStar = await visibleQuery
            .GroupBy(r => r.SoSao)
            .Select(g => new { Star = (int)g.Key, Count = g.Count() })
            .ToListAsync();

        var totalVisible = countsByStar.Sum(x => x.Count);
        var breakdown = Enumerable.Range(1, 5)
            .OrderByDescending(star => star)
            .Select(star =>
            {
                var c = countsByStar.FirstOrDefault(x => x.Star == star)?.Count ?? 0;
                var pct = totalVisible > 0 ? (int)Math.Round(c * 100.0 / totalVisible) : 0;
                return new RatingBreakdownItem { Star = star, Count = c, Percentage = pct };
            })
            .ToList();

        var filteredQuery = visibleQuery;
        if (starFilter.HasValue)
            filteredQuery = filteredQuery.Where(r => r.SoSao == starFilter.Value);

        var totalFiltered = await filteredQuery.CountAsync();
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalFiltered / (double)pageSize));
        if (page > totalPages)
            page = totalPages;

        var rows = await filteredQuery
            .Include(r => r.DonDatSan).ThenInclude(d => d.NguoiDung)
            .Include(r => r.NguoiDung)
            .Include(r => r.San)
            .OrderByDescending(r => r.NgayTao)
            .ThenByDescending(r => r.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return new FacilityReviewsPageVM
        {
            CoSoId = facility.Id,
            TenCoSo = facility.TenCoSo,
            SanId = courtId,
            DiemTrungBinh = facility.DiemDanhGiaTrungBinh,
            SoLuotDanhGia = facility.SoLuotDanhGia,
            SelectedStar = starFilter,
            CurrentPage = page,
            TotalPages = totalPages,
            TotalFilteredCount = totalFiltered,
            Breakdown = breakdown,
            Items = rows.Select(r => MapDetailVM(r, currentUserId: 0, now: now)).ToList()
        };
    }

    public async Task<List<ReviewManageItemVM>> ListForFacilityAsync(long actorUserId, long? facilityId = null, string? replyFilter = null)
    {
        if (actorUserId <= 0)
            throw new FacilityAccessException();

        var candidateIds = await db.CoSos.AsNoTracking()
            .Where(c => c.ChuSoHuuId == actorUserId
                || c.ThanhVienCoSos.Any(m => m.NguoiDungId == actorUserId && m.TrangThaiHoatDong))
            .Select(c => c.Id)
            .ToListAsync();

        var allowedIds = new List<long>();
        foreach (var cid in candidateIds)
        {
            if (await HasFacilityReviewManageAccessAsync(actorUserId, cid))
                allowedIds.Add(cid);
        }

        if (facilityId.HasValue)
        {
            if (!allowedIds.Contains(facilityId.Value))
                throw new FacilityAccessException();
            allowedIds = [facilityId.Value];
        }

        if (allowedIds.Count == 0)
            return [];

        var query = db.DanhGiaCoSos.AsNoTracking()
            .Include(r => r.DonDatSan).ThenInclude(d => d.CoSo)
            .Include(r => r.DonDatSan).ThenInclude(d => d.NguoiDung)
            .Include(r => r.NguoiDung)
            .Include(r => r.San)
            .Include(r => r.NguoiPhanHoi)
            .Where(r => allowedIds.Contains(r.CoSoId ?? r.DonDatSan.CoSoId));

        if (replyFilter == "UNREPLIED")
            query = query.Where(r => r.PhanHoiChuSan == null || r.PhanHoiChuSan == "");
        else if (replyFilter == "REPLIED")
            query = query.Where(r => r.PhanHoiChuSan != null && r.PhanHoiChuSan != "");

        var rows = await query
            .OrderBy(r => r.PhanHoiChuSan != null ? 1 : 0)
            .ThenByDescending(r => r.NgayTao)
            .Take(200)
            .ToListAsync();

        return rows.Select(MapManageVM).ToList();
    }

    public async Task<List<ReviewManageItemVM>> ListForAdminAsync(string? visibilityFilter = null, int? starFilter = null, string? keyword = null)
    {
        var query = db.DanhGiaCoSos.AsNoTracking()
            .Include(r => r.DonDatSan).ThenInclude(d => d.CoSo)
            .Include(r => r.DonDatSan).ThenInclude(d => d.NguoiDung)
            .Include(r => r.NguoiDung)
            .Include(r => r.San)
            .Include(r => r.NguoiPhanHoi)
            .AsQueryable();

        if (visibilityFilter == "HIDDEN")
            query = query.Where(r => r.DaAn);
        else if (visibilityFilter == "VISIBLE")
            query = query.Where(r => !r.DaAn);

        if (starFilter is >= 1 and <= 5)
            query = query.Where(r => r.SoSao == starFilter.Value);

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            query = query.Where(r =>
                (r.NhanXet != null && r.NhanXet.Contains(kw)) ||
                r.DonDatSan.MaDatSan.Contains(kw) ||
                r.DonDatSan.TenKhachHang.Contains(kw) ||
                (r.DonDatSan.CoSo != null && r.DonDatSan.CoSo.TenCoSo.Contains(kw)));
        }

        var rows = await query
            .OrderByDescending(r => r.NgayTao)
            .Take(250)
            .ToListAsync();

        return rows.Select(MapManageVM).ToList();
    }

    private async Task<bool> HasFacilityReviewManageAccessAsync(long userId, long facilityId)
    {
        var isOwner = await db.CoSos.AnyAsync(c =>
            c.Id == facilityId
            && c.ChuSoHuuId == userId
            && (c.TrangThaiDuyet == "DA_DUYET" || (c.TrangThaiDuyet == "CHO_DUYET" && c.DonDatSans.Any())));
        if (isOwner)
            return true;

        return await access.HasOperationalPermission(userId, facilityId, "XEM_LICH")
            || await access.HasOperationalPermission(userId, facilityId, "CHECK_IN")
            || await access.HasOperationalPermission(userId, facilityId, "DOI_HUY_DON")
            || await access.HasPermission(userId, facilityId, "QUAN_LY_THANH_VIEN");
    }

    private async Task AcquireFacilityReviewLockAsync(long facilityId)
    {
        await db.Database.ExecuteSqlRawAsync(
            "DECLARE @r int; EXEC @r = sys.sp_getapplock @Resource = {0}, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000; IF @r < 0 THROW 51305, N'Hệ thống đang cập nhật đánh giá cơ sở. Vui lòng thử lại sau giây lát.', 1;",
            $"QLSB:REVIEW_CO_SO:{facilityId}");
    }

    private async Task RecalculateLockedAsync(long facilityId, long? courtId, DateTime now)
    {
        var facilityStats = await db.DanhGiaCoSos
            .Where(r => !r.DaAn && (r.CoSoId == facilityId || (r.CoSoId == null && r.DonDatSan.CoSoId == facilityId)))
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Count = g.Count(),
                Avg = g.Average(x => (decimal)x.SoSao)
            })
            .SingleOrDefaultAsync();

        var facilityCount = facilityStats?.Count ?? 0;
        var facilityAvg = facilityCount == 0
            ? 0.00m
            : Math.Round(facilityStats!.Avg, 2, MidpointRounding.AwayFromZero);

        var facility = await db.CoSos.SingleOrDefaultAsync(c => c.Id == facilityId);
        if (facility is not null)
        {
            facility.DiemDanhGiaTrungBinh = facilityAvg;
            facility.SoLuotDanhGia = facilityCount;
            facility.NgayCapNhat = now;
        }

        if (courtId.HasValue)
        {
            var courtStats = await db.DanhGiaCoSos
                .Where(r => !r.DaAn && r.SanId == courtId.Value)
                .GroupBy(_ => 1)
                .Select(g => new
                {
                    Count = g.Count(),
                    Avg = g.Average(x => (decimal)x.SoSao)
                })
                .SingleOrDefaultAsync();

            var courtCount = courtStats?.Count ?? 0;
            var courtAvg = courtCount == 0
                ? 0.00m
                : Math.Round(courtStats!.Avg, 2, MidpointRounding.AwayFromZero);

            var court = await db.Sans.SingleOrDefaultAsync(s => s.Id == courtId.Value);
            if (court is not null)
            {
                court.DiemDanhGiaTrungBinh = courtAvg;
                court.SoLuotDanhGia = courtCount;
                court.NgayCapNhat = now;
            }
        }

        await db.SaveChangesAsync();
    }

    private async Task<ReviewDetailVM> LoadDetailAsync(long reviewId, long currentUserId)
    {
        var now = await ServerNowAsync();
        var review = await db.DanhGiaCoSos.AsNoTracking()
            .Include(r => r.DonDatSan).ThenInclude(d => d.CoSo)
            .Include(r => r.DonDatSan).ThenInclude(d => d.NguoiDung)
            .Include(r => r.NguoiDung)
            .Include(r => r.San)
            .SingleAsync(r => r.Id == reviewId);

        return MapDetailVM(review, currentUserId, now);
    }

    private static CanReviewResult EvaluateEligibility(DonDatSan order, long currentUserId, DateTime now)
    {
        if (!order.NguoiDungId.HasValue || order.NguoiDungId.Value != currentUserId)
        {
            return new CanReviewResult
            {
                HasOrder = true,
                CanCreate = false,
                CanEdit = false,
                BlockedReason = "Chỉ tài khoản khách hàng sở hữu đơn đặt sân mới được đánh giá.",
                ServerNow = now
            };
        }

        var existing = order.DanhGiaCoSo is null ? null : MapDetailVM(order.DanhGiaCoSo, currentUserId, now, order);
        if (existing is not null)
        {
            return new CanReviewResult
            {
                HasOrder = true,
                CanCreate = false,
                CanEdit = existing.CanEdit,
                EditDeadline = existing.EditDeadline,
                RemainingEditDays = existing.RemainingEditDays,
                BlockedReason = existing.DaAn
                    ? "Đánh giá của bạn hiện đang bị quản trị viên ẩn."
                    : existing.CanEdit
                        ? null
                        : $"Đã khóa chỉnh sửa sau {EditWindowDays} ngày.",
                ServerNow = now,
                ExistingReview = existing
            };
        }

        var activeSlots = order.ChiTietDatSans
            .Where(c => c.TrangThaiSlot is not ("DA_DOI" or "DA_HUY"))
            .ToList();

        if (order.TrangThai is "CHO_THANH_TOAN" or "DA_HUY" or "HET_HAN"
            || activeSlots.Count == 0
            || activeSlots.Any(c => c.TrangThaiSlot == "VANG_MAT"))
        {
            return new CanReviewResult
            {
                HasOrder = true,
                CanCreate = false,
                BlockedReason = "Không thể đánh giá đơn chưa thanh toán, đã hủy, hết hạn hoặc vắng mặt.",
                ServerNow = now
            };
        }

        if (order.TrangThai == "HOAN_THANH")
        {
            return new CanReviewResult
            {
                HasOrder = true,
                CanCreate = true,
                ServerNow = now
            };
        }

        if (order.TrangThai == "DANG_SU_DUNG" && activeSlots.All(c => c.TrangThaiSlot == "DA_CHECK_IN"))
        {
            var maxEnd = activeSlots.Max(c => VietnamTime.End(c.NgaySuDung, c.GioKetThuc));
            if (now >= maxEnd)
            {
                return new CanReviewResult
                {
                    HasOrder = true,
                    CanCreate = true,
                    ServerNow = now
                };
            }

            return new CanReviewResult
            {
                HasOrder = true,
                CanCreate = false,
                BlockedReason = $"Buổi chơi kết thúc lúc {maxEnd:HH:mm dd/MM/yyyy}. Bạn có thể đánh giá sau giờ kết thúc.",
                ServerNow = now
            };
        }

        return new CanReviewResult
        {
            HasOrder = true,
            CanCreate = false,
            BlockedReason = "Bạn chỉ có thể đánh giá sau khi đã check-in và kết thúc buổi chơi.",
            ServerNow = now
        };
    }

    private static ReviewDetailVM MapDetailVM(DanhGiaCoSo r, long currentUserId, DateTime now, DonDatSan? orderOverride = null)
    {
        var order = orderOverride ?? r.DonDatSan;
        var authorName = r.NguoiDung?.HoVaTen ?? order?.NguoiDung?.HoVaTen ?? order?.TenKhachHang ?? "Khách hàng";
        var masked = MaskName(authorName);
        var initial = string.IsNullOrWhiteSpace(authorName) ? "K" : authorName.Trim()[0].ToString().ToUpperInvariant();
        var deadline = r.NgayTao.AddDays(EditWindowDays);
        var ownerUserId = r.NguoiDungId ?? order?.NguoiDungId;
        var canEdit = currentUserId > 0 && ownerUserId == currentUserId && !r.DaAn && now <= deadline;
        var remainingDays = canEdit ? Math.Max(1, (int)Math.Ceiling((deadline - now).TotalDays)) : 0;

        var primaryCourtName = r.San?.TenSan
            ?? order?.ChiTietDatSans.FirstOrDefault(c => c.TrangThaiSlot is not ("DA_DOI" or "DA_HUY"))?.San?.TenSan
            ?? "Sân thi đấu";

        return new ReviewDetailVM
        {
            Id = r.Id,
            DonDatSanId = r.DonDatSanId,
            MaDatSan = order?.MaDatSan ?? "",
            NguoiDungId = ownerUserId,
            CoSoId = r.CoSoId ?? order?.CoSoId ?? 0,
            TenCoSo = r.CoSo?.TenCoSo ?? order?.CoSo?.TenCoSo ?? "",
            SanId = r.SanId,
            TenSan = primaryCourtName,
            MaskedAuthorName = masked,
            AuthorInitial = initial,
            SoSao = r.SoSao,
            DiemMatSan = r.DiemMatSan,
            DiemDichVu = r.DiemDichVu,
            DiemTienIch = r.DiemTienIch,
            NhanXet = r.NhanXet ?? "",
            PhanHoiChuSan = r.PhanHoiChuSan,
            NgayPhanHoi = r.NgayPhanHoi,
            DaAn = r.DaAn,
            NgayTao = r.NgayTao,
            NgayCapNhat = r.NgayCapNhat,
            EditDeadline = deadline,
            CanEdit = canEdit,
            RemainingEditDays = remainingDays
        };
    }

    private static ReviewManageItemVM MapManageVM(DanhGiaCoSo r)
    {
        var primaryCourt = r.San?.TenSan
            ?? r.DonDatSan.ChiTietDatSans.FirstOrDefault(c => c.TrangThaiSlot is not ("DA_DOI" or "DA_HUY"))?.San?.TenSan
            ?? "-";

        return new ReviewManageItemVM
        {
            Id = r.Id,
            DonDatSanId = r.DonDatSanId,
            MaDatSan = r.DonDatSan.MaDatSan,
            CoSoId = r.CoSoId ?? r.DonDatSan.CoSoId,
            TenCoSo = r.CoSo?.TenCoSo ?? r.DonDatSan.CoSo?.TenCoSo ?? "",
            SanId = r.SanId,
            TenSan = primaryCourt,
            CustomerName = r.NguoiDung?.HoVaTen ?? r.DonDatSan.TenKhachHang,
            CustomerPhone = r.NguoiDung?.SoDienThoai ?? r.DonDatSan.SdtKhachHang,
            SoSao = r.SoSao,
            DiemMatSan = r.DiemMatSan,
            DiemDichVu = r.DiemDichVu,
            DiemTienIch = r.DiemTienIch,
            NhanXet = r.NhanXet ?? "",
            PhanHoiChuSan = r.PhanHoiChuSan,
            NgayPhanHoi = r.NgayPhanHoi,
            NguoiPhanHoiName = r.NguoiPhanHoi?.HoVaTen,
            DaAn = r.DaAn,
            NgayTao = r.NgayTao,
            NgayCapNhat = r.NgayCapNhat
        };
    }

    public static string MaskName(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            return "Khách hàng";

        var parts = fullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1)
        {
            var single = parts[0];
            return single.Length <= 1 ? $"{single}***" : $"{single[0]}***";
        }

        var last = parts[^1];
        var lastPrefix = last.Length >= 1 ? last[0].ToString() : "";
        return $"{parts[0]} {lastPrefix}***";
    }

    private static void ValidateStar(byte? score, string label, bool required)
    {
        if (!score.HasValue)
        {
            if (required)
                throw new BusinessException($"{label} phải từ 1 đến 5 sao.");
            return;
        }

        if (score.Value is < 1 or > 5)
            throw new BusinessException($"{label} phải nằm trong khoảng từ 1 đến 5 sao.");
    }

    private static string SanitizeAndValidateText(string? raw, int minLen, int maxLen, string label, bool rejectSpamRepeats)
    {
        if (string.IsNullOrWhiteSpace(raw))
            throw new BusinessException($"{label} không được để trống.");

        if (HtmlOrScriptRegex().IsMatch(raw))
            throw new BusinessException($"{label} không được chứa thẻ HTML hoặc mã kịch bản.");

        var normalized = WhitespaceRegex().Replace(raw.Trim(), " ");
        if (normalized.Length < minLen)
            throw new BusinessException($"{label} phải có ít nhất {minLen} ký tự.");
        if (normalized.Length > maxLen)
            throw new BusinessException($"{label} không được vượt quá {maxLen} ký tự.");

        if (rejectSpamRepeats && RepeatedCharRegex().IsMatch(normalized))
            throw new BusinessException($"{label} chứa chuỗi ký tự lặp lại vô nghĩa. Vui lòng nhập nội dung chân thực.");

        if (normalized.Count(char.IsLetterOrDigit) < 3)
            throw new BusinessException($"{label} cần chứa nội dung chữ hoặc số có nghĩa.");

        if (ProfanityFilter.ContainsProfanity(normalized))
            throw new BusinessException($"{label} chứa ngôn từ thô tục, lăng mạ hoặc không phù hợp. Vui lòng sử dụng ngôn từ lịch sự.");

        return normalized;
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex) =>
        ex.InnerException is SqlException sql && sql.Number is 2601 or 2627;

    [GeneratedRegex(@"<\s*/?\s*[a-zA-Z!/?][^>]*>|(?i)\b(javascript:|vbscript:)|(?i)\bon\w+\s*=")]
    private static partial Regex HtmlOrScriptRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"(.)\1{7,}")]
    private static partial Regex RepeatedCharRegex();
}

