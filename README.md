# Quản lý Sân Bãi (QuanLySanBai)

Ứng dụng web quản lý cơ sở thể thao, cấu hình sân/bảng giá, đặt sân trực tuyến & tại quầy, thanh toán VietQR/SePay/Ví, ghép trận Elo và báo cáo đối soát, xây dựng bằng **ASP.NET Core MVC (.NET 10)** + **SQL Server**.

---

## 1. Yêu cầu môi trường

- **.NET SDK**: `.NET 10.0` (`dotnet --version`)
- **Cơ sở dữ liệu**: SQL Server (Express / Developer / LocalDB) kèm công cụ dòng lệnh `sqlcmd`

---

## 2. Cài đặt cơ sở dữ liệu lần đầu

1. Chạy script khởi tạo schema và danh mục gốc tại [Data/QuanLySanBai_SQLServer.sql](Data/QuanLySanBai_SQLServer.sql).
2. Chạy lần lượt các script cập nhật theo thứ tự trong `Data/Updates/`:
   - `001_OrderRowVersion.sql` (nếu cài bản cũ trước đó; bản schema mới đã có sẵn `row_version`)
   - `002_Cluster7_PaymentWebhook.sql`
   - `003_CourtImages.sql`
   - `004_ThongBao_Realtime.sql`
   - `005_LichDatCoDinh.sql`
   - `006_DanhGia.sql`
   - `007_DichVu.sql`
   - `008_Voucher.sql`
   - `009_ClusterG_MatchmakingElo.sql`

> **Lưu ý:** Không chạy lại script khởi tạo schema lên database đã có dữ liệu thật.

---

## 3. Cấu hình cục bộ & Khóa bí mật (không commit lên Git)

1. **Chuỗi kết nối SQL Server**:
   - Trong [QuanLySanBai/appsettings.json](QuanLySanBai/appsettings.json), trỏ `ConnectionStrings:DefaultConnection` về instance trên máy bạn (ví dụ `Server=DESKTOP-DRNQBST;Database=QuanLySanBai;Trusted_Connection=True;TrustServerCertificate=True;` hoặc `User Secrets`).
   - Nếu sửa trực tiếp `appsettings.json`, **không commit** file này lên Git chung.
2. **Khóa bí mật VietQR / SePay**:
   - Ứng dụng tự động nạp `.local/secrets.json` (đã nằm trong `.gitignore`), hoặc đọc từ **.NET User Secrets** (`UserSecretsId`: `1cfcc3b7-4488-40b8-a8cc-8253fa2e11f3`) và biến môi trường.
   - Cấu trúc `.local/secrets.json`:
     ```json
     {
       "SePay": {
         "BankName": "MB Bank",
         "BankCode": "MBBank",
         "AccountNumber": "<SO_TAI_KHOAN>",
         "AccountName": "<TEN_CHU_TAI_KHOAN>",
         "WebhookApiKey": "<WEBHOOK_API_KEY>"
       }
     }
     ```
3. **Chứng chỉ HTTPS cục bộ**:
   ```powershell
   dotnet dev-certs https --trust
   ```

---

## 4. Tạo dữ liệu demo & Khởi chạy ứng dụng

1. **Tạo tài khoản & cơ sở demo (chỉ môi trường `Development`)**:
   ```powershell
   dotnet build QuanLySanBai/QuanLySanBai.csproj -o .artifacts/local
   dotnet .artifacts/local/QuanLySanBai.dll --contentRoot "$PWD/QuanLySanBai" --environment Development --seed-demo
   ```
   Mật khẩu ngẫu nhiên được ghi ra `.local/demo-accounts.txt` (không bị đẩy lên Git). Chi tiết vai trò và kịch bản thử xem tại [test-data/README.md](test-data/README.md).

2. **Chạy ứng dụng qua HTTPS / HTTP**:
   ```powershell
   dotnet run --project QuanLySanBai/QuanLySanBai.csproj --launch-profile https
   ```
   - HTTPS: `https://localhost:7237`
   - HTTP: `http://localhost:5073`

---

## 5. Sao lưu & Khôi phục dữ liệu (Backup / Restore)

- **Sao lưu database** (Copy-Only + Checksum + `RESTORE VERIFYONLY`):
  ```powershell
  pwsh -File tools/backup-db.ps1 -ServerInstance "DESKTOP-DRNQBST" -Database "QuanLySanBai" -OutputPath ".artifacts/backup/QuanLySanBai.bak"
  ```
- **Khôi phục thử nghiệm / phục hồi sự cố** (tự đọc `RESTORE FILELISTONLY` và `MOVE` sang thư mục dữ liệu của SQL Server):
  ```powershell
  pwsh -File tools/restore-db.ps1 -ServerInstance "DESKTOP-DRNQBST" -BackupPath ".artifacts/backup/QuanLySanBai.bak" -TargetDatabase "QuanLySanBai_RestoreDrill" -Replace
  ```

---

## 6. Chạy bộ kiểm thử hồi quy tự động (`Cluster4Checks`)

Runner tự tạo database tạm tên ngẫu nhiên, cài toàn bộ schema/updates, khởi chạy web server thật để test SQL + HTTP + CSRF + SignalR WebSocket rồi dọn sạch database tạm:

```powershell
$env:QLSB_TEST_MASTER = "Server=DESKTOP-DRNQBST;Database=master;Trusted_Connection=True;TrustServerCertificate=True;"
dotnet build tests/Cluster4Checks/Cluster4Checks.csproj -c Release -o .artifacts/checks
dotnet .artifacts/checks/Cluster4Checks.dll "$PWD"
```

---

## 7. Tài liệu & Giới hạn còn lại (Known Limitations)

- Tổng quan tài liệu kỹ thuật và nghiệm thu từng cụm: [docs/README.md](docs/README.md) và [docs/Q03-Q05-review.md](docs/Q03-Q05-review.md).
- **Giới hạn hiện tại cần lưu ý trước khi đưa lên production**:
  1. **SignalR chạy đơn node**: dùng in-memory hub (chưa cấu hình Redis backplane nếu scale nhiều server).
  2. **SePay Webhook thật ở môi trường local**: nhận callback ngân hàng thật yêu cầu public HTTPS endpoint (qua reverse proxy hoặc Cloudflare Tunnel); ở localhost sử dụng `WebhookService` / mock payload trong test hoặc tunnel tạm.
  3. **Chưa tích hợp cổng gửi SMS / Email OTP**: đăng ký và thông báo hoạt động qua tài khoản/mật khẩu và thông báo in-app (`Thong_Bao` + SignalR).
  4. **Chưa thực hiện load-test / benchmark chịu tải production** (các kiểm thử hiện xác nhận đúng đắn nghiệp vụ, chống trùng/đồng thời và bảo mật quyền).
  5. **Quy tắc check-in & vắng mặt**: mở check-in trước giờ chơi `15` phút (`Operations:CheckInEarlyMinutes`), tự động chuyển `VANG_MAT` và khóa đặt sân đến khi trả hết nợ sân khi quá giờ kết thúc khung mà chưa check-in (`HoldExpiryWorker`).
