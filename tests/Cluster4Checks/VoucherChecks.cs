using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

public static class VoucherChecks
{
    public static async Task<int> Run(
        DbContextOptions<QuanLySanBaiContext> options,
        IOptions<BookingOptions> bookingOptions,
        long admin,
        long owner,
        long customer,
        long other,
        long facility,
        long court,
        int eveningSlot,
        Func<string, Task> sql,
        Func<string, Task<int>> scalar)
    {
        var count = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new Exception("FAIL: " + name);
            count++;
            Console.WriteLine("PASS: " + name);
        }

        async Task Reject(Func<Task> op, string name)
        {
            try
            {
                await op();
            }
            catch (Exception e) when (e is BusinessException or FacilityAccessException or DbUpdateException)
            {
                Check(true, name);
                return;
            }
            throw new Exception("FAIL: " + name);
        }

        async Task<T> With<T>(Func<QuanLySanBaiContext, Task<T>> work)
        {
            await using var db = new QuanLySanBaiContext(options);
            return await work(db);
        }

        async Task RunDb(Func<QuanLySanBaiContext, Task> work)
        {
            await using var db = new QuanLySanBaiContext(options);
            await work(db);
        }

        var sepayOpts = Options.Create(new SePayOptions { AllowTestWithoutSecrets = true });
        var opOpts = Options.Create(new OperationOptions());
        var now = VietnamTime.Now;
        var baseDate = VietnamTime.Today.AddDays(60);

        BookingService MakeBookingService(QuanLySanBaiContext db)
        {
            var access = new AccessService(db);
            return new BookingService(db, bookingOptions, null, null, null, new VoucherService(db, access));
        }

        OperationService MakeOperationService(QuanLySanBaiContext db)
        {
            var access = new AccessService(db);
            return new OperationService(db, access, TimeProvider.System, opOpts, null, null, null, null, new VoucherService(db, access));
        }

        PaymentService MakePaymentService(QuanLySanBaiContext db)
        {
            var access = new AccessService(db);
            var vq = new VietQrService(sepayOpts);
            var vs = new VoucherService(db, access);
            var ws = new WalletService(db, vq, TimeProvider.System, sepayOpts, null, null, vs);
            return new PaymentService(db, access, vq, ws, TimeProvider.System, sepayOpts, null, null, vs);
        }

        RefundService MakeRefundService(QuanLySanBaiContext db)
        {
            var access = new AccessService(db);
            var vq = new VietQrService(sepayOpts);
            var vs = new VoucherService(db, access);
            var ws = new WalletService(db, vq, TimeProvider.System, sepayOpts, null, null, vs);
            return new RefundService(db, access, ws, TimeProvider.System, null, null, vs);
        }

        // Security: foreign user cannot manage facility vouchers or create TOAN_SAN
        await Reject(() => RunDb(db => new VoucherService(db, new AccessService(db)).SaveVoucherAsync(other, new VoucherForm
        {
            FacilityId = facility,
            MaVoucher = "HACK10",
            TieuDe = "Hack",
            LoaiPhatHanh = "CO_SO",
            LoaiGiam = "SO_TIEN",
            GiaTriGiam = 10000,
            SoLuongTong = 10,
            GioiHanMoiUser = 1,
            NgayBatDau = now.AddDays(-1),
            NgayKetThuc = now.AddDays(10)
        }, isAdminArea: false)), "X02 Auth: foreign user denied facility voucher creation");

        await Reject(() => RunDb(db => new VoucherService(db, new AccessService(db)).SaveVoucherAsync(owner, new VoucherForm
        {
            MaVoucher = "HACKGLOBAL",
            TieuDe = "Hack Global",
            LoaiPhatHanh = "TOAN_SAN",
            LoaiGiam = "SO_TIEN",
            GiaTriGiam = 10000,
            SoLuongTong = 10,
            GioiHanMoiUser = 1,
            NgayBatDau = now.AddDays(-1),
            NgayKetThuc = now.AddDays(10)
        }, isAdminArea: true)), "X02 Auth: facility owner denied Admin TOAN_SAN voucher creation");

