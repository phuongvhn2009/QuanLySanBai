# Hệ thống Thiết kế Giao diện Sân Bãi (Phong cách Apple Minimalist)

Tài liệu quy chuẩn bảng màu, kiểu chữ và nguyên tắc sử dụng token cho toàn bộ ứng dụng **Sân Bãi** (`QuanLySanBai/wwwroot/css/site.css`, `_Layout.cshtml`, `_AccountNav.cshtml` và các view ASP.NET Core MVC + Bootstrap 5.3.3), học theo ngôn ngữ thiết kế tối giản của **Apple.com** (`#F5F5F7`, `#FFFFFF`, `#1D1D1F`, `#0071E3`).

## 1. Bảng token màu chủ đạo

| Vai trò | Token CSS | Mã màu | Phạm vi áp dụng |
|---|---|---|---|
| Nền trang sáng (*Apple Light Canvas*) | `--sb-bg` | `#F5F5F7` | Nền trang chính (`body`), footer sáng |
| Bề mặt thẻ / form | `--sb-surface` | `#FFFFFF` | Card, bảng, input, modal, dropdown |
| Bề mặt phụ | `--sb-surface-soft` | `#F5F5F7` | Header bảng, khung tóm tắt, chip mặc định |
| Viền phân tách mảnh | `--sb-border` | `#D2D2D7` | Viền card, input, nút phụ, phân cách |
| Than chì đậm (*Apple Graphite*) | `--sb-navy` | `#1D1D1F` | Chữ chính (`--sb-ink`), hero studio tối, trạng thái chọn chip/date-pill |
| Graphite nổi | `--sb-navy-2` | `#2C2C2E` | Nút `.btn-secondary`, gradient hero tối |
| Nền chọn nhạt | `--sb-navy-soft` | `#F0F0F5` | Nền mục đang chọn (`.sb-slot-row.is-selected`, `.choice-card.is-selected`) |
| Liên kết | `--sb-link` | `#0066CC` | Thẻ `<a>`, focus `:focus-visible`, `.btn-outline-primary` |
| Chữ bậc 2 / Chữ phụ | `--sb-ink-2` / `--sb-muted` | `#424245` / `#6E6E73` | Tiêu đề bảng, mô tả phụ, nhãn |
| Điểm nhấn (*Apple Blue*) | `--sb-accent` | `#0071E3` | Nút CTA chính `.btn-primary`, logo `.sb-brand-mark`, đồng hồ đếm ngược, focus ring |
| Apple Blue hover | `--sb-accent-hover` | `#0077ED` | Hover/active của `.btn-primary` |
| Apple Blue nhạt | `--sb-accent-soft` | `#E8F3FF` | Subtle primary (`--bs-primary-bg-subtle`) |

## 2. Đặc trưng phong cách Apple đã áp dụng

1. **Thanh điều hướng kính mờ (`rgba(22, 22, 23, .82)`)**: Sticky navbar sử dụng `backdrop-filter: saturate(180%) blur(20px)`, liên kết bo tròn nhẹ dạng pill, chiều cao gọn `58px`.
2. **Nút bấm Pill (`border-radius: 980px`)**: Nút CTA chính tô đầy `#0071E3` (`border-radius: 980px`), nút phụ viền mảnh `#D2D2D7` trên nền trắng hoặc viền `#0071E3` chữ `#0066CC`.
3. **Thẻ bo góc lớn & bóng khuếch tán nhẹ**: Card bo `18px–24px`, viền mảnh `rgba(0, 0, 0, .06)`, bóng nhẹ nhiều tầng thay cho viền dày.
4. **Phân cấp chữ hệ thống & `Be Vietnam Pro`**: Dùng `-apple-system, BlinkMacSystemFont, 'SF Pro Display' / 'SF Pro Text', 'Be Vietnam Pro'` với `letter-spacing: -0.025em` cho tiêu đề lớn và `tabular-nums` cho giá/KPI.
5. **Footer sáng tối giản**: Nền `#F5F5F7`, viền trên `#D2D2D7`, chữ phụ `#6E6E73` và tên thương hiệu `#1D1D1F`.

## 3. Màu ngữ nghĩa (Semantic Status)

| Ngữ nghĩa | Chữ / Viền | Nền nhạt | Ghi chú |
|---|---|---|---|
| **Lỗi / Vi phạm** | `--sb-danger` (`#BF1232`) | `--sb-danger-soft` (`#FEECEF`) | Lỗi, hủy, khóa nợ vắng mặt |
| **Thành công / Còn trống** | `--sb-success` (`#166534`) | `--sb-success-soft` (`#EAF8EE`) | Khung giờ trống, đã xác nhận, thanh toán đủ |
| **Chờ xử lý / Giữ chỗ** | `--sb-warning` (`#8A5300`) | `--sb-warning-soft` (`#FFF4DC`) | Chờ thanh toán, giữ chỗ (`--sb-warning-dot: #F59E0B`) |
| **Thông tin** | `--sb-navy` (`#1D1D1F`) | `--sb-navy-soft` (`#F0F0F5`) | `.sb-pill-info`, `.sb-info-banner` |

## 4. Kiểm tra tương phản WCAG 2.1 AA (tối thiểu 4.5:1)

- `#FFFFFF` trên `#0071E3` (`--sb-accent`): **4.78:1** (Đạt AA)
- `#1D1D1F` trên `#F5F5F7` (`--sb-ink` / `--sb-bg`): **15.49:1** (Đạt AAA)
- `#6E6E73` trên `#FFFFFF` (`--sb-muted` / `--sb-surface`): **5.07:1** (Đạt AA)
- `#6E6E73` trên `#F5F5F7` (`--sb-muted` / `--sb-bg`): **4.66:1** (Đạt AA)
- `#0066CC` trên `#FFFFFF` (`--sb-link` / `--sb-surface`): **5.57:1** (Đạt AA)
- `#F5F5F7` trên `#161617` (Navbar & Hero tối): **16.70:1** (Đạt AAA)
