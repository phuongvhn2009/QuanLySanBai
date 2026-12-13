using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

public sealed class ReconTestResult
{
    public long ReconFacilityId { get; init; }
    public long Period1Id { get; init; }
    public long Period2Id { get; init; }
    public decimal Period1Net { get; init; }
    public decimal DashboardGross { get; init; }
    public decimal DashboardNetCash { get; init; }
    public int ChecksPassed { get; set; }
}

public static class ReconciliationChecks
{
    public static async Task<ReconTestResult> RunServiceChecks(
        DbContextOptions<QuanLySanBaiContext> options,
        long admin,
        long owner,
        long customer,
        Func<string, Task> sql,
        Func<string, Task<int>> scalar)
    {
        int count = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new Exception("FAIL: " + name);
            count++;
            Console.WriteLine("PASS: " + name);
        }

        async Task Reject(Func<Task> work, string name)
        {
            try
            {
                await work();
            }
            catch (Exception e) when (e is BusinessException or FacilityAccessException or DbUpdateException or SqlException)
            {
                Check(true, name);
                return;
            }
            throw new Exception("FAIL: " + name);
        }

        var sepayOpt = Options.Create(new SePayOptions
        {
            BankCode = "MBBank",
            BankName = "MB Bank",
            AccountNumber = "099888777666",
            AccountName = "CHU SAN TEST",
            WebhookApiKey = "SEPAY_TEST_API_KEY_999",
            QrBaseUrl = "https://qr.sepay.vn/img",
            QrExpireMinutes = 15,
            Template = "compact"
        });
        var bookingOpt = Options.Create(new BookingOptions());
        var today = VietnamTime.Today;
        var reportDate = today.AddDays(1);
        var extraDate = today.AddDays(2);

        ReconciliationService MakeRecon(QuanLySanBaiContext db)
        {
            var vietQr = new VietQrService(sepayOpt);
            var wallet = new WalletService(db, vietQr, TimeProvider.System, sepayOpt);
            return new ReconciliationService(db, new AccessService(db), wallet);
        }

        async Task<T> WithRecon<T>(Func<QuanLySanBaiContext, ReconciliationService, Task<T>> work)
        {
            await using var db = new QuanLySanBaiContext(options);
            return await work(db, MakeRecon(db));
        }

        async Task RunRecon(Func<QuanLySanBaiContext, ReconciliationService, Task> work)
        {
            await using var db = new QuanLySanBaiContext(options);
            await work(db, MakeRecon(db));
        }

        // Tạo cơ sở riêng biệt cho cụm R01-R03 để số liệu tách bạch hoàn toàn
        long rFac = 0, rCourt = 0;
        int rSlot1 = 0, rSlot2 = 0;
        await using (var db = new QuanLySanBaiContext(options))
        {
            var facSvc = new FacilityService(db);
            rFac = await facSvc.SaveFacility(owner, new FacilityForm
            {
                Name = "Cơ sở Đối Soát R01-R03",
                Address = "TP. HCM",
                Open = new(6, 0),
                Close = new(22, 0),
                Active = true
            });
            await db.SaveChangesAsync();
            await sql($"UPDATE Co_So SET trang_thai_duyet=N'DA_DUYET' WHERE id={rFac}");
            db.ChangeTracker.Clear();

            var typeId = await db.LoaiSans.Select(t => t.Id).FirstAsync();
            await facSvc.SaveCourt(owner, new CourtForm
            {
                FacilityId = rFac,
                Name = "Sân Đối Soát 1",
                TypeId = typeId,
                Active = true
            });
            rCourt = await db.Sans.Where(s => s.CoSoId == rFac).Select(s => s.Id).SingleAsync();
            await facSvc.AddSlot(owner, new SlotForm { FacilityId = rFac, Start = new(8, 0), End = new(9, 0) });
            await facSvc.AddSlot(owner, new SlotForm { FacilityId = rFac, Start = new(9, 0), End = new(10, 0) });
            var rSlots = await db.KhungGioMacDinhs.Where(k => k.CoSoId == rFac).OrderBy(k => k.GioBatDau).Select(k => k.Id).ToListAsync();
            rSlot1 = rSlots[0];
            rSlot2 = rSlots[1];

            for (int d = 1; d <= 7; d++)
            {
                await facSvc.AddPrice(owner, new PriceForm { FacilityId = rFac, CourtId = rCourt, SlotId = rSlot1, Weekday = d, Price = 200000m, Deposit = 100000m, From = today.AddDays(-10) });
                await facSvc.AddPrice(owner, new PriceForm { FacilityId = rFac, CourtId = rCourt, SlotId = rSlot2, Weekday = d, Price = 200000m, Deposit = 100000m, From = today.AddDays(-10) });
            }

            await facSvc.AddPolicy(owner, new PolicyForm
            {
                FacilityId = rFac,
                Name = "Chính sách R01",
                From = today,
                AllowChange = false,
                Fees = [new FeeForm { From = 0, CancelPercent = 25m, ChangePercent = 0 }]
            });
        }

