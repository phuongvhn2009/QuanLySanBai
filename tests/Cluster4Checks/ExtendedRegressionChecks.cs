using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

public static class ExtendedRegressionChecks
{
    private sealed class FixedTimeProvider(DateTime vnNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(vnNow.AddHours(-7), TimeSpan.Zero);
    }

    public static async Task<int> RunAllAsync(
        DbContextOptions<QuanLySanBaiContext> options,
        long admin,
        long owner,
        long customer,
        long other,
        long facility,
        long court,
        int slot,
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
            catch (Exception e) when (e is BusinessException or FacilityAccessException or SqlException or DbUpdateException)
            {
                Check(true, name);
                return;
            }
            throw new Exception("FAIL: " + name);
        }

        var sepayOpts = Options.Create(new SePayOptions());
        var bookingOpts = Options.Create(new BookingOptions());
        var opOpts = Options.Create(new OperationOptions { CheckInEarlyMinutes = 15 });

        async Task TopUpWalletAsync(long userId, decimal amount, string key)
        {
            await using var db = new QuanLySanBaiContext(options);
            await using var tx = await db.Database.BeginTransactionAsync();
            var walletSvc = new WalletService(db, new VietQrService(sepayOpts), TimeProvider.System, sepayOpts);
            var w = await walletSvc.LockOrCreateWalletAsync(userId, VietnamTime.Now);
            db.GiaoDichVis.Add(WalletService.CreateLedgerEntry(w, "NAP", amount, key, "Q03 test topup", VietnamTime.Now));
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }

        await TopUpWalletAsync(customer, 5_000_000m, "Q03-TOPUP-CUST");
        await TopUpWalletAsync(other, 3_000_000m, "Q03-TOPUP-OTHER");

        var today = VietnamTime.Today;

        // =========================================================================
        // 1. X01: Equipment Rentals, Slot Stock Enforcement & Deposit Refund
        // =========================================================================
        long rentalServiceId = 0;
        await using (var db = new QuanLySanBaiContext(options))
        {
            var rentalSvc = new RentalService(db, new AccessService(db), new WalletService(db, new VietQrService(sepayOpts), TimeProvider.System, sepayOpts));
            rentalServiceId = await rentalSvc.SaveServiceAsync(owner, new FacilityServiceForm
            {
                FacilityId = facility,
                TenDichVu = "Vợt Q03 Pro",
                LoaiDichVu = "DO_THUE",
                HinhThucTinh = "THEO_LUOT",
                DonGia = 40000m,
                DonViTinh = "Cây",
                SoLuongTonKho = 2,
                TienCocDo = 100000m,
                ConHang = true,
                DangKinhDoanh = true
            });
            Check(rentalServiceId > 0, "X01: Owner creates rental service with stock and deposit");
        }

        var rentalDate = today.AddDays(60);
        long rentalOrderId = 0;
        await using (var db = new QuanLySanBaiContext(options))
        {
            var walletSvc = new WalletService(db, new VietQrService(sepayOpts), TimeProvider.System, sepayOpts);
            var rentalSvc = new RentalService(db, new AccessService(db), walletSvc);
            var bookingSvc = new BookingService(db, bookingOpts, rentals: rentalSvc);

            rentalOrderId = await bookingSvc.Book(customer, new BookingForm
            {
                CourtId = court,
                SlotId = slot,
                Date = rentalDate,
                Services = [new OrderServiceSelection { ServiceId = rentalServiceId, Quantity = 2 }]
            });

            var availAfterHold = await rentalSvc.GetAvailableForSlotAsync(facility, rentalDate, new TimeOnly(18, 0), new TimeOnly(19, 0));
            var itemAvail = availAfterHold.Single(a => a.ServiceId == rentalServiceId);
            Check(itemAvail.AvailableStock == 0, "X01: Available rental stock drops when 2 units held on slot");

            await Reject(() => bookingSvc.Book(other, new BookingForm
            {
                CourtId = court,
                SlotId = slot,
                Date = rentalDate
            }), "X01/B04: Conflicting slot rejected");

            var order = await db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == rentalOrderId);
            Check(order.TongTienDichVu == 80000m && order.TongTienCocDo == 200000m, "X01: Order captures service fee and rental deposit");

            await walletSvc.PayBookingWithWallet(customer, new PayWalletForm
            {
                OrderId = rentalOrderId,
                Purpose = "THANH_TOAN",
                Key = "Q03-X01-PAY-" + rentalOrderId,
                Version = Convert.ToBase64String(order.RowVersion)
            });

