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

    public static string WebhookStatus(string? s) => s switch
    {
        "HOP_LE_DA_XU_LY" => "Hợp lệ — Đã xử lý",
        "THUA_TIEN_DA_XU_LY" => "Thừa tiền — Đã cộng ví",
        "TRUNG_LAP" => "Trùng lặp — Bỏ qua",
        "SAI_CHU_KY" => "Sai API Key",
        "SAI_TAI_KHOAN" => "Sai tài khoản nhận",
        "BO_QUA_TIEN_RA" => "Bỏ qua chuyển ra",
        "KHONG_TIM_THAY_MA" => "Không khớp mã thanh toán",
        "LOI_XU_LY" => "Lỗi xử lý",
        _ => s ?? "-"
    };
}
