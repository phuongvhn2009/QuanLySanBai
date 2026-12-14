# Cụm Kiểm thử Mở rộng & Bàn giao Nghiệm thu (`Q03–Q05`)

Cập nhật: 2026-12-14 (Asia/Saigon).

---

## 1. `Q03` — Hồi quy chức năng mở rộng (`tests/Cluster4Checks`)

Đã bổ sung [ExtendedRegressionChecks.cs](../tests/Cluster4Checks/ExtendedRegressionChecks.cs) và tích hợp trực tiếp vào runner [Program.cs](../tests/Cluster4Checks/Program.cs) chạy trên database tạm SQL Server `DESKTOP-DRNQBST`:

- **Build**: `dotnet build tests/Cluster4Checks/Cluster4Checks.csproj -c Release -o .artifacts/checks` → **0 Warning(s), 0 Error(s)**.
- **Kết quả chạy toàn bộ**: **`ALL 391 CHECKS PASSED`** (tăng +36 assertions so với 355 trước đó), database tạm `QuanLySanBai_Cluster4Tests_2823b0cd952c4efaa4d3f66316db5c85` đã được dọn sạch.

Các nhóm mở rộng được kiểm chứng trong `ExtendedRegressionChecks.cs`:

- **`X01` (Dịch vụ & Đồ thuê + Cọc đồ)**: Tạo đồ thuê có tồn kho `2` và cọc `100.000 đ/cây`, kiểm tra tồn kho khả dụng giảm khi giữ chỗ, chặn đặt trùng giờ, thanh toán ví cập nhật `DA_THU`, check-in chuyển `DA_BAN_GIAO`, chặn hoàn tất nếu chưa xác nhận thu hồi, hoàn tất kèm trả đồ hoàn đủ `200.000 đ` cọc về ví (`DA_HOAN_VI`).
- **`X03` (Lịch đặt cố định)**: `PreviewAsync` phát hiện đúng `1/3` buổi trùng lịch; `CreateRecurringSeriesAsync` tạo `2` đơn hợp lệ và bỏ qua `1` buổi xung đột; `GenerateMissingSessionsAsync` chạy lại là idempotent (`0` bản ghi trùng); thanh toán cọc chuỗi qua ví & hủy chuỗi.
- **`X04` (Đánh giá cơ sở)**: Chặn đánh giá từ người không phải chủ đơn, chặn nội dung chứa từ cấm (`ProfanityFilter`), lưu đánh giá 5 sao và đồng bộ cache điểm cơ sở, chặn đánh giá trùng trên cùng đơn, chủ sân phản hồi và Admin ẩn đánh giá làm cache tự tính lại chính xác.
- **`X05` (Thông báo trong ứng dụng)**: Chống tạo trùng theo `KhoaChongLap`, chặn người khác đánh dấu đã đọc hộ, cập nhật bộ đếm chưa đọc sau khi đánh dấu đọc.
- **`G01–G04` (Ghép trận, Chia tiền & Elo)**: Tạo hồ sơ trình độ & phòng ghép, gán đội 1/2, đóng góp tiền sân qua ví tạo cặp bút toán `CHI_TRA` + `NAP` cân bằng trong `Dong_Gop_Phong`, hai đội xác nhận tỉ số cập nhật `Lich_Su_Elo` đúng 1 lần, chặn xác nhận lặp, kèm luồng khiếu nại tranh chấp và Admin phân xử `CONFIRM` đổi tỉ số/đội thắng.
- **Xử lý quá giờ không check-in (`VANG_MAT`, Phạt uy tín & Khóa/Mở khóa nợ)**: `BookingService.ProcessOverdueNoShowsAsync` tự chuyển slot quá giờ sang `VANG_MAT`, tự hủy phòng ghép đang tuyển trên slot đó, bỏ dịch vụ & cọc đồ chưa nhận (chỉ giữ phần tiền sân còn thiếu: `180.000 đ - 160.000 đ = 20.000 đ`), trừ `10` điểm uy tín và đặt `BiKhoaDatSan = true` chặn đặt mới (SQL error `51309`), sau đó thanh toán nốt qua ví tự đưa đơn về `HOAN_THANH`, mở khóa `BiKhoaDatSan = false` và cho phép đặt sân trở lại.

