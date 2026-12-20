using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Services;

public interface IRecurringBookingService
{
    Task<RecurringPreviewVM> PreviewAsync(long actorUserId, RecurringRuleInput input, bool isStaffMode);
    Task<RecurringCreateResult> CreateRecurringSeriesAsync(long actorUserId, RecurringRuleInput input, bool isStaffMode);
    Task<RecurringCreateResult> GenerateMissingSessionsAsync(long actorUserId, string maNhom, bool isStaffMode);
    Task<(int PaidCount, decimal TotalPaid)> PaySeriesDepositByWalletAsync(long actorUserId, string maNhom);
    Task<List<RecurringSeriesSummaryVM>> ListForCustomerAsync(long userId);
    Task<List<RecurringSeriesSummaryVM>> ListForFacilityAsync(long staffUserId, long facilityId);
    Task<RecurringSeriesDetailsVM> GetSeriesDetailsAsync(long actorUserId, string maNhom, bool isStaffMode);
    Task<RecurringCancelSeriesPreviewVM> PreviewCancelSeriesAsync(long actorUserId, string maNhom, bool isStaffMode);
    Task<(int CancelledCount, decimal TotalRefund, decimal TotalPenalty)> CancelSeriesAsync(long actorUserId, string maNhom, string reason, bool isStaffMode);
}

