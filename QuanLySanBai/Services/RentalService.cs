using System.Data;
using Microsoft.EntityFrameworkCore;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Services;

public interface IRentalService
{
    Task<List<ServiceCatalogItemVM>> ListCatalogForFacilityAsync(long actorUserId, long facilityId);
    Task<long> SaveServiceAsync(long actorUserId, FacilityServiceForm input);
    Task ToggleServiceActiveAsync(long actorUserId, long serviceId, bool active);
    Task<List<AvailableServiceItemVM>> GetAvailableForSlotAsync(long facilityId, DateOnly date, TimeOnly start, TimeOnly end, long? excludeOrderId = null);
    Task AddServicesInLockedTxAsync(long orderId, List<OrderServiceSelection> items, string source, long? actorUserId, DateTime now);
    Task AddServicesToExistingOrderAsync(long actorUserId, long orderId, List<OrderServiceSelection> items);
    void MarkRentalsHandedOverInTx(DonDatSan order, DateTime now);
    Task CompleteRentalsAndDepositAsync(DonDatSan order, long actorUserId, bool confirmRentalsReturned, string depositRefundMethod, DateTime now);
}

public class RentalService(
    QuanLySanBaiContext db,
    AccessService access,
    WalletService walletService,
    RealtimeUpdates? updates = null) : IRentalService
{
    private Task<DateTime> ServerNowAsync() =>
        db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync();

    public async Task<List<ServiceCatalogItemVM>> ListCatalogForFacilityAsync(long actorUserId, long facilityId)
    {
        if (!await HasCatalogPermissionAsync(actorUserId, facilityId))
            throw new FacilityAccessException();

        return await db.DichVus.AsNoTracking()
            .Where(s => s.CoSoId == facilityId)
            .OrderByDescending(s => s.DangKinhDoanh)
            .ThenBy(s => s.LoaiDichVu)
            .ThenBy(s => s.TenDichVu)
            .Select(s => new ServiceCatalogItemVM
            {
                Id = s.Id,
                CoSoId = s.CoSoId,
                TenDichVu = s.TenDichVu,
                LoaiDichVu = s.LoaiDichVu,
                HinhThucTinh = s.HinhThucTinh,
                DonGia = s.DonGia,
                DonViTinh = s.DonViTinh,
                SoLuongTonKho = s.SoLuongTonKho,
                TienCocDo = s.TienCocDo,
                MoTa = s.MoTa,
                ConHang = s.ConHang,
                DangKinhDoanh = s.DangKinhDoanh
            })
            .ToListAsync();
    }

    public async Task<long> SaveServiceAsync(long actorUserId, FacilityServiceForm input)
    {
        if (input.FacilityId <= 0)
            throw new BusinessException("Cơ sở không hợp lệ.");
        if (!await HasCatalogPermissionAsync(actorUserId, input.FacilityId))
            throw new FacilityAccessException();

        var loai = (input.LoaiDichVu ?? "").Trim().ToUpperInvariant();
        if (loai is not ("DO_THUE" or "DICH_VU"))
            throw new BusinessException("Loại dịch vụ phải là DO_THUE hoặc DICH_VU.");

        var hinhThuc = (input.HinhThucTinh ?? "").Trim().ToUpperInvariant();
        if (hinhThuc is not ("THEO_LUOT" or "THEO_GIO"))
            throw new BusinessException("Hình thức tính giá phải là THEO_LUOT hoặc THEO_GIO.");

        var name = (input.TenDichVu ?? "").Trim();
        var unit = (input.DonViTinh ?? "").Trim();
        if (name.Length < 2 || name.Length > 100 || string.IsNullOrEmpty(unit) || unit.Length > 30)
            throw new BusinessException("Tên dịch vụ (2–100 ký tự) và đơn vị tính (1–30 ký tự) là bắt buộc.");

        if (input.DonGia < 0 || decimal.Round(input.DonGia, 2) != input.DonGia)
            throw new BusinessException("Đơn giá phải lớn hơn hoặc bằng 0 và tối đa 2 chữ số thập phân.");
        if (input.TienCocDo < 0 || decimal.Round(input.TienCocDo, 2) != input.TienCocDo)
            throw new BusinessException("Tiền cọc đồ phải lớn hơn hoặc bằng 0 và tối đa 2 chữ số thập phân.");
        if (loai == "DO_THUE" && (!input.SoLuongTonKho.HasValue || input.SoLuongTonKho.Value < 0))
            throw new BusinessException("Đồ thuê bắt buộc phải khai báo số lượng tồn kho tối đa (>= 0).");
        if (input.SoLuongTonKho is < 0)
            throw new BusinessException("Số lượng tồn kho không được âm.");

        var now = await ServerNowAsync();
        DichVu entity;
        if (input.Id > 0)
        {
            entity = await db.DichVus.SingleOrDefaultAsync(x => x.Id == input.Id)
                ?? throw new BusinessException("Không tìm thấy dịch vụ.");
            if (entity.CoSoId != input.FacilityId)
                throw new FacilityAccessException();
        }
        else
        {
            entity = new DichVu { CoSoId = input.FacilityId, NgayTao = now };
            db.DichVus.Add(entity);
        }

        entity.TenDichVu = name;
        entity.LoaiDichVu = loai;
        entity.HinhThucTinh = hinhThuc;
        entity.DonGia = input.DonGia;
        entity.DonViTinh = unit;
        entity.SoLuongTonKho = input.SoLuongTonKho;
        entity.TienCocDo = loai == "DO_THUE" ? input.TienCocDo : 0m;
        entity.MoTa = string.IsNullOrWhiteSpace(input.MoTa) ? null : input.MoTa.Trim();
        entity.ConHang = !input.SoLuongTonKho.HasValue ? input.ConHang : input.SoLuongTonKho.Value > 0 && input.ConHang;
        entity.DangKinhDoanh = input.DangKinhDoanh;
        entity.NgayCapNhat = now;

        await db.SaveChangesAsync();
        return entity.Id;
    }

    public async Task ToggleServiceActiveAsync(long actorUserId, long serviceId, bool active)
    {
        var entity = await db.DichVus.SingleOrDefaultAsync(x => x.Id == serviceId)
            ?? throw new BusinessException("Không tìm thấy dịch vụ.");
        if (!await HasCatalogPermissionAsync(actorUserId, entity.CoSoId))
            throw new FacilityAccessException();

        entity.DangKinhDoanh = active;
        entity.NgayCapNhat = await ServerNowAsync();
        await db.SaveChangesAsync();
    }

    public async Task<List<AvailableServiceItemVM>> GetAvailableForSlotAsync(
        long facilityId,
        DateOnly date,
        TimeOnly start,
        TimeOnly end,
        long? excludeOrderId = null)
    {
        var now = await ServerNowAsync();
        return await ComputeAvailableForSlotInternalAsync(facilityId, date, start, end, now, excludeOrderId);
    }

    public async Task AddServicesInLockedTxAsync(
        long orderId,
        List<OrderServiceSelection> items,
        string source,
        long? actorUserId,
        DateTime now)
    {
        var grouped = items
            .Where(x => x.ServiceId > 0 && x.Quantity > 0)
            .GroupBy(x => x.ServiceId)
            .Select(g => new OrderServiceSelection { ServiceId = g.Key, Quantity = g.Sum(i => i.Quantity) })
            .ToList();

        if (grouped.Count == 0)
            return;

        var order = await db.DonDatSans
            .Include(d => d.ChiTietDatSans)
            .Include(d => d.ChiTietDichVuDons)
            .SingleOrDefaultAsync(d => d.Id == orderId)
            ?? throw new BusinessException("Không tìm thấy đơn đặt sân.");

        await AcquireFacilityServiceLockAsync(order.CoSoId);
        await ApplyServicesLockedAsync(order, grouped, source, actorUserId, now);
    }

    public async Task AddServicesToExistingOrderAsync(long actorUserId, long orderId, List<OrderServiceSelection> items)
    {
        var grouped = items
            .Where(x => x.ServiceId > 0 && x.Quantity > 0)
            .GroupBy(x => x.ServiceId)
            .Select(g => new OrderServiceSelection { ServiceId = g.Key, Quantity = g.Sum(i => i.Quantity) })
            .ToList();

        if (grouped.Count == 0)
            throw new BusinessException("Vui lòng chọn ít nhất 1 dịch vụ / đồ thuê với số lượng > 0.");

        if (db.ChangeTracker.HasChanges())
            db.ChangeTracker.Clear();

        long? customerId = null;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);

        var order = await db.DonDatSans
            .Include(d => d.ChiTietDatSans)
            .Include(d => d.ChiTietDichVuDons)
            .SingleOrDefaultAsync(d => d.Id == orderId)
            ?? throw new BusinessException("Không tìm thấy đơn đặt sân.");

        var allowed = await HasCounterServicePermissionAsync(actorUserId, order.CoSoId);
        if (!allowed)
            throw new FacilityAccessException();

        var now = await ServerNowAsync();
        if (order.TrangThai is not ("CHO_THANH_TOAN" or "DA_XAC_NHAN" or "DANG_SU_DUNG"))
            throw new BusinessException("Chỉ có thể thêm dịch vụ vào đơn giữ chỗ còn hạn, đã xác nhận hoặc đang sử dụng.");

        if (order.TrangThai == "CHO_THANH_TOAN" && (!order.ThoiGianHetHanGiuCho.HasValue || order.ThoiGianHetHanGiuCho.Value <= now))
            throw new BusinessException("Đơn giữ chỗ đã hết hạn thanh toán.");

        await AcquireFacilityServiceLockAsync(order.CoSoId);
        await ApplyServicesLockedAsync(order, grouped, "TAI_QUAY", actorUserId, now);

        var paid = await OrderFinance.NetPaidAsync(db, order.Id);
        OrderFinance.SyncRentalDepositCaptured(order, paid);

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        customerId = order.NguoiDungId;

        if (updates is not null)
            await updates.PaymentChanged(orderId, customerId);
    }

    public void MarkRentalsHandedOverInTx(DonDatSan order, DateTime now)
    {
        foreach (var line in order.ChiTietDichVuDons)
        {
            var type = line.LoaiDichVuSnapshot ?? line.DichVu?.LoaiDichVu;
            if (string.Equals(type, "DO_THUE", StringComparison.OrdinalIgnoreCase) && line.TrangThaiThuHoi == "CHUA_BAN_GIAO")
            {
                line.TrangThaiThuHoi = "DA_BAN_GIAO";
                line.NgayCapNhat = now;
            }
        }
    }

    public async Task CompleteRentalsAndDepositAsync(
        DonDatSan order,
        long actorUserId,
        bool confirmRentalsReturned,
        string depositRefundMethod,
        DateTime now)
    {
        var rentalLines = order.ChiTietDichVuDons
            .Where(l => string.Equals(l.LoaiDichVuSnapshot ?? l.DichVu?.LoaiDichVu, "DO_THUE", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (rentalLines.Count > 0)
        {
            var unreturned = rentalLines.Where(l => l.TrangThaiThuHoi != "DA_THU_HOI").ToList();
            if (unreturned.Count > 0 && !confirmRentalsReturned)
                throw new BusinessException("Đơn có đồ thuê chưa xác nhận thu hồi. Vui lòng kiểm tra dụng cụ và tích xác nhận thu hồi trước khi kết thúc.");

            foreach (var r in rentalLines)
            {
                if (r.TrangThaiThuHoi != "DA_THU_HOI")
                {
                    r.TrangThaiThuHoi = "DA_THU_HOI";
                    r.NgayCapNhat = now;
                }
            }
        }

        var depositToRefund = Math.Max(0m, order.TienCocDoDaThu - order.TienCocDoDaHoan);
        if (depositToRefund > 0m)
        {
            var refundKey = $"DEPOSIT_REFUND:{order.Id}";
            var alreadyRefundedWallet = await db.GiaoDichVis.AnyAsync(g => g.KhoaChongLap == refundKey);
            var preferWallet = string.Equals(depositRefundMethod, "VI", StringComparison.OrdinalIgnoreCase) && order.NguoiDungId.HasValue;

            if (preferWallet && !alreadyRefundedWallet)
            {
                var wallet = await walletService.LockOrCreateWalletAsync(order.NguoiDungId!.Value, now);
                var ledger = WalletService.CreateLedgerEntry(
                    wallet,
                    "HOAN",
                    depositToRefund,
                    refundKey,
                    $"Hoàn 100% cọc đồ thuê đơn {order.MaDatSan}",
                    now);
                db.GiaoDichVis.Add(ledger);
                order.TienCocDoDaHoan += depositToRefund;
                order.TrangThaiCocDo = "DA_HOAN_VI";
            }
            else if (!alreadyRefundedWallet)
            {
                order.TienCocDoDaHoan += depositToRefund;
                order.TrangThaiCocDo = "DA_HOAN_TIEN_MAT";
            }
            order.NgayCapNhat = now;
        }
    }

    private async Task ApplyServicesLockedAsync(
        DonDatSan order,
        List<OrderServiceSelection> grouped,
        string source,
        long? actorUserId,
        DateTime now)
    {
        var activeSlot = order.ChiTietDatSans
            .Where(c => c.TrangThaiSlot is not ("DA_DOI" or "DA_HUY"))
            .OrderByDescending(c => c.Id)
            .FirstOrDefault()
            ?? throw new BusinessException("Đơn không còn khung giờ sử dụng hợp lệ để gắn dịch vụ.");

        var slotStart = VietnamTime.Start(activeSlot.NgaySuDung, activeSlot.GioBatDau);
        var slotEnd = VietnamTime.End(activeSlot.NgaySuDung, activeSlot.GioKetThuc);
        var slotHours = ComputeSlotHours(activeSlot.GioBatDau, activeSlot.GioKetThuc);

        var serviceIds = grouped.Select(x => x.ServiceId).ToList();
        var catalog = await db.DichVus
            .Where(s => serviceIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id);

        var existingRentalMap = await QueryUsedStockByServiceAsync(order.CoSoId, activeSlot.NgaySuDung, slotStart, slotEnd, now, excludeOrderId: null);

        foreach (var req in grouped)
        {
            if (req.Quantity <= 0 || req.Quantity > 1000)
                throw new BusinessException("Số lượng dịch vụ mỗi lần thêm phải từ 1 đến 1.000.");

            if (!catalog.TryGetValue(req.ServiceId, out var svc))
                throw new BusinessException("Dịch vụ hoặc đồ thuê không tồn tại.");
            if (svc.CoSoId != order.CoSoId)
                throw new BusinessException("Dịch vụ không thuộc cơ sở của đơn đặt sân.");
            if (!svc.DangKinhDoanh || !svc.ConHang)
                throw new BusinessException($"'{svc.TenDichVu}' hiện đã ngừng kinh doanh hoặc hết hàng.");

            if (svc.SoLuongTonKho.HasValue)
            {
                var usedInWindow = existingRentalMap.GetValueOrDefault(svc.Id, 0);
                var remaining = Math.Max(0, svc.SoLuongTonKho.Value - usedInWindow);
                if (req.Quantity > remaining)
                    throw new BusinessException($"'{svc.TenDichVu}' chỉ còn {remaining} {svc.DonViTinh} khả dụng trong khung giờ {VietnamTime.FormatSlot(activeSlot.GioBatDau, activeSlot.GioKetThuc)}.");
            }

            var appliedHours = svc.HinhThucTinh == "THEO_GIO" ? slotHours : 1.00m;
            var frozenUnitPrice = decimal.Round(svc.DonGia * appliedHours, 2, MidpointRounding.AwayFromZero);
            var depositUnit = svc.LoaiDichVu == "DO_THUE" ? svc.TienCocDo : 0m;
            var totalDeposit = decimal.Round(depositUnit * req.Quantity, 2, MidpointRounding.AwayFromZero);

            var line = new ChiTietDichVuDon
            {
                DonDatSanId = order.Id,
                DichVuId = svc.Id,
                SoLuong = req.Quantity,
                DonGiaLucBan = frozenUnitPrice,
                TenDichVuSnapshot = svc.TenDichVu,
                LoaiDichVuSnapshot = svc.LoaiDichVu,
                DonViTinhSnapshot = svc.DonViTinh,
                HinhThucTinh = svc.HinhThucTinh,
                DonGiaGoc = svc.DonGia,
                SoGioApDung = appliedHours,
                TienCocDoDonVi = depositUnit,
                TongCocDo = totalDeposit,
                NguonThem = source,
                TrangThaiThuHoi = svc.LoaiDichVu == "DO_THUE"
                    ? (order.TrangThai == "DANG_SU_DUNG" ? "DA_BAN_GIAO" : "CHUA_BAN_GIAO")
                    : "KHONG_CAN_THU_HOI",
                NguoiThemId = actorUserId,
                NgayTao = now,
                NgayCapNhat = now
            };
            order.ChiTietDichVuDons.Add(line);
        }

        // BẪY 1: Tính tổng từ SoLuong * DonGiaLucBan mà không chạm trực tiếp computed column ThanhTien khi save
        order.TongTienDichVu = order.ChiTietDichVuDons.Sum(x => decimal.Round(x.SoLuong * x.DonGiaLucBan, 2, MidpointRounding.AwayFromZero));
        order.TongTienCocDo = order.ChiTietDichVuDons.Sum(x => x.TongCocDo);
        if (order.TongTienCocDo > 0m && order.TrangThaiCocDo == "KHONG_CO")
            order.TrangThaiCocDo = "CHO_THU";
        order.NgayCapNhat = now;
    }

    private async Task<List<AvailableServiceItemVM>> ComputeAvailableForSlotInternalAsync(
        long facilityId,
        DateOnly date,
        TimeOnly start,
        TimeOnly end,
        DateTime now,
        long? excludeOrderId)
    {
        var slotStart = VietnamTime.Start(date, start);
        var slotEnd = VietnamTime.End(date, end);
        var hours = ComputeSlotHours(start, end);

        var services = await db.DichVus.AsNoTracking()
            .Where(s => s.CoSoId == facilityId && s.DangKinhDoanh && s.ConHang)
            .OrderBy(s => s.LoaiDichVu)
            .ThenBy(s => s.TenDichVu)
            .ToListAsync();

        var usedMap = await QueryUsedStockByServiceAsync(facilityId, date, slotStart, slotEnd, now, excludeOrderId);

        var result = new List<AvailableServiceItemVM>();
        foreach (var s in services)
        {
            int? avail = null;
            if (s.SoLuongTonKho.HasValue)
            {
                var used = usedMap.GetValueOrDefault(s.Id, 0);
                avail = Math.Max(0, s.SoLuongTonKho.Value - used);
            }

            var appliedHours = s.HinhThucTinh == "THEO_GIO" ? hours : 1.00m;
            var unitPrice = decimal.Round(s.DonGia * appliedHours, 2, MidpointRounding.AwayFromZero);

            result.Add(new AvailableServiceItemVM
            {
                ServiceId = s.Id,
                TenDichVu = s.TenDichVu,
                LoaiDichVu = s.LoaiDichVu,
                HinhThucTinh = s.HinhThucTinh,
                DonGiaGoc = s.DonGia,
                HoursApplied = appliedHours,
                UnitPriceApplied = unitPrice,
                DonViTinh = s.DonViTinh,
                MaxStock = s.SoLuongTonKho,
                AvailableStock = avail,
                TienCocDo = s.LoaiDichVu == "DO_THUE" ? s.TienCocDo : 0m,
                MoTa = s.MoTa
            });
        }
        return result;
    }

    private async Task<Dictionary<long, int>> QueryUsedStockByServiceAsync(
        long facilityId,
        DateOnly targetDate,
        DateTime slotStart,
        DateTime slotEnd,
        DateTime now,
        long? excludeOrderId)
    {
        var dateFrom = targetDate.AddDays(-1);
        var dateTo = targetDate.AddDays(1);

        var activeLines = await db.ChiTietDichVuDons.AsNoTracking()
            .Where(l => l.DichVu.CoSoId == facilityId
                && (!excludeOrderId.HasValue || l.DonDatSanId != excludeOrderId.Value)
                && (l.DonDatSan.TrangThai == "DA_XAC_NHAN"
                    || l.DonDatSan.TrangThai == "DANG_SU_DUNG"
                    || (l.DonDatSan.TrangThai == "CHO_THANH_TOAN" && l.DonDatSan.ThoiGianHetHanGiuCho > now)))
            .Select(l => new
            {
                l.DichVuId,
                l.SoLuong,
                Slots = l.DonDatSan.ChiTietDatSans
                    .Where(c => c.NgaySuDung >= dateFrom && c.NgaySuDung <= dateTo
                        && c.TrangThaiSlot != "DA_DOI" && c.TrangThaiSlot != "DA_HUY" && c.TrangThaiSlot != "HET_HAN")
                    .Select(c => new { c.NgaySuDung, c.GioBatDau, c.GioKetThuc })
                    .ToList()
            })
            .ToListAsync();

        var map = new Dictionary<long, int>();
        foreach (var line in activeLines)
        {
            var overlaps = line.Slots.Any(s =>
                VietnamTime.Start(s.NgaySuDung, s.GioBatDau) < slotEnd
                && slotStart < VietnamTime.End(s.NgaySuDung, s.GioKetThuc));
            if (!overlaps)
                continue;

            map[line.DichVuId] = map.GetValueOrDefault(line.DichVuId, 0) + line.SoLuong;
        }
        return map;
    }

    private Task AcquireFacilityServiceLockAsync(long facilityId) =>
        db.Database.ExecuteSqlRawAsync(
            "DECLARE @r int; EXEC @r = sys.sp_getapplock @Resource = {0}, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000; IF @r < 0 THROW 51305, N'Hệ thống đang cập nhật dịch vụ/tồn kho cơ sở. Vui lòng thử lại.', 1;",
            $"QLSB:DICH_VU_CO_SO:{facilityId}");

    private async Task<bool> HasCatalogPermissionAsync(long userId, long facilityId) =>
        await db.CoSos.AnyAsync(c => c.Id == facilityId && c.ChuSoHuuId == userId && c.TrangThaiDuyet == "DA_DUYET")
        || await access.HasPermission(userId, facilityId, "QUAN_LY_GIA")
        || await access.HasPermission(userId, facilityId, "QUAN_LY_THANH_VIEN");

    private async Task<bool> HasCounterServicePermissionAsync(long userId, long facilityId) =>
        await db.CoSos.AnyAsync(c => c.Id == facilityId && c.ChuSoHuuId == userId && (c.TrangThaiDuyet == "DA_DUYET" || (c.TrangThaiDuyet == "CHO_DUYET" && c.DonDatSans.Any())))
        || await access.HasOperationalPermission(userId, facilityId, "TAO_DON")
        || await access.HasOperationalPermission(userId, facilityId, "THU_TIEN")
        || await access.HasOperationalPermission(userId, facilityId, "CHECK_IN");

    public static decimal ComputeSlotHours(TimeOnly start, TimeOnly end)
    {
        var startDt = DateTime.Today.Add(start.ToTimeSpan());
        var endDt = end == TimeOnly.MinValue ? DateTime.Today.AddDays(1) : DateTime.Today.Add(end.ToTimeSpan());
        var mins = Math.Max(15m, (decimal)(endDt - startDt).TotalMinutes);
        return decimal.Round(mins / 60m, 2, MidpointRounding.AwayFromZero);
    }
}

