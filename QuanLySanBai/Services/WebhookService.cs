using System.Data;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Services;

public class WebhookService(
    QuanLySanBaiContext db,
    SePayService sePay,
    WalletService walletService,
    RealtimeUpdates? updates = null,
    INotificationService? notifications = null,
    IVoucherService? vouchers = null)
{
    private async Task<DateTime> ServerNowAsync() =>
        await db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync();

    public async Task<WebhookProcessResult> ProcessSePayWebhook(string rawBody, string? authorizationHeader)
    {
        var now = await ServerNowAsync();

        if (!sePay.VerifyAuthorization(authorizationHeader))
        {
            var authNote = string.IsNullOrWhiteSpace(authorizationHeader)
                ? "Thiếu header Authorization."
                : $"Sai Apikey (nhận {authorizationHeader.Length} ký tự).";
            await SaveStandaloneLogAsync("SEPAY", null, null, null, null, null, null, null, "SAI_CHU_KY", authNote, rawBody, now);
            return new WebhookProcessResult
            {
                StatusCode = 401,
                Success = false,
                ProcessingStatus = "SAI_CHU_KY",
                Message = "Unauthorized"
            };
        }

        var payload = sePay.ParsePayload(rawBody);
        if (payload is null || payload.Id <= 0 || payload.TransferAmount <= 0)
        {
            await SaveStandaloneLogAsync("SEPAY", payload?.Id, null, null, payload?.TransferType, payload?.AccountNumber, payload?.TransferAmount, payload?.Content, "LOI_XU_LY", "Payload JSON không hợp lệ.", rawBody, now);
            return new WebhookProcessResult
            {
                StatusCode = 400,
                Success = false,
                ProcessingStatus = "LOI_XU_LY",
                Message = "Invalid payload"
            };
        }

        var extractedCode = sePay.ExtractPaymentCode(payload);

        if (!sePay.AccountMatches(payload.AccountNumber, payload.SubAccount))
        {
            await SaveStandaloneLogAsync("SEPAY", payload.Id, extractedCode, null, payload.TransferType, payload.AccountNumber, payload.TransferAmount, payload.Content, "SAI_TAI_KHOAN", "Số tài khoản nhận không khớp cấu hình.", rawBody, now);
            return OkResult("SAI_TAI_KHOAN", "Account mismatch");
        }

        if (string.Equals(payload.TransferType, "out", StringComparison.OrdinalIgnoreCase))
            return await ProcessOutgoingWebhookAsync(payload, rawBody, now);

        if (!string.Equals(payload.TransferType, "in", StringComparison.OrdinalIgnoreCase))
        {
            await SaveStandaloneLogAsync("SEPAY", payload.Id, extractedCode, null, payload.TransferType, payload.AccountNumber, payload.TransferAmount, payload.Content, "BO_QUA_TIEN_RA", "Bỏ qua giao dịch không phải tiền vào.", rawBody, now);
            return OkResult("BO_QUA_TIEN_RA", "Ignored non-incoming transfer");
        }

        if (db.ChangeTracker.HasChanges())
            db.ChangeTracker.Clear();

        long? notifyOrderId = null;
        long? notifyUserId = null;
        long? notifyCourtId = null;
        bool orderConfirmed = false;
        string orderCode = "";
        decimal confirmedPaidAmount = 0m;

        try
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync(
                "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'QLSB:LICH_SAN',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=10000; IF @r<0 THROW 51305,N'Hệ thống đang bận, vui lòng thử lại.',1;");

            var sepayIdStr = payload.Id.ToString();
            var existingBySepay = await db.GiaoDichCongThanhToans
                .SingleOrDefaultAsync(g => g.SepayTransactionId == payload.Id || (g.CongThanhToan == "SEPAY" && g.MaGiaoDichNganHang == sepayIdStr));

            if (existingBySepay is not null)
            {
                db.NhatKyWebhooks.Add(BuildLog(payload, extractedCode, existingBySepay.Id, "TRUNG_LAP", "Giao dịch SePay đã được xử lý trước đó.", rawBody, now));
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return new WebhookProcessResult
                {
                    StatusCode = 200,
                    Success = true,
                    ProcessingStatus = "TRUNG_LAP",
                    Message = "Duplicate transaction ignored",
                    GatewayTxId = existingBySepay.Id
                };
            }

            if (string.IsNullOrEmpty(extractedCode))
            {
                db.NhatKyWebhooks.Add(BuildLog(payload, null, null, "KHONG_TIM_THAY_MA", "Không tìm thấy mã thanh toán QSB trong nội dung chuyển khoản.", rawBody, now));
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return new WebhookProcessResult
                {
                    StatusCode = 200,
                    Success = true,
                    ProcessingStatus = "KHONG_TIM_THAY_MA",
                    Message = "Payment code not found"
                };
            }

            var gatewayTx = await db.GiaoDichCongThanhToans
                .FromSqlInterpolated($"SELECT * FROM dbo.Giao_Dich_Cong_Thanh_Toan WITH (UPDLOCK, HOLDLOCK) WHERE ma_don_hang_cong = {extractedCode}")
                .SingleOrDefaultAsync();

            if (gatewayTx is null)
            {
                db.NhatKyWebhooks.Add(BuildLog(payload, extractedCode, null, "KHONG_TIM_THAY_MA", "Không tìm thấy yêu cầu thanh toán khớp mã.", rawBody, now));
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return new WebhookProcessResult
                {
                    StatusCode = 200,
                    Success = true,
                    ProcessingStatus = "KHONG_TIM_THAY_MA",
                    Message = "Gateway order not found"
                };
            }

            if (gatewayTx.TrangThai == "THANH_CONG")
            {
                db.NhatKyWebhooks.Add(BuildLog(payload, extractedCode, gatewayTx.Id, "TRUNG_LAP", "Yêu cầu thanh toán này đã thành công trước đó.", rawBody, now));
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return new WebhookProcessResult
                {
                    StatusCode = 200,
                    Success = true,
                    ProcessingStatus = "TRUNG_LAP",
                    Message = "Already succeeded",
                    GatewayTxId = gatewayTx.Id
                };
            }

            if (payload.TransferAmount < gatewayTx.SoTien)
            {
                db.NhatKyWebhooks.Add(BuildLog(payload, extractedCode, gatewayTx.Id, "THIEU_TIEN", $"Chuyển thiếu: nhận {payload.TransferAmount:N0}, yêu cầu {gatewayTx.SoTien:N0}.", rawBody, now));
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return new WebhookProcessResult
                {
                    StatusCode = 200,
                    Success = true,
                    ProcessingStatus = "THIEU_TIEN",
                    Message = "Insufficient transfer amount",
                    GatewayTxId = gatewayTx.Id
                };
            }

            // Case 1: Wallet Deposit
            var deposit = await db.NapTienVis.SingleOrDefaultAsync(n => n.GiaoDichCongId == gatewayTx.Id);
            if (deposit is not null)
            {
                if (deposit.TrangThai == "THANH_CONG")
                {
                    db.NhatKyWebhooks.Add(BuildLog(payload, extractedCode, gatewayTx.Id, "TRUNG_LAP", "Giao dịch nạp ví đã hoàn tất trước đó.", rawBody, now));
                    await db.SaveChangesAsync();
                    await tx.CommitAsync();
                    return new WebhookProcessResult { StatusCode = 200, Success = true, ProcessingStatus = "TRUNG_LAP", Message = "Already deposited", GatewayTxId = gatewayTx.Id };
                }

                var lockedWallet = await walletService.LockWalletByIdAsync(deposit.ViId);
                var ledgerEntry = WalletService.CreateLedgerEntry(
                    lockedWallet,
                    "NAP",
                    payload.TransferAmount,
                    $"SEPAY_DEP:{payload.Id}",
                    $"Nạp ví qua SePay ({extractedCode})",
                    now);
                db.GiaoDichVis.Add(ledgerEntry);
                await db.SaveChangesAsync();

                deposit.TrangThai = "THANH_CONG";
                deposit.GiaoDichViId = ledgerEntry.Id;
                deposit.NgayHoanTat = now;

                MarkGatewaySuccess(gatewayTx, payload, rawBody, now);
                var status = payload.TransferAmount > gatewayTx.SoTien ? "THUA_TIEN_DA_XU_LY" : "HOP_LE_DA_XU_LY";
                db.NhatKyWebhooks.Add(BuildLog(payload, extractedCode, gatewayTx.Id, status, "Nạp tiền vào ví thành công.", rawBody, now));
                await db.SaveChangesAsync();
                await tx.CommitAsync();

                notifyUserId = lockedWallet.NguoiDungId;
                if (updates is not null)
                    await updates.PaymentChanged(null, notifyUserId);

                return new WebhookProcessResult
                {
                    StatusCode = 200,
                    Success = true,
                    ProcessingStatus = status,
                    Message = "Wallet deposit confirmed",
                    UserId = notifyUserId,
                    GatewayTxId = gatewayTx.Id
                };
            }

            // Case 2: Booking Payment
            if (!gatewayTx.DonDatSanId.HasValue)
            {
                db.NhatKyWebhooks.Add(BuildLog(payload, extractedCode, gatewayTx.Id, "LOI_XU_LY", "Giao dịch cổng không gắn đơn đặt sân hay nạp ví.", rawBody, now));
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return new WebhookProcessResult { StatusCode = 200, Success = true, ProcessingStatus = "LOI_XU_LY", Message = "Orphan gateway transaction", GatewayTxId = gatewayTx.Id };
            }

            var order = await db.DonDatSans
                .FromSqlInterpolated($"SELECT * FROM dbo.Don_Dat_San WITH (UPDLOCK, HOLDLOCK) WHERE id = {gatewayTx.DonDatSanId.Value}")
                .SingleOrDefaultAsync();

            if (order is null)
            {
                db.NhatKyWebhooks.Add(BuildLog(payload, extractedCode, gatewayTx.Id, "LOI_XU_LY", "Không tìm thấy đơn đặt sân.", rawBody, now));
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return new WebhookProcessResult { StatusCode = 200, Success = true, ProcessingStatus = "LOI_XU_LY", Message = "Order not found" };
            }

            await db.Entry(order).Collection(d => d.ChiTietDatSans).LoadAsync();

            if (order.TrangThai == "DA_HUY")
            {
                gatewayTx.TrangThai = "DA_HUY";
                gatewayTx.SepayTransactionId = payload.Id;
                gatewayTx.MaGiaoDichNganHang = sepayIdStr;
                gatewayTx.MaSuKienCong = payload.ReferenceCode;
                gatewayTx.DuLieuWebhook = rawBody;
                gatewayTx.NgayCapNhat = now;
                var walletNote = await CreditLateWebhookToWalletAsync(order, payload, now, "Hoàn tiền SePay về muộn (đơn đã hủy)");
                db.NhatKyWebhooks.Add(BuildLog(payload, extractedCode, gatewayTx.Id, "DON_DA_HUY", $"Đơn đã bị hủy trước khi nhận webhook; không tự động xác nhận.{walletNote}", rawBody, now));
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                if (updates is not null && order.NguoiDungId.HasValue)
                    await updates.PaymentChanged(order.Id, order.NguoiDungId);
                return new WebhookProcessResult { StatusCode = 200, Success = true, ProcessingStatus = "DON_DA_HUY", Message = "Order already cancelled", OrderId = order.Id, UserId = order.NguoiDungId, GatewayTxId = gatewayTx.Id };
            }

            var paid = await OrderFinance.NetPaidAsync(db, order.Id);

            var isExpiredOrder = order.TrangThai == "HET_HAN" ||
                (order.TrangThai == "CHO_THANH_TOAN" && order.ThoiGianHetHanGiuCho.HasValue && order.ThoiGianHetHanGiuCho.Value <= now);

            var activeOrExpiredSlots = order.ChiTietDatSans
                .Where(c => c.TrangThaiSlot is not ("DA_DOI" or "DA_HUY"))
                .ToList();

            if (isExpiredOrder)
            {
                if (activeOrExpiredSlots.Count == 0)
                {
                    gatewayTx.TrangThai = "THAT_BAI";
                    gatewayTx.SepayTransactionId = payload.Id;
                    gatewayTx.MaGiaoDichNganHang = sepayIdStr;
                    gatewayTx.DuLieuWebhook = rawBody;
                    gatewayTx.NgayCapNhat = now;
                    var walletNote = await CreditLateWebhookToWalletAsync(order, payload, now, "Hoàn tiền SePay về muộn (đơn hết hạn không còn slot)");
                    db.NhatKyWebhooks.Add(BuildLog(payload, extractedCode, gatewayTx.Id, "LOI_XU_LY", $"Đơn hết hạn không còn chi tiết slot.{walletNote}", rawBody, now));
                    await db.SaveChangesAsync();
                    await tx.CommitAsync();
                    if (updates is not null && order.NguoiDungId.HasValue)
                        await updates.PaymentChanged(order.Id, order.NguoiDungId);
                    return new WebhookProcessResult { StatusCode = 200, Success = true, ProcessingStatus = "LOI_XU_LY", Message = "Expired order has no slots", OrderId = order.Id, UserId = order.NguoiDungId, GatewayTxId = gatewayTx.Id };
                }

                // Check if slots are still free before late confirmation
                foreach (var slot in activeOrExpiredSlots)
                {
                    var slotStart = VietnamTime.Start(slot.NgaySuDung, slot.GioBatDau);
                    var slotEnd = VietnamTime.End(slot.NgaySuDung, slot.GioKetThuc);

                    var otherBookings = await db.ChiTietDatSans.Include(c => c.DonDatSan)
                        .Where(c => c.DonDatSanId != order.Id && c.SanId == slot.SanId && c.NgaySuDung == slot.NgaySuDung &&
                            (c.TrangThaiSlot == "DA_XAC_NHAN" || c.TrangThaiSlot == "DA_CHECK_IN" || c.TrangThaiSlot == "HOAN_THANH" || c.TrangThaiSlot == "VANG_MAT" ||
                            (c.TrangThaiSlot == "GIU_CHO" && c.DonDatSan.ThoiGianHetHanGiuCho > now)))
                        .ToListAsync();

                    var hasOverlap = otherBookings.Any(b => VietnamTime.Start(b.NgaySuDung, b.GioBatDau) < slotEnd && slotStart < VietnamTime.End(b.NgaySuDung, b.GioKetThuc));
                    var hasLock = await db.LichKhoaSans.AnyAsync(l => l.SanId == slot.SanId && l.TrangThai == "DANG_AP_DUNG" && l.BatDauLuc < slotEnd && slotStart < l.KetThucLuc);

                    if (hasOverlap || hasLock)
                    {
                        gatewayTx.TrangThai = "THAT_BAI";
                        gatewayTx.SepayTransactionId = payload.Id;
                        gatewayTx.MaGiaoDichNganHang = sepayIdStr;
                        gatewayTx.DuLieuWebhook = rawBody;
                        gatewayTx.NgayCapNhat = now;
                        if (vouchers is not null)
                            await vouchers.ReleaseVoucherInTxAsync(order.Id, now);
                        var walletNote = await CreditLateWebhookToWalletAsync(order, payload, now, "Hoàn tiền SePay về muộn (khung giờ đã có người đặt/khóa)");
                        db.NhatKyWebhooks.Add(BuildLog(payload, extractedCode, gatewayTx.Id, "LOI_XU_LY", $"Webhook đến muộn và khung giờ đã có người đặt/khóa.{walletNote}", rawBody, now));
                        await db.SaveChangesAsync();
                        await tx.CommitAsync();
                        if (updates is not null && order.NguoiDungId.HasValue)
                            await updates.PaymentChanged(order.Id, order.NguoiDungId);
                        return new WebhookProcessResult { StatusCode = 200, Success = true, ProcessingStatus = "LOI_XU_LY", Message = "Late webhook slot conflict", OrderId = order.Id, UserId = order.NguoiDungId, GatewayTxId = gatewayTx.Id };
                    }
                }

                // Slot is still free: restore order prices (and reclaim released voucher if still valid/available)
                if (order.TrangThai == "HET_HAN" && order.TongTienSan == 0)
                {
                    order.TongTienSan = activeOrExpiredSlots.Sum(s => s.GiaThue);
                    if (vouchers is not null)
                        await vouchers.TryReclaimReleasedVoucherInTxAsync(order, now);
                    var bangGia = await db.BangGia.AsNoTracking().SingleOrDefaultAsync(b => b.Id == activeOrExpiredSlots[0].BangGiaId);
                    var maxDeposit = Math.Max(0m, order.TongTienSan + order.TongTienDichVu + order.TongPhiPhat - order.TienGiamGia);
                    order.TienCocYeuCau = Math.Min(maxDeposit, bangGia?.TienCocToiThieu ?? Math.Min(gatewayTx.SoTien, maxDeposit));
                }
            }

            var totalDue = OrderFinance.GrandTotalDue(order);
            var requiredDeposit = OrderFinance.RequiredDeposit(order);
            var remaining = Math.Max(0m, totalDue - paid);

            if (order.TrangThai == "HOAN_THANH" || remaining <= 0)
            {
                gatewayTx.TrangThai = "DA_HUY";
                gatewayTx.SepayTransactionId = payload.Id;
                gatewayTx.MaGiaoDichNganHang = sepayIdStr;
                gatewayTx.DuLieuWebhook = rawBody;
                gatewayTx.NgayCapNhat = now;
                db.NhatKyWebhooks.Add(BuildLog(payload, extractedCode, gatewayTx.Id, "DON_DA_THANH_TOAN", "Đơn đã thanh toán đủ trước đó; không xác nhận hai lần.", rawBody, now));
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return new WebhookProcessResult { StatusCode = 200, Success = true, ProcessingStatus = "DON_DA_THANH_TOAN", Message = "Order already paid", OrderId = order.Id, GatewayTxId = gatewayTx.Id };
            }

            var appliedAmount = Math.Min(payload.TransferAmount, remaining);
            var excessAmount = payload.TransferAmount - appliedAmount;

            var mucDich = (order.TrangThai is "CHO_THANH_TOAN" or "HET_HAN") && paid == 0 && appliedAmount < remaining
                ? "COC"
                : (paid > 0 ? "BO_SUNG" : "THANH_TOAN");

            MarkGatewaySuccess(gatewayTx, payload, rawBody, now);

            var payment = new ThanhToanDon
            {
                MaThanhToan = Guid.NewGuid().ToString("N"),
                DonDatSanId = order.Id,
                NguoiThanhToanId = order.NguoiDungId,
                GiaoDichCongId = gatewayTx.Id,
                PhuongThuc = "CONG_THANH_TOAN",
                MucDich = mucDich,
                SoTien = appliedAmount,
                MaThamChieuNgoai = payload.ReferenceCode ?? sepayIdStr,
                KhoaChongLap = $"SEPAY:{payload.Id}",
                TrangThai = "THANH_CONG",
                NgayTao = now,
                NgayThanhToan = now
            };
            db.ThanhToanDons.Add(payment);

            if (order.TrangThai is "CHO_THANH_TOAN" or "HET_HAN")
            {
                if (paid + appliedAmount >= requiredDeposit)
                {
                    order.TrangThai = "DA_XAC_NHAN";
                    order.ThoiGianHetHanGiuCho = null;
                    order.NgayCapNhat = now;
                    foreach (var s in activeOrExpiredSlots)
                    {
                        s.TrangThaiSlot = "DA_XAC_NHAN";
                        s.NgayCapNhat = now;
                    }
                    if (vouchers is not null)
                        await vouchers.ConfirmVoucherUsageInTxAsync(order.Id, now);
                    notifyCourtId = activeOrExpiredSlots.FirstOrDefault()?.SanId;
                    orderConfirmed = true;
                }
            }
            else
            {
                order.NgayCapNhat = now;
            }
            OrderFinance.SyncRentalDepositCaptured(order, paid + appliedAmount);

            if (excessAmount > 0 && order.NguoiDungId.HasValue)
            {
                await db.SaveChangesAsync();
                var lockedWallet = await walletService.LockOrCreateWalletAsync(order.NguoiDungId.Value, now);
                var excessLedger = WalletService.CreateLedgerEntry(
                    lockedWallet,
                    "NAP",
                    excessAmount,
                    $"SEPAY_EXCESS:{payload.Id}",
                    $"Tiền chuyển thừa đơn {order.MaDatSan} tự động cộng ví",
                    now);
                db.GiaoDichVis.Add(excessLedger);
            }

            var logStatus = excessAmount > 0 ? "THUA_TIEN_DA_XU_LY" : "HOP_LE_DA_XU_LY";
            var logNote = isExpiredOrder
                ? "Webhook đến muộn (QR/giữ chỗ hết hạn), slot vẫn trống nên đã xác nhận đơn."
                : (excessAmount > 0 ? $"Chuyển thừa {excessAmount:N0} đ; phần hợp lệ đã ghi nhận." : "Thanh toán đơn thành công.");

            db.NhatKyWebhooks.Add(BuildLog(payload, extractedCode, gatewayTx.Id, logStatus, logNote, rawBody, now));
            await db.SaveChangesAsync();
            var unlockedBooking = await OrderFinance.FinalizeNoShowSettlementAndUnlockAsync(db, order, paid + appliedAmount, now);
            await db.SaveChangesAsync();
            await tx.CommitAsync();

            notifyOrderId = order.Id;
            notifyUserId = order.NguoiDungId;
            orderCode = order.MaDatSan;
            confirmedPaidAmount = appliedAmount;

            if (updates is not null)
            {
                if (notifyCourtId.HasValue)
                    await updates.Calendar(notifyCourtId.Value);
                await updates.PaymentChanged(notifyOrderId, notifyUserId);
            }

            if (notifications is not null && orderConfirmed && notifyUserId.HasValue && notifyOrderId.HasValue)
            {
                await notifications.TaoThongBaoAsync(
                    notifyUserId.Value,
                    $"Xác nhận thanh toán #{orderCode}",
                    $"Đơn {orderCode} đã nhận {confirmedPaidAmount:N0} đ qua chuyển khoản VietQR/SePay và xác nhận thành công.",
                    NotificationTypes.XacNhan,
                    $"/Bookings/Details/{notifyOrderId.Value}",
                    $"NOTIF:ORDER_CONFIRMED:{notifyOrderId.Value}",
                    notifyOrderId.Value,
                    "DON_DAT_SAN");
            }
            if (notifications is not null && unlockedBooking && notifyUserId.HasValue && notifyOrderId.HasValue)
            {
                await notifications.TaoThongBaoAsync(
                    notifyUserId.Value,
                    "Đã mở khóa quyền đặt sân",
                    $"Bạn đã thanh toán xong khoản nợ đơn {orderCode}. Tài khoản đã được mở khóa đặt sân.",
                    NotificationTypes.HeThong,
                    "/Courts",
                    $"NOTIF:UNLOCK_BOOKING:{notifyOrderId.Value}",
                    notifyOrderId.Value,
                    "DON_DAT_SAN");
            }

            return new WebhookProcessResult
            {
                StatusCode = 200,
                Success = true,
                ProcessingStatus = logStatus,
                Message = "Order payment confirmed",
                OrderId = notifyOrderId,
                UserId = notifyUserId,
                CourtId = notifyCourtId,
                GatewayTxId = gatewayTx.Id
            };
        }
        catch (Exception ex) when (ex is DbUpdateException or SqlException && IsUniqueViolation(ex))
        {
            db.ChangeTracker.Clear();
            await SaveStandaloneLogAsync("SEPAY", payload.Id, extractedCode, null, payload.TransferType, payload.AccountNumber, payload.TransferAmount, payload.Content, "TRUNG_LAP", "Chặn xử lý trùng bởi ràng buộc duy nhất SQL.", rawBody, now);
            return new WebhookProcessResult
            {
                StatusCode = 200,
                Success = true,
                ProcessingStatus = "TRUNG_LAP",
                Message = "Duplicate prevented by database constraint"
            };
        }
    }

    private async Task<string> CreditLateWebhookToWalletAsync(DonDatSan order, SePayWebhookPayload payload, DateTime now, string reason)
    {
        if (!order.NguoiDungId.HasValue)
            return $" Đơn vãng lai (không có tài khoản); cần hoàn tiền thủ công {payload.TransferAmount:N0} đ.";

        var key = $"SEPAY_LATE_WALLET:{payload.Id}";
        if (await db.GiaoDichVis.AnyAsync(v => v.KhoaChongLap == key))
            return " Giao dịch đã được hoàn vào ví trước đó.";

        var lockedWallet = await walletService.LockOrCreateWalletAsync(order.NguoiDungId.Value, now);
        db.GiaoDichVis.Add(WalletService.CreateLedgerEntry(
            lockedWallet,
            "HOAN",
            payload.TransferAmount,
            key,
            $"{reason} — đơn {order.MaDatSan}",
            now));
        return $" Đã tự động cộng {payload.TransferAmount:N0} đ vào ví khách hàng.";
    }

    private static void MarkGatewaySuccess(GiaoDichCongThanhToan gw, SePayWebhookPayload payload, string rawBody, DateTime now)
    {
        gw.TrangThai = "THANH_CONG";
        gw.SepayTransactionId = payload.Id;
        gw.MaGiaoDichNganHang = payload.Id.ToString();
        gw.MaSuKienCong = payload.ReferenceCode;
        gw.DuLieuWebhook = rawBody;
        gw.NgayThanhToan = now;
        gw.NgayCapNhat = now;
    }

    private static NhatKyWebhook BuildLog(
        SePayWebhookPayload? payload,
        string? code,
        long? gatewayTxId,
        string status,
        string note,
        string rawBody,
        DateTime now) => new()
    {
        CongThanhToan = "SEPAY",
        SepayTransactionId = payload?.Id,
        MaThanhToan = code,
        GiaoDichCongId = gatewayTxId,
        LoaiChuyenTien = payload?.TransferType,
        SoTaiKhoanNhan = payload?.AccountNumber,
        SoTien = payload?.TransferAmount,
        NoiDung = payload?.Content,
        TrangThaiXuLy = status,
        GhiChu = note.Length > 500 ? note[..500] : note,
        DuLieuGoc = TruncateRawBody(rawBody),
        NgayTao = now
    };

    private async Task SaveStandaloneLogAsync(
        string gateway, long? sepayId, string? code, long? gatewayTxId, string? transferType,
        string? accountNumber, decimal? amount, string? content, string status, string note, string rawBody, DateTime now)
    {
        try
        {
            db.ChangeTracker.Clear();
            db.NhatKyWebhooks.Add(new NhatKyWebhook
            {
                CongThanhToan = gateway,
                SepayTransactionId = sepayId,
                MaThanhToan = code,
                GiaoDichCongId = gatewayTxId,
                LoaiChuyenTien = transferType,
                SoTaiKhoanNhan = accountNumber,
                SoTien = amount,
                NoiDung = content,
                TrangThaiXuLy = status,
                GhiChu = note.Length > 500 ? note[..500] : note,
                DuLieuGoc = TruncateRawBody(rawBody),
                NgayTao = now
            });
            await db.SaveChangesAsync();
        }
        catch
        {
            // Logging webhook failures must never mask primary response
        }
    }

    private static string TruncateRawBody(string rawBody) =>
        rawBody.Length > 4000 ? rawBody[..4000] : rawBody;

    private static bool IsUniqueViolation(Exception ex)
    {
        var sql = ex as SqlException ?? (ex as DbUpdateException)?.InnerException as SqlException;
        return sql is not null && (sql.Number == 2601 || sql.Number == 2627);
    }

    private static WebhookProcessResult OkResult(string status, string message, long? userId = null, long? gatewayTxId = null) => new()
    {
        StatusCode = 200,
        Success = true,
        ProcessingStatus = status,
        Message = message,
        UserId = userId,
        GatewayTxId = gatewayTxId
    };

    private async Task<WebhookProcessResult> ProcessOutgoingWebhookAsync(SePayWebhookPayload payload, string rawBody, DateTime now)
    {
        if (db.ChangeTracker.HasChanges())
            db.ChangeTracker.Clear();

        var sepayIdStr = payload.Id.ToString();
        var existingGw = await db.GiaoDichCongThanhToans.AsNoTracking()
            .SingleOrDefaultAsync(g => g.SepayTransactionId == payload.Id || (g.CongThanhToan == "SEPAY" && g.MaGiaoDichNganHang == sepayIdStr));
        if (existingGw is not null)
        {
            await SaveStandaloneLogAsync("SEPAY", payload.Id, existingGw.MaDonHangCong, existingGw.Id, payload.TransferType, payload.AccountNumber, payload.TransferAmount, payload.Content, "TRUNG_LAP", "Giao dịch SePay tiền ra đã được xử lý trước đó.", rawBody, now);
            return OkResult("TRUNG_LAP", "Duplicate outgoing transaction ignored", gatewayTxId: existingGw.Id);
        }

        var payoutId = ExtractPayoutRequestId(payload);
        if (!payoutId.HasValue)
        {
            await SaveStandaloneLogAsync("SEPAY", payload.Id, null, null, payload.TransferType, payload.AccountNumber, payload.TransferAmount, payload.Content, "BO_QUA_TIEN_RA", "Giao dịch tiền ra không có mã chi trả rút tiền (QSBP).", rawBody, now);
            return OkResult("BO_QUA_TIEN_RA", "Ignored outgoing transfer");
        }

        var code = $"QSBP{payoutId.Value}";
        long? notifyUserId = null;
        long gatewayTxId = 0;

        try
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var request = await db.YeuCauRutTiens
                .FromSqlInterpolated($"SELECT * FROM dbo.Yeu_Cau_Rut_Tien WITH (UPDLOCK, HOLDLOCK) WHERE id = {payoutId.Value}")
                .SingleOrDefaultAsync();

            async Task<WebhookProcessResult> LogAndCommit(string status, string note, string msg)
            {
                db.NhatKyWebhooks.Add(BuildLog(payload, code, null, status, note, rawBody, now));
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return OkResult(status, msg);
            }

            if (request is null)
                return await LogAndCommit("KHONG_TIM_THAY_MA", $"Không tìm thấy yêu cầu rút tiền #{payoutId.Value}.", "Payout request not found");
            if (request.TrangThai == "THANH_CONG")
                return await LogAndCommit("TRUNG_LAP", $"Yêu cầu rút tiền #{request.Id} đã được duyệt trước đó.", "Payout already confirmed");
            if (request.TrangThai != "CHO_DUYET")
                return await LogAndCommit("LOI_XU_LY", $"Yêu cầu rút tiền #{request.Id} đang ở trạng thái {request.TrangThai}, không thể tự động duyệt.", "Invalid payout status");
            if (payload.TransferAmount < request.SoTien)
                return await LogAndCommit("THIEU_TIEN", $"Chuyển khoản chi trả #{request.Id} thiếu tiền: chuyển {payload.TransferAmount:N0}, yêu cầu {request.SoTien:N0}.", "Insufficient payout transfer");

            var lockedWallet = await walletService.LockWalletByIdAsync(request.ViId);
            if (lockedWallet.SoDuDongBang < request.SoTien)
                return await LogAndCommit("LOI_XU_LY", $"Số dư đóng băng của ví không đủ cho yêu cầu rút #{request.Id}.", "Insufficient frozen balance");

            var endEntry = WalletService.CreateLedgerEntry(
                lockedWallet,
                "RUT",
                request.SoTien,
                $"WD:{request.Id}:RUT",
                $"Chuyển khoản rút tiền #{request.Id} (SePay #{payload.Id})",
                now);
            db.GiaoDichVis.Add(endEntry);

            var gw = new GiaoDichCongThanhToan
            {
                MaDonHangCong = code,
                MaGiaoDichNganHang = sepayIdStr,
                SepayTransactionId = payload.Id,
                NguoiDungId = lockedWallet.NguoiDungId,
                CongThanhToan = "SEPAY",
                SoTien = request.SoTien,
                LoaiThanhToan = "CHUYEN_TIEN",
                DuLieuWebhook = TruncateRawBody(rawBody),
                TrangThai = "THANH_CONG",
                NgayTao = now,
                NgayThanhToan = now,
                MaSuKienCong = payload.ReferenceCode,
                NgayCapNhat = now
            };
            db.GiaoDichCongThanhToans.Add(gw);
            await db.SaveChangesAsync();

            request.GiaoDichCongId = gw.Id;
            request.GiaoDichKetThucId = endEntry.Id;
            request.NgayXuLy = now;
            request.TrangThai = "THANH_CONG";
            db.NhatKyWebhooks.Add(BuildLog(payload, code, gw.Id, "HOP_LE_DA_XU_LY", "Tự động duyệt rút tiền qua webhook tiền ra.", rawBody, now));
            await db.SaveChangesAsync();
            await tx.CommitAsync();

            notifyUserId = lockedWallet.NguoiDungId;
            gatewayTxId = gw.Id;
        }
        catch (Exception ex) when (ex is DbUpdateException or SqlException && IsUniqueViolation(ex))
        {
            db.ChangeTracker.Clear();
            await SaveStandaloneLogAsync("SEPAY", payload.Id, code, null, payload.TransferType, payload.AccountNumber, payload.TransferAmount, payload.Content, "TRUNG_LAP", "Chặn xử lý trùng giao dịch tiền ra bởi ràng buộc SQL.", rawBody, now);
            return OkResult("TRUNG_LAP", "Duplicate outgoing prevented by SQL");
        }

        if (updates is not null && notifyUserId.HasValue)
            await updates.PaymentChanged(null, notifyUserId);

        return OkResult("HOP_LE_DA_XU_LY", "Outgoing payout confirmed", notifyUserId, gatewayTxId);
    }

    private static readonly Regex PayoutRegex = new(@"QSBP(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static long? ExtractPayoutRequestId(SePayWebhookPayload payload)
    {
        foreach (var text in (string?[])[payload.Code, payload.Content, payload.Description])
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            var m = PayoutRegex.Match(text);
            if (m.Success && long.TryParse(m.Groups[1].Value, out var id) && id > 0)
                return id;
        }
        return null;
    }
}
