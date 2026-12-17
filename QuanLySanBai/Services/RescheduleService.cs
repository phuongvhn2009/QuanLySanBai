using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Services;

public class RescheduleService(
    QuanLySanBaiContext db,
    AccessService access,
    WalletService walletService,
    RealtimeUpdates? updates = null,
    INotificationService? notifications = null)
{
    private async Task<DateTime> ServerNowAsync() =>
        await db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync();

    public async Task<ReschedulePreviewVM> GetRescheduleOptions(long actorUserId, long orderId, DateOnly? targetDate = null)
    {
        var order = await db.DonDatSans.AsNoTracking()
            .Include(d => d.CoSo)
            .Include(d => d.ChiTietDatSans).ThenInclude(c => c.San)
            .Include(d => d.ChiTietDatSans).ThenInclude(c => c.ChinhSachHuyDoi).ThenInclude(p => p.MucPhiHuyDois)
            .Include(d => d.ThanhToanDons).ThenInclude(p => p.HoanTiens)
            .SingleOrDefaultAsync(d => d.Id == orderId)
            ?? throw new BusinessException("Không tìm thấy đơn đặt sân.");

        var isOwner = order.NguoiDungId == actorUserId;
        if (!isOwner && !await access.HasOperationalPermission(actorUserId, order.CoSoId, "DOI_HUY_DON"))
            throw new FacilityAccessException();

        var currentSlots = OrderFinance.ActiveSlotsOrdered(order.ChiTietDatSans);
        if (currentSlots.Count == 0)
            throw new BusinessException("Đơn không còn khung giờ có thể đổi.");

        var currentSlot = currentSlots[0];
        var currentLastSlot = currentSlots[^1];
        var slotCount = currentSlots.Count;
        var currentSlotIds = currentSlots.Select(c => c.Id).ToHashSet();
        var currentKhungGioIds = currentSlots.Select(c => c.KhungGioId).ToHashSet();
        var oldTotalPrice = currentSlots.Sum(c => c.GiaThue);

        var now = await ServerNowAsync();
        var today = DateOnly.FromDateTime(now);
        var selectedDate = targetDate ?? currentSlot.NgaySuDung;
        if (selectedDate < today) selectedDate = today;

        var paid = OrderFinance.ComputeRefundablePaid(order.ThanhToanDons);
        var hoursBeforeStart = Math.Max(0m, decimal.Round((decimal)(VietnamTime.Start(currentSlot.NgaySuDung, currentSlot.GioBatDau) - now).TotalHours, 2));

        var isHoldExpired = order.TrangThai == "CHO_THANH_TOAN" && (!order.ThoiGianHetHanGiuCho.HasValue || order.ThoiGianHetHanGiuCho.Value <= now);
        var allowChange = order.TrangThai is ("CHO_THANH_TOAN" or "DA_XAC_NHAN")
            && !isHoldExpired
            && currentSlot.ChinhSachHuyDoi.ChoPhepDoiLich
            && VietnamTime.Start(currentSlot.NgaySuDung, currentSlot.GioBatDau) > now;

        string? disallowReason = null;
        if (!currentSlot.ChinhSachHuyDoi.ChoPhepDoiLich)
            disallowReason = "Chính sách của đơn không cho phép đổi lịch.";
        else if (order.TrangThai is not ("CHO_THANH_TOAN" or "DA_XAC_NHAN"))
            disallowReason = "Chỉ có thể đổi lịch đơn đang chờ thanh toán hoặc đã xác nhận.";
        else if (isHoldExpired)
            disallowReason = "Đơn đã hết hạn giữ chỗ, không thể đổi lịch.";
        else if (VietnamTime.Start(currentSlot.NgaySuDung, currentSlot.GioBatDau) <= now)
            disallowReason = "Đã đến giờ sử dụng, không thể đổi lịch.";

        var tier = OrderFinance.MatchFeeTier(currentSlot.ChinhSachHuyDoi, hoursBeforeStart);

        var feePercent = tier?.TiLePhiDoi ?? 0m;
        var feeAmount = decimal.Round(oldTotalPrice * feePercent / 100m, 2);

        var options = new List<RescheduleSlotOption>();
        if (allowChange)
        {
            var weekday = VietnamTime.Weekday(selectedDate);
            var hours = await db.LichHoatDongCoSos.AsNoTracking()
                .SingleOrDefaultAsync(h => h.CoSoId == order.CoSoId && h.ThuTrongTuan == weekday);

            if (hours?.NghiCaNgay != true)
            {
                var courts = await db.Sans.AsNoTracking()
                    .Where(s => s.CoSoId == order.CoSoId && s.DangHoatDong && !s.DangBaoTri && s.LoaiSan.MonTheThao.TrangThai)
                    .OrderBy(s => s.TenSan)
                    .ToListAsync();
                var slots = await db.KhungGioMacDinhs.AsNoTracking()
                    .Where(k => k.CoSoId == order.CoSoId)
                    .OrderBy(k => k.GioBatDau)
                    .ToListAsync();
                var prices = await db.BangGia.AsNoTracking()
                    .Where(p => p.San.CoSoId == order.CoSoId && p.DangApDung && p.ThuTrongTuan == weekday &&
                        p.NgayHieuLucTu <= selectedDate && (p.NgayHieuLucDen == null || p.NgayHieuLucDen >= selectedDate))
                    .ToListAsync();
                var bookings = await db.ChiTietDatSans.AsNoTracking()
                    .Include(c => c.DonDatSan)
                    .Where(c => c.San.CoSoId == order.CoSoId && c.NgaySuDung == selectedDate &&
                        !currentSlotIds.Contains(c.Id) &&
                        (c.TrangThaiSlot == "DA_XAC_NHAN" || c.TrangThaiSlot == "DA_CHECK_IN" || c.TrangThaiSlot == "HOAN_THANH" || c.TrangThaiSlot == "VANG_MAT" ||
                        (c.TrangThaiSlot == "GIU_CHO" && c.DonDatSan.ThoiGianHetHanGiuCho > now)))
                    .ToListAsync();
                var locks = await db.LichKhoaSans.AsNoTracking()
                    .Where(l => l.San.CoSoId == order.CoSoId && l.TrangThai == "DANG_AP_DUNG" &&
                        l.BatDauLuc < selectedDate.AddDays(1).ToDateTime(TimeOnly.MinValue) &&
                        l.KetThucLuc > selectedDate.ToDateTime(TimeOnly.MinValue))
                    .ToListAsync();

                var openTime = hours?.GioMoCua ?? order.CoSo.GioMoCua;
                var closeTime = VietnamTime.End(selectedDate, hours?.GioDongCua ?? order.CoSo.GioDongCua);

                foreach (var court in courts)
                {
                    for (int i = 0; i <= slots.Count - slotCount; i++)
                    {
                        var run = slots.GetRange(i, slotCount);
                        bool contiguous = true;
                        for (int j = 0; j < run.Count - 1; j++)
                        {
                            if (VietnamTime.End(selectedDate, run[j].GioKetThuc) != VietnamTime.Start(selectedDate, run[j + 1].GioBatDau))
                            {
                                contiguous = false;
                                break;
                            }
                        }
                        if (!contiguous) continue;

                        if (court.Id == currentSlot.SanId
                            && selectedDate == currentSlot.NgaySuDung
                            && run.Select(s => s.Id).ToHashSet().SetEquals(currentKhungGioIds))
                            continue;

                        var start = VietnamTime.Start(selectedDate, run[0].GioBatDau);
                        var end = VietnamTime.End(selectedDate, run[^1].GioKetThuc);
                        if (start <= now || run[0].GioBatDau < openTime || end > closeTime)
                            continue;

                        var runPrices = new List<BangGium>(slotCount);
                        foreach (var s in run)
                        {
                            var p = prices.SingleOrDefault(x => x.SanId == court.Id && x.KhungGioId == s.Id);
                            if (p is null) break;
                            runPrices.Add(p);
                        }
                        if (runPrices.Count != slotCount) continue;

                        var conflict = bookings.Any(b => b.SanId == court.Id && VietnamTime.Start(selectedDate, b.GioBatDau) < end && start < VietnamTime.End(selectedDate, b.GioKetThuc))
                            || locks.Any(l => l.SanId == court.Id && l.BatDauLuc < end && start < l.KetThucLuc);
                        if (conflict) continue;

                        options.Add(new RescheduleSlotOption
                        {
                            CourtId = court.Id,
                            CourtName = court.TenSan,
                            SlotId = run[0].Id,
                            SlotIds = run.Select(s => s.Id).ToList(),
                            Start = run[0].GioBatDau,
                            End = run[^1].GioKetThuc,
                            NewPrice = runPrices.Sum(p => p.GiaThue),
                            NewDeposit = runPrices.Sum(p => p.TienCocToiThieu)
                        });
                    }
                }
            }
        }

        decimal walletBalance = 0m;
        if (order.NguoiDungId.HasValue)
        {
            var w = await walletService.GetOrCreateWallet(order.NguoiDungId.Value);
            walletBalance = w.SoDuKhaDung;
        }

        return new ReschedulePreviewVM
        {
            Order = order,
            CurrentSlot = currentSlot,
            CurrentSlots = currentSlots,
            SelectedDate = selectedDate,
            AvailableSlots = options,
            ChangeFeePercent = feePercent,
            ChangeFeeAmount = feeAmount,
            PaidAmount = paid,
            AllowChange = allowChange,
            DisallowReason = disallowReason,
            WalletBalance = walletBalance
        };
    }

    public async Task ExecuteReschedule(long actorUserId, RescheduleForm form)
    {
        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        long oldCourtId = 0;
        long? notifyUserId = null;
        long rescheduleReqId = 0;
        string orderCode = "";
        string oldSummary = "";
        string newSummary = "";

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync(
            "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'QLSB:LICH_SAN',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=10000; IF @r<0 THROW 51305,N'Lịch đang được thao tác, hãy thử lại.',1;");

        var order = await db.DonDatSans
            .Include(d => d.CoSo)
            .Include(d => d.ChiTietDatSans).ThenInclude(c => c.San)
            .Include(d => d.ChiTietDatSans).ThenInclude(c => c.ChinhSachHuyDoi).ThenInclude(p => p.MucPhiHuyDois)
            .Include(d => d.LichSuDungVoucher).ThenInclude(u => u!.Voucher)
            .Include(d => d.ThanhToanDons).ThenInclude(p => p.HoanTiens)
            .SingleOrDefaultAsync(d => d.Id == form.OrderId)
            ?? throw new BusinessException("Không tìm thấy đơn đặt sân.");

        var now = await ServerNowAsync();
        var isOwner = order.NguoiDungId == actorUserId;
        if (!isOwner)
        {
            if (!await db.NguoiDungs.AsNoTracking().AnyAsync(u => u.Id == actorUserId && u.TrangThai) ||
                !await access.HasOperationalPermission(actorUserId, order.CoSoId, "DOI_HUY_DON"))
                throw new FacilityAccessException();
        }
        else
        {
            var actorUser = await db.NguoiDungs.AsNoTracking().SingleOrDefaultAsync(u => u.Id == actorUserId && u.TrangThai)
                ?? throw new FacilityAccessException();
            if (actorUser.BiKhoaDatSan ||
                (actorUser.KhoaDatSanDen.HasValue && actorUser.KhoaDatSanDen > now) ||
                (actorUser.KhoaDoiLichDen.HasValue && actorUser.KhoaDoiLichDen > now))
                throw new BusinessException("Tài khoản hiện đang bị tạm khóa quyền đặt sân hoặc đổi lịch.");
        }

        if (!string.IsNullOrEmpty(form.Version) && Convert.ToBase64String(order.RowVersion) != form.Version)
            throw new BusinessException("Đơn đã thay đổi. Hãy tải lại trang trước khi đổi lịch.");

        if (order.TrangThai is not ("CHO_THANH_TOAN" or "DA_XAC_NHAN"))
            throw new BusinessException("Chỉ có thể đổi lịch đơn đang chờ thanh toán hoặc đã xác nhận.");

        if (order.TrangThai == "CHO_THANH_TOAN" && (!order.ThoiGianHetHanGiuCho.HasValue || order.ThoiGianHetHanGiuCho.Value <= now))
            throw new BusinessException("Đơn đã hết hạn giữ chỗ, không thể đổi lịch.");

        var oldSlots = OrderFinance.ActiveSlotsOrdered(order.ChiTietDatSans);
        if (oldSlots.Count == 0)
            throw new BusinessException("Đơn không còn khung giờ hợp lệ để đổi.");

        var oldSlot = oldSlots[0];
        if (!oldSlot.ChinhSachHuyDoi.ChoPhepDoiLich)
            throw new BusinessException("Chính sách của đơn không cho phép đổi lịch.");

        if (VietnamTime.Start(oldSlot.NgaySuDung, oldSlot.GioBatDau) <= now)
            throw new BusinessException("Đã đến giờ sử dụng, không thể đổi lịch.");

        var newSlotIds = (form.NewSlotIds is { Count: > 0 } ? form.NewSlotIds : (form.NewSlotId > 0 ? [form.NewSlotId] : []))
            .Where(x => x > 0)
            .Distinct()
            .ToList();
        if (newSlotIds.Count != oldSlots.Count)
            throw new BusinessException($"Vui lòng chọn đúng {oldSlots.Count} khung giờ liên tiếp để đổi lịch.");

        var newCourt = await db.Sans.Include(s => s.LoaiSan).ThenInclude(t => t.MonTheThao)
            .SingleOrDefaultAsync(s => s.Id == form.NewCourtId && s.CoSoId == order.CoSoId && s.DangHoatDong && !s.DangBaoTri && s.LoaiSan.MonTheThao.TrangThai)
            ?? throw new BusinessException("Sân mới không khả dụng hoặc không thuộc cơ sở.");

        var newSlotDefs = await db.KhungGioMacDinhs
            .Where(k => k.CoSoId == order.CoSoId && newSlotIds.Contains(k.Id))
            .OrderBy(k => k.GioBatDau)
            .ToListAsync();
        if (newSlotDefs.Count != newSlotIds.Count)
            throw new BusinessException("Khung giờ mới không hợp lệ.");

        for (int i = 0; i < newSlotDefs.Count - 1; i++)
        {
            if (VietnamTime.End(form.NewDate, newSlotDefs[i].GioKetThuc) != VietnamTime.Start(form.NewDate, newSlotDefs[i + 1].GioBatDau))
                throw new BusinessException("Các khung giờ mới phải liền kề nhau.");
        }

        if (form.NewCourtId == oldSlot.SanId
            && form.NewDate == oldSlot.NgaySuDung
            && newSlotDefs.Select(s => s.Id).ToHashSet().SetEquals(oldSlots.Select(s => s.KhungGioId)))
            throw new BusinessException("Vui lòng chọn khung giờ hoặc sân khác với lịch hiện tại.");

        var newStart = VietnamTime.Start(form.NewDate, newSlotDefs[0].GioBatDau);
        var newEnd = VietnamTime.End(form.NewDate, newSlotDefs[^1].GioKetThuc);
        if (newStart <= now)
            throw new BusinessException("Không thể đổi sang thời điểm trong quá khứ.");

        var weekday = VietnamTime.Weekday(form.NewDate);
        var hours = await db.LichHoatDongCoSos.SingleOrDefaultAsync(h => h.CoSoId == order.CoSoId && h.ThuTrongTuan == weekday);
        if (hours?.NghiCaNgay == true)
            throw new BusinessException("Cơ sở nghỉ vào ngày đã chọn.");
        var openTime = hours?.GioMoCua ?? order.CoSo.GioMoCua;
        var closeTime = VietnamTime.End(form.NewDate, hours?.GioDongCua ?? order.CoSo.GioDongCua);
        if (newSlotDefs[0].GioBatDau < openTime || newEnd > closeTime)
            throw new BusinessException("Khung giờ mới nằm ngoài giờ hoạt động của cơ sở.");

        var allNewPrices = await db.BangGia.Where(p =>
            p.SanId == newCourt.Id && newSlotIds.Contains(p.KhungGioId) && p.ThuTrongTuan == weekday && p.DangApDung &&
            p.NgayHieuLucTu <= form.NewDate && (p.NgayHieuLucDen == null || p.NgayHieuLucDen >= form.NewDate))
            .ToListAsync();
        var priceBySlot = allNewPrices.ToDictionary(p => p.KhungGioId);
        if (priceBySlot.Count != newSlotDefs.Count)
            throw new BusinessException("Chưa có bảng giá cho khung giờ mới.");

        var oldSlotIdsSet = oldSlots.Select(s => s.Id).ToHashSet();
        var sameDayBookings = await db.ChiTietDatSans.Include(c => c.DonDatSan)
            .Where(c => !oldSlotIdsSet.Contains(c.Id) && c.SanId == newCourt.Id && c.NgaySuDung == form.NewDate &&
                (c.TrangThaiSlot == "DA_XAC_NHAN" || c.TrangThaiSlot == "DA_CHECK_IN" || c.TrangThaiSlot == "HOAN_THANH" || c.TrangThaiSlot == "VANG_MAT" ||
                (c.TrangThaiSlot == "GIU_CHO" && c.DonDatSan.ThoiGianHetHanGiuCho > now)))
            .ToListAsync();

        if (sameDayBookings.Any(b => VietnamTime.Start(form.NewDate, b.GioBatDau) < newEnd && newStart < VietnamTime.End(form.NewDate, b.GioKetThuc)))
            throw new BusinessException("Khung giờ mới đã có người đặt.");

        if (await db.LichKhoaSans.AnyAsync(l => l.SanId == newCourt.Id && l.TrangThai == "DANG_AP_DUNG" && l.BatDauLuc < newEnd && newStart < l.KetThucLuc))
            throw new BusinessException("Khung giờ mới đang bị khóa hoặc bảo trì.");

        var today = DateOnly.FromDateTime(now);
        var activePolicy = await db.ChinhSachHuyDois
            .Where(p => p.CoSoId == order.CoSoId && p.NgayHieuLucTu <= today && (p.NgayHieuLucDen == null || p.NgayHieuLucDen >= today))
            .OrderByDescending(p => p.NgayHieuLucTu)
            .FirstOrDefaultAsync();
        var policyIdForNewSlot = activePolicy?.Id ?? oldSlot.ChinhSachHuyDoiId;

        var oldTotalPrice = oldSlots.Sum(s => s.GiaThue);
        var newTotalSan = newSlotDefs.Sum(s => priceBySlot[s.Id].GiaThue);
        var newTotalDeposit = newSlotDefs.Sum(s => priceBySlot[s.Id].TienCocToiThieu);

        var hoursBeforeOld = Math.Max(0m, decimal.Round((decimal)(VietnamTime.Start(oldSlot.NgaySuDung, oldSlot.GioBatDau) - now).TotalHours, 2));
        var tier = OrderFinance.MatchFeeTier(oldSlot.ChinhSachHuyDoi, hoursBeforeOld);

        var feePercent = tier?.TiLePhiDoi ?? 0m;
        var changeFee = decimal.Round(oldTotalPrice * feePercent / 100m, 2);
        var priceDiff = newTotalSan - oldTotalPrice;

        var successPayments = order.ThanhToanDons.Where(p => p.TrangThai == "THANH_CONG").OrderBy(p => p.Id).ToList();
        var paid = OrderFinance.ComputeRefundablePaid(order.ThanhToanDons);

        oldCourtId = oldSlot.SanId;
        var oldSlotStatus = oldSlot.TrangThaiSlot;

        // Mark all old slots DA_DOI first so shifting contiguous windows passes usp_KhoaVaKiemTraLich
        foreach (var os in oldSlots)
        {
            os.TrangThaiSlot = "DA_DOI";
            os.NgayCapNhat = now;
        }
        await db.SaveChangesAsync();

        var newDetails = new List<ChiTietDatSan>(newSlotDefs.Count);
        for (int i = 0; i < newSlotDefs.Count; i++)
        {
            var sDef = newSlotDefs[i];
            var p = priceBySlot[sDef.Id];
            var detail = new ChiTietDatSan
            {
                DonDatSanId = order.Id,
                SanId = newCourt.Id,
                NgaySuDung = form.NewDate,
                GioBatDau = sDef.GioBatDau,
                GioKetThuc = sDef.GioKetThuc,
                GiaThue = p.GiaThue,
                TrangThaiSlot = oldSlotStatus,
                KhungGioId = sDef.Id,
                BangGiaId = p.Id,
                ChiTietThayTheChoId = oldSlots[i].Id,
                ChinhSachHuyDoiId = policyIdForNewSlot,
                NgayTao = now,
                NgayCapNhat = now
            };
            newDetails.Add(detail);
            db.ChiTietDatSans.Add(detail);
        }
        await db.SaveChangesAsync();

        if (order.LichSuDungVoucher is { TrangThai: "DA_AP_DUNG" or "GIU_CHO", Voucher: { } appliedVoucher } voucherUsage)
        {
            if (appliedVoucher.ChiApDungGioThapDiem
                && appliedVoucher.GioThapDiemTu.HasValue
                && appliedVoucher.GioThapDiemDen.HasValue)
            {
                var offEnd = VietnamTime.End(form.NewDate, appliedVoucher.GioThapDiemDen.Value);
                if (newSlotDefs[0].GioBatDau < appliedVoucher.GioThapDiemTu.Value || newEnd > offEnd)
                    throw new BusinessException("Khung giờ mới không nằm trong khung giờ thấp điểm của voucher đã áp dụng.");
            }
            var newVoucherEligible = Math.Max(0m, newTotalSan + order.TongTienDichVu);
            if (newVoucherEligible < appliedVoucher.GiaTriDonToiThieu)
                throw new BusinessException($"Tổng giá trị đơn mới ({newVoucherEligible:N0}đ) chưa đạt mức tối thiểu ({appliedVoucher.GiaTriDonToiThieu:N0}đ) của voucher đã áp dụng.");

            var recomputedDiscount = VoucherService.ComputeDiscount(appliedVoucher, newVoucherEligible);
            order.TienGiamGia = recomputedDiscount;
            voucherUsage.SoTienGiamThucTe = recomputedDiscount;
        }
        var newTotalPhiPhat = order.TongPhiPhat + changeFee;
        var newBaseDue = Math.Max(0m, newTotalSan + order.TongTienDichVu + newTotalPhiPhat - order.TienGiamGia);
        var newTotalDue = newBaseDue + order.TongTienCocDo;
        order.TongTienSan = newTotalSan;
        order.TongPhiPhat = newTotalPhiPhat;
        order.TienCocYeuCau = Math.Min(newBaseDue, Math.Max(order.TienCocYeuCau, newTotalDeposit));
        order.NgayCapNhat = now;

        YeuCauDoiLich? primaryRescheduleReq = null;
        for (int i = 0; i < oldSlots.Count; i++)
        {
            var req = new YeuCauDoiLich
            {
                ChiTietDatSanCuId = oldSlots[i].Id,
                SanMoiId = newCourt.Id,
                NgaySuDungMoi = form.NewDate,
                GioBatDauMoi = newSlotDefs[i].GioBatDau,
                GioKetThucMoi = newSlotDefs[i].GioKetThuc,
                PhiDoiLich = i == 0 ? changeFee : 0m,
                ChenhLechGia = i == 0 ? priceDiff : 0m,
                TrangThai = "DA_DUYET",
                LyDo = form.Reason?.Trim(),
                NgayTao = now,
                NguoiYeuCauId = actorUserId,
                NguoiXuLyId = actorUserId,
                KhungGioMoiId = newSlotDefs[i].Id,
                ChiTietDatSanMoiId = newDetails[i].Id,
                NgayXuLy = now
            };
            db.YeuCauDoiLiches.Add(req);
            primaryRescheduleReq ??= req;
        }
        await db.SaveChangesAsync();
        var rescheduleReq = primaryRescheduleReq!;
        rescheduleReqId = rescheduleReq.Id;
        orderCode = order.MaDatSan;
        oldSummary = $"{oldSlot.San.TenSan} ({oldSlot.NgaySuDung:dd/MM/yyyy} {OrderFinance.FormatSlotSpan(oldSlot.GioBatDau, oldSlots[^1].GioKetThuc, oldSlots.Count)})";
        newSummary = $"{newCourt.TenSan} ({form.NewDate:dd/MM/yyyy} {OrderFinance.FormatSlotSpan(newSlotDefs[0].GioBatDau, newSlotDefs[^1].GioKetThuc, newSlotDefs.Count)})";

        // Handle financial difference
        var collectedNow = 0m;
        var delta = newTotalDue - paid;
        if (delta > 0)
        {
            // Only collect extra automatically via wallet if already confirmed or deposit increased
            decimal neededNow = order.TrangThai == "DA_XAC_NHAN"
                ? Math.Max(0m, (priceDiff > 0 ? priceDiff : 0m) + changeFee)
                : Math.Max(0m, OrderFinance.RequiredDeposit(order) - paid);
            neededNow = Math.Min(delta, neededNow);

            if (isOwner && neededNow > 0 && (!form.PayExtraByWallet || !order.NguoiDungId.HasValue))
                throw new BusinessException($"Đổi sang khung giờ này cần thanh toán bổ sung {neededNow:N0} đ qua ví.");

            if (neededNow > 0 && form.PayExtraByWallet && order.NguoiDungId.HasValue && isOwner)
            {
                var lockedWallet = await walletService.LockOrCreateWalletAsync(order.NguoiDungId.Value, now);
                if (lockedWallet.SoDuKhaDung < neededNow)
                    throw new BusinessException($"Số dư ví ({lockedWallet.SoDuKhaDung:N0} đ) không đủ bù chênh lệch đổi lịch ({neededNow:N0} đ).");

                var key = $"RESCHED:{order.Id}:{rescheduleReq.Id}";
                var ledger = WalletService.CreateLedgerEntry(
                    lockedWallet,
                    "CHI_TRA",
                    neededNow,
                    key,
                    $"Bù chênh lệch/phí đổi lịch đơn {order.MaDatSan}",
                    now);
                db.GiaoDichVis.Add(ledger);
                await db.SaveChangesAsync();

                db.ThanhToanDons.Add(new ThanhToanDon
                {
                    MaThanhToan = Guid.NewGuid().ToString("N"),
                    DonDatSanId = order.Id,
                    NguoiThanhToanId = order.NguoiDungId,
                    GiaoDichViId = ledger.Id,
                    PhuongThuc = "VI",
                    MucDich = "BO_SUNG",
                    SoTien = neededNow,
                    KhoaChongLap = key,
                    TrangThai = "THANH_CONG",
                    NgayTao = now,
                    NgayThanhToan = now
                });
                collectedNow = neededNow;
            }
        }
        else if (delta < 0 && successPayments.Count > 0)
        {
            var excessRefund = Math.Abs(delta);
            ViNguoiDung? lockedWallet = null;
            if (order.NguoiDungId.HasValue)
                lockedWallet = await walletService.LockOrCreateWalletAsync(order.NguoiDungId.Value, now);

            var remainingToRefund = excessRefund;
            foreach (var p in successPayments)
            {
                if (remainingToRefund <= 0) break;
                var refundedOnPayment = p.HoanTiens
                    .Where(h => h.TrangThai != "DA_HUY" && h.TrangThai != "THAT_BAI")
                    .Sum(h => h.SoTien);
                var maxForPayment = Math.Max(0m, p.SoTien - refundedOnPayment);
                var portion = Math.Min(remainingToRefund, maxForPayment);
                if (portion <= 0) continue;

                var key = $"REFUND_RESCHED:{order.Id}:{p.Id}:{rescheduleReq.Id}";
                if (lockedWallet is not null)
                {
                    var ledger = WalletService.CreateLedgerEntry(
                        lockedWallet,
                        "HOAN",
                        portion,
                        key,
                        $"Hoàn chênh lệch đổi lịch đơn {order.MaDatSan}",
                        now);
                    db.GiaoDichVis.Add(ledger);
                    await db.SaveChangesAsync();

                    db.HoanTiens.Add(new HoanTien
                    {
                        MaHoanTien = $"HT{Guid.NewGuid().ToString("N")[..12].ToUpperInvariant()}",
                        ThanhToanDonId = p.Id,
                        YeuCauDoiLichId = rescheduleReq.Id,
                        GiaoDichViId = ledger.Id,
                        NguoiDuyetId = actorUserId,
                        SoTien = portion,
                        PhuongThuc = "VI",
                        KhoaChongLap = key,
                        TrangThai = "THANH_CONG",
                        LyDo = $"Hoàn chênh lệch đổi lịch đơn {order.MaDatSan}",
                        NgayTao = now,
                        NgayHoanTien = now
                    });
                }
                else
                {
                    db.HoanTiens.Add(new HoanTien
                    {
                        MaHoanTien = $"HT{Guid.NewGuid().ToString("N")[..12].ToUpperInvariant()}",
                        ThanhToanDonId = p.Id,
                        YeuCauDoiLichId = rescheduleReq.Id,
                        NguoiDuyetId = actorUserId,
                        SoTien = portion,
                        PhuongThuc = p.PhuongThuc == "TIEN_MAT" ? "TIEN_MAT" : "CHUYEN_KHOAN_TAI_QUAY",
                        KhoaChongLap = key,
                        TrangThai = "KHOI_TAO",
                        LyDo = $"Hoàn chênh lệch đổi lịch đơn {order.MaDatSan}",
                        NgayTao = now
                    });
                }
                remainingToRefund -= portion;
            }
        }

        OrderFinance.SyncRentalDepositCaptured(order, paid + collectedNow);
        if (order.TrangThai == "CHO_THANH_TOAN" && (collectedNow > 0 || paid > 0) && paid + collectedNow >= OrderFinance.RequiredDeposit(order))
        {
            order.TrangThai = "DA_XAC_NHAN";
            order.ThoiGianHetHanGiuCho = null;
            order.NgayCapNhat = now;
            foreach (var nd in newDetails)
            {
                nd.TrangThaiSlot = "DA_XAC_NHAN";
                nd.NgayCapNhat = now;
            }
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();

        notifyUserId = order.NguoiDungId;
        if (updates is not null)
        {
            await updates.Calendar(oldCourtId);
            if (newCourt.Id != oldCourtId)
                await updates.Calendar(newCourt.Id);
            await updates.PaymentChanged(order.Id, notifyUserId);
        }

        if (notifications is not null && notifyUserId.HasValue && rescheduleReqId > 0)
        {
            await notifications.TaoThongBaoAsync(
                notifyUserId.Value,
                $"Đổi lịch thành công #{orderCode}",
                $"Đơn {orderCode} đã chuyển từ {oldSummary} → {newSummary}.",
                NotificationTypes.DoiLich,
                $"/Bookings/Details/{order.Id}",
                $"NOTIF:ORDER_RESCHEDULED:{rescheduleReqId}",
                rescheduleReqId,
                "YEU_CAU_DOI_LICH");
        }
    }
}
