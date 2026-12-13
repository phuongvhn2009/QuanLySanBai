using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.ViewModels;
namespace QuanLySanBai.Services;

public class BookingService(QuanLySanBaiContext db, IOptions<BookingOptions> options, RealtimeUpdates? updates = null, INotificationService? notifications = null, IRentalService? rentals = null, IVoucherService? vouchers = null)
{
    public IQueryable<San> PublicCourts => db.Sans.AsNoTracking().Where(s=>s.DangHoatDong && s.CoSo.DangHoatDong && s.CoSo.TrangThaiDuyet=="DA_DUYET" && s.LoaiSan.MonTheThao.TrangThai);
    public async Task<CourtCalendar?> Calendar(long courtId, DateOnly date)
    {
        var court=await PublicCourts.Include(s=>s.CoSo).Include(s=>s.LoaiSan).ThenInclude(t=>t.MonTheThao).Include(s=>s.HinhAnhSans).SingleOrDefaultAsync(s=>s.Id==courtId);
        if(court is null) return null;
        var now=await ServerNow(); var today=DateOnly.FromDateTime(now); var weekday=VietnamTime.Weekday(date);
        var hours=await db.LichHoatDongCoSos.AsNoTracking().SingleOrDefaultAsync(h=>h.CoSoId==court.CoSoId && h.ThuTrongTuan==weekday);
        var slots=await db.KhungGioMacDinhs.AsNoTracking().Where(k=>k.CoSoId==court.CoSoId).OrderBy(k=>k.GioBatDau).ToListAsync();
        var prices=await db.BangGia.AsNoTracking().Where(p=>p.SanId==courtId && p.DangApDung && p.ThuTrongTuan==weekday && p.NgayHieuLucTu<=date && (p.NgayHieuLucDen==null || p.NgayHieuLucDen>=date)).ToListAsync();
        var policy=await db.ChinhSachHuyDois.AsNoTracking().Include(p=>p.MucPhiHuyDois).SingleOrDefaultAsync(p=>p.CoSoId==court.CoSoId && p.NgayHieuLucTu<=today && (p.NgayHieuLucDen==null || p.NgayHieuLucDen>=today));
        bool validPolicy=false;
        if(policy!=null) { try { FacilityService.ValidateFees(policy.MucPhiHuyDois.Select(f=>new FeeForm { From=f.SoGioTuTruocTran,Until=f.SoGioDenTruocTran,CancelPercent=f.TiLePhiHuy,ChangePercent=f.TiLePhiDoi }).ToList()); validPolicy=true; } catch(BusinessException) { } }
        var locks=await db.LichKhoaSans.AsNoTracking().Where(l=>l.SanId==courtId && l.TrangThai=="DANG_AP_DUNG" && l.BatDauLuc<date.AddDays(1).ToDateTime(TimeOnly.MinValue) && l.KetThucLuc>date.ToDateTime(TimeOnly.MinValue)).ToListAsync();
        var bookings=await db.ChiTietDatSans.AsNoTracking().Include(c=>c.DonDatSan).Where(c=>c.SanId==courtId && c.NgaySuDung==date && (c.TrangThaiSlot=="DA_XAC_NHAN" || c.TrangThaiSlot=="DA_CHECK_IN" || c.TrangThaiSlot=="HOAN_THANH" || c.TrangThaiSlot=="VANG_MAT" || c.TrangThaiSlot=="GIU_CHO" && c.DonDatSan.ThoiGianHetHanGiuCho>now)).ToListAsync();
        var result=new List<AvailableSlot>();
        foreach(var k in slots)
        {
            var price=prices.SingleOrDefault(p=>p.KhungGioId==k.Id); var start=VietnamTime.Start(date,k.GioBatDau); var end=VietnamTime.End(date,k.GioKetThuc);
            var booking=bookings.FirstOrDefault(b=>VietnamTime.Start(date,b.GioBatDau)<end && start<VietnamTime.End(date,b.GioKetThuc));
            var status=booking!=null ? (booking.TrangThaiSlot=="GIU_CHO" ? "Đang giữ chỗ" : "Đã đặt") : court.DangBaoTri || locks.Any(l=>l.BatDauLuc<end && start<l.KetThucLuc) ? "Khóa / bảo trì" : hours?.NghiCaNgay==true || k.GioBatDau<(hours?.GioMoCua ?? court.CoSo.GioMoCua) || end>VietnamTime.End(date,hours?.GioDongCua ?? court.CoSo.GioDongCua) ? "Ngoài giờ / nghỉ" : start<=now ? "Đã qua giờ" : price==null ? "Chưa có giá" : !validPolicy ? "Chưa đủ chính sách" : "Trống";
            result.Add(new(k.Id,k.GioBatDau,k.GioKetThuc,price?.GiaThue,price?.TienCocToiThieu,status,status=="Trống"));
        }
        return new(court,date,now,result,policy);
    }
    public async Task<Dictionary<long, (int OpenCount, string NextOpenTime)>> BatchDaySummaries(IReadOnlyList<San> courts, DateOnly date)
    {
        var result = new Dictionary<long, (int OpenCount, string NextOpenTime)>();
        if (courts.Count == 0) return result;

        var now = await ServerNow();
        var today = DateOnly.FromDateTime(now);
        var weekday = VietnamTime.Weekday(date);
        var courtIds = courts.Select(c => c.Id).Distinct().ToList();
        var coSoIds = courts.Select(c => c.CoSoId).Distinct().ToList();
        var dayStart = date.ToDateTime(TimeOnly.MinValue);
        var dayEnd = date.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var hoursMap = (await db.LichHoatDongCoSos.AsNoTracking()
            .Where(h => coSoIds.Contains(h.CoSoId) && h.ThuTrongTuan == weekday)
            .ToListAsync())
            .ToDictionary(h => h.CoSoId);

        var slotsByCoSo = (await db.KhungGioMacDinhs.AsNoTracking()
            .Where(k => coSoIds.Contains(k.CoSoId))
            .OrderBy(k => k.GioBatDau)
            .ToListAsync())
            .GroupBy(k => k.CoSoId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var pricesBySan = (await db.BangGia.AsNoTracking()
            .Where(p => courtIds.Contains(p.SanId)
                && p.DangApDung
                && p.ThuTrongTuan == weekday
                && p.NgayHieuLucTu <= date
                && (p.NgayHieuLucDen == null || p.NgayHieuLucDen >= date))
            .ToListAsync())
            .GroupBy(p => p.SanId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var policies = await db.ChinhSachHuyDois.AsNoTracking()
            .Include(p => p.MucPhiHuyDois)
            .Where(p => coSoIds.Contains(p.CoSoId)
                && p.NgayHieuLucTu <= today
                && (p.NgayHieuLucDen == null || p.NgayHieuLucDen >= today))
            .ToListAsync();
        var validPolicyCoSo = new HashSet<long>();
        foreach (var grp in policies.GroupBy(p => p.CoSoId))
        {
            if (grp.Count() != 1) continue;
            var pol = grp.First();
            try
            {
                FacilityService.ValidateFees(pol.MucPhiHuyDois.Select(f => new FeeForm
                {
                    From = f.SoGioTuTruocTran,
                    Until = f.SoGioDenTruocTran,
                    CancelPercent = f.TiLePhiHuy,
                    ChangePercent = f.TiLePhiDoi
                }).ToList());
                validPolicyCoSo.Add(grp.Key);
            }
            catch (BusinessException) { }
        }

        var locksBySan = (await db.LichKhoaSans.AsNoTracking()
            .Where(l => courtIds.Contains(l.SanId)
                && l.TrangThai == "DANG_AP_DUNG"
                && l.BatDauLuc < dayEnd
                && l.KetThucLuc > dayStart)
            .ToListAsync())
            .GroupBy(l => l.SanId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var bookingsBySan = (await db.ChiTietDatSans.AsNoTracking()
            .Where(c => courtIds.Contains(c.SanId)
                && c.NgaySuDung == date
                && (c.TrangThaiSlot == "DA_XAC_NHAN"
                    || c.TrangThaiSlot == "DA_CHECK_IN"
                    || c.TrangThaiSlot == "HOAN_THANH"
                    || c.TrangThaiSlot == "VANG_MAT"
                    || (c.TrangThaiSlot == "GIU_CHO" && c.DonDatSan.ThoiGianHetHanGiuCho > now)))
            .Select(c => new { c.SanId, c.GioBatDau, c.GioKetThuc })
            .ToListAsync())
            .GroupBy(c => c.SanId)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var court in courts)
        {
            if (court.DangBaoTri || !validPolicyCoSo.Contains(court.CoSoId))
            {
                result[court.Id] = (0, "");
                continue;
            }
            hoursMap.TryGetValue(court.CoSoId, out var hours);
            if (hours?.NghiCaNgay == true)
            {
                result[court.Id] = (0, "");
                continue;
            }
            if (!slotsByCoSo.TryGetValue(court.CoSoId, out var slots) || slots.Count == 0)
            {
                result[court.Id] = (0, "");
                continue;
            }

            var prices = pricesBySan.GetValueOrDefault(court.Id) ?? [];
            var locks = locksBySan.GetValueOrDefault(court.Id) ?? [];
            var bks = bookingsBySan.GetValueOrDefault(court.Id);
            var openMin = hours?.GioMoCua ?? court.CoSo.GioMoCua;
            var closeEnd = VietnamTime.End(date, hours?.GioDongCua ?? court.CoSo.GioDongCua);

            int openCount = 0;
            string nextOpen = "";
            foreach (var k in slots)
            {
                var start = VietnamTime.Start(date, k.GioBatDau);
                var end = VietnamTime.End(date, k.GioKetThuc);
                if (k.GioBatDau < openMin || end > closeEnd || start <= now) continue;
                if (locks.Any(l => l.BatDauLuc < end && start < l.KetThucLuc)) continue;
                if (bks is not null && bks.Any(b => VietnamTime.Start(date, b.GioBatDau) < end && start < VietnamTime.End(date, b.GioKetThuc))) continue;
                if (!prices.Any(p => p.KhungGioId == k.Id)) continue;

                openCount++;
                if (nextOpen.Length == 0)
                {
                    var endTxt = k.GioKetThuc == TimeOnly.MinValue ? "24:00" : k.GioKetThuc.ToString("HH:mm");
                    nextOpen = $"{k.GioBatDau:HH\\:mm}–{endTxt}";
                }
            }
            result[court.Id] = (openCount, nextOpen);
        }

        return result;
    }
    public Task<DateTime> ServerNow() => db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync();
    public async Task<long> Book(long actor, BookingForm form, CancellationToken ct=default)
    {
        if(db.Database.CurrentTransaction!=null || System.Transactions.Transaction.Current!=null) throw new BusinessException("Đặt sân phải chạy ngoài transaction bao ngoài.");
        var user=await db.NguoiDungs.AsNoTracking().SingleOrDefaultAsync(u=>u.Id==actor && u.TrangThai) ?? throw new FacilityAccessException();
        if(form.Date==default || form.CourtId<=0 || form.SlotId<=0) throw new BusinessException("Chọn sân, ngày và khung giờ hợp lệ.");
        if(!await PublicCourts.AnyAsync(s=>s.Id==form.CourtId,ct)) throw new BusinessException("Sân hoặc môn thể thao hiện không được công khai nhận đặt.");
        // The stored procedure rechecks price, account, hours, policy and collisions under its lock.
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command=db.Database.GetDbConnection().CreateCommand(); command.CommandText="dbo.usp_DatSanMotKhung"; command.CommandType=CommandType.StoredProcedure;
            command.Parameters.Add(new SqlParameter("@san_id",SqlDbType.BigInt) { Value=form.CourtId });
            command.Parameters.Add(new SqlParameter("@khung_gio_id",SqlDbType.Int) { Value=form.SlotId });
            command.Parameters.Add(new SqlParameter("@ngay_su_dung",SqlDbType.Date) { Value=form.Date.ToDateTime(TimeOnly.MinValue) });
            command.Parameters.Add(new SqlParameter("@ten_khach_hang",SqlDbType.NVarChar,100) { Value=user.HoVaTen });
            command.Parameters.Add(new SqlParameter("@sdt_khach_hang",SqlDbType.NVarChar,20) { Value=user.SoDienThoai });
            command.Parameters.Add(new SqlParameter("@nguoi_dung_id",SqlDbType.BigInt) { Value=actor });
            command.Parameters.Add(new SqlParameter("@nguon_dat",SqlDbType.NVarChar,30) { Value="APP" });
            command.Parameters.Add(new SqlParameter("@so_phut_giu_cho",SqlDbType.Int) { Value=options.Value.HoldMinutes });
            command.Parameters.Add(new SqlParameter("@ghi_chu",SqlDbType.NVarChar,-1) { Value=(object?)form.Note ?? DBNull.Value });
            await using var reader=await command.ExecuteReaderAsync(ct);
            if(!await reader.ReadAsync(ct)) throw new BusinessException("Không nhận được kết quả đặt sân. Hãy kiểm tra Đơn của tôi trước khi thử lại.");
            var id=reader.GetInt64(reader.GetOrdinal("don_dat_san_id"));
            await reader.DisposeAsync();

            var selectedServices = form.Services?.Where(s => s.ServiceId > 0 && s.Quantity > 0).ToList();
            var hasServices = selectedServices is { Count: > 0 } && rentals is not null;
            var hasVoucher = !string.IsNullOrWhiteSpace(form.VoucherCode) && vouchers is not null;
            if (hasServices || hasVoucher)
            {
                await using var svcTx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                try
                {
                    var now = await ServerNow();
                    // Thứ tự khóa 3 tầng bất biến: Layer 2 (DICH_VU_CO_SO) -> Layer 3 (VOUCHER)
                    if (hasServices)
                        await rentals!.AddServicesInLockedTxAsync(id, selectedServices!, "ONLINE", actor, now);
                    if (hasVoucher)
                        await vouchers!.ApplyVoucherInBookingAsync(id, actor, form.VoucherCode!, now);
                    await db.SaveChangesAsync(ct);
                    await svcTx.CommitAsync(ct);
                }
                catch
                {
                    await svcTx.RollbackAsync(CancellationToken.None);
                    db.ChangeTracker.Clear();
                    var orphan = await db.DonDatSans.Include(d => d.ChiTietDatSans).SingleOrDefaultAsync(d => d.Id == id, CancellationToken.None);
                    if (orphan is not null && orphan.TrangThai == "CHO_THANH_TOAN")
                    {
                        var now = await ServerNow();
                        orphan.TrangThai = "DA_HUY";
                        orphan.ThoiGianHetHanGiuCho = null;
                        orphan.TongTienSan = 0m;
                        orphan.TongTienDichVu = 0m;
                        orphan.TongTienCocDo = 0m;
                        orphan.TienGiamGia = 0m;
                        orphan.VoucherIdSnapshot = null;
                        orphan.MaVoucherSnapshot = null;
                        orphan.LoaiGiamSnapshot = null;
                        orphan.GiaTriGiamSnapshot = null;
                        orphan.BenChiuGiamSnapshot = null;
                        orphan.TienCocYeuCau = 0m;
                        orphan.NgayCapNhat = now;
                        foreach (var s in orphan.ChiTietDatSans)
                        {
                            s.TrangThaiSlot = "DA_HUY";
                            s.NgayCapNhat = now;
                        }
                        await db.SaveChangesAsync(CancellationToken.None);
                    }
                    if (updates is not null) await updates.Calendar(form.CourtId);
                    throw;
                }
            }

            if(updates is not null) await updates.Calendar(form.CourtId);
            if(notifications is not null)
            {
                var created = await db.DonDatSans.AsNoTracking()
                    .Where(d => d.Id == id)
                    .Select(d => new
                    {
                        d.MaDatSan,
                        d.ThoiGianHetHanGiuCho,
                        Slot = d.ChiTietDatSans.Select(c => new
                        {
                            TenSan = c.San.TenSan,
                            c.NgaySuDung,
                            c.GioBatDau,
                            c.GioKetThuc
                        }).FirstOrDefault()
                    })
                    .SingleOrDefaultAsync(ct);
                if (created is not null)
                {
                    var slotInfo = created.Slot is null
                        ? ""
                        : $"{created.Slot.TenSan} ({created.Slot.NgaySuDung:dd/MM/yyyy} {VietnamTime.FormatSlot(created.Slot.GioBatDau, created.Slot.GioKetThuc)}) ";
                    var holdText = created.ThoiGianHetHanGiuCho.HasValue
                        ? $" Vui lòng thanh toán trước {created.ThoiGianHetHanGiuCho.Value:HH:mm dd/MM/yyyy}."
                        : "";
                    await notifications.TaoThongBaoAsync(
                        actor,
                        $"Đặt sân giữ chỗ #{created.MaDatSan}",
                        $"Đơn {created.MaDatSan} tại {slotInfo}đã được tạo.{holdText}",
                        NotificationTypes.DatSan,
                        $"/Bookings/Details/{id}",
                        $"NOTIF:ORDER_CREATED:{id}",
                        id,
                        "DON_DAT_SAN");
                }
            }
            return id;
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
    public async Task Expire(CancellationToken ct=default)
    {
        var now=await ServerNow();
        var courts=updates is null ? [] : await db.ChiTietDatSans.Where(c=>c.TrangThaiSlot=="GIU_CHO" && c.DonDatSan.ThoiGianHetHanGiuCho<=now).Select(c=>c.SanId).Distinct().ToListAsync(ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.usp_GiaiPhongGiuChoHetHan",ct);
        if (vouchers is not null) await vouchers.ReleaseExpiredVoucherHoldsAsync(now);
        if(updates is not null) foreach(var court in courts) await updates.Calendar(court);
    }
}

public class HoldExpiryWorker(IServiceScopeFactory scopes, IOptions<BookingOptions> options, ILogger<HoldExpiryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(options.Value.ExpiryIntervalSeconds));
        do
        {
            try { using var scope=scopes.CreateScope(); await scope.ServiceProvider.GetRequiredService<BookingService>().Expire(stoppingToken); }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested) { break; }
            catch(Exception ex) { logger.LogError(ex,"Hold expiry failed; next scheduled run will retry"); }
        } while(await timer.WaitForNextTickAsync(stoppingToken));
    }
}
