using System.Data;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Services;

public interface IVoucherService
{
    Task<VoucherValidationResult> ValidateVoucherAsync(
        long userId,
        long facilityId,
        string? code,
        decimal courtAmount,
        decimal serviceAmount,
        decimal currentCourtDeposit,
        decimal rentalDeposit,
        TimeOnly? slotStart,
        TimeOnly? slotEnd,
        DateTime? nowOverride = null);

    Task<VoucherApplyResult> ApplyVoucherInBookingAsync(long orderId, long userId, string code, DateTime now);
    Task<VoucherApplyResult> ApplyVoucherToExistingOrderAsync(long actorUserId, long orderId, string code, string version);
    Task RemoveVoucherFromUnpaidOrderAsync(long actorUserId, long orderId, string version);
    Task ConfirmVoucherUsageInTxAsync(long orderId, DateTime now);
    Task ReleaseVoucherInTxAsync(long orderId, DateTime now);
    Task<bool> TryReclaimReleasedVoucherInTxAsync(DonDatSan order, DateTime now);
    Task<int> ReleaseExpiredVoucherHoldsAsync(DateTime now);

    Task<List<VoucherCardVM>> GetAvailableForBookingAsync(
        long userId,
        long facilityId,
        decimal eligibleAmount,
        TimeOnly? slotStart,
        TimeOnly? slotEnd);

    Task CollectVoucherForUserAsync(long userId, long voucherId);

    Task<List<VoucherAdminItemVM>> ListForFacilityAsync(long actorUserId, long facilityId);
    Task<List<VoucherAdminItemVM>> ListForAdminAsync(string? scopeFilter = null, bool? activeFilter = null, string? keyword = null);
    Task<long> SaveVoucherAsync(long actorUserId, VoucherForm form, bool isAdminArea);
    Task ToggleActiveAsync(long actorUserId, long voucherId, bool active, bool isAdminArea);
    Task<List<VoucherUsageRowVM>> GetUsageHistoryAsync(long actorUserId, long voucherId, bool isAdminArea);
}