        // Owner & Admin create test vouchers cleanly
        var bigDealId = await With(db => new VoucherService(db, new AccessService(db)).SaveVoucherAsync(owner, new VoucherForm
        {
            FacilityId = facility,
            MaVoucher = "BIGDEAL",
            TieuDe = "Giảm sâu 100k",
            LoaiPhatHanh = "CO_SO",
            LoaiGiam = "SO_TIEN",
            GiaTriGiam = 100000m,
            GiaTriDonToiThieu = 50000m,
            SoLuongTong = 10,
            GioiHanMoiUser = 2,
            NgayBatDau = now.AddDays(-1),
            NgayKetThuc = now.AddDays(90),
            TrangThai = true
        }, isAdminArea: false));

        var free100Id = await With(db => new VoucherService(db, new AccessService(db)).SaveVoucherAsync(admin, new VoucherForm
        {
            MaVoucher = "FREE100",
            TieuDe = "Miễn phí 100%",
            LoaiPhatHanh = "TOAN_SAN",
            BenChiuGiam = "SAN",
            LoaiGiam = "PHAN_TRAM",
            GiaTriGiam = 100m,
            GiamToiDa = null,
            GiaTriDonToiThieu = 0m,
            SoLuongTong = 5,
            GioiHanMoiUser = 1,
            NgayBatDau = now.AddDays(-1),
            NgayKetThuc = now.AddDays(90),
            TrangThai = true
        }, isAdminArea: true));

        var raceOneId = await With(db => new VoucherService(db, new AccessService(db)).SaveVoucherAsync(owner, new VoucherForm
        {
            FacilityId = facility,
            MaVoucher = "RACEONE",
            TieuDe = "Giới hạn đúng 1 lượt",
            LoaiPhatHanh = "CO_SO",
            LoaiGiam = "SO_TIEN",
            GiaTriGiam = 30000m,
            SoLuongTong = 1,
            GioiHanMoiUser = 1,
            NgayBatDau = now.AddDays(-1),
            NgayKetThuc = now.AddDays(90),
            TrangThai = true
        }, isAdminArea: false));

        var halfOffId = await With(db => new VoucherService(db, new AccessService(db)).SaveVoucherAsync(owner, new VoucherForm
        {
            FacilityId = facility,
            MaVoucher = "HALFOFF",
            TieuDe = "Giảm 70k hủy hoàn",
            LoaiPhatHanh = "CO_SO",
            LoaiGiam = "SO_TIEN",
            GiaTriGiam = 70000m,
            SoLuongTong = 5,
            GioiHanMoiUser = 2,
            NgayBatDau = now.AddDays(-1),
            NgayKetThuc = now.AddDays(90),
            TrangThai = true
        }, isAdminArea: false));

        var swapBId = await With(db => new VoucherService(db, new AccessService(db)).SaveVoucherAsync(owner, new VoucherForm
        {
            FacilityId = facility,
            MaVoucher = "SWAPB",
            TieuDe = "Giảm 20k đổi mã",
            LoaiPhatHanh = "CO_SO",
            LoaiGiam = "SO_TIEN",
            GiaTriGiam = 20000m,
            SoLuongTong = 5,
            GioiHanMoiUser = 2,
            NgayBatDau = now.AddDays(-1),
            NgayKetThuc = now.AddDays(90),
            TrangThai = true
        }, isAdminArea: false));

        await With(db => new VoucherService(db, new AccessService(db)).SaveVoucherAsync(owner, new VoucherForm
        {
            FacilityId = facility,
            MaVoucher = "LOWONLY",
            TieuDe = "Chỉ giờ thấp điểm 05:00-16:00",
            LoaiPhatHanh = "CO_SO",
            LoaiGiam = "SO_TIEN",
            GiaTriGiam = 25000m,
            SoLuongTong = 5,
            GioiHanMoiUser = 1,
            NgayBatDau = now.AddDays(-1),
            NgayKetThuc = now.AddDays(90),
            ChiApDungGioThapDiem = true,
            TrangThai = true
        }, isAdminArea: false));

        // Check off-peak validation against evening slot (18:00-19:00)
        var offPeakEvening = await With(db => new VoucherService(db, new AccessService(db))
            .ValidateVoucherAsync(customer, facility, "LOWONLY", 123456.78m, 0m, 50000.25m, 0m, new(18, 0), new(19, 0)));
        Check(!offPeakEvening.Success && offPeakEvening.ErrorMessage!.Contains("thấp điểm"), "X02 Validate: off-peak voucher rejects 18:00-19:00 slot");

        var offPeakMorning = await With(db => new VoucherService(db, new AccessService(db))
            .ValidateVoucherAsync(customer, facility, "LOWONLY", 123456.78m, 0m, 50000.25m, 0m, new(10, 0), new(11, 0)));
        Check(offPeakMorning.Success && offPeakMorning.DiscountAmount == 25000m, "X02 Validate: off-peak voucher accepts 10:00-11:00 slot");