            var afterPay = await db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == rentalOrderId);
            Check(afterPay.TrangThai == "DA_XAC_NHAN" && afterPay.TrangThaiCocDo == "DA_THU" && afterPay.TienCocDoDaThu == 200000m,
                "X01: Wallet full payment marks rental deposit as DA_THU");
        }

        decimal walletBeforeCheckIn = 0m;
        await using (var db = new QuanLySanBaiContext(options))
        {
            walletBeforeCheckIn = await db.ViNguoiDungs.Where(w => w.NguoiDungId == customer).Select(w => w.SoDuKhaDung).SingleAsync();
            var checkInClock = new FixedTimeProvider(rentalDate.ToDateTime(new TimeOnly(18, 5)));
            var walletSvc = new WalletService(db, new VietQrService(sepayOpts), checkInClock, sepayOpts);
            var rentalSvc = new RentalService(db, new AccessService(db), walletSvc);
            var opSvc = new OperationService(db, new AccessService(db), checkInClock, opOpts, rentals: rentalSvc);
            var ord = await db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == rentalOrderId);
            await opSvc.CheckIn(owner, new OrderActionForm { Id = rentalOrderId, Code = ord.MaQrCheckin, Version = Convert.ToBase64String(ord.RowVersion) });

            var handedStatus = await db.ChiTietDichVuDons.Where(c => c.DonDatSanId == rentalOrderId).Select(c => c.TrangThaiThuHoi).SingleAsync();
            Check(handedStatus == "DA_BAN_GIAO", "X01: Check-in automatically marks rental equipment DA_BAN_GIAO");
        }

        await using (var db = new QuanLySanBaiContext(options))
        {
            var endClock = new FixedTimeProvider(rentalDate.ToDateTime(new TimeOnly(19, 10)));
            var walletSvc = new WalletService(db, new VietQrService(sepayOpts), endClock, sepayOpts);
            var rentalSvc = new RentalService(db, new AccessService(db), walletSvc);
            var opSvc = new OperationService(db, new AccessService(db), endClock, opOpts, rentals: rentalSvc);
            var ord = await db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == rentalOrderId);

            await Reject(() => opSvc.Complete(owner, new OrderActionForm { Id = rentalOrderId, Version = Convert.ToBase64String(ord.RowVersion) }, confirmRentalsReturned: false),
                "X01: Completing order with unreturned rentals blocked without confirmation");

            await opSvc.Complete(owner, new OrderActionForm { Id = rentalOrderId, Version = Convert.ToBase64String(ord.RowVersion) }, confirmRentalsReturned: true, depositRefundMethod: "VI");

            var completed = await db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == rentalOrderId);
            var walletAfterComplete = await db.ViNguoiDungs.Where(w => w.NguoiDungId == customer).Select(w => w.SoDuKhaDung).SingleAsync();
            Check(completed.TrangThai == "HOAN_THANH" && completed.TrangThaiCocDo == "DA_HOAN_VI" && walletAfterComplete == walletBeforeCheckIn + 200000m,
                "X01: Completing with rental return refunds 200k deposit to customer wallet");
        }

        // =========================================================================
        // 2. X04: Facility Reviews, Profanity Filter, Rating Cache & Admin Moderation
        // =========================================================================
        await using (var db = new QuanLySanBaiContext(options))
        {
            var reviewSvc = new ReviewService(db, new AccessService(db), NullLogger<ReviewService>.Instance);

            await Reject(() => reviewSvc.SubmitReviewAsync(new CreateReviewInput
            {
                OrderId = rentalOrderId,
                SoSao = 5,
                NhanXet = "Đánh giá thử sai người dùng"
            }, other), "X04: Non-owner cannot review another customer's order");

            await Reject(() => reviewSvc.SubmitReviewAsync(new CreateReviewInput
            {
                OrderId = rentalOrderId,
                SoSao = 1,
                NhanXet = "Sân làm ăn như chó chết, rất tệ"
            }, customer), "X04: Profanity rejected in review submission");

            var createdReview = await reviewSvc.SubmitReviewAsync(new CreateReviewInput
            {
                OrderId = rentalOrderId,
                SoSao = 5,
                DiemMatSan = 5,
                DiemDichVu = 5,
                DiemTienIch = 4,
                NhanXet = "Sân cầu lông rất thoáng, vợt thuê đánh tốt và hoàn cọc nhanh."
            }, customer);
            Check(createdReview.Id > 0 && createdReview.SoSao == 5, "X04: Customer submits 5-star review on completed order");

            await Reject(() => reviewSvc.SubmitReviewAsync(new CreateReviewInput
            {
                OrderId = rentalOrderId,
                SoSao = 4,
                NhanXet = "Thử gửi đánh giá lần hai cho cùng đơn"
            }, customer), "X04: Duplicate review on same order rejected");

            var cs = await db.CoSos.AsNoTracking().SingleAsync(c => c.Id == facility);
            Check(cs.SoLuotDanhGia == 1 && cs.DiemDanhGiaTrungBinh == 5.00m, "X04: Facility rating cache synced after review");

            await reviewSvc.ReplyReviewAsync(createdReview.Id, "Cảm ơn bạn đã ủng hộ sân!", owner);
            var replied = await db.DanhGiaCoSos.AsNoTracking().SingleAsync(r => r.Id == createdReview.Id);
            Check(replied.PhanHoiChuSan == "Cảm ơn bạn đã ủng hộ sân!", "X04: Owner reply saved");

            await reviewSvc.ToggleHideReviewAsync(createdReview.Id, true, admin);
            var csHidden = await db.CoSos.AsNoTracking().SingleAsync(c => c.Id == facility);
            Check(csHidden.SoLuotDanhGia == 0 && csHidden.DiemDanhGiaTrungBinh == 0m, "X04: Hiding review excludes it from rating cache");
        }

        // =========================================================================
        // 3. X03: Recurring Bookings (Conflict Detection, Idempotency, Wallet Pay & Cancel)
        // =========================================================================
        var recStart = rentalDate.AddDays(7); // same weekday as rentalDate -> check conflict with a manual booking on recStart+7
        var conflictDate = recStart.AddDays(7);
        await using (var db = new QuanLySanBaiContext(options))
        {
            var bookingSvc = new BookingService(db, bookingOpts);
            await bookingSvc.Book(other, new BookingForm { CourtId = court, SlotId = slot, Date = conflictDate });
        }

        await using (var db = new QuanLySanBaiContext(options))
        {
            var accessSvc = new AccessService(db);
            var walletSvc = new WalletService(db, new VietQrService(sepayOpts), TimeProvider.System, sepayOpts);
            var refundSvc = new RefundService(db, accessSvc, walletSvc, TimeProvider.System);
            var recSvc = new RecurringBookingService(db, accessSvc, walletSvc, refundSvc, bookingOpts);
            var recInput = new RecurringRuleInput
            {
                FacilityId = facility,
                CourtId = court,
                SlotId = slot,
                StartDate = recStart,
                EndDate = recStart.AddDays(14), // 3 occurrences: recStart, recStart+7 (conflict!), recStart+14
                DaysOfWeek = [VietnamTime.Weekday(recStart)],
                SkipConflicts = true,
                PayByWallet = false,
                Note = "Q03 recurring test"
            };

            var preview = await recSvc.PreviewAsync(customer, recInput, isStaffMode: false);
            Check(preview.TongSoBuoi == 3 && preview.SoBuoiXungDot == 1 && preview.SoBuoiHopLe == 2,
                "X03: Recurring preview detects exact conflict count");

            var createdRec = await recSvc.CreateRecurringSeriesAsync(customer, recInput, isStaffMode: false);
            Check(createdRec.CreatedCount == 2 && createdRec.SkippedConflictCount == 1,
                "X03: Recurring series creates 2 valid bookings and skips 1 conflict");

            var regen = await recSvc.GenerateMissingSessionsAsync(customer, createdRec.MaNhom, isStaffMode: false);
            Check(regen.CreatedCount == 0, "X03: Re-generating recurring sessions is idempotent (0 duplicates)");

            var paidSeries = await recSvc.PaySeriesDepositByWalletAsync(customer, createdRec.MaNhom);
            Check(paidSeries.PaidCount == 2 && paidSeries.TotalPaid > 0m, "X03: Series deposit payment via wallet succeeds");

            var cancelRes = await recSvc.CancelSeriesAsync(customer, createdRec.MaNhom, "Đổi kế hoạch tập", isStaffMode: false);
            Check(cancelRes.CancelledCount == 2, "X03: Cancelling recurring series cancels all active sessions");
        }

        // =========================================================================
        // 4. X05: In-App Notifications & Idempotency
        // =========================================================================
        await using (var db = new QuanLySanBaiContext(options))
        {
            var notifSvc = new NotificationService(db, NullLogger<NotificationService>.Instance);
            var beforeUnread = await notifSvc.DemChuaDocAsync(customer);
            await notifSvc.TaoThongBaoAsync(customer, "Thông báo Q03", "Nội dung kiểm thử X05", NotificationTypes.HeThong, "/Bookings", "Q03-NOTIF-DUP-1");
            await notifSvc.TaoThongBaoAsync(customer, "Thông báo Q03", "Nội dung kiểm thử X05", NotificationTypes.HeThong, "/Bookings", "Q03-NOTIF-DUP-1");

            var dupCount = await db.ThongBaos.CountAsync(t => t.KhoaChongLap == "Q03-NOTIF-DUP-1");
            var afterUnread = await notifSvc.DemChuaDocAsync(customer);
            Check(dupCount == 1 && afterUnread == beforeUnread + 1, "X05: Notification idempotency key prevents duplicate rows");

            var nId = await db.ThongBaos.Where(t => t.KhoaChongLap == "Q03-NOTIF-DUP-1").Select(t => t.Id).SingleAsync();
            Check(!await notifSvc.DanhDauDaDocAsync(nId, other), "X05: Other user cannot mark customer's notification read");
            Check(await notifSvc.DanhDauDaDocAsync(nId, customer), "X05: Customer marks own notification read");
            Check(await notifSvc.DemChuaDocAsync(customer) == beforeUnread, "X05: Unread counter decreases after marking read");
        }

        // =========================================================================
        // 5. G01–G04: Matchmaking Rooms, Team Assignment, Wallet Contributions, Elo & Disputes
        // =========================================================================
        var matchDate1 = today.AddDays(85);
        var matchDate2 = today.AddDays(86);
        long matchSlot1Id = 0;
        long matchSlot2Id = 0;
        await using (var db = new QuanLySanBaiContext(options))
        {
            var walletSvc = new WalletService(db, new VietQrService(sepayOpts), TimeProvider.System, sepayOpts);
            var bookingSvc = new BookingService(db, bookingOpts);

            foreach (var d in new[] { matchDate1, matchDate2 })
            {
                var oid = await bookingSvc.Book(customer, new BookingForm { CourtId = court, SlotId = slot, Date = d });
                var ord = await db.DonDatSans.AsNoTracking().SingleAsync(x => x.Id == oid);
                await walletSvc.PayBookingWithWallet(customer, new PayWalletForm
                {
                    OrderId = oid,
                    Purpose = "THANH_TOAN",
                    Key = "Q03-G-PAY-" + oid,
                    Version = Convert.ToBase64String(ord.RowVersion)
                });
                var sid = await db.ChiTietDatSans.Where(c => c.DonDatSanId == oid).Select(c => c.Id).SingleAsync();
                if (d == matchDate1) matchSlot1Id = sid; else matchSlot2Id = sid;
            }
        }

        await using (var db = new QuanLySanBaiContext(options))
        {
            var walletSvc = new WalletService(db, new VietQrService(sepayOpts), TimeProvider.System, sepayOpts);
            var matchSvc = new MatchmakingService(db, walletSvc, TimeProvider.System);
            var sportId = await db.MonTheThaos.OrderBy(m => m.Id).Select(m => m.Id).FirstAsync();

            await matchSvc.UpsertSkillProfileAsync(customer, new SkillProfileForm { SportId = sportId, SelfLevel = "Khá" });
            await matchSvc.UpsertSkillProfileAsync(other, new SkillProfileForm { SportId = sportId, SelfLevel = "Khá" });

            var roomId = await matchSvc.CreateRoomAsync(customer, new CreateRoomForm
            {
                ChiTietDatSanId = matchSlot1Id,
                MonTheThaoId = sportId,
                TieuDe = "Phòng kiểm thử Q03 Elo",
                TheLoai = "TIM_DOI",
                DiemEloToiThieu = 0,
                DiemEloToiDa = 3000,
                SoLuongToiDa = 4,
                TienChiaMoiNguoi = 50000m
            });
            await matchSvc.JoinRoomAsync(other, roomId);

            var members = await db.ThanhVienPhongs.Where(m => m.PhongGhepId == roomId && m.TrangThaiThamGia == "DA_THAM_GIA").ToListAsync();
            var hostMember = members.Single(m => m.NguoiDungId == customer);
            var guestMember = members.Single(m => m.NguoiDungId == other);
            await matchSvc.AssignTeamAsync(customer, new AssignTeamForm { RoomId = roomId, MemberId = hostMember.Id, TeamNo = 1 });
            await matchSvc.AssignTeamAsync(customer, new AssignTeamForm { RoomId = roomId, MemberId = guestMember.Id, TeamNo = 2 });

            var contribId = await matchSvc.PayContributionByWalletAsync(other, new WalletContributionForm
            {
                RoomId = roomId,
                Amount = 50000m,
                Key = "Q03-G03-CONTRIB-1",
                Note = "Chia tiền sân Q03"
            });
            var contrib = await db.DongGopPhongs.AsNoTracking().SingleAsync(c => c.Id == contribId);
            Check(contrib.GiaoDichViId.HasValue && contrib.GiaoDichViNhanId.HasValue && contrib.TrangThai == "THANH_CONG",
                "G03: Wallet room contribution creates balanced debit and credit wallet ledger entries");

            await matchSvc.StartMatchAsync(customer, roomId);
            await matchSvc.SubmitResultAsync(customer, new SubmitResultForm { RoomId = roomId, Score = "2-1", WinningTeam = 1 });
            await matchSvc.ConfirmResultAsync(other, roomId);

            var eloLogs = await db.LichSuElos.AsNoTracking().Where(l => l.KetQuaTranDau.PhongGhepId == roomId).ToListAsync();
            var custProfile = await db.HoSoTrinhDos.AsNoTracking().SingleAsync(h => h.NguoiDungId == customer && h.MonTheThaoId == sportId);
            var otherProfile = await db.HoSoTrinhDos.AsNoTracking().SingleAsync(h => h.NguoiDungId == other && h.MonTheThaoId == sportId);
            Check(eloLogs.Count == 2 && custProfile.SoTranThang == 1 && otherProfile.SoTranThua == 1 && custProfile.DiemElo > otherProfile.DiemElo,
                "G04: Dual-team confirmation updates Elo once and records Lich_Su_Elo");

            await Reject(() => matchSvc.ConfirmResultAsync(other, roomId), "G04: Re-confirming finalized match result blocked");

            // Dispute + Admin Resolution flow
            var room2Id = await matchSvc.CreateRoomAsync(customer, new CreateRoomForm
            {
                ChiTietDatSanId = matchSlot2Id,
                MonTheThaoId = sportId,
                TieuDe = "Phòng kiểm thử tranh chấp Q03",
                TheLoai = "TIM_DOI",
                DiemEloToiThieu = 0,
                DiemEloToiDa = 3000,
                SoLuongToiDa = 2,
                TienChiaMoiNguoi = 0m
            });
            await matchSvc.JoinRoomAsync(other, room2Id);
            var r2Members = await db.ThanhVienPhongs.Where(m => m.PhongGhepId == room2Id && m.TrangThaiThamGia == "DA_THAM_GIA").ToListAsync();
            await matchSvc.AssignTeamAsync(customer, new AssignTeamForm { RoomId = room2Id, MemberId = r2Members.Single(m => m.NguoiDungId == customer).Id, TeamNo = 1 });
            await matchSvc.AssignTeamAsync(customer, new AssignTeamForm { RoomId = room2Id, MemberId = r2Members.Single(m => m.NguoiDungId == other).Id, TeamNo = 2 });
            await matchSvc.StartMatchAsync(customer, room2Id);
            await matchSvc.SubmitResultAsync(customer, new SubmitResultForm { RoomId = room2Id, Score = "2-0", WinningTeam = 1 });
            await matchSvc.DisputeResultAsync(other, new DisputeResultForm { RoomId = room2Id, Reason = "Sai tỉ số thực tế" });

            await Reject(() => matchSvc.ResolveDisputeAsync(other, new ResolveDisputeForm { RoomId = room2Id, Action = "CONFIRM", AdminNote = "Hack" }),
                "G04: Non-admin blocked from resolving match dispute");
            await matchSvc.ResolveDisputeAsync(admin, new ResolveDisputeForm { RoomId = room2Id, Action = "CONFIRM", Score = "1-2", WinningTeam = 2, AdminNote = "Đã kiểm tra biên bản sân" });

            var kq2 = await db.KetQuaTranDaus.AsNoTracking().SingleAsync(k => k.PhongGhepId == room2Id);
            Check(kq2.TrangThaiXacNhan == "DA_XAC_NHAN" && kq2.SoDoiThang == 2 && kq2.NguoiXuLyTranhChapId == admin,
                "G04: Admin dispute override confirms final score and applies Elo");
        }

        // =========================================================================
        // 6. Overdue No-Show (VANG_MAT), Drop Unhanded Rentals, Lock & Auto-Unlock
        // =========================================================================
        int morningSlotId = 0;
        await using (var db = new QuanLySanBaiContext(options))
        {
            var facSvc = new FacilityService(db);
            await facSvc.AddSlot(owner, new SlotForm { FacilityId = facility, Start = new TimeOnly(7, 0), End = new TimeOnly(8, 0) });
            morningSlotId = await db.KhungGioMacDinhs.Where(k => k.CoSoId == facility && k.GioBatDau == new TimeOnly(7, 0)).Select(k => k.Id).SingleAsync();
            for (int day = 1; day <= 7; day++)
                await facSvc.AddPrice(owner, new PriceForm { FacilityId = facility, CourtId = court, SlotId = morningSlotId, Weekday = day, Price = 180000m, Deposit = 60000m, From = today.AddDays(-30) });
        }

        var noShowDate = today.AddDays(1); // 07:00-08:00 tomorrow (all existing test bookings on tomorrow are >= 18:00)
        long noShowOrderId = 0;
        long noShowRoomId = 0;
        int repBeforeNoShow = 0;
        await using (var db = new QuanLySanBaiContext(options))
        {
            var walletSvc = new WalletService(db, new VietQrService(sepayOpts), TimeProvider.System, sepayOpts);
            var rentalSvc = new RentalService(db, new AccessService(db), walletSvc);
            var bookingSvc = new BookingService(db, bookingOpts, rentals: rentalSvc);
            var matchSvc = new MatchmakingService(db, walletSvc, TimeProvider.System);
            var sportId = await db.MonTheThaos.OrderBy(m => m.Id).Select(m => m.Id).FirstAsync();

            repBeforeNoShow = await db.NguoiDungs.Where(u => u.Id == customer).Select(u => u.DiemUyTin).SingleAsync();
            noShowOrderId = await bookingSvc.Book(customer, new BookingForm
            {
                CourtId = court,
                SlotId = morningSlotId,
                Date = noShowDate,
                Services = [new OrderServiceSelection { ServiceId = rentalServiceId, Quantity = 1 }]
            });
            var ord = await db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == noShowOrderId);
            await walletSvc.PayBookingWithWallet(customer, new PayWalletForm
            {
                OrderId = noShowOrderId,
                Purpose = "COC",
                Key = "Q03-NOSHOW-COC-" + noShowOrderId,
                Version = Convert.ToBase64String(ord.RowVersion)
            });

            var noShowSlotId = await db.ChiTietDatSans.Where(c => c.DonDatSanId == noShowOrderId).Select(c => c.Id).SingleAsync();
            noShowRoomId = await matchSvc.CreateRoomAsync(customer, new CreateRoomForm
            {
                ChiTietDatSanId = noShowSlotId,
                MonTheThaoId = sportId,
                TieuDe = "Phòng chờ hủy khi vắng mặt",
                TheLoai = "GHEP_NGUOI",
                DiemEloToiThieu = 0,
                DiemEloToiDa = 3000,
                SoLuongToiDa = 4,
                TienChiaMoiNguoi = 0m
            });
        }

        await using (var db = new QuanLySanBaiContext(options))
        {
            var walletSvc = new WalletService(db, new VietQrService(sepayOpts), TimeProvider.System, sepayOpts);
            var notifSvc = new NotificationService(db, NullLogger<NotificationService>.Instance);
            var rentalSvc = new RentalService(db, new AccessService(db), walletSvc);
            var bookingSvc = new BookingService(db, bookingOpts, null, notifSvc, rentalSvc);

            var processed = await bookingSvc.ProcessOverdueNoShowsAsync(noShowDate.ToDateTime(new TimeOnly(8, 5)));
            Check(processed == 1, "NoShow: ProcessOverdueNoShowsAsync marks exactly the overdue 07:00-08:00 order");

            var afterOrder = await db.DonDatSans.Include(d => d.ChiTietDatSans).Include(d => d.ChiTietDichVuDons).AsNoTracking().SingleAsync(d => d.Id == noShowOrderId);
            var paid = await OrderFinance.NetPaidAsync(db, noShowOrderId);
            var custAfter = await db.NguoiDungs.AsNoTracking().SingleAsync(u => u.Id == customer);
            var cancelledRoom = await db.PhongGhepTrans.AsNoTracking().SingleAsync(r => r.Id == noShowRoomId);
            var violationExists = await db.NhatKyViPhams.AsNoTracking().AnyAsync(v => v.DonDatSanId == noShowOrderId && v.LoaiViPham == "VANG_MAT" && v.DiemUyTinBiTru == 10);

            Check(afterOrder.TrangThai == "DA_XAC_NHAN"
                && afterOrder.ChiTietDatSans.Single().TrangThaiSlot == "VANG_MAT"
                && afterOrder.TongTienDichVu == 0m
                && afterOrder.TongTienCocDo == 0m
                && afterOrder.ChiTietDichVuDons.Count == 0
                && OrderFinance.GrandTotalDue(afterOrder) - paid == 20000m,
                "NoShow: Drops unhanded service/rental deposit and leaves exact 20k remaining court fee (180k - 160k paid)");
            Check(cancelledRoom.TrangThai == "DA_HUY", "NoShow: Open matchmaking room on no-show slot is auto-cancelled");
            Check(violationExists && custAfter.DiemUyTin == Math.Max(0, repBeforeNoShow - 10) && custAfter.BiKhoaDatSan,
                "NoShow: Records -10 reputation penalty and locks customer booking");

            await Reject(() => bookingSvc.Book(customer, new BookingForm { CourtId = court, SlotId = morningSlotId, Date = noShowDate.AddDays(2) }),
                "NoShow: Locked customer is blocked from creating new bookings");

            await walletSvc.PayBookingWithWallet(customer, new PayWalletForm
            {
                OrderId = noShowOrderId,
                Purpose = "BO_SUNG",
                Key = "Q03-NOSHOW-SETTLE-" + noShowOrderId,
                Version = Convert.ToBase64String(afterOrder.RowVersion)
            });

            var settledOrder = await db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == noShowOrderId);
            var unlockedCust = await db.NguoiDungs.AsNoTracking().SingleAsync(u => u.Id == customer);
            Check(settledOrder.TrangThai == "HOAN_THANH" && !unlockedCust.BiKhoaDatSan,
                "NoShow: Paying off remaining court debt transitions order to HOAN_THANH and auto-unlocks booking");

            var rebookId = await bookingSvc.Book(customer, new BookingForm { CourtId = court, SlotId = morningSlotId, Date = noShowDate.AddDays(2) });
            Check(rebookId > 0, "NoShow: Unlocked customer can immediately book again");
        }

        // =========================================================================
        // 7. Contiguous Multi-Slot Booking, Hourly Service, Reschedule & Check-in/Complete
        // =========================================================================
        long multiFacility = 0, multiCourt = 0, hourlySvcId = 0;
        int slot18Id = 0, slot19Id = 0, slot20Id = 0, slot21Id = 0;
        await using (var db = new QuanLySanBaiContext(options))
        {
            var facSvc = new FacilityService(db);
            multiFacility = await facSvc.SaveFacility(owner, new FacilityForm
            {
                Name = "Cơ sở Multi-Slot",
                Address = "Hà Nội",
                Open = new TimeOnly(6, 0),
                Close = TimeOnly.MinValue
            });
            await sql($"UPDATE dbo.Co_So SET trang_thai_duyet = N'DA_DUYET' WHERE id = {multiFacility}");
            db.ChangeTracker.Clear();

            var typeId = await db.LoaiSans.Select(t => t.Id).FirstAsync();
            await facSvc.SaveCourt(owner, new CourtForm { FacilityId = multiFacility, Name = "Sân Multi 1", TypeId = typeId });
            multiCourt = await db.Sans.Where(s => s.CoSoId == multiFacility).Select(s => s.Id).SingleAsync();

            await facSvc.AddSlot(owner, new SlotForm { FacilityId = multiFacility, Start = new TimeOnly(18, 0), End = new TimeOnly(19, 0) });
            await facSvc.AddSlot(owner, new SlotForm { FacilityId = multiFacility, Start = new TimeOnly(19, 0), End = new TimeOnly(20, 0) });
            await facSvc.AddSlot(owner, new SlotForm { FacilityId = multiFacility, Start = new TimeOnly(20, 0), End = new TimeOnly(21, 0) });
            await facSvc.AddSlot(owner, new SlotForm { FacilityId = multiFacility, Start = new TimeOnly(21, 0), End = new TimeOnly(22, 0) });
            slot18Id = await db.KhungGioMacDinhs.Where(k => k.CoSoId == multiFacility && k.GioBatDau == new TimeOnly(18, 0)).Select(k => k.Id).SingleAsync();
            slot19Id = await db.KhungGioMacDinhs.Where(k => k.CoSoId == multiFacility && k.GioBatDau == new TimeOnly(19, 0)).Select(k => k.Id).SingleAsync();
            slot20Id = await db.KhungGioMacDinhs.Where(k => k.CoSoId == multiFacility && k.GioBatDau == new TimeOnly(20, 0)).Select(k => k.Id).SingleAsync();
            slot21Id = await db.KhungGioMacDinhs.Where(k => k.CoSoId == multiFacility && k.GioBatDau == new TimeOnly(21, 0)).Select(k => k.Id).SingleAsync();

            for (int day = 1; day <= 7; day++)
            {
                await facSvc.AddPrice(owner, new PriceForm { FacilityId = multiFacility, CourtId = multiCourt, SlotId = slot18Id, Weekday = day, Price = 123456.78m, Deposit = 50000.25m, From = today.AddDays(-30) });
                foreach (var sid in new[] { slot19Id, slot20Id, slot21Id })
                    await facSvc.AddPrice(owner, new PriceForm { FacilityId = multiFacility, CourtId = multiCourt, SlotId = sid, Weekday = day, Price = 100000m, Deposit = 40000m, From = today.AddDays(-30) });
            }

            await facSvc.AddPolicy(owner, new PolicyForm
            {
                FacilityId = multiFacility,
                Name = "Chính sách Multi-Slot",
                AllowChange = true,
                From = today,
                Fees = [new() { From = 0, Until = 24, CancelPercent = 50, ChangePercent = 20 }, new() { From = 24, CancelPercent = 0, ChangePercent = 0 }]
            });

            var rentalSvc = new RentalService(db, new AccessService(db), new WalletService(db, new VietQrService(sepayOpts), TimeProvider.System, sepayOpts));
            hourlySvcId = await rentalSvc.SaveServiceAsync(owner, new FacilityServiceForm
            {
                FacilityId = multiFacility,
                TenDichVu = "Đèn chiếu sáng / HLV theo giờ",
                LoaiDichVu = "DICH_VU",
                HinhThucTinh = "THEO_GIO",
                DonGia = 20000m,
                DonViTinh = "Giờ",
                ConHang = true,
                DangKinhDoanh = true
            });
        }

        var multiDate = today.AddDays(95);
        long multiOrderId = 0;
        await using (var db = new QuanLySanBaiContext(options))
        {
            var walletSvc = new WalletService(db, new VietQrService(sepayOpts), TimeProvider.System, sepayOpts);
            var rentalSvc = new RentalService(db, new AccessService(db), walletSvc);
            var bookingSvc = new BookingService(db, bookingOpts, rentals: rentalSvc);

            await Reject(() => bookingSvc.Book(customer, new BookingForm
            {
                CourtId = multiCourt,
                Date = multiDate,
                SlotIds = [slot18Id, slot20Id]
            }), "MultiSlot: Non-contiguous slots rejected");

            multiOrderId = await bookingSvc.Book(customer, new BookingForm
            {
                CourtId = multiCourt,
                Date = multiDate,
                SlotIds = [slot18Id, slot19Id],
                Services = [new OrderServiceSelection { ServiceId = hourlySvcId, Quantity = 1 }]
            });

            var order = await db.DonDatSans.Include(d => d.ChiTietDatSans).AsNoTracking().SingleAsync(d => d.Id == multiOrderId);
            Check(order.ChiTietDatSans.Count == 2
                && order.TongTienSan == 223456.78m
                && order.TongTienDichVu == 40000m
                && order.TienCocYeuCau == 90000.25m,
                "MultiSlot: Contiguous 2-slot booking stores 2 details, combined totals, and 2h hourly service");

            var reschedSvc = new RescheduleService(db, new AccessService(db), walletSvc);
            var opts = await reschedSvc.GetRescheduleOptions(customer, multiOrderId, multiDate);
            var shiftedRun = opts.AvailableSlots.FirstOrDefault(o => o.SlotIds.SequenceEqual([slot19Id, slot20Id]));
            Check(shiftedRun is not null, "MultiSlot: Reschedule options surface overlapping contiguous 2-slot run");

            await reschedSvc.ExecuteReschedule(customer, new RescheduleForm
            {
                OrderId = multiOrderId,
                Version = Convert.ToBase64String(order.RowVersion),
                NewCourtId = multiCourt,
                NewSlotId = slot19Id,
                NewSlotIds = [slot19Id, slot20Id],
                NewDate = multiDate,
                PayExtraByWallet = true
            });

            var afterResched = await db.DonDatSans.Include(d => d.ChiTietDatSans).AsNoTracking().SingleAsync(d => d.Id == multiOrderId);
            var activeResched = OrderFinance.ActiveSlotsOrdered(afterResched.ChiTietDatSans);
            Check(activeResched.Count == 2 && activeResched[0].KhungGioId == slot19Id && activeResched[1].KhungGioId == slot20Id && afterResched.TongTienSan == 200000m,
                "MultiSlot: Overlapping contiguous 2-slot reschedule succeeds atomically");

            await walletSvc.PayBookingWithWallet(customer, new PayWalletForm
            {
                OrderId = multiOrderId,
                Purpose = "BO_SUNG",
                Key = "Q03-MULTI-PAY-" + multiOrderId,
                Version = Convert.ToBase64String(afterResched.RowVersion)
            });

            var confirmed = await db.DonDatSans.Include(d => d.ChiTietDatSans).AsNoTracking().SingleAsync(d => d.Id == multiOrderId);
            Check(confirmed.TrangThai == "DA_XAC_NHAN" && confirmed.ChiTietDatSans.Count(c => c.TrangThaiSlot == "DA_XAC_NHAN") == 2,
                "MultiSlot: Full payment confirms all contiguous slots");
        }

        await using (var db = new QuanLySanBaiContext(options))
        {
            var checkInClock = new FixedTimeProvider(multiDate.ToDateTime(new TimeOnly(19, 5)));
            var opSvc = new OperationService(db, new AccessService(db), checkInClock, opOpts);
            var ord = await db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == multiOrderId);
            await opSvc.CheckIn(owner, new OrderActionForm { Id = multiOrderId, Code = ord.MaQrCheckin, Version = Convert.ToBase64String(ord.RowVersion) });

            var afterCheckIn = await db.DonDatSans.Include(d => d.ChiTietDatSans).AsNoTracking().SingleAsync(d => d.Id == multiOrderId);
            Check(afterCheckIn.TrangThai == "DANG_SU_DUNG" && afterCheckIn.ChiTietDatSans.Count(c => c.TrangThaiSlot == "DA_CHECK_IN") == 2,
                "MultiSlot: Single QR check-in marks all active slots DA_CHECK_IN");
        }

        await using (var db = new QuanLySanBaiContext(options))
        {
            var midClock = new FixedTimeProvider(multiDate.ToDateTime(new TimeOnly(20, 10)));
            var opMid = new OperationService(db, new AccessService(db), midClock, opOpts);
            var ord = await db.DonDatSans.AsNoTracking().SingleAsync(d => d.Id == multiOrderId);
            await Reject(() => opMid.Complete(owner, new OrderActionForm { Id = multiOrderId, Version = Convert.ToBase64String(ord.RowVersion) }),
                "MultiSlot: Cannot complete order before last contiguous slot ends");

            var endClock = new FixedTimeProvider(multiDate.ToDateTime(new TimeOnly(21, 10)));
            var opEnd = new OperationService(db, new AccessService(db), endClock, opOpts);
            await opEnd.Complete(owner, new OrderActionForm { Id = multiOrderId, Version = Convert.ToBase64String(ord.RowVersion) });

            var completed = await db.DonDatSans.Include(d => d.ChiTietDatSans).AsNoTracking().SingleAsync(d => d.Id == multiOrderId);
            Check(completed.TrangThai == "HOAN_THANH" && completed.ChiTietDatSans.Count(c => c.TrangThaiSlot == "HOAN_THANH") == 2,
                "MultiSlot: Complete after last slot finishes transitions all slots to HOAN_THANH");

            var recoveredCust = await db.NguoiDungs.AsNoTracking().SingleAsync(u => u.Id == customer);
            Check(recoveredCust.DiemUyTin == 92,
                "Reputation: Valid completed order automatically recovers +2 reputation (90 -> 92)");
        }

        // =========================================================================
        // 8. Admin Reputation Adjustment & Validation
        // =========================================================================
        await using (var db = new QuanLySanBaiContext(options))
        {
            var notifSvc = new NotificationService(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<NotificationService>.Instance);
            var adminMgmt = new QuanLySanBai.Areas.Admin.Controllers.ManagementController(db, notifications: notifSvc)
            {
                TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(
                    new Microsoft.AspNetCore.Http.DefaultHttpContext(),
                    new StubTempDataProvider())
            };

            await adminMgmt.UpdateReputation(customer, 120, "Vượt giới hạn");
            await adminMgmt.UpdateReputation(customer, 100, "   ");
            var unchanged = await db.NguoiDungs.AsNoTracking().SingleAsync(u => u.Id == customer);
            Check(unchanged.DiemUyTin == 92,
                "Reputation: Admin UpdateReputation rejects out-of-range score and empty reason");

            await adminMgmt.UpdateReputation(customer, 100, "Xác minh sự cố khách quan, hoàn điểm");
            var restored = await db.NguoiDungs.AsNoTracking().SingleAsync(u => u.Id == customer);
            Check(restored.DiemUyTin == 100,
                "Reputation: Admin restores customer reputation to 100/100");

            await adminMgmt.UpdateReputation(customer, 85, "Vi phạm nội quy sân");
            var deducted = await db.NguoiDungs.AsNoTracking().SingleAsync(u => u.Id == customer);
            var adminViolation = await db.NhatKyViPhams.AsNoTracking()
                .SingleOrDefaultAsync(v => v.NguoiDungId == customer && v.LoaiViPham == "ADMIN_DIEU_CHINH");
            Check(deducted.DiemUyTin == 85 && adminViolation is not null && adminViolation.DiemUyTinBiTru == 15,
                "Reputation: Admin deduction updates score to 85 and logs ADMIN_DIEU_CHINH (-15)");
        }

        return count;
    }

    private sealed class StubTempDataProvider : Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(Microsoft.AspNetCore.Http.HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(Microsoft.AspNetCore.Http.HttpContext context, IDictionary<string, object> values) { }
    }
}