public class RecurringBookingService(
    QuanLySanBaiContext db,
    AccessService access,
    WalletService walletService,
    RefundService refundService,
    IOptions<BookingOptions> bookingOptions,
    RealtimeUpdates? updates = null,
    INotificationService? notifications = null) : IRecurringBookingService
{
    private const int MaxRangeDays = 90;
    private const int MaxSessionsPerSeries = 60;
    private const int MinLeadTimeMinutes = 30;

    private static readonly string[] OccupyingSlotStatuses =
        ["DA_XAC_NHAN", "DA_CHECK_IN", "HOAN_THANH", "VANG_MAT"];

    private Task<DateTime> ServerNowAsync() =>
        db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync();

    public async Task<RecurringPreviewVM> PreviewAsync(long actorUserId, RecurringRuleInput input, bool isStaffMode)
    {
        var now = await ServerNowAsync();
        var today = DateOnly.FromDateTime(now);
        var days = NormalizeDays(input.DaysOfWeek);

        var court = await db.Sans.AsNoTracking()
            .Include(s => s.CoSo)
            .Include(s => s.LoaiSan).ThenInclude(t => t.MonTheThao)
            .SingleOrDefaultAsync(s => s.Id == input.CourtId)
            ?? throw new BusinessException("Không tìm thấy sân thi đấu.");

        if (isStaffMode)
        {
            if (!await access.HasPermission(actorUserId, court.CoSoId, "TAO_DON"))
                throw new FacilityAccessException();
        }
        else if (!court.DangHoatDong || court.DangBaoTri || court.CoSo.TrangThaiDuyet != "DA_DUYET" || !court.CoSo.DangHoatDong || !court.LoaiSan.MonTheThao.TrangThai)
        {
            throw new BusinessException("Sân hoặc cơ sở hiện không nhận đặt lịch công khai.");
        }

        if (court.CoSo.TrangThaiDuyet != "DA_DUYET" || !court.CoSo.DangHoatDong || !court.DangHoatDong || court.DangBaoTri)
            throw new BusinessException("Sân đang ngừng hoạt động hoặc bảo trì.");

        var slot = await db.KhungGioMacDinhs.AsNoTracking()
            .SingleOrDefaultAsync(k => k.Id == input.SlotId && k.CoSoId == court.CoSoId)
            ?? throw new BusinessException("Khung giờ không thuộc cơ sở của sân.");

        var customer = await ResolveCustomerAsync(actorUserId, input.CustomerPhone, isStaffMode);
        var wallet = await walletService.GetOrCreateWallet(customer.Id);

        var vm = new RecurringPreviewVM
        {
            Input = input,
            TenCoSo = court.CoSo.TenCoSo,
            TenSan = court.TenSan,
            GioBatDau = slot.GioBatDau,
            GioKetThuc = slot.GioKetThuc,
            TenKhachHang = customer.HoVaTen,
            SdtKhachHang = customer.SoDienThoai,
            WalletBalance = wallet.SoDuKhaDung
        };

        var validationErr = ValidateDateRangeAndDays(input.StartDate, input.EndDate, today, days);
        if (validationErr is not null)
        {
            vm.ValidationError = validationErr;
            return vm;
        }

        var ctx = await LoadFacilityScheduleContextAsync(court.CoSoId, input.StartDate, input.EndDate, now, today);
        if (!ctx.HasValidPolicy)
        {
            vm.ValidationError = "Cơ sở chưa cấu hình chính sách hủy/đổi liên tục từ 0 giờ đến vô hạn.";
            return vm;
        }

        var candidateDates = EnumerateCandidateDates(input.StartDate, input.EndDate, days);
        if (candidateDates.Count == 0)
        {
            vm.ValidationError = "Không có buổi nào khớp với các thứ đã chọn trong khoảng ngày này.";
            return vm;
        }
        if (candidateDates.Count > MaxSessionsPerSeries)
        {
            vm.ValidationError = $"Mỗi chuỗi lịch cố định tối đa {MaxSessionsPerSeries} buổi. Vui lòng rút ngắn khoảng ngày.";
            return vm;
        }

        foreach (var date in candidateDates)
        {
            var thu = VietnamTime.Weekday(date);
            var eval = EvaluateSlot(ctx, court, slot, date, now);

            var sessionVm = new RecurringSessionPreviewVM
            {
                NgaySuDung = date,
                ThuTrongTuan = thu,
                SanId = court.Id,
                TenSan = court.TenSan,
                KhungGioId = slot.Id,
                GioBatDau = slot.GioBatDau,
                GioKetThuc = slot.GioKetThuc,
                GiaThue = eval.Price ?? 0m,
                TienCoc = eval.Deposit ?? 0m,
                TrangThai = eval.Status,
                LyDoXungDot = eval.ConflictReason
            };

            if (sessionVm.IsConflict)
            {
                sessionVm.CacLuaChonThayThe = FindAlternateOptions(ctx, court.Id, slot.Id, date, now);
                var key = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (input.Overrides.TryGetValue(key, out var overrideVal) && !string.IsNullOrWhiteSpace(overrideVal))
                {
                    var matchedAlt = sessionVm.CacLuaChonThayThe.FirstOrDefault(a => a.Key == overrideVal);
                    if (matchedAlt is not null)
                    {
                        sessionVm.SelectedOverride = matchedAlt.Key;
                        vm.SoBuoiHopLe++;
                        vm.TongTienDuKien += matchedAlt.Price;
                        vm.TienCocDuKien += matchedAlt.Deposit;
                    }
                    else
                    {
                        sessionVm.SelectedOverride = "SKIP";
                    }
                }
                vm.SoBuoiXungDot++;
            }
            else
            {
                vm.SoBuoiHopLe++;
                vm.TongTienDuKien += sessionVm.GiaThue;
                vm.TienCocDuKien += sessionVm.TienCoc;
            }

            vm.DanhSachBuoi.Add(sessionVm);
        }

        vm.TongSoBuoi = vm.DanhSachBuoi.Count;
        return vm;
    }

    public async Task<RecurringCreateResult> CreateRecurringSeriesAsync(long actorUserId, RecurringRuleInput input, bool isStaffMode)
    {
        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        var days = NormalizeDays(input.DaysOfWeek);
        var maNhom = $"LCD{Guid.NewGuid().ToString("N")[..12].ToUpperInvariant()}";
        var createdOrderIds = new List<long>();
        var skippedConflict = 0;
        var walletPaidTotal = 0m;
        var affectedCourts = new HashSet<long>();
        long targetCustomerId = 0;
        long facilityId = 0;
        string summaryTitle = "";
        string summaryBody = "";

        await using var tx = await db.Database.BeginTransactionAsync();
        await AcquireScheduleLockAsync();

        var now = await ServerNowAsync();
        var today = DateOnly.FromDateTime(now);
        var validationErr = ValidateDateRangeAndDays(input.StartDate, input.EndDate, today, days);
        if (validationErr is not null)
            throw new BusinessException(validationErr);

        var candidateDates = EnumerateCandidateDates(input.StartDate, input.EndDate, days);
        if (candidateDates.Count == 0)
            throw new BusinessException("Không có ngày nào khớp quy tắc lặp.");
        if (candidateDates.Count > MaxSessionsPerSeries)
            throw new BusinessException($"Mỗi chuỗi lịch cố định tối đa {MaxSessionsPerSeries} buổi.");

        var court = await db.Sans
            .FromSqlInterpolated($"SELECT * FROM dbo.San WITH (UPDLOCK, HOLDLOCK) WHERE id = {input.CourtId}")
            .SingleOrDefaultAsync()
            ?? throw new BusinessException("Không tìm thấy sân thi đấu.");
        var coSo = await db.CoSos
            .FromSqlInterpolated($"SELECT * FROM dbo.Co_So WITH (UPDLOCK, HOLDLOCK) WHERE id = {court.CoSoId}")
            .SingleAsync();
        await db.Entry(court).Reference(s => s.LoaiSan).Query().Include(l => l.MonTheThao).LoadAsync();
        court.CoSo = coSo;
        facilityId = court.CoSoId;

        if (isStaffMode)
        {
            if (!await access.HasPermission(actorUserId, court.CoSoId, "TAO_DON"))
                throw new FacilityAccessException();
        }
        else if (!court.DangHoatDong || court.DangBaoTri || court.CoSo.TrangThaiDuyet != "DA_DUYET" || !court.CoSo.DangHoatDong || !court.LoaiSan.MonTheThao.TrangThai)
        {
            throw new BusinessException("Sân hoặc cơ sở hiện không nhận đặt lịch công khai.");
        }

        if (court.CoSo.TrangThaiDuyet != "DA_DUYET" || !court.CoSo.DangHoatDong || !court.DangHoatDong || court.DangBaoTri)
            throw new BusinessException("Cơ sở chưa được duyệt, đang khóa hoặc sân đang bảo trì.");

        var slot = await db.KhungGioMacDinhs
            .SingleOrDefaultAsync(k => k.Id == input.SlotId && k.CoSoId == court.CoSoId)
            ?? throw new BusinessException("Khung giờ không hợp lệ.");

        var customer = await ResolveCustomerAsync(actorUserId, input.CustomerPhone, isStaffMode);
        if (customer.BiKhoaDatSan || (customer.KhoaDatSanDen.HasValue && customer.KhoaDatSanDen > now))
            throw new BusinessException("Tài khoản khách hàng hiện đang bị tạm khóa quyền đặt sân.");
        targetCustomerId = customer.Id;

        long? staffMemberId = null;
        if (isStaffMode && await db.ThanhVienCoSos.AnyAsync(m => m.CoSoId == court.CoSoId && m.NguoiDungId == actorUserId && m.TrangThaiHoatDong))
            staffMemberId = actorUserId;

        var ctx = await LoadFacilityScheduleContextAsync(court.CoSoId, input.StartDate, input.EndDate, now, today);
        if (!ctx.HasValidPolicy || ctx.PolicyId is null)
            throw new BusinessException("Cơ sở chưa cấu hình chính sách đổi/hủy hợp lệ.");

        // 1. Insert 1 Lich_Dat_Co_Dinh rule per weekday (satisfies TR_ChiTietDatSan_KiemTra)
        var rulesByThu = new Dictionary<int, LichDatCoDinh>();
        foreach (var thu in days)
        {
            var rule = new LichDatCoDinh
            {
                NguoiDungId = customer.Id,
                SanId = court.Id,
                KhungGioId = slot.Id,
                ThuTrongTuan = thu,
                GioBatDau = slot.GioBatDau,
                GioKetThuc = slot.GioKetThuc,
                NgayBatDau = input.StartDate,
                NgayKetThuc = input.EndDate,
                TrangThaiKichHoat = true,
                MaNhom = maNhom,
                NguoiTaoId = actorUserId,
                GhiChu = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim(),
                KhoaChongLap = $"RULE:{maNhom}:{thu}",
                NgayTao = now,
                NgayCapNhat = now
            };
            db.LichDatCoDinhs.Add(rule);
            rulesByThu[thu] = rule;
        }
        await db.SaveChangesAsync();

        var payByWallet = input.PayByWallet && !isStaffMode;
        ViNguoiDung? lockedWallet = null;
        if (payByWallet)
            lockedWallet = await walletService.LockOrCreateWalletAsync(customer.Id, now);

        // 2. Plan & verify each candidate date under the lock
        var planned = new List<(DateOnly Date, LichDatCoDinh? Rule, San TargetCourt, KhungGioMacDinh TargetSlot, decimal Price, decimal Deposit, long BangGiaId, string Key)>();

        foreach (var date in candidateDates)
        {
            var thu = VietnamTime.Weekday(date);
            var rule = rulesByThu[thu];
            var eval = EvaluateSlot(ctx, court, slot, date, now);

            if (eval.Status == "HOP_LE" && eval.BangGiaId.HasValue && eval.Price.HasValue && eval.Deposit.HasValue)
            {
                var key = BuildSessionKey(rule.Id, date, slot.GioBatDau);
                planned.Add((date, rule, court, slot, eval.Price.Value, eval.Deposit.Value, eval.BangGiaId.Value, key));
                continue;
            }

            // Conflict: check user override or skip
            var dateKey = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (input.Overrides.TryGetValue(dateKey, out var ov) && !string.IsNullOrWhiteSpace(ov) && ov != "SKIP")
            {
                var parts = ov.Split(':');
                if (parts.Length == 2 && long.TryParse(parts[0], out var altCourtId) && int.TryParse(parts[1], out var altSlotId))
                {
                    var altCourt = ctx.Courts.FirstOrDefault(c => c.Id == altCourtId);
                    var altSlot = ctx.Slots.FirstOrDefault(s => s.Id == altSlotId);
                    if (altCourt is not null && altSlot is not null)
                    {
                        var altEval = EvaluateSlot(ctx, altCourt, altSlot, date, now);
                        if (altEval.Status == "HOP_LE" && altEval.BangGiaId.HasValue && altEval.Price.HasValue && altEval.Deposit.HasValue)
                        {
                            var altKey = BuildAlternateKey(maNhom, date, altSlot.GioBatDau);
                            planned.Add((date, null, altCourt, altSlot, altEval.Price.Value, altEval.Deposit.Value, altEval.BangGiaId.Value, altKey));
                            continue;
                        }
                    }
                }
            }

            if (!input.SkipConflicts)
                throw new BusinessException($"Ngày {date:dd/MM/yyyy} bị xung đột ({eval.ConflictReason}). Vui lòng chọn bỏ qua hoặc đổi sang khung giờ khác.");

            skippedConflict++;
        }

        if (planned.Count == 0)
            throw new BusinessException("Không có buổi hợp lệ nào để tạo sau khi kiểm tra xung đột.");

        var holdMinutes = ComputeSeriesHoldMinutes(planned.Count);
        var seriesHoldExpiry = now.AddMinutes(holdMinutes);

        if (payByWallet && lockedWallet is not null)
        {
            var totalRequired = planned.Sum(p => p.Price);
            if (lockedWallet.TrangThai != "HOAT_DONG")
                throw new BusinessException("Ví đang bị khóa, không thể thanh toán.");
            if (lockedWallet.SoDuKhaDung < totalRequired)
                throw new InsufficientWalletBalanceException(lockedWallet.SoDuKhaDung, totalRequired);
        }

        var existingKeys = (await db.ChiTietDatSans.AsNoTracking()
            .Where(c => c.MaNhomCoDinh == maNhom && c.KhoaChongLap != null)
            .Select(c => c.KhoaChongLap!)
            .ToListAsync()).ToHashSet(StringComparer.Ordinal);

        foreach (var item in planned)
        {
            if (existingKeys.Contains(item.Key))
                continue;

            var order = new DonDatSan
            {
                MaDatSan = Guid.NewGuid().ToString("N")[..30].ToUpperInvariant(),
                NguoiDungId = customer.Id,
                CoSoId = court.CoSoId,
                NhanVienTaoId = staffMemberId,
                NguonDat = isStaffMode ? "TAI_QUAY" : "APP",
                TrangThai = payByWallet ? "DA_XAC_NHAN" : "CHO_THANH_TOAN",
                MaQrCheckin = Guid.NewGuid().ToString("D").ToUpperInvariant(),
                ThoiGianHetHanGiuCho = payByWallet ? null : seriesHoldExpiry,
                GhiChu = string.IsNullOrWhiteSpace(input.Note) ? $"Lịch cố định {maNhom}" : $"[{maNhom}] {input.Note.Trim()}",
                TenKhachHang = customer.HoVaTen,
                SdtKhachHang = customer.SoDienThoai,
                TongTienSan = item.Price,
                TongTienDichVu = 0m,
                TongPhiPhat = 0m,
                TienGiamGia = 0m,
                TienCocYeuCau = Math.Min(item.Price, item.Deposit),
                NgayTao = now,
                NgayCapNhat = now
            };
            db.DonDatSans.Add(order);
            await db.SaveChangesAsync();

            var detail = new ChiTietDatSan
            {
                DonDatSanId = order.Id,
                SanId = item.TargetCourt.Id,
                NgaySuDung = item.Date,
                GioBatDau = item.TargetSlot.GioBatDau,
                GioKetThuc = item.TargetSlot.GioKetThuc,
                GiaThue = item.Price,
                TrangThaiSlot = payByWallet ? "DA_XAC_NHAN" : "GIU_CHO",
                KhungGioId = item.TargetSlot.Id,
                BangGiaId = item.BangGiaId,
                LichDatCoDinhId = item.Rule?.Id,
                ChinhSachHuyDoiId = ctx.PolicyId.Value,
                KhoaChongLap = item.Key,
                MaNhomCoDinh = maNhom,
                NgayTao = now,
                NgayCapNhat = now
            };
            db.ChiTietDatSans.Add(detail);
            await db.SaveChangesAsync();

            if (payByWallet && lockedWallet is not null)
            {
                var payKey = $"RECURRING_PAY:{order.Id}:{item.Key}";
                var ledger = WalletService.CreateLedgerEntry(
                    lockedWallet,
                    "CHI_TRA",
                    item.Price,
                    payKey,
                    $"Thanh toán buổi cố định {order.MaDatSan}",
                    now);
                db.GiaoDichVis.Add(ledger);
                await db.SaveChangesAsync();

                db.ThanhToanDons.Add(new ThanhToanDon
                {
                    MaThanhToan = Guid.NewGuid().ToString("N"),
                    DonDatSanId = order.Id,
                    NguoiThanhToanId = customer.Id,
                    GiaoDichViId = ledger.Id,
                    PhuongThuc = "VI",
                    MucDich = "THANH_TOAN",
                    SoTien = item.Price,
                    KhoaChongLap = payKey,
                    TrangThai = "THANH_CONG",
                    NgayTao = now,
                    NgayThanhToan = now
                });
                await db.SaveChangesAsync();
                walletPaidTotal += item.Price;
            }

            existingKeys.Add(item.Key);
            createdOrderIds.Add(order.Id);
            affectedCourts.Add(item.TargetCourt.Id);

            // Track newly created slot in memory so subsequent dates on same court stay accurate
            ctx.Bookings.Add(detail);
            detail.DonDatSan = order;
        }

        await tx.CommitAsync();

        if (updates is not null)
        {
            foreach (var cId in affectedCourts)
                await updates.Calendar(cId);
        }

        if (notifications is not null && targetCustomerId > 0 && createdOrderIds.Count > 0)
        {
            summaryTitle = payByWallet
                ? $"Xác nhận chuỗi lịch cố định #{maNhom}"
                : $"Tạo chuỗi lịch cố định #{maNhom}";
            summaryBody = payByWallet
                ? $"Đã tạo và thanh toán {createdOrderIds.Count} buổi cố định tại {court.TenSan} ({input.StartDate:dd/MM/yyyy}–{input.EndDate:dd/MM/yyyy}), tổng {walletPaidTotal:N0} đ."
                : $"Đã giữ chỗ {createdOrderIds.Count} buổi tại {court.TenSan} ({input.StartDate:dd/MM/yyyy}–{input.EndDate:dd/MM/yyyy}). Vui lòng thanh toán trước {seriesHoldExpiry:HH:mm dd/MM/yyyy}.";

            await notifications.TaoThongBaoAsync(
                targetCustomerId,
                summaryTitle,
                summaryBody,
                payByWallet ? NotificationTypes.XacNhan : NotificationTypes.DatSan,
                $"/LichCoDinh/Details?maNhom={Uri.EscapeDataString(maNhom)}",
                $"NOTIF:RECURRING_CREATED:{maNhom}",
                facilityId,
                "LICH_DAT_CO_DINH");
        }

        return new RecurringCreateResult
        {
            MaNhom = maNhom,
            CreatedOrderIds = createdOrderIds,
            CreatedCount = createdOrderIds.Count,
            SkippedConflictCount = skippedConflict,
            WalletPaidTotal = walletPaidTotal
        };
    }

    public async Task<RecurringCreateResult> GenerateMissingSessionsAsync(long actorUserId, string maNhom, bool isStaffMode)
    {
        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        var createdOrderIds = new List<long>();
        var skippedExisting = 0;
        var skippedConflict = 0;
        var affectedCourts = new HashSet<long>();

        await using var tx = await db.Database.BeginTransactionAsync();
        await AcquireScheduleLockAsync();

        var rules = await db.LichDatCoDinhs
            .Include(r => r.San).ThenInclude(s => s.CoSo)
            .Include(r => r.KhungGio)
            .Include(r => r.NguoiDung)
            .Where(r => r.MaNhom == maNhom && r.TrangThaiKichHoat)
            .OrderBy(r => r.ThuTrongTuan)
            .ToListAsync();

        if (rules.Count == 0)
            throw new BusinessException("Không tìm thấy chuỗi lịch cố định đang kích hoạt.");

        var primaryRule = rules[0];
        if (isStaffMode)
        {
            if (!await access.HasPermission(actorUserId, primaryRule.San.CoSoId, "TAO_DON"))
                throw new FacilityAccessException();
        }
        else if (primaryRule.NguoiDungId != actorUserId)
        {
            throw new FacilityAccessException();
        }

        var coSoLocked = await db.CoSos
            .FromSqlInterpolated($"SELECT * FROM dbo.Co_So WITH (UPDLOCK, HOLDLOCK) WHERE id = {primaryRule.San.CoSoId}")
            .SingleAsync();
        var sanLocked = await db.Sans
            .FromSqlInterpolated($"SELECT * FROM dbo.San WITH (UPDLOCK, HOLDLOCK) WHERE id = {primaryRule.SanId}")
            .SingleAsync();

        if (coSoLocked.TrangThaiDuyet != "DA_DUYET" || !coSoLocked.DangHoatDong || !sanLocked.DangHoatDong || sanLocked.DangBaoTri)
            throw new BusinessException("Cơ sở chưa được duyệt, đang khóa hoặc sân đang bảo trì.");

        var now = await ServerNowAsync();
        var today = DateOnly.FromDateTime(now);
        var minDate = rules.Min(r => r.NgayBatDau);
        var maxDate = rules.Max(r => r.NgayKetThuc);
        if (minDate < today) minDate = today;

        if (maxDate < minDate)
        {
            await tx.CommitAsync();
            return new RecurringCreateResult { MaNhom = maNhom };
        }

        var ctx = await LoadFacilityScheduleContextAsync(primaryRule.San.CoSoId, minDate, maxDate, now, today);
        if (!ctx.HasValidPolicy || ctx.PolicyId is null)
            throw new BusinessException("Cơ sở chưa cấu hình chính sách đổi/hủy hợp lệ.");

        var existingSlots = await db.ChiTietDatSans.AsNoTracking()
            .Where(c => c.TrangThaiSlot != "HET_HAN"
                && c.TrangThaiSlot != "DA_HUY"
                && (c.TrangThaiSlot != "GIU_CHO" || (c.DonDatSan.ThoiGianHetHanGiuCho.HasValue && c.DonDatSan.ThoiGianHetHanGiuCho.Value > now))
                && (c.MaNhomCoDinh == maNhom || (c.LichDatCoDinhId.HasValue && rules.Select(r => r.Id).Contains(c.LichDatCoDinhId.Value))))
            .Select(c => new { c.LichDatCoDinhId, c.NgaySuDung, c.TrangThaiSlot, c.KhoaChongLap })
            .ToListAsync();

        var existingKeySet = existingSlots
            .Where(x => !string.IsNullOrEmpty(x.KhoaChongLap))
            .Select(x => x.KhoaChongLap!)
            .ToHashSet(StringComparer.Ordinal);
        var existingDateSet = existingSlots
            .Select(x => x.NgaySuDung)
            .ToHashSet();

        long? staffMemberId = null;
        if (isStaffMode && await db.ThanhVienCoSos.AnyAsync(m => m.CoSoId == primaryRule.San.CoSoId && m.NguoiDungId == actorUserId && m.TrangThaiHoatDong))
            staffMemberId = actorUserId;

        var toCreate = new List<(LichDatCoDinh Rule, DateOnly Date, decimal Price, decimal Deposit, long BangGiaId, string Key)>();
        foreach (var rule in rules)
        {
            var startFrom = rule.NgayBatDau < today ? today : rule.NgayBatDau;
            for (var d = startFrom; d <= rule.NgayKetThuc; d = d.AddDays(1))
            {
                if (VietnamTime.Weekday(d) != rule.ThuTrongTuan)
                    continue;

                var key = BuildSessionKey(rule.Id, d, rule.GioBatDau);
                if (existingKeySet.Contains(key) || existingDateSet.Contains(d))
                {
                    skippedExisting++;
                    continue;
                }

                var eval = EvaluateSlot(ctx, rule.San, rule.KhungGio, d, now);
                if (eval.Status != "HOP_LE" || !eval.BangGiaId.HasValue || !eval.Price.HasValue || !eval.Deposit.HasValue)
                {
                    skippedConflict++;
                    continue;
                }

                toCreate.Add((rule, d, eval.Price.Value, eval.Deposit.Value, eval.BangGiaId.Value, key));
                existingKeySet.Add(key);
                existingDateSet.Add(d);
            }
        }

        if (toCreate.Count > 0)
        {
            var seriesHoldExpiry = now.AddMinutes(ComputeSeriesHoldMinutes(toCreate.Count));
            foreach (var item in toCreate)
            {
                var order = new DonDatSan
                {
                    MaDatSan = Guid.NewGuid().ToString("N")[..30].ToUpperInvariant(),
                    NguoiDungId = item.Rule.NguoiDungId,
                    CoSoId = item.Rule.San.CoSoId,
                    NhanVienTaoId = staffMemberId,
                    NguonDat = isStaffMode ? "TAI_QUAY" : "APP",
                    TrangThai = "CHO_THANH_TOAN",
                    MaQrCheckin = Guid.NewGuid().ToString("D").ToUpperInvariant(),
                    ThoiGianHetHanGiuCho = seriesHoldExpiry,
                    GhiChu = string.IsNullOrWhiteSpace(item.Rule.GhiChu) ? $"Lịch cố định {maNhom}" : $"[{maNhom}] {item.Rule.GhiChu}",
                    TenKhachHang = item.Rule.NguoiDung.HoVaTen,
                    SdtKhachHang = item.Rule.NguoiDung.SoDienThoai,
                    TongTienSan = item.Price,
                    TongTienDichVu = 0m,
                    TongPhiPhat = 0m,
                    TienGiamGia = 0m,
                    TienCocYeuCau = Math.Min(item.Price, item.Deposit),
                    NgayTao = now,
                    NgayCapNhat = now
                };
                db.DonDatSans.Add(order);
                await db.SaveChangesAsync();

                var detail = new ChiTietDatSan
                {
                    DonDatSanId = order.Id,
                    SanId = item.Rule.SanId,
                    NgaySuDung = item.Date,
                    GioBatDau = item.Rule.GioBatDau,
                    GioKetThuc = item.Rule.GioKetThuc,
                    GiaThue = item.Price,
                    TrangThaiSlot = "GIU_CHO",
                    KhungGioId = item.Rule.KhungGioId,
                    BangGiaId = item.BangGiaId,
                    LichDatCoDinhId = item.Rule.Id,
                    ChinhSachHuyDoiId = ctx.PolicyId.Value,
                    KhoaChongLap = item.Key,
                    MaNhomCoDinh = maNhom,
                    NgayTao = now,
                    NgayCapNhat = now
                };
                db.ChiTietDatSans.Add(detail);
                await db.SaveChangesAsync();

                createdOrderIds.Add(order.Id);
                affectedCourts.Add(item.Rule.SanId);
            }
        }

        await tx.CommitAsync();

        if (updates is not null)
        {
            foreach (var cId in affectedCourts)
                await updates.Calendar(cId);
        }

        return new RecurringCreateResult
        {
            MaNhom = maNhom,
            CreatedOrderIds = createdOrderIds,
            CreatedCount = createdOrderIds.Count,
            SkippedExistingCount = skippedExisting,
            SkippedConflictCount = skippedConflict
        };
    }

    public async Task<(int PaidCount, decimal TotalPaid)> PaySeriesDepositByWalletAsync(long actorUserId, string maNhom)
    {
        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        var affectedCourts = new HashSet<long>();
        var paidOrders = new List<long>();
        decimal totalPaid = 0m;
        long facilityId = 0;

        await using var tx = await db.Database.BeginTransactionAsync();
        await AcquireScheduleLockAsync();

        var rules = await db.LichDatCoDinhs
            .Include(r => r.San).ThenInclude(s => s.CoSo)
            .Where(r => r.MaNhom == maNhom && r.TrangThaiKichHoat)
            .ToListAsync();
        if (rules.Count == 0)
            throw new BusinessException("Không tìm thấy chuỗi lịch cố định đang kích hoạt.");

        var first = rules[0];
        if (first.NguoiDungId != actorUserId)
            throw new FacilityAccessException();

        var coSo = await db.CoSos
            .FromSqlInterpolated($"SELECT * FROM dbo.Co_So WITH (UPDLOCK, HOLDLOCK) WHERE id = {first.San.CoSoId}")
            .SingleAsync();
        if (coSo.TrangThaiDuyet != "DA_DUYET" || !coSo.DangHoatDong)
            throw new BusinessException("Cơ sở hiện không còn hoạt động.");
        facilityId = coSo.Id;

        var now = await ServerNowAsync();
        var orders = await db.DonDatSans
            .Include(d => d.ChiTietDatSans)
            .Include(d => d.ThanhToanDons).ThenInclude(p => p.HoanTiens)
            .Where(d => d.NguoiDungId == actorUserId && d.TrangThai == "CHO_THANH_TOAN" &&
                d.ChiTietDatSans.Any(c => c.MaNhomCoDinh == maNhom && c.TrangThaiSlot == "GIU_CHO"))
            .OrderBy(d => d.Id)
            .ToListAsync();

        var eligible = new List<(DonDatSan Order, ChiTietDatSan Slot, decimal DepositAmount, string Purpose)>();
        foreach (var o in orders)
        {
            if (!o.ThoiGianHetHanGiuCho.HasValue || o.ThoiGianHetHanGiuCho.Value <= now)
                continue;
            var slot = o.ChiTietDatSans.FirstOrDefault(c => c.TrangThaiSlot == "GIU_CHO");
            if (slot is null || VietnamTime.Start(slot.NgaySuDung, slot.GioBatDau) <= now)
                continue;

            var paid = OrderFinance.ComputeRefundablePaid(o.ThanhToanDons);
            var totalDue = o.TongTienPhaiTra ?? 0m;
            var remaining = Math.Max(0m, totalDue - paid);
            if (remaining <= 0)
                continue;

            var depositDue = o.TienCocYeuCau > paid
                ? Math.Min(remaining, o.TienCocYeuCau - paid)
                : remaining;
            if (depositDue <= 0)
                depositDue = remaining;

            var purpose = depositDue >= remaining ? "THANH_TOAN" : "COC";
            eligible.Add((o, slot, depositDue, purpose));
        }

        if (eligible.Count == 0)
            throw new BusinessException("Không còn đơn giữ chỗ nào còn hạn để thanh toán cọc.");

        var requiredTotal = eligible.Sum(e => e.DepositAmount);
        var lockedWallet = await walletService.LockOrCreateWalletAsync(actorUserId, now);
        if (lockedWallet.TrangThai != "HOAT_DONG")
            throw new BusinessException("Ví đang bị khóa, không thể thanh toán.");
        if (lockedWallet.SoDuKhaDung < requiredTotal)
            throw new InsufficientWalletBalanceException(lockedWallet.SoDuKhaDung, requiredTotal);

        foreach (var item in eligible)
        {
            var key = $"RECURRING_DEP:{item.Order.Id}:{maNhom}";
            if (await db.ThanhToanDons.AnyAsync(p => p.KhoaChongLap == key))
                continue;

            var ledger = WalletService.CreateLedgerEntry(
                lockedWallet,
                "CHI_TRA",
                item.DepositAmount,
                key,
                $"Thanh toán cọc chuỗi {maNhom} — đơn {item.Order.MaDatSan}",
                now);
            db.GiaoDichVis.Add(ledger);
            await db.SaveChangesAsync();

            db.ThanhToanDons.Add(new ThanhToanDon
            {
                MaThanhToan = Guid.NewGuid().ToString("N"),
                DonDatSanId = item.Order.Id,
                NguoiThanhToanId = actorUserId,
                GiaoDichViId = ledger.Id,
                PhuongThuc = "VI",
                MucDich = item.Purpose,
                SoTien = item.DepositAmount,
                KhoaChongLap = key,
                TrangThai = "THANH_CONG",
                NgayTao = now,
                NgayThanhToan = now
            });

            item.Order.TrangThai = "DA_XAC_NHAN";
            item.Order.ThoiGianHetHanGiuCho = null;
            item.Order.NgayCapNhat = now;
            item.Slot.TrangThaiSlot = "DA_XAC_NHAN";
            item.Slot.NgayCapNhat = now;
            await db.SaveChangesAsync();

            totalPaid += item.DepositAmount;
            paidOrders.Add(item.Order.Id);
            affectedCourts.Add(item.Slot.SanId);
        }

        await tx.CommitAsync();

        if (updates is not null)
        {
            foreach (var cId in affectedCourts)
                await updates.Calendar(cId);
            foreach (var oId in paidOrders)
                await updates.PaymentChanged(oId, actorUserId);
        }

        if (notifications is not null && paidOrders.Count > 0)
        {
            await notifications.TaoThongBaoAsync(
                actorUserId,
                $"Thanh toán cọc chuỗi #{maNhom}",
                $"Đã thanh toán cọc {totalPaid:N0} đ bằng Ví cho {paidOrders.Count} buổi trong chuỗi {maNhom}. Toàn bộ buổi đã xác nhận.",
                NotificationTypes.XacNhan,
                $"/LichCoDinh/Details?maNhom={Uri.EscapeDataString(maNhom)}",
                $"NOTIF:RECURRING_DEP:{maNhom}:{string.Join(",", paidOrders)}",
                facilityId,
                "LICH_DAT_CO_DINH");
        }

        return (paidOrders.Count, totalPaid);
    }

    public async Task<List<RecurringSeriesSummaryVM>> ListForCustomerAsync(long userId)
    {
        var rules = await db.LichDatCoDinhs.AsNoTracking()
            .Include(r => r.San).ThenInclude(s => s.CoSo)
            .Include(r => r.NguoiDung)
            .Where(r => r.NguoiDungId == userId && r.MaNhom != null)
            .OrderByDescending(r => r.Id)
            .ToListAsync();

        return await BuildSeriesSummariesAsync(rules);
    }

    public async Task<List<RecurringSeriesSummaryVM>> ListForFacilityAsync(long staffUserId, long facilityId)
    {
        if (!await access.HasOperationalPermission(staffUserId, facilityId, "XEM_LICH"))
            throw new FacilityAccessException();

        var rules = await db.LichDatCoDinhs.AsNoTracking()
            .Include(r => r.San).ThenInclude(s => s.CoSo)
            .Include(r => r.NguoiDung)
            .Where(r => r.San.CoSoId == facilityId && r.MaNhom != null)
            .OrderByDescending(r => r.Id)
            .ToListAsync();

        return await BuildSeriesSummariesAsync(rules);
    }

    public async Task<RecurringSeriesDetailsVM> GetSeriesDetailsAsync(long actorUserId, string maNhom, bool isStaffMode)
    {
        var rules = await db.LichDatCoDinhs.AsNoTracking()
            .Include(r => r.San).ThenInclude(s => s.CoSo)
            .Include(r => r.NguoiDung)
            .Where(r => r.MaNhom == maNhom)
            .OrderBy(r => r.ThuTrongTuan)
            .ToListAsync();

        if (rules.Count == 0)
            throw new BusinessException("Không tìm thấy chuỗi lịch cố định.");

        var first = rules[0];
        if (isStaffMode)
        {
            if (!await access.HasOperationalPermission(actorUserId, first.San.CoSoId, "XEM_LICH"))
                throw new FacilityAccessException();
        }
        else if (first.NguoiDungId != actorUserId)
        {
            throw new FacilityAccessException();
        }

        var slots = await db.ChiTietDatSans.AsNoTracking()
            .Include(c => c.San)
            .Include(c => c.DonDatSan).ThenInclude(d => d.ThanhToanDons).ThenInclude(p => p.HoanTiens)
            .Where(c => c.MaNhomCoDinh == maNhom)
            .OrderBy(c => c.NgaySuDung)
            .ThenBy(c => c.GioBatDau)
            .ToListAsync();

        var now = await ServerNowAsync();
        var sessions = new List<RecurringSeriesSessionVM>();
        int pendingDepositCount = 0;
        decimal pendingDepositTotal = 0m;
        DateTime? seriesHoldExpiry = null;
        bool hasExpiredSessions = false;

        foreach (var s in slots)
        {
            var paid = OrderFinance.ComputeRefundablePaid(s.DonDatSan.ThanhToanDons);
            var isExpired = s.DonDatSan.TrangThai == "HET_HAN"
                || (s.DonDatSan.TrangThai == "CHO_THANH_TOAN" && (!s.DonDatSan.ThoiGianHetHanGiuCho.HasValue || s.DonDatSan.ThoiGianHetHanGiuCho.Value <= now));
            if (isExpired)
                hasExpiredSessions = true;

            var canCancel = s.DonDatSan.TrangThai is ("CHO_THANH_TOAN" or "DA_XAC_NHAN")
                && s.TrangThaiSlot is not ("DA_DOI" or "DA_HUY")
                && VietnamTime.Start(s.NgaySuDung, s.GioBatDau) > now;

            if (s.DonDatSan.TrangThai == "CHO_THANH_TOAN" && !isExpired && VietnamTime.Start(s.NgaySuDung, s.GioBatDau) > now)
            {
                var totalDue = s.DonDatSan.TongTienPhaiTra ?? 0m;
                var remaining = Math.Max(0m, totalDue - paid);
                var depNeeded = s.DonDatSan.TienCocYeuCau > paid
                    ? Math.Min(remaining, s.DonDatSan.TienCocYeuCau - paid)
                    : remaining;
                if (depNeeded > 0)
                {
                    pendingDepositCount++;
                    pendingDepositTotal += depNeeded;
                    if (!seriesHoldExpiry.HasValue || (s.DonDatSan.ThoiGianHetHanGiuCho.HasValue && s.DonDatSan.ThoiGianHetHanGiuCho.Value < seriesHoldExpiry.Value))
                        seriesHoldExpiry = s.DonDatSan.ThoiGianHetHanGiuCho;
                }
            }

            sessions.Add(new RecurringSeriesSessionVM
            {
                OrderId = s.DonDatSanId,
                MaDatSan = s.DonDatSan.MaDatSan,
                LichDatCoDinhId = s.LichDatCoDinhId,
                NgaySuDung = s.NgaySuDung,
                GioBatDau = s.GioBatDau,
                GioKetThuc = s.GioKetThuc,
                TenSan = s.San.TenSan,
                TrangThaiDon = s.DonDatSan.TrangThai,
                TrangThaiSlot = s.TrangThaiSlot,
                TongTienPhaiTra = s.DonDatSan.TongTienPhaiTra ?? 0m,
                TienCocYeuCau = s.DonDatSan.TienCocYeuCau,
                DaThanhToan = paid,
                ThoiGianHetHanGiuCho = s.DonDatSan.ThoiGianHetHanGiuCho,
                IsHoldExpired = isExpired,
                IsAlternateSlot = s.LichDatCoDinhId == null,
                CanCancel = canCancel,
                KhoaChongLap = s.KhoaChongLap
            });
        }

        var wallet = await walletService.GetOrCreateWallet(first.NguoiDungId);
        var cancelPreview = await PreviewCancelSeriesAsync(actorUserId, maNhom, isStaffMode);

        var canGenerateMissing = !isStaffMode || await access.HasOperationalPermission(actorUserId, first.San.CoSoId, "TAO_DON");
        var canCancelSeries = !isStaffMode || await access.HasOperationalPermission(actorUserId, first.San.CoSoId, "DOI_HUY_DON");

        return new RecurringSeriesDetailsVM
        {
            Summary = new RecurringSeriesSummaryVM
            {
                MaNhom = maNhom,
                CoSoId = first.San.CoSoId,
                TenCoSo = first.San.CoSo.TenCoSo,
                TenSan = first.San.TenSan,
                TenKhachHang = first.NguoiDung.HoVaTen,
                SdtKhachHang = first.NguoiDung.SoDienThoai,
                DaysOfWeek = rules.Select(r => r.ThuTrongTuan).Distinct().OrderBy(x => x).ToList(),
                GioBatDau = first.GioBatDau,
                GioKetThuc = first.GioKetThuc,
                NgayBatDau = rules.Min(r => r.NgayBatDau),
                NgayKetThuc = rules.Max(r => r.NgayKetThuc),
                DangKichHoat = rules.Any(r => r.TrangThaiKichHoat),
                TongSoDon = sessions.Count,
                SoDonHoatDong = sessions.Count(s => s.TrangThaiDon is "CHO_THANH_TOAN" or "DA_XAC_NHAN" or "DANG_SU_DUNG"),
                NgayTao = first.NgayTao
            },
            IsStaffView = isStaffMode,
            CanGenerateMissing = canGenerateMissing,
            CanCancelSeries = canCancelSeries,
            WalletBalance = wallet.SoDuKhaDung,
            PendingDepositOrderCount = pendingDepositCount,
            PendingDepositTotal = pendingDepositTotal,
            SeriesHoldExpiresAt = seriesHoldExpiry,
            HasExpiredSessions = hasExpiredSessions,
            ServerNow = now,
            CancelPreview = cancelPreview,
            Sessions = sessions
        };
    }

    public async Task<RecurringCancelSeriesPreviewVM> PreviewCancelSeriesAsync(long actorUserId, string maNhom, bool isStaffMode)
    {
        var rules = await db.LichDatCoDinhs.AsNoTracking()
            .Include(r => r.San)
            .Where(r => r.MaNhom == maNhom)
            .ToListAsync();
        if (rules.Count == 0)
            throw new BusinessException("Không tìm thấy chuỗi lịch cố định.");

        var first = rules[0];
        if (isStaffMode)
        {
            if (!await access.HasOperationalPermission(actorUserId, first.San.CoSoId, "XEM_LICH"))
                throw new FacilityAccessException();
        }
        else if (first.NguoiDungId != actorUserId)
        {
            throw new FacilityAccessException();
        }

        var now = await ServerNowAsync();
        var orders = await db.DonDatSans.AsNoTracking()
            .Include(d => d.ChiTietDatSans).ThenInclude(c => c.ChinhSachHuyDoi).ThenInclude(p => p.MucPhiHuyDois)
            .Include(d => d.ChiTietDatSans).ThenInclude(c => c.YeuCauDoiLichChiTietDatSanCu)
            .Include(d => d.ThanhToanDons).ThenInclude(p => p.HoanTiens)
            .Where(d => d.ChiTietDatSans.Any(c => c.MaNhomCoDinh == maNhom))
            .ToListAsync();

        int count = 0;
        decimal totalPaid = 0m, totalPenalty = 0m, totalRefund = 0m;
        foreach (var order in orders)
        {
            if (order.TrangThai is not ("CHO_THANH_TOAN" or "DA_XAC_NHAN"))
                continue;
            var activeSlot = order.ChiTietDatSans.FirstOrDefault(c => c.TrangThaiSlot is not ("DA_DOI" or "DA_HUY"));
            if (activeSlot is null || VietnamTime.Start(activeSlot.NgaySuDung, activeSlot.GioBatDau) <= now)
                continue;

            var netPaid = OrderFinance.ComputeRefundablePaid(order.ThanhToanDons);
            var (penalty, refund) = refundService.PreviewOrderCancel(order, activeSlot, now, netPaid);
            count++;
            totalPaid += netPaid;
            totalPenalty += penalty;
            totalRefund += refund;
        }

        return new RecurringCancelSeriesPreviewVM
        {
            MaNhom = maNhom,
            CancellableCount = count,
            TotalPaid = totalPaid,
            TotalPenalty = totalPenalty,
            TotalRefund = totalRefund,
            WillRefundToWallet = first.NguoiDungId > 0
        };
    }

    public async Task<(int CancelledCount, decimal TotalRefund, decimal TotalPenalty)> CancelSeriesAsync(long actorUserId, string maNhom, string reason, bool isStaffMode)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000)
            throw new BusinessException("Vui lòng nhập lý do hủy chuỗi hợp lệ.");

        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        var affectedCourts = new HashSet<long>();
        var cancelledOrders = new List<(long OrderId, long? CustomerId)>();
        decimal totalRefund = 0m;
        decimal totalPenalty = 0m;
        long? notifyUserId = null;

        await using var tx = await db.Database.BeginTransactionAsync();
        await AcquireScheduleLockAsync();

        var rules = await db.LichDatCoDinhs
            .Include(r => r.San)
            .Where(r => r.MaNhom == maNhom)
            .ToListAsync();
        if (rules.Count == 0)
            throw new BusinessException("Không tìm thấy chuỗi lịch cố định.");

        var first = rules[0];
        var isOwner = first.NguoiDungId == actorUserId && !isStaffMode;
        if (!isOwner)
        {
            if (!await access.HasOperationalPermission(actorUserId, first.San.CoSoId, "DOI_HUY_DON"))
                throw new FacilityAccessException();
        }
        notifyUserId = first.NguoiDungId;

        var now = await ServerNowAsync();
        foreach (var r in rules.Where(x => x.TrangThaiKichHoat))
        {
            r.TrangThaiKichHoat = false;
            r.NgayCapNhat = now;
        }

        var orders = await db.DonDatSans
            .Include(d => d.ChiTietDatSans).ThenInclude(c => c.ChinhSachHuyDoi).ThenInclude(p => p.MucPhiHuyDois)
            .Include(d => d.ChiTietDatSans).ThenInclude(c => c.YeuCauDoiLichChiTietDatSanCu)
            .Include(d => d.ThanhToanDons)
            .Where(d => d.ChiTietDatSans.Any(c => c.MaNhomCoDinh == maNhom))
            .OrderBy(d => d.Id)
            .ToListAsync();

        var trimmedReason = reason.Trim();
        foreach (var order in orders)
        {
            if (order.TrangThai is not ("CHO_THANH_TOAN" or "DA_XAC_NHAN"))
                continue;
            var activeSlots = order.ChiTietDatSans.Where(c => c.TrangThaiSlot is not ("DA_DOI" or "DA_HUY")).ToList();
            if (activeSlots.Count == 0 || activeSlots.Any(c => VietnamTime.Start(c.NgaySuDung, c.GioBatDau) <= now))
                continue;

            var (courts, penalty, refund) = await refundService.CancelOrderInLockedTxAsync(
                actorUserId,
                order.NguoiDungId == actorUserId,
                order,
                trimmedReason,
                now);

            foreach (var c in courts) affectedCourts.Add(c);
            totalPenalty += penalty;
            totalRefund += refund;
            cancelledOrders.Add((order.Id, order.NguoiDungId));
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();

        if (updates is not null)
        {
            foreach (var courtId in affectedCourts)
                await updates.Calendar(courtId);
            foreach (var (orderId, custId) in cancelledOrders)
                await updates.PaymentChanged(orderId, custId);
        }

        if (notifications is not null && notifyUserId.HasValue && cancelledOrders.Count > 0)
        {
            await notifications.TaoThongBaoAsync(
                notifyUserId.Value,
                $"Hủy chuỗi lịch cố định #{maNhom}",
                $"Đã hủy {cancelledOrders.Count} buổi thuộc chuỗi {maNhom}. Tổng hoàn về ví: {totalRefund:N0} đ · Tổng phí phạt: {totalPenalty:N0} đ.",
                NotificationTypes.HuyDon,
                $"/LichCoDinh/Details?maNhom={Uri.EscapeDataString(maNhom)}",
                $"NOTIF:RECURRING_CANCELLED:{maNhom}",
                first.San.CoSoId,
                "LICH_DAT_CO_DINH");
        }

        return (cancelledOrders.Count, totalRefund, totalPenalty);
    }

    private async Task<List<RecurringSeriesSummaryVM>> BuildSeriesSummariesAsync(List<LichDatCoDinh> rules)
    {
        var groups = rules.GroupBy(r => r.MaNhom!).ToList();
        var maNhoms = groups.Select(g => g.Key).ToList();
        var orderStats = await db.ChiTietDatSans.AsNoTracking()
            .Where(c => c.MaNhomCoDinh != null && maNhoms.Contains(c.MaNhomCoDinh))
            .Select(c => new { c.MaNhomCoDinh, c.DonDatSan.TrangThai })
            .ToListAsync();

        return groups.Select(g =>
        {
            var first = g.First();
            var stats = orderStats.Where(s => s.MaNhomCoDinh == g.Key).ToList();
            return new RecurringSeriesSummaryVM
            {
                MaNhom = g.Key,
                CoSoId = first.San.CoSoId,
                TenCoSo = first.San.CoSo.TenCoSo,
                TenSan = first.San.TenSan,
                TenKhachHang = first.NguoiDung.HoVaTen,
                SdtKhachHang = first.NguoiDung.SoDienThoai,
                DaysOfWeek = g.Select(x => x.ThuTrongTuan).Distinct().OrderBy(x => x).ToList(),
                GioBatDau = first.GioBatDau,
                GioKetThuc = first.GioKetThuc,
                NgayBatDau = g.Min(x => x.NgayBatDau),
                NgayKetThuc = g.Max(x => x.NgayKetThuc),
                DangKichHoat = g.Any(x => x.TrangThaiKichHoat),
                TongSoDon = stats.Count,
                SoDonHoatDong = stats.Count(s => s.TrangThai is "CHO_THANH_TOAN" or "DA_XAC_NHAN" or "DANG_SU_DUNG"),
                NgayTao = first.NgayTao
            };
        }).ToList();
    }

    private async Task<NguoiDung> ResolveCustomerAsync(long actorUserId, string? customerPhone, bool isStaffMode)
    {
        if (!isStaffMode)
        {
            return await db.NguoiDungs.AsNoTracking()
                .SingleOrDefaultAsync(u => u.Id == actorUserId && u.TrangThai)
                ?? throw new FacilityAccessException();
        }

        var phone = customerPhone?.Trim();
        if (string.IsNullOrWhiteSpace(phone))
            throw new BusinessException("Vui lòng nhập số điện thoại khách hàng đã đăng ký tài khoản.");

        return await db.NguoiDungs.AsNoTracking()
            .SingleOrDefaultAsync(u => u.SoDienThoai == phone && u.TrangThai)
            ?? throw new BusinessException($"Không tìm thấy tài khoản đang hoạt động khớp SĐT '{phone}'. Lịch cố định yêu cầu gắn tài khoản khách hàng.");
    }

    private Task AcquireScheduleLockAsync() =>
        db.Database.ExecuteSqlRawAsync(
            "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'QLSB:LICH_SAN',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=10000; IF @r<0 THROW 51305,N'Lịch đang được thao tác, hãy thử lại.',1;");

    private static List<int> NormalizeDays(IEnumerable<int>? days) =>
        (days ?? []).Where(d => d is >= 1 and <= 7).Distinct().OrderBy(d => d).ToList();

    private static string? ValidateDateRangeAndDays(DateOnly startDate, DateOnly endDate, DateOnly today, List<int> days)
    {
        if (days.Count == 0)
            return "Vui lòng chọn ít nhất một thứ trong tuần.";
        if (startDate == default || endDate == default)
            return "Vui lòng chọn ngày bắt đầu và ngày kết thúc.";
        if (startDate < today)
            return "Ngày bắt đầu phải từ hôm nay trở đi.";
        if (startDate > endDate)
            return "Ngày bắt đầu phải nhỏ hơn hoặc bằng ngày kết thúc.";
        if (endDate.DayNumber - startDate.DayNumber > MaxRangeDays)
            return $"Khoảng ngày đặt lịch cố định tối đa {MaxRangeDays} ngày.";
        return null;
    }

    private static List<DateOnly> EnumerateCandidateDates(DateOnly start, DateOnly end, List<int> days)
    {
        var set = days.ToHashSet();
        var list = new List<DateOnly>();
        for (var d = start; d <= end; d = d.AddDays(1))
        {
            if (set.Contains(VietnamTime.Weekday(d)))
                list.Add(d);
        }
        return list;
    }

    private async Task<ScheduleContext> LoadFacilityScheduleContextAsync(long facilityId, DateOnly startDate, DateOnly endDate, DateTime now, DateOnly today)
    {
        var coSo = await db.CoSos.AsNoTracking().SingleAsync(c => c.Id == facilityId);
        var courts = await db.Sans.AsNoTracking()
            .Include(s => s.LoaiSan).ThenInclude(t => t.MonTheThao)
            .Where(s => s.CoSoId == facilityId && s.DangHoatDong && !s.DangBaoTri && s.LoaiSan.MonTheThao.TrangThai)
            .OrderBy(s => s.TenSan)
            .ToListAsync();
        var slots = await db.KhungGioMacDinhs.AsNoTracking()
            .Where(k => k.CoSoId == facilityId)
            .OrderBy(k => k.GioBatDau)
            .ToListAsync();
        var hours = await db.LichHoatDongCoSos.AsNoTracking()
            .Where(h => h.CoSoId == facilityId)
            .ToListAsync();
        var prices = await db.BangGia.AsNoTracking()
            .Where(p => p.San.CoSoId == facilityId && p.DangApDung &&
                p.NgayHieuLucTu <= endDate && (p.NgayHieuLucDen == null || p.NgayHieuLucDen >= startDate))
            .ToListAsync();

        var policy = await db.ChinhSachHuyDois.AsNoTracking()
            .Include(p => p.MucPhiHuyDois)
            .Where(p => p.CoSoId == facilityId && p.NgayHieuLucTu <= today && (p.NgayHieuLucDen == null || p.NgayHieuLucDen >= today))
            .OrderByDescending(p => p.NgayHieuLucTu)
            .FirstOrDefaultAsync();

        bool hasValidPolicy = false;
        if (policy is not null)
        {
            try
            {
                FacilityService.ValidateFees(policy.MucPhiHuyDois.Select(f => new FeeForm
                {
                    From = f.SoGioTuTruocTran,
                    Until = f.SoGioDenTruocTran,
                    CancelPercent = f.TiLePhiHuy,
                    ChangePercent = f.TiLePhiDoi
                }).ToList());
                hasValidPolicy = true;
            }
            catch (BusinessException) { }
        }

        var bookings = await db.ChiTietDatSans.AsNoTracking()
            .Include(c => c.DonDatSan)
            .Where(c => c.San.CoSoId == facilityId && c.NgaySuDung >= startDate && c.NgaySuDung <= endDate &&
                (OccupyingSlotStatuses.Contains(c.TrangThaiSlot) ||
                (c.TrangThaiSlot == "GIU_CHO" && c.DonDatSan.ThoiGianHetHanGiuCho > now)))
            .ToListAsync();

        var rangeStartDt = startDate.ToDateTime(TimeOnly.MinValue);
        var rangeEndDt = endDate.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var locks = await db.LichKhoaSans.AsNoTracking()
            .Where(l => l.San.CoSoId == facilityId && l.TrangThai == "DANG_AP_DUNG" &&
                l.BatDauLuc < rangeEndDt && l.KetThucLuc > rangeStartDt)
            .ToListAsync();

        return new ScheduleContext(coSo, courts, slots, hours, prices, bookings, locks, policy?.Id, hasValidPolicy);
    }

    private static SlotEvaluation EvaluateSlot(ScheduleContext ctx, San court, KhungGioMacDinh slot, DateOnly date, DateTime now)
    {
        var thu = VietnamTime.Weekday(date);
        var start = VietnamTime.Start(date, slot.GioBatDau);
        var end = VietnamTime.End(date, slot.GioKetThuc);

        if (start <= now)
            return new("KHONG_HOP_LE", "Khung giờ đã qua thời điểm hiện tại.", null, null, null);
        if (start < now.AddMinutes(MinLeadTimeMinutes))
            return new("KHONG_HOP_LE", $"Quá sát giờ bắt đầu, yêu cầu đặt trước tối thiểu {MinLeadTimeMinutes} phút.", null, null, null);

        var dayHours = ctx.Hours.FirstOrDefault(h => h.ThuTrongTuan == thu);
        var openTime = dayHours?.GioMoCua ?? ctx.CoSo.GioMoCua;
        var closeTime = dayHours?.GioDongCua ?? ctx.CoSo.GioDongCua;
        if (dayHours?.NghiCaNgay == true || slot.GioBatDau < openTime || end > VietnamTime.End(date, closeTime))
            return new("KHONG_HOP_LE", "Ngoài giờ mở cửa hoặc cơ sở nghỉ trong ngày này.", null, null, null);

        var price = ctx.Prices
            .Where(p => p.SanId == court.Id && p.KhungGioId == slot.Id && p.ThuTrongTuan == thu &&
                p.NgayHieuLucTu <= date && (p.NgayHieuLucDen == null || p.NgayHieuLucDen >= date))
            .OrderByDescending(p => p.NgayHieuLucTu)
            .ThenByDescending(p => p.Id)
            .FirstOrDefault();
        if (price is null)
            return new("KHONG_HOP_LE", "Chưa cấu hình bảng giá áp dụng cho ngày/thứ này.", null, null, null);

        var lockMatch = ctx.Locks.FirstOrDefault(l => l.SanId == court.Id && l.BatDauLuc < end && start < l.KetThucLuc);
        if (lockMatch is not null)
        {
            var reason = string.IsNullOrWhiteSpace(lockMatch.LyDo) ? "Sân đang khóa / bảo trì." : $"Khóa sân: {lockMatch.LyDo}";
            return new("XUNG_DOT_KHOA", reason, price.GiaThue, price.TienCocToiThieu, price.Id);
        }

        var booked = ctx.Bookings.FirstOrDefault(b =>
            b.SanId == court.Id && b.NgaySuDung == date &&
            VietnamTime.Start(date, b.GioBatDau) < end && start < VietnamTime.End(date, b.GioKetThuc));
        if (booked is not null)
        {
            var stateText = booked.TrangThaiSlot == "GIU_CHO" ? "đang giữ chỗ" : "đã xác nhận đặt";
            return new("XUNG_DOT_DON", $"Trùng đơn {booked.DonDatSan.MaDatSan} ({stateText}).", price.GiaThue, price.TienCocToiThieu, price.Id);
        }

        return new("HOP_LE", null, price.GiaThue, price.TienCocToiThieu, price.Id);
    }

    private static List<RecurringAlternateOption> FindAlternateOptions(ScheduleContext ctx, long origCourtId, int origSlotId, DateOnly date, DateTime now)
    {
        const int maxAlternates = 15;
        var origCourt = ctx.Courts.FirstOrDefault(c => c.Id == origCourtId);
        var origSlot = ctx.Slots.FirstOrDefault(s => s.Id == origSlotId);
        var origSportId = origCourt?.LoaiSan?.MonTheThaoId;
        var origTypeId = origCourt?.LoaiSanId;
        var origStartMins = origSlot is null ? 0 : origSlot.GioBatDau.Hour * 60 + origSlot.GioBatDau.Minute;

        var candidates = ctx.Courts
            .Where(c => !origSportId.HasValue || c.LoaiSan?.MonTheThaoId == origSportId.Value)
            .SelectMany(c => ctx.Slots.Select(s => (Court: c, Slot: s)))
            .Where(x => !(x.Court.Id == origCourtId && x.Slot.Id == origSlotId))
            .OrderBy(x => x.Slot.Id == origSlotId ? 0 : (x.Court.Id == origCourtId ? 1 : 2))
            .ThenBy(x => origTypeId.HasValue && x.Court.LoaiSanId == origTypeId.Value ? 0 : 1)
            .ThenBy(x => Math.Abs((x.Slot.GioBatDau.Hour * 60 + x.Slot.GioBatDau.Minute) - origStartMins))
            .ThenBy(x => x.Court.TenSan)
            .ThenBy(x => x.Slot.GioBatDau);

        var result = new List<RecurringAlternateOption>();
        foreach (var (c, s) in candidates)
        {
            var eval = EvaluateSlot(ctx, c, s, date, now);
            if (eval.Status == "HOP_LE" && eval.Price.HasValue && eval.Deposit.HasValue)
            {
                result.Add(new RecurringAlternateOption
                {
                    CourtId = c.Id,
                    CourtName = c.TenSan,
                    SlotId = s.Id,
                    Start = s.GioBatDau,
                    End = s.GioKetThuc,
                    Price = eval.Price.Value,
                    Deposit = eval.Deposit.Value
                });
                if (result.Count >= maxAlternates)
                    break;
            }
        }
        return result;
    }

    private int ComputeSeriesHoldMinutes(int sessionCount) =>
        Math.Min(120, Math.Max(30, bookingOptions.Value.HoldMinutes) + Math.Max(0, sessionCount - 1) * 5);

    private static string BuildSessionKey(long ruleId, DateOnly date, TimeOnly start) =>
        $"RECURRING:{ruleId}:{date:yyyyMMdd}:{start:HHmm}";

    private static string BuildAlternateKey(string maNhom, DateOnly date, TimeOnly start) =>
        $"RECURRING:{maNhom}:{date:yyyyMMdd}:ALT:{start:HHmm}";

    private sealed record ScheduleContext(
        CoSo CoSo,
        List<San> Courts,
        List<KhungGioMacDinh> Slots,
        List<LichHoatDongCoSo> Hours,
        List<BangGium> Prices,
        List<ChiTietDatSan> Bookings,
        List<LichKhoaSan> Locks,
        long? PolicyId,
        bool HasValidPolicy);

    private sealed record SlotEvaluation(string Status, string? ConflictReason, decimal? Price, decimal? Deposit, long? BangGiaId);
}

