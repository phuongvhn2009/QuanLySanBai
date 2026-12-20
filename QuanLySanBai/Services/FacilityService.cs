using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.ViewModels;
namespace QuanLySanBai.Services;

public class FacilityService(QuanLySanBaiContext db, RealtimeUpdates? updates = null)
{
    public async Task<CoSo> Owned(long actor, long id, bool registrationOnly = false)
    {
        var c = await db.CoSos.SingleOrDefaultAsync(c => c.Id == id && c.ChuSoHuuId == actor);
        if(c is null || !registrationOnly && c.TrangThaiDuyet != "DA_DUYET") throw new FacilityAccessException();
        return c;
    }
    public async Task<long> SaveFacility(long actor, FacilityForm form)
    {
        if (!VietnamTime.ValidHours(form.Open, form.Close)) throw new BusinessException("Khoảng giờ mở cửa không hợp lệ.");
        if (string.IsNullOrWhiteSpace(form.Name) || string.IsNullOrWhiteSpace(form.Address)) throw new BusinessException("Nhập tên và địa chỉ cơ sở.");
        var phone = string.IsNullOrWhiteSpace(form.Phone) ? null : form.Phone.Trim();
        if (phone is null)
            throw new BusinessException("Vui lòng nhập số điện thoại hotline.");
        if (!System.Text.RegularExpressions.Regex.IsMatch(phone, @"^0[0-9]{8,10}$"))
            throw new BusinessException("Hotline chỉ gồm 9-11 chữ số, bắt đầu bằng 0.");
        await using var tx = await db.Database.BeginTransactionAsync();
        var c = form.Id == 0 ? new CoSo { ChuSoHuuId = actor, TrangThaiDuyet = "CHO_DUYET", NgayTao = VietnamTime.Now } : await Owned(actor, form.Id, registrationOnly: true);
        if (form.Id == 0) db.CoSos.Add(c);
        else if (c.TrangThaiDuyet=="TU_CHOI" || c.TenCoSo != form.Name.Trim() || c.DiaChi != form.Address.Trim()) c.TrangThaiDuyet = "CHO_DUYET";
        c.TenCoSo = form.Name.Trim(); c.DiaChi = form.Address.Trim(); c.SoDienThoaiHotline = phone;
        c.GioMoCua = form.Open; c.GioDongCua = form.Close; c.DangHoatDong = form.Active; c.NgayCapNhat = VietnamTime.Now;
        await db.SaveChangesAsync();
        if (form.Id == 0)
        {
            db.ThanhVienCoSos.Add(new ThanhVienCoSo { CoSoId = c.Id, NguoiDungId = actor, VaiTroNoiBo = "CHU_SAN", TrangThaiHoatDong = true, NgayThamGia = VietnamTime.Now });
            var role = await db.VaiTros.SingleAsync(r => r.MaVaiTro == "CHU_SAN");
            if (!await db.NguoiDungVaiTros.AnyAsync(r => r.NguoiDungId == actor && r.VaiTroId == role.Id)) db.NguoiDungVaiTros.Add(new NguoiDungVaiTro { NguoiDungId = actor, VaiTroId = role.Id, NgayGan = VietnamTime.Now });
            await db.SaveChangesAsync();
        }
        await tx.CommitAsync();
        if(updates is not null) {
            var users=await db.ThanhVienCoSos.Where(m=>m.CoSoId==c.Id).Select(m=>m.NguoiDungId).ToListAsync();
            foreach(var userId in users.Append(actor).Distinct()) await updates.Permissions(userId);
        }
        return c.Id;
    }
    public async Task DeletePendingFacility(long actor, long id)
    {
        var c = await Owned(actor, id, registrationOnly: true);
        if (c.TrangThaiDuyet == "DA_DUYET")
            throw new BusinessException("Không thể xóa cơ sở đã được duyệt.");
        var hasData = await db.Sans.AnyAsync(s => s.CoSoId == id)
            || await db.DonDatSans.AnyAsync(d => d.CoSoId == id);
        if (hasData)
            throw new BusinessException("Cơ sở đã phát sinh dữ liệu sân hoặc đơn đặt, không thể hủy.");

        await using var tx = await db.Database.BeginTransactionAsync();
        var memberIds = await db.ThanhVienCoSos.Where(m => m.CoSoId == id).Select(m => m.Id).ToListAsync();
        if (memberIds.Count > 0)
            await db.PhanQuyenThanhViens.Where(p => memberIds.Contains(p.ThanhVienCoSoId)).ExecuteDeleteAsync();
        await db.ThanhVienCoSos.Where(m => m.CoSoId == id).ExecuteDeleteAsync();
        db.CoSos.Remove(c);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }
    public async Task SaveCourt(long actor, CourtForm form)
    {
        await Owned(actor, form.FacilityId);
        var trimmedName = form.Name.Trim();
        if (await db.Sans.AnyAsync(s => s.CoSoId == form.FacilityId && s.Id != form.Id && s.TenSan == trimmedName))
            throw new BusinessException("Tên sân này đã tồn tại trong cơ sở. Vui lòng chọn tên khác.");
        if (!await db.LoaiSans.AnyAsync(t => t.Id == form.TypeId && t.MonTheThao.TrangThai)) throw new BusinessException("Loại sân/môn thể thao không hoạt động.");
        var court = form.Id == 0 ? new San { CoSoId = form.FacilityId, NgayTao = VietnamTime.Now } : await db.Sans.SingleOrDefaultAsync(s => s.Id == form.Id && s.CoSoId == form.FacilityId) ?? throw new FacilityAccessException();
        if (form.Id == 0) db.Sans.Add(court);
        court.TenSan = trimmedName; court.LoaiSanId = form.TypeId; court.DangHoatDong = form.Active; court.DangBaoTri = form.Maintenance; court.NgayCapNhat = VietnamTime.Now;
        await db.SaveChangesAsync();
    }
    public async Task DeleteCourt(long actor, long facilityId, long id)
    {
        await Owned(actor, facilityId);
        var court = await db.Sans.SingleOrDefaultAsync(s => s.Id == id && s.CoSoId == facilityId) ?? throw new FacilityAccessException();
        var inUse = await db.ChiTietDatSans.AnyAsync(c => c.SanId == id)
            || await db.LichDatCoDinhs.AnyAsync(r => r.SanId == id)
            || await db.YeuCauDoiLiches.AnyAsync(y => y.SanMoiId == id);
        if (inUse)
            throw new BusinessException("Sân đã phát sinh đơn đặt hoặc dữ liệu lịch sử, không thể xóa. Hãy tắt 'Đang hoạt động' để ẩn sân.");

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.BaoCaoHieuSuatSans.Where(b => b.SanId == id).ExecuteDeleteAsync();
        await db.HinhAnhSans.Where(h => h.SanId == id).ExecuteDeleteAsync();
        await db.BangGia.Where(b => b.SanId == id).ExecuteDeleteAsync();
        await db.LichKhoaSans.Where(l => l.SanId == id).ExecuteDeleteAsync();
        db.Sans.Remove(court);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }
    public async Task SaveHours(long actor, HoursForm form)
    {
        await Owned(actor, form.FacilityId);
        if (form.Weekday is < 1 or > 7 || !form.Closed && !VietnamTime.ValidHours(form.Open, form.Close)) throw new BusinessException("Thứ hoặc khoảng giờ không hợp lệ.");
        var hours = await db.LichHoatDongCoSos.SingleOrDefaultAsync(h => h.CoSoId == form.FacilityId && h.ThuTrongTuan == form.Weekday);
        if (hours is null) { hours = new LichHoatDongCoSo { CoSoId = form.FacilityId, ThuTrongTuan = form.Weekday }; db.LichHoatDongCoSos.Add(hours); }
        hours.GioMoCua = form.Open; hours.GioDongCua = form.Close; hours.NghiCaNgay = form.Closed;
        await db.SaveChangesAsync();
    }
    public async Task AddSlot(long actor, SlotForm form)
    {
        await Owned(actor, form.FacilityId);
        if (!VietnamTime.ValidHours(form.Start, form.End)) throw new BusinessException("Khung giờ không hợp lệ; 00:00 ở giờ kết thúc nghĩa là 24:00.");
        var baseDate = new DateOnly(2000, 1, 1);
        var newStart = VietnamTime.Start(baseDate, form.Start);
        var newEnd = VietnamTime.End(baseDate, form.End);
        var existingSlots = await db.KhungGioMacDinhs.AsNoTracking().Where(k => k.CoSoId == form.FacilityId).ToListAsync();
        if (existingSlots.Any(k => VietnamTime.Start(baseDate, k.GioBatDau) < newEnd && newStart < VietnamTime.End(baseDate, k.GioKetThuc)))
            throw new BusinessException("Khung giờ mới bị giao nhau với khung giờ mặc định đã có của cơ sở.");
        db.KhungGioMacDinhs.Add(new KhungGioMacDinh { CoSoId = form.FacilityId, GioBatDau = form.Start, GioKetThuc = form.End });
        await db.SaveChangesAsync();
    }
    public async Task DeleteSlot(long actor, long facilityId, int slotId)
    {
        await Owned(actor, facilityId);
        var slot = await db.KhungGioMacDinhs.SingleOrDefaultAsync(k => k.Id == slotId && k.CoSoId == facilityId)
            ?? throw new FacilityAccessException();
        var inUse = await db.ChiTietDatSans.AnyAsync(c => c.KhungGioId == slotId)
            || await db.LichDatCoDinhs.AnyAsync(l => l.KhungGioId == slotId)
            || await db.YeuCauDoiLiches.AnyAsync(y => y.KhungGioMoiId == slotId);
        if (inUse)
            throw new BusinessException("Khung giờ đã có đơn đặt, lịch cố định hoặc yêu cầu đổi lịch nên không thể xóa.");

        await using var tx = await db.Database.BeginTransactionAsync();
        var unusedPrices = await db.BangGia.Where(g => g.KhungGioId == slotId).ToListAsync();
        if (unusedPrices.Count > 0) db.BangGia.RemoveRange(unusedPrices);
        db.KhungGioMacDinhs.Remove(slot);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }
    public async Task<(int Deleted, int Kept)> DeleteUnusedSlots(long actor, long facilityId)
    {
        await Owned(actor, facilityId);
        var slots = await db.KhungGioMacDinhs.Where(k => k.CoSoId == facilityId).ToListAsync();
        if (slots.Count == 0)
            throw new BusinessException("Cơ sở chưa có khung giờ nào.");

        var slotIds = slots.Select(s => s.Id).ToList();
        var usedIds = new HashSet<int>();
        foreach (var id in await db.ChiTietDatSans.Where(c => slotIds.Contains(c.KhungGioId)).Select(c => c.KhungGioId).Distinct().ToListAsync()) usedIds.Add(id);
        foreach (var id in await db.LichDatCoDinhs.Where(l => slotIds.Contains(l.KhungGioId)).Select(l => l.KhungGioId).Distinct().ToListAsync()) usedIds.Add(id);
        foreach (var id in await db.YeuCauDoiLiches.Where(y => slotIds.Contains(y.KhungGioMoiId)).Select(y => y.KhungGioMoiId).Distinct().ToListAsync()) usedIds.Add(id);

        var removable = slots.Where(s => !usedIds.Contains(s.Id)).ToList();
        if (removable.Count == 0)
            throw new BusinessException("Không có khung giờ trống nào để xóa (tất cả đều đang có đơn đặt hoặc lịch cố định).");

        var removableIds = removable.Select(s => s.Id).ToList();
        await using var tx = await db.Database.BeginTransactionAsync();
        var unusedPrices = await db.BangGia.Where(g => removableIds.Contains(g.KhungGioId)).ToListAsync();
        if (unusedPrices.Count > 0) db.BangGia.RemoveRange(unusedPrices);
        db.KhungGioMacDinhs.RemoveRange(removable);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return (removable.Count, slots.Count - removable.Count);
    }
    public async Task<int> GenerateSlots(long actor, long facilityId, TimeOnly start, TimeOnly end, int stepMinutes)
    {
        await Owned(actor, facilityId);
        if (!VietnamTime.ValidHours(start, end) || stepMinutes is not (30 or 60 or 90 or 120))
            throw new BusinessException("Khoảng giờ hoặc thời lượng mỗi khung không hợp lệ.");

        int ToMins(TimeOnly t, bool isEnd) => isEnd && t == TimeOnly.MinValue ? 1440 : t.Hour * 60 + t.Minute;
        var sMin = ToMins(start, false);
        var eMin = ToMins(end, true);
        if (eMin - sMin < stepMinutes)
            throw new BusinessException("Khoảng giờ phải lớn hơn hoặc bằng thời lượng mỗi khung.");

        var existing = await db.KhungGioMacDinhs.Where(k => k.CoSoId == facilityId)
            .Select(k => new { Start = k.GioBatDau, End = k.GioKetThuc })
            .ToListAsync();
        var ranges = existing.Select(x => (Start: ToMins(x.Start, false), End: ToMins(x.End, true))).ToList();

        int added = 0;
        for (int cur = sMin; cur + stepMinutes <= eMin; cur += stepMinutes)
        {
            int next = cur + stepMinutes;
            if (ranges.Any(r => cur < r.End && r.Start < next)) continue;
            var sTime = new TimeOnly(cur / 60, cur % 60);
            var eTime = next == 1440 ? TimeOnly.MinValue : new TimeOnly(next / 60, next % 60);
            db.KhungGioMacDinhs.Add(new KhungGioMacDinh { CoSoId = facilityId, GioBatDau = sTime, GioKetThuc = eTime });
            ranges.Add((cur, next));
            added++;
        }

        if (added == 0)
            throw new BusinessException("Không có khung mới nào được tạo (các khoảng giờ này đã bị trùng với khung hiện có). Hãy xóa khung cũ trước nếu muốn chia lại.");

        await db.SaveChangesAsync();
        return added;
    }
    public async Task<CoSo> RequirePriceAccess(long actor, long id)
    {
        var c = await db.CoSos.SingleOrDefaultAsync(x => x.Id == id && x.TrangThaiDuyet == "DA_DUYET");
        if (c is null) throw new FacilityAccessException();
        if (c.ChuSoHuuId == actor) return c;
        if (await new AccessService(db).HasPermission(actor, id, "QUAN_LY_GIA")) return c;
        throw new FacilityAccessException();
    }

