namespace QuanLySanBai.Services;

/// <summary>Maps internal database/enum codes to user-friendly Vietnamese labels.</summary>
public static class OrderLabels
{
    public static string Status(string s) => s switch
    {
        "CHO_THANH_TOAN" => "Chờ thanh toán",
        "DA_XAC_NHAN" => "Đã xác nhận",
        "DANG_SU_DUNG" => "Đang sử dụng",
        "HOAN_THANH" => "Hoàn thành",
        "DA_HUY" => "Đã hủy",
        "HET_HAN" => "Hết hạn",
        _ => s
    };

    public static string SlotStatus(string s) => s switch
    {
        "GIU_CHO" => "Đang giữ chỗ",
        "DA_XAC_NHAN" => "Đã xác nhận",
        "DA_CHECK_IN" => "Đã check-in",
        "HOAN_THANH" => "Hoàn thành",
        "DA_HUY" => "Đã hủy",
        "HET_HAN" => "Hết hạn",
        "DA_DOI" => "Đã đổi lịch",
        "VANG_MAT" => "Vắng mặt",
        _ => s
    };

    public static string PaymentMethod(string s) => s switch
    {
        "TIEN_MAT" => "Tiền mặt",
        "CHUYEN_KHOAN_TAI_QUAY" => "Chuyển khoản tại quầy",
        "VI" => "Ví điện tử",
        "CONG_THANH_TOAN" => "Chuyển khoản VietQR",
        _ => s
    };

    public static string PaymentPurpose(string s) => s switch
    {
        "COC" => "Tiền cọc",
        "THANH_TOAN" => "Thanh toán",
        "BO_SUNG" => "Thu bổ sung",
        _ => s
    };

    public static string CheckInMethod(string s) => s switch
    {
        "QR" => "Quét QR",
        "THU_CONG" => "Thủ công",
        _ => s
    };

    public static string TransactionStatus(string s) => s switch
    {
        "KHOI_TAO" => "Chờ xử lý",
        "CHO_DUYET" => "Chờ duyệt",
        "DANG_XU_LY" => "Đang xử lý",
        "THANH_CONG" => "Thành công",
        "THAT_BAI" => "Thất bại",
        "TU_CHOI" => "Từ chối",
        "DA_HUY" => "Đã hủy",
        "HET_HAN" => "Hết hạn",
        _ => s
    };

    public static string WalletStatus(string s) => s switch
    {
        "HOAT_DONG" => "Đang hoạt động",
        "BI_KHOA" => "Đang bị khóa",
        _ => s
    };

    public static string WalletTxType(string s) => s switch
    {
        "NAP" => "Nạp tiền",
        "CHI_TRA" => "Thanh toán đơn",
        "HOAN" => "Hoàn tiền",
        "GIU_TIEN" => "Tạm giữ rút tiền",
        "GIAI_TOA" => "Giải tỏa tạm giữ",
        "RUT" => "Rút tiền",
        _ => s
    };

    public static string WebhookDirection(string? d) => d?.ToLowerInvariant() switch
    {
        "in" => "Tiền vào",
        "out" => "Tiền ra",
        _ => d ?? "-"
    };

    public static string VoucherUsageStatus(string? s) => s switch
    {
        "GIU_CHO" => "Đang giữ chỗ",
        "DA_AP_DUNG" => "Đã sử dụng",
        "DA_GIAI_TOA" => "Đã hoàn trả",
        _ => s ?? "-"
    };

    public static string VoucherIssuer(string? s) => s switch
    {
        "TOAN_SAN" => "Toàn sàn",
        "CO_SO" => "Cơ sở",
        _ => s ?? "-"
    };

    public static string VoucherSponsor(string? s) => s switch
    {
        "SAN" => "Sân bãi tài trợ",
        "CO_SO" => "Cơ sở tài trợ",
        _ => s ?? "-"
    };

    public static string WebhookStatus(string? s) => s switch
    {
        "HOP_LE_DA_XU_LY" => "Hợp lệ — Đã xử lý",
        "DA_XU_LY" => "Đã xử lý",
        "THUA_TIEN_DA_XU_LY" => "Thừa tiền — Đã cộng ví",
        "THIEU_TIEN" => "Chuyển thiếu tiền",
        "DON_DA_HUY" => "Đơn đã hủy",
        "DON_DA_THANH_TOAN" => "Đơn đã thanh toán đủ",
        "TRUNG_LAP" => "Trùng lặp — Bỏ qua",
        "SAI_CHU_KY" => "Sai API Key",
        "SAI_TAI_KHOAN" => "Sai tài khoản nhận",
        "BO_QUA_TIEN_RA" => "Bỏ qua chuyển ra",
        "CHUYEN_KHOAN_RA" => "Chuyển khoản ra (bỏ qua)",
        "KHONG_TIM_THAY_MA" => "Không khớp mã thanh toán",
        "KHONG_HOP_MA" => "Không hợp mã đơn",
        "HET_HAN_HOAC_DA_HUY" => "Đơn hết hạn hoặc đã hủy",
        "SAI_NGUOI_DUNG_VI" => "Không xác định được ví người dùng",
        "LOI_XU_LY" => "Lỗi xử lý",
        _ => s ?? "-"
    };

    public static string NotificationType(string? type) => type switch
    {
        "DAT_SAN" => "Đặt sân",
        "XAC_NHAN" => "Xác nhận",
        "HUY_DON" => "Hủy đơn",
        "DOI_LICH" => "Đổi lịch",
        "CHECK_IN" => "Check-in",
        "HOAN_TAT" => "Hoàn tất",
        "DANH_GIA" => "Đánh giá",
        "HE_THONG" => "Hệ thống",
        _ => "Thông báo"
    };

    public static string ServiceType(string? s) => s?.ToUpperInvariant() switch
    {
        "DO_THUE" => "Đồ thuê",
        "DICH_VU" => "Dịch vụ / Đồ dùng",
        _ => s ?? "-"
    };

    public static string ServicePricingMode(string? s) => s?.ToUpperInvariant() switch
    {
        "THEO_GIO" => "Theo giờ",
        "THEO_LUOT" => "Theo lượt",
        _ => s ?? "-"
    };

    public static string RentalReturnStatus(string? s) => s?.ToUpperInvariant() switch
    {
        "CHUA_BAN_GIAO" => "Chưa bàn giao",
        "DA_BAN_GIAO" => "Đã bàn giao",
        "DA_THU_HOI" => "Đã thu hồi",
        "HU_HONG_MAT" => "Hư hỏng / Mất",
        "KHONG_CAN_THU_HOI" => "Không thu hồi",
        _ => s ?? "-"
    };

    public static string RentalDepositStatus(string? s) => s?.ToUpperInvariant() switch
    {
        "KHONG_CO" => "Không có",
        "CHO_THU" => "Chờ thu cọc đồ",
        "DA_THU" => "Đã thu cọc đồ",
        "DA_HOAN_VI" => "Đã hoàn vào Ví",
        "DA_HOAN_TIEN_MAT" => "Đã hoàn tiền mặt",
        "DA_GIU_BOI_THUONG" => "Đã giữ bồi thường",
        _ => s ?? "-"
    };
}
