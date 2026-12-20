using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Data.SqlClient;
using System.Data;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.ViewModels;
namespace QuanLySanBai.Services;

public class OperationService(QuanLySanBaiContext db,AccessService access,TimeProvider clock,IOptions<OperationOptions> options,RealtimeUpdates? updates=null,INotificationService? notifications=null,ILogger<OperationService>? logger=null,IRentalService? rentals=null,IVoucherService? vouchers=null,MatchmakingService? matchmaking=null)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime.AddHours(7);
    private Task<DateTime> CurrentNowAsync() =>
        ReferenceEquals(clock, TimeProvider.System)
            ? db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync()
            : Task.FromResult(Now);
    public async Task Require(long actor,long facility,string right)
    {
        if(!await db.NguoiDungs.AsNoTracking().AnyAsync(u=>u.Id==actor && u.TrangThai) || !await access.HasOperationalPermission(actor,facility,right)) throw new FacilityAccessException();
    }
    private async Task Locked(Func<Task> work)
    {
        if(db.ChangeTracker.HasChanges()) throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();
        await using var tx=await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'QLSB:LICH_SAN',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=10000; IF @r<0 THROW 51305,N'Lịch đang được thao tác, hãy thử lại.',1;");
        await work(); await db.SaveChangesAsync(); await tx.CommitAsync();
    }
    private async Task<DonDatSan> Load(long id) => await db.DonDatSans.Include(d=>d.ChiTietDatSans).ThenInclude(c=>c.San).Include(d=>d.ChiTietDichVuDons).ThenInclude(cd=>cd.DichVu).SingleOrDefaultAsync(d=>d.Id==id) ?? throw new BusinessException("Không tìm thấy đơn.");
    private static void Version(DonDatSan d,string version)
    {
        if(Convert.ToBase64String(d.RowVersion)!=version) throw new BusinessException("Đơn đã thay đổi. Tải lại trang trước khi thao tác.");
    }
    private Task<decimal> Paid(long id) => OrderFinance.NetPaidAsync(db, id);
    private static List<ChiTietDatSan> ActiveSlots(DonDatSan d) =>
        OrderFinance.ActiveSlotsOrdered(d.ChiTietDatSans);
    private static void Transition(DonDatSan d,string order,string slot,DateTime now)
    { d.TrangThai=order;d.NgayCapNhat=now;foreach(var c in ActiveSlots(d)){c.TrangThaiSlot=slot;c.NgayCapNhat=now;} }
    private async Task ConfirmPending(DonDatSan d,decimal paid,DateTime now)
    {
        var active = ActiveSlots(d);
        if(d.TrangThai!="CHO_THANH_TOAN" || active.Count==0 || active.Any(c=>c.TrangThaiSlot!="GIU_CHO")) throw new BusinessException("Đơn không còn ở trạng thái giữ chỗ.");
        if(d.ThoiGianHetHanGiuCho is null || d.ThoiGianHetHanGiuCho<=now) throw new BusinessException("Đã hết hạn giữ chỗ; không được nhận tiền/xác nhận đơn này.");
        var requiredDeposit = OrderFinance.RequiredDeposit(d);
        if(paid<requiredDeposit) throw new BusinessException("Lần thu đầu phải đạt mức cọc yêu cầu (bao gồm cọc đồ thuê nếu có) để xác nhận đơn.");
        d.ThoiGianHetHanGiuCho=null;
        Transition(d,"DA_XAC_NHAN","DA_XAC_NHAN",now);
        if (vouchers is not null) await vouchers.ConfirmVoucherUsageInTxAsync(d.Id, now);
        OrderFinance.SyncRentalDepositCaptured(d, paid);
        await Task.CompletedTask;
    }
    public async Task Collect(long actor,CollectForm f)
    {
        long orderId = 0;
        long? customerId = null;
        long? courtId = null;
        var recorded = false;
        var unlockedBooking = false;
        string orderCode = "";
        decimal collectedAmount = 0m;
        await Locked(async()=>
        {
            var d=await Load(f.Id);await Require(actor,d.CoSoId,"THU_TIEN");
            if(f.Amount<=0 || f.Amount>999999999999.99m || decimal.Round(f.Amount,2)!=f.Amount || f.Method is not("TIEN_MAT" or "CHUYEN_KHOAN_TAI_QUAY") || f.Purpose is not("COC" or "THANH_TOAN" or "BO_SUNG") || string.IsNullOrWhiteSpace(f.Key) || f.Key.Length>100 || f.Reference?.Length>100) throw new BusinessException("Thông tin khoản thu không hợp lệ.");
            var prior=await db.ThanhToanDons.SingleOrDefaultAsync(p=>p.KhoaChongLap==f.Key);
            if(prior!=null) { if(prior.DonDatSanId!=d.Id || prior.NhanVienThuId!=actor || prior.SoTien!=f.Amount || prior.PhuongThuc!=f.Method || prior.MucDich!=f.Purpose || prior.MaThamChieuNgoai!=f.Reference) throw new BusinessException("Khóa thu tiền đã được dùng cho yêu cầu khác.");return; }
            Version(d,f.Version);
            if(d.TrangThai is not("CHO_THANH_TOAN" or "DA_XAC_NHAN" or "DANG_SU_DUNG")) throw new BusinessException("Không thể thu tiền ở trạng thái hiện tại.");
            var paid=await Paid(d.Id);if(paid+f.Amount>OrderFinance.GrandTotalDue(d)) throw new BusinessException("Khoản thu vượt số tiền còn phải trả.");
            var now=await db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync();
            if(d.TrangThai=="CHO_THANH_TOAN")
            {
                await ConfirmPending(d,paid+f.Amount,now);
                courtId = ActiveSlots(d).FirstOrDefault()?.SanId;
            }
            else { d.NgayCapNhat=now;db.Entry(d).Property(x=>x.NgayCapNhat).IsModified=true; }
            OrderFinance.SyncRentalDepositCaptured(d, paid + f.Amount);
            db.ThanhToanDons.Add(new ThanhToanDon { MaThanhToan=Guid.NewGuid().ToString("N"),DonDatSanId=d.Id,NguoiThanhToanId=d.NguoiDungId,NhanVienThuId=actor,PhuongThuc=f.Method,MucDich=f.Purpose,SoTien=f.Amount,MaThamChieuNgoai=f.Reference,KhoaChongLap=f.Key,TrangThai="THANH_CONG",NgayTao=now,NgayThanhToan=now });
            await db.SaveChangesAsync();
            unlockedBooking = await OrderFinance.FinalizeNoShowSettlementAndUnlockAsync(db, d, paid + f.Amount, now);
            orderId = d.Id;
            customerId = d.NguoiDungId;
            orderCode = d.MaDatSan;
            collectedAmount = f.Amount;
            recorded = true;
        });
        if (updates is not null && recorded)
        {
            if (courtId.HasValue)
                await updates.Calendar(courtId.Value);
            await updates.PaymentChanged(orderId, customerId);
        }
        if (notifications is not null && recorded && courtId.HasValue && customerId.HasValue)
        {
            await notifications.TaoThongBaoAsync(
                customerId.Value,
                $"Xác nhận thanh toán #{orderCode}",
                $"Đơn {orderCode} đã được ghi nhận {collectedAmount:N0} đ tại quầy và xác nhận thành công.",
                NotificationTypes.XacNhan,
                $"/Bookings/Details/{orderId}",
                $"NOTIF:ORDER_CONFIRMED:{orderId}",
                orderId,
                "DON_DAT_SAN");
        }
        if (notifications is not null && recorded && unlockedBooking && customerId.HasValue)
        {
            await notifications.TaoThongBaoAsync(
                customerId.Value,
                "Đã mở khóa quyền đặt sân",
                $"Khoản nợ đơn {orderCode} đã được thanh toán đủ tại quầy. Tài khoản đã được mở khóa đặt sân.",
                NotificationTypes.HeThong,
                "/Courts",
                $"NOTIF:UNLOCK_BOOKING:{orderId}",
                orderId,
                "DON_DAT_SAN");
        }
    }
    public async Task Confirm(long actor,OrderActionForm f)
    {
        long orderId = 0;
        long? customerId = null;
        long? courtId = null;
        string orderCode = "";
        await Locked(async()=>
        {
            var d=await Load(f.Id);await Require(actor,d.CoSoId,"THU_TIEN");Version(d,f.Version);
            var now=await db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync();
            await ConfirmPending(d,await Paid(d.Id),now);
            orderId = d.Id;
            customerId = d.NguoiDungId;
            orderCode = d.MaDatSan;
            courtId = ActiveSlots(d).FirstOrDefault()?.SanId;
        });
        if (updates is not null)
        {
            if (courtId.HasValue)
                await updates.Calendar(courtId.Value);
            await updates.PaymentChanged(orderId, customerId);
        }
        if (notifications is not null && customerId.HasValue)
        {
            await notifications.TaoThongBaoAsync(
                customerId.Value,
                $"Xác nhận đơn đặt sân #{orderCode}",
                $"Đơn {orderCode} đã được quầy xác nhận thành công.",
                NotificationTypes.XacNhan,
                $"/Bookings/Details/{orderId}",
                $"NOTIF:ORDER_CONFIRMED:{orderId}",
                orderId,
                "DON_DAT_SAN");
        }
    }
    private (string OrderCode, string SlotSummary, string MethodLabel) ApplyCheckIn(DonDatSan d, long actor, string? code, DateTime now)
    {
        var trimmed = code?.Trim();
        var active = ActiveSlots(d);
        if (d.TrangThai != "DA_XAC_NHAN" || active.Count == 0 || active.Any(c => c.TrangThaiSlot != "DA_XAC_NHAN"))
            throw new BusinessException("Chỉ check-in đơn đã xác nhận và chưa check-in.");
        if (string.IsNullOrWhiteSpace(trimmed) || !(string.Equals(trimmed, d.MaDatSan, StringComparison.Ordinal) || string.Equals(trimmed, d.MaQrCheckin, StringComparison.Ordinal)))
            throw new BusinessException("Mã đặt sân/QR không đúng đơn.");
        var first = active[0];
        var last = active[^1];
        if (now < VietnamTime.Start(first.NgaySuDung, first.GioBatDau).AddMinutes(-options.Value.CheckInEarlyMinutes) || now >= VietnamTime.End(last.NgaySuDung, last.GioKetThuc))
            throw new BusinessException($"Ngoài thời gian được check-in (mở từ {options.Value.CheckInEarlyMinutes} phút trước giờ chơi đến hết giờ chơi).");
        var method = string.Equals(trimmed, d.MaQrCheckin, StringComparison.Ordinal) ? "QR" : "THU_CONG";
        db.LichSuCheckIns.Add(new LichSuCheckIn { ChiTietDatSanId = first.Id, NhanVienCheckinId = actor, ThoiGianCheckin = now, PhuongThuc = method });
        Transition(d, "DANG_SU_DUNG", "DA_CHECK_IN", now);
        rentals?.MarkRentalsHandedOverInTx(d, now);
        var slotSummary = $"{first.San?.TenSan ?? "Sân"} ({first.NgaySuDung:dd/MM/yyyy} {OrderFinance.FormatSlotSpan(first.GioBatDau, last.GioKetThuc, active.Count)})";
        return (d.MaDatSan, slotSummary, OrderLabels.CheckInMethod(method));
    }
    public async Task CheckIn(long actor,OrderActionForm f)
    {
        long orderId = 0;
        long? customerId = null;
        string orderCode = "";
        string slotSummary = "";
        string methodLabel = "";
        await Locked(async()=>
        {
            var d=await Load(f.Id);await Require(actor,d.CoSoId,"CHECK_IN");Version(d,f.Version);
            var now = await CurrentNowAsync();
            (orderCode, slotSummary, methodLabel) = ApplyCheckIn(d, actor, f.Code, now);
            orderId = d.Id;
            customerId = d.NguoiDungId;
        });
        if (updates is not null)
            await updates.PaymentChanged(orderId, customerId);
        if (notifications is not null && customerId.HasValue)
        {
            await notifications.TaoThongBaoAsync(
                customerId.Value,
                $"Check-in thành công #{orderCode}",
                $"Đơn {orderCode} tại {slotSummary} đã check-in ({methodLabel}). Chúc bạn chơi vui vẻ!",
                NotificationTypes.CheckIn,
                $"/Bookings/Details/{orderId}",
                $"NOTIF:ORDER_CHECKIN:{orderId}",
                orderId,
                "DON_DAT_SAN");
        }
    }
    public async Task<long> CheckInByCode(long actor, long facilityId, string? code)
    {
        long matchedId = 0;
        long? customerId = null;
        string orderCode = "";
        string slotSummary = "";
        string methodLabel = "";
        await Locked(async () =>
        {
            await Require(actor, facilityId, "CHECK_IN");
            var trimmed = code?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length > 255)
                throw new BusinessException("Vui lòng quét hoặc nhập mã QR / mã đặt sân hợp lệ.");
            var d = await db.DonDatSans.Include(x => x.ChiTietDatSans).ThenInclude(c => c.San)
                .SingleOrDefaultAsync(x => x.CoSoId == facilityId && (x.MaQrCheckin == trimmed || x.MaDatSan == trimmed))
                ?? throw new BusinessException("Không tìm thấy đơn phù hợp với mã QR/mã đặt sân tại cơ sở này.");
            var now = await CurrentNowAsync();
            (orderCode, slotSummary, methodLabel) = ApplyCheckIn(d, actor, trimmed, now);
            matchedId = d.Id;
            customerId = d.NguoiDungId;
        });
        if (updates is not null)
            await updates.PaymentChanged(matchedId, customerId);
        if (notifications is not null && customerId.HasValue)
        {
            await notifications.TaoThongBaoAsync(
                customerId.Value,
                $"Check-in thành công #{orderCode}",
                $"Đơn {orderCode} tại {slotSummary} đã check-in ({methodLabel}). Chúc bạn chơi vui vẻ!",
                NotificationTypes.CheckIn,
                $"/Bookings/Details/{matchedId}",
                $"NOTIF:ORDER_CHECKIN:{matchedId}",
                matchedId,
                "DON_DAT_SAN");
        }
        return matchedId;
    }
    public async Task Complete(long actor, OrderActionForm f, bool confirmRentalsReturned = false, string depositRefundMethod = "VI")
    {
        long orderId = 0;
        long? customerId = null;
        string orderCode = "";
        string slotSummary = "";
        int reputationRecovered = 0;
        int newReputation = 100;
        await Locked(async()=>
        {
            var d=await Load(f.Id);await Require(actor,d.CoSoId,"CHECK_IN");Version(d,f.Version);
            var active=ActiveSlots(d);
            if(d.TrangThai!="DANG_SU_DUNG" || active.Count==0 || active.Any(c=>c.TrangThaiSlot!="DA_CHECK_IN")) throw new BusinessException("Đơn chưa check-in hoặc đã kết thúc.");
            var now = await CurrentNowAsync();
            if(active.Any(c=>VietnamTime.End(c.NgaySuDung,c.GioKetThuc)>now)) throw new BusinessException("Chưa đến giờ kết thúc buổi.");
            if(await Paid(d.Id)<OrderFinance.GrandTotalDue(d)) throw new BusinessException("Chưa thu đủ tiền (bao gồm dịch vụ và cọc đồ thuê nếu có).");
            if(rentals is not null) await rentals.CompleteRentalsAndDepositAsync(d, actor, confirmRentalsReturned, depositRefundMethod, now);
            Transition(d,"HOAN_THANH","HOAN_THANH",now);
            if (d.NguoiDungId.HasValue)
            {
                var customer = await db.NguoiDungs.SingleOrDefaultAsync(u => u.Id == d.NguoiDungId.Value);
                if (customer is not null && customer.DiemUyTin < 100)
                {
                    var before = customer.DiemUyTin;
                    customer.DiemUyTin = Math.Min(100, before + 2);
                    customer.NgayCapNhat = now;
                    reputationRecovered = customer.DiemUyTin - before;
                    newReputation = customer.DiemUyTin;
                }
            }
            orderId = d.Id;
            customerId = d.NguoiDungId;
            orderCode = d.MaDatSan;
            var first = active[0];
            var last = active[^1];
            slotSummary = $"{first.San?.TenSan ?? "Sân"} ({first.NgaySuDung:dd/MM/yyyy} {OrderFinance.FormatSlotSpan(first.GioBatDau, last.GioKetThuc, active.Count)})";
        });
        if (updates is not null)
            await updates.PaymentChanged(orderId, customerId);
        if (notifications is not null && customerId.HasValue)
        {
            var repNote = reputationRecovered > 0
                ? $" Bạn được cộng +{reputationRecovered} điểm uy tín (hiện tại {newReputation}/100)."
                : "";
            await notifications.TaoThongBaoAsync(
                customerId.Value,
                $"Hoàn tất buổi chơi #{orderCode}",
                $"Đơn {orderCode} tại {slotSummary} đã kết thúc và hoàn tất.{repNote} Cảm ơn bạn đã sử dụng dịch vụ!",
                NotificationTypes.HoanTat,
                $"/Bookings/Details/{orderId}",
                $"NOTIF:ORDER_COMPLETED:{orderId}",
                orderId,
                "DON_DAT_SAN");

            try
            {
                await notifications.TaoThongBaoAsync(
                    customerId.Value,
                    $"Đánh giá trải nghiệm đơn #{orderCode}",
                    $"Buổi chơi tại {slotSummary} đã hoàn tất. Chia sẻ đánh giá của bạn để giúp cơ sở phục vụ tốt hơn!",
                    NotificationTypes.DanhGia,
                    $"/Bookings/Details/{orderId}#danh-gia",
                    $"NOTIF:REVIEW_PROMPT:{orderId}",
                    orderId,
                    "DON_DAT_SAN");
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Không thể tạo thông báo gợi ý đánh giá cho đơn #{OrderId}", orderId);
            }
        }
    }
    public async Task Cancel(long actor,OrderActionForm f)
    {
        List<long> courts=[];
        long orderId = 0;
        long? customerId = null;
        await Locked(async()=>
        {
            var d=await Load(f.Id);if(d.NguoiDungId!=actor) await Require(actor,d.CoSoId,"DOI_HUY_DON");else if(!await db.NguoiDungs.AnyAsync(u=>u.Id==actor && u.TrangThai)) throw new FacilityAccessException();
            Version(d,f.Version);
            if(d.TrangThai is not("CHO_THANH_TOAN" or "DA_XAC_NHAN") || string.IsNullOrWhiteSpace(f.Reason) || f.Reason.Length>1000) throw new BusinessException("Đơn không thể hủy hoặc chưa nhập lý do hợp lệ.");
            if(await db.ThanhToanDons.AnyAsync(p=>p.DonDatSanId==d.Id && (p.TrangThai=="THANH_CONG" || p.TrangThai=="DANG_XU_LY"))) throw new BusinessException("Đơn đã thu tiền hoặc đang xử lý tiền; phải đi qua quy trình hoàn tiền.");
            var active=ActiveSlots(d);
            var now = await CurrentNowAsync();
            if(active.Any(c=>VietnamTime.Start(c.NgaySuDung,c.GioBatDau)<=now)) throw new BusinessException("Đã đến giờ sử dụng, không thể hủy theo luồng chưa thu tiền.");
            foreach(var c in active) db.LichSuHuySans.Add(new LichSuHuySan { ChiTietDatSanId=c.Id,NguoiYeuCauId=actor,NguoiXuLyId=actor,SoGioTruocTran=decimal.Round((decimal)(VietnamTime.Start(c.NgaySuDung,c.GioBatDau)-now).TotalHours,2),LyDoHuy=f.Reason.Trim(),NgayHuy=now });
            var openQrs = await db.GiaoDichCongThanhToans.Where(g => g.DonDatSanId == d.Id && g.TrangThai == "KHOI_TAO").ToListAsync();
            foreach (var qr in openQrs) { qr.TrangThai = "DA_HUY"; qr.NgayCapNhat = now; }
            courts=active.Select(c=>c.SanId).Distinct().ToList();
            orderId = d.Id;
            customerId = d.NguoiDungId;
            var activeSlotIds = active.Select(c => c.Id).ToList();
            if (matchmaking is not null)
            {
                await matchmaking.CancelOpenRoomsForSlotsInTxAsync(activeSlotIds, actor, now, $"ORDER_CANCEL:{d.Id}", $"Hoàn đóng góp Ví do đơn đặt sân {d.MaDatSan} bị hủy");
            }
            else if (activeSlotIds.Count > 0)
            {
                var openRooms = await db.PhongGhepTrans.Where(r => activeSlotIds.Contains(r.ChiTietDatSanId) && (r.TrangThai == "DANG_TUYEN" || r.TrangThai == "DU_NGUOI")).ToListAsync();
                foreach (var room in openRooms) room.TrangThai = "DA_HUY";
            }
            if (vouchers is not null && active.All(c => now < VietnamTime.Start(c.NgaySuDung, c.GioBatDau)))
                await vouchers.ReleaseVoucherInTxAsync(d.Id, now);
            Transition(d,"DA_HUY","DA_HUY",now);d.TongTienSan=0;d.TongTienDichVu=0;d.TongTienCocDo=0;d.TienCocDoDaThu=0;d.TrangThaiCocDo="KHONG_CO";d.TongPhiPhat=0;d.TienGiamGia=0;d.TienCocYeuCau=0;
        });
        if(updates is not null)
        {
            foreach(var courtId in courts) await updates.Calendar(courtId);
            await updates.PaymentChanged(orderId, customerId);
        }
    }
    public async Task<long> Counter(long actor,CounterForm f)
    {
        await Require(actor,f.FacilityId,"TAO_DON");
        if(!await db.Sans.AnyAsync(s=>s.Id==f.CourtId && s.CoSoId==f.FacilityId) || string.IsNullOrWhiteSpace(f.Name) || f.Name.Length>100 || !System.Text.RegularExpressions.Regex.IsMatch(f.Phone??"",@"^0[0-9]{9}$")) throw new BusinessException("Sân hoặc thông tin khách không hợp lệ.");
        long id;
        await db.Database.OpenConnectionAsync();try {
            await using var cmd=db.Database.GetDbConnection().CreateCommand();cmd.CommandText="dbo.usp_DatSanMotKhung";cmd.CommandType=CommandType.StoredProcedure;
            foreach(var p in new[] { new SqlParameter("@san_id",SqlDbType.BigInt){Value=f.CourtId},new SqlParameter("@khung_gio_id",SqlDbType.Int){Value=f.SlotId},new SqlParameter("@ngay_su_dung",SqlDbType.Date){Value=f.Date.ToDateTime(TimeOnly.MinValue)},new SqlParameter("@ten_khach_hang",SqlDbType.NVarChar,100){Value=f.Name.Trim()},new SqlParameter("@sdt_khach_hang",SqlDbType.NVarChar,20){Value=f.Phone},new SqlParameter("@nhan_vien_tao_id",SqlDbType.BigInt){Value=actor},new SqlParameter("@nguon_dat",SqlDbType.NVarChar,30){Value="TAI_QUAY"} }) cmd.Parameters.Add(p);
            await using var reader=await cmd.ExecuteReaderAsync();if(!await reader.ReadAsync())throw new BusinessException("Chưa nhận kết quả, kiểm tra danh sách đơn trước khi đặt lại.");id=reader.GetInt64(0);
        } finally { await db.Database.CloseConnectionAsync(); }
        if(updates is not null) await updates.Calendar(f.CourtId);
        return id;
    }
    public async Task<OperationDetails> Details(long actor,long id)
    {
        var d=await db.DonDatSans.AsNoTracking()
            .Include(d=>d.ChiTietDatSans).ThenInclude(c=>c.San)
            .Include(d=>d.ChiTietDatSans).ThenInclude(c=>c.ChinhSachHuyDoi)
            .Include(d=>d.ThanhToanDons).ThenInclude(p=>p.NhanVienThu)
            .Include(d=>d.ChiTietDatSans).ThenInclude(c=>c.LichSuCheckIns).ThenInclude(h=>h.NhanVienCheckin)
            .Include(d=>d.ChiTietDatSans).ThenInclude(c=>c.LichSuHuySan).ThenInclude(h=>h!.NguoiXuLy)
            .SingleOrDefaultAsync(d=>d.Id==id) ?? throw new BusinessException("Không tìm thấy đơn.");
        await Require(actor,d.CoSoId,"XEM_LICH");return new() { Order=d,Paid=await Paid(id),Collect=await access.HasOperationalPermission(actor,d.CoSoId,"THU_TIEN"),CheckIn=await access.HasOperationalPermission(actor,d.CoSoId,"CHECK_IN"),Cancel=await access.HasOperationalPermission(actor,d.CoSoId,"DOI_HUY_DON") };
    }
}