    public static string WeekdayName(int weekday) => weekday switch
    {
        1 => "Thứ Hai",
        2 => "Thứ Ba",
        3 => "Thứ Tư",
        4 => "Thứ Năm",
        5 => "Thứ Sáu",
        6 => "Thứ Bảy",
        7 => "Chủ Nhật",
        _ => $"Thứ {weekday}"
    };

    private static bool RangeContainsWeekday(DateOnly from, DateOnly until, int weekday)
    {
        for (var d = from; d <= until && d <= from.AddDays(7); d = d.AddDays(1))
            if (VietnamTime.Weekday(d) == weekday)
                return true;
        return false;
    }

    public async Task AddPrice(long actor, PriceForm form)
    {
        await RequirePriceAccess(actor, form.FacilityId);
        if (!await db.Sans.AnyAsync(s => s.Id == form.CourtId && s.CoSoId == form.FacilityId) || !await db.KhungGioMacDinhs.AnyAsync(k => k.Id == form.SlotId && k.CoSoId == form.FacilityId)) throw new FacilityAccessException();

        var targets = form.Weekdays is { Count: > 0 } ? form.Weekdays.Distinct().ToList() : [form.Weekday];
        if (targets.Any(w => w is < 1 or > 7) || form.Price < 0 || form.Deposit < 0 || form.Deposit > form.Price || form.Until < form.From || decimal.Round(form.Price,2)!=form.Price || decimal.Round(form.Deposit,2)!=form.Deposit)
            throw new BusinessException("Giá, cọc, thứ hoặc ngày hiệu lực không hợp lệ. Tiền có tối đa hai chữ số thập phân.");

        if (form.Until.HasValue)
        {
            var matched = targets.Where(w => RangeContainsWeekday(form.From, form.Until.Value, w)).ToList();
            if (matched.Count == 0)
                throw new BusinessException($"Khoảng ngày {form.From:dd/MM/yyyy}–{form.Until.Value:dd/MM/yyyy} không có ngày {string.Join(", ", targets.Select(WeekdayName))}. Hãy chọn đúng thứ trong khoảng ngày đó.");
            if (form.Weekdays is { Count: > 0 })
                targets = matched;
        }

        await using var tx = await db.Database.BeginTransactionAsync();
        if (form.ReplaceExisting)
        {
            var maxEnd = form.Until ?? new DateOnly(9999, 12, 31);
            var overlapping = await db.BangGia
                .Where(g => g.SanId == form.CourtId && g.KhungGioId == form.SlotId && targets.Contains(g.ThuTrongTuan) && g.DangApDung &&
                            g.NgayHieuLucTu <= maxEnd && (g.NgayHieuLucDen == null || g.NgayHieuLucDen >= form.From))
                .ToListAsync();
            foreach (var old in overlapping)
                old.DangApDung = false;
            if (overlapping.Count > 0)
                await db.SaveChangesAsync();
        }
        else
        {
            var maxEnd = form.Until ?? new DateOnly(9999, 12, 31);
            var hasOverlap = await db.BangGia.AsNoTracking().AnyAsync(g =>
                g.SanId == form.CourtId &&
                g.KhungGioId == form.SlotId &&
                targets.Contains(g.ThuTrongTuan) &&
                g.DangApDung &&
                g.NgayHieuLucTu <= maxEnd &&
                (g.NgayHieuLucDen == null || g.NgayHieuLucDen >= form.From));
            if (hasOverlap)
                throw new BusinessException("Bảng giá mới bị trùng hoặc chồng lấn hiệu lực với bảng giá đang áp dụng. Hãy tích 'Thay thế bảng giá cũ' hoặc chọn khoảng ngày khác.");
        }

        foreach (var weekday in targets)
            db.BangGia.Add(new BangGium { SanId = form.CourtId, KhungGioId = form.SlotId, GiaThue = form.Price, TienCocToiThieu = form.Deposit, ThuTrongTuan = weekday, NgayHieuLucTu = form.From, NgayHieuLucDen = form.Until, DangApDung = true });

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        if (updates is not null) await updates.Calendar(form.CourtId);
    }
    public async Task StopPrice(long actor, long facilityId, long id)
    {
        await RequirePriceAccess(actor, facilityId);
        var price = await db.BangGia.SingleOrDefaultAsync(p => p.Id == id && p.San.CoSoId == facilityId) ?? throw new FacilityAccessException();
        price.DangApDung = false; await db.SaveChangesAsync();
        if (updates is not null) await updates.Calendar(price.SanId);
    }