public class VoucherService(
    QuanLySanBaiContext db,
    AccessService access,
    RealtimeUpdates? updates = null) : IVoucherService
{
    private static readonly TimeOnly DefaultOffPeakStart = new(5, 0);
    private static readonly TimeOnly DefaultOffPeakEnd = new(16, 0);

    private Task<DateTime> ServerNowAsync() =>
        db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync();

    private Task AcquireScheduleLockAsync() =>
        db.Database.ExecuteSqlRawAsync(
            "DECLARE @r int; EXEC @r = sys.sp_getapplock @Resource = N'QLSB:LICH_SAN', @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000; IF @r < 0 THROW 51305, N'Lịch đang được thao tác, hãy thử lại.', 1;");

    private Task AcquireVoucherLockAsync(long voucherId) =>
        db.Database.ExecuteSqlRawAsync(
            "DECLARE @r int; EXEC @r = sys.sp_getapplock @Resource = {0}, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000; IF @r < 0 THROW 51305, N'Hệ thống đang xử lý lượt dùng voucher này, vui lòng thử lại.', 1;",
            $"QLSB:VOUCHER:{voucherId}");

    private static string NormalizeCode(string? code) => (code ?? "").Trim().ToUpperInvariant();

    private static bool IsOffPeakMatched(Voucher voucher, TimeOnly? slotStart, TimeOnly? slotEnd, out string? error)
    {
        error = null;
        if (!voucher.ChiApDungGioThapDiem)
            return true;

        if (!slotStart.HasValue || !slotEnd.HasValue)
        {
            error = "Không xác định được khung giờ sử dụng để áp dụng voucher giờ thấp điểm.";
            return false;
        }

        var lowStart = voucher.GioThapDiemTu ?? DefaultOffPeakStart;
        var lowEnd = voucher.GioThapDiemDen ?? DefaultOffPeakEnd;

        var slotStartSpan = slotStart.Value.ToTimeSpan();
        var slotEndSpan = slotEnd.Value == TimeOnly.MinValue ? TimeSpan.FromHours(24) : slotEnd.Value.ToTimeSpan();
        var lowStartSpan = lowStart.ToTimeSpan();
        var lowEndSpan = lowEnd == TimeOnly.MinValue ? TimeSpan.FromHours(24) : lowEnd.ToTimeSpan();

        if (slotStartSpan < lowStartSpan || slotEndSpan > lowEndSpan)
        {
            var endText = lowEnd == TimeOnly.MinValue ? "24:00" : lowEnd.ToString("HH:mm");
            error = $"Voucher chỉ áp dụng cho khung giờ thấp điểm ({lowStart:HH:mm}–{endText}).";
            return false;
        }
        return true;
    }

    public static decimal ComputeDiscount(Voucher voucher, decimal eligibleAmount)
    {
        if (eligibleAmount <= 0m) return 0m;

        decimal raw;
        if (string.Equals(voucher.LoaiGiam, "SO_TIEN", StringComparison.OrdinalIgnoreCase))
        {
            raw = voucher.GiaTriGiam;
        }
        else
        {
            raw = decimal.Round(eligibleAmount * voucher.GiaTriGiam / 100m, 0, MidpointRounding.AwayFromZero);
            if (voucher.GiamToiDa.HasValue)
                raw = Math.Min(raw, voucher.GiamToiDa.Value);
        }

        return decimal.Round(Math.Clamp(raw, 0m, eligibleAmount), 2, MidpointRounding.AwayFromZero);
    }

    private string? CheckEligibilityRules(
        Voucher voucher,
        long facilityId,
        decimal eligibleAmount,
        TimeOnly? slotStart,
        TimeOnly? slotEnd,
        DateTime now,
        int occupiedCount,
        int userUsedCount)
    {
        if (!voucher.TrangThai)
            return $"Mã voucher {voucher.MaVoucher} hiện đang tạm khóa.";

        if (now < voucher.NgayBatDau)
            return $"Mã voucher {voucher.MaVoucher} chưa đến thời gian áp dụng (bắt đầu {voucher.NgayBatDau:dd/MM/yyyy HH:mm}).";

        if (now > voucher.NgayKetThuc)
            return $"Mã voucher {voucher.MaVoucher} đã hết hạn sử dụng.";

        if (voucher.LoaiPhatHanh == "CO_SO" && voucher.CoSoId != facilityId)
            return $"Mã voucher {voucher.MaVoucher} chỉ áp dụng cho cơ sở khác.";

        if (!IsOffPeakMatched(voucher, slotStart, slotEnd, out var offPeakErr))
            return offPeakErr;

        if (eligibleAmount < voucher.GiaTriDonToiThieu)
            return $"Đơn cần tối thiểu {voucher.GiaTriDonToiThieu:N0} đ (tiền sân + dịch vụ) để dùng mã {voucher.MaVoucher}.";

        if (occupiedCount >= voucher.SoLuongTong)
            return $"Mã voucher {voucher.MaVoucher} đã hết lượt sử dụng ({voucher.SoLuongTong}/{voucher.SoLuongTong}).";

        if (userUsedCount >= voucher.GioiHanMoiUser)
            return $"Bạn đã dùng hết hạn mức ({voucher.GioiHanMoiUser} lần) cho mã voucher {voucher.MaVoucher}.";

        return null;
    }

    private async Task<int> LazyCleanupExpiredHoldsInTxAsync(Voucher voucher, DateTime now)
    {
        var expiredRows = await db.LichSuDungVouchers
            .Include(x => x.DonDatSan)
            .Where(x => x.VoucherId == voucher.Id
                && x.TrangThai == "GIU_CHO"
                && (x.GiuChoDen <= now || x.DonDatSan.TrangThai == "HET_HAN" || x.DonDatSan.TrangThai == "DA_HUY"))
            .ToListAsync();

        if (expiredRows.Count == 0)
            return 0;

        foreach (var row in expiredRows)
        {
            row.TrangThai = "DA_GIAI_TOA";
            row.NgayGiaiToa = now;
            row.GiuChoDen = null;
        }

        // Bảo vệ CK_Voucher_HanMuc: không bao giờ trừ xuống âm
        voucher.SoLuongDaDung = Math.Max(0, voucher.SoLuongDaDung - expiredRows.Count);
        await db.SaveChangesAsync();
        foreach (var row in expiredRows)
            db.Entry(row).State = EntityState.Detached;
        return expiredRows.Count;
    }

    public async Task<VoucherValidationResult> ValidateVoucherAsync(
        long userId,
        long facilityId,
        string? code,
        decimal courtAmount,
        decimal serviceAmount,
        decimal currentCourtDeposit,
        decimal rentalDeposit,
        TimeOnly? slotStart,
        TimeOnly? slotEnd,
        DateTime? nowOverride = null)
    {
        var normalized = NormalizeCode(code);
        var eligible = Math.Max(0m, courtAmount + serviceAmount);

        VoucherValidationResult Fail(string msg) => new()
        {
            Success = false,
            ErrorMessage = msg,
            MaVoucher = normalized,
            CourtAmount = courtAmount,
            ServiceAmount = serviceAmount,
            OriginalEligibleTotal = eligible,
            RentalDeposit = rentalDeposit,
            NewTotalDue = eligible,
            AdjustedCourtDeposit = Math.Min(currentCourtDeposit, eligible),
            AdjustedTotalDeposit = Math.Min(currentCourtDeposit, eligible) + rentalDeposit,
            AdjustedGrandTotal = eligible + rentalDeposit
        };

        if (string.IsNullOrWhiteSpace(normalized))
            return Fail("Vui lòng nhập mã voucher.");

        if (userId <= 0)
            return Fail("Voucher chỉ áp dụng cho tài khoản khách hàng đã đăng nhập.");

        var voucher = await db.Vouchers.AsNoTracking()
            .SingleOrDefaultAsync(v => v.MaVoucher == normalized);
        if (voucher is null)
            return Fail($"Không tìm thấy mã voucher '{normalized}'.");

        var now = nowOverride ?? await ServerNowAsync();

        var occupiedCount = await db.LichSuDungVouchers.AsNoTracking()
            .CountAsync(x => x.VoucherId == voucher.Id &&
                (x.TrangThai == "DA_AP_DUNG" ||
                 (x.TrangThai == "GIU_CHO" && x.GiuChoDen > now && x.DonDatSan.TrangThai != "HET_HAN" && x.DonDatSan.TrangThai != "DA_HUY")));

        var userUsedCount = await db.LichSuDungVouchers.AsNoTracking()
            .CountAsync(x => x.VoucherId == voucher.Id && x.NguoiDungId == userId &&
                (x.TrangThai == "DA_AP_DUNG" ||
                 (x.TrangThai == "GIU_CHO" && x.GiuChoDen > now && x.DonDatSan.TrangThai != "HET_HAN" && x.DonDatSan.TrangThai != "DA_HUY")));

        var err = CheckEligibilityRules(voucher, facilityId, eligible, slotStart, slotEnd, now, occupiedCount, userUsedCount);
        if (err is not null)
            return Fail(err);

        var discount = ComputeDiscount(voucher, eligible);
        var newTotalDue = Math.Max(0m, eligible - discount);
        var adjustedCourtDeposit = Math.Min(currentCourtDeposit, newTotalDue);

        return new VoucherValidationResult
        {
            Success = true,
            VoucherId = voucher.Id,
            MaVoucher = voucher.MaVoucher,
            TieuDe = voucher.TieuDe,
            LoaiPhatHanh = voucher.LoaiPhatHanh,
            LoaiGiam = voucher.LoaiGiam,
            GiaTriGiam = voucher.GiaTriGiam,
            GiamToiDa = voucher.GiamToiDa,
            BenChiuGiam = voucher.BenChiuGiam,
            CourtAmount = courtAmount,
            ServiceAmount = serviceAmount,
            OriginalEligibleTotal = eligible,
            DiscountAmount = discount,
            RentalDeposit = rentalDeposit,
            NewTotalDue = newTotalDue,
            AdjustedCourtDeposit = adjustedCourtDeposit,
            AdjustedTotalDeposit = adjustedCourtDeposit + rentalDeposit,
            AdjustedGrandTotal = newTotalDue + rentalDeposit,
            RemainingQuota = Math.Max(0, voucher.SoLuongTong - occupiedCount),
            UserRemainingQuota = Math.Max(0, voucher.GioiHanMoiUser - userUsedCount)
        };
    }

    public async Task<VoucherApplyResult> ApplyVoucherInBookingAsync(long orderId, long userId, string code, DateTime now)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("ApplyVoucherInBookingAsync phải chạy trong transaction.");

        var normalized = NormalizeCode(code);
        if (string.IsNullOrWhiteSpace(normalized))
            throw new BusinessException("Mã voucher không hợp lệ.");

        var order = await db.DonDatSans
            .Include(d => d.ChiTietDatSans)
            .SingleOrDefaultAsync(d => d.Id == orderId)
            ?? throw new BusinessException("Không tìm thấy đơn đặt sân.");

        if (!order.NguoiDungId.HasValue || order.NguoiDungId.Value != userId)
            throw new BusinessException("Voucher chỉ áp dụng cho đơn có tài khoản khách hàng hợp lệ.");

        if (order.TrangThai != "CHO_THANH_TOAN" || order.ThoiGianHetHanGiuCho is null || order.ThoiGianHetHanGiuCho <= now)
            throw new BusinessException("Đơn không còn ở trạng thái giữ chỗ để áp dụng voucher.");

        var voucher = await db.Vouchers.SingleOrDefaultAsync(v => v.MaVoucher == normalized)
            ?? throw new BusinessException($"Mã voucher '{normalized}' không tồn tại.");

        // Tầng khóa 3 (sau QLSB:LICH_SAN và QLSB:DICH_VU_CO_SO nếu có)
        await AcquireVoucherLockAsync(voucher.Id);
        await db.Entry(voucher).ReloadAsync();

        var existingActive = await db.LichSuDungVouchers
            .SingleOrDefaultAsync(x => x.DonDatSanId == order.Id && (x.TrangThai == "GIU_CHO" || x.TrangThai == "DA_AP_DUNG"));
        if (existingActive is not null)
            throw new BusinessException("Đơn đã được áp dụng một voucher khác.");

        return await ApplyLockedVoucherToOrderAsync(order, voucher, userId, now, baseCourtDepositOverride: null);
    }

    public async Task<VoucherApplyResult> ApplyVoucherToExistingOrderAsync(long actorUserId, long orderId, string code, string version)
    {
        var normalized = NormalizeCode(code);
        if (string.IsNullOrWhiteSpace(normalized))
            throw new BusinessException("Vui lòng nhập mã voucher muốn áp dụng.");

        if (db.ChangeTracker.HasChanges())
            db.ChangeTracker.Clear();

        long? customerId = null;
        VoucherApplyResult result;

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);

        // Thứ tự khóa 3 tầng bất biến: Layer 1 -> Layer 3
        await AcquireScheduleLockAsync();

        var order = await db.DonDatSans
            .Include(d => d.ChiTietDatSans)
            .SingleOrDefaultAsync(d => d.Id == orderId)
            ?? throw new BusinessException("Không tìm thấy đơn đặt sân.");

        var isOwner = order.NguoiDungId == actorUserId;
        var isStaff = await db.NguoiDungs.AsNoTracking().AnyAsync(u => u.Id == actorUserId && u.TrangThai)
            && await access.HasOperationalPermission(actorUserId, order.CoSoId, "THU_TIEN");
        if (!isOwner && !isStaff)
            throw new FacilityAccessException();

        if (!string.IsNullOrEmpty(version) && Convert.ToBase64String(order.RowVersion) != version)
            throw new BusinessException("Đơn đã thay đổi. Vui lòng tải lại trang trước khi áp dụng voucher.");

        var now = await ServerNowAsync();
        if (order.TrangThai != "CHO_THANH_TOAN" || order.ThoiGianHetHanGiuCho is null || order.ThoiGianHetHanGiuCho <= now)
            throw new BusinessException("Chỉ có thể áp dụng hoặc đổi voucher khi đơn đang chờ thanh toán và còn hạn giữ chỗ.");

        if (await db.ThanhToanDons.AnyAsync(p => p.DonDatSanId == order.Id && (p.TrangThai == "THANH_CONG" || p.TrangThai == "DANG_XU_LY")))
            throw new BusinessException("Đơn đã phát sinh thanh toán, không thể thay đổi voucher.");

        if (!order.NguoiDungId.HasValue)
            throw new BusinessException("Voucher chỉ áp dụng cho đơn có liên kết tài khoản khách hàng (không áp dụng cho khách vãng lai ẩn danh).");

        var newVoucher = await db.Vouchers.SingleOrDefaultAsync(v => v.MaVoucher == normalized)
            ?? throw new BusinessException($"Mã voucher '{normalized}' không tồn tại.");

        var existingHold = await db.LichSuDungVouchers
            .SingleOrDefaultAsync(x => x.DonDatSanId == order.Id && (x.TrangThai == "GIU_CHO" || x.TrangThai == "DA_AP_DUNG"));

        // Khóa voucher theo thứ tự ID tăng dần để phòng deadlock khi hoán đổi giữa 2 mã
        if (existingHold is not null && existingHold.VoucherId != newVoucher.Id)
        {
            var firstId = Math.Min(existingHold.VoucherId, newVoucher.Id);
            var secondId = Math.Max(existingHold.VoucherId, newVoucher.Id);
            await AcquireVoucherLockAsync(firstId);
            await AcquireVoucherLockAsync(secondId);
        }
        else
        {
            await AcquireVoucherLockAsync(newVoucher.Id);
        }

        await db.Entry(newVoucher).ReloadAsync();

        // ĐIỂM NGHẼN VI MÔ #3: Nếu đổi mã, PHẢI cập nhật bản ghi cũ sang DA_GIAI_TOA & SaveChanges trước khi insert bản ghi mới
        if (existingHold is not null)
        {
            var oldVoucher = existingHold.VoucherId == newVoucher.Id
                ? newVoucher
                : await db.Vouchers.SingleOrDefaultAsync(v => v.Id == existingHold.VoucherId);

            existingHold.TrangThai = "DA_GIAI_TOA";
            existingHold.NgayGiaiToa = now;
            existingHold.GiuChoDen = null;
            if (oldVoucher is not null)
                oldVoucher.SoLuongDaDung = Math.Max(0, oldVoucher.SoLuongDaDung - 1);

            await db.SaveChangesAsync();
            db.Entry(existingHold).State = EntityState.Detached;
            order.LichSuDungVoucher = null;
        }

        // Khôi phục lại mức cọc gốc từ BangGia trước khi áp mã mới (tránh kẹt mức cọc bị ép từ voucher trước)
        var baseCourtDeposit = await ResolveBaseCourtDepositAsync(order);
        result = await ApplyLockedVoucherToOrderAsync(order, newVoucher, order.NguoiDungId.Value, now, baseCourtDeposit);

        // Hủy các QR cũ đang KHOI_TAO để khách tạo QR đúng theo số tiền mới
        var openQrs = await db.GiaoDichCongThanhToans
            .Where(g => g.DonDatSanId == order.Id && g.TrangThai == "KHOI_TAO")
            .ToListAsync();
        foreach (var qr in openQrs)
        {
            qr.TrangThai = "DA_HUY";
            qr.NgayCapNhat = now;
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        customerId = order.NguoiDungId;

        if (updates is not null)
            await updates.PaymentChanged(order.Id, customerId);

        return result;
    }

    public async Task RemoveVoucherFromUnpaidOrderAsync(long actorUserId, long orderId, string version)
    {
        if (db.ChangeTracker.HasChanges())
            db.ChangeTracker.Clear();

        long? customerId = null;

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await AcquireScheduleLockAsync();

        var order = await db.DonDatSans
            .Include(d => d.ChiTietDatSans)
            .SingleOrDefaultAsync(d => d.Id == orderId)
            ?? throw new BusinessException("Không tìm thấy đơn đặt sân.");

        var isOwner = order.NguoiDungId == actorUserId;
        var isStaff = await db.NguoiDungs.AsNoTracking().AnyAsync(u => u.Id == actorUserId && u.TrangThai)
            && await access.HasOperationalPermission(actorUserId, order.CoSoId, "THU_TIEN");
        if (!isOwner && !isStaff)
            throw new FacilityAccessException();

        if (!string.IsNullOrEmpty(version) && Convert.ToBase64String(order.RowVersion) != version)
            throw new BusinessException("Đơn đã thay đổi. Vui lòng tải lại trang.");

        var now = await ServerNowAsync();
        if (order.TrangThai != "CHO_THANH_TOAN" || order.ThoiGianHetHanGiuCho is null || order.ThoiGianHetHanGiuCho <= now)
            throw new BusinessException("Chỉ có thể gỡ voucher khi đơn đang chờ thanh toán và còn hạn giữ chỗ.");

        if (await db.ThanhToanDons.AnyAsync(p => p.DonDatSanId == order.Id && (p.TrangThai == "THANH_CONG" || p.TrangThai == "DANG_XU_LY")))
            throw new BusinessException("Đơn đã có giao dịch thanh toán, không thể gỡ voucher.");

        await ReleaseVoucherInTxAsync(order.Id, now);

        var baseCourtDeposit = await ResolveBaseCourtDepositAsync(order);
        order.TienGiamGia = 0m;
        order.VoucherIdSnapshot = null;
        order.MaVoucherSnapshot = null;
        order.LoaiGiamSnapshot = null;
        order.GiaTriGiamSnapshot = null;
        order.BenChiuGiamSnapshot = null;
        var maxTotal = Math.Max(0m, order.TongTienSan + order.TongTienDichVu + order.TongPhiPhat);
        order.TienCocYeuCau = Math.Min(baseCourtDeposit, maxTotal);
        order.NgayCapNhat = now;

        var openQrs = await db.GiaoDichCongThanhToans
            .Where(g => g.DonDatSanId == order.Id && g.TrangThai == "KHOI_TAO")
            .ToListAsync();
        foreach (var qr in openQrs)
        {
            qr.TrangThai = "DA_HUY";
            qr.NgayCapNhat = now;
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        customerId = order.NguoiDungId;

        if (updates is not null)
            await updates.PaymentChanged(order.Id, customerId);
    }

    private async Task<decimal> ResolveBaseCourtDepositAsync(DonDatSan order)
    {
        var activeSlot = order.ChiTietDatSans.FirstOrDefault(c => c.TrangThaiSlot is not ("DA_DOI" or "DA_HUY"))
            ?? order.ChiTietDatSans.FirstOrDefault();
        if (activeSlot is null)
            return order.TienCocYeuCau;

        var bangGia = await db.BangGia.AsNoTracking()
            .SingleOrDefaultAsync(b => b.Id == activeSlot.BangGiaId);
        return bangGia?.TienCocToiThieu ?? order.TienCocYeuCau;
    }

    private async Task<VoucherApplyResult> ApplyLockedVoucherToOrderAsync(
        DonDatSan order,
        Voucher voucher,
        long customerUserId,
        DateTime now,
        decimal? baseCourtDepositOverride)
    {
        await LazyCleanupExpiredHoldsInTxAsync(voucher, now);

        var activeSlot = order.ChiTietDatSans
            .FirstOrDefault(c => c.TrangThaiSlot is not ("DA_DOI" or "DA_HUY"))
            ?? order.ChiTietDatSans.FirstOrDefault();

        var eligible = Math.Max(0m, order.TongTienSan + order.TongTienDichVu);

        var occupiedCount = await db.LichSuDungVouchers
            .CountAsync(x => x.VoucherId == voucher.Id && (x.TrangThai == "DA_AP_DUNG" || x.TrangThai == "GIU_CHO"));

        var userUsedCount = await db.LichSuDungVouchers
            .CountAsync(x => x.VoucherId == voucher.Id && x.NguoiDungId == customerUserId && (x.TrangThai == "DA_AP_DUNG" || x.TrangThai == "GIU_CHO"));

        var err = CheckEligibilityRules(
            voucher,
            order.CoSoId,
            eligible,
            activeSlot?.GioBatDau,
            activeSlot?.GioKetThuc,
            now,
            occupiedCount,
            userUsedCount);
        if (err is not null)
            throw new BusinessException(err);

        var discount = ComputeDiscount(voucher, eligible);
        if (discount <= 0m)
            throw new BusinessException("Số tiền giảm của voucher bằng 0 đ trên đơn này.");

        order.TienGiamGia = discount;
        var baseCourtDeposit = baseCourtDepositOverride ?? order.TienCocYeuCau;
        // TỬ HUYỆT #1: Bảo vệ CK_Don_Dat_San_TienCoc (tien_coc_yeu_cau <= tong_tien_phai_tra)
        var newTotalDue = Math.Max(0m, order.TongTienSan + order.TongTienDichVu + order.TongPhiPhat - order.TienGiamGia);
        order.TienCocYeuCau = Math.Min(baseCourtDeposit, newTotalDue);

        order.VoucherIdSnapshot = voucher.Id;
        order.MaVoucherSnapshot = voucher.MaVoucher;
        order.LoaiGiamSnapshot = voucher.LoaiGiam;
        order.GiaTriGiamSnapshot = voucher.GiaTriGiam;
        order.BenChiuGiamSnapshot = voucher.BenChiuGiam;
        order.NgayCapNhat = now;

        var history = new LichSuDungVoucher
        {
            VoucherId = voucher.Id,
            DonDatSanId = order.Id,
            NguoiDungId = customerUserId,
            SoTienGiamThucTe = discount,
            TrangThai = "GIU_CHO",
            GiuChoDen = order.ThoiGianHetHanGiuCho ?? now.AddMinutes(10),
            NgayApDung = null,
            NgayGiaiToa = null
        };
        db.LichSuDungVouchers.Add(history);

        voucher.SoLuongDaDung = Math.Clamp(occupiedCount + 1, 0, voucher.SoLuongTong);
        await db.SaveChangesAsync();

        return new VoucherApplyResult
        {
            VoucherId = voucher.Id,
            MaVoucher = voucher.MaVoucher,
            DiscountAmount = discount,
            NewTotalDue = newTotalDue,
            AdjustedDeposit = order.TienCocYeuCau,
            LichSuId = history.Id
        };
    }

    public async Task ConfirmVoucherUsageInTxAsync(long orderId, DateTime now)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("ConfirmVoucherUsageInTxAsync phải chạy trong transaction.");

        var hold = await db.LichSuDungVouchers
            .SingleOrDefaultAsync(x => x.DonDatSanId == orderId && x.TrangThai == "GIU_CHO");
        if (hold is null)
            return;

        await AcquireVoucherLockAsync(hold.VoucherId);

        hold.TrangThai = "DA_AP_DUNG";
        hold.NgayApDung = now;
        hold.GiuChoDen = null;
    }

    public async Task ReleaseVoucherInTxAsync(long orderId, DateTime now)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("ReleaseVoucherInTxAsync phải chạy trong transaction.");

        var activeRows = await db.LichSuDungVouchers
            .Where(x => x.DonDatSanId == orderId && (x.TrangThai == "GIU_CHO" || x.TrangThai == "DA_AP_DUNG"))
            .OrderBy(x => x.VoucherId)
            .ToListAsync();

        if (activeRows.Count == 0)
            return;

        foreach (var group in activeRows.GroupBy(x => x.VoucherId))
        {
            await AcquireVoucherLockAsync(group.Key);
            var voucher = await db.Vouchers.SingleOrDefaultAsync(v => v.Id == group.Key);
            var count = 0;
            foreach (var row in group)
            {
                row.TrangThai = "DA_GIAI_TOA";
                row.NgayGiaiToa = now;
                row.GiuChoDen = null;
                count++;
            }

            if (voucher is not null && count > 0)
            {
                // ĐIỂM NGHẼN VI MÔ #2: Bảo vệ CK_Voucher_HanMuc (không bao giờ âm)
                voucher.SoLuongDaDung = Math.Max(0, voucher.SoLuongDaDung - count);
            }
        }
    }

    public async Task<bool> TryReclaimReleasedVoucherInTxAsync(DonDatSan order, DateTime now)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("TryReclaimReleasedVoucherInTxAsync phải chạy trong transaction.");

        if (!order.NguoiDungId.HasValue)
            return false;

        // Nếu vẫn đang giữ chỗ/áp dụng thì giữ nguyên
        var existingActive = await db.LichSuDungVouchers
            .SingleOrDefaultAsync(x => x.DonDatSanId == order.Id && (x.TrangThai == "GIU_CHO" || x.TrangThai == "DA_AP_DUNG"));
        if (existingActive is not null)
        {
            order.TienGiamGia = Math.Min(existingActive.SoTienGiamThucTe, order.TongTienSan + order.TongTienDichVu + order.TongPhiPhat);
            return true;
        }

        // Tìm lịch sử bị giải tỏa trước đó do đơn hết hạn
        var lastReleased = await db.LichSuDungVouchers.AsNoTracking()
            .Where(x => x.DonDatSanId == order.Id && x.TrangThai == "DA_GIAI_TOA")
            .OrderByDescending(x => x.Id)
            .FirstOrDefaultAsync();
        if (lastReleased is null)
            return false;

        var voucher = await db.Vouchers.SingleOrDefaultAsync(v => v.Id == lastReleased.VoucherId);
        if (voucher is null)
            return false;

        await AcquireVoucherLockAsync(voucher.Id);
        await db.Entry(voucher).ReloadAsync();
        await LazyCleanupExpiredHoldsInTxAsync(voucher, now);

        var occupiedCount = await db.LichSuDungVouchers
            .CountAsync(x => x.VoucherId == voucher.Id && (x.TrangThai == "DA_AP_DUNG" || x.TrangThai == "GIU_CHO"));
        var userUsedCount = await db.LichSuDungVouchers
            .CountAsync(x => x.VoucherId == voucher.Id && x.NguoiDungId == order.NguoiDungId.Value && (x.TrangThai == "DA_AP_DUNG" || x.TrangThai == "GIU_CHO"));

        var activeSlot = order.ChiTietDatSans.FirstOrDefault(c => c.TrangThaiSlot is not ("DA_DOI" or "DA_HUY"));
        var eligible = Math.Max(0m, order.TongTienSan + order.TongTienDichVu);
        var err = CheckEligibilityRules(
            voucher,
            order.CoSoId,
            eligible,
            activeSlot?.GioBatDau,
            activeSlot?.GioKetThuc,
            now,
            occupiedCount,
            userUsedCount);
        if (err is not null)
            return false;

        var discount = Math.Min(lastReleased.SoTienGiamThucTe, eligible);
        order.TienGiamGia = discount;

        db.LichSuDungVouchers.Add(new LichSuDungVoucher
        {
            VoucherId = voucher.Id,
            DonDatSanId = order.Id,
            NguoiDungId = order.NguoiDungId.Value,
            SoTienGiamThucTe = discount,
            TrangThai = "GIU_CHO",
            GiuChoDen = now.AddMinutes(5),
            NgayApDung = null,
            NgayGiaiToa = null
        });

        voucher.SoLuongDaDung = Math.Clamp(occupiedCount + 1, 0, voucher.SoLuongTong);
        return true;
    }

    public async Task<int> ReleaseExpiredVoucherHoldsAsync(DateTime now)
    {
        var voucherIds = await db.LichSuDungVouchers.AsNoTracking()
            .Where(x => x.TrangThai == "GIU_CHO" &&
                (x.GiuChoDen <= now || x.DonDatSan.TrangThai == "HET_HAN" || x.DonDatSan.TrangThai == "DA_HUY"))
            .Select(x => x.VoucherId)
            .Distinct()
            .OrderBy(id => id)
            .ToListAsync();

        if (voucherIds.Count == 0)
            return 0;

        var totalReleased = 0;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        foreach (var voucherId in voucherIds)
        {
            await AcquireVoucherLockAsync(voucherId);
            var voucher = await db.Vouchers.SingleOrDefaultAsync(v => v.Id == voucherId);
            if (voucher is null)
                continue;

            totalReleased += await LazyCleanupExpiredHoldsInTxAsync(voucher, now);
        }
        await tx.CommitAsync();
        return totalReleased;
    }

    public async Task<List<VoucherCardVM>> GetAvailableForBookingAsync(
        long userId,
        long facilityId,
        decimal eligibleAmount,
        TimeOnly? slotStart,
        TimeOnly? slotEnd)
    {
        var now = await ServerNowAsync();

        var candidates = await db.Vouchers.AsNoTracking()
            .Include(v => v.CoSo)
            .Where(v => v.TrangThai
                && v.NgayBatDau <= now
                && v.NgayKetThuc >= now
                && (v.LoaiPhatHanh == "TOAN_SAN" || v.CoSoId == facilityId))
            .OrderByDescending(v => v.LoaiPhatHanh == "CO_SO")
            .ThenByDescending(v => v.GiaTriGiam)
            .ToListAsync();

        if (candidates.Count == 0)
            return [];

        var ids = candidates.Select(v => v.Id).ToList();

        var occupiedMap = await db.LichSuDungVouchers.AsNoTracking()
            .Where(x => ids.Contains(x.VoucherId) &&
                (x.TrangThai == "DA_AP_DUNG" ||
                 (x.TrangThai == "GIU_CHO" && x.GiuChoDen > now && x.DonDatSan.TrangThai != "HET_HAN" && x.DonDatSan.TrangThai != "DA_HUY")))
            .GroupBy(x => x.VoucherId)
            .Select(g => new { VoucherId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.VoucherId, x => x.Count);

        var userUsedMap = userId > 0
            ? await db.LichSuDungVouchers.AsNoTracking()
                .Where(x => ids.Contains(x.VoucherId) && x.NguoiDungId == userId &&
                    (x.TrangThai == "DA_AP_DUNG" ||
                     (x.TrangThai == "GIU_CHO" && x.GiuChoDen > now && x.DonDatSan.TrangThai != "HET_HAN" && x.DonDatSan.TrangThai != "DA_HUY")))
                .GroupBy(x => x.VoucherId)
                .Select(g => new { VoucherId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.VoucherId, x => x.Count)
            : new Dictionary<long, int>();

        var savedIds = userId > 0
            ? (await db.VoucherNguoiDungs.AsNoTracking()
                .Where(s => s.NguoiDungId == userId && ids.Contains(s.VoucherId))
                .Select(s => s.VoucherId)
                .ToListAsync()).ToHashSet()
            : new HashSet<long>();

        var result = new List<VoucherCardVM>();
        foreach (var v in candidates)
        {
            var occ = occupiedMap.GetValueOrDefault(v.Id, 0);
            var uUsed = userUsedMap.GetValueOrDefault(v.Id, 0);
            var remainingQuota = Math.Max(0, v.SoLuongTong - occ);
            var userRem = Math.Max(0, v.GioiHanMoiUser - uUsed);

            if (remainingQuota <= 0 || userRem <= 0)
                continue;

            var reason = CheckEligibilityRules(v, facilityId, eligibleAmount, slotStart, slotEnd, now, occ, uUsed);
            result.Add(new VoucherCardVM
            {
                VoucherId = v.Id,
                MaVoucher = v.MaVoucher,
                TieuDe = v.TieuDe,
                MoTa = v.MoTa,
                LoaiPhatHanh = v.LoaiPhatHanh,
                CoSoId = v.CoSoId,
                TenCoSo = v.CoSo?.TenCoSo,
                LoaiGiam = v.LoaiGiam,
                GiaTriGiam = v.GiaTriGiam,
                GiamToiDa = v.GiamToiDa,
                GiaTriDonToiThieu = v.GiaTriDonToiThieu,
                SoLuongTong = v.SoLuongTong,
                SoLuongConLai = remainingQuota,
                GioiHanMoiUser = v.GioiHanMoiUser,
                UserRemainingQuota = userRem,
                NgayBatDau = v.NgayBatDau,
                NgayKetThuc = v.NgayKetThuc,
                ChiApDungGioThapDiem = v.ChiApDungGioThapDiem,
                GioThapDiemTu = v.GioThapDiemTu,
                GioThapDiemDen = v.GioThapDiemDen,
                BenChiuGiam = v.BenChiuGiam,
                DaLuu = savedIds.Contains(v.Id),
                EstimatedDiscount = ComputeDiscount(v, eligibleAmount),
                EligibleForCurrentContext = reason is null,
                IneligibleReason = reason
            });
        }

        return result
            .OrderByDescending(x => x.DaLuu)
            .ThenByDescending(x => x.EligibleForCurrentContext)
            .ThenByDescending(x => x.EstimatedDiscount ?? 0m)
            .ToList();
    }

    public async Task CollectVoucherForUserAsync(long userId, long voucherId)
    {
        if (!await db.NguoiDungs.AsNoTracking().AnyAsync(u => u.Id == userId && u.TrangThai))
            throw new FacilityAccessException();

        var voucher = await db.Vouchers.AsNoTracking().SingleOrDefaultAsync(v => v.Id == voucherId && v.TrangThai)
            ?? throw new BusinessException("Voucher không tồn tại hoặc đã ngưng phát hành.");

        var now = await ServerNowAsync();
        if (voucher.NgayKetThuc < now)
            throw new BusinessException("Voucher đã hết hạn, không thể lưu.");

        if (await db.VoucherNguoiDungs.AnyAsync(x => x.NguoiDungId == userId && x.VoucherId == voucherId))
            return;

        db.VoucherNguoiDungs.Add(new VoucherNguoiDung
        {
            NguoiDungId = userId,
            VoucherId = voucherId,
            NgayThuThap = now
        });
        await db.SaveChangesAsync();
    }

    private async Task EnsureCanManageFacilityVouchersAsync(long actorUserId, long facilityId)
    {
        if (!await db.NguoiDungs.AsNoTracking().AnyAsync(u => u.Id == actorUserId && u.TrangThai))
            throw new FacilityAccessException();

        var allowed = await db.CoSos.AnyAsync(c => c.Id == facilityId && c.ChuSoHuuId == actorUserId && c.TrangThaiDuyet == "DA_DUYET")
            || await access.HasPermission(actorUserId, facilityId, "QUAN_LY_GIA")
            || await access.HasPermission(actorUserId, facilityId, "QUAN_LY_THANH_VIEN");

        if (!allowed)
            throw new FacilityAccessException();
    }

    private async Task EnsureIsAdminAsync(long actorUserId)
    {
        var isAdmin = await db.NguoiDungs.AsNoTracking()
            .AnyAsync(u => u.Id == actorUserId && u.TrangThai && u.NguoiDungVaiTros.Any(r => r.VaiTro.MaVaiTro == "ADMIN"));
        if (!isAdmin)
            throw new FacilityAccessException();
    }

    public async Task<List<VoucherAdminItemVM>> ListForFacilityAsync(long actorUserId, long facilityId)
    {
        await EnsureCanManageFacilityVouchersAsync(actorUserId, facilityId);
        var now = await ServerNowAsync();
        return await QueryAdminItemsAsync(now, q => q.Where(v => v.LoaiPhatHanh == "CO_SO" && v.CoSoId == facilityId));
    }

    public async Task<List<VoucherAdminItemVM>> ListForAdminAsync(string? scopeFilter = null, bool? activeFilter = null, string? keyword = null)
    {
        var now = await ServerNowAsync();
        return await QueryAdminItemsAsync(now, q =>
        {
            if (scopeFilter is "TOAN_SAN" or "CO_SO")
                q = q.Where(v => v.LoaiPhatHanh == scopeFilter);
            if (activeFilter.HasValue)
                q = q.Where(v => v.TrangThai == activeFilter.Value);
            if (!string.IsNullOrWhiteSpace(keyword))
            {
                var kw = keyword.Trim();
                q = q.Where(v => v.MaVoucher.Contains(kw) || v.TieuDe.Contains(kw) || (v.CoSo != null && v.CoSo.TenCoSo.Contains(kw)));
            }
            return q;
        });
    }

    private async Task<List<VoucherAdminItemVM>> QueryAdminItemsAsync(
        DateTime now,
        Func<IQueryable<Voucher>, IQueryable<Voucher>> filter)
    {
        var vouchers = await filter(db.Vouchers.AsNoTracking().Include(v => v.CoSo))
            .OrderByDescending(v => v.Id)
            .ToListAsync();

        if (vouchers.Count == 0)
            return [];

        var ids = vouchers.Select(v => v.Id).ToList();
        var stats = await db.LichSuDungVouchers.AsNoTracking()
            .Where(x => ids.Contains(x.VoucherId))
            .GroupBy(x => x.VoucherId)
            .Select(g => new
            {
                VoucherId = g.Key,
                HoldCount = g.Count(x => x.TrangThai == "GIU_CHO" && x.GiuChoDen > now && x.DonDatSan.TrangThai != "HET_HAN" && x.DonDatSan.TrangThai != "DA_HUY"),
                AppliedCount = g.Count(x => x.TrangThai == "DA_AP_DUNG"),
                ReleasedCount = g.Count(x => x.TrangThai == "DA_GIAI_TOA"),
                SubsidyTotal = g.Where(x => x.TrangThai == "DA_AP_DUNG").Sum(x => (decimal?)x.SoTienGiamThucTe) ?? 0m
            })
            .ToDictionaryAsync(x => x.VoucherId);

        return vouchers.Select(v =>
        {
            stats.TryGetValue(v.Id, out var st);
            return new VoucherAdminItemVM
            {
                Id = v.Id,
                MaVoucher = v.MaVoucher,
                TieuDe = v.TieuDe,
                MoTa = v.MoTa,
                CoSoId = v.CoSoId,
                TenCoSo = v.CoSo?.TenCoSo,
                LoaiPhatHanh = v.LoaiPhatHanh,
                LoaiGiam = v.LoaiGiam,
                GiaTriGiam = v.GiaTriGiam,
                GiamToiDa = v.GiamToiDa,
                GiaTriDonToiThieu = v.GiaTriDonToiThieu,
                SoLuongTong = v.SoLuongTong,
                SoLuongDaDung = v.SoLuongDaDung,
                ActiveHoldCount = st?.HoldCount ?? 0,
                AppliedCount = st?.AppliedCount ?? 0,
                ReleasedCount = st?.ReleasedCount ?? 0,
                GioiHanMoiUser = v.GioiHanMoiUser,
                NgayBatDau = v.NgayBatDau,
                NgayKetThuc = v.NgayKetThuc,
                ChiApDungGioThapDiem = v.ChiApDungGioThapDiem,
                GioThapDiemTu = v.GioThapDiemTu,
                GioThapDiemDen = v.GioThapDiemDen,
                TrangThai = v.TrangThai,
                BenChiuGiam = v.BenChiuGiam,
                TongTienTroGia = st?.SubsidyTotal ?? 0m,
                NgayTao = v.NgayTao
            };
        }).ToList();
    }

    public async Task<long> SaveVoucherAsync(long actorUserId, VoucherForm form, bool isAdminArea)
    {
        var code = NormalizeCode(form.MaVoucher);
        if (code.Length is < 3 or > 30 || !System.Text.RegularExpressions.Regex.IsMatch(code, @"^[A-Z0-9_-]+$"))
            throw new BusinessException("Mã voucher phải dài 3–30 ký tự, chỉ gồm chữ in hoa, số, '-' hoặc '_'.");

        var title = (form.TieuDe ?? "").Trim();
        if (title.Length is < 3 or > 150)
            throw new BusinessException("Tiêu đề voucher phải dài 3–150 ký tự.");

        var loaiGiam = (form.LoaiGiam ?? "").Trim().ToUpperInvariant();
        if (loaiGiam is not ("SO_TIEN" or "PHAN_TRAM"))
            throw new BusinessException("Loại giảm phải là SO_TIEN hoặc PHAN_TRAM.");

        if (form.GiaTriGiam <= 0 || decimal.Round(form.GiaTriGiam, 2) != form.GiaTriGiam)
            throw new BusinessException("Giá trị giảm phải lớn hơn 0.");

        if (loaiGiam == "PHAN_TRAM" && form.GiaTriGiam > 100)
            throw new BusinessException("Phần trăm giảm không được vượt quá 100%.");

        if (form.GiamToiDa is < 0)
            throw new BusinessException("Mức giảm tối đa không được âm.");
        if (loaiGiam == "SO_TIEN")
            form.GiamToiDa = null;

        if (form.GiaTriDonToiThieu < 0)
            throw new BusinessException("Giá trị đơn tối thiểu không được âm.");
        if (form.SoLuongTong <= 0)
            throw new BusinessException("Tổng số lượng phát hành phải > 0.");
        if (form.GioiHanMoiUser <= 0)
            throw new BusinessException("Giới hạn mỗi người dùng phải > 0.");
        if (form.NgayKetThuc < form.NgayBatDau)
            throw new BusinessException("Ngày kết thúc phải lớn hơn hoặc bằng ngày bắt đầu.");

        if (form.ChiApDungGioThapDiem && (form.GioThapDiemTu.HasValue != form.GioThapDiemDen.HasValue))
            throw new BusinessException("Vui lòng nhập đầy đủ cả Giờ bắt đầu và Giờ kết thúc khung thấp điểm (hoặc để trống cả hai để dùng mặc định 05:00–16:00).");

        if (form.GioThapDiemTu.HasValue && form.GioThapDiemDen.HasValue && !VietnamTime.ValidHours(form.GioThapDiemTu.Value, form.GioThapDiemDen.Value))
            throw new BusinessException("Khung giờ thấp điểm: Giờ bắt đầu phải nhỏ hơn Giờ kết thúc (24:00 ở giờ kết thúc nghĩa là hết ngày).");

        string loaiPhatHanh;
        long? coSoId;
        string benChiuGiam;

        if (isAdminArea)
        {
            await EnsureIsAdminAsync(actorUserId);
            if (string.Equals(form.LoaiPhatHanh, "CO_SO", StringComparison.OrdinalIgnoreCase))
            {
                if (form.FacilityId is not > 0)
                    throw new BusinessException("Voucher cơ sở phải chọn cơ sở áp dụng.");
                loaiPhatHanh = "CO_SO";
            }
            else
            {
                loaiPhatHanh = "TOAN_SAN";
            }
            coSoId = loaiPhatHanh == "CO_SO" ? form.FacilityId : null;
            benChiuGiam = string.Equals(form.BenChiuGiam, "CO_SO", StringComparison.OrdinalIgnoreCase) ? "CO_SO" : "SAN";
        }
        else
        {
            if (form.FacilityId is not > 0)
                throw new BusinessException("Thiếu mã cơ sở.");
            await EnsureCanManageFacilityVouchersAsync(actorUserId, form.FacilityId.Value);
            loaiPhatHanh = "CO_SO";
            coSoId = form.FacilityId.Value;
            benChiuGiam = "CO_SO";
        }

        if (await db.Vouchers.AnyAsync(v => v.MaVoucher == code && v.Id != form.Id))
            throw new BusinessException($"Mã voucher '{code}' đã được sử dụng.");

        var now = await ServerNowAsync();
        Voucher entity;
        if (form.Id > 0)
        {
            entity = await db.Vouchers.SingleOrDefaultAsync(v => v.Id == form.Id)
                ?? throw new BusinessException("Không tìm thấy voucher cần cập nhật.");
            if (!isAdminArea && (entity.LoaiPhatHanh != "CO_SO" || entity.CoSoId != coSoId))
                throw new FacilityAccessException();
            if (form.SoLuongTong < entity.SoLuongDaDung)
                throw new BusinessException($"Tổng số lượng không thể nhỏ hơn số lượt đang giữ/đã dùng ({entity.SoLuongDaDung}).");

            var hasUsage = entity.SoLuongDaDung > 0
                || await db.LichSuDungVouchers.AnyAsync(u => u.VoucherId == entity.Id && u.TrangThai == "DA_AP_DUNG");
            var roundedDiscount = decimal.Round(form.GiaTriGiam, 2);
            if (hasUsage && (entity.BenChiuGiam != benChiuGiam
                || entity.LoaiGiam != loaiGiam
                || entity.GiaTriGiam != roundedDiscount
                || entity.LoaiPhatHanh != loaiPhatHanh
                || entity.CoSoId != coSoId))
            {
                throw new BusinessException("Voucher đã phát sinh lượt sử dụng/đang giữ; không thể đổi bên chịu giảm, loại/giá trị giảm hoặc phạm vi cơ sở.");
            }
        }
        else
        {
            entity = new Voucher
            {
                NgayTao = now,
                NguoiTaoId = actorUserId,
                SoLuongDaDung = 0
            };
            db.Vouchers.Add(entity);
        }

        entity.MaVoucher = code;
        entity.TieuDe = title;
        entity.MoTa = string.IsNullOrWhiteSpace(form.MoTa) ? null : form.MoTa.Trim();
        entity.LoaiPhatHanh = loaiPhatHanh;
        entity.CoSoId = coSoId;
        entity.LoaiGiam = loaiGiam;
        entity.GiaTriGiam = decimal.Round(form.GiaTriGiam, 2);
        entity.GiamToiDa = form.GiamToiDa.HasValue ? decimal.Round(form.GiamToiDa.Value, 2) : null;
        entity.GiaTriDonToiThieu = decimal.Round(form.GiaTriDonToiThieu, 2);
        entity.SoLuongTong = form.SoLuongTong;
        entity.GioiHanMoiUser = form.GioiHanMoiUser;
        entity.NgayBatDau = form.NgayBatDau;
        entity.NgayKetThuc = form.NgayKetThuc;
        entity.ChiApDungGioThapDiem = form.ChiApDungGioThapDiem;
        entity.GioThapDiemTu = form.ChiApDungGioThapDiem ? form.GioThapDiemTu : null;
        entity.GioThapDiemDen = form.ChiApDungGioThapDiem ? form.GioThapDiemDen : null;
        entity.TrangThai = form.TrangThai;
        entity.BenChiuGiam = benChiuGiam;

        await db.SaveChangesAsync();
        return entity.Id;
    }

    public async Task ToggleActiveAsync(long actorUserId, long voucherId, bool active, bool isAdminArea)
    {
        var entity = await db.Vouchers.SingleOrDefaultAsync(v => v.Id == voucherId)
            ?? throw new BusinessException("Không tìm thấy voucher.");

        if (isAdminArea)
        {
            await EnsureIsAdminAsync(actorUserId);
        }
        else
        {
            if (entity.LoaiPhatHanh != "CO_SO" || !entity.CoSoId.HasValue)
                throw new FacilityAccessException();
            await EnsureCanManageFacilityVouchersAsync(actorUserId, entity.CoSoId.Value);
        }

        entity.TrangThai = active;
        await db.SaveChangesAsync();
    }

    public async Task<List<VoucherUsageRowVM>> GetUsageHistoryAsync(long actorUserId, long voucherId, bool isAdminArea)
    {
        var entity = await db.Vouchers.AsNoTracking().SingleOrDefaultAsync(v => v.Id == voucherId)
            ?? throw new BusinessException("Không tìm thấy voucher.");

        if (isAdminArea)
        {
            await EnsureIsAdminAsync(actorUserId);
        }
        else
        {
            if (entity.LoaiPhatHanh != "CO_SO" || !entity.CoSoId.HasValue)
                throw new FacilityAccessException();
            await EnsureCanManageFacilityVouchersAsync(actorUserId, entity.CoSoId.Value);
        }

        return await db.LichSuDungVouchers.AsNoTracking()
            .Include(x => x.DonDatSan)
            .Where(x => x.VoucherId == voucherId)
            .OrderByDescending(x => x.Id)
            .Take(100)
            .Select(x => new VoucherUsageRowVM
            {
                Id = x.Id,
                DonDatSanId = x.DonDatSanId,
                MaDatSan = x.DonDatSan.MaDatSan,
                TenKhachHang = x.DonDatSan.TenKhachHang,
                SdtKhachHang = x.DonDatSan.SdtKhachHang,
                SoTienGiamThucTe = x.SoTienGiamThucTe,
                TrangThai = x.TrangThai,
                NgayApDung = x.NgayApDung,
                GiuChoDen = x.GiuChoDen,
                NgayGiaiToa = x.NgayGiaiToa
            })
            .ToListAsync();
    }
}

