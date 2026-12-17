using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Services;

public class RefundService(
    QuanLySanBaiContext db,
    AccessService access,
    WalletService walletService,
    TimeProvider clock,
    RealtimeUpdates? updates = null,
    INotificationService? notifications = null,
    IVoucherService? vouchers = null,
    MatchmakingService? matchmaking = null)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime.AddHours(7);

    private async Task<DateTime> ServerNowAsync() =>
        await db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync();

    public async Task<CancelPreviewVM> PreviewCancel(long actorUserId, long orderId)
    {
        var order = await db.DonDatSans.AsNoTracking()
            .Include(d => d.ChiTietDatSans).ThenInclude(c => c.ChinhSachHuyDoi).ThenInclude(p => p.MucPhiHuyDois)
            .Include(d => d.ChiTietDatSans).ThenInclude(c => c.YeuCauDoiLichChiTietDatSanCu)
            .Include(d => d.ThanhToanDons).ThenInclude(p => p.HoanTiens)
            .SingleOrDefaultAsync(d => d.Id == orderId)
            ?? throw new BusinessException("Không tìm thấy đơn đặt sân.");

        var isOwner = order.NguoiDungId == actorUserId;
        if (!isOwner && !await access.HasOperationalPermission(actorUserId, order.CoSoId, "DOI_HUY_DON"))
            throw new FacilityAccessException();

        var activeSlot = OrderFinance.ActiveSlotsOrdered(order.ChiTietDatSans).FirstOrDefault()
            ?? throw new BusinessException("Đơn không còn khung giờ hoạt động để hủy.");

        var now = await ServerNowAsync();
        var start = VietnamTime.Start(activeSlot.NgaySuDung, activeSlot.GioBatDau);
        var hours = Math.Max(0m, decimal.Round((decimal)(start - now).TotalHours, 2));
        var netPaid = OrderFinance.ComputeRefundablePaid(order.ThanhToanDons);

        var (percent, _, penalty, refund, _, courtPaidBase, serviceRefund, rentalDepositRefund) = EvaluateCancelPolicy(order, activeSlot, now, netPaid);

        return new CancelPreviewVM
        {
            OrderId = order.Id,
            MaDatSan = order.MaDatSan,
            TotalPaid = netPaid,
            TongTienDichVu = order.TongTienDichVu,
            TienCocDoDaThu = Math.Max(0m, order.TienCocDoDaThu - order.TienCocDoDaHoan),
            CourtPaidBase = courtPaidBase,
            ServiceRefundAmount = serviceRefund,
            RentalDepositRefundAmount = rentalDepositRefund,
            HoursBeforeStart = hours,
            PenaltyPercent = percent,
            PenaltyAmount = penalty,
            RefundAmount = refund,
            WillRefundToWallet = order.NguoiDungId.HasValue,
            PolicyName = activeSlot.ChinhSachHuyDoi.TenChinhSach
        };
    }

    public async Task CancelWithRefund(long actorUserId, OrderActionForm form)
    {
        if (string.IsNullOrWhiteSpace(form.Reason) || form.Reason.Length > 1000)
            throw new BusinessException("Vui lòng nhập lý do hủy đơn hợp lệ.");

        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        List<long> affectedCourts = [];
        long? notifyUserId = null;
        string orderCode = "";
        string finalStatus = "";

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync(
            "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'QLSB:LICH_SAN',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=10000; IF @r<0 THROW 51305,N'Lịch đang được thao tác, hãy thử lại.',1;");

        var order = await db.DonDatSans
            .Include(d => d.ChiTietDatSans).ThenInclude(c => c.ChinhSachHuyDoi).ThenInclude(p => p.MucPhiHuyDois)
            .Include(d => d.ChiTietDatSans).ThenInclude(c => c.YeuCauDoiLichChiTietDatSanCu)
            .Include(d => d.ThanhToanDons)
            .SingleOrDefaultAsync(d => d.Id == form.Id)
            ?? throw new BusinessException("Không tìm thấy đơn đặt sân.");

        var isOwner = order.NguoiDungId == actorUserId;
        if (!isOwner)
        {
            if (!await db.NguoiDungs.AsNoTracking().AnyAsync(u => u.Id == actorUserId && u.TrangThai) ||
                !await access.HasOperationalPermission(actorUserId, order.CoSoId, "DOI_HUY_DON"))
                throw new FacilityAccessException();
        }
        else if (!await db.NguoiDungs.AsNoTracking().AnyAsync(u => u.Id == actorUserId && u.TrangThai))
        {
            throw new FacilityAccessException();
        }

        if (!string.IsNullOrEmpty(form.Version) && Convert.ToBase64String(order.RowVersion) != form.Version)
            throw new BusinessException("Đơn đã thay đổi. Hãy tải lại trang trước khi hủy.");

        if (order.TrangThai is not ("CHO_THANH_TOAN" or "DA_XAC_NHAN"))
            throw new BusinessException("Chỉ có thể hủy đơn đang chờ thanh toán hoặc đã xác nhận.");

        var activeSlots = OrderFinance.ActiveSlotsOrdered(order.ChiTietDatSans);
        if (activeSlots.Count == 0)
            throw new BusinessException("Đơn không còn khung giờ hiệu lực.");

        var now = await ServerNowAsync();
        if (activeSlots.Any(c => VietnamTime.Start(c.NgaySuDung, c.GioBatDau) <= now))
            throw new BusinessException("Đã đến hoặc quá giờ sử dụng, không thể hủy đơn.");

        var (courts, penaltyAmount, refundAmount) = await CancelOrderInLockedTxAsync(actorUserId, isOwner, order, form.Reason.Trim(), now);
        affectedCourts = courts;

        await db.SaveChangesAsync();
        await tx.CommitAsync();

        notifyUserId = order.NguoiDungId;
        orderCode = order.MaDatSan;
        finalStatus = order.TrangThai;
        if (updates is not null)
        {
            foreach (var courtId in affectedCourts)
                await updates.Calendar(courtId);
            await updates.PaymentChanged(order.Id, notifyUserId);
        }

        if (notifications is not null && notifyUserId.HasValue)
        {
            await notifications.TaoThongBaoAsync(
                notifyUserId.Value,
                $"Hủy đơn có hoàn tiền #{orderCode}",
                $"Đơn {orderCode} đã hủy. Tiền hoàn dự kiến/vào ví: {refundAmount:N0} đ · Phí phạt: {penaltyAmount:N0} đ.",
                NotificationTypes.HuyDon,
                $"/Bookings/Details/{order.Id}",
                $"NOTIF:ORDER_CANCELLED:{order.Id}:{finalStatus}",
                order.Id,
                "DON_DAT_SAN");
        }
    }

    internal async Task<(List<long> AffectedCourts, decimal PenaltyAmount, decimal RefundAmount)> CancelOrderInLockedTxAsync(
        long actorUserId,
        bool isOwner,
        DonDatSan order,
        string reason,
        DateTime now)
    {
        var activeSlots = OrderFinance.ActiveSlotsOrdered(order.ChiTietDatSans);
        if (activeSlots.Count == 0)
            throw new BusinessException("Đơn không còn khung giờ hiệu lực.");

        if (activeSlots.Any(c => VietnamTime.Start(c.NgaySuDung, c.GioBatDau) <= now))
            throw new BusinessException("Đã đến hoặc quá giờ sử dụng, không thể hủy đơn.");

        var successPayments = order.ThanhToanDons
            .Where(p => p.TrangThai == "THANH_CONG")
            .OrderBy(p => p.Id)
            .ToList();

        var existingRefunded = await db.HoanTiens
            .Where(h => h.ThanhToanDon.DonDatSanId == order.Id && h.TrangThai != "DA_HUY" && h.TrangThai != "THAT_BAI")
            .SumAsync(h => (decimal?)h.SoTien) ?? 0m;

        var totalPaid = successPayments.Sum(p => p.SoTien);
        var netPaid = Math.Max(0m, totalPaid - existingRefunded);
        var primarySlot = activeSlots[0];
        var hoursBeforeStart = Math.Max(0m, decimal.Round((decimal)(VietnamTime.Start(primarySlot.NgaySuDung, primarySlot.GioBatDau) - now).TotalHours, 2));
        var (_, _, penaltyAmount, refundAmount, wasLastMinute, _, _, rentalDepositRefund) = EvaluateCancelPolicy(order, primarySlot, now, netPaid);

        if (refundAmount + existingRefunded > totalPaid)
            throw new BusinessException("Tổng tiền hoàn vượt quá số tiền đã thanh toán.");

        var cancelLog = new LichSuHuySan
        {
            ChiTietDatSanId = primarySlot.Id,
            NguoiYeuCauId = actorUserId,
            NguoiXuLyId = actorUserId,
            SoGioTruocTran = hoursBeforeStart,
            SoTienDaPhanBo = netPaid,
            PhiPhatHuy = penaltyAmount,
            SoTienDuKienHoan = refundAmount,
            LyDoHuy = reason,
            NgayHuy = now
        };
        db.LichSuHuySans.Add(cancelLog);
        foreach (var extraSlot in activeSlots.Skip(1))
        {
            db.LichSuHuySans.Add(new LichSuHuySan
            {
                ChiTietDatSanId = extraSlot.Id,
                NguoiYeuCauId = actorUserId,
                NguoiXuLyId = actorUserId,
                SoGioTruocTran = hoursBeforeStart,
                SoTienDaPhanBo = 0m,
                PhiPhatHuy = 0m,
                SoTienDuKienHoan = 0m,
                LyDoHuy = reason,
                NgayHuy = now
            });
        }
        await db.SaveChangesAsync();

        if (refundAmount > 0 && successPayments.Count > 0)
        {
            ViNguoiDung? lockedWallet = null;
            if (order.NguoiDungId.HasValue)
                lockedWallet = await walletService.LockOrCreateWalletAsync(order.NguoiDungId.Value, now);

            var remainingToRefund = refundAmount;
            foreach (var p in successPayments)
            {
                if (remainingToRefund <= 0) break;
                var alreadyRefundedForPayment = await db.HoanTiens
                    .Where(h => h.ThanhToanDonId == p.Id && h.TrangThai != "DA_HUY" && h.TrangThai != "THAT_BAI")
                    .SumAsync(h => (decimal?)h.SoTien) ?? 0m;
                var maxForPayment = Math.Max(0m, p.SoTien - alreadyRefundedForPayment);
                var portion = Math.Min(remainingToRefund, maxForPayment);
                if (portion <= 0) continue;

                if (lockedWallet is not null)
                {
                    var key = $"REFUND:{order.Id}:{p.Id}:{cancelLog.Id}";
                    var ledger = WalletService.CreateLedgerEntry(
                        lockedWallet,
                        "HOAN",
                        portion,
                        key,
                        $"Hoàn tiền hủy đơn {order.MaDatSan}",
                        now);
                    db.GiaoDichVis.Add(ledger);
                    await db.SaveChangesAsync();

                    db.HoanTiens.Add(new HoanTien
                    {
                        MaHoanTien = $"HT{Guid.NewGuid().ToString("N")[..12].ToUpperInvariant()}",
                        ThanhToanDonId = p.Id,
                        LichSuHuySanId = cancelLog.Id,
                        GiaoDichViId = ledger.Id,
                        NguoiDuyetId = actorUserId,
                        SoTien = portion,
                        PhuongThuc = "VI",
                        KhoaChongLap = key,
                        TrangThai = "THANH_CONG",
                        LyDo = reason,
                        NgayTao = now,
                        NgayHoanTien = now
                    });
                }
                else
                {
                    var key = $"REFUND_MANUAL:{order.Id}:{p.Id}:{cancelLog.Id}";
                    db.HoanTiens.Add(new HoanTien
                    {
                        MaHoanTien = $"HT{Guid.NewGuid().ToString("N")[..12].ToUpperInvariant()}",
                        ThanhToanDonId = p.Id,
                        LichSuHuySanId = cancelLog.Id,
                        NguoiDuyetId = actorUserId,
                        SoTien = portion,
                        PhuongThuc = p.PhuongThuc == "TIEN_MAT" ? "TIEN_MAT" : "CHUYEN_KHOAN_TAI_QUAY",
                        KhoaChongLap = key,
                        TrangThai = "KHOI_TAO",
                        LyDo = reason,
                        NgayTao = now
                    });
                }
                remainingToRefund -= portion;
            }
        }

        if (isOwner && order.NguoiDungId.HasValue && wasLastMinute && order.TrangThai == "DA_XAC_NHAN"
            && !await db.NhatKyViPhams.AnyAsync(v => v.DonDatSanId == order.Id && v.LoaiViPham == "HUY_SAT_GIO"))
        {
            var customerUser = await db.NguoiDungs.SingleOrDefaultAsync(u => u.Id == order.NguoiDungId.Value);
            if (customerUser is not null)
                customerUser.DiemUyTin = Math.Max(0, customerUser.DiemUyTin - 5);

            db.NhatKyViPhams.Add(new NhatKyViPham
            {
                NguoiDungId = order.NguoiDungId.Value,
                DonDatSanId = order.Id,
                LoaiViPham = "HUY_SAT_GIO",
                DiemUyTinBiTru = 5,
                NoiDungViPham = hoursBeforeStart < 2m
                    ? $"Hủy đơn {order.MaDatSan} sát giờ sử dụng ({hoursBeforeStart:0.##} giờ trước trận)."
                    : $"Hủy đơn {order.MaDatSan} sau khi đổi lịch từ khung giờ sát giờ (< 2 giờ trước trận).",
                NgayGhiNhan = now
            });
        }

        var affectedCourts = activeSlots.Select(c => c.SanId).Distinct().ToList();
        var activeSlotIds = activeSlots.Select(c => c.Id).ToList();
        if (matchmaking is not null)
        {
            await matchmaking.CancelOpenRoomsForSlotsInTxAsync(
                activeSlotIds,
                actorUserId,
                now,
                $"ORDER_CANCEL:{order.Id}",
                $"Hoàn đóng góp Ví do đơn đặt sân {order.MaDatSan} bị hủy");
        }
        else if (activeSlotIds.Count > 0)
        {
            var openRooms = await db.PhongGhepTrans
                .Where(r => activeSlotIds.Contains(r.ChiTietDatSanId) && (r.TrangThai == "DANG_TUYEN" || r.TrangThai == "DU_NGUOI"))
                .ToListAsync();
            foreach (var room in openRooms)
                room.TrangThai = "DA_HUY";
        }
        foreach (var s in activeSlots)
        {
            s.TrangThaiSlot = "DA_HUY";
            s.NgayCapNhat = now;
        }
        order.TrangThai = "DA_HUY";
        order.TongTienSan = 0m;
        order.TongTienDichVu = 0m;
        if (rentalDepositRefund > 0m)
        {
            order.TienCocDoDaHoan += rentalDepositRefund;
            order.TrangThaiCocDo = order.NguoiDungId.HasValue ? "DA_HOAN_VI" : "DA_HOAN_TIEN_MAT";
        }
        else if (order.TongTienCocDo > 0m && order.TienCocDoDaThu == 0m)
        {
            order.TrangThaiCocDo = "KHONG_CO";
        }
        // ĐIỂM NGHẼN VI MÔ #4: Chỉ hoàn trả quota voucher (DA_GIAI_TOA) nếu hủy trước giờ chơi
        var slotStartTime = VietnamTime.Start(primarySlot.NgaySuDung, primarySlot.GioBatDau);
        if (vouchers is not null && now < slotStartTime)
            await vouchers.ReleaseVoucherInTxAsync(order.Id, now);

        order.TongTienCocDo = 0m;
        order.TienGiamGia = 0m;
        order.TienCocYeuCau = 0m;
        order.TongPhiPhat = penaltyAmount;
        order.NgayCapNhat = now;

        var openQrs = await db.GiaoDichCongThanhToans
            .Where(g => g.DonDatSanId == order.Id && g.TrangThai == "KHOI_TAO")
            .ToListAsync();
        foreach (var qr in openQrs)
        {
            qr.TrangThai = "DA_HUY";
            qr.NgayCapNhat = now;
        }

        return (affectedCourts, penaltyAmount, refundAmount);
    }

    public async Task CompleteManualRefund(long staffUserId, long refundId, string? reference)
    {
        if (db.ChangeTracker.HasChanges())
            db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var refund = await db.HoanTiens
            .Include(h => h.ThanhToanDon).ThenInclude(p => p.DonDatSan)
            .SingleOrDefaultAsync(h => h.Id == refundId)
            ?? throw new BusinessException("Không tìm thấy yêu cầu hoàn tiền.");

        if (!await access.HasOperationalPermission(staffUserId, refund.ThanhToanDon.DonDatSan.CoSoId, "THU_TIEN"))
            throw new FacilityAccessException();

        if (refund.TrangThai is not ("KHOI_TAO" or "DANG_XU_LY" or "THAT_BAI"))
            throw new BusinessException("Khoản hoàn tiền này đã được xử lý hoặc hủy.");

        if (refund.PhuongThuc is not ("TIEN_MAT" or "CHUYEN_KHOAN_TAI_QUAY"))
            throw new BusinessException("Chỉ hoàn tiền tại quầy mới xác nhận thủ công qua luồng này.");

        var now = await ServerNowAsync();
        refund.TrangThai = "THANH_CONG";
        refund.NguoiDuyetId = staffUserId;
        refund.MaThamChieuNgoai = reference?.Trim();
        refund.NgayHoanTien = now;

        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    /// <summary>Evaluates effective cancellation fee on actual court portion only; 100% of actually paid unused services &amp; rental deposits are refunded.</summary>
    private static (decimal EffectivePenaltyPercent, decimal NonRefundableFees, decimal PenaltyAmount, decimal RefundAmount, bool WasLastMinute, decimal CourtPaidBase, decimal ServiceRefundAmount, decimal RentalDepositRefundAmount) EvaluateCancelPolicy(
        DonDatSan order,
        ChiTietDatSan primarySlot,
        DateTime now,
        decimal netPaid)
    {
        var hoursBeforeStart = Math.Max(0m, decimal.Round((decimal)(VietnamTime.Start(primarySlot.NgaySuDung, primarySlot.GioBatDau) - now).TotalHours, 2));
        var currentPercent = OrderFinance.MatchFeeTier(primarySlot.ChinhSachHuyDoi, hoursBeforeStart)?.TiLePhiHuy ?? 0m;

        decimal maxOldPercent = 0m;
        bool wasOldLastMinute = false;
        decimal rescheduleFees = 0m;

        foreach (var oldSlot in order.ChiTietDatSans.Where(c => c.TrangThaiSlot == "DA_DOI"))
        {
            var req = oldSlot.YeuCauDoiLichChiTietDatSanCu;
            if (req is null)
                continue;
            if (req.TrangThai == "DA_DUYET")
                rescheduleFees += req.PhiDoiLich;

            var reschedAt = req.NgayXuLy ?? req.NgayTao;
            var oldHours = Math.Max(0m, decimal.Round((decimal)(VietnamTime.Start(oldSlot.NgaySuDung, oldSlot.GioBatDau) - reschedAt).TotalHours, 2));
            if (oldHours < 2m)
                wasOldLastMinute = true;

            var oldPercent = OrderFinance.MatchFeeTier(oldSlot.ChinhSachHuyDoi, oldHours)?.TiLePhiHuy ?? 0m;
            if (oldPercent > maxOldPercent)
                maxOldPercent = oldPercent;
        }

        if (rescheduleFees == 0m && order.TongPhiPhat > 0m)
            rescheduleFees = order.TongPhiPhat;

        var effectivePercent = Math.Max(currentPercent, maxOldPercent);

        // BẪY 2: Tách phần cọc đồ đã thu và tiền dịch vụ thực tế đã thu ra khỏi vùng phạt hủy sân
        var rentalDepositCaptured = Math.Max(0m, order.TienCocDoDaThu - order.TienCocDoDaHoan);
        var rentalDepositRefund = Math.Min(netPaid, rentalDepositCaptured);
        var nonRentalNetPaid = Math.Max(0m, netPaid - rentalDepositRefund);

        var nonRefundableFees = Math.Min(nonRentalNetPaid, Math.Max(0m, rescheduleFees));
        var refundableBase = Math.Max(0m, nonRentalNetPaid - nonRefundableFees);

        var courtNetPrice = Math.Max(0m, order.TongTienSan - order.TienGiamGia);
        var actualPaidCourt = Math.Min(refundableBase, courtNetPrice);
        var actualPaidServices = Math.Max(0m, refundableBase - actualPaidCourt);

        var (_, courtPenalty, courtRefund) = CalculateCancelAmountsByPercent(effectivePercent, actualPaidCourt);
        var totalPenalty = nonRefundableFees + courtPenalty;
        var totalRefund = courtRefund + actualPaidServices + rentalDepositRefund;
        var wasLastMinute = hoursBeforeStart < 2m || wasOldLastMinute;

        return (effectivePercent, nonRefundableFees, totalPenalty, totalRefund, wasLastMinute, actualPaidCourt, actualPaidServices, rentalDepositRefund);
    }

    internal (decimal PenaltyAmount, decimal RefundAmount) PreviewOrderCancel(
        DonDatSan order, ChiTietDatSan primarySlot, DateTime now, decimal netPaid)
    {
        var (_, _, penalty, refund, _, _, _, _) = EvaluateCancelPolicy(order, primarySlot, now, netPaid);
        return (penalty, refund);
    }

    public static (decimal PenaltyPercent, decimal PenaltyAmount, decimal RefundAmount) CalculateCancelAmounts(
        ChinhSachHuyDoi policy, decimal hoursBeforeStart, decimal totalPaid)
    {
        if (totalPaid <= 0)
            return (0m, 0m, 0m);

        var tier = OrderFinance.MatchFeeTier(policy, hoursBeforeStart);
        return CalculateCancelAmountsByPercent(tier?.TiLePhiHuy ?? 0m, totalPaid);
    }

    private static (decimal PenaltyPercent, decimal PenaltyAmount, decimal RefundAmount) CalculateCancelAmountsByPercent(
        decimal percent, decimal totalPaid)
    {
        if (totalPaid <= 0)
            return (percent, 0m, 0m);

        var penalty = Math.Min(totalPaid, decimal.Round(totalPaid * percent / 100m, 2));
        var refund = Math.Max(0m, totalPaid - penalty);
        return (percent, penalty, refund);
    }
}
