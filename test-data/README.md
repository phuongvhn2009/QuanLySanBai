# Dữ liệu mẫu & Hướng dẫn thử nghiệm theo vai trò

## 1. Tài khoản demo

Chạy `--seed-demo` sinh tối thiểu 3 tài khoản gốc (và bộ dữ liệu showcase đầy đủ có thêm nhân viên, chủ sân 2 và 3 khách hàng). Mật khẩu từng tài khoản trên máy local nằm tại `.local/demo-accounts.txt` hoặc `test-data/demo-accounts.local.txt` (cả hai đều đã được `.gitignore` bỏ qua).

| Vai trò | Số điện thoại mặc định | Email | Màn hình & Chức năng chính |
| --- | --- | --- | --- |
| **Admin** (`ADMIN`) | `0991111101` | `admin@qlsb.example.test` | `/Admin`: duyệt cơ sở, quản lý voucher sàn, duyệt rút tiền & log Webhook, xử lý tranh chấp Elo (`/Admin/MatchDisputes`), báo cáo & chốt/chi trả đối soát (`/Admin/Reports`) |
| **Chủ sân** (`CHU_SAN`) | `0991111102` | `owner@qlsb.example.test` | `/CoSo`: quản lý cơ sở/sân/bảng giá/ảnh sân, dịch vụ & đồ thuê, voucher cơ sở, nhân viên & phân quyền, trả lời đánh giá, báo cáo doanh thu & kỳ đối soát (`/CoSo/Reports`) |
| **Nhân viên quầy** (`NHAN_VIEN`) | `0991111104` (nếu đã nạp showcase) | `staff@qlsb.example.test` | `/CoSo/Orders`: xem lịch đặt theo ngày, tạo đơn tại quầy, thu tiền mặt/chuyển khoản (tính tiền thừa), quét QR hoặc check-in thủ công, thu hồi đồ thuê & kết thúc ca (phụ thuộc quyền được Chủ sân cấp) |
| **Khách hàng** (`KHACH_HANG`) | `0991111103` | `customer@qlsb.example.test` | `/Courts`, `/Bookings`, `/LichCoDinh`, `/Wallet`, `/Matchmaking`, `/ThongBao`: tìm sân 2 chế độ, đặt sân + dịch vụ/voucher, thanh toán Ví/VietQR, đặt lịch cố định, ghép trận & xác nhận Elo, đánh giá cơ sở, thanh toán nợ quá giờ vắng mặt |

> Có thể đăng nhập bằng **số điện thoại** hoặc **email**. Dùng cửa sổ ẩn danh hoặc trình duyệt riêng cho từng vai trò để tránh ghi đè cookie phiên đăng nhập.

---

## 2. Cơ sở và sân mẫu tối thiểu (`--seed-demo`)

- Cơ sở Demo tại TP. Hồ Chí Minh, đã duyệt và đang hoạt động.
- Sân demo 1, môn cầu lông, sức chứa 4 người.
- Giờ mở cửa `06:00–24:00`; khung đặt mặc định `18:00–19:00` và `23:00–24:00`; giá `150.000 đ` / cọc `50.000 đ` đủ 7 ngày trong tuần.
- Giữ chỗ mặc định `10` phút; tác vụ nền `HoldExpiryWorker` chạy định kỳ mỗi `30` giây (`Booking:ExpiryIntervalSeconds`) để giải phóng giữ chỗ hết hạn và xử lý đơn quá giờ không check-in (`VANG_MAT`).

---

## 3. Lưu ý khi kiểm thử & tạo lại dữ liệu

1. Xem checklist kịch bản chi tiết trong `test-scenarios.csv` và báo cáo nghiệm thu mới nhất tại [docs/Q03-Q05-review.md](../docs/Q03-Q05-review.md).
2. Muốn thử phân quyền nhân viên trên DB tối thiểu: đăng ký tài khoản khách mới → đăng nhập Chủ sân → **Quản lý cơ sở → Quản lý nhân viên** → thêm số điện thoại vừa đăng ký và cấp/thu từng quyền (`XEM_LICH`, `TAO_DON`, `THU_TIEN`, `CHECK_IN`, `XEM_DOI_SOAT`...).
3. Tạo lại seed trên database mới:
   ```powershell
   dotnet build QuanLySanBai/QuanLySanBai.csproj -o .artifacts/local
   dotnet .artifacts/local/QuanLySanBai.dll --contentRoot "$PWD/QuanLySanBai" --environment Development --seed-demo
   ```
   Seed chỉ chạy ở môi trường `Development`, không ghi đè mật khẩu nếu tài khoản demo đã tồn tại.
4. Bộ kiểm thử hồi quy tự động đầy đủ nằm ở `tests/Cluster4Checks` và tự tạo/dọn database tạm riêng; không ghi dữ liệu test vào database đang dùng.