        // Tạo 3 đơn vào ngày reportDate & extraDate:
        // Đơn 1: slot1 ngày reportDate -> thanh toán qua Ví 200,000đ -> HOAN_THANH
        // Đơn 2: slot2 ngày reportDate -> thu tiền mặt tại quầy 200,000đ -> HOAN_THANH
        // Đơn 3: slot1 ngày extraDate -> đặt trước, thu cọc tại quầy 100,000đ (nợ 100,000đ), trạng thái DA_XAC_NHAN
        // Đơn 4: slot2 ngày extraDate -> thu qua Ví 200,000đ -> hủy (phạt 25% = 50,000đ, hoàn Ví 150,000đ) -> DA_HUY
        long order1 = 0, order2 = 0, order3 = 0, order4 = 0, cancelPayId = 0;
        await using (var db = new QuanLySanBaiContext(options))
        {
            var bookingSvc = new BookingService(db, bookingOpt);
            order1 = await bookingSvc.Book(customer, new BookingForm { CourtId = rCourt, SlotId = rSlot1, Date = reportDate });
            order2 = await bookingSvc.Book(customer, new BookingForm { CourtId = rCourt, SlotId = rSlot2, Date = reportDate });
            order3 = await bookingSvc.Book(customer, new BookingForm { CourtId = rCourt, SlotId = rSlot1, Date = extraDate });
            order4 = await bookingSvc.Book(customer, new BookingForm { CourtId = rCourt, SlotId = rSlot2, Date = extraDate });

            var vietQr = new VietQrService(sepayOpt);
            var walletSvc = new WalletService(db, vietQr, TimeProvider.System, sepayOpt);
            var w = await walletSvc.GetOrCreateWallet(customer);
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                var locked = await walletSvc.LockWalletByIdAsync(w.Id);
                db.GiaoDichVis.Add(WalletService.CreateLedgerEntry(locked, "NAP", 500000m, "RECON_TEST_TOPUP", "Nạp test R01", VietnamTime.Now));
                await db.SaveChangesAsync();
                await tx.CommitAsync();
            }

            await walletSvc.PayBookingWithWallet(customer, new PayWalletForm
            {
                OrderId = order1,
                Purpose = "THANH_TOAN",
                Key = Guid.NewGuid().ToString("N")
            });
            await walletSvc.PayBookingWithWallet(customer, new PayWalletForm
            {
                OrderId = order4,
                Purpose = "THANH_TOAN",
                Key = Guid.NewGuid().ToString("N")
            });

