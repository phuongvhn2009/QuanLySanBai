using System.Data;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Services;

public class WalletService(
    QuanLySanBaiContext db,
    VietQrService vietQr,
    TimeProvider clock,
    IOptions<SePayOptions> sepayOptions,
    RealtimeUpdates? updates = null,
    INotificationService? notifications = null,
    IVoucherService? vouchers = null)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime.AddHours(7);

    private async Task<DateTime> ServerNowAsync() =>
        await db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync();

    public async Task<ViNguoiDung> GetOrCreateWallet(long userId)
    {
        var wallet = await db.ViNguoiDungs.SingleOrDefaultAsync(w => w.NguoiDungId == userId);
        if (wallet is not null)
            return wallet;

        if (!await db.NguoiDungs.AnyAsync(u => u.Id == userId && u.TrangThai))
            throw new FacilityAccessException();

        var now = await ServerNowAsync();
        wallet = new ViNguoiDung
        {
            NguoiDungId = userId,
            SoDuKhaDung = 0m,
            SoDuDongBang = 0m,
            TrangThai = "HOAT_DONG",
            NgayTao = now,
            NgayCapNhat = now
        };
        db.ViNguoiDungs.Add(wallet);
        try
        {
            await db.SaveChangesAsync();
            return wallet;
        }
        catch (DbUpdateException)
        {
            db.Entry(wallet).State = EntityState.Detached;
            return await db.ViNguoiDungs.SingleAsync(w => w.NguoiDungId == userId);
        }
    }

    public async Task<WalletIndexVM> GetWalletIndex(long userId)
    {
        var wallet = await GetOrCreateWallet(userId);
        var transactions = await db.GiaoDichVis.AsNoTracking()
            .Where(t => t.ViId == wallet.Id)
            .OrderByDescending(t => t.Id)
            .Take(100)
            .ToListAsync();
        var deposits = await db.NapTienVis.AsNoTracking()
            .Include(d => d.GiaoDichCong)
            .Where(d => d.ViId == wallet.Id)
            .OrderByDescending(d => d.Id)
            .Take(20)
            .ToListAsync();
        var withdrawals = await db.YeuCauRutTiens.AsNoTracking()
            .Where(w => w.ViId == wallet.Id)
            .OrderByDescending(w => w.Id)
            .Take(20)
            .ToListAsync();
        var refunds = await db.HoanTiens.AsNoTracking()
            .Include(h => h.ThanhToanDon).ThenInclude(p => p.DonDatSan)
            .Where(h => h.ThanhToanDon.NguoiThanhToanId == userId || h.ThanhToanDon.DonDatSan.NguoiDungId == userId)
            .OrderByDescending(h => h.Id)
            .Take(20)
            .ToListAsync();

        var ledgerTotals = await db.GiaoDichVis.AsNoTracking()
            .Where(t => t.ViId == wallet.Id)
            .GroupBy(t => t.LoaiGiaoDich)
            .Select(g => new { Type = g.Key, Sum = g.Sum(x => x.SoTien) })
            .ToListAsync();

        return new WalletIndexVM
        {
            Wallet = wallet,
            Transactions = transactions,
            Deposits = deposits,
            Withdrawals = withdrawals,
            Refunds = refunds,
            SePayConfigured = vietQr.IsConfigured,
            CanWithdraw = await CanUserWithdrawAsync(userId),
            TotalDeposited = ledgerTotals.Where(x => x.Type == "NAP").Sum(x => x.Sum),
            TotalSpent = ledgerTotals.Where(x => x.Type == "CHI_TRA").Sum(x => x.Sum),
            TotalRefunded = ledgerTotals.Where(x => x.Type == "HOAN").Sum(x => x.Sum),
            TotalWithdrawn = ledgerTotals.Where(x => x.Type == "RUT").Sum(x => x.Sum)
        };
    }

    public Task<bool> CanUserWithdrawAsync(long userId) =>
        db.CoSos.AnyAsync(c => c.ChuSoHuuId == userId && c.TrangThaiDuyet == "DA_DUYET");

    public async Task<long> CreateDepositQr(long userId, decimal amount)
    {
        if (amount < 1000 || amount > 100000000 || decimal.Round(amount, 2) != amount)
            throw new BusinessException("Số tiền nạp ví phải từ 1.000 đến 100.000.000 đ.");

        var wallet = await GetOrCreateWallet(userId);
        if (wallet.TrangThai != "HOAT_DONG")
            throw new BusinessException("Ví hiện đang bị khóa, không thể nạp tiền.");

        if (!vietQr.IsConfigured && !sepayOptions.Value.AllowTestWithoutSecrets)
            throw new BusinessException("Cổng VietQR SePay chưa được cấu hình thông tin tài khoản nhận.");

        var now = await ServerNowAsync();
        var expireMinutes = Math.Clamp(sepayOptions.Value.QrExpireMinutes, 1, 60);
        var paymentCode = $"QSBW{Guid.NewGuid().ToString("N")[..12].ToUpperInvariant()}";

        await using var tx = await db.Database.BeginTransactionAsync();
        var gatewayTx = new GiaoDichCongThanhToan
        {
            MaDonHangCong = paymentCode,
            NguoiDungId = userId,
            CongThanhToan = "SEPAY",
            SoTien = amount,
            LoaiThanhToan = "THU_TIEN",
            TrangThai = "KHOI_TAO",
            NgayTao = now,
            NgayCapNhat = now,
            ThoiGianHetHanQr = now.AddMinutes(expireMinutes),
            NoiDungChuyenKhoan = paymentCode
        };
        db.GiaoDichCongThanhToans.Add(gatewayTx);
        await db.SaveChangesAsync();

        db.NapTienVis.Add(new NapTienVi
        {
            ViId = wallet.Id,
            GiaoDichCongId = gatewayTx.Id,
            SoTien = amount,
            TrangThai = "KHOI_TAO",
            NgayTao = now
        });
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        return gatewayTx.Id;
    }

    public async Task<long> PayBookingWithWallet(long userId, PayWalletForm form)
    {
        if (string.IsNullOrWhiteSpace(form.Key) || form.Key.Length > 100)
            throw new BusinessException("Khóa giao dịch không hợp lệ.");
        if (form.Purpose is not ("COC" or "THANH_TOAN" or "BO_SUNG"))
            throw new BusinessException("Mục đích thanh toán không hợp lệ.");

        await GetOrCreateWallet(userId);
        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        long? courtIdToNotify = null;
        long paymentId = 0;
        string orderCode = "";
        decimal confirmedPaidAmount = 0m;
        long confirmedOrderId = 0;

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync(
            "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'QLSB:LICH_SAN',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=10000; IF @r<0 THROW 51305,N'Lịch đang được thao tác, hãy thử lại.',1;");

        var existingPayment = await db.ThanhToanDons.SingleOrDefaultAsync(p => p.KhoaChongLap == form.Key);
        if (existingPayment is not null)
        {
            if (existingPayment.DonDatSanId != form.OrderId || existingPayment.NguoiThanhToanId != userId || existingPayment.PhuongThuc != "VI")
                throw new BusinessException("Khóa thanh toán đã được dùng cho yêu cầu khác.");
            await tx.CommitAsync();
            return existingPayment.Id;
        }

        var order = await db.DonDatSans.Include(d => d.ChiTietDatSans)
            .SingleOrDefaultAsync(d => d.Id == form.OrderId)
            ?? throw new BusinessException("Không tìm thấy đơn đặt sân.");

        if (order.NguoiDungId != userId)
            throw new FacilityAccessException();

        if (!string.IsNullOrEmpty(form.Version) && Convert.ToBase64String(order.RowVersion) != form.Version)
            throw new BusinessException("Đơn đã thay đổi. Vui lòng tải lại trang trước khi thanh toán.");

        if (order.TrangThai is not ("CHO_THANH_TOAN" or "DA_XAC_NHAN" or "DANG_SU_DUNG"))
            throw new BusinessException("Trạng thái đơn hiện tại không thể thanh toán.");

        var now = await ServerNowAsync();
        if (order.TrangThai == "CHO_THANH_TOAN" && (order.ThoiGianHetHanGiuCho is null || order.ThoiGianHetHanGiuCho <= now))
            throw new BusinessException("Đơn đã hết hạn giữ chỗ.");

        var paid = await OrderFinance.NetPaidAsync(db, order.Id);
        var totalDue = OrderFinance.GrandTotalDue(order);
        var requiredDeposit = OrderFinance.RequiredDeposit(order);
        var remaining = totalDue - paid;
        if (remaining <= 0)
            throw new BusinessException("Đơn đã thanh toán đủ.");

        decimal amountToPay = form.Purpose == "COC" && order.TrangThai == "CHO_THANH_TOAN" && requiredDeposit > paid
            ? Math.Min(remaining, requiredDeposit - paid)
            : remaining;
        if (amountToPay <= 0)
            amountToPay = remaining;

        if (order.TrangThai == "CHO_THANH_TOAN" && paid + amountToPay < requiredDeposit)
            throw new BusinessException("Lần thanh toán đầu phải đạt ít nhất tiền cọc yêu cầu (bao gồm cọc đồ thuê nếu có).");

        var lockedWallet = await LockWalletByUserIdAsync(userId);
        if (lockedWallet.TrangThai != "HOAT_DONG")
            throw new BusinessException("Ví đang bị khóa.");
        if (lockedWallet.SoDuKhaDung < amountToPay)
            throw new InsufficientWalletBalanceException(lockedWallet.SoDuKhaDung, amountToPay);

        var ledgerEntry = CreateLedgerEntry(
            lockedWallet,
            "CHI_TRA",
            amountToPay,
            $"W:{form.Key}",
            $"Thanh toán đơn {order.MaDatSan}",
            now);
        db.GiaoDichVis.Add(ledgerEntry);
        await db.SaveChangesAsync();

        var activeSlots = order.ChiTietDatSans.Where(c => c.TrangThaiSlot is not ("DA_DOI" or "DA_HUY")).ToList();
        if (order.TrangThai == "CHO_THANH_TOAN" && paid + amountToPay >= requiredDeposit)
        {
            order.TrangThai = "DA_XAC_NHAN";
            order.ThoiGianHetHanGiuCho = null;
            order.NgayCapNhat = now;
            foreach (var c in activeSlots)
            {
                c.TrangThaiSlot = "DA_XAC_NHAN";
                c.NgayCapNhat = now;
            }
            if (vouchers is not null)
                await vouchers.ConfirmVoucherUsageInTxAsync(order.Id, now);
            courtIdToNotify = activeSlots.FirstOrDefault()?.SanId;
        }
        else
        {
            order.NgayCapNhat = now;
        }
        OrderFinance.SyncRentalDepositCaptured(order, paid + amountToPay);

        var payment = new ThanhToanDon
        {
            MaThanhToan = Guid.NewGuid().ToString("N"),
            DonDatSanId = order.Id,
            NguoiThanhToanId = userId,
            GiaoDichViId = ledgerEntry.Id,
            PhuongThuc = "VI",
            MucDich = form.Purpose,
            SoTien = amountToPay,
            KhoaChongLap = form.Key,
            TrangThai = "THANH_CONG",
            NgayTao = now,
            NgayThanhToan = now
        };
        db.ThanhToanDons.Add(payment);
        await db.SaveChangesAsync();
        var unlockedBooking = await OrderFinance.FinalizeNoShowSettlementAndUnlockAsync(db, order, paid + amountToPay, now);
        await db.SaveChangesAsync();
        paymentId = payment.Id;
        orderCode = order.MaDatSan;
        confirmedPaidAmount = amountToPay;
        confirmedOrderId = order.Id;

        await tx.CommitAsync();

        if (updates is not null)
        {
            if (courtIdToNotify.HasValue)
                await updates.Calendar(courtIdToNotify.Value);
            await updates.PaymentChanged(order.Id, userId);
        }

        if (notifications is not null && courtIdToNotify.HasValue)
        {
            await notifications.TaoThongBaoAsync(
                userId,
                $"Xác nhận thanh toán #{orderCode}",
                $"Đơn {orderCode} đã thanh toán {confirmedPaidAmount:N0} đ qua ví điện tử và xác nhận thành công.",
                NotificationTypes.XacNhan,
                $"/Bookings/Details/{confirmedOrderId}",
                $"NOTIF:ORDER_CONFIRMED:{confirmedOrderId}",
                confirmedOrderId,
                "DON_DAT_SAN");
        }
        if (notifications is not null && unlockedBooking)
        {
            await notifications.TaoThongBaoAsync(
                userId,
                "Đã mở khóa quyền đặt sân",
                $"Bạn đã hoàn tất khoản nợ của đơn {orderCode}. Tài khoản đã có thể tiếp tục đặt sân mới.",
                NotificationTypes.HeThong,
                "/Courts",
                $"NOTIF:UNLOCK_BOOKING:{confirmedOrderId}",
                confirmedOrderId,
                "DON_DAT_SAN");
        }

        return paymentId;
    }

    public async Task<long> RequestWithdrawal(long userId, WithdrawForm form)
    {
        if (!await CanUserWithdrawAsync(userId))
            throw new BusinessException("Tính năng rút tiền hiện chỉ dành cho Chủ sân có cơ sở đã duyệt.");
        if (form.Amount < 10000 || form.Amount > 100000000 || decimal.Round(form.Amount, 2) != form.Amount)
            throw new BusinessException("Số tiền rút phải từ 10.000 đến 100.000.000 đ và tối đa 2 chữ số thập phân.");
        var bankName = form.BankName?.Trim() ?? "";
        var accountNumber = form.AccountNumber?.Trim() ?? "";
        var accountHolder = form.AccountHolder?.Trim() ?? "";
        if (bankName.Length is < 2 or > 100 || !Regex.IsMatch(bankName, @"^[\p{L}0-9\s\-\.&()]+$") || !Regex.IsMatch(bankName, @"\p{L}"))
            throw new BusinessException("Tên hoặc mã ngân hàng không hợp lệ.");
        if (!Regex.IsMatch(accountNumber, @"^[0-9]{6,20}$"))
            throw new BusinessException("Số tài khoản ngân hàng phải gồm 6–20 chữ số.");
        if (accountHolder.Length is < 2 or > 100 || !Regex.IsMatch(accountHolder, @"^[\p{L}0-9\s.'-]+$") || !Regex.IsMatch(accountHolder, @"\p{L}"))
            throw new BusinessException("Tên chủ tài khoản không hợp lệ.");
        if (form.Key is not null && form.Key.Length > 100)
            throw new BusinessException("Khóa chống lặp không hợp lệ.");

        var trimmedKey = string.IsNullOrWhiteSpace(form.Key) ? null : form.Key.Trim();
        var ledgerKey = trimmedKey is not null ? $"HOLD:{trimmedKey}" : $"HOLD:{Guid.NewGuid():N}";

        await GetOrCreateWallet(userId);
        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var lockedWallet = await LockWalletByUserIdAsync(userId);
        if (trimmedKey is not null)
        {
            var existingHold = await db.GiaoDichVis.SingleOrDefaultAsync(g => g.KhoaChongLap == ledgerKey);
            if (existingHold is not null)
            {
                var existingReq = await db.YeuCauRutTiens.SingleOrDefaultAsync(r => r.GiaoDichGiuTienId == existingHold.Id);
                if (existingReq is null || existingReq.ViId != lockedWallet.Id || existingReq.SoTien != form.Amount ||
                    !string.Equals(existingReq.TenNganHang, bankName, StringComparison.Ordinal) ||
                    !string.Equals(existingReq.SoTaiKhoan, accountNumber, StringComparison.Ordinal) ||
                    !string.Equals(existingReq.TenChuTaiKhoan, accountHolder, StringComparison.Ordinal))
                    throw new BusinessException("Khóa yêu cầu rút tiền đã được dùng cho giao dịch khác.");
                await tx.CommitAsync();
                return existingReq.Id;
            }
        }
        if (lockedWallet.TrangThai != "HOAT_DONG")
            throw new BusinessException("Ví đang bị khóa.");
        if (lockedWallet.SoDuKhaDung < form.Amount)
            throw new BusinessException($"Số dư khả dụng ({lockedWallet.SoDuKhaDung:N0} đ) không đủ để rút.");

        var now = await ServerNowAsync();
        var holdEntry = CreateLedgerEntry(
            lockedWallet,
            "GIU_TIEN",
            form.Amount,
            ledgerKey,
            $"Tạm giữ tiền cho yêu cầu rút về {bankName} - {accountNumber}",
            now);
        db.GiaoDichVis.Add(holdEntry);
        await db.SaveChangesAsync();

        var request = new YeuCauRutTien
        {
            ViId = lockedWallet.Id,
            SoTien = form.Amount,
            TenNganHang = bankName,
            SoTaiKhoan = accountNumber,
            TenChuTaiKhoan = accountHolder,
            TrangThai = "CHO_DUYET",
            NgayTao = now,
            GiaoDichGiuTienId = holdEntry.Id
        };
        db.YeuCauRutTiens.Add(request);
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        return request.Id;
    }

    public async Task CancelDeposit(long userId, long gatewayTxId)
    {
        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var gw = await db.GiaoDichCongThanhToans
            .FromSqlInterpolated($"SELECT * FROM dbo.Giao_Dich_Cong_Thanh_Toan WITH (UPDLOCK, HOLDLOCK) WHERE id = {gatewayTxId}")
            .SingleOrDefaultAsync()
            ?? throw new BusinessException("Không tìm thấy yêu cầu nạp ví.");

        var deposit = await db.NapTienVis
            .FromSqlInterpolated($"SELECT * FROM dbo.Nap_Tien_Vi WITH (UPDLOCK, HOLDLOCK) WHERE giao_dich_cong_id = {gatewayTxId}")
            .SingleOrDefaultAsync()
            ?? throw new BusinessException("Giao dịch này không phải yêu cầu nạp ví.");

        var wallet = await db.ViNguoiDungs.AsNoTracking().SingleAsync(w => w.Id == deposit.ViId);
        if (wallet.NguoiDungId != userId)
            throw new FacilityAccessException();

        if (deposit.TrangThai == "THANH_CONG" || gw.TrangThai == "THANH_CONG")
            throw new BusinessException("Giao dịch nạp tiền đã hoàn tất, không thể hủy.");

        if (deposit.TrangThai != "KHOI_TAO" || gw.TrangThai != "KHOI_TAO")
            throw new BusinessException("Yêu cầu nạp tiền này đã được xử lý hoặc đã hủy trước đó.");

        var now = await ServerNowAsync();
        deposit.TrangThai = "DA_HUY";
        gw.TrangThai = "DA_HUY";
        gw.NgayCapNhat = now;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task CancelWithdrawal(long userId, long requestId)
    {
        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var request = await db.YeuCauRutTiens
            .FromSqlInterpolated($"SELECT * FROM dbo.Yeu_Cau_Rut_Tien WITH (UPDLOCK, HOLDLOCK) WHERE id = {requestId}")
            .SingleOrDefaultAsync()
            ?? throw new BusinessException("Không tìm thấy yêu cầu rút tiền.");

        var lockedWallet = await LockWalletByIdAsync(request.ViId);
        if (lockedWallet.NguoiDungId != userId)
            throw new FacilityAccessException();

        if (request.TrangThai != "CHO_DUYET")
            throw new BusinessException("Chỉ có thể hủy yêu cầu rút tiền đang chờ duyệt.");

        if (lockedWallet.SoDuDongBang < request.SoTien)
            throw new BusinessException("Số dư đóng băng của ví không đủ để giải tỏa.");

        var now = await ServerNowAsync();
        var releaseEntry = CreateLedgerEntry(
            lockedWallet,
            "GIAI_TOA",
            request.SoTien,
            $"WD:{request.Id}:USER_CANCEL",
            $"Chủ ví hủy yêu cầu rút tiền #{request.Id}",
            now);
        db.GiaoDichVis.Add(releaseEntry);
        await db.SaveChangesAsync();

        request.TrangThai = "DA_HUY";
        request.NgayXuLy = now;
        request.GiaoDichKetThucId = releaseEntry.Id;
        request.LyDoTuChoi = "Chủ ví tự hủy yêu cầu trước khi duyệt";
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        if (updates is not null)
            await updates.PaymentChanged(null, lockedWallet.NguoiDungId);
    }

    public async Task ProcessWithdrawal(long adminId, ProcessWithdrawalForm form)
    {
        if (!await db.NguoiDungs.AnyAsync(u => u.Id == adminId && u.TrangThai && u.NguoiDungVaiTros.Any(r => r.VaiTro.MaVaiTro == "ADMIN")))
            throw new FacilityAccessException();

        if (!form.Approve && string.IsNullOrWhiteSpace(form.RejectReason))
            throw new BusinessException("Vui lòng nhập lý do từ chối yêu cầu rút tiền.");

        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var request = await db.YeuCauRutTiens
            .FromSqlInterpolated($"SELECT * FROM dbo.Yeu_Cau_Rut_Tien WITH (UPDLOCK, HOLDLOCK) WHERE id = {form.RequestId}")
            .SingleOrDefaultAsync()
            ?? throw new BusinessException("Không tìm thấy yêu cầu rút tiền.");

        if (request.TrangThai != "CHO_DUYET")
            throw new BusinessException("Yêu cầu rút tiền này đã được xử lý trước đó.");

        var lockedWallet = await db.ViNguoiDungs
            .FromSqlInterpolated($"SELECT * FROM dbo.Vi_Nguoi_Dung WITH (UPDLOCK, HOLDLOCK) WHERE id = {request.ViId}")
            .SingleAsync();

        if (lockedWallet.NguoiDungId == adminId)
            throw new BusinessException("Quản trị viên không thể tự duyệt hoặc từ chối yêu cầu rút tiền của chính mình.");

        if (lockedWallet.SoDuDongBang < request.SoTien)
            throw new BusinessException("Số dư đóng băng của ví không đủ để xử lý yêu cầu rút.");

        var now = await ServerNowAsync();
        var ledgerType = form.Approve ? "RUT" : "GIAI_TOA";
        var note = form.Approve
            ? $"Chuyển khoản rút tiền #{request.Id} về {request.TenNganHang} - {request.SoTaiKhoan}"
            : $"Từ chối rút tiền #{request.Id}: {form.RejectReason?.Trim()}";

        var endEntry = CreateLedgerEntry(
            lockedWallet,
            ledgerType,
            request.SoTien,
            $"WD:{request.Id}:{ledgerType}",
            note,
            now);
        db.GiaoDichVis.Add(endEntry);
        await db.SaveChangesAsync();

        request.NhanVienDuyetId = adminId;
        request.NgayXuLy = now;
        request.GiaoDichKetThucId = endEntry.Id;
        request.TrangThai = form.Approve ? "THANH_CONG" : "TU_CHOI";
        if (!form.Approve)
            request.LyDoTuChoi = form.RejectReason?.Trim();

        await db.SaveChangesAsync();
        await tx.CommitAsync();

        if (updates is not null)
            await updates.PaymentChanged(null, lockedWallet.NguoiDungId);
    }

    public async Task<ViNguoiDung> LockOrCreateWalletAsync(long userId, DateTime now)
    {
        var wallet = await db.ViNguoiDungs
            .FromSqlInterpolated($"SELECT * FROM dbo.Vi_Nguoi_Dung WITH (UPDLOCK, HOLDLOCK) WHERE nguoi_dung_id = {userId}")
            .SingleOrDefaultAsync();
        if (wallet is not null)
            return wallet;

        wallet = new ViNguoiDung
        {
            NguoiDungId = userId,
            SoDuKhaDung = 0m,
            SoDuDongBang = 0m,
            TrangThai = "HOAT_DONG",
            NgayTao = now,
            NgayCapNhat = now
        };
        db.ViNguoiDungs.Add(wallet);
        await db.SaveChangesAsync();
        return wallet;
    }

    public Task<ViNguoiDung> LockWalletByUserIdAsync(long userId) =>
        db.ViNguoiDungs
            .FromSqlInterpolated($"SELECT * FROM dbo.Vi_Nguoi_Dung WITH (UPDLOCK, HOLDLOCK) WHERE nguoi_dung_id = {userId}")
            .SingleAsync();

    public Task<ViNguoiDung> LockWalletByIdAsync(long walletId) =>
        db.ViNguoiDungs
            .FromSqlInterpolated($"SELECT * FROM dbo.Vi_Nguoi_Dung WITH (UPDLOCK, HOLDLOCK) WHERE id = {walletId}")
            .SingleAsync();

    public static GiaoDichVi CreateLedgerEntry(
        ViNguoiDung wallet,
        string type,
        decimal amount,
        string idempotencyKey,
        string? note,
        DateTime now)
    {
        if (amount <= 0)
            throw new BusinessException("Số tiền giao dịch ví phải lớn hơn 0.");

        var availBefore = wallet.SoDuKhaDung;
        var frozenBefore = wallet.SoDuDongBang;
        decimal availAfter = availBefore;
        decimal frozenAfter = frozenBefore;

        switch (type)
        {
            case "NAP":
            case "HOAN":
                availAfter = availBefore + amount;
                break;
            case "CHI_TRA":
                if (availBefore < amount)
                    throw new BusinessException("Số dư khả dụng không đủ.");
                availAfter = availBefore - amount;
                break;
            case "GIU_TIEN":
                if (availBefore < amount)
                    throw new BusinessException("Số dư khả dụng không đủ để tạm giữ.");
                availAfter = availBefore - amount;
                frozenAfter = frozenBefore + amount;
                break;
            case "GIAI_TOA":
                if (frozenBefore < amount)
                    throw new BusinessException("Số dư đóng băng không đủ để giải tỏa.");
                availAfter = availBefore + amount;
                frozenAfter = frozenBefore - amount;
                break;
            case "RUT":
                if (frozenBefore < amount)
                    throw new BusinessException("Số dư đóng băng không đủ để hoàn tất rút tiền.");
                frozenAfter = frozenBefore - amount;
                break;
            default:
                throw new BusinessException("Loại giao dịch ví không hợp lệ.");
        }

        wallet.SoDuKhaDung = availAfter;
        wallet.SoDuDongBang = frozenAfter;
        wallet.NgayCapNhat = now;

        return new GiaoDichVi
        {
            ViId = wallet.Id,
            MaGiaoDich = Guid.NewGuid().ToString("N"),
            LoaiGiaoDich = type,
            SoTien = amount,
            SoDuTruoc = availBefore,
            SoDuSau = availAfter,
            SoDuDongBangTruoc = frozenBefore,
            SoDuDongBangSau = frozenAfter,
            NoiDung = note,
            TrangThai = "DA_GHI_SO",
            NgayTao = now,
            KhoaChongLap = idempotencyKey
        };
    }
}
