using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Services;

public class MatchmakingService(QuanLySanBaiContext db, TimeProvider clock)
{
    public static readonly string[] AllowedSelfLevels = ["Mới chơi", "Phong trào", "Khá", "Bán chuyên", "Chuyên nghiệp"];

    private DateTime Now => clock.GetUtcNow().UtcDateTime.AddHours(7);

    private Task<DateTime> ServerNowAsync() =>
        db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync();

    public static string ComputeRank(int elo) => elo switch
    {
        < 900 => "Mới chơi",
        < 1150 => "Phong trào",
        < 1400 => "Khá",
        < 1700 => "Bán chuyên",
        _ => "Chuyên nghiệp"
    };

    public static string RoomStatusLabel(string status) => status switch
    {
        "DANG_TUYEN" => "Đang tuyển",
        "DU_NGUOI" => "Đủ người",
        "DANG_DAU" => "Đang đấu",
        "HOAN_THANH" => "Hoàn thành",
        "DA_HUY" => "Đã hủy",
        _ => status
    };

    public static string RoomTypeLabel(string type) => type switch
    {
        "GHEP_NGUOI" => "Ghép người lẻ",
        "TIM_DOI" => "Tìm đội giao hữu",
        _ => type
    };

    public static string MemberStatusLabel(string status) => status switch
    {
        "DA_THAM_GIA" => "Đang tham gia",
        "CHO_DUYET" => "Chờ duyệt",
        "DA_ROI" => "Đã rời phòng",
        "BI_TU_CHOI" => "Đã từ chối / Mời ra",
        _ => status
    };

    public static (bool Blocked, string? Reason) EvaluateAccountRestriction(NguoiDung user, DateTime now)
    {
        if (!user.TrangThai)
            return (true, "Tài khoản của bạn đang bị khóa.");
        if (user.BiKhoaGhepTran)
            return (true, "Tài khoản của bạn đang bị khóa tính năng ghép trận.");
        if (user.KhoaGhepTranDen is { } until && until > now)
            return (true, $"Tài khoản bị hạn chế ghép trận đến {until:HH:mm dd/MM/yyyy}.");
        return (false, null);
    }

    private async Task<NguoiDung> EnsureCanMatchmakeAsync(long userId, DateTime now)
    {
        var user = await db.NguoiDungs.SingleOrDefaultAsync(u => u.Id == userId)
            ?? throw new FacilityAccessException();
        var (blocked, reason) = EvaluateAccountRestriction(user, now);
        if (blocked)
            throw new BusinessException(reason!);
        return user;
    }

    private async Task<HoSoTrinhDo> GetOrCreateProfileInternalAsync(long userId, int sportId, DateTime now)
    {
        var profile = await db.HoSoTrinhDos.SingleOrDefaultAsync(p => p.NguoiDungId == userId && p.MonTheThaoId == sportId);
        if (profile is not null)
            return profile;

        profile = new HoSoTrinhDo
        {
            NguoiDungId = userId,
            MonTheThaoId = sportId,
            DiemElo = 1000,
            HangTrinhDo = ComputeRank(1000),
            SoTranDaDau = 0,
            SoTranThang = 0,
            SoTranThua = 0,
            SoTranHoa = 0,
            NgayCapNhat = now
        };
        db.HoSoTrinhDos.Add(profile);
        await db.SaveChangesAsync();
        return profile;
    }

    public async Task<SkillProfilePageVM> GetSkillProfilesAsync(long userId)
    {
        var now = await ServerNowAsync();
        var user = await db.NguoiDungs.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId)
            ?? throw new FacilityAccessException();
        var (blocked, reason) = EvaluateAccountRestriction(user, now);

        var sports = await db.MonTheThaos.AsNoTracking()
            .Where(m => m.TrangThai)
            .OrderBy(m => m.TenMon)
            .ToListAsync();

        var profiles = await db.HoSoTrinhDos.AsNoTracking()
            .Include(p => p.MonTheThao)
            .Where(p => p.NguoiDungId == userId)
            .OrderBy(p => p.MonTheThao.TenMon)
            .ToListAsync();

