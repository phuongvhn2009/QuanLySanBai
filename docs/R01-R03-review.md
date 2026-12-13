# Cụm Báo cáo & Đối soát (R01–R03)

## Phạm vi đã triển khai

| Mã | Đã triển khai |
| --- | --- |
| R01 | Dashboard hoạt động & doanh thu tách bạch 3 nhóm: Giá trị đơn phát sinh (`TongGiaTriDon`, công nợ `v_CongNoDon`), Tiền thực thu (`Thanh_Toan_Don` thành công qua App vs Tại quầy), Hoàn tiền & Thực thu ròng (`Hoan_Tien` thành công). Lọc đúng theo cơ sở và khoảng thời gian; tính công suất theo công thức tường minh `(Tổng khung giờ đã đặt / Tổng khung giờ mở bán khả dụng đã trừ ngày nghỉ & lịch khóa bảo trì) × 100%` và đồng bộ bảng `Bao_Cao_Hieu_Suat_San`. |
| R02 | Quản lý `Cau_Hinh_Hoa_Hong` theo cơ sở và ngày hiệu lực (chặn chồng ngày khi đang bật; chặn sửa tỷ lệ/phí/ngày bắt đầu nếu đã phát sinh đối soát). Lập `Ky_Doi_Soat` (`DANG_LAP`) tổng hợp đơn `HOAN_THANH` / `DA_HUY` có thu tiền hoặc phí phạt; đảm bảo 1 đơn không vào 2 kỳ (`UX_Chi_Tiet_Doi_Soat_Don_don_dat_san_id`); chốt kỳ (`DA_CHOT`) đóng băng số liệu; chi trả qua ngân hàng hoặc cộng trực tiếp vào Ví chủ cơ sở (`DA_THANH_TOAN`). Kiểm tra quyền `XEM_DOI_SOAT` cho phía cơ sở và chỉ cho phép `ADMIN` thao tác lập/chốt/chi trả. |
| R03 | Hạch toán `Dieu_Chinh_Doi_Soat` cho các khoản hoàn tiền phát sinh sau chốt (tự động phát hiện và gợi ý khoản hoàn chưa điều chỉnh); bắt buộc liên kết tới `Chi_Tiet_Doi_Soat_Don` gốc thuộc kỳ đã chốt và chặn sửa trực tiếp kỳ đã chốt. Xuất báo cáo CSV UTF-8 có BOM (chống CSV Injection cho cột chữ) cho cả Dashboard và Kỳ đối soát, tổng cộng khớp chính xác số liệu hiển thị trên màn hình. |

## Thành phần mã nguồn chính

- ViewModels: `QuanLySanBai/ViewModels/ReportingModels.cs`
- Service nghiệp vụ & xuất CSV: `QuanLySanBai/Services/ReconciliationService.cs`
- Admin Area: `QuanLySanBai/Areas/Admin/Controllers/ReportsController.cs`, `Areas/Admin/Views/Reports/Index.cshtml`, `Areas/Admin/Views/Reports/Period.cshtml`
- CoSo Area (theo quyền `XEM_DOI_SOAT`): `QuanLySanBai/Areas/CoSo/Controllers/ReportsController.cs`, `Areas/CoSo/Views/Reports/Index.cshtml`, `Areas/CoSo/Views/Reports/Period.cshtml`
- Shared UI & Điều hướng: `Views/Shared/_ReportsDashboardPartial.cshtml`, `Views/Shared/_ReconciliationPeriodPartial.cshtml`, `Views/Shared/_AccountNav.cshtml`, `Areas/CoSo/Views/Home/Facilities.cshtml`, `Areas/Admin/Views/Home/Index.cshtml`
- Seeder: `QuanLySanBai/Services/DevelopmentSeeder.cs` (seed cấu hình hoa hồng mặc định 10% cho cơ sở Demo)

## Công thức & Quy tắc đối soát

- **Giá trị quyết toán từng đơn (`Chi_Tiet_Doi_Soat_Don.so_tien_quyet_toan`)**:
  `tien_khach_tra_app - tien_hoan_app + tro_gia_san_phai_tra_co_so - phi_hoa_hong_don` (khớp `CK_Chi_Tiet_Doi_Soat_Don_QuyetToan`).
- **Phí hoa hồng đơn**:
  Nếu `tong_tien_don + tro_gia_san_phai_tra_co_so > 0`: `Round((tong_tien_don + tro_gia_san_phai_tra_co_so) * ti_le_hoa_hong / 100, 2) + phi_co_dinh_moi_don`.
- **Thực chuyển kỳ (`Ky_Doi_Soat.so_tien_thuc_chuyen`)**:
  `SUM(so_tien_quyet_toan) + SUM(Dieu_Chinh_Doi_Soat.so_tien_dieu_chinh)`.
- **Khóa đồng thời**: Sử dụng `sp_getapplock` với tài nguyên `QLSB:DOI_SOAT` cho mọi thao tác ghi cấu hình hoa hồng, lập/tính lại/chốt/chi trả kỳ và hạch toán điều chỉnh.

## Xác minh tự động

- Bộ kiểm thử: `tests/Cluster4Checks/ReconciliationChecks.cs` (chạy cùng toàn bộ suite `Cluster4Checks` trên database tạm sạch ở instance `DESKTOP-DRNQBST`).
- Kết quả sau sửa cuối: `0 Warning(s), 0 Error(s)`, **355/355 assertions đạt (100%)**, bao gồm kiểm thử công thức tách tiền/công suất `R01`, cấu hình hoa hồng + đóng băng chốt kỳ + chi trả ví + phân quyền HTTP `XEM_DOI_SOAT` `R02`, điều chỉnh sau hoàn + xuất CSV khớp số liệu màn hình `R03`.
