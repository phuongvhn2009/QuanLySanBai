using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Services;

public class MatchmakingService(
    QuanLySanBaiContext db,
    WalletService walletService,
    TimeProvider clock,
    INotificationService? notifications = null)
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

    public static string ContributionMethodLabel(string method) => method switch
    {
        "VI" => "Ví điện tử (Thu thật)",
        "TIEN_MAT" => "Tiền mặt (Ghi nhận ngoài)",
        "CHUYEN_KHOAN_NGOAI" => "Chuyển khoản ngoài (Ghi nhận)",
        _ => method
    };

    public static string ContributionTypeLabel(string type) => type switch
    {
        "THU" => "Đóng góp",
        "HOAN" => "Hoàn trả",
        _ => type
    };

    public static string ContributionStatusLabel(string status, string method) => status switch
    {
        "DANG_XU_LY" => "Chờ đối chiếu (chưa tính đã thu)",
        "THANH_CONG" => method == "VI" ? "Đã thu qua Ví" : "Đã đối chiếu (ngoài hệ thống)",
        "DA_HUY" => "Đã hủy / Không khớp",
        "THAT_BAI" => "Thất bại",
        _ => status
    };

    public static string ResultStatusLabel(string status) => status switch
    {
        "CHO_XAC_NHAN" => "Chờ 2 đội xác nhận",
        "DA_XAC_NHAN" => "Đã xác nhận & cập nhật Elo",
        "TRANH_CHAP" => "Đang tranh chấp",
        _ => status
    };

    public static string WinnerLabel(int? winningTeam) => winningTeam switch
    {
        1 => "Đội 1 thắng",
        2 => "Đội 2 thắng",
        0 => "Hòa",
        _ => "Chưa xác định"
    };

    // Standard Elo K=32 using average rating of Team 1 vs Team 2.
    public static (int Team1Delta, int Team2Delta) CalculateEloDelta(double team1AvgElo, double team2AvgElo, int winningTeam)
    {
        const double kFactor = 32.0;
        var expected1 = 1.0 / (1.0 + Math.Pow(10.0, (team2AvgElo - team1AvgElo) / 400.0));
        var actual1 = winningTeam switch
        {
            1 => 1.0,
            2 => 0.0,
            0 => 0.5,
            _ => throw new BusinessException("Kết quả đội thắng không hợp lệ (chỉ nhận 0 = Hòa, 1 = Đội 1, 2 = Đội 2).")
        };
        var delta1 = (int)Math.Round(kFactor * (actual1 - expected1), MidpointRounding.AwayFromZero);
        return (delta1, -delta1);
    }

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

        var serverNow = await ServerNowAsync();
        var serverToday = DateOnly.FromDateTime(serverNow);
        var hideExpiredOpen = !filter.OnlyMine && (string.IsNullOrWhiteSpace(filter.Status) || filter.Status is "DANG_TUYEN" or "DU_NGUOI");

        if (!string.IsNullOrWhiteSpace(filter.Status) &&
            filter.Status is "DANG_TUYEN" or "DU_NGUOI" or "DANG_DAU" or "HOAN_THANH" or "DA_HUY")
        {
            query = query.Where(r => r.TrangThai == filter.Status);
        }
        else if (!filter.OnlyMine)
        {
            query = query.Where(r => r.TrangThai == "DANG_TUYEN" || r.TrangThai == "DU_NGUOI" || r.TrangThai == "DANG_DAU");
        }

        if (hideExpiredOpen)
        {
            query = query.Where(r =>
                r.ChiTietDatSan.NgaySuDung >= serverToday &&
                (r.ChiTietDatSan.TrangThaiSlot == "DA_XAC_NHAN" || r.ChiTietDatSan.TrangThaiSlot == "DA_CHECK_IN"));
        }

        if (filter.OnlyMine && viewerId is > 0)
        {
            query = query.Where(r =>
                r.NguoiTaoId == viewerId.Value ||
                r.ThanhVienPhongs.Any(m => m.NguoiDungId == viewerId.Value && m.TrangThaiThamGia == "DA_THAM_GIA"));
        }

        var rows = (await query
            .OrderByDescending(r => r.Id)
            .Take(200)
            .ToListAsync())
            .Where(r => !hideExpiredOpen || VietnamTime.End(r.ChiTietDatSan.NgaySuDung, r.ChiTietDatSan.GioKetThuc) > serverNow)
            .Take(100)
            .ToList();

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

    public static int GetRecommendedMaxPlayers(string sportCode, string roomType, int courtCapacity)
    {
        var maxCap = Math.Max(2, courtCapacity);
        var code = (sportCode ?? "").Trim().ToUpperInvariant();
        if (roomType == "TIM_DOI")
        {
            var target = code switch
            {
                "CAU_LONG" or "TENNIS" or "PICKLEBALL" => Math.Min(4, maxCap),
                _ => maxCap
            };
            return target >= 2 && target % 2 != 0 ? Math.Max(2, target - 1) : Math.Max(2, target);
        }

        return code switch
        {
            "CAU_LONG" or "TENNIS" or "PICKLEBALL" => 2,
            "BONG_RO" => Math.Min(6, maxCap),
            "BONG_DA" => Math.Clamp(maxCap / 2, 2, maxCap),
            _ => Math.Clamp((maxCap + 1) / 2, 2, maxCap)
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
                CourtTypeName = c.San.LoaiSan.TenLoai,
                SportId = c.San.LoaiSan.MonTheThaoId,
                SportCode = c.San.LoaiSan.MonTheThao.MaMon,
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
            form.SoLuongToiDa = GetRecommendedMaxPlayers(selected.SportCode, form.TheLoai, selected.CourtCapacity);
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

        var maxPlayersForCourt = Math.Max(2, slot.San.LoaiSan.SucChuaNguoi);
        if (form.SoLuongToiDa < 2 || form.SoLuongToiDa > maxPlayersForCourt)
            throw new BusinessException($"Loại sân \"{slot.San.LoaiSan.TenLoai}\" chỉ hỗ trợ từ 2 đến {maxPlayersForCourt} người.");

        if (form.TheLoai == "TIM_DOI" && form.SoLuongToiDa % 2 != 0)
            throw new BusinessException("Thể loại Tìm đội giao hữu cần số người tối đa là số chẵn để chia đều 2 đội.");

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
            .Include(r => r.ThanhVienPhongs).ThenInclude(m => m.DongGopPhongs).ThenInclude(g => g.NguoiDoiChieu)
            .Include(r => r.ThanhVienPhongs).ThenInclude(m => m.DongGopPhongs).ThenInclude(g => g.GiaoDichVi)
            .Include(r => r.ThanhVienPhongs).ThenInclude(m => m.DongGopPhongs).ThenInclude(g => g.GiaoDichViNhan)
            .Include(r => r.KetQuaTranDau).ThenInclude(k => k!.NguoiXacNhanDoi1)
            .Include(r => r.KetQuaTranDau).ThenInclude(k => k!.NguoiXacNhanDoi2)
            .Include(r => r.KetQuaTranDau).ThenInclude(k => k!.NguoiTranhChap)
            .Include(r => r.KetQuaTranDau).ThenInclude(k => k!.NguoiXuLyTranhChap)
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

        static decimal ComputeWalletNet(IEnumerable<DongGopPhong> list) =>
            list.Where(g => g.PhuongThuc == "VI" && g.TrangThai == "THANH_CONG" && g.GiaoDichViId.HasValue)
                .Sum(g => g.LoaiGiaoDich == "THU" ? g.SoTien : -g.SoTien);

        static decimal ComputeExternalReconciled(IEnumerable<DongGopPhong> list) =>
            list.Where(g => g.PhuongThuc != "VI" && g.TrangThai == "THANH_CONG")
                .Sum(g => g.LoaiGiaoDich == "THU" ? g.SoTien : -g.SoTien);

        static decimal ComputePending(IEnumerable<DongGopPhong> list) =>
            list.Where(g => g.TrangThai == "DANG_XU_LY" && g.LoaiGiaoDich == "THU")
                .Sum(g => g.SoTien);

        RoomMemberRow ToMemberRow(ThanhVienPhong m)
        {
            profilesByUser.TryGetValue(m.NguoiDungId, out var profile);
            var elo = profile?.DiemElo ?? 1000;
            return new RoomMemberRow
            {
                Member = m,
                Elo = elo,
                RankLabel = profile?.HangTrinhDo ?? ComputeRank(elo),
                WalletNetContributed = Math.Max(0m, ComputeWalletNet(m.DongGopPhongs)),
                ExternalReconciled = Math.Max(0m, ComputeExternalReconciled(m.DongGopPhongs)),
                PendingAmount = ComputePending(m.DongGopPhongs)
            };
        }

        var activeMembers = room.ThanhVienPhongs
            .Where(m => m.TrangThaiThamGia == "DA_THAM_GIA")
            .OrderByDescending(m => m.VaiTroPhong == "CHU_PHONG")
            .ThenBy(m => m.SoDoi ?? 99)
            .ThenBy(m => m.NgayThamGia)
            .Select(ToMemberRow)
            .ToList();

        var refundableWalletMembers = room.ThanhVienPhongs
            .Where(m => m.VaiTroPhong != "CHU_PHONG")
            .Select(ToMemberRow)
            .Where(r => r.WalletNetContributed > 0m)
            .OrderBy(r => r.Member.NguoiDung.HoVaTen)
            .ToList();

        var allContributions = room.ThanhVienPhongs
            .SelectMany(m => m.DongGopPhongs)
            .OrderByDescending(g => g.Id)
            .ToList();

        decimal? viewerWalletBalance = null;
        if (viewerId is > 0)
        {
            var wallet = await db.ViNguoiDungs.AsNoTracking().SingleOrDefaultAsync(w => w.NguoiDungId == viewerId.Value);
            viewerWalletBalance = wallet?.SoDuKhaDung ?? 0m;
        }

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

        var viewerIsHost = viewerId is > 0 && room.NguoiTaoId == viewerId.Value;
        var slotStart = VietnamTime.Start(room.ChiTietDatSan.NgaySuDung, room.ChiTietDatSan.GioBatDau);
        var slotEnd = VietnamTime.End(room.ChiTietDatSan.NgaySuDung, room.ChiTietDatSan.GioKetThuc);
        var team1Count = activeMembers.Count(m => m.Member.SoDoi == 1);
        var team2Count = activeMembers.Count(m => m.Member.SoDoi == 2);

        bool canJoin = false;
        string? joinDisabledReason = null;
        if (viewerId is > 0 && !viewerIsHost && viewerMember?.TrangThaiThamGia != "DA_THAM_GIA")
        {
            if (blocked) joinDisabledReason = blockReason;
            else if (viewerMember?.TrangThaiThamGia == "BI_TU_CHOI") joinDisabledReason = "Bạn đã bị chủ phòng từ chối hoặc mời khỏi phòng này.";
            else if (room.TrangThai != "DANG_TUYEN") joinDisabledReason = $"Phòng hiện ở trạng thái {RoomStatusLabel(room.TrangThai)}.";
            else if (activeMembers.Count >= room.SoLuongToiDa) joinDisabledReason = "Phòng đã đủ người.";
            else if (slotEnd <= now) joinDisabledReason = "Buổi đặt sân đã kết thúc.";
            else if (viewerElo < room.DiemEloToiThieu || viewerElo > room.DiemEloToiDa)
                joinDisabledReason = $"Elo của bạn ({viewerElo}) nằm ngoài khoảng yêu cầu ({room.DiemEloToiThieu}–{room.DiemEloToiDa}).";
            else canJoin = true;
        }

        var canLeave = viewerId is > 0
            && !viewerIsHost
            && viewerMember?.TrangThaiThamGia == "DA_THAM_GIA"
            && room.TrangThai is ("DANG_TUYEN" or "DU_NGUOI")
            && slotStart > now;

        var canHostManage = viewerIsHost && room.TrangThai is ("DANG_TUYEN" or "DU_NGUOI");
        var canStartMatch = canHostManage
            && team1Count >= 1
            && team2Count >= 1
            && room.ChiTietDatSan.TrangThaiSlot is ("DA_XAC_NHAN" or "DA_CHECK_IN");
        var canCancelRoom = viewerIsHost && room.TrangThai is ("DANG_TUYEN" or "DU_NGUOI");

        var canPayByWallet = viewerId is > 0
            && !viewerIsHost
            && viewerMember?.TrangThaiThamGia == "DA_THAM_GIA"
            && room.TrangThai != "DA_HUY";

        var canRecordManual = viewerId is > 0
            && room.TrangThai != "DA_HUY"
            && (viewerIsHost || viewerMember?.TrangThaiThamGia == "DA_THAM_GIA");

        var viewerTeam = viewerMember?.TrangThaiThamGia == "DA_THAM_GIA" ? viewerMember.SoDoi : null;
        var hasBothTeams = team1Count >= 1 && team2Count >= 1;
        var result = room.KetQuaTranDau;

        var canSubmitResult = viewerTeam is (1 or 2)
            && hasBothTeams
            && room.TrangThai == "DANG_DAU"
            && (result is null || (result.TrangThaiXacNhan == "CHO_XAC_NHAN"
                && ((viewerTeam == 1 && result.NguoiXacNhanDoi2Id is null)
                    || (viewerTeam == 2 && result.NguoiXacNhanDoi1Id is null))));

        var canConfirmResult = viewerTeam is (1 or 2)
            && hasBothTeams
            && room.TrangThai == "DANG_DAU"
            && result is not null
            && result.TrangThaiXacNhan == "CHO_XAC_NHAN"
            && ((viewerTeam == 1 && result.NguoiXacNhanDoi1Id is null)
                || (viewerTeam == 2 && result.NguoiXacNhanDoi2Id is null));

        var canDisputeResult = viewerTeam is (1 or 2)
            && room.TrangThai == "DANG_DAU"
            && result is not null
            && result.TrangThaiXacNhan == "CHO_XAC_NHAN";

        int? delta1Win = null, delta2Win = null, deltaDraw = null;
        if (hasBothTeams)
        {
            var avg1 = activeMembers.Where(m => m.Member.SoDoi == 1).Average(m => (double)m.Elo);
            var avg2 = activeMembers.Where(m => m.Member.SoDoi == 2).Average(m => (double)m.Elo);
            delta1Win = CalculateEloDelta(avg1, avg2, 1).Team1Delta;
            delta2Win = CalculateEloDelta(avg1, avg2, 2).Team2Delta;
            deltaDraw = CalculateEloDelta(avg1, avg2, 0).Team1Delta;
        }

        return new RoomDetailVM
        {
            Room = room,
            ServerNow = now,
            ViewerId = viewerId,
            ViewerIsHost = viewerIsHost,
            ViewerIsAdmin = viewerIsAdmin,
            ViewerMember = viewerMember,
            ViewerElo = viewerElo,
            IsMatchmakingBlocked = blocked,
            BlockReason = blockReason,
            ActiveMembers = activeMembers,
            PastMembers = pastMembers,
            CanJoin = canJoin,
            JoinDisabledReason = joinDisabledReason,
            CanLeave = canLeave,
            CanHostManage = canHostManage,
            CanStartMatch = canStartMatch,
            CanCancelRoom = canCancelRoom,
            Contributions = allContributions,
            TotalWalletNetCollected = Math.Max(0m, ComputeWalletNet(allContributions)),
            TotalExternalReconciled = Math.Max(0m, ComputeExternalReconciled(allContributions)),
            TotalPendingRecords = ComputePending(allContributions),
            ViewerWalletBalance = viewerWalletBalance,
            CanPayByWallet = canPayByWallet,
            CanRecordManualContribution = canRecordManual,
            RefundableWalletMembers = refundableWalletMembers,
            CanSubmitResult = canSubmitResult,
            CanConfirmResult = canConfirmResult,
            CanDisputeResult = canDisputeResult,
            EloDeltaIfTeam1Wins = delta1Win,
            EloDeltaIfTeam2Wins = delta2Win,
            EloDeltaIfDraw = deltaDraw
        };
    }

    private async Task<PhongGhepTran> LockRoomInTxAsync(long roomId)
    {
        var lockName = $"QLSB:PHONG:{roomId}";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={lockName},@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=10000; IF @r<0 THROW 51311,N'Phòng đang có người thao tác, hãy thử lại.',1;");

        return await db.PhongGhepTrans
            .FromSqlInterpolated($"SELECT * FROM dbo.Phong_Ghep_Tran WITH (UPDLOCK, HOLDLOCK) WHERE id = {roomId}")
            .SingleOrDefaultAsync()
            ?? throw new BusinessException("Không tìm thấy phòng ghép trận.");
    }

    public async Task JoinRoomAsync(long userId, long roomId)
    {
        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var room = await LockRoomInTxAsync(roomId);
        var now = await ServerNowAsync();

        await EnsureCanMatchmakeAsync(userId, now);

        var slot = await db.ChiTietDatSans.AsNoTracking().SingleAsync(c => c.Id == room.ChiTietDatSanId);
        if (slot.TrangThaiSlot is not ("DA_XAC_NHAN" or "DA_CHECK_IN"))
            throw new BusinessException("Buổi đặt sân của phòng không còn hợp lệ.");
        if (VietnamTime.End(slot.NgaySuDung, slot.GioKetThuc) <= now)
            throw new BusinessException("Buổi đặt sân đã kết thúc.");

        if (room.TrangThai != "DANG_TUYEN")
            throw new BusinessException(room.TrangThai == "DU_NGUOI" ? "Phòng đã đủ người." : "Phòng hiện không mở tuyển thành viên.");

        var existing = await db.ThanhVienPhongs.SingleOrDefaultAsync(m => m.PhongGhepId == roomId && m.NguoiDungId == userId);
        if (existing is not null)
        {
            if (existing.TrangThaiThamGia is "DA_THAM_GIA" or "CHO_DUYET")
                throw new BusinessException("Bạn đã tham gia phòng này rồi.");
            if (existing.TrangThaiThamGia == "BI_TU_CHOI")
                throw new BusinessException("Bạn đã bị từ chối hoặc mời khỏi phòng này.");
        }

        var profile = await GetOrCreateProfileInternalAsync(userId, room.MonTheThaoId, now);
        if (profile.DiemElo < room.DiemEloToiThieu || profile.DiemElo > room.DiemEloToiDa)
            throw new BusinessException($"Điểm Elo của bạn ({profile.DiemElo}) không nằm trong khoảng yêu cầu ({room.DiemEloToiThieu}–{room.DiemEloToiDa}).");

        var activeCount = await db.ThanhVienPhongs.CountAsync(m => m.PhongGhepId == roomId && m.TrangThaiThamGia == "DA_THAM_GIA");
        if (activeCount >= room.SoLuongToiDa)
        {
            room.TrangThai = "DU_NGUOI";
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            throw new BusinessException("Phòng vừa đủ người, không thể tham gia thêm.");
        }

        if (existing is null)
        {
            db.ThanhVienPhongs.Add(new ThanhVienPhong
            {
                PhongGhepId = roomId,
                NguoiDungId = userId,
                VaiTroPhong = "THANH_VIEN",
                TrangThaiThamGia = "DA_THAM_GIA",
                SoDoi = null,
                NgayThamGia = now,
                NgayCapNhat = now
            });
        }
        else
        {
            existing.TrangThaiThamGia = "DA_THAM_GIA";
            existing.SoDoi = null;
            existing.NgayCapNhat = now;
        }

        if (activeCount + 1 >= room.SoLuongToiDa)
            room.TrangThai = "DU_NGUOI";

        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task LeaveRoomAsync(long userId, long roomId)
    {
        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var room = await LockRoomInTxAsync(roomId);
        var now = await ServerNowAsync();

        if (room.NguoiTaoId == userId)
            throw new BusinessException("Chủ phòng không thể tự rời phòng. Vui lòng dùng chức năng Hủy phòng khi chưa bắt đầu.");

        if (room.TrangThai is not ("DANG_TUYEN" or "DU_NGUOI"))
            throw new BusinessException("Chỉ được rời phòng khi trận chưa bắt đầu.");

        var slot = await db.ChiTietDatSans.AsNoTracking().SingleAsync(c => c.Id == room.ChiTietDatSanId);
        if (VietnamTime.Start(slot.NgaySuDung, slot.GioBatDau) <= now)
            throw new BusinessException("Đã đến giờ bắt đầu buổi chơi, không thể tự rời phòng.");

        var member = await db.ThanhVienPhongs.SingleOrDefaultAsync(m => m.PhongGhepId == roomId && m.NguoiDungId == userId);
        if (member is null || member.TrangThaiThamGia != "DA_THAM_GIA")
            throw new BusinessException("Bạn hiện không phải thành viên đang tham gia phòng này.");

        member.TrangThaiThamGia = "DA_ROI";
        member.SoDoi = null;
        member.NgayCapNhat = now;

        if (room.TrangThai == "DU_NGUOI")
            room.TrangThai = "DANG_TUYEN";

        await RefundMemberWalletInLockedTxAsync(
            room,
            member,
            userId,
            now,
            $"LEAVE:{room.Id}:{member.Id}",
            $"Hoàn đóng góp Ví khi rời phòng {room.MaPhong}");

        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task CancelRoomAsync(long hostId, CancelRoomForm form)
    {
        var reason = form.Reason?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
            throw new BusinessException("Vui lòng nhập lý do hủy phòng hợp lệ (tối đa 500 ký tự).");

        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var room = await LockRoomInTxAsync(form.RoomId);

        if (room.NguoiTaoId != hostId)
            throw new FacilityAccessException();

        if (room.TrangThai is not ("DANG_TUYEN" or "DU_NGUOI"))
            throw new BusinessException("Chỉ được hủy phòng khi trận chưa bắt đầu.");

        var unrefundedWallet = await db.DongGopPhongs
            .Where(g => g.ThanhVienPhong.PhongGhepId == form.RoomId
                && g.PhuongThuc == "VI"
                && g.TrangThai == "THANH_CONG"
                && g.GiaoDichViId != null)
            .GroupBy(g => g.ThanhVienPhongId)
            .Select(grp => grp.Sum(g => g.LoaiGiaoDich == "THU" ? g.SoTien : -g.SoTien))
            .AnyAsync(net => net > 0m);
        if (unrefundedWallet)
            throw new BusinessException("Phòng còn khoản đóng góp qua Ví chưa hoàn trả cho thành viên. Vui lòng hoàn tiền ví trước khi hủy phòng.");

        room.TrangThai = "DA_HUY";
        room.GhiChu = string.IsNullOrWhiteSpace(room.GhiChu)
            ? $"[Hủy phòng] {reason}"
            : $"{room.GhiChu}\n[Hủy phòng] {reason}";

        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task AssignTeamAsync(long hostId, AssignTeamForm form)
    {
        if (form.TeamNo is not (null or 1 or 2))
            throw new BusinessException("Số đội chỉ có thể là Đội 1, Đội 2 hoặc Chưa chia.");

        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var room = await LockRoomInTxAsync(form.RoomId);
        var now = await ServerNowAsync();

        if (room.NguoiTaoId != hostId)
            throw new FacilityAccessException();

        if (room.TrangThai is not ("DANG_TUYEN" or "DU_NGUOI"))
            throw new BusinessException("Chỉ được chia đội khi trận chưa bắt đầu.");

        var member = await db.ThanhVienPhongs.SingleOrDefaultAsync(m =>
            m.Id == form.MemberId && m.PhongGhepId == form.RoomId && m.TrangThaiThamGia == "DA_THAM_GIA")
            ?? throw new BusinessException("Không tìm thấy thành viên đang tham gia trong phòng.");

        member.SoDoi = form.TeamNo;
        member.NgayCapNhat = now;

        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task AutoBalanceTeamsAsync(long hostId, long roomId)
    {
        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var room = await LockRoomInTxAsync(roomId);
        var now = await ServerNowAsync();

        if (room.NguoiTaoId != hostId)
            throw new FacilityAccessException();

        if (room.TrangThai is not ("DANG_TUYEN" or "DU_NGUOI"))
            throw new BusinessException("Chỉ được chia đội khi trận chưa bắt đầu.");

        var members = await db.ThanhVienPhongs
            .Where(m => m.PhongGhepId == roomId && m.TrangThaiThamGia == "DA_THAM_GIA")
            .ToListAsync();

        if (members.Count < 2)
            throw new BusinessException("Cần ít nhất 2 thành viên để chia đội.");

        var userIds = members.Select(m => m.NguoiDungId).ToList();
        var elos = await db.HoSoTrinhDos.AsNoTracking()
            .Where(p => p.MonTheThaoId == room.MonTheThaoId && userIds.Contains(p.NguoiDungId))
            .ToDictionaryAsync(p => p.NguoiDungId, p => p.DiemElo);

        // Greedy balance by descending Elo while keeping team sizes balanced.
        var ordered = members
            .OrderByDescending(m => elos.GetValueOrDefault(m.NguoiDungId, 1000))
            .ThenBy(m => m.Id)
            .ToList();

        int sum1 = 0, sum2 = 0, cnt1 = 0, cnt2 = 0;
        var half = (ordered.Count + 1) / 2;
        foreach (var m in ordered)
        {
            var elo = elos.GetValueOrDefault(m.NguoiDungId, 1000);
            bool pickTeam1 = cnt1 < half && (cnt2 >= half || sum1 <= sum2);
            if (pickTeam1)
            {
                m.SoDoi = 1;
                sum1 += elo;
                cnt1++;
            }
            else
            {
                m.SoDoi = 2;
                sum2 += elo;
                cnt2++;
            }
            m.NgayCapNhat = now;
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task RemoveMemberAsync(long hostId, RemoveMemberForm form)
    {
        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var room = await LockRoomInTxAsync(form.RoomId);
        var now = await ServerNowAsync();

        if (room.NguoiTaoId != hostId)
            throw new FacilityAccessException();

        if (room.TrangThai is not ("DANG_TUYEN" or "DU_NGUOI"))
            throw new BusinessException("Chỉ được mời thành viên ra khỏi phòng khi trận chưa bắt đầu.");

        var member = await db.ThanhVienPhongs.SingleOrDefaultAsync(m =>
            m.Id == form.MemberId && m.PhongGhepId == form.RoomId && m.TrangThaiThamGia == "DA_THAM_GIA")
            ?? throw new BusinessException("Không tìm thấy thành viên đang tham gia.");

        if (member.VaiTroPhong == "CHU_PHONG" || member.NguoiDungId == hostId)
            throw new BusinessException("Không thể tự mời chủ phòng ra khỏi phòng.");

        member.TrangThaiThamGia = "BI_TU_CHOI";
        member.SoDoi = null;
        member.NgayCapNhat = now;

        if (room.TrangThai == "DU_NGUOI")
            room.TrangThai = "DANG_TUYEN";

        await RefundMemberWalletInLockedTxAsync(
            room,
            member,
            hostId,
            now,
            $"KICK:{room.Id}:{member.Id}",
            $"Hoàn đóng góp Ví khi được mời khỏi phòng {room.MaPhong}");

        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task StartMatchAsync(long hostId, long roomId)
    {
        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var room = await LockRoomInTxAsync(roomId);

        if (room.NguoiTaoId != hostId)
            throw new FacilityAccessException();

        if (room.TrangThai is not ("DANG_TUYEN" or "DU_NGUOI"))
            throw new BusinessException("Phòng không ở trạng thái có thể bắt đầu trận.");

        var slot = await db.ChiTietDatSans.AsNoTracking().SingleAsync(c => c.Id == room.ChiTietDatSanId);
        if (slot.TrangThaiSlot is not ("DA_XAC_NHAN" or "DA_CHECK_IN"))
            throw new BusinessException("Buổi đặt sân chưa được xác nhận hoặc đã bị hủy.");

        var members = await db.ThanhVienPhongs.AsNoTracking()
            .Where(m => m.PhongGhepId == roomId && m.TrangThaiThamGia == "DA_THAM_GIA")
            .ToListAsync();

        if (!members.Any(m => m.SoDoi == 1) || !members.Any(m => m.SoDoi == 2))
            throw new BusinessException("Cần chia ít nhất 1 thành viên vào Đội 1 và 1 thành viên vào Đội 2 trước khi bắt đầu trận.");

        room.TrangThai = "DANG_DAU";
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task<long> RecordManualContributionAsync(long actorId, ManualContributionForm form)
    {
        if (form.Amount <= 0 || form.Amount > 100000000m || decimal.Round(form.Amount, 2) != form.Amount)
            throw new BusinessException("Số tiền đóng góp phải lớn hơn 0 và tối đa 2 chữ số thập phân.");
        if (form.TransactionType is not ("THU" or "HOAN"))
            throw new BusinessException("Loại giao dịch đóng góp không hợp lệ.");
        if (form.Method is not ("TIEN_MAT" or "CHUYEN_KHOAN_NGOAI"))
            throw new BusinessException("Ghi nhận thủ công chỉ áp dụng cho Tiền mặt hoặc Chuyển khoản ngoài.");
        if (form.ReferenceCode?.Length > 100 || form.Note?.Length > 500)
            throw new BusinessException("Mã tham chiếu hoặc ghi chú vượt quá độ dài cho phép.");

        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var room = await LockRoomInTxAsync(form.RoomId);
        var now = await ServerNowAsync();

        if (!await db.NguoiDungs.AsNoTracking().AnyAsync(u => u.Id == actorId && u.TrangThai))
            throw new FacilityAccessException();

        if (room.TrangThai == "DA_HUY")
            throw new BusinessException("Phòng đã hủy, không thể ghi nhận đóng góp mới.");

        var targetMember = await db.ThanhVienPhongs.SingleOrDefaultAsync(m =>
            m.Id == form.MemberId && m.PhongGhepId == form.RoomId)
            ?? throw new BusinessException("Không tìm thấy thành viên trong phòng.");

        var isHost = room.NguoiTaoId == actorId;
        if (!isHost)
        {
            if (targetMember.NguoiDungId != actorId || targetMember.TrangThaiThamGia != "DA_THAM_GIA")
                throw new FacilityAccessException();
            if (form.TransactionType != "THU")
                throw new BusinessException("Thành viên chỉ được khai báo khoản đóng góp (THU); chủ phòng mới ghi nhận khoản hoàn.");
        }

        // Always start as DANG_XU_LY so a manual record is never treated as confirmed money until reconciled.
        var record = new DongGopPhong
        {
            ThanhVienPhongId = targetMember.Id,
            NguoiGhiNhanId = actorId,
            SoTien = form.Amount,
            LoaiGiaoDich = form.TransactionType,
            PhuongThuc = form.Method,
            TrangThai = "DANG_XU_LY",
            MaThamChieu = string.IsNullOrWhiteSpace(form.ReferenceCode) ? null : form.ReferenceCode.Trim(),
            NgayGiaoDich = now,
            GhiChu = string.IsNullOrWhiteSpace(form.Note) ? null : form.Note.Trim()
        };
        db.DongGopPhongs.Add(record);
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return record.Id;
    }

    public async Task ReconcileContributionAsync(long hostId, ReconcileContributionForm form)
    {
        if (form.Decision is not ("THANH_CONG" or "DA_HUY"))
            throw new BusinessException("Quyết định đối chiếu không hợp lệ.");

        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var room = await LockRoomInTxAsync(form.RoomId);
        var now = await ServerNowAsync();

        if (room.NguoiTaoId != hostId)
            throw new FacilityAccessException();

        var record = await db.DongGopPhongs
            .Include(g => g.ThanhVienPhong)
            .SingleOrDefaultAsync(g => g.Id == form.ContributionId && g.ThanhVienPhong.PhongGhepId == form.RoomId)
            ?? throw new BusinessException("Không tìm thấy bản ghi đóng góp cần đối chiếu.");

        if (record.PhuongThuc == "VI")
            throw new BusinessException("Giao dịch qua Ví đã được ghi sổ tự động, không đối chiếu thủ công.");
        if (record.TrangThai != "DANG_XU_LY")
            throw new BusinessException("Bản ghi đóng góp này đã được đối chiếu trước đó.");

        record.TrangThai = form.Decision;
        record.NguoiDoiChieuId = hostId;
        record.NgayDoiChieu = now;
        if (!string.IsNullOrWhiteSpace(form.Note))
        {
            var note = form.Note.Trim();
            record.GhiChu = string.IsNullOrWhiteSpace(record.GhiChu) ? $"[Đối chiếu] {note}" : $"{record.GhiChu}\n[Đối chiếu] {note}";
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task<long> PayContributionByWalletAsync(long memberUserId, WalletContributionForm form)
    {
        if (form.Amount < 1000m || form.Amount > 100000000m || decimal.Round(form.Amount, 2) != form.Amount)
            throw new BusinessException("Số tiền đóng góp qua Ví phải từ 1.000 đến 100.000.000 đ.");
        if (string.IsNullOrWhiteSpace(form.Key) || form.Key.Length > 80)
            throw new BusinessException("Khóa chống lặp giao dịch không hợp lệ.");

        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var room = await LockRoomInTxAsync(form.RoomId);
        var now = await ServerNowAsync();

        if (!await db.NguoiDungs.AsNoTracking().AnyAsync(u => u.Id == memberUserId && u.TrangThai))
            throw new FacilityAccessException();

        if (room.TrangThai == "DA_HUY")
            throw new BusinessException("Phòng đã hủy, không thể đóng góp qua Ví.");
        if (room.NguoiTaoId == memberUserId)
            throw new BusinessException("Chủ phòng không tự chuyển tiền đóng góp vào ví của chính mình.");

        var member = await db.ThanhVienPhongs.SingleOrDefaultAsync(m =>
            m.PhongGhepId == form.RoomId && m.NguoiDungId == memberUserId && m.TrangThaiThamGia == "DA_THAM_GIA")
            ?? throw new BusinessException("Chỉ thành viên đang tham gia phòng mới có thể đóng góp qua Ví.");

        var outKey = $"DGP:OUT:{form.Key}";
        var inKey = $"DGP:IN:{form.Key}";
        var priorLedger = await db.GiaoDichVis.AsNoTracking().SingleOrDefaultAsync(t => t.KhoaChongLap == outKey);
        if (priorLedger is not null)
        {
            var priorContribution = await db.DongGopPhongs.AsNoTracking().SingleOrDefaultAsync(g => g.GiaoDichViId == priorLedger.Id);
            if (priorContribution is null || priorContribution.ThanhVienPhongId != member.Id || priorContribution.SoTien != form.Amount)
                throw new BusinessException("Khóa giao dịch đã được sử dụng cho yêu cầu khác.");
            await tx.CommitAsync();
            return priorContribution.Id;
        }

        // Lock both wallets in ascending userId order to avoid deadlocks.
        var firstUid = Math.Min(memberUserId, room.NguoiTaoId);
        var secondUid = Math.Max(memberUserId, room.NguoiTaoId);
        var firstWallet = await walletService.LockOrCreateWalletAsync(firstUid, now);
        var secondWallet = await walletService.LockOrCreateWalletAsync(secondUid, now);

        var memberWallet = memberUserId == firstUid ? firstWallet : secondWallet;
        var hostWallet = room.NguoiTaoId == firstUid ? firstWallet : secondWallet;

        if (memberWallet.TrangThai != "HOAT_DONG")
            throw new BusinessException("Ví của bạn hiện đang bị khóa.");
        if (hostWallet.TrangThai != "HOAT_DONG")
            throw new BusinessException("Ví của chủ phòng hiện đang bị khóa, chưa thể nhận tiền qua Ví.");
        if (memberWallet.SoDuKhaDung < form.Amount)
            throw new InsufficientWalletBalanceException(memberWallet.SoDuKhaDung, form.Amount);

        var outEntry = WalletService.CreateLedgerEntry(
            memberWallet,
            "CHI_TRA",
            form.Amount,
            outKey,
            $"Đóng góp chi phí phòng {room.MaPhong}",
            now);
        var inEntry = WalletService.CreateLedgerEntry(
            hostWallet,
            "NAP",
            form.Amount,
            inKey,
            $"Nhận đóng góp phòng {room.MaPhong} từ thành viên #{memberUserId}",
            now);

        db.GiaoDichVis.AddRange(outEntry, inEntry);
        await db.SaveChangesAsync();

        var contribution = new DongGopPhong
        {
            ThanhVienPhongId = member.Id,
            NguoiGhiNhanId = memberUserId,
            NguoiDoiChieuId = memberUserId,
            NgayDoiChieu = now,
            SoTien = form.Amount,
            LoaiGiaoDich = "THU",
            PhuongThuc = "VI",
            TrangThai = "THANH_CONG",
            MaThamChieu = form.Key,
            NgayGiaoDich = now,
            GhiChu = string.IsNullOrWhiteSpace(form.Note) ? "Thu thật qua Ví điện tử" : form.Note.Trim(),
            GiaoDichViId = outEntry.Id,
            GiaoDichViNhanId = inEntry.Id
        };
        db.DongGopPhongs.Add(contribution);
        await db.SaveChangesAsync();

        await tx.CommitAsync();
        return contribution.Id;
    }

    public async Task<long> RefundWalletContributionAsync(long hostId, RefundWalletContributionForm form)
    {
        if (form.Amount < 1000m || form.Amount > 100000000m || decimal.Round(form.Amount, 2) != form.Amount)
            throw new BusinessException("Số tiền hoàn qua Ví phải từ 1.000 đến 100.000.000 đ.");
        if (string.IsNullOrWhiteSpace(form.Key) || form.Key.Length > 80)
            throw new BusinessException("Khóa chống lặp hoàn tiền không hợp lệ.");

        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var room = await LockRoomInTxAsync(form.RoomId);
        var now = await ServerNowAsync();

        if (room.NguoiTaoId != hostId)
            throw new FacilityAccessException();

        var member = await db.ThanhVienPhongs.SingleOrDefaultAsync(m =>
            m.Id == form.MemberId && m.PhongGhepId == form.RoomId && m.VaiTroPhong != "CHU_PHONG")
            ?? throw new BusinessException("Không tìm thấy thành viên cần hoàn tiền.");

        var outKey = $"DGPR:OUT:{form.Key}";
        var inKey = $"DGPR:IN:{form.Key}";
        var priorLedger = await db.GiaoDichVis.AsNoTracking().SingleOrDefaultAsync(t => t.KhoaChongLap == outKey);
        if (priorLedger is not null)
        {
            var priorRefund = await db.DongGopPhongs.AsNoTracking().SingleOrDefaultAsync(g => g.GiaoDichViId == priorLedger.Id);
            if (priorRefund is null || priorRefund.ThanhVienPhongId != member.Id || priorRefund.SoTien != form.Amount)
                throw new BusinessException("Khóa hoàn tiền đã được dùng cho yêu cầu khác.");
            await tx.CommitAsync();
            return priorRefund.Id;
        }

        var netWallet = await db.DongGopPhongs
            .Where(g => g.ThanhVienPhongId == member.Id
                && g.PhuongThuc == "VI"
                && g.TrangThai == "THANH_CONG"
                && g.GiaoDichViId != null)
            .SumAsync(g => (decimal?)(g.LoaiGiaoDich == "THU" ? g.SoTien : -g.SoTien)) ?? 0m;

        if (netWallet <= 0m || form.Amount > netWallet)
            throw new BusinessException($"Số tiền hoàn vượt quá số tiền Ví thực thu còn lại của thành viên ({Math.Max(0m, netWallet):N0} đ).");

        var firstUid = Math.Min(hostId, member.NguoiDungId);
        var secondUid = Math.Max(hostId, member.NguoiDungId);
        var firstWallet = await walletService.LockOrCreateWalletAsync(firstUid, now);
        var secondWallet = await walletService.LockOrCreateWalletAsync(secondUid, now);

        var hostWallet = hostId == firstUid ? firstWallet : secondWallet;
        var memberWallet = member.NguoiDungId == firstUid ? firstWallet : secondWallet;

        if (hostWallet.TrangThai != "HOAT_DONG" || memberWallet.TrangThai != "HOAT_DONG")
            throw new BusinessException("Ví chủ phòng hoặc thành viên đang bị khóa.");
        if (hostWallet.SoDuKhaDung < form.Amount)
            throw new InsufficientWalletBalanceException(hostWallet.SoDuKhaDung, form.Amount);

        var hostOut = WalletService.CreateLedgerEntry(
            hostWallet,
            "CHI_TRA",
            form.Amount,
            outKey,
            $"Hoàn đóng góp phòng {room.MaPhong} cho thành viên #{member.NguoiDungId}",
            now);
        var memberIn = WalletService.CreateLedgerEntry(
            memberWallet,
            "HOAN",
            form.Amount,
            inKey,
            $"Nhận hoàn đóng góp phòng {room.MaPhong}",
            now);

        db.GiaoDichVis.AddRange(hostOut, memberIn);
        await db.SaveChangesAsync();

        var refundRecord = new DongGopPhong
        {
            ThanhVienPhongId = member.Id,
            NguoiGhiNhanId = hostId,
            NguoiDoiChieuId = hostId,
            NgayDoiChieu = now,
            SoTien = form.Amount,
            LoaiGiaoDich = "HOAN",
            PhuongThuc = "VI",
            TrangThai = "THANH_CONG",
            MaThamChieu = form.Key,
            NgayGiaoDich = now,
            GhiChu = string.IsNullOrWhiteSpace(form.Note) ? "Hoàn đóng góp qua Ví" : form.Note.Trim(),
            GiaoDichViId = hostOut.Id,
            GiaoDichViNhanId = memberIn.Id
        };
        db.DongGopPhongs.Add(refundRecord);
        await db.SaveChangesAsync();

        await tx.CommitAsync();
        return refundRecord.Id;
    }

    internal async Task CancelOpenRoomsForSlotsInTxAsync(
        List<long> slotIds,
        long actorUserId,
        DateTime now,
        string keyPrefix,
        string reasonNote)
    {
        if (slotIds.Count == 0)
            return;

        var openRooms = await db.PhongGhepTrans
            .Where(r => slotIds.Contains(r.ChiTietDatSanId) && (r.TrangThai == "DANG_TUYEN" || r.TrangThai == "DU_NGUOI"))
            .ToListAsync();

        foreach (var room in openRooms)
        {
            await RefundAllMembersWalletInLockedTxAsync(
                room,
                actorUserId,
                now,
                $"{keyPrefix}:{room.Id}",
                reasonNote,
                strictBalance: false);
            room.TrangThai = "DA_HUY";
        }
    }

    internal async Task RefundAllMembersWalletInLockedTxAsync(
        PhongGhepTran room,
        long actorUserId,
        DateTime now,
        string keyPrefix,
        string reasonNote,
        bool strictBalance = true)
    {
        var members = await db.ThanhVienPhongs
            .Where(m => m.PhongGhepId == room.Id
                && m.VaiTroPhong != "CHU_PHONG"
                && m.TrangThaiThamGia == "DA_THAM_GIA")
            .OrderBy(m => m.Id)
            .ToListAsync();

        foreach (var member in members)
        {
            await RefundMemberWalletInLockedTxAsync(
                room,
                member,
                actorUserId,
                now,
                $"{keyPrefix}:{member.Id}",
                reasonNote,
                strictBalance);
        }
    }

    internal async Task RefundMemberWalletInLockedTxAsync(
        PhongGhepTran room,
        ThanhVienPhong member,
        long actorUserId,
        DateTime now,
        string idempotencyKey,
        string reasonNote,
        bool strictBalance = true)
    {
        if (member.VaiTroPhong == "CHU_PHONG" || member.NguoiDungId == room.NguoiTaoId)
            return;

        var outKey = $"MMREF:OUT:{idempotencyKey}";
        var inKey = $"MMREF:IN:{idempotencyKey}";
        if (await db.GiaoDichVis.AsNoTracking().AnyAsync(t => t.KhoaChongLap == outKey))
            return;

        var netWallet = await db.DongGopPhongs
            .Where(g => g.ThanhVienPhongId == member.Id
                && g.PhuongThuc == "VI"
                && g.TrangThai == "THANH_CONG"
                && g.GiaoDichViId != null)
            .SumAsync(g => (decimal?)(g.LoaiGiaoDich == "THU" ? g.SoTien : -g.SoTien)) ?? 0m;

        if (netWallet <= 0m)
            return;

        var firstUid = Math.Min(room.NguoiTaoId, member.NguoiDungId);
        var secondUid = Math.Max(room.NguoiTaoId, member.NguoiDungId);
        var firstWallet = await walletService.LockOrCreateWalletAsync(firstUid, now);
        var secondWallet = await walletService.LockOrCreateWalletAsync(secondUid, now);

        var hostWallet = room.NguoiTaoId == firstUid ? firstWallet : secondWallet;
        var memberWallet = member.NguoiDungId == firstUid ? firstWallet : secondWallet;

        if (hostWallet.TrangThai != "HOAT_DONG" || memberWallet.TrangThai != "HOAT_DONG")
        {
            if (strictBalance)
                throw new BusinessException("Ví chủ phòng hoặc thành viên đang bị khóa, không thể hoàn đóng góp.");
            return;
        }
        if (hostWallet.SoDuKhaDung < netWallet)
        {
            if (strictBalance)
                throw new InsufficientWalletBalanceException(hostWallet.SoDuKhaDung, netWallet);
            return;
        }

        var hostOut = WalletService.CreateLedgerEntry(
            hostWallet,
            "CHI_TRA",
            netWallet,
            outKey,
            $"{reasonNote} (Thành viên #{member.NguoiDungId})",
            now);
        var memberIn = WalletService.CreateLedgerEntry(
            memberWallet,
            "HOAN",
            netWallet,
            inKey,
            reasonNote,
            now);

        db.GiaoDichVis.AddRange(hostOut, memberIn);
        await db.SaveChangesAsync();

        db.DongGopPhongs.Add(new DongGopPhong
        {
            ThanhVienPhongId = member.Id,
            NguoiGhiNhanId = actorUserId,
            NguoiDoiChieuId = actorUserId,
            NgayDoiChieu = now,
            SoTien = netWallet,
            LoaiGiaoDich = "HOAN",
            PhuongThuc = "VI",
            TrangThai = "THANH_CONG",
            MaThamChieu = idempotencyKey.Length <= 100 ? idempotencyKey : idempotencyKey[..100],
            NgayGiaoDich = now,
            GhiChu = reasonNote,
            GiaoDichViId = hostOut.Id,
            GiaoDichViNhanId = memberIn.Id
        });
        await db.SaveChangesAsync();
    }

    public async Task SubmitResultAsync(long actorId, SubmitResultForm form)
    {
        var score = form.Score?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(score) || score.Length > 50)
            throw new BusinessException("Vui lòng nhập tỉ số trận đấu hợp lệ (tối đa 50 ký tự).");
        if (form.WinningTeam is not (0 or 1 or 2))
            throw new BusinessException("Kết quả đội thắng phải là Hòa (0), Đội 1 (1) hoặc Đội 2 (2).");

        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var room = await LockRoomInTxAsync(form.RoomId);
        var now = await ServerNowAsync();

        if (!await db.NguoiDungs.AsNoTracking().AnyAsync(u => u.Id == actorId && u.TrangThai))
            throw new FacilityAccessException();

        if (room.TrangThai != "DANG_DAU")
            throw new BusinessException("Chỉ được ghi nhận kết quả khi phòng đang ở trạng thái Đang đấu.");

        var activeMembers = await db.ThanhVienPhongs.AsNoTracking()
            .Where(m => m.PhongGhepId == form.RoomId && m.TrangThaiThamGia == "DA_THAM_GIA")
            .ToListAsync();

        var actorMember = activeMembers.SingleOrDefault(m => m.NguoiDungId == actorId);
        if (actorMember is null || actorMember.SoDoi is not (1 or 2))
            throw new BusinessException("Chỉ thành viên đang tham gia đã được chia vào Đội 1 hoặc Đội 2 mới có quyền ghi nhận kết quả.");

        if (!activeMembers.Any(m => m.SoDoi == 1) || !activeMembers.Any(m => m.SoDoi == 2))
            throw new BusinessException("Cần có đủ thành viên ở cả Đội 1 và Đội 2 để ghi nhận kết quả.");

        var existing = await db.KetQuaTranDaus.SingleOrDefaultAsync(k => k.PhongGhepId == form.RoomId);
        if (existing is null)
        {
            var result = new KetQuaTranDau
            {
                PhongGhepId = form.RoomId,
                TiSo = score,
                SoDoiThang = form.WinningTeam,
                TrangThaiXacNhan = "CHO_XAC_NHAN",
                NgayGhiNhan = now,
                NgayCapNhat = now
            };
            if (actorMember.SoDoi == 1)
            {
                result.NguoiXacNhanDoi1Id = actorId;
                result.NgayXacNhanDoi1 = now;
            }
            else
            {
                result.NguoiXacNhanDoi2Id = actorId;
                result.NgayXacNhanDoi2 = now;
            }
            db.KetQuaTranDaus.Add(result);
        }
        else
        {
            if (existing.TrangThaiXacNhan != "CHO_XAC_NHAN")
                throw new BusinessException("Kết quả trận đấu đã được xác nhận hoặc đang ở trạng thái tranh chấp.");

            bool otherTeamConfirmed = actorMember.SoDoi == 1
                ? existing.NguoiXacNhanDoi2Id.HasValue
                : existing.NguoiXacNhanDoi1Id.HasValue;
            if (otherTeamConfirmed)
                throw new BusinessException("Đội đối thủ đã ghi nhận kết quả. Hãy xác nhận hoặc mở tranh chấp nếu tỉ số không đúng.");

            existing.TiSo = score;
            existing.SoDoiThang = form.WinningTeam;
            existing.NgayCapNhat = now;
            if (actorMember.SoDoi == 1)
            {
                existing.NguoiXacNhanDoi1Id = actorId;
                existing.NgayXacNhanDoi1 = now;
            }
            else
            {
                existing.NguoiXacNhanDoi2Id = actorId;
                existing.NgayXacNhanDoi2 = now;
            }
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task ConfirmResultAsync(long actorId, long roomId)
    {
        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var room = await LockRoomInTxAsync(roomId);
        var now = await ServerNowAsync();

        if (!await db.NguoiDungs.AsNoTracking().AnyAsync(u => u.Id == actorId && u.TrangThai))
            throw new FacilityAccessException();

        if (room.TrangThai != "DANG_DAU")
            throw new BusinessException("Phòng không còn ở trạng thái Đang đấu để xác nhận kết quả.");

        var activeMembers = await db.ThanhVienPhongs.AsNoTracking()
            .Where(m => m.PhongGhepId == roomId && m.TrangThaiThamGia == "DA_THAM_GIA")
            .ToListAsync();

        var actorMember = activeMembers.SingleOrDefault(m => m.NguoiDungId == actorId);
        if (actorMember is null || actorMember.SoDoi is not (1 or 2))
            throw new BusinessException("Chỉ đại diện Đội 1 hoặc Đội 2 mới có quyền xác nhận kết quả.");

        var result = await db.KetQuaTranDaus.SingleOrDefaultAsync(k => k.PhongGhepId == roomId)
            ?? throw new BusinessException("Chưa có kết quả trận đấu để xác nhận.");

        if (result.TrangThaiXacNhan == "DA_XAC_NHAN")
            throw new BusinessException("Kết quả trận đấu này đã được xác nhận và cập nhật Elo trước đó.");
        if (result.TrangThaiXacNhan == "TRANH_CHAP")
            throw new BusinessException("Kết quả đang ở trạng thái tranh chấp, chờ Quản trị viên phân xử.");

        if (actorMember.SoDoi == 1)
        {
            if (result.NguoiXacNhanDoi1Id.HasValue)
                throw new BusinessException("Đội 1 đã xác nhận kết quả này rồi.");
            result.NguoiXacNhanDoi1Id = actorId;
            result.NgayXacNhanDoi1 = now;
        }
        else
        {
            if (result.NguoiXacNhanDoi2Id.HasValue)
                throw new BusinessException("Đội 2 đã xác nhận kết quả này rồi.");
            result.NguoiXacNhanDoi2Id = actorId;
            result.NgayXacNhanDoi2 = now;
        }

        result.NgayCapNhat = now;

        if (result.NguoiXacNhanDoi1Id.HasValue && result.NguoiXacNhanDoi2Id.HasValue)
        {
            result.TrangThaiXacNhan = "DA_XAC_NHAN";
            room.TrangThai = "HOAN_THANH";
            await db.SaveChangesAsync();
            await ApplyEloOnceInTxAsync(room, result, activeMembers, now);
        }
        else
        {
            await db.SaveChangesAsync();
        }

        await tx.CommitAsync();
    }

    public async Task DisputeResultAsync(long actorId, DisputeResultForm form)
    {
        var reason = form.Reason?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000)
            throw new BusinessException("Vui lòng nhập lý do tranh chấp hợp lệ (tối đa 1000 ký tự).");

        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var room = await LockRoomInTxAsync(form.RoomId);
        var now = await ServerNowAsync();

        if (!await db.NguoiDungs.AsNoTracking().AnyAsync(u => u.Id == actorId && u.TrangThai))
            throw new FacilityAccessException();

        var actorMember = await db.ThanhVienPhongs.AsNoTracking()
            .SingleOrDefaultAsync(m => m.PhongGhepId == form.RoomId && m.NguoiDungId == actorId && m.TrangThaiThamGia == "DA_THAM_GIA");
        if (actorMember is null || actorMember.SoDoi is not (1 or 2))
            throw new BusinessException("Chỉ thành viên thuộc Đội 1 hoặc Đội 2 mới có quyền mở tranh chấp kết quả.");

        var result = await db.KetQuaTranDaus.SingleOrDefaultAsync(k => k.PhongGhepId == form.RoomId)
            ?? throw new BusinessException("Chưa có kết quả trận đấu để tranh chấp.");

        if (result.TrangThaiXacNhan != "CHO_XAC_NHAN")
            throw new BusinessException("Chỉ được mở tranh chấp khi kết quả đang ở trạng thái Chờ xác nhận.");

        result.TrangThaiXacNhan = "TRANH_CHAP";
        result.NguoiTranhChapId = actorId;
        result.NgayTranhChap = now;
        result.LyDoTranhChap = reason;
        result.NgayCapNhat = now;

        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    public async Task<AdminDisputeListVM> GetDisputesForAdminAsync(long adminId)
    {
        if (!await db.NguoiDungs.AsNoTracking().AnyAsync(u => u.Id == adminId && u.TrangThai && u.NguoiDungVaiTros.Any(r => r.VaiTro.MaVaiTro == "ADMIN")))
            throw new FacilityAccessException();

        var disputes = await db.KetQuaTranDaus.AsNoTracking()
            .Include(k => k.PhongGhep).ThenInclude(p => p.MonTheThao)
            .Include(k => k.PhongGhep).ThenInclude(p => p.NguoiTao)
            .Include(k => k.PhongGhep).ThenInclude(p => p.ThanhVienPhongs).ThenInclude(m => m.NguoiDung)
            .Include(k => k.NguoiTranhChap)
            .Include(k => k.NguoiXuLyTranhChap)
            .Where(k => k.TrangThaiXacNhan == "TRANH_CHAP" || k.NguoiXuLyTranhChapId != null)
            .OrderByDescending(k => k.NgayCapNhat)
            .Take(100)
            .ToListAsync();

        return new AdminDisputeListVM
        {
            OpenDisputes = disputes.Where(k => k.TrangThaiXacNhan == "TRANH_CHAP" && k.NguoiXuLyTranhChapId == null).ToList(),
            ResolvedDisputes = disputes.Where(k => k.NguoiXuLyTranhChapId != null).ToList()
        };
    }

    public async Task ResolveDisputeAsync(long adminId, ResolveDisputeForm form)
    {
        if (!await db.NguoiDungs.AsNoTracking().AnyAsync(u => u.Id == adminId && u.TrangThai && u.NguoiDungVaiTros.Any(r => r.VaiTro.MaVaiTro == "ADMIN")))
            throw new FacilityAccessException();

        var adminNote = form.AdminNote?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(adminNote) || adminNote.Length > 1000)
            throw new BusinessException("Vui lòng nhập ghi chú phân xử của Quản trị viên.");
        if (form.Action is not ("CONFIRM" or "VOID"))
            throw new BusinessException("Hành động phân xử không hợp lệ.");

        if (db.ChangeTracker.HasChanges())
            throw new BusinessException("Có dữ liệu chưa lưu. Hãy tải lại trang.");
        db.ChangeTracker.Clear();

        await using var tx = await db.Database.BeginTransactionAsync();
        var room = await LockRoomInTxAsync(form.RoomId);
        var now = await ServerNowAsync();

        if (room.NguoiTaoId == adminId
            || await db.ThanhVienPhongs.AnyAsync(m => m.PhongGhepId == room.Id && m.NguoiDungId == adminId && m.TrangThaiThamGia == "DA_THAM_GIA"))
        {
            throw new BusinessException("Quản trị viên không thể tự phân xử tranh chấp của phòng mà mình tạo hoặc tham gia.");
        }

        var result = await db.KetQuaTranDaus.SingleOrDefaultAsync(k => k.PhongGhepId == form.RoomId)
            ?? throw new BusinessException("Không tìm thấy kết quả tranh chấp.");

        if (result.TrangThaiXacNhan != "TRANH_CHAP" || result.NguoiXuLyTranhChapId.HasValue)
            throw new BusinessException("Tranh chấp này đã được xử lý trước đó.");

        var activeMembers = await db.ThanhVienPhongs.AsNoTracking()
            .Where(m => m.PhongGhepId == form.RoomId && m.TrangThaiThamGia == "DA_THAM_GIA")
            .ToListAsync();
        var notifyUserIds = activeMembers.Select(m => m.NguoiDungId).Append(room.NguoiTaoId).Distinct().ToList();

        if (form.Action == "VOID")
        {
            result.NguoiXuLyTranhChapId = adminId;
            result.NgayXuLyTranhChap = now;
            result.GhiChuXuLy = adminNote;
            result.NgayCapNhat = now;
            room.TrangThai = "DA_HUY";
            await RefundAllMembersWalletInLockedTxAsync(
                room,
                adminId,
                now,
                $"VOID:{room.Id}",
                $"Hoàn đóng góp Ví do hủy kết quả trận {room.MaPhong}",
                strictBalance: false);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            if (notifications is not null)
            {
                foreach (var uid in notifyUserIds)
                {
                    await notifications.TaoThongBaoAsync(
                        uid,
                        $"Admin đã hủy kết quả trận {room.MaPhong}",
                        $"Tranh chấp phòng {room.TieuDe} đã được Admin phân xử hủy trận (không tính Elo). Ghi chú: {adminNote}",
                        NotificationTypes.HuyDon,
                        $"/Matchmaking/Details/{room.Id}",
                        $"NOTIF:DISPUTE_RESOLVED:{room.Id}:{uid}",
                        room.Id,
                        "PHONG_GHEP_TRAN");
                }
            }
            return;
        }

        var score = form.Score?.Trim() ?? result.TiSo;
        if (string.IsNullOrWhiteSpace(score) || score.Length > 50)
            throw new BusinessException("Tỉ số chốt không hợp lệ.");
        var winner = form.WinningTeam ?? result.SoDoiThang;
        if (winner is not (0 or 1 or 2))
            throw new BusinessException("Vui lòng chọn kết quả đội thắng (0 = Hòa, 1 = Đội 1, 2 = Đội 2).");

        var rep1 = result.NguoiXacNhanDoi1Id ?? activeMembers.FirstOrDefault(m => m.SoDoi == 1)?.NguoiDungId;
        var rep2 = result.NguoiXacNhanDoi2Id ?? activeMembers.FirstOrDefault(m => m.SoDoi == 2)?.NguoiDungId;
        if (!rep1.HasValue || !rep2.HasValue)
            throw new BusinessException("Không đủ đại diện Đội 1 và Đội 2 để chốt kết quả tính Elo.");

        result.TiSo = score;
        result.SoDoiThang = winner.Value;
        result.NguoiXacNhanDoi1Id = rep1.Value;
        result.NguoiXacNhanDoi2Id = rep2.Value;
        result.NgayXacNhanDoi1 ??= now;
        result.NgayXacNhanDoi2 ??= now;
        result.TrangThaiXacNhan = "DA_XAC_NHAN";
        result.NguoiXuLyTranhChapId = adminId;
        result.NgayXuLyTranhChap = now;
        result.GhiChuXuLy = adminNote;
        result.NgayCapNhat = now;
        room.TrangThai = "HOAN_THANH";

        await db.SaveChangesAsync();
        await ApplyEloOnceInTxAsync(room, result, activeMembers, now);
        await tx.CommitAsync();

        if (notifications is not null)
        {
            var winnerLabel = WinnerLabel(winner.Value);
            foreach (var uid in notifyUserIds)
            {
                await notifications.TaoThongBaoAsync(
                    uid,
                    $"Admin đã chốt kết quả trận {room.MaPhong}",
                    $"Tranh chấp phòng {room.TieuDe} đã được Admin chốt tỉ số {score} ({winnerLabel}) và cập nhật Elo. Ghi chú: {adminNote}",
                    NotificationTypes.HoanTat,
                    $"/Matchmaking/Details/{room.Id}",
                    $"NOTIF:DISPUTE_RESOLVED:{room.Id}:{uid}",
                    room.Id,
                    "PHONG_GHEP_TRAN");
            }
        }
    }

    private async Task ApplyEloOnceInTxAsync(PhongGhepTran room, KetQuaTranDau result, List<ThanhVienPhong> activeMembers, DateTime now)
    {
        if (await db.LichSuElos.AnyAsync(l => l.KetQuaTranDauId == result.Id))
            return;

        if (result.SoDoiThang is not (0 or 1 or 2))
            throw new BusinessException("Kết quả đội thắng không hợp lệ để tính Elo.");

        var team1 = activeMembers.Where(m => m.SoDoi == 1).ToList();
        var team2 = activeMembers.Where(m => m.SoDoi == 2).ToList();
        if (team1.Count == 0 || team2.Count == 0)
            throw new BusinessException("Cần có đủ thành viên Đội 1 và Đội 2 để cập nhật Elo.");

        var userIds = team1.Concat(team2).Select(m => m.NguoiDungId).Distinct().ToList();
        var profiles = new Dictionary<long, HoSoTrinhDo>();
        foreach (var uid in userIds)
            profiles[uid] = await GetOrCreateProfileInternalAsync(uid, room.MonTheThaoId, now);

        var avg1 = team1.Average(m => (double)profiles[m.NguoiDungId].DiemElo);
        var avg2 = team2.Average(m => (double)profiles[m.NguoiDungId].DiemElo);
        var (delta1, delta2) = CalculateEloDelta(avg1, avg2, result.SoDoiThang.Value);

        void ApplyForTeam(List<ThanhVienPhong> team, int teamNo, int rawDelta)
        {
            foreach (var m in team)
            {
                var profile = profiles[m.NguoiDungId];
                var before = profile.DiemElo;
                var after = Math.Max(0, before + rawDelta);
                var actualDelta = after - before;

                profile.DiemElo = after;
                profile.HangTrinhDo = ComputeRank(after);
                profile.SoTranDaDau += 1;
                if (result.SoDoiThang == 0)
                    profile.SoTranHoa += 1;
                else if (result.SoDoiThang == teamNo)
                    profile.SoTranThang += 1;
                else
                    profile.SoTranThua += 1;
                profile.NgayCapNhat = now;

                db.LichSuElos.Add(new LichSuElo
                {
                    HoSoTrinhDoId = profile.Id,
                    KetQuaTranDauId = result.Id,
                    DiemTruoc = before,
                    DiemThayDoi = actualDelta,
                    DiemSau = after,
                    NgayTao = now
                });
            }
        }

        ApplyForTeam(team1, 1, delta1);
        ApplyForTeam(team2, 2, delta2);
        await db.SaveChangesAsync();
    }
}