        // CA 1: CK_Don_Dat_San_TienCoc protection (totalDue < original court deposit 50,000.25)
        var bigDealOrderId = await With(db => MakeBookingService(db).Book(customer, new BookingForm
        {
            CourtId = court,
            SlotId = eveningSlot,
            Date = baseDate,
            VoucherCode = "bigdeal"
        }));
        var bigDealOrder = await With(db => db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == bigDealOrderId));
        Check(bigDealOrder.TienGiamGia == 100000m
            && bigDealOrder.TongTienPhaiTra == 23456.78m
            && bigDealOrder.TienCocYeuCau == 23456.78m
            && bigDealOrder.MaVoucherSnapshot == "BIGDEAL"
            && await scalar($"SELECT so_luong_da_dung FROM Voucher WHERE id={bigDealId}") == 1,
            "X02 Ca 1: CK_Don_Dat_San_TienCoc auto-clamps deposit to new total due (23,456.78) with snapshot");

        // CA 6: Swap BIGDEAL -> SWAPB on unpaid order (UX_Lich_Su_Dung_Voucher safety + deposit restore!)
        var verBig = Convert.ToBase64String(bigDealOrder.RowVersion);
        await RunDb(db => new VoucherService(db, new AccessService(db)).ApplyVoucherToExistingOrderAsync(customer, bigDealOrderId, "SWAPB", verBig));
        var swappedOrder = await With(db => db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == bigDealOrderId));
        Check(swappedOrder.TienGiamGia == 20000m
            && swappedOrder.MaVoucherSnapshot == "SWAPB"
            && swappedOrder.TienCocYeuCau == 50000.25m
            && await scalar($"SELECT COUNT(*) FROM Lich_Su_Dung_Voucher WHERE don_dat_san_id={bigDealOrderId} AND voucher_id={bigDealId} AND trang_thai=N'DA_GIAI_TOA'") == 1
            && await scalar($"SELECT COUNT(*) FROM Lich_Su_Dung_Voucher WHERE don_dat_san_id={bigDealOrderId} AND voucher_id={swapBId} AND trang_thai=N'GIU_CHO'") == 1
            && await scalar($"SELECT so_luong_da_dung FROM Voucher WHERE id={bigDealId}") == 0
            && await scalar($"SELECT so_luong_da_dung FROM Voucher WHERE id={swapBId}") == 1,
            "X02 Ca 6: Swapping BIGDEAL -> SWAPB updates old row to DA_GIAI_TOA without UX collision and restores base deposit");

        // Remove SWAPB -> deposit & discount reset cleanly
        await RunDb(db => new VoucherService(db, new AccessService(db)).RemoveVoucherFromUnpaidOrderAsync(customer, bigDealOrderId, Convert.ToBase64String(swappedOrder.RowVersion)));
        var removedOrder = await With(db => db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == bigDealOrderId));
        Check(removedOrder.TienGiamGia == 0m
            && removedOrder.MaVoucherSnapshot is null
            && removedOrder.TienCocYeuCau == 50000.25m
            && await scalar($"SELECT so_luong_da_dung FROM Voucher WHERE id={swapBId}") == 0,
            "X02 Ca 6b: Removing voucher resets discount & restores base deposit cleanly");

        // Cancel bigDealOrder cleanly
        await RunDb(db => MakeOperationService(db).Cancel(customer, new OrderActionForm
        {
            Id = bigDealOrderId,
            Version = Convert.ToBase64String(removedOrder.RowVersion),
            Reason = "Test cleanup"
        }));

        // CA 2: Voucher 100% -> 0 đ instant confirmation without Thanh_Toan_Don/Giao_Dich_Vi
        var freeOrderId = await With(db => MakeBookingService(db).Book(customer, new BookingForm
        {
            CourtId = court,
            SlotId = eveningSlot,
            Date = baseDate.AddDays(1),
            VoucherCode = "FREE100"
        }));
        var freeBeforeConfirm = await With(db => db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == freeOrderId));
        Check(freeBeforeConfirm.TongTienPhaiTra == 0m && freeBeforeConfirm.TienCocYeuCau == 0m, "X02 Ca 2a: 100% voucher reduces total & required deposit to 0");
        await RunDb(db => MakePaymentService(db).ConfirmZeroTotalOrderAsync(customer, freeOrderId));
        Check(await scalar($"SELECT COUNT(*) FROM Don_Dat_San WHERE id={freeOrderId} AND trang_thai=N'DA_XAC_NHAN'") == 1
            && await scalar($"SELECT COUNT(*) FROM Lich_Su_Dung_Voucher WHERE don_dat_san_id={freeOrderId} AND voucher_id={free100Id} AND trang_thai=N'DA_AP_DUNG' AND ngay_ap_dung IS NOT NULL AND giu_cho_den IS NULL") == 1
            && await scalar($"SELECT COUNT(*) FROM Thanh_Toan_Don WHERE don_dat_san_id={freeOrderId}") == 0,
            "X02 Ca 2b: 0đ order confirms immediately to DA_XAC_NHAN & DA_AP_DUNG with 0 payment rows");

        // CA 3: Race Condition — 1 quota remaining, 2 different accounts book concurrently
        var beforeRaceOrders = await scalar("SELECT COUNT(*) FROM Don_Dat_San");
        var raceTasks = new[]
        {
            With(async db => { try { return await MakeBookingService(db).Book(customer, new BookingForm { CourtId = court, SlotId = eveningSlot, Date = baseDate.AddDays(2), VoucherCode = "RACEONE" }); } catch (BusinessException) { return 0L; } }),
            With(async db => { try { return await MakeBookingService(db).Book(other, new BookingForm { CourtId = court, SlotId = eveningSlot, Date = baseDate.AddDays(3), VoucherCode = "RACEONE" }); } catch (BusinessException) { return 0L; } })
        };
        var raceResults = await Task.WhenAll(raceTasks);
        Check(raceResults.Count(x => x > 0) == 1
            && await scalar($"SELECT so_luong_da_dung FROM Voucher WHERE id={raceOneId}") == 1
            && await scalar($"SELECT COUNT(*) FROM Lich_Su_Dung_Voucher WHERE voucher_id={raceOneId} AND trang_thai=N'GIU_CHO'") == 1
            && await scalar($"SELECT COUNT(*) FROM Don_Dat_San WHERE trang_thai=N'CHO_THANH_TOAN' AND ngay_tao >= DATEADD(MINUTE,-5,DATEADD(HOUR,7,SYSUTCDATETIME())) AND id IN ({raceResults.Max()})") == 1,
            "X02 Ca 3: Concurrent quota=1 race lets strictly 1 user succeed and rolls back loser cleanly");

        // Verify loser's compensating transaction cancelled court hold too
        Check(await scalar($"SELECT COUNT(*) FROM Chi_Tiet_Dat_San WHERE trang_thai_slot=N'GIU_CHO' AND ngay_su_dung IN ('{baseDate.AddDays(2):yyyy-MM-dd}','{baseDate.AddDays(3):yyyy-MM-dd}')") == 1,
            "X02 Ca 3b: Failed voucher booking leaves zero orphan court hold");

        // CA 4: Hold expiry releases GIU_CHO -> DA_GIAI_TOA and restores quota so other user can claim it!
        var raceWinnerOrderId = raceResults.Single(x => x > 0);
        var winnerRow = await With(db => db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == raceWinnerOrderId));
        var nextRaceUser = winnerRow.NguoiDungId == customer ? other : customer;
        await sql($"UPDATE Don_Dat_San SET thoi_gian_het_han_giu_cho=DATEADD(MINUTE,-2,DATEADD(HOUR,7,SYSUTCDATETIME())) WHERE id={raceWinnerOrderId}");
        await sql($"UPDATE Lich_Su_Dung_Voucher SET giu_cho_den=DATEADD(MINUTE,-2,DATEADD(HOUR,7,SYSUTCDATETIME())) WHERE don_dat_san_id={raceWinnerOrderId}");
        await RunDb(db => MakeBookingService(db).Expire());
        Check(await scalar($"SELECT COUNT(*) FROM Don_Dat_San WHERE id={raceWinnerOrderId} AND trang_thai=N'HET_HAN'") == 1
            && await scalar($"SELECT COUNT(*) FROM Lich_Su_Dung_Voucher WHERE don_dat_san_id={raceWinnerOrderId} AND trang_thai=N'DA_GIAI_TOA' AND ngay_giai_toa IS NOT NULL") == 1
            && await scalar($"SELECT so_luong_da_dung FROM Voucher WHERE id={raceOneId}") == 0,
            "X02 Ca 4a: Hold expiry releases GIU_CHO -> DA_GIAI_TOA and restores quota to 0");

        var reclaimedBySecondUser = await With(db => MakeBookingService(db).Book(nextRaceUser, new BookingForm
        {
            CourtId = court,
            SlotId = eveningSlot,
            Date = baseDate.AddDays(4),
            VoucherCode = "RACEONE"
        }));
        Check(reclaimedBySecondUser > 0 && await scalar($"SELECT so_luong_da_dung FROM Voucher WHERE id={raceOneId}") == 1,
            "X02 Ca 4b: Quota restored after expiry allows second user to claim RACEONE");

        // CA 5: F03 CancelWithRefund only refunds netPaid (NEVER voucher amount) AND returns quota if cancelled before start
        // Use a dedicated user so shared test customer's 0-balance wallet tests downstream remain unaffected
        var f03User = await With(async db =>
        {
            var u = new NguoiDung
            {
                HoVaTen = "Khách Voucher F03",
                SoDienThoai = "0988000091",
                MatKhauHash = "HashNotUsed",
                TrangThai = true,
                NgayTao = now,
                NgayCapNhat = now
            };
            u.NguoiDungVaiTros.Add(new NguoiDungVaiTro { VaiTroId = (await db.VaiTros.SingleAsync(r => r.MaVaiTro == "KHACH_HANG")).Id, NgayGan = now });
            db.Add(u);
            await db.SaveChangesAsync();
            return u.Id;
        });

        var f03OrderId = await With(db => MakeBookingService(db).Book(f03User, new BookingForm
        {
            CourtId = court,
            SlotId = eveningSlot,
            Date = baseDate.AddDays(5),
            VoucherCode = "HALFOFF"
        }));
        var netPayableF03 = 123456.78m - 70000m; // 53,456.78
        var f03Before = await With(db => db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == f03OrderId));
        await RunDb(db => MakePaymentService(db).CollectCash(owner, new ThanhToanTienMatVM
        {
            OrderId = f03OrderId,
            Amount = netPayableF03,
            CashReceived = 60000m,
            Purpose = "THANH_TOAN",
            Version = Convert.ToBase64String(f03Before.RowVersion),
            Key = Guid.NewGuid().ToString("N")
        }));
        Check(await scalar($"SELECT COUNT(*) FROM Lich_Su_Dung_Voucher WHERE don_dat_san_id={f03OrderId} AND voucher_id={halfOffId} AND trang_thai=N'DA_AP_DUNG'") == 1,
            "X02 Ca 5a: CollectCash transitions HALFOFF to DA_AP_DUNG");

        var f03PaidRow = await With(db => db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == f03OrderId));
        await RunDb(db => MakeRefundService(db).CancelWithRefund(f03User, new OrderActionForm
        {
            Id = f03OrderId,
            Version = Convert.ToBase64String(f03PaidRow.RowVersion),
            Reason = "Hủy kiểm thử F03 với voucher"
        }));
        var refundedAmt = await With(async db => (await db.HoanTiens
            .Where(h => h.ThanhToanDon.DonDatSanId == f03OrderId && h.TrangThai == "THANH_CONG")
            .SumAsync(h => (decimal?)h.SoTien)) ?? 0m);
        Check(refundedAmt == netPayableF03
            && await scalar($"SELECT COUNT(*) FROM Lich_Su_Dung_Voucher WHERE don_dat_san_id={f03OrderId} AND voucher_id={halfOffId} AND trang_thai=N'DA_GIAI_TOA'") == 1
            && await scalar($"SELECT so_luong_da_dung FROM Voucher WHERE id={halfOffId}") == 0,
            "X02 Ca 5b: F03 refund strictly <= netPaid (53,456.78) without refunding 70k voucher, and returns HALFOFF quota");

        // Micro-Edge Trap #2 check: Even if ReleaseVoucherInTxAsync runs cleanly on a voucher with 0 count, CK_Voucher_HanMuc never breaks
        await RunDb(async db =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var vs = new VoucherService(db, new AccessService(db));
            await vs.ReleaseVoucherInTxAsync(f03OrderId, now); // Already DA_GIAI_TOA -> no-op
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        });
        Check(await scalar($"SELECT so_luong_da_dung FROM Voucher WHERE id={halfOffId}") == 0,
            "X02 Trap #2: Double release never underflows so_luong_da_dung below 0");

        return count;
    }
}