        var profileIds = profiles.Select(p => p.Id).ToList();
        var history = profileIds.Count == 0
            ? []
            : await db.LichSuElos.AsNoTracking()
                .Include(h => h.HoSoTrinhDo).ThenInclude(p => p.MonTheThao)
                .Include(h => h.KetQuaTranDau).ThenInclude(k => k.PhongGhep)
                .Where(h => profileIds.Contains(h.HoSoTrinhDoId))
                .OrderByDescending(h => h.Id)
                .Take(30)
                .ToListAsync();

        return new SkillProfilePageVM
        {
            Account = user,
            ServerNow = now,
            IsMatchmakingBlocked = blocked,
            BlockReason = reason,
            Sports = sports,
            Profiles = profiles,
            RecentEloHistory = history
        };
    }

    public async Task UpsertSkillProfileAsync(long userId, SkillProfileForm form)
    {
        var level = form.SelfLevel?.Trim() ?? "";
        if (!AllowedSelfLevels.Contains(level, StringComparer.Ordinal))
            throw new BusinessException("Hạng trình độ tự đánh giá không hợp lệ.");

        var now = await ServerNowAsync();
        await EnsureCanMatchmakeAsync(userId, now);

        var sport = await db.MonTheThaos.AsNoTracking()
            .SingleOrDefaultAsync(m => m.Id == form.SportId && m.TrangThai)
            ?? throw new BusinessException("Môn thể thao không tồn tại hoặc đã ngừng hoạt động.");

        var profile = await db.HoSoTrinhDos.SingleOrDefaultAsync(p => p.NguoiDungId == userId && p.MonTheThaoId == sport.Id);
        if (profile is null)
        {
            db.HoSoTrinhDos.Add(new HoSoTrinhDo
            {
                NguoiDungId = userId,
                MonTheThaoId = sport.Id,
                DiemElo = 1000,
                HangTrinhDo = level,
                SoTranDaDau = 0,
                SoTranThang = 0,
                SoTranThua = 0,
                SoTranHoa = 0,
                NgayCapNhat = now
            });
        }
        else
        {
            if (profile.SoTranDaDau > 0)
                throw new BusinessException("Hồ sơ đã có lịch sử thi đấu nên hạng trình độ được tính tự động theo Elo.");

            profile.HangTrinhDo = level;
            profile.NgayCapNhat = now;
        }

        await db.SaveChangesAsync();
    }

    public async Task<RoomListVM> GetRoomsAsync(long? viewerId, RoomFilterForm filter)
    {
        var now = await ServerNowAsync();
        var sports = await db.MonTheThaos.AsNoTracking()
            .Where(m => m.TrangThai)
            .OrderBy(m => m.TenMon)
            .ToListAsync();

        bool blocked = false;
        string? blockReason = null;
        if (viewerId is > 0)
        {
            var user = await db.NguoiDungs.AsNoTracking().SingleOrDefaultAsync(u => u.Id == viewerId.Value);
            if (user is not null)
                (blocked, blockReason) = EvaluateAccountRestriction(user, now);
        }

        var query = db.PhongGhepTrans.AsNoTracking()
            .Include(r => r.MonTheThao)
            .Include(r => r.NguoiTao)
            .Include(r => r.ThanhVienPhongs)
            .Include(r => r.ChiTietDatSan).ThenInclude(c => c.San).ThenInclude(s => s.CoSo)
            .AsQueryable();

        if (filter.SportId is > 0)
            query = query.Where(r => r.MonTheThaoId == filter.SportId.Value);

        if (filter.RoomType is "GHEP_NGUOI" or "TIM_DOI")
            query = query.Where(r => r.TheLoai == filter.RoomType);

        if (!string.IsNullOrWhiteSpace(filter.Status) &&
            filter.Status is "DANG_TUYEN" or "DU_NGUOI" or "DANG_DAU" or "HOAN_THANH" or "DA_HUY")
        {
            query = query.Where(r => r.TrangThai == filter.Status);
        }
        else if (!filter.OnlyMine)
        {
            query = query.Where(r => r.TrangThai == "DANG_TUYEN" || r.TrangThai == "DU_NGUOI" || r.TrangThai == "DANG_DAU");
        }

        if (filter.OnlyMine && viewerId is > 0)
        {
            query = query.Where(r =>
                r.NguoiTaoId == viewerId.Value ||
                r.ThanhVienPhongs.Any(m => m.NguoiDungId == viewerId.Value && m.TrangThaiThamGia == "DA_THAM_GIA"));
        }

        var rows = await query
            .OrderByDescending(r => r.Id)
            .Take(100)
            .ToListAsync();

        var cards = rows.Select(r => new RoomCardVM
        {
            Room = r,
            ActiveMemberCount = r.ThanhVienPhongs.Count(m => m.TrangThaiThamGia == "DA_THAM_GIA"),
            ViewerJoined = viewerId is > 0 && r.ThanhVienPhongs.Any(m => m.NguoiDungId == viewerId.Value && m.TrangThaiThamGia == "DA_THAM_GIA"),
            ViewerIsHost = viewerId is > 0 && r.NguoiTaoId == viewerId.Value
        }).ToList();

        return new RoomListVM
        {
            Filter = filter,
            Sports = sports,
            Rooms = cards,
            IsSignedIn = viewerId is > 0,
            IsMatchmakingBlocked = blocked,
            BlockReason = blockReason
        };
    }

    public async Task<CreateRoomVM> GetCreateRoomViewModelAsync(long userId, long? preselectedSlotId = null)
    {
        var now = await ServerNowAsync();
        var user = await db.NguoiDungs.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId)
            ?? throw new FacilityAccessException();
        var (blocked, reason) = EvaluateAccountRestriction(user, now);

        var activeRoomSlotIds = await db.PhongGhepTrans.AsNoTracking()
            .Where(r => r.TrangThai == "DANG_TUYEN" || r.TrangThai == "DU_NGUOI" || r.TrangThai == "DANG_DAU")
            .Select(r => r.ChiTietDatSanId)
            .ToListAsync();

        var slots = await db.ChiTietDatSans.AsNoTracking()
            .Include(c => c.DonDatSan).ThenInclude(d => d.CoSo)
            .Include(c => c.San).ThenInclude(s => s.LoaiSan).ThenInclude(l => l.MonTheThao)
            .Where(c =>
                c.DonDatSan.NguoiDungId == userId &&
                (c.DonDatSan.TrangThai == "DA_XAC_NHAN" || c.DonDatSan.TrangThai == "DANG_SU_DUNG") &&
                (c.TrangThaiSlot == "DA_XAC_NHAN" || c.TrangThaiSlot == "DA_CHECK_IN") &&
                !activeRoomSlotIds.Contains(c.Id))
            .OrderBy(c => c.NgaySuDung)
            .ThenBy(c => c.GioBatDau)
            .Take(50)
            .ToListAsync();

        var eligible = slots
            .Where(c => VietnamTime.End(c.NgaySuDung, c.GioKetThuc) > now)
            .Select(c => new EligibleBookingOption
            {
                SlotId = c.Id,
                OrderId = c.DonDatSanId,
                OrderCode = c.DonDatSan.MaDatSan,
                FacilityName = c.DonDatSan.CoSo.TenCoSo,
                CourtName = c.San.TenSan,
                SportId = c.San.LoaiSan.MonTheThaoId,
                SportName = c.San.LoaiSan.MonTheThao.TenMon,
                CourtCapacity = Math.Max(2, c.San.LoaiSan.SucChuaNguoi),
                Date = c.NgaySuDung,
                Start = c.GioBatDau,
                End = c.GioKetThuc,
                SlotPrice = c.GiaThue
            })
            .ToList();

        var selected = eligible.FirstOrDefault(x => preselectedSlotId.HasValue && x.SlotId == preselectedSlotId.Value)
            ?? eligible.FirstOrDefault();

        var form = new CreateRoomForm();
        if (selected is not null)
        {
            form.ChiTietDatSanId = selected.SlotId;
            form.MonTheThaoId = selected.SportId;
            form.SoLuongToiDa = Math.Clamp(selected.CourtCapacity, 2, 50);
            form.TieuDe = $"{selected.SportName} - {selected.CourtName} ({selected.Date:dd/MM})";
            form.TienChiaMoiNguoi = form.SoLuongToiDa > 0
                ? decimal.Round(selected.SlotPrice / form.SoLuongToiDa, 0, MidpointRounding.AwayFromZero)
                : 0m;
        }

        return new CreateRoomVM
        {
            Form = form,
            EligibleBookings = eligible,
            IsMatchmakingBlocked = blocked,
            BlockReason = reason
        };
    }

    public async Task<long> CreateRoomAsync(long userId, CreateRoomForm form)
    {
        var title = form.TieuDe?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(title) || title.Length > 150)
            throw new BusinessException("Tiêu đề phòng phải từ 1 đến 150 ký tự.");
        if (form.TheLoai is not ("GHEP_NGUOI" or "TIM_DOI"))
            throw new BusinessException("Thể loại phòng không hợp lệ.");
        if (form.DiemEloToiThieu < 0 || form.DiemEloToiDa < form.DiemEloToiThieu || form.DiemEloToiDa > 3000)
            throw new BusinessException("Khoảng điểm Elo không hợp lệ (0 đến 3000 và tối thiểu <= tối đa).");
        if (form.SoLuongToiDa < 2 || form.SoLuongToiDa > 50)
            throw new BusinessException("Số lượng người tối đa phải từ 2 đến 50.");
        if (form.TienChiaMoiNguoi < 0 || form.TienChiaMoiNguoi > 100000000m || decimal.Round(form.TienChiaMoiNguoi, 2) != form.TienChiaMoiNguoi)
            throw new BusinessException("Tiền chia mỗi người không hợp lệ.");

        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync(
            "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'QLSB:GHEP_TRAN_CREATE',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=10000; IF @r<0 THROW 51310,N'Hệ thống đang bận tạo phòng, hãy thử lại.',1;");

        var now = await ServerNowAsync();
        await EnsureCanMatchmakeAsync(userId, now);

        var slot = await db.ChiTietDatSans
            .Include(c => c.DonDatSan)
            .Include(c => c.San).ThenInclude(s => s.LoaiSan)
            .SingleOrDefaultAsync(c => c.Id == form.ChiTietDatSanId)
            ?? throw new BusinessException("Không tìm thấy buổi đặt sân được chọn.");

        if (slot.DonDatSan.NguoiDungId != userId)
            throw new FacilityAccessException();

        if (slot.DonDatSan.TrangThai is not ("DA_XAC_NHAN" or "DANG_SU_DUNG") ||
            slot.TrangThaiSlot is not ("DA_XAC_NHAN" or "DA_CHECK_IN"))
            throw new BusinessException("Chỉ được mở phòng khi buổi đặt sân đã xác nhận hoặc đã check-in.");

        if (VietnamTime.End(slot.NgaySuDung, slot.GioKetThuc) <= now)
            throw new BusinessException("Buổi đặt sân đã kết thúc, không thể mở phòng ghép trận.");

        var actualSportId = slot.San.LoaiSan.MonTheThaoId;
        if (form.MonTheThaoId > 0 && form.MonTheThaoId != actualSportId)
            throw new BusinessException("Môn thể thao của phòng không khớp với môn của sân đã đặt.");

        var hasActiveRoom = await db.PhongGhepTrans.AnyAsync(r =>
            r.ChiTietDatSanId == slot.Id &&
            (r.TrangThai == "DANG_TUYEN" || r.TrangThai == "DU_NGUOI" || r.TrangThai == "DANG_DAU"));
        if (hasActiveRoom)
            throw new BusinessException("Buổi đặt sân này đã có phòng ghép trận đang hoạt động.");

        await GetOrCreateProfileInternalAsync(userId, actualSportId, now);

        var room = new PhongGhepTran
        {
            MaPhong = $"PGT{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}",
            NguoiTaoId = userId,
            ChiTietDatSanId = slot.Id,
            MonTheThaoId = actualSportId,
            TieuDe = title,
            TheLoai = form.TheLoai,
            DiemEloToiThieu = form.DiemEloToiThieu,
            DiemEloToiDa = form.DiemEloToiDa,
            SoLuongToiDa = form.SoLuongToiDa,
            TienChiaMoiNguoi = form.TienChiaMoiNguoi,
            TrangThai = "DANG_TUYEN",
            GhiChu = string.IsNullOrWhiteSpace(form.GhiChu) ? null : form.GhiChu.Trim(),
            NgayTao = now
        };
        db.PhongGhepTrans.Add(room);
        await db.SaveChangesAsync();

        db.ThanhVienPhongs.Add(new ThanhVienPhong
        {
            PhongGhepId = room.Id,
            NguoiDungId = userId,
            VaiTroPhong = "CHU_PHONG",
            TrangThaiThamGia = "DA_THAM_GIA",
            SoDoi = 1,
            NgayThamGia = now,
            NgayCapNhat = now
        });
        await db.SaveChangesAsync();

        await tx.CommitAsync();
        return room.Id;
    }

    public async Task<RoomDetailVM?> GetRoomDetailAsync(long roomId, long? viewerId, bool viewerIsAdmin = false)
    {
        var now = await ServerNowAsync();
        var room = await db.PhongGhepTrans.AsNoTracking()
            .Include(r => r.MonTheThao)
            .Include(r => r.NguoiTao)
            .Include(r => r.ChiTietDatSan).ThenInclude(c => c.DonDatSan).ThenInclude(d => d.CoSo)
            .Include(r => r.ChiTietDatSan).ThenInclude(c => c.San).ThenInclude(s => s.LoaiSan)
            .Include(r => r.ThanhVienPhongs).ThenInclude(m => m.NguoiDung)
            .Include(r => r.ThanhVienPhongs).ThenInclude(m => m.DongGopPhongs).ThenInclude(g => g.NguoiGhiNhan)
            .Include(r => r.KetQuaTranDau).ThenInclude(k => k!.NguoiXacNhanDoi1)
            .Include(r => r.KetQuaTranDau).ThenInclude(k => k!.NguoiXacNhanDoi2)
            .Include(r => r.KetQuaTranDau).ThenInclude(k => k!.LichSuElos).ThenInclude(e => e.HoSoTrinhDo).ThenInclude(h => h.NguoiDung)
            .SingleOrDefaultAsync(r => r.Id == roomId);

        if (room is null)
            return null;

        var memberUserIds = room.ThanhVienPhongs.Select(m => m.NguoiDungId).Distinct().ToList();
        if (viewerId is > 0 && !memberUserIds.Contains(viewerId.Value))
            memberUserIds.Add(viewerId.Value);

        var profilesByUser = await db.HoSoTrinhDos.AsNoTracking()
            .Where(p => p.MonTheThaoId == room.MonTheThaoId && memberUserIds.Contains(p.NguoiDungId))
            .ToDictionaryAsync(p => p.NguoiDungId);

        bool blocked = false;
        string? blockReason = null;
        if (viewerId is > 0)
        {
            var viewer = await db.NguoiDungs.AsNoTracking().SingleOrDefaultAsync(u => u.Id == viewerId.Value);
            if (viewer is not null)
                (blocked, blockReason) = EvaluateAccountRestriction(viewer, now);
        }

        var activeMembers = room.ThanhVienPhongs
            .Where(m => m.TrangThaiThamGia == "DA_THAM_GIA")
            .OrderByDescending(m => m.VaiTroPhong == "CHU_PHONG")
            .ThenBy(m => m.SoDoi ?? 99)
            .ThenBy(m => m.NgayThamGia)
            .Select(m =>
            {
                profilesByUser.TryGetValue(m.NguoiDungId, out var profile);
                var elo = profile?.DiemElo ?? 1000;
                return new RoomMemberRow
                {
                    Member = m,
                    Elo = elo,
                    RankLabel = profile?.HangTrinhDo ?? ComputeRank(elo)
                };
            })
            .ToList();

        var pastMembers = room.ThanhVienPhongs
            .Where(m => m.TrangThaiThamGia != "DA_THAM_GIA")
            .OrderByDescending(m => m.NgayCapNhat)
            .ToList();

        var viewerMember = viewerId is > 0
            ? room.ThanhVienPhongs.SingleOrDefault(m => m.NguoiDungId == viewerId.Value)
            : null;

        int? viewerElo = null;
        if (viewerId is > 0)
            viewerElo = profilesByUser.TryGetValue(viewerId.Value, out var vp) ? vp.DiemElo : 1000;

        return new RoomDetailVM
        {
            Room = room,
            ServerNow = now,
            ViewerId = viewerId,
            ViewerIsHost = viewerId is > 0 && room.NguoiTaoId == viewerId.Value,
            ViewerIsAdmin = viewerIsAdmin,
            ViewerMember = viewerMember,
            ViewerElo = viewerElo,
            IsMatchmakingBlocked = blocked,
            BlockReason = blockReason,
            ActiveMembers = activeMembers,
            PastMembers = pastMembers
        };
    }
}