            var paySvc = new PaymentService(db, new AccessService(db), vietQr, walletSvc, TimeProvider.System, sepayOpt);
            var o2 = await db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == order2);
            await paySvc.CollectCash(owner, new ThanhToanTienMatVM
            {
                OrderId = order2,
                Amount = 200000m,
                CashReceived = 200000m,
                Purpose = "THANH_TOAN",
                Key = Guid.NewGuid().ToString("N"),
                Version = Convert.ToBase64String(o2.RowVersion)
            });
            var o3 = await db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == order3);
            await paySvc.CollectCash(owner, new ThanhToanTienMatVM
            {
                OrderId = order3,
                Amount = 100000m,
                CashReceived = 100000m,
                Purpose = "COC",
                Key = Guid.NewGuid().ToString("N"),
                Version = Convert.ToBase64String(o3.RowVersion)
            });

            var refundSvc = new RefundService(db, new AccessService(db), walletSvc, TimeProvider.System);
            var o4 = await db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == order4);
            await refundSvc.CancelWithRefund(customer, new OrderActionForm
            {
                Id = order4,
                Reason = "Hủy test đối soát R01",
                Version = Convert.ToBase64String(o4.RowVersion)
            });
            cancelPayId = await db.ThanhToanDons.Where(p => p.DonDatSanId == order4).Select(p => p.Id).SingleAsync();
        }

        // Hoàn thành order1 và order2, đặt ngày hủy order4 về reportDate để gom cùng kỳ [reportDate..extraDate]
        await sql($"UPDATE Don_Dat_San SET trang_thai=N'HOAN_THANH' WHERE id IN ({order1},{order2})");
        await sql($"UPDATE Chi_Tiet_Dat_San SET trang_thai_slot=N'HOAN_THANH' WHERE don_dat_san_id IN ({order1},{order2})");

        // R01: Dashboard tách giá trị đơn, tiền thực thu, hoàn tiền và tính công suất chính xác
        var dashFrom = today;
        var dashTo = extraDate;
        var dash = await WithRecon((_, r) => r.GetDashboardAsync(admin, rFac, dashFrom, dashTo));
        // Giá trị đơn: order1 (200k) + order2 (200k) + order3 (200k) + order4 (phạt 50k) = 650,000đ
        Check(dash.TongGiaTriDon == 650000m, "R01: TongGiaTriDon separates order value (650,000đ)");
        Check(dash.TongCongNoConPhaiThu == 100000m, "R01: TongCongNoConPhaiThu tracks unpaid balance (100,000đ)");
        // Thực thu: order1 (200k App) + order4 (200k App) + order2 (200k Quầy) + order3 (100k Quầy) = 700,000đ
        Check(dash.TienThuQuaApp == 400000m && dash.TienThuTaiQuay == 300000m && dash.TongTienThucThu == 700000m,
            "R01: TongTienThucThu separates App (400,000đ) vs Counter (300,000đ)");
        // Hoàn tiền: order4 hoàn 150,000đ qua Ví -> Thực thu ròng = 550,000đ
        Check(dash.TongTienHoan == 150000m && dash.ThucThuRong == 550000m,
            "R01: TongTienHoan (150,000đ) and ThucThuRong (550,000đ) computed cleanly");
        // Công suất: 3 ngày hoạt động (reportDate..extraDate = 3 ngày) × 2 khung = 6 khung khả dụng; đã đặt 3 slot (order1, order2, order3), hủy 1 slot (order4)
        Check(dash.TongSlotKhaDung == 6 && dash.TongSlotDaDat == 3 && dash.TongSlotTrong == 3 && dash.TongSlotHuy == 1 && dash.TyLeLapDayPhanTram == 50.00m,
            "R01: Court occupancy formula and counts accurate (3/6 = 50%)");
        Check(await scalar($"SELECT COUNT(*) FROM Bao_Cao_Hieu_Suat_San WHERE san_id={rCourt} AND ngay_bao_cao='{reportDate:yyyy-MM-dd}' AND so_slot_da_dat=2 AND so_slot_trong=0 AND ty_le_lap_day=100.00") == 1,
            "R01: Bao_Cao_Hieu_Suat_San synced with persisted computed columns");

        // R02: Thiếu cấu hình hoa hồng -> chặn tạo kỳ
        await Reject(() => RunRecon((_, r) => r.CreatePeriodAsync(admin, new CreatePeriodForm
        {
            CoSoId = rFac,
            NgayBatDau = reportDate,
            NgayKetThuc = extraDate
        })), "R02: create period without active commission config rejected");

        // R02: Tạo cấu hình hoa hồng (10% + 5,000đ/đơn) và chặn cấu hình chồng ngày
        var cfg1Id = await WithRecon((_, r) => r.SaveCommissionConfigAsync(admin, new CommissionConfigForm
        {
            CoSoId = rFac,
            TiLeHoaHong = 10m,
            PhiCoDinhMoiDon = 5000m,
            NgayApDung = reportDate,
            NgayHetHieuLuc = extraDate,
            TrangThai = true
        }));
        await Reject(() => RunRecon((_, r) => r.SaveCommissionConfigAsync(admin, new CommissionConfigForm
        {
            CoSoId = rFac,
            TiLeHoaHong = 12m,
            PhiCoDinhMoiDon = 0m,
            NgayApDung = reportDate,
            TrangThai = true
        })), "R02: overlapping active commission config rejected");

        // Cho ngày hủy order4 nằm trong [reportDate..extraDate] (NgàyHuy mặc định là today -> chuyển vào reportDate để vào Kỳ 1)
        await sql($"UPDATE Lich_Su_Huy_San SET ngay_huy='{reportDate:yyyy-MM-dd} 10:00:00' WHERE chi_tiet_dat_san_id IN (SELECT id FROM Chi_Tiet_Dat_San WHERE don_dat_san_id={order4})");

        // Tạo Kỳ 1 [reportDate .. extraDate]:
        // - order1: Tong=200k, App=200k, Quầy=0, HoànApp=0, HH = 200k*10% + 5k = 25k, Quyết toán = 200k - 25k = 175k
        // - order2: Tong=200k, App=0, Quầy=200k, HoànApp=0, HH = 25k, Quyết toán = 0 - 25k = -25k
        // - order4: Tong=50k (phạt), App=200k, Quầy=0, HoànApp=150k, HH = 50k*10% + 5k = 10k, Quyết toán = 200k - 150k - 10k = 40k
        // - order3 (DA_XAC_NHAN) KHÔNG vào kỳ!
        // Tổng Kỳ 1: App=400k, Quầy=200k, HoànApp=150k, HH=60k, Thực chuyển = 175k - 25k + 40k = 190,000đ
        var period1Id = await WithRecon((_, r) => r.CreatePeriodAsync(admin, new CreatePeriodForm
        {
            CoSoId = rFac,
            NgayBatDau = reportDate,
            NgayKetThuc = extraDate
        }));
        var p1Detail = await WithRecon((_, r) => r.GetPeriodDetailAsync(admin, period1Id));
        Check(p1Detail.OrderLines.Count == 3 && !p1Detail.OrderLines.Any(l => l.DonDatSanId == order3),
            "R02: period includes only settled/cancelled orders (3 lines, excludes pending order3)");
        Check(p1Detail.Period.TongDoanhThuApp == 400000m
            && p1Detail.Period.TongDoanhThuTaiQuay == 200000m
            && p1Detail.Period.TongTienHoanApp == 150000m
            && p1Detail.Period.TongPhiHoaHong == 60000m
            && p1Detail.Period.SoTienThucChuyen == 190000m,
            "R02: period commission & net payout totals exact (190,000đ)");

        // Chốt Kỳ 1 -> đóng băng số liệu
        await RunRecon((_, r) => r.ClosePeriodAsync(admin, period1Id));
        Check(await scalar($"SELECT COUNT(*) FROM Ky_Doi_Soat WHERE id={period1Id} AND trang_thai=N'DA_CHOT' AND ngay_chot IS NOT NULL") == 1,
            "R02: ClosePeriod sets DA_CHOT and timestamp");
        await Reject(() => RunRecon((_, r) => r.RefreshPeriodAsync(admin, period1Id)), "R02: closed period cannot be refreshed");
        await Reject(() => RunRecon((_, r) => r.DeleteDraftPeriodAsync(admin, period1Id)), "R02: closed period cannot be deleted");
        await Reject(() => RunRecon((_, r) => r.SaveCommissionConfigAsync(admin, new CommissionConfigForm
        {
            Id = cfg1Id,
            CoSoId = rFac,
            TiLeHoaHong = 5m,
            PhiCoDinhMoiDon = 0m,
            NgayApDung = reportDate,
            NgayHetHieuLuc = extraDate,
            TrangThai = true
        })), "R02: used commission config rate cannot be altered");

        // Thanh toán Kỳ 1 vào ví chủ cơ sở -> cộng đúng 190,000đ
        decimal ownerAvailBefore = await WithRecon(async (db, _) =>
            await db.ViNguoiDungs.Where(w => w.NguoiDungId == owner).Select(w => (decimal?)w.SoDuKhaDung).SingleOrDefaultAsync() ?? 0m);
        await RunRecon((_, r) => r.MarkPeriodPaidAsync(admin, new MarkPeriodPaidForm
        {
            PeriodId = period1Id,
            PayoutMethod = "WALLET"
        }));
        decimal ownerAvailAfter = await WithRecon(async (db, _) =>
            await db.ViNguoiDungs.Where(w => w.NguoiDungId == owner).Select(w => w.SoDuKhaDung).SingleAsync());
        Check(ownerAvailAfter - ownerAvailBefore == 190000m
            && await scalar($"SELECT COUNT(*) FROM Ky_Doi_Soat WHERE id={period1Id} AND trang_thai=N'DA_THANH_TOAN' AND ma_chuyen_khoan LIKE N'VI:%'") == 1,
            "R02: MarkPeriodPaid via WALLET credits owner wallet (190,000đ)");

        // R03: Thêm hoàn tiền sau chốt trên order1 (đã thuộc Kỳ 1) -> không cho sửa Kỳ 1, chỉ cho điều chỉnh vào Kỳ 2
        long postRefundId = 0;
        var period2Start = extraDate.AddDays(1);
        var period2End = extraDate.AddDays(5);
        await RunRecon((_, r) => r.SaveCommissionConfigAsync(admin, new CommissionConfigForm
        {
            CoSoId = rFac,
            TiLeHoaHong = 10m,
            PhiCoDinhMoiDon = 5000m,
            NgayApDung = period2Start,
            TrangThai = true
        }));

        await using (var db = new QuanLySanBaiContext(options))
        {
            var pay1Id = await db.ThanhToanDons.Where(p => p.DonDatSanId == order1).Select(p => p.Id).SingleAsync();
            var rNow = await db.Database.SqlQueryRaw<DateTime>("SELECT CONVERT(datetime2(0),DATEADD(HOUR,7,SYSUTCDATETIME())) AS Value").SingleAsync();
            var postRefund = new HoanTien
            {
                MaHoanTien = $"HTPOST{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
                ThanhToanDonId = pay1Id,
                SoTien = 30000m,
                PhuongThuc = "TIEN_MAT",
                KhoaChongLap = $"POST_REFUND:{order1}",
                TrangThai = "THANH_CONG",
                LyDo = "Hoàn thiện chí sau chốt kỳ 1",
                NgayTao = rNow,
                NgayHoanTien = rNow.AddMinutes(1)
            };
            db.HoanTiens.Add(postRefund);
            await db.SaveChangesAsync();
            postRefundId = postRefund.Id;
        }

        // Hoàn thành order3 trong ngày period2Start? Để kỳ 2 có 1 đơn (hoặc 0 đơn cũng được) -> giữ nguyên kỳ 2 từ period2Start..period2End
        var period2Id = await WithRecon((_, r) => r.CreatePeriodAsync(admin, new CreatePeriodForm
        {
            CoSoId = rFac,
            NgayBatDau = period2Start,
            NgayKetThuc = period2End
        }));

        // Xác minh order1 không xuất hiện lại trong Kỳ 2 và bị chặn nếu ép chèn trùng
        var p1Closed = await WithRecon((_, r) => r.GetPeriodDetailAsync(admin, period1Id));
        var p1LineOrder1Id = p1Closed.OrderLines.Single(l => l.DonDatSanId == order1).Id;
        await Reject(() => sql($"INSERT dbo.Chi_Tiet_Doi_Soat_Don (ky_doi_soat_id,don_dat_san_id,so_tien_quyet_toan,cau_hinh_hoa_hong_id) VALUES ({period2Id},{order1},0,{cfg1Id})"),
            "R02: SQL unique index blocks putting one order in two periods");

        // Không được thêm điều chỉnh vào Kỳ 1 (đã thanh toán/chốt)
        await Reject(() => RunRecon((_, r) => r.AddAdjustmentAsync(admin, new CreateAdjustmentForm
        {
            TargetPeriodId = period1Id,
            ChiTietDoiSoatGocId = p1LineOrder1Id,
            HoanTienId = postRefundId,
            SoTienDieuChinh = -30000m,
            LyDo = "Cố sửa kỳ đã chốt"
        })), "R03: adding adjustment to closed period rejected");

        var p2BeforeAdj = await WithRecon((_, r) => r.GetPeriodDetailAsync(admin, period2Id));
        Check(p2BeforeAdj.PendingPostSettlementRefunds.Any(x => x.HoanTienId == postRefundId),
            "R03: draft period surfaces unadjusted post-settlement refund candidate");

        // Thêm điều chỉnh hợp lệ vào Kỳ 2 (DANG_LAP)
        await RunRecon((_, r) => r.AddAdjustmentAsync(admin, new CreateAdjustmentForm
        {
            TargetPeriodId = period2Id,
            ChiTietDoiSoatGocId = p1LineOrder1Id,
            HoanTienId = postRefundId,
            SoTienDieuChinh = -30000m,
            LyDo = "Khấu trừ hoàn thiện chí sau chốt Kỳ 1"
        }));
        var p2AfterAdj = await WithRecon((_, r) => r.GetPeriodDetailAsync(admin, period2Id));
        var p1AfterAdj = await WithRecon((_, r) => r.GetPeriodDetailAsync(admin, period1Id));
        Check(p2AfterAdj.Adjustments.Count == 1 && p2AfterAdj.TongDieuChinh == -30000m && p2AfterAdj.Period.SoTienThucChuyen == -30000m,
            "R03: adjustment linked to original line & refund updates draft period net");
        Check(p1AfterAdj.Period.SoTienThucChuyen == 190000m,
            "R03: original closed period remains completely unchanged");

        // Không được hạch toán trùng cùng một HoanTienId
        await Reject(() => RunRecon((_, r) => r.AddAdjustmentAsync(admin, new CreateAdjustmentForm
        {
            TargetPeriodId = period2Id,
            ChiTietDoiSoatGocId = p1LineOrder1Id,
            HoanTienId = postRefundId,
            SoTienDieuChinh = -10000m,
            LyDo = "Trùng hoàn tiền"
        })), "R03: duplicate adjustment for same refund rejected");

        return new ReconTestResult
        {
            ReconFacilityId = rFac,
            Period1Id = period1Id,
            Period2Id = period2Id,
            Period1Net = 190000m,
            DashboardGross = dash.TongGiaTriDon,
            DashboardNetCash = dash.ThucThuRong,
            ChecksPassed = count
        };
    }

    public static async Task<int> RunHttpChecks(
        DbContextOptions<QuanLySanBaiContext> options,
        ReconTestResult state,
        long otherUserId,
        HttpClient client,
        Func<string, Dictionary<string, string>, string, Task<HttpResponseMessage>> post)
    {
        int count = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new Exception("FAIL: " + name);
            count++;
            Console.WriteLine("PASS: " + name);
        }

        // 1. Nhân viên other chưa có quyền XEM_DOI_SOAT -> bị chặn
        await using (var db = new QuanLySanBaiContext(options))
        {
            var m = new ThanhVienCoSo
            {
                CoSoId = state.ReconFacilityId,
                NguoiDungId = otherUserId,
                VaiTroNoiBo = "NHAN_VIEN",
                TrangThaiHoatDong = true,
                NgayThamGia = VietnamTime.Now
            };
            db.ThanhVienCoSos.Add(m);
            await db.SaveChangesAsync();
        }

        await post("/Account/Logout", new(), "/Account/Profile");
        await post("/Account/Login", new() { ["Login"] = "0988000003", ["Password"] = "Cluster4Test123!" }, "/Account/Login");

        var deniedList = await client.GetAsync($"/CoSo/Reports?facilityId={state.ReconFacilityId}");
        var deniedPeriod = await client.GetAsync($"/CoSo/Reports/Period/{state.Period1Id}");
        Check((int)deniedList.StatusCode == 302 && deniedList.Headers.Location!.ToString().Contains("/Account/Denied")
            && (int)deniedPeriod.StatusCode == 302 && deniedPeriod.Headers.Location!.ToString().Contains("/Account/Denied"),
            "R02 HTTP: staff without XEM_DOI_SOAT denied /CoSo/Reports and /Period");

        // 2. Cấp quyền XEM_DOI_SOAT cho other -> được xem & xuất CSV cơ sở, nhưng vẫn bị chặn POST Admin
        await using (var db = new QuanLySanBaiContext(options))
        {
            var m = await db.ThanhVienCoSos.SingleAsync(x => x.CoSoId == state.ReconFacilityId && x.NguoiDungId == otherUserId);
            var qId = await db.QuyenHans.Where(q => q.MaQuyen == "XEM_DOI_SOAT").Select(q => q.Id).SingleAsync();
            db.PhanQuyenThanhViens.Add(new PhanQuyenThanhVien { ThanhVienCoSoId = m.Id, QuyenHanId = qId });
            await db.SaveChangesAsync();
        }

        var rangeQuery = $"facilityId={state.ReconFacilityId}&from={VietnamTime.Today:yyyy-MM-dd}&to={VietnamTime.Today.AddDays(2):yyyy-MM-dd}";
        var staffDashResp = await client.GetAsync($"/CoSo/Reports?{rangeQuery}");
        var staffDashHtml = WebUtility.HtmlDecode(await staffDashResp.Content.ReadAsStringAsync());
        Check((int)staffDashResp.StatusCode == 200 && (staffDashHtml.Contains("650,000") || staffDashHtml.Contains("650.000")),
            "R01/R02 HTTP: staff with XEM_DOI_SOAT renders /CoSo/Reports dashboard");

        var staffPeriodResp = await client.GetAsync($"/CoSo/Reports/Period/{state.Period1Id}");
        var staffPeriodHtml = WebUtility.HtmlDecode(await staffPeriodResp.Content.ReadAsStringAsync());
        Check((int)staffPeriodResp.StatusCode == 200 && (staffPeriodHtml.Contains("190,000") || staffPeriodHtml.Contains("190.000")),
            "R02 HTTP: staff with XEM_DOI_SOAT renders /CoSo/Reports/Period");

        var staffAdminPost = await post("/Admin/Reports/ClosePeriod", new() { ["id"] = state.Period2Id.ToString() }, "/Account/Profile");
        Check((int)staffAdminPost.StatusCode == 302 && staffAdminPost.Headers.Location!.ToString().Contains("/Account/Denied"),
            "R02 HTTP: staff with XEM_DOI_SOAT still denied Admin POST actions");

        // Kiểm tra xuất CSV Dashboard khớp số liệu màn hình (gồm cả khoản hoàn 30,000đ phát sinh sau chốt ở RunServiceChecks)
        var dashCsvResp = await client.GetAsync($"/CoSo/Reports/ExportDashboard?{rangeQuery}");
        var dashCsvText = Encoding.UTF8.GetString(await dashCsvResp.Content.ReadAsByteArrayAsync());
        Check((int)dashCsvResp.StatusCode == 200
            && (dashCsvResp.Content.Headers.ContentType?.MediaType ?? "").Contains("csv")
            && dashCsvText.Contains("TongGiaTriDon,650000.00")
            && dashCsvText.Contains("TongTienThucThu,700000.00")
            && dashCsvText.Contains("TongTienHoan,180000.00")
            && dashCsvText.Contains("ThucThuRong,520000.00"),
            "R03 HTTP: ExportDashboard CSV matches screen totals");

        // 3. Khách hàng bị chặn hoàn toàn
        await post("/Account/Logout", new(), "/Account/Profile");
        await post("/Account/Login", new() { ["Login"] = "0988000002", ["Password"] = "Cluster4Test123!" }, "/Account/Login");
        Check((int)(await client.GetAsync($"/CoSo/Reports?facilityId={state.ReconFacilityId}")).StatusCode == 302,
            "R02 HTTP: customer denied /CoSo/Reports");
        Check((int)(await client.GetAsync("/Admin/Reports")).StatusCode == 302,
            "R02 HTTP: customer denied /Admin/Reports");

        // 4. Admin xem Dashboard, Kỳ đối soát và xuất CSV Kỳ đối soát khớp tổng màn hình
        await post("/Account/Logout", new(), "/Account/Profile");
        await post("/Account/Login", new() { ["Login"] = "0988000004", ["Password"] = "Cluster4Test123!" }, "/Account/Login");
        Check((int)(await client.GetAsync($"/Admin/Reports?facilityId={state.ReconFacilityId}&tab=reconciliation")).StatusCode == 200,
            "R02 HTTP: Admin /Admin/Reports reconciliation tab renders");
        Check((int)(await client.GetAsync($"/Admin/Reports/Period/{state.Period2Id}")).StatusCode == 200,
            "R03 HTTP: Admin /Admin/Reports/Period renders adjustment details");

        var period1CsvResp = await client.GetAsync($"/Admin/Reports/ExportPeriod?id={state.Period1Id}");
        var period1CsvText = Encoding.UTF8.GetString(await period1CsvResp.Content.ReadAsByteArrayAsync());
        Check((int)period1CsvResp.StatusCode == 200
            && period1CsvText.Contains("TONG_CONG_DON,3,450000.00,400000.00,200000.00,150000.00,0.00,,,60000.00,190000.00")
            && period1CsvText.Contains("TONG_CONG_THUC_CHUYEN,190000.00"),
            "R03 HTTP: ExportPeriod CSV totals match Period 1 screen exactly");

        var period2CsvResp = await client.GetAsync($"/Admin/Reports/ExportPeriod?id={state.Period2Id}");
        var period2CsvText = Encoding.UTF8.GetString(await period2CsvResp.Content.ReadAsByteArrayAsync());
        Check((int)period2CsvResp.StatusCode == 200
            && period2CsvText.Contains("TONG_DIEU_CHINH,,,-30000.00,,,")
            && period2CsvText.Contains("TONG_CONG_THUC_CHUYEN,-30000.00"),
            "R03 HTTP: ExportPeriod CSV adjustment totals match Period 2 screen exactly");

        return count;
    }
}