---

## 2. `Q04` — HTTPS, Cấu hình bí mật & Diễn tập Backup / Restore / Worker

1. **HTTPS & Chứng chỉ cục bộ**:
   - Kiểm tra `dotnet dev-certs https --check --verbose`: có chứng chỉ hợp lệ `CN=localhost` (`IsHttpsDevelopmentCertificate: true`, hạn `2026-09-25` → `2027-09-25`).
   - Diễn tập khởi chạy bản build `Release` trên `https://localhost:17443;http://localhost:17080`: probe TLS tới `https://localhost:17443/` trả **`HTTP 200 OK`**.
2. **Bí mật ở cấu hình riêng**:
   - Đã đồng bộ cấu hình `SePay` (`BankCode`, `BankName`, `AccountNumber`, `AccountName`, `WebhookApiKey`) tại `.local/secrets.json` (bị `.gitignore` bỏ qua) và `.NET User Secrets` (`1cfcc3b7-4488-40b8-a8cc-8253fa2e11f3`).
   - [Program.cs](../QuanLySanBai/Program.cs) nạp `.local/secrets.json` (`optional: true, reloadOnChange: true`) với `EnvironmentVariables` và `CommandLine` xếp sau để giữ quyền ưu tiên khi test/deploy.
3. **Backup & Restore**:
   - Tạo script tái sử dụng [tools/backup-db.ps1](../tools/backup-db.ps1) và [tools/restore-db.ps1](../tools/restore-db.ps1).
   - Diễn tập thực tế trên `DESKTOP-DRNQBST`:
     - Backup `QuanLySanBai` → `.artifacts/backup/QuanLySanBai_Q04_drill.bak` (`21.090.304 bytes`) kèm `RESTORE VERIFYONLY WITH CHECKSUM` hợp lệ.
     - Restore sang `QuanLySanBai_RestoreDrill` thành công; đối chiếu số lượng bảng và dữ liệu giữa `LIVE` và `RESTORED` khớp 100% (`50` bảng, `10` người dùng, `6` cơ sở, `17` đơn, `3` kỳ đối soát), sau đó dọn sạch database diễn tập.
4. **Tác vụ nền (`HoldExpiryWorker`) sau khởi động lại**:
   - Diễn tập với database tạm riêng và `Booking:ExpiryIntervalSeconds = 5`:
     - Lần chạy #1 (HTTPS): đơn giữ chỗ quá hạn `Q04-DRILL-1` tự động chuyển `HET_HAN`.
     - Dừng tiến trình và khởi động lại lần #2 trên cùng URL HTTPS (`HTTP 200 OK`): đơn giữ chỗ quá hạn `Q04-DRILL-2` tiếp tục tự động chuyển `HET_HAN`.

---

## 3. `Q05` — Hướng dẫn cài đặt, Dữ liệu thử & Giới hạn còn lại

- Đã cập nhật hướng dẫn cài đặt, chạy thử, backup/restore, chạy test và danh sách giới hạn tại [README.md](../README.md).
- Đã cập nhật bảng tài khoản và hướng dẫn kiểm thử đủ 4 vai trò (`ADMIN`, `CHU_SAN`, `NHAN_VIEN`, `KHACH_HANG`) tại [test-data/README.md](../test-data/README.md).
- **Giới hạn còn lại cần người dùng nắm khi nghiệm thu**:
  - SignalR chạy đơn instance (chưa có Redis backplane cho nhiều server).
  - Webhook SePay thật ở local cần public HTTPS tunnel; chưa có SMS/Email OTP gateway ngoài; chưa chạy load/stress test ở quy mô production.