    public async Task ResumePrice(long actor, long facilityId, long id)
    {
        await RequirePriceAccess(actor, facilityId);
        await using var tx = await db.Database.BeginTransactionAsync();
        var price = await db.BangGia.SingleOrDefaultAsync(p => p.Id == id && p.San.CoSoId == facilityId)
            ?? throw new FacilityAccessException();
        if (price.DangApDung)
        {
            await tx.CommitAsync();
            return;
        }

        var maxEnd = price.NgayHieuLucDen ?? new DateOnly(9999, 12, 31);
        var hasConflict = await db.BangGia.AnyAsync(g =>
            g.Id != price.Id &&
            g.SanId == price.SanId &&
            g.KhungGioId == price.KhungGioId &&
            g.ThuTrongTuan == price.ThuTrongTuan &&
            g.DangApDung &&
            g.NgayHieuLucTu <= maxEnd &&
            (g.NgayHieuLucDen == null || g.NgayHieuLucDen >= price.NgayHieuLucTu));

        if (hasConflict)
            throw new BusinessException("Đang có mức giá khác hoạt động trùng khung giờ/thứ/ngày này. Hãy tắt giá đang chạy trước hoặc tạo mức giá mới.");

        price.DangApDung = true;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        if (updates is not null) await updates.Calendar(price.SanId);
    }
    public static void ValidateFees(List<FeeForm> fees)
    {
        var ordered = fees.OrderBy(f => f.From).ToList();
        if (ordered.Count == 0 || ordered[0].From != 0 || ordered[^1].Until != null) throw new BusinessException("Mức phí phải bao phủ từ 0 giờ đến vô hạn.");
        for (var i=0; i<ordered.Count; i++)
        {
            var f=ordered[i];
            if (f.From < 0 || f.Until <= f.From || f.CancelPercent is < 0 or > 100 || f.ChangePercent is < 0 or > 100 || i < ordered.Count-1 && f.Until != ordered[i+1].From) throw new BusinessException("Các mức phí phải liên tục, không chồng lấn; tỷ lệ từ 0 đến 100%.");
        }
    }
    public async Task AddPolicy(long actor, PolicyForm form)
    {
        await Owned(actor, form.FacilityId); ValidateFees(form.Fees);
        if (form.Until < form.From) throw new BusinessException("Ngày hết hiệu lực phải sau ngày bắt đầu.");
        var maxEnd = form.Until ?? new DateOnly(9999, 12, 31);
        var hasOverlap = await db.ChinhSachHuyDois.AsNoTracking().AnyAsync(p =>
            p.CoSoId == form.FacilityId &&
            p.NgayHieuLucTu <= maxEnd &&
            (p.NgayHieuLucDen == null || p.NgayHieuLucDen >= form.From));
        if (hasOverlap)
            throw new BusinessException("Khoảng hiệu lực chính sách hủy/đổi bị chồng lấn với chính sách đã tồn tại của cơ sở.");
        var policy = new ChinhSachHuyDoi { CoSoId = form.FacilityId, TenChinhSach = form.Name.Trim(), ChoPhepDoiLich = form.AllowChange, NgayHieuLucTu = form.From, NgayHieuLucDen = form.Until, NgayTao = VietnamTime.Now };
        foreach(var fee in form.Fees) policy.MucPhiHuyDois.Add(new MucPhiHuyDoi { SoGioTuTruocTran = fee.From, SoGioDenTruocTran = fee.Until, TiLePhiHuy = fee.CancelPercent, TiLePhiDoi = fee.ChangePercent });
        db.ChinhSachHuyDois.Add(policy); await db.SaveChangesAsync();
    }
    public async Task ClosePolicy(long actor, long facilityId, long id, DateOnly until)
    {
        await Owned(actor, facilityId);
        var policy = await db.ChinhSachHuyDois.SingleOrDefaultAsync(p => p.Id == id && p.CoSoId == facilityId) ?? throw new FacilityAccessException();
        if (until < policy.NgayHieuLucTu || until < VietnamTime.Today) throw new BusinessException("Chỉ đóng hiệu lực từ hôm nay trở đi, không trước ngày bắt đầu.");
        policy.NgayHieuLucDen = until; await db.SaveChangesAsync();
    }
    public async Task AddLock(long actor, LockForm form)
    {
        await Owned(actor, form.FacilityId);
        if (!await db.Sans.AnyAsync(s => s.Id == form.CourtId && s.CoSoId == form.FacilityId)) throw new FacilityAccessException();
        if (form.End <= form.Start) throw new BusinessException("Thời gian khóa không hợp lệ.");
        db.LichKhoaSans.Add(new LichKhoaSan { SanId = form.CourtId, BatDauLuc = form.Start, KetThucLuc = form.End, LyDo = form.Reason, NguoiTaoId = actor, TrangThai = "DANG_AP_DUNG", NgayTao = VietnamTime.Now });
        await db.SaveChangesAsync();
    }
    public async Task CancelLock(long actor, long facilityId, long id)
    {
        await Owned(actor, facilityId);
        var item = await db.LichKhoaSans.SingleOrDefaultAsync(l => l.Id == id && l.San.CoSoId == facilityId) ?? throw new FacilityAccessException();
        item.TrangThai = "DA_HUY"; await db.SaveChangesAsync();
    }
    public async Task<FacilityDashboard> Dashboard(long actor, long id)
    {
        var facility = await RequirePriceAccess(actor, id);
        var isOwner = facility.ChuSoHuuId == actor;
        var courts = await db.Sans.Where(s => s.CoSoId == id)
            .Include(s => s.LoaiSan).ThenInclude(t => t.MonTheThao)
            .Include(s => s.HinhAnhSans)
            .ToListAsync();
        var slots = await db.KhungGioMacDinhs.Where(s => s.CoSoId == id).OrderBy(s => s.GioBatDau).ToListAsync();
        var hours = await db.LichHoatDongCoSos.Where(h => h.CoSoId == id).OrderBy(h => h.ThuTrongTuan).ToListAsync();
        var prices = await db.BangGia.Where(p => p.San.CoSoId == id).Include(p => p.KhungGio).Include(p => p.San).ToListAsync();
        var policies = await db.ChinhSachHuyDois.Where(p => p.CoSoId == id).Include(p => p.MucPhiHuyDois).ToListAsync();
        var locks = await db.LichKhoaSans.Where(l => l.San.CoSoId == id).Include(l => l.San).ToListAsync();

        var today = VietnamTime.Today;
        var todayWeekday = VietnamTime.Weekday(today);
        var warnings = new List<string>();
        if (!courts.Any(s => s.DangHoatDong && !s.DangBaoTri))
            warnings.Add("Chưa có sân đang hoạt động để khách đặt.");
        if (slots.Count == 0)
            warnings.Add("Chưa cấu hình khung giờ mặc định.");
        if (!policies.Any(p => p.NgayHieuLucTu <= today && (p.NgayHieuLucDen == null || p.NgayHieuLucDen >= today)))
            warnings.Add("Chưa có Chính sách hủy/đổi hiệu lực hôm nay (khách hàng sẽ thấy 'Chưa đủ chính sách' và không thể đặt).");

        foreach (var court in courts.Where(s => s.DangHoatDong && !s.DangBaoTri))
        {
            var hasTodayPrice = prices.Any(p => p.SanId == court.Id && p.DangApDung && p.ThuTrongTuan == todayWeekday && p.NgayHieuLucTu <= today && (p.NgayHieuLucDen == null || p.NgayHieuLucDen >= today));
            if (!hasTodayPrice && slots.Count > 0)
                warnings.Add($"Sân '{court.TenSan}' chưa có bảng giá áp dụng cho hôm nay ({WeekdayName(todayWeekday)}, {today:dd/MM/yyyy}).");
        }

        return new FacilityDashboard
        {
            Facility = facility,
            IsOwner = isOwner,
            CanManagePrices = true,
            ReadinessWarnings = warnings,
            Courts = courts,
            Slots = slots,
            Hours = hours,
            Prices = prices,
            Policies = policies,
            Locks = locks
        };
    }
}
