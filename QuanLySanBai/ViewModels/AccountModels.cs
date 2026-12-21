using System.ComponentModel.DataAnnotations;
namespace QuanLySanBai.ViewModels;

public class ProfileModel
{
    public const string GmailPattern = @"^[a-zA-Z0-9]+([._%+-][a-zA-Z0-9]+)*@gmail\.com$";
    public const string GmailErrorMessage = "Vui lòng nhập địa chỉ Gmail hợp lệ (example@gmail.com)";

    [Required(ErrorMessage = "Vui lòng nhập họ và tên."), StringLength(100, ErrorMessage = "Họ và tên tối đa 100 ký tự."), Display(Name = "Họ và tên")] public string HoVaTen { get; set; } = "";
    [Required(ErrorMessage = "Vui lòng nhập số điện thoại."), RegularExpression(@"^0[0-9]{9}$", ErrorMessage = "Số điện thoại gồm 10 chữ số, bắt đầu bằng 0."), Display(Name = "Số điện thoại")] public string SoDienThoai { get; set; } = "";
    [Required(ErrorMessage = GmailErrorMessage), RegularExpression(GmailPattern, ErrorMessage = GmailErrorMessage), StringLength(255, ErrorMessage = "Email tối đa 255 ký tự."), Display(Name = "Email (Gmail)")] public string? Email { get; set; }
}
public class RegisterModel : ProfileModel
{
    [Required(ErrorMessage = "Vui lòng nhập mật khẩu."), StringLength(128, MinimumLength = 8, ErrorMessage = "Mật khẩu phải từ 8 đến 128 ký tự."), DataType(DataType.Password), Display(Name = "Mật khẩu")] public string Password { get; set; } = "";
    [Required(ErrorMessage = "Vui lòng xác nhận mật khẩu."), Compare(nameof(Password), ErrorMessage = "Mật khẩu xác nhận không khớp."), DataType(DataType.Password), Display(Name = "Xác nhận mật khẩu")] public string ConfirmPassword { get; set; } = "";
}
public class LoginModel
{
    [Required(ErrorMessage = "Vui lòng nhập số điện thoại hoặc email."), Display(Name = "Số điện thoại hoặc email")] public string Login { get; set; } = "";
    [Required(ErrorMessage = "Vui lòng nhập mật khẩu."), DataType(DataType.Password), Display(Name = "Mật khẩu")] public string Password { get; set; } = "";
    [Display(Name = "Ghi nhớ đăng nhập")] public bool RememberMe { get; set; }
    public string? ReturnUrl { get; set; }
}
public class CompleteGoogleRegistrationModel
{
    public string Email { get; set; } = "";
    public string? PictureUrl { get; set; }
    [Required(ErrorMessage = "Vui lòng nhập họ và tên."), StringLength(100, ErrorMessage = "Họ và tên tối đa 100 ký tự."), Display(Name = "Họ và tên")] public string HoVaTen { get; set; } = "";
    [Required(ErrorMessage = "Vui lòng nhập số điện thoại."), RegularExpression(@"^0[0-9]{9}$", ErrorMessage = "Số điện thoại gồm 10 chữ số, bắt đầu bằng 0."), Display(Name = "Số điện thoại")] public string SoDienThoai { get; set; } = "";
    public string? ReturnUrl { get; set; }
}
public class ForgotPasswordModel
{
    [Required(ErrorMessage = "Vui lòng nhập email Gmail hoặc số điện thoại."), Display(Name = "Email (Gmail) hoặc số điện thoại")] public string Identifier { get; set; } = "";
}
public class ResetPasswordModel
{
    [Required(ErrorMessage = "Vui lòng nhập địa chỉ email Gmail."), Display(Name = "Email (Gmail)")] public string Email { get; set; } = "";
    [Required(ErrorMessage = "Vui lòng nhập mã xác nhận 6 số."), RegularExpression(@"^[0-9]{6}$", ErrorMessage = "Mã xác nhận gồm đúng 6 chữ số."), Display(Name = "Mã xác nhận (OTP)")] public string OtpCode { get; set; } = "";
    [Required(ErrorMessage = "Vui lòng nhập mật khẩu mới."), StringLength(128, MinimumLength = 8, ErrorMessage = "Mật khẩu phải từ 8 đến 128 ký tự."), DataType(DataType.Password), Display(Name = "Mật khẩu mới")] public string NewPassword { get; set; } = "";
    [Required(ErrorMessage = "Vui lòng xác nhận mật khẩu mới."), Compare(nameof(NewPassword), ErrorMessage = "Mật khẩu xác nhận không khớp."), DataType(DataType.Password), Display(Name = "Xác nhận mật khẩu mới")] public string ConfirmPassword { get; set; } = "";
}
public class BugReportModel
{
    [Required(ErrorMessage = "Vui lòng nhập họ và tên."), StringLength(100, ErrorMessage = "Họ và tên tối đa 100 ký tự."), Display(Name = "Họ và tên")] public string HoVaTen { get; set; } = "";
    [StringLength(150, ErrorMessage = "Thông tin liên hệ tối đa 150 ký tự."), Display(Name = "SĐT hoặc Email liên hệ")] public string? LienHe { get; set; }
    [Required(ErrorMessage = "Vui lòng chọn nhóm vấn đề."), StringLength(50), Display(Name = "Loại vấn đề")] public string DanhMuc { get; set; } = "Lỗi kỹ thuật";
    [Required(ErrorMessage = "Vui lòng nhập tiêu đề."), StringLength(150, ErrorMessage = "Tiêu đề tối đa 150 ký tự."), Display(Name = "Tiêu đề")] public string TieuDe { get; set; } = "";
    [Required(ErrorMessage = "Vui lòng mô tả chi tiết."), StringLength(1500, ErrorMessage = "Mô tả tối đa 1500 ký tự."), Display(Name = "Mô tả chi tiết")] public string NoiDung { get; set; } = "";
}
