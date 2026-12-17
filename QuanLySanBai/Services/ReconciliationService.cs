using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Services;

public class ReconciliationService(
    QuanLySanBaiContext db,
    AccessService access,
    WalletService walletService)
{
    private static readonly string[] OccupiedSlotStatuses = ["DA_XAC_NHAN", "DA_CHECK_IN", "HOAN_THANH", "VANG_MAT"];
    private static readonly string[] AppPaymentMethods = ["VI", "CONG_THANH_TOAN"];
    private static readonly string[] CounterPaymentMethods = ["TIEN_MAT", "CHUYEN_KHOAN_TAI_QUAY"];
    private static readonly string[] ActiveOrderStatuses = ["DA_XAC_NHAN", "DANG_SU_DUNG", "HOAN_THANH"];

    private async Task<DateTime> ServerNowAsync() =>
        await db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync();

    private async Task AcquireReconciliationLockAsync() =>
        await db.Database.ExecuteSqlRawAsync(
            "DECLARE @r int; EXEC @r = sys.sp_getapplock @Resource = N'QLSB:DOI_SOAT', @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000; IF @r < 0 THROW 51390, N'Hệ thống đang xử lý đối soát, vui lòng thử lại.', 1;");

    public Task<bool> IsAdminAsync(long userId) =>
        db.NguoiDungs.AsNoTracking().AnyAsync(u =>
            u.Id == userId
            && u.TrangThai
            && u.NguoiDungVaiTros.Any(r => r.VaiTro.MaVaiTro == "ADMIN"));

    private async Task<List<FacilityOptionVM>> LoadAccessibleFacilitiesAsync(long actorUserId, bool isAdmin)
    {
        if (isAdmin)
        {
            return await db.CoSos.AsNoTracking()
                .Where(c => c.TrangThaiDuyet == "DA_DUYET")
                .OrderBy(c => c.TenCoSo)
                .Select(c => new FacilityOptionVM { Id = c.Id, TenCoSo = c.TenCoSo })
                .ToListAsync();
        }

        return await db.CoSos.AsNoTracking()
            .Where(c => c.TrangThaiDuyet == "DA_DUYET"
                && (c.ChuSoHuuId == actorUserId
                    || c.ThanhVienCoSos.Any(m => m.NguoiDungId == actorUserId
                        && m.TrangThaiHoatDong
                        && m.PhanQuyenThanhViens.Any(p => p.QuyenHan.MaQuyen == "XEM_DOI_SOAT"))))
            .OrderBy(c => c.TenCoSo)
            .Select(c => new FacilityOptionVM { Id = c.Id, TenCoSo = c.TenCoSo })
            .ToListAsync();
    }

    private async Task<bool> AuthorizeReadAsync(long actorUserId, long? facilityId)
    {
        var isAdmin = await IsAdminAsync(actorUserId);
        if (isAdmin) return true;

        if (!facilityId.HasValue || !await access.HasPermission(actorUserId, facilityId.Value, "XEM_DOI_SOAT"))
            throw new FacilityAccessException();

        return false;
    }

    private async Task EnsureAdminAsync(long actorUserId)
    {
        if (!await IsAdminAsync(actorUserId))
            throw new FacilityAccessException();
    }

    private static (DateOnly From, DateOnly To) NormalizeRange(DateOnly? fromDate, DateOnly? toDate)
    {
        var today = VietnamTime.Today;
        var from = fromDate ?? new DateOnly(today.Year, today.Month, 1);
        var to = toDate ?? today;
        if (from > to)
            throw new BusinessException("Từ ngày phải nhỏ hơn hoặc bằng đến ngày.");
        if (to.DayNumber - from.DayNumber > 365)
            throw new BusinessException("Khoảng thời gian báo cáo tối đa 366 ngày.");
        return (from, to);
    }

    private static DateOnly ResolveOrderEffectiveDate(DonDatSan d)
    {
        if (d.TrangThai == "DA_HUY")
        {
            var latestCancel = d.ChiTietDatSans
                .Where(c => c.LichSuHuySan is not null)
                .Select(c => (DateTime?)c.LichSuHuySan!.NgayHuy)
                .Max();
            return DateOnly.FromDateTime(latestCancel ?? d.NgayCapNhat);
        }

        var slotDate = d.ChiTietDatSans
            .Where(c => c.TrangThaiSlot != "DA_DOI" && c.TrangThaiSlot != "DA_HUY")
            .OrderByDescending(c => c.NgaySuDung)
            .Select(c => (DateOnly?)c.NgaySuDung)
            .FirstOrDefault();

        return slotDate ?? DateOnly.FromDateTime(d.NgayTao);
    }

    public async Task<DashboardReportVM> GetDashboardAsync(
        long actorUserId,
        long? facilityId,
        DateOnly? fromDate,
        DateOnly? toDate)
    {
        var isAdmin = await AuthorizeReadAsync(actorUserId, facilityId);
        var (from, to) = NormalizeRange(fromDate, toDate);
        var facilities = await LoadAccessibleFacilitiesAsync(actorUserId, isAdmin);

        if (facilityId.HasValue && !facilities.Any(f => f.Id == facilityId.Value))
        {
            var exists = await db.CoSos.AsNoTracking().AnyAsync(c => c.Id == facilityId.Value);
            if (!exists)
                throw new BusinessException("Không tìm thấy cơ sở.");
        }

        var targetFacilityIds = facilityId.HasValue
            ? [facilityId.Value]
            : facilities.Select(f => f.Id).ToList();

        var scopeTitle = facilityId.HasValue
            ? facilities.FirstOrDefault(f => f.Id == facilityId.Value)?.TenCoSo ?? $"Cơ sở #{facilityId.Value}"
            : "Tất cả cơ sở đã duyệt";

        var vm = new DashboardReportVM
        {
            FacilityId = facilityId,
            ScopeTitle = scopeTitle,
            FromDate = from,
            ToDate = to,
            IsAdmin = isAdmin,
            Facilities = facilities
        };

        if (targetFacilityIds.Count == 0)
            return vm;

        var fromStart = from.ToDateTime(TimeOnly.MinValue);
        var toEndExclusive = to.AddDays(1).ToDateTime(TimeOnly.MinValue);

        // 1. Giá trị đơn phát sinh
        var candidateOrders = await db.DonDatSans.AsNoTracking()
            .Include(d => d.ChiTietDatSans).ThenInclude(c => c.LichSuHuySan)
            .Where(d => targetFacilityIds.Contains(d.CoSoId)
                && (ActiveOrderStatuses.Contains(d.TrangThai) || d.TrangThai == "DA_HUY")
                && (d.ChiTietDatSans.Any(c => c.NgaySuDung >= from && c.NgaySuDung <= to)
                    || (d.NgayTao >= fromStart && d.NgayTao < toEndExclusive)
                    || (d.TrangThai == "DA_HUY" && d.NgayCapNhat >= fromStart.AddDays(-7))))
            .ToListAsync();

        var activeIdsInPeriod = new List<long>();
        foreach (var d in candidateOrders)
        {
            var eff = ResolveOrderEffectiveDate(d);
            if (eff < from || eff > to)
                continue;

            if (ActiveOrderStatuses.Contains(d.TrangThai))
            {
                vm.ActiveOrderCount++;
                activeIdsInPeriod.Add(d.Id);
            }
            else if (d.TrangThai == "DA_HUY")
            {
                if (d.TongPhiPhat > 0m)
                {
                    vm.CancelledWithFeeOrderCount++;
                }
                else
                {
                    vm.CancelledFreeOrderCount++;
                    continue;
                }
            }

            vm.TongTienSan += d.TongTienSan;
            vm.TongTienDichVu += d.TongTienDichVu;
            vm.TongPhiPhat += d.TongPhiPhat;
            vm.TongGiamGiaVoucher += d.TienGiamGia;
            vm.TongGiaTriDon += d.TongTienPhaiTra ?? Math.Max(0m, d.TongTienSan + d.TongTienDichVu + d.TongPhiPhat - d.TienGiamGia);
        }

        if (activeIdsInPeriod.Count > 0)
        {
            vm.TongCongNoConPhaiThu = await db.VCongNoDons.AsNoTracking()
                .Where(v => activeIdsInPeriod.Contains(v.DonDatSanId) && (v.SoTienConPhaiThu ?? 0m) > 0m)
                .SumAsync(v => v.SoTienConPhaiThu ?? 0m);
        }

        // 2. Tiền thực thu (Thanh_Toan_Don THANH_CONG phát sinh trong kỳ)
        var payments = await db.ThanhToanDons.AsNoTracking()
            .Where(p => targetFacilityIds.Contains(p.DonDatSan.CoSoId)
                && p.TrangThai == "THANH_CONG"
                && (p.NgayThanhToan ?? p.NgayTao) >= fromStart
                && (p.NgayThanhToan ?? p.NgayTao) < toEndExclusive)
            .Select(p => new { p.PhuongThuc, p.SoTien })
            .ToListAsync();

        vm.PaymentTxCount = payments.Count;
        vm.TienThuQuaApp = payments.Where(p => AppPaymentMethods.Contains(p.PhuongThuc)).Sum(p => p.SoTien);
        vm.TienThuTaiQuay = payments.Where(p => CounterPaymentMethods.Contains(p.PhuongThuc)).Sum(p => p.SoTien);
        vm.TongTienThucThu = vm.TienThuQuaApp + vm.TienThuTaiQuay;

        // 3. Hoàn tiền (Hoan_Tien THANH_CONG phát sinh trong kỳ) & Thực thu ròng
        var refunds = await db.HoanTiens.AsNoTracking()
            .Where(h => targetFacilityIds.Contains(h.ThanhToanDon.DonDatSan.CoSoId)
                && h.TrangThai == "THANH_CONG"
                && (h.NgayHoanTien ?? h.NgayTao) >= fromStart
                && (h.NgayHoanTien ?? h.NgayTao) < toEndExclusive)
            .Select(h => new { h.PhuongThuc, h.SoTien })
            .ToListAsync();

        vm.RefundTxCount = refunds.Count;
        vm.TienHoanQuaAppVi = refunds.Where(h => AppPaymentMethods.Contains(h.PhuongThuc)).Sum(h => h.SoTien);
        vm.TienHoanTaiQuay = refunds.Where(h => CounterPaymentMethods.Contains(h.PhuongThuc)).Sum(h => h.SoTien);
        vm.TongTienHoan = vm.TienHoanQuaAppVi + vm.TienHoanTaiQuay;
        vm.ThucThuRong = vm.TongTienThucThu - vm.TongTienHoan;

        vm.TienHoanChoXuLy = await db.HoanTiens.AsNoTracking()
            .Where(h => targetFacilityIds.Contains(h.ThanhToanDon.DonDatSan.CoSoId)
                && (h.TrangThai == "KHOI_TAO" || h.TrangThai == "DANG_XU_LY")
                && h.NgayTao >= fromStart
                && h.NgayTao < toEndExclusive)
            .SumAsync(h => (decimal?)h.SoTien) ?? 0m;

        // 4. Công suất sân & đồng bộ Bao_Cao_Hieu_Suat_San
        var courts = await db.Sans.AsNoTracking()
            .Include(s => s.CoSo)
            .Include(s => s.LoaiSan)
            .Where(s => targetFacilityIds.Contains(s.CoSoId))
            .OrderBy(s => s.CoSo.TenCoSo)
            .ThenBy(s => s.TenSan)
            .ToListAsync();

        if (courts.Count == 0)
            return vm;

        var courtIds = courts.Select(c => c.Id).ToList();
        var defaultSlots = await db.KhungGioMacDinhs.AsNoTracking()
            .Where(k => targetFacilityIds.Contains(k.CoSoId))
            .ToListAsync();
        var operatingHours = await db.LichHoatDongCoSos.AsNoTracking()
            .Where(h => targetFacilityIds.Contains(h.CoSoId))
            .ToListAsync();
        var locks = await db.LichKhoaSans.AsNoTracking()
            .Where(l => courtIds.Contains(l.SanId)
                && l.TrangThai == "DANG_AP_DUNG"
                && l.BatDauLuc < toEndExclusive
                && l.KetThucLuc > fromStart)
            .ToListAsync();
        var slotRows = await db.ChiTietDatSans.AsNoTracking()
            .Where(c => courtIds.Contains(c.SanId)
                && c.NgaySuDung >= from
                && c.NgaySuDung <= to)
            .Select(c => new { c.SanId, c.NgaySuDung, c.KhungGioId, c.TrangThaiSlot, c.GiaThue })
            .ToListAsync();

        var slotsByFacility = defaultSlots.GroupBy(k => k.CoSoId).ToDictionary(g => g.Key, g => g.ToList());
        var hoursByFacDay = operatingHours.ToDictionary(h => (h.CoSoId, h.ThuTrongTuan));
        var locksByCourt = locks.GroupBy(l => l.SanId).ToDictionary(g => g.Key, g => g.ToList());
        var bookingsByCourtDay = slotRows.GroupBy(c => (c.SanId, c.NgaySuDung)).ToDictionary(g => g.Key, g => g.ToList());

        var upserts = new List<(long SanId, DateOnly NgayBaoCao, int TongSlot, int DaDat, int Huy, decimal DoanhThu)>();

        foreach (var court in courts)
        {
            var fac = court.CoSo;
            var facSlots = slotsByFacility.GetValueOrDefault(fac.Id, []);
            var courtLocks = locksByCourt.GetValueOrDefault(court.Id, []);

            int courtTotalSlots = 0, courtBooked = 0, courtCancelled = 0;
            decimal courtRev = 0m;

            for (var day = from; day <= to; day = day.AddDays(1))
            {
                var daySlots = bookingsByCourtDay.GetValueOrDefault((court.Id, day), []);
                var occupied = daySlots.Where(s => OccupiedSlotStatuses.Contains(s.TrangThaiSlot)).ToList();
                var bookedCount = occupied.Count;
                var cancelCount = daySlots.Count(s => s.TrangThaiSlot == "DA_HUY");
                var dayRev = occupied.Sum(s => s.GiaThue);

                int openSellable = 0;
                if (fac.DangHoatDong && court.DangHoatDong)
                {
                    var weekday = VietnamTime.Weekday(day);
                    var hasHour = hoursByFacDay.TryGetValue((fac.Id, weekday), out var h);
                    if (!hasHour || !h!.NghiCaNgay)
                    {
                        var openT = hasHour ? h!.GioMoCua : fac.GioMoCua;
                        var closeT = hasHour ? h!.GioDongCua : fac.GioDongCua;
                        var openDt = VietnamTime.Start(day, openT);
                        var closeDt = VietnamTime.End(day, closeT);
                        var occupiedSlotIds = occupied.Select(o => o.KhungGioId).ToHashSet();

                        foreach (var k in facSlots)
                        {
                            var sStart = VietnamTime.Start(day, k.GioBatDau);
                            var sEnd = VietnamTime.End(day, k.GioKetThuc);
                            if (sStart < openDt || sEnd > closeDt)
                                continue;

                            var isLocked = courtLocks.Any(l => sStart < l.KetThucLuc && l.BatDauLuc < sEnd);
                            if (isLocked && !occupiedSlotIds.Contains(k.Id))
                                continue;

                            openSellable++;
                        }
                    }
                }

                var dayTotal = Math.Max(openSellable, bookedCount);
                courtTotalSlots += dayTotal;
                courtBooked += bookedCount;
                courtCancelled += cancelCount;
                courtRev += dayRev;

                if (to.DayNumber - from.DayNumber <= 92)
                    upserts.Add((court.Id, day, dayTotal, bookedCount, cancelCount, dayRev));
            }

            var courtEmpty = Math.Max(0, courtTotalSlots - courtBooked);
            var courtRate = courtTotalSlots == 0
                ? 0m
                : decimal.Round(courtBooked * 100.0m / courtTotalSlots, 2, MidpointRounding.AwayFromZero);

            vm.CourtRows.Add(new CourtOccupancyRowVM
            {
                SanId = court.Id,
                TenCoSo = fac.TenCoSo,
                TenSan = court.TenSan,
                TenLoaiSan = court.LoaiSan.TenLoai,
                TongSlotKhaDung = courtTotalSlots,
                SoSlotDaDat = courtBooked,
                SoSlotTrong = courtEmpty,
                SoSlotHuy = courtCancelled,
                TyLeLapDay = courtRate,
                DoanhThuSan = courtRev
            });

            vm.TongSlotKhaDung += courtTotalSlots;
            vm.TongSlotDaDat += courtBooked;
            vm.TongSlotTrong += courtEmpty;
            vm.TongSlotHuy += courtCancelled;
            vm.TongDoanhThuKhungGio += courtRev;
        }

        vm.TyLeLapDayPhanTram = vm.TongSlotKhaDung == 0
            ? 0m
            : decimal.Round(vm.TongSlotDaDat * 100.0m / vm.TongSlotKhaDung, 2, MidpointRounding.AwayFromZero);

        if (upserts.Count > 0)
            await UpsertCourtPerformanceAsync(courtIds, from, to, upserts);

        return vm;
    }

    private async Task UpsertCourtPerformanceAsync(
        List<long> courtIds,
        DateOnly from,
        DateOnly to,
        List<(long SanId, DateOnly NgayBaoCao, int TongSlot, int DaDat, int Huy, decimal DoanhThu)> rows)
    {
        try
        {
            var existing = await db.BaoCaoHieuSuatSans
                .Where(b => courtIds.Contains(b.SanId) && b.NgayBaoCao >= from && b.NgayBaoCao <= to)
                .ToDictionaryAsync(b => (b.SanId, b.NgayBaoCao));

            foreach (var r in rows)
            {
                if (existing.TryGetValue((r.SanId, r.NgayBaoCao), out var entity))
                {
                    entity.TongSoSlotTrongNgay = r.TongSlot;
                    entity.SoSlotDaDat = r.DaDat;
                    entity.SoSlotHuy = r.Huy;
                    entity.DoanhThuNgay = r.DoanhThu;
                }
                else
                {
                    // SoSlotTrong & TyLeLapDay are PERSISTED COMPUTED columns in SQL Server — never assign them.
                    db.BaoCaoHieuSuatSans.Add(new BaoCaoHieuSuatSan
                    {
                        SanId = r.SanId,
                        NgayBaoCao = r.NgayBaoCao,
                        TongSoSlotTrongNgay = r.TongSlot,
                        SoSlotDaDat = r.DaDat,
                        SoSlotHuy = r.Huy,
                        DoanhThuNgay = r.DoanhThu
                    });
                }
            }

            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Ignore transient concurrent upsert collision during dashboard reads.
            db.ChangeTracker.Clear();
        }
    }

    public async Task<ReconciliationIndexVM> GetReconciliationIndexAsync(long actorUserId, long? facilityId)
    {
        var isAdmin = await AuthorizeReadAsync(actorUserId, facilityId);
        var facilities = await LoadAccessibleFacilitiesAsync(actorUserId, isAdmin);
        var targetIds = facilityId.HasValue
            ? [facilityId.Value]
            : facilities.Select(f => f.Id).ToList();

        var configs = targetIds.Count == 0
            ? new List<CauHinhHoaHong>()
            : await db.CauHinhHoaHongs.AsNoTracking()
                .Include(c => c.CoSo)
                .Where(c => targetIds.Contains(c.CoSoId))
                .OrderByDescending(c => c.TrangThai)
                .ThenByDescending(c => c.NgayApDung)
                .ThenByDescending(c => c.Id)
                .ToListAsync();

        var periodsRaw = targetIds.Count == 0
            ? new List<KyDoiSoat>()
            : await db.KyDoiSoats.AsNoTracking()
                .Include(k => k.CoSo)
                .Include(k => k.NhanVienDoiSoat)
                .Include(k => k.ChiTietDoiSoatDons)
                .Include(k => k.DieuChinhDoiSoats)
                .Where(k => targetIds.Contains(k.CoSoId))
                .OrderByDescending(k => k.NgayKetThuc)
                .ThenByDescending(k => k.Id)
                .ToListAsync();

        var periods = periodsRaw.Select(p => new PeriodSummaryRowVM
        {
            Id = p.Id,
            MaKyDoiSoat = p.MaKyDoiSoat,
            CoSoId = p.CoSoId,
            TenCoSo = p.CoSo.TenCoSo,
            NgayBatDau = p.NgayBatDau,
            NgayKetThuc = p.NgayKetThuc,
            TongDoanhThuApp = p.TongDoanhThuApp,
            TongDoanhThuTaiQuay = p.TongDoanhThuTaiQuay,
            TongTienHoanApp = p.TongTienHoanApp,
            TongVoucherSanTroGia = p.TongVoucherSanTroGia,
            TongPhiHoaHong = p.TongPhiHoaHong,
            SoTienThucChuyen = p.SoTienThucChuyen,
            TrangThai = p.TrangThai,
            SoLuongDon = p.ChiTietDoiSoatDons.Count,
            TongDieuChinh = p.DieuChinhDoiSoats.Sum(a => a.SoTienDieuChinh),
            NgayChot = p.NgayChot,
            NgayThanhToan = p.NgayThanhToan,
            NguoiChot = p.NhanVienDoiSoat?.HoVaTen,
            MaChuyenKhoan = p.MaChuyenKhoan
        }).ToList();

        return new ReconciliationIndexVM
        {
            FacilityId = facilityId,
            IsAdmin = isAdmin,
            Facilities = facilities,
            CommissionConfigs = configs,
            Periods = periods
        };
    }

    public async Task<long> SaveCommissionConfigAsync(long adminId, CommissionConfigForm form)
    {
        await EnsureAdminAsync(adminId);

        var rate = decimal.Round(form.TiLeHoaHong, 2, MidpointRounding.AwayFromZero);
        var fixedFee = decimal.Round(form.PhiCoDinhMoiDon, 2, MidpointRounding.AwayFromZero);
        if (rate < 0m || rate > 100m)
            throw new BusinessException("Tỷ lệ hoa hồng phải nằm trong khoảng 0% đến 100%.");
        if (fixedFee < 0m)
            throw new BusinessException("Phí cố định mỗi đơn không được âm.");
        if (form.NgayHetHieuLuc.HasValue && form.NgayApDung > form.NgayHetHieuLuc.Value)
            throw new BusinessException("Ngày áp dụng phải nhỏ hơn hoặc bằng ngày hết hiệu lực.");

        if (!await db.CoSos.AsNoTracking().AnyAsync(c => c.Id == form.CoSoId && c.TrangThaiDuyet == "DA_DUYET"))
            throw new BusinessException("Cơ sở không tồn tại hoặc chưa được duyệt.");

        if (db.ChangeTracker.HasChanges())
            db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        await AcquireReconciliationLockAsync();

        if (form.TrangThai)
        {
            var newEnd = form.NgayHetHieuLuc ?? DateOnly.MaxValue;
            var overlap = await db.CauHinhHoaHongs.AsNoTracking()
                .AnyAsync(c => c.Id != form.Id
                    && c.CoSoId == form.CoSoId
                    && c.TrangThai
                    && c.NgayApDung <= newEnd
                    && (c.NgayHetHieuLuc == null || form.NgayApDung <= c.NgayHetHieuLuc.Value));
            if (overlap)
                throw new BusinessException("Khoảng ngày hiệu lực bị chồng lấn với một cấu hình hoa hồng đang áp dụng khác của cơ sở.");
        }

        CauHinhHoaHong entity;
        if (form.Id > 0)
        {
            entity = await db.CauHinhHoaHongs.SingleOrDefaultAsync(c => c.Id == form.Id)
                ?? throw new BusinessException("Không tìm thấy cấu hình hoa hồng.");

            var alreadyUsed = await db.ChiTietDoiSoatDons.AnyAsync(l => l.CauHinhHoaHongId == entity.Id);
            if (alreadyUsed)
            {
                if (entity.CoSoId != form.CoSoId
                    || entity.TiLeHoaHong != rate
                    || entity.PhiCoDinhMoiDon != fixedFee
                    || entity.NgayApDung != form.NgayApDung)
                {
                    throw new BusinessException("Cấu hình hoa hồng này đã dùng trong kỳ đối soát; không thể sửa tỷ lệ, phí hoặc ngày bắt đầu (chỉ được đóng ngày hết hiệu lực hoặc tắt).");
                }
                entity.NgayHetHieuLuc = form.NgayHetHieuLuc;
                entity.TrangThai = form.TrangThai;
            }
            else
            {
                entity.CoSoId = form.CoSoId;
                entity.TiLeHoaHong = rate;
                entity.PhiCoDinhMoiDon = fixedFee;
                entity.NgayApDung = form.NgayApDung;
                entity.NgayHetHieuLuc = form.NgayHetHieuLuc;
                entity.TrangThai = form.TrangThai;
            }
        }
        else
        {
            entity = new CauHinhHoaHong
            {
                CoSoId = form.CoSoId,
                TiLeHoaHong = rate,
                PhiCoDinhMoiDon = fixedFee,
                NgayApDung = form.NgayApDung,
                NgayHetHieuLuc = form.NgayHetHieuLuc,
                TrangThai = form.TrangThai
            };
            db.CauHinhHoaHongs.Add(entity);
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return entity.Id;
    }

    public async Task<long> CreatePeriodAsync(long adminId, CreatePeriodForm form)
    {
        await EnsureAdminAsync(adminId);

        if (form.NgayBatDau > form.NgayKetThuc)
            throw new BusinessException("Ngày bắt đầu kỳ đối soát phải nhỏ hơn hoặc bằng ngày kết thúc.");
        var coSo = await db.CoSos.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == form.CoSoId && c.TrangThaiDuyet == "DA_DUYET")
            ?? throw new BusinessException("Cơ sở không tồn tại hoặc chưa được duyệt.");
        if (coSo.ChuSoHuuId == adminId)
            throw new BusinessException("Không thể tự tạo kỳ đối soát cho cơ sở do chính bạn sở hữu.");

        if (db.ChangeTracker.HasChanges())
            db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        await AcquireReconciliationLockAsync();

        var overlap = await db.KyDoiSoats.AsNoTracking()
            .AnyAsync(k => k.CoSoId == form.CoSoId
                && k.NgayBatDau <= form.NgayKetThuc
                && form.NgayBatDau <= k.NgayKetThuc);
        if (overlap)
            throw new BusinessException("Khoảng ngày của kỳ đối soát giao với một kỳ đối soát đã tồn tại của cơ sở này.");

        var baseCode = $"DS-{form.CoSoId}-{form.NgayBatDau:yyyyMMdd}-{form.NgayKetThuc:yyyyMMdd}";
        var code = baseCode;
        if (await db.KyDoiSoats.AnyAsync(k => k.MaKyDoiSoat == code))
            code = $"{baseCode}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";

        var period = new KyDoiSoat
        {
            MaKyDoiSoat = code,
            CoSoId = form.CoSoId,
            NgayBatDau = form.NgayBatDau,
            NgayKetThuc = form.NgayKetThuc,
            TrangThai = "DANG_LAP",
            SoTienThucChuyen = 0m
        };
        db.KyDoiSoats.Add(period);
        await db.SaveChangesAsync();

        await PopulatePeriodLinesInTxAsync(period);
        await tx.CommitAsync();
        return period.Id;
    }

    public async Task RefreshPeriodAsync(long adminId, long periodId)
    {
        await EnsureAdminAsync(adminId);
        if (db.ChangeTracker.HasChanges())
            db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        await AcquireReconciliationLockAsync();

        var period = await db.KyDoiSoats
            .Include(k => k.CoSo)
            .SingleOrDefaultAsync(k => k.Id == periodId)
            ?? throw new BusinessException("Không tìm thấy kỳ đối soát.");
        if (period.CoSo.ChuSoHuuId == adminId)
            throw new BusinessException("Không thể tự tính lại kỳ đối soát cho cơ sở do chính bạn sở hữu.");
        if (period.TrangThai != "DANG_LAP")
            throw new BusinessException("Kỳ đối soát đã chốt hoặc đã thanh toán, số liệu đã đóng băng và không thể tính lại.");

        await PopulatePeriodLinesInTxAsync(period);
        await tx.CommitAsync();
    }

    public async Task ClosePeriodAsync(long adminId, long periodId)
    {
        await EnsureAdminAsync(adminId);
        if (db.ChangeTracker.HasChanges())
            db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        await AcquireReconciliationLockAsync();

        var period = await db.KyDoiSoats
            .Include(k => k.CoSo)
            .SingleOrDefaultAsync(k => k.Id == periodId)
            ?? throw new BusinessException("Không tìm thấy kỳ đối soát.");
        if (period.CoSo.ChuSoHuuId == adminId)
            throw new BusinessException("Không thể tự chốt kỳ đối soát cho cơ sở do chính bạn sở hữu.");
        if (period.TrangThai != "DANG_LAP")
            throw new BusinessException("Chỉ kỳ đối soát đang lập mới có thể chốt.");

        await PopulatePeriodLinesInTxAsync(period);
        var now = await ServerNowAsync();
        period.TrangThai = "DA_CHOT";
        period.NgayChot = now;
        period.NhanVienDoiSoatId = adminId;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task MarkPeriodPaidAsync(long adminId, MarkPeriodPaidForm form)
    {
        await EnsureAdminAsync(adminId);
        if (db.ChangeTracker.HasChanges())
            db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        await AcquireReconciliationLockAsync();

        var period = await db.KyDoiSoats
            .Include(k => k.CoSo)
            .SingleOrDefaultAsync(k => k.Id == form.PeriodId)
            ?? throw new BusinessException("Không tìm thấy kỳ đối soát.");
        if (period.CoSo.ChuSoHuuId == adminId)
            throw new BusinessException("Không thể tự xác nhận chi trả kỳ đối soát cho cơ sở do chính bạn sở hữu.");

        if (period.TrangThai != "DA_CHOT")
            throw new BusinessException("Chỉ kỳ đối soát đã chốt mới có thể ghi nhận thanh toán.");

        var now = await ServerNowAsync();
        var method = (form.PayoutMethod ?? "BANK").Trim().ToUpperInvariant();
        if (method == "WALLET")
        {
            if (period.SoTienThucChuyen <= 0m)
                throw new BusinessException("Số tiền thực chuyển không dương (<= 0 đ); hãy dùng phương thức ghi nhận chuyển khoản / đối chiếu công nợ.");

            var ownerWallet = await walletService.LockOrCreateWalletAsync(period.CoSo.ChuSoHuuId, now);
            var ledger = WalletService.CreateLedgerEntry(
                ownerWallet,
                "NAP",
                period.SoTienThucChuyen,
                $"RECON_PAY:{period.Id}",
                $"Quyết toán kỳ đối soát {period.MaKyDoiSoat}",
                now);
            db.GiaoDichVis.Add(ledger);
            await db.SaveChangesAsync();
            period.MaChuyenKhoan = $"VI:{ledger.MaGiaoDich}";
        }
        else
        {
            if (string.IsNullOrWhiteSpace(form.MaChuyenKhoan))
                throw new BusinessException("Vui lòng nhập mã chuyển khoản / chứng từ chi trả.");
            var code = form.MaChuyenKhoan.Trim();
            if (code.Length > 100)
                throw new BusinessException("Mã chuyển khoản tối đa 100 ký tự.");
            period.MaChuyenKhoan = code;
        }

        period.TrangThai = "DA_THANH_TOAN";
        period.NgayThanhToan = now;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task DeleteDraftPeriodAsync(long adminId, long periodId)
    {
        await EnsureAdminAsync(adminId);
        if (db.ChangeTracker.HasChanges())
            db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        await AcquireReconciliationLockAsync();

        var period = await db.KyDoiSoats
            .Include(k => k.ChiTietDoiSoatDons)
            .Include(k => k.DieuChinhDoiSoats)
            .SingleOrDefaultAsync(k => k.Id == periodId)
            ?? throw new BusinessException("Không tìm thấy kỳ đối soát.");

        if (period.TrangThai != "DANG_LAP")
            throw new BusinessException("Không được xóa kỳ đối soát đã chốt hoặc đã thanh toán.");

        db.DieuChinhDoiSoats.RemoveRange(period.DieuChinhDoiSoats);
        db.ChiTietDoiSoatDons.RemoveRange(period.ChiTietDoiSoatDons);
        db.KyDoiSoats.Remove(period);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    private async Task PopulatePeriodLinesInTxAsync(KyDoiSoat period)
    {
        var existingLines = await db.ChiTietDoiSoatDons
            .Where(l => l.KyDoiSoatId == period.Id)
            .ToListAsync();
        if (existingLines.Count > 0)
        {
            db.ChiTietDoiSoatDons.RemoveRange(existingLines);
            await db.SaveChangesAsync();
        }

        var configs = await db.CauHinhHoaHongs.AsNoTracking()
            .Where(c => c.CoSoId == period.CoSoId && c.TrangThai)
            .OrderByDescending(c => c.NgayApDung)
            .ThenByDescending(c => c.Id)
            .ToListAsync();

        var priorClosedPeriods = await db.KyDoiSoats.AsNoTracking()
            .Where(k => k.CoSoId == period.CoSoId
                && k.Id != period.Id
                && (k.TrangThai == "DA_CHOT" || k.TrangThai == "DA_THANH_TOAN"))
            .Select(k => new { k.NgayBatDau, k.NgayKetThuc })
            .ToListAsync();

        var settledOrderIds = await db.ChiTietDoiSoatDons.AsNoTracking()
            .Where(l => l.KyDoiSoatId != period.Id)
            .Select(l => l.DonDatSanId)
            .ToListAsync();
        var settledSet = settledOrderIds.ToHashSet();

        var orders = await db.DonDatSans.AsNoTracking()
            .Include(d => d.ChiTietDatSans).ThenInclude(c => c.LichSuHuySan)
            .Include(d => d.ThanhToanDons).ThenInclude(p => p.HoanTiens)
            .Include(d => d.LichSuDungVoucher).ThenInclude(v => v!.Voucher)
            .Where(d => d.CoSoId == period.CoSoId
                && (d.TrangThai == "HOAN_THANH" || d.TrangThai == "DA_HUY"))
            .OrderBy(d => d.Id)
            .ToListAsync();

        var newLines = new List<ChiTietDoiSoatDon>();
        foreach (var d in orders)
        {
            if (settledSet.Contains(d.Id))
                continue;

            var hasSuccessPayment = d.ThanhToanDons.Any(p => p.TrangThai == "THANH_CONG");
            if (d.TrangThai == "DA_HUY" && d.TongPhiPhat <= 0m && !hasSuccessPayment)
                continue;

            var effDate = ResolveOrderEffectiveDate(d);
            var inPeriod = effDate >= period.NgayBatDau && effDate <= period.NgayKetThuc;
            var missedFromPriorClosed = effDate < period.NgayBatDau
                && priorClosedPeriods.Any(k => k.NgayBatDau <= effDate && effDate <= k.NgayKetThuc);
            if (!inPeriod && !missedFromPriorClosed)
                continue;

            var hasPendingRefund = d.ThanhToanDons
                .SelectMany(p => p.HoanTiens)
                .Any(h => h.TrangThai is "KHOI_TAO" or "DANG_XU_LY");
            if (hasPendingRefund)
                throw new BusinessException($"Đơn {d.MaDatSan} còn giao dịch hoàn tiền đang chờ xử lý; vui lòng hoàn tất trước khi lập/chốt kỳ đối soát.");

            var cfg = configs.FirstOrDefault(c =>
                c.NgayApDung <= effDate
                && (c.NgayHetHieuLuc == null || effDate <= c.NgayHetHieuLuc.Value));
            if (cfg is null)
                throw new BusinessException($"Chưa có cấu hình hoa hồng hiệu lực cho ngày {effDate:dd/MM/yyyy} (đơn {d.MaDatSan}).");

            var tongTienDon = Math.Max(0m,
                d.TongTienPhaiTra ?? (d.TongTienSan + d.TongTienDichVu + d.TongPhiPhat - d.TienGiamGia));

            var appPayments = d.ThanhToanDons
                .Where(p => p.TrangThai == "THANH_CONG" && AppPaymentMethods.Contains(p.PhuongThuc))
                .ToList();
            var counterPayments = d.ThanhToanDons
                .Where(p => p.TrangThai == "THANH_CONG" && CounterPaymentMethods.Contains(p.PhuongThuc))
                .ToList();

            var tienKhachTraApp = appPayments.Sum(p => p.SoTien);
            var tienThuTaiQuay = counterPayments.Sum(p => p.SoTien);
            var rentalWalletRefunded = d.TrangThaiCocDo == "DA_HOAN_VI"
                ? Math.Min(d.TienCocDoDaHoan, d.TienCocDoDaThu)
                : 0m;
            var tienHoanApp = Math.Min(
                tienKhachTraApp,
                appPayments.SelectMany(p => p.HoanTiens).Where(h => h.TrangThai == "THANH_CONG").Sum(h => h.SoTien)
                + rentalWalletRefunded);

            var troGiaSan = (d.TrangThai != "DA_HUY"
                && d.LichSuDungVoucher is { TrangThai: "DA_AP_DUNG", Voucher.BenChiuGiam: "SAN" })
                ? d.LichSuDungVoucher.SoTienGiamThucTe
                : 0m;

            var commissionBase = tongTienDon + troGiaSan;
            var phiHoaHong = commissionBase > 0m
                ? decimal.Round(commissionBase * cfg.TiLeHoaHong / 100m, 2, MidpointRounding.AwayFromZero) + cfg.PhiCoDinhMoiDon
                : 0m;

            // Khớp chính xác CHECK constraint CK_Chi_Tiet_Doi_Soat_Don_QuyetToan
            var soTienQuyetToan = tienKhachTraApp - tienHoanApp + troGiaSan - phiHoaHong;

            newLines.Add(new ChiTietDoiSoatDon
            {
                KyDoiSoatId = period.Id,
                DonDatSanId = d.Id,
                TongTienDon = tongTienDon,
                TienKhachTraApp = tienKhachTraApp,
                TienThuTaiQuay = tienThuTaiQuay,
                TroGiaSanPhaiTraCoSo = troGiaSan,
                PhiHoaHongDon = phiHoaHong,
                SoTienQuyetToan = soTienQuyetToan,
                CauHinhHoaHongId = cfg.Id,
                TiLeHoaHongApDung = cfg.TiLeHoaHong,
                PhiCoDinhApDung = cfg.PhiCoDinhMoiDon,
                TienHoanApp = tienHoanApp
            });
        }

        if (newLines.Count > 0)
        {
            db.ChiTietDoiSoatDons.AddRange(newLines);
            await db.SaveChangesAsync();
        }

        await RecalculatePeriodTotalsInTxAsync(period, newLines);
    }

    private async Task RecalculatePeriodTotalsInTxAsync(KyDoiSoat period, List<ChiTietDoiSoatDon>? lines = null)
    {
        lines ??= await db.ChiTietDoiSoatDons
            .Where(l => l.KyDoiSoatId == period.Id)
            .ToListAsync();
        var adjustmentsTotal = await db.DieuChinhDoiSoats
            .Where(a => a.KyDoiSoatId == period.Id)
            .SumAsync(a => (decimal?)a.SoTienDieuChinh) ?? 0m;

        period.TongDoanhThuApp = lines.Sum(x => x.TienKhachTraApp);
        period.TongDoanhThuTaiQuay = lines.Sum(x => x.TienThuTaiQuay);
        period.TongTienHoanApp = lines.Sum(x => x.TienHoanApp);
        period.TongVoucherSanTroGia = lines.Sum(x => x.TroGiaSanPhaiTraCoSo);
        period.TongPhiHoaHong = lines.Sum(x => x.PhiHoaHongDon);
        period.SoTienThucChuyen = lines.Sum(x => x.SoTienQuyetToan) + adjustmentsTotal;
        await db.SaveChangesAsync();
    }

    public async Task<ReconciliationPeriodDetailVM> GetPeriodDetailAsync(long actorUserId, long periodId)
    {
        var period = await db.KyDoiSoats.AsNoTracking()
            .Include(k => k.CoSo)
            .Include(k => k.NhanVienDoiSoat)
            .SingleOrDefaultAsync(k => k.Id == periodId)
            ?? throw new BusinessException("Không tìm thấy kỳ đối soát.");

        var isAdmin = await AuthorizeReadAsync(actorUserId, period.CoSoId);

        var lines = await db.ChiTietDoiSoatDons.AsNoTracking()
            .Include(l => l.DonDatSan)
            .Include(l => l.CauHinhHoaHong)
            .Where(l => l.KyDoiSoatId == periodId)
            .OrderBy(l => l.DonDatSanId)
            .ToListAsync();

        var adjustments = await db.DieuChinhDoiSoats.AsNoTracking()
            .Include(a => a.ChiTietDoiSoatGoc).ThenInclude(g => g.DonDatSan)
            .Include(a => a.ChiTietDoiSoatGoc).ThenInclude(g => g.KyDoiSoat)
            .Include(a => a.HoanTien)
            .Include(a => a.NguoiTao)
            .Where(a => a.KyDoiSoatId == periodId)
            .OrderByDescending(a => a.Id)
            .ToListAsync();

        var closedCandidates = new List<ClosedOrderLineCandidateVM>();
        var pendingRefunds = new List<UnadjustedRefundCandidateVM>();

        if (isAdmin && period.TrangThai == "DANG_LAP")
        {
            var closedLines = await db.ChiTietDoiSoatDons.AsNoTracking()
                .Include(l => l.DonDatSan)
                .Include(l => l.KyDoiSoat)
                .Where(l => l.KyDoiSoatId != periodId
                    && l.KyDoiSoat.CoSoId == period.CoSoId
                    && (l.KyDoiSoat.TrangThai == "DA_CHOT" || l.KyDoiSoat.TrangThai == "DA_THANH_TOAN"))
                .OrderByDescending(l => l.KyDoiSoat.NgayKetThuc)
                .ThenBy(l => l.DonDatSanId)
                .ToListAsync();

            closedCandidates = closedLines.Select(l => new ClosedOrderLineCandidateVM
            {
                ChiTietDoiSoatGocId = l.Id,
                DonDatSanId = l.DonDatSanId,
                MaDatSan = l.DonDatSan.MaDatSan,
                MaKyGoc = l.KyDoiSoat.MaKyDoiSoat,
                SoTienQuyetToan = l.SoTienQuyetToan
            }).ToList();

            var closedByOrder = closedLines.ToDictionary(l => l.DonDatSanId);
            if (closedByOrder.Count > 0)
            {
                var orderIds = closedByOrder.Keys.ToList();
                var candidateRefunds = await db.HoanTiens.AsNoTracking()
                    .Include(h => h.ThanhToanDon).ThenInclude(p => p.DonDatSan)
                    .Include(h => h.DieuChinhDoiSoat)
                    .Where(h => orderIds.Contains(h.ThanhToanDon.DonDatSanId)
                        && h.TrangThai == "THANH_CONG"
                        && h.DieuChinhDoiSoat == null)
                    .OrderByDescending(h => h.Id)
                    .ToListAsync();

                foreach (var h in candidateRefunds)
                {
                    if (!closedByOrder.TryGetValue(h.ThanhToanDon.DonDatSanId, out var origLine))
                        continue;

                    var refundTime = h.NgayHoanTien ?? h.NgayTao;
                    var closedAt = origLine.KyDoiSoat.NgayChot;
                    var isPostClose = closedAt.HasValue && refundTime > closedAt.Value;
                    var isPlatformWalletForCounter = h.PhuongThuc == "VI"
                        && CounterPaymentMethods.Contains(h.ThanhToanDon.PhuongThuc);

                    if (!isPostClose && !isPlatformWalletForCounter)
                        continue;

                    pendingRefunds.Add(new UnadjustedRefundCandidateVM
                    {
                        HoanTienId = h.Id,
                        MaHoanTien = h.MaHoanTien,
                        DonDatSanId = origLine.DonDatSanId,
                        MaDatSan = origLine.DonDatSan.MaDatSan,
                        ChiTietDoiSoatGocId = origLine.Id,
                        MaKyGoc = origLine.KyDoiSoat.MaKyDoiSoat,
                        SoTienHoan = h.SoTien,
                        PhuongThuc = h.PhuongThuc,
                        NgayHoan = refundTime,
                        LyDo = h.LyDo
                    });
                }
            }
        }

        return new ReconciliationPeriodDetailVM
        {
            Period = period,
            IsAdmin = isAdmin,
            OrderLines = lines,
            Adjustments = adjustments,
            TongQuyetToanDon = lines.Sum(l => l.SoTienQuyetToan),
            TongDieuChinh = adjustments.Sum(a => a.SoTienDieuChinh),
            PendingPostSettlementRefunds = pendingRefunds,
            ClosedOrderCandidates = closedCandidates
        };
    }

    public async Task<long> AddAdjustmentAsync(long adminId, CreateAdjustmentForm form)
    {
        await EnsureAdminAsync(adminId);

        var amount = decimal.Round(form.SoTienDieuChinh, 2, MidpointRounding.AwayFromZero);
        if (amount == 0m)
            throw new BusinessException("Số tiền điều chỉnh phải khác 0.");
        if (string.IsNullOrWhiteSpace(form.LyDo))
            throw new BusinessException("Vui lòng nhập lý do điều chỉnh.");
        var reason = form.LyDo.Trim();
        if (reason.Length > 1000)
            throw new BusinessException("Lý do điều chỉnh tối đa 1000 ký tự.");

        if (db.ChangeTracker.HasChanges())
            db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        await AcquireReconciliationLockAsync();

        var targetPeriod = await db.KyDoiSoats
            .Include(k => k.CoSo)
            .SingleOrDefaultAsync(k => k.Id == form.TargetPeriodId)
            ?? throw new BusinessException("Không tìm thấy kỳ đối soát đích.");
        if (targetPeriod.CoSo.ChuSoHuuId == adminId)
            throw new BusinessException("Không thể tự lập điều chỉnh đối soát cho cơ sở do chính bạn sở hữu.");
        if (targetPeriod.TrangThai != "DANG_LAP")
            throw new BusinessException("Không được sửa hoặc thêm điều chỉnh vào kỳ đối soát đã chốt.");

        var origLine = await db.ChiTietDoiSoatDons
            .Include(l => l.KyDoiSoat)
            .Include(l => l.DonDatSan)
            .SingleOrDefaultAsync(l => l.Id == form.ChiTietDoiSoatGocId)
            ?? throw new BusinessException("Không tìm thấy dòng chi tiết đối soát gốc.");

        if (origLine.KyDoiSoat.CoSoId != targetPeriod.CoSoId)
            throw new BusinessException("Đơn đối soát gốc không thuộc cùng cơ sở với kỳ đối soát hiện tại.");
        if (origLine.KyDoiSoatId == targetPeriod.Id || origLine.KyDoiSoat.TrangThai is not ("DA_CHOT" or "DA_THANH_TOAN"))
            throw new BusinessException("Chỉ được lập điều chỉnh liên kết tới đơn thuộc một kỳ đối soát trước đó đã chốt.");

        if (form.HoanTienId.HasValue)
        {
            var refund = await db.HoanTiens
                .Include(h => h.ThanhToanDon)
                .SingleOrDefaultAsync(h => h.Id == form.HoanTienId.Value)
                ?? throw new BusinessException("Không tìm thấy giao dịch hoàn tiền được liên kết.");

            if (refund.TrangThai != "THANH_CONG")
                throw new BusinessException("Chỉ liên kết giao dịch hoàn tiền đã thành công.");
            if (refund.ThanhToanDon.DonDatSanId != origLine.DonDatSanId)
                throw new BusinessException("Giao dịch hoàn tiền không thuộc đơn đặt sân của dòng đối soát gốc.");
            if (await db.DieuChinhDoiSoats.AnyAsync(a => a.HoanTienId == refund.Id))
                throw new BusinessException("Giao dịch hoàn tiền này đã được hạch toán điều chỉnh ở một kỳ đối soát khác.");
        }

        var now = await ServerNowAsync();
        var adj = new DieuChinhDoiSoat
        {
            KyDoiSoatId = targetPeriod.Id,
            ChiTietDoiSoatGocId = origLine.Id,
            HoanTienId = form.HoanTienId,
            SoTienDieuChinh = amount,
            LyDo = reason,
            NguoiTaoId = adminId,
            NgayTao = now
        };
        db.DieuChinhDoiSoats.Add(adj);
        await db.SaveChangesAsync();

        await RecalculatePeriodTotalsInTxAsync(targetPeriod);
        await tx.CommitAsync();
        return adj.Id;
    }

    public async Task RemoveAdjustmentAsync(long adminId, long adjustmentId)
    {
        await EnsureAdminAsync(adminId);
        if (db.ChangeTracker.HasChanges())
            db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        await AcquireReconciliationLockAsync();

        var adj = await db.DieuChinhDoiSoats
            .Include(a => a.KyDoiSoat)
            .SingleOrDefaultAsync(a => a.Id == adjustmentId)
            ?? throw new BusinessException("Không tìm thấy dòng điều chỉnh.");

        if (adj.KyDoiSoat.TrangThai != "DANG_LAP")
            throw new BusinessException("Không được xóa điều chỉnh khỏi kỳ đối soát đã chốt.");

        var period = adj.KyDoiSoat;
        db.DieuChinhDoiSoats.Remove(adj);
        await db.SaveChangesAsync();

        await RecalculatePeriodTotalsInTxAsync(period);
        await tx.CommitAsync();
    }

    public async Task<(byte[] Bytes, string FileName)> ExportDashboardCsvAsync(
        long actorUserId,
        long? facilityId,
        DateOnly? fromDate,
        DateOnly? toDate)
    {
        var vm = await GetDashboardAsync(actorUserId, facilityId, fromDate, toDate);
        var sb = new StringBuilder();

        AppendCsvRow(sb, ["BAO_CAO_HOAT_DONG_DOANH_THU"]);
        AppendCsvRow(sb, ["PhamVi", vm.ScopeTitle], textOnly: true);
        AppendCsvRow(sb, ["TuNgay", vm.FromDate.ToString("yyyy-MM-dd")]);
        AppendCsvRow(sb, ["DenNgay", vm.ToDate.ToString("yyyy-MM-dd")]);
        AppendCsvRow(sb, ["CongThucCongSuat", vm.OccupancyFormulaText], textOnly: true);
        sb.AppendLine();

        AppendCsvRow(sb, ["Nhom", "ChiTieu", "GiaTri"]);
        AppendCsvRow(sb, ["GiaTriDon", "SoDonHieuLuc", vm.ActiveOrderCount.ToString(CultureInfo.InvariantCulture)]);
        AppendCsvRow(sb, ["GiaTriDon", "SoDonHuyCoPhi", vm.CancelledWithFeeOrderCount.ToString(CultureInfo.InvariantCulture)]);
        AppendCsvRow(sb, ["GiaTriDon", "TongTienSan", FmtDec(vm.TongTienSan)]);
        AppendCsvRow(sb, ["GiaTriDon", "TongTienDichVu", FmtDec(vm.TongTienDichVu)]);
        AppendCsvRow(sb, ["GiaTriDon", "TongPhiPhat", FmtDec(vm.TongPhiPhat)]);
        AppendCsvRow(sb, ["GiaTriDon", "TongGiamGiaVoucher", FmtDec(vm.TongGiamGiaVoucher)]);
        AppendCsvRow(sb, ["GiaTriDon", "TongGiaTriDon", FmtDec(vm.TongGiaTriDon)]);
        AppendCsvRow(sb, ["GiaTriDon", "TongCongNoConPhaiThu", FmtDec(vm.TongCongNoConPhaiThu)]);
        AppendCsvRow(sb, ["TienThucThu", "SoGiaoDichThu", vm.PaymentTxCount.ToString(CultureInfo.InvariantCulture)]);
        AppendCsvRow(sb, ["TienThucThu", "TienThuQuaApp", FmtDec(vm.TienThuQuaApp)]);
        AppendCsvRow(sb, ["TienThucThu", "TienThuTaiQuay", FmtDec(vm.TienThuTaiQuay)]);
        AppendCsvRow(sb, ["TienThucThu", "TongTienThucThu", FmtDec(vm.TongTienThucThu)]);
        AppendCsvRow(sb, ["HoanTien", "SoGiaoDichHoan", vm.RefundTxCount.ToString(CultureInfo.InvariantCulture)]);
        AppendCsvRow(sb, ["HoanTien", "TienHoanQuaAppVi", FmtDec(vm.TienHoanQuaAppVi)]);
        AppendCsvRow(sb, ["HoanTien", "TienHoanTaiQuay", FmtDec(vm.TienHoanTaiQuay)]);
        AppendCsvRow(sb, ["HoanTien", "TongTienHoan", FmtDec(vm.TongTienHoan)]);
        AppendCsvRow(sb, ["HoanTien", "TienHoanChoXuLy", FmtDec(vm.TienHoanChoXuLy)]);
        AppendCsvRow(sb, ["HoanTien", "ThucThuRong", FmtDec(vm.ThucThuRong)]);
        sb.AppendLine();

        AppendCsvRow(sb, ["CoSo", "TenSan", "LoaiSan", "TongSlotKhaDung", "SoSlotDaDat", "SoSlotTrong", "SoSlotHuy", "TyLeLapDayPhanTram", "DoanhThuSan"]);
        foreach (var row in vm.CourtRows)
        {
            AppendCsvRow(sb,
            [
                SanitizeCsvText(row.TenCoSo),
                SanitizeCsvText(row.TenSan),
                SanitizeCsvText(row.TenLoaiSan),
                row.TongSlotKhaDung.ToString(CultureInfo.InvariantCulture),
                row.SoSlotDaDat.ToString(CultureInfo.InvariantCulture),
                row.SoSlotTrong.ToString(CultureInfo.InvariantCulture),
                row.SoSlotHuy.ToString(CultureInfo.InvariantCulture),
                FmtDec(row.TyLeLapDay),
                FmtDec(row.DoanhThuSan)
            ]);
        }
        AppendCsvRow(sb,
        [
            "TONG_CONG",
            "",
            "",
            vm.TongSlotKhaDung.ToString(CultureInfo.InvariantCulture),
            vm.TongSlotDaDat.ToString(CultureInfo.InvariantCulture),
            vm.TongSlotTrong.ToString(CultureInfo.InvariantCulture),
            vm.TongSlotHuy.ToString(CultureInfo.InvariantCulture),
            FmtDec(vm.TyLeLapDayPhanTram),
            FmtDec(vm.TongDoanhThuKhungGio)
        ]);

        var bytes = Utf8BomBytes(sb.ToString());
        var suffix = vm.FacilityId.HasValue ? $"coso-{vm.FacilityId.Value}" : "toan-san";
        return (bytes, $"bao-cao-doanh-thu-{suffix}-{vm.FromDate:yyyyMMdd}-{vm.ToDate:yyyyMMdd}.csv");
    }

    public async Task<(byte[] Bytes, string FileName)> ExportPeriodCsvAsync(long actorUserId, long periodId)
    {
        var vm = await GetPeriodDetailAsync(actorUserId, periodId);
        var p = vm.Period;
        var sb = new StringBuilder();

        AppendCsvRow(sb, ["KY_DOI_SOAT", p.MaKyDoiSoat]);
        AppendCsvRow(sb, ["CoSo", SanitizeCsvText(p.CoSo.TenCoSo)]);
        AppendCsvRow(sb, ["TuNgay", p.NgayBatDau.ToString("yyyy-MM-dd")]);
        AppendCsvRow(sb, ["DenNgay", p.NgayKetThuc.ToString("yyyy-MM-dd")]);
        AppendCsvRow(sb, ["TrangThai", p.TrangThai]);
        AppendCsvRow(sb, ["MaChuyenKhoan", SanitizeCsvText(p.MaChuyenKhoan ?? "")]);
        sb.AppendLine();

        AppendCsvRow(sb, ["CHI_TIET_DON_TRONG_KY"]);
        AppendCsvRow(sb,
        [
            "MaDatSan",
            "TrangThaiDon",
            "TongTienDon",
            "TienKhachTraApp",
            "TienThuTaiQuay",
            "TienHoanApp",
            "TroGiaSan",
            "TiLeHoaHongPhanTram",
            "PhiCoDinhDon",
            "PhiHoaHongDon",
            "SoTienQuyetToan"
        ]);
        foreach (var l in vm.OrderLines)
        {
            AppendCsvRow(sb,
            [
                SanitizeCsvText(l.DonDatSan.MaDatSan),
                l.DonDatSan.TrangThai,
                FmtDec(l.TongTienDon),
                FmtDec(l.TienKhachTraApp),
                FmtDec(l.TienThuTaiQuay),
                FmtDec(l.TienHoanApp),
                FmtDec(l.TroGiaSanPhaiTraCoSo),
                FmtDec(l.TiLeHoaHongApDung),
                FmtDec(l.PhiCoDinhApDung),
                FmtDec(l.PhiHoaHongDon),
                FmtDec(l.SoTienQuyetToan)
            ]);
        }
        AppendCsvRow(sb,
        [
            "TONG_CONG_DON",
            vm.OrderLines.Count.ToString(CultureInfo.InvariantCulture),
            FmtDec(vm.OrderLines.Sum(x => x.TongTienDon)),
            FmtDec(p.TongDoanhThuApp),
            FmtDec(p.TongDoanhThuTaiQuay),
            FmtDec(p.TongTienHoanApp),
            FmtDec(p.TongVoucherSanTroGia),
            "",
            "",
            FmtDec(p.TongPhiHoaHong),
            FmtDec(vm.TongQuyetToanDon)
        ]);
        sb.AppendLine();

        AppendCsvRow(sb, ["DIEU_CHINH_SAU_HOAN"]);
        AppendCsvRow(sb, ["KyGoc", "MaDatSanGoc", "MaHoanTien", "SoTienDieuChinh", "LyDo", "NguoiTao", "NgayTao"]);
        foreach (var a in vm.Adjustments)
        {
            AppendCsvRow(sb,
            [
                SanitizeCsvText(a.ChiTietDoiSoatGoc.KyDoiSoat.MaKyDoiSoat),
                SanitizeCsvText(a.ChiTietDoiSoatGoc.DonDatSan.MaDatSan),
                SanitizeCsvText(a.HoanTien?.MaHoanTien ?? ""),
                FmtDec(a.SoTienDieuChinh),
                SanitizeCsvText(a.LyDo),
                SanitizeCsvText(a.NguoiTao.HoVaTen),
                a.NgayTao.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            ]);
        }
        AppendCsvRow(sb, ["TONG_DIEU_CHINH", "", "", FmtDec(vm.TongDieuChinh), "", "", ""]);
        sb.AppendLine();
        AppendCsvRow(sb, ["TONG_CONG_THUC_CHUYEN", FmtDec(p.SoTienThucChuyen)]);

        var bytes = Utf8BomBytes(sb.ToString());
        return (bytes, $"doi-soat-{p.MaKyDoiSoat}.csv");
    }

    private static string FmtDec(decimal value) =>
        value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string SanitizeCsvText(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value[0] is '=' or '+' or '-' or '@' or '\t' or '\r'
            ? "'" + value
            : value;
    }

    private static void AppendCsvRow(StringBuilder sb, IReadOnlyList<string> fields, bool textOnly = false)
    {
        for (var i = 0; i < fields.Count; i++)
        {
            if (i > 0) sb.Append(',');
            var field = textOnly && i > 0 ? SanitizeCsvText(fields[i]) : fields[i];
            if (field.IndexOfAny([',', '"', '\r', '\n']) >= 0)
            {
                sb.Append('"').Append(field.Replace("\"", "\"\"")).Append('"');
            }
            else
            {
                sb.Append(field);
            }
        }
        sb.Append("\r\n");
    }

    private static byte[] Utf8BomBytes(string content)
    {
        var bom = new byte[] { 0xEF, 0xBB, 0xBF };
        var body = Encoding.UTF8.GetBytes(content);
        var result = new byte[bom.Length + body.Length];
        Buffer.BlockCopy(bom, 0, result, 0, bom.Length);
        Buffer.BlockCopy(body, 0, result, bom.Length, body.Length);
        return result;
    }
}
