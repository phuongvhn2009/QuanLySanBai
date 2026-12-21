using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using QuanLySanBai.Data;
using QuanLySanBai.Models.Entities;
using QuanLySanBai.Services;
using QuanLySanBai.ViewModels;

namespace QuanLySanBai.Controllers;

public class AccountController(QuanLySanBaiContext db, IPasswordHasher<NguoiDung> hasher) : Controller
{
    private static readonly Regex PhoneRegex = new(@"^0[0-9]{9}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex GmailRegex = new(ProfileModel.GmailPattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool IsValidGmail(string? email) =>
        !string.IsNullOrWhiteSpace(email) && email.Length <= 255 && GmailRegex.IsMatch(email.Trim().ToLowerInvariant());

    [HttpGet] public IActionResult Register() => View(new RegisterModel());
    [HttpPost] public async Task<IActionResult> Register(RegisterModel model)
    {
        Normalize(model);
        ValidateRegistration(model);
        await CheckDuplicates(model);
        if (!ModelState.IsValid) return View(model);
        var role = await db.VaiTros.SingleOrDefaultAsync(r => r.MaVaiTro == "KHACH_HANG");
        if (role is null) { ModelState.AddModelError("", "Chưa có danh mục vai trò khách hàng. Hãy liên hệ quản trị viên."); return View(model); }
        var user = new NguoiDung { HoVaTen = model.HoVaTen, SoDienThoai = model.SoDienThoai, Email = model.Email, TrangThai = true, NgayTao = VietnamTime.Now, NgayCapNhat = VietnamTime.Now };
        user.MatKhauHash = hasher.HashPassword(user, model.Password);
        user.NguoiDungVaiTros.Add(new NguoiDungVaiTro { VaiTroId = role.Id, NgayGan = VietnamTime.Now });
        db.NguoiDungs.Add(user);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException ex) when (IsDuplicate(ex)) { ModelState.AddModelError("", "Số điện thoại hoặc email đã được sử dụng."); return View(model); }
        TempData["SuccessMessage"] = "Đăng ký thành công. Bạn có thể đăng nhập.";
        return RedirectToAction(nameof(Login));
    }
    [HttpGet]
    public IActionResult Login(string? returnUrl = null, bool googleError = false, [FromServices] IConfiguration? config = null)
    {
        if (googleError)
            ModelState.AddModelError("", "Đăng nhập Google bị hủy hoặc không thành công. Vui lòng thử lại.");
        ViewBag.GoogleEnabled = config is not null
            && !string.IsNullOrWhiteSpace(config["Google:ClientId"])
            && !string.IsNullOrWhiteSpace(config["Google:ClientSecret"]);
        return View(new LoginModel { ReturnUrl = returnUrl });
    }

    [HttpGet]
    public IActionResult GoogleLogin(string? returnUrl, [FromServices] IConfiguration config)
    {
        var enabled = !string.IsNullOrWhiteSpace(config["Google:ClientId"])
            && !string.IsNullOrWhiteSpace(config["Google:ClientSecret"]);
        if (!enabled)
        {
            TempData["ErrorMessage"] = "Tính năng Đăng nhập bằng Google chưa được cấu hình ClientId/ClientSecret. Vui lòng thêm khóa Google vào .local/secrets.json.";
            return RedirectToAction(nameof(Login), new { returnUrl });
        }

        var props = new AuthenticationProperties
        {
            RedirectUri = Url.Action(nameof(GoogleCallback), new { returnUrl })
        };
        return Challenge(props, "Google");
    }

    [HttpGet]
    public async Task<IActionResult> GoogleCallback(string? returnUrl = null)
    {
        var ext = await HttpContext.AuthenticateAsync("External");
        if (!ext.Succeeded || ext.Principal is null)
        {
            await HttpContext.SignOutAsync("External");
            TempData["ErrorMessage"] = "Không thể xác minh tài khoản Google. Vui lòng thử lại.";
            return RedirectToAction(nameof(Login), new { returnUrl });
        }

        var rawEmail = ext.Principal.FindFirstValue(ClaimTypes.Email);
        var emailVerified = ext.Principal.FindFirstValue("email_verified");
        if (string.IsNullOrWhiteSpace(rawEmail) || string.Equals(emailVerified, "false", StringComparison.OrdinalIgnoreCase))
        {
            await HttpContext.SignOutAsync("External");
            TempData["ErrorMessage"] = "Tài khoản Google chưa xác minh địa chỉ email.";
            return RedirectToAction(nameof(Login), new { returnUrl });
        }

        var email = rawEmail.Trim().ToLowerInvariant();
        var user = await db.NguoiDungs
            .Include(u => u.NguoiDungVaiTros).ThenInclude(r => r.VaiTro)
            .SingleOrDefaultAsync(u => u.Email == email);

        if (user is not null)
        {
            await HttpContext.SignOutAsync("External");
            if (!user.TrangThai)
            {
                TempData["ErrorMessage"] = "Tài khoản này đã ngừng hoạt động.";
                return RedirectToAction(nameof(Login));
            }
            await HttpContext.SignInAsync(AccessService.Principal(user), new AuthenticationProperties { IsPersistent = true });
            return Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl!) : RedirectToAction("Index", "Home");
        }

        return RedirectToAction(nameof(CompleteGoogleRegistration), new { returnUrl });
    }

    [HttpGet]
    public async Task<IActionResult> CompleteGoogleRegistration(string? returnUrl = null)
    {
        var ext = await HttpContext.AuthenticateAsync("External");
        var rawEmail = ext.Principal?.FindFirstValue(ClaimTypes.Email);
        if (!ext.Succeeded || string.IsNullOrWhiteSpace(rawEmail))
        {
            await HttpContext.SignOutAsync("External");
            TempData["ErrorMessage"] = "Phiên xác minh Google đã hết hạn. Vui lòng đăng nhập lại bằng Google.";
            return RedirectToAction(nameof(Login), new { returnUrl });
        }

        var model = new CompleteGoogleRegistrationModel
        {
            Email = rawEmail.Trim().ToLowerInvariant(),
            HoVaTen = (ext.Principal?.FindFirstValue(ClaimTypes.Name) ?? "").Trim(),
            PictureUrl = ext.Principal?.FindFirstValue("picture"),
            ReturnUrl = returnUrl
        };
        return View(model);
    }

    [HttpPost]
    public async Task<IActionResult> CompleteGoogleRegistration(CompleteGoogleRegistrationModel model)
    {
        var ext = await HttpContext.AuthenticateAsync("External");
        var rawEmail = ext.Principal?.FindFirstValue(ClaimTypes.Email);
        if (!ext.Succeeded || string.IsNullOrWhiteSpace(rawEmail))
        {
            await HttpContext.SignOutAsync("External");
            TempData["ErrorMessage"] = "Phiên xác minh Google đã hết hạn. Vui lòng đăng nhập lại bằng Google.";
            return RedirectToAction(nameof(Login), new { returnUrl = model.ReturnUrl });
        }

        var verifiedEmail = rawEmail.Trim().ToLowerInvariant();
        var googlePic = ext.Principal?.FindFirstValue("picture");
        model.Email = verifiedEmail;
        model.PictureUrl = googlePic;
        model.HoVaTen = (model.HoVaTen ?? "").Trim();
        model.SoDienThoai = (model.SoDienThoai ?? "").Trim();

        if (!PhoneRegex.IsMatch(model.SoDienThoai))
        {
            ModelState.Remove(nameof(model.SoDienThoai));
            ModelState.AddModelError(nameof(model.SoDienThoai), "Số điện thoại gồm 10 chữ số, bắt đầu bằng 0.");
        }
        if (await db.NguoiDungs.AnyAsync(u => u.SoDienThoai == model.SoDienThoai))
        {
            ModelState.AddModelError(nameof(model.SoDienThoai), "Số điện thoại đã được đăng ký bởi tài khoản khác.");
        }

        var existingByEmail = await db.NguoiDungs
            .Include(u => u.NguoiDungVaiTros).ThenInclude(r => r.VaiTro)
            .SingleOrDefaultAsync(u => u.Email == verifiedEmail);
        if (existingByEmail is not null)
        {
            await HttpContext.SignOutAsync("External");
            if (!existingByEmail.TrangThai)
            {
                TempData["ErrorMessage"] = "Tài khoản này đã ngừng hoạt động.";
                return RedirectToAction(nameof(Login));
            }
            await HttpContext.SignInAsync(AccessService.Principal(existingByEmail), new AuthenticationProperties { IsPersistent = true });
            return Url.IsLocalUrl(model.ReturnUrl) ? LocalRedirect(model.ReturnUrl!) : RedirectToAction("Index", "Home");
        }

        if (!ModelState.IsValid) return View(model);

        var role = await db.VaiTros.SingleOrDefaultAsync(r => r.MaVaiTro == "KHACH_HANG");
        if (role is null)
        {
            ModelState.AddModelError("", "Chưa có danh mục vai trò khách hàng. Hãy liên hệ quản trị viên.");
            return View(model);
        }

        var randomPw = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) + "aA1!";
        var user = new NguoiDung
        {
            HoVaTen = model.HoVaTen,
            SoDienThoai = model.SoDienThoai,
            Email = verifiedEmail,
            AnhDaiDien = string.IsNullOrWhiteSpace(googlePic) ? null : googlePic,
            DiemUyTin = 100,
            TrangThai = true,
            NgayTao = VietnamTime.Now,
            NgayCapNhat = VietnamTime.Now
        };
        user.MatKhauHash = hasher.HashPassword(user, randomPw);
        user.NguoiDungVaiTros.Add(new NguoiDungVaiTro { VaiTroId = role.Id, NgayGan = VietnamTime.Now });
        db.NguoiDungs.Add(user);

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (IsDuplicate(ex))
        {
            ModelState.AddModelError("", "Số điện thoại hoặc email đã được sử dụng.");
            return View(model);
        }

        await HttpContext.SignOutAsync("External");
        var created = await db.NguoiDungs
            .Include(u => u.NguoiDungVaiTros).ThenInclude(r => r.VaiTro)
            .SingleAsync(u => u.Id == user.Id);
        await HttpContext.SignInAsync(AccessService.Principal(created), new AuthenticationProperties { IsPersistent = true });
        TempData["SuccessMessage"] = "Đăng ký tài khoản bằng Google thành công!";
        return Url.IsLocalUrl(model.ReturnUrl) ? LocalRedirect(model.ReturnUrl!) : RedirectToAction("Index", "Home");
    }

    [HttpGet]
    public IActionResult ForgotPassword() => View(new ForgotPasswordModel());

    [HttpPost]
    public async Task<IActionResult> ForgotPassword(
        ForgotPasswordModel model,
        [FromServices] IMemoryCache cache,
        [FromServices] EmailSenderService emailSender,
        [FromServices] IWebHostEnvironment env)
    {
        var identifier = (model.Identifier ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(identifier))
        {
            ModelState.AddModelError(nameof(model.Identifier), "Vui lòng nhập email Gmail hoặc số điện thoại.");
            return View(model);
        }

        var user = await db.NguoiDungs.AsNoTracking()
            .SingleOrDefaultAsync(u => u.TrangThai && (u.Email == identifier || u.SoDienThoai == identifier));

        if (user is not null && !string.IsNullOrWhiteSpace(user.Email))
        {
            var normEmail = user.Email.Trim().ToLowerInvariant();
            var cacheKey = $"pwd_reset:{normEmail}";
            var cooldownKey = $"pwd_reset_cd:{normEmail}";

            if (cache.TryGetValue(cooldownKey, out _))
            {
                TempData["ErrorMessage"] = "Bạn vừa yêu cầu mã xác nhận. Vui lòng đợi 60 giây trước khi gửi lại.";
                return RedirectToAction(nameof(ResetPassword), new { email = normEmail });
            }

            var otp = RandomNumberGenerator.GetInt32(100000, 1000000).ToString("D6");
            var otpHash = SHA256.HashData(Encoding.UTF8.GetBytes(otp));
            cache.Set(cacheKey, new OtpEntry(otpHash, DateTimeOffset.UtcNow.AddMinutes(10), 0), TimeSpan.FromMinutes(10));
            cache.Set(cooldownKey, true, TimeSpan.FromSeconds(60));

            var html = $@"<div style=""font-family:Arial,sans-serif;max-width:520px;margin:auto;padding:24px;border:1px solid #e5e7eb;border-radius:12px;"">
                <h2 style=""margin:0 0 12px;color:#1d1d1f;"">Đặt lại mật khẩu Sân Bãi</h2>
                <p style=""color:#515154;font-size:14px;"">Xin chào <strong>{System.Net.WebUtility.HtmlEncode(user.HoVaTen)}</strong>, mã xác nhận OTP 6 chữ số của bạn là:</p>
                <div style=""font-size:28px;font-weight:700;letter-spacing:6px;padding:12px 16px;background:#f5f5f7;border-radius:8px;text-align:center;color:#0071e3;"">{otp}</div>
                <p style=""color:#6e6e73;font-size:12px;margin-top:16px;"">Mã có hiệu lực trong 10 phút. Nếu bạn không yêu cầu đặt lại mật khẩu, hãy bỏ qua email này.</p>
            </div>";

            var sent = await emailSender.SendAsync(normEmail, "[Sân Bãi] Mã xác nhận đặt lại mật khẩu", html);
            if (sent)
            {
                TempData["SuccessMessage"] = $"Đã gửi mã xác nhận 6 số tới email {MaskEmail(normEmail)}. Mã có hiệu lực trong 10 phút.";
            }
            else if (env.IsDevelopment())
            {
                TempData["InfoMessage"] = $"[Chế độ Development — chưa cấu hình SMTP] Mã OTP của bạn là: {otp} (hiệu lực 10 phút).";
            }
            else
            {
                TempData["ErrorMessage"] = "Hệ thống email tạm thời chưa cấu hình. Vui lòng liên hệ quản trị viên tại mục Liên hệ & Báo lỗi.";
            }
            return RedirectToAction(nameof(ResetPassword), new { email = normEmail });
        }

        TempData["InfoMessage"] = "Nếu thông tin khớp với tài khoản đã đăng ký, mã xác nhận 6 số đã được gửi tới Gmail của bạn.";
        return RedirectToAction(nameof(ResetPassword));
    }

    [HttpGet]
    public IActionResult ResetPassword(string? email = null) => View(new ResetPasswordModel { Email = (email ?? "").Trim().ToLowerInvariant() });

    [HttpPost]
    public async Task<IActionResult> ResetPassword(ResetPasswordModel model, [FromServices] IMemoryCache cache)
    {
        var normEmail = (model.Email ?? "").Trim().ToLowerInvariant();
        model.Email = normEmail;
        model.OtpCode = (model.OtpCode ?? "").Trim();

        if (!ModelState.IsValid) return View(model);

        var cacheKey = $"pwd_reset:{normEmail}";
        if (!cache.TryGetValue(cacheKey, out OtpEntry? entry) || entry is null || entry.ExpiresAt < DateTimeOffset.UtcNow)
        {
            ModelState.AddModelError(nameof(model.OtpCode), "Mã xác nhận không tồn tại hoặc đã hết hạn. Vui lòng yêu cầu mã mới.");
            return View(model);
        }

        if (entry.Attempts >= 5)
        {
            cache.Remove(cacheKey);
            ModelState.AddModelError(nameof(model.OtpCode), "Bạn đã nhập sai quá 5 lần. Vui lòng yêu cầu mã mới.");
            return View(model);
        }

        var inputHash = SHA256.HashData(Encoding.UTF8.GetBytes(model.OtpCode));
        if (!CryptographicOperations.FixedTimeEquals(inputHash, entry.Hash))
        {
            cache.Set(cacheKey, entry with { Attempts = entry.Attempts + 1 }, entry.ExpiresAt);
            ModelState.AddModelError(nameof(model.OtpCode), $"Mã xác nhận không đúng (còn {Math.Max(0, 4 - entry.Attempts)} lần thử).");
            return View(model);
        }

        var user = await db.NguoiDungs.SingleOrDefaultAsync(u => u.TrangThai && u.Email == normEmail);
        if (user is null)
        {
            cache.Remove(cacheKey);
            ModelState.AddModelError("", "Không tìm thấy tài khoản hợp lệ.");
            return View(model);
        }

        user.MatKhauHash = hasher.HashPassword(user, model.NewPassword);
        user.NgayCapNhat = VietnamTime.Now;
        await db.SaveChangesAsync();
        cache.Remove(cacheKey);
        cache.Remove($"pwd_reset_cd:{normEmail}");

        TempData["SuccessMessage"] = "Đặt lại mật khẩu thành công. Bạn có thể đăng nhập bằng mật khẩu mới.";
        return RedirectToAction(nameof(Login));
    }

    private sealed record OtpEntry(byte[] Hash, DateTimeOffset ExpiresAt, int Attempts);

    private static string MaskEmail(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 2) return email;
        return email[..2] + new string('*', Math.Min(5, at - 2)) + email[at..];
    }
    [HttpPost] public async Task<IActionResult> Login(LoginModel model)
    {
        if (!ModelState.IsValid) return View(model);
        var login = model.Login.Trim().ToLowerInvariant();
        var user = await db.NguoiDungs.Include(u => u.NguoiDungVaiTros).ThenInclude(r => r.VaiTro).SingleOrDefaultAsync(u => u.SoDienThoai == login || u.Email == login);
        var result = PasswordVerificationResult.Failed;
        if (user is not null && user.TrangThai)
        {
            try { result = hasher.VerifyHashedPassword(user, user.MatKhauHash, model.Password); }
            catch (FormatException) { }
        }
        if (user is null || result == PasswordVerificationResult.Failed) { ModelState.AddModelError("", "Thông tin đăng nhập không hợp lệ hoặc tài khoản đã ngừng hoạt động."); return View(model); }
        if (result == PasswordVerificationResult.SuccessRehashNeeded) { user.MatKhauHash = hasher.HashPassword(user, model.Password); await db.SaveChangesAsync(); }
        await HttpContext.SignInAsync(AccessService.Principal(user), new AuthenticationProperties { IsPersistent = model.RememberMe });
        return Url.IsLocalUrl(model.ReturnUrl) ? LocalRedirect(model.ReturnUrl!) : RedirectToAction("Index", "Home");
    }
    [Authorize, HttpPost] public async Task<IActionResult> Logout() { await HttpContext.SignOutAsync(); return RedirectToAction("Index", "Home"); }
    [Authorize, HttpGet] public async Task<IActionResult> Profile()
    {
        var user = await db.NguoiDungs.FindAsync(AccessService.UserId(User));
        if (user is null) return Challenge();
        return View(new ProfileModel { HoVaTen = user.HoVaTen, SoDienThoai = user.SoDienThoai, Email = user.Email });
    }
    [Authorize, HttpPost] public async Task<IActionResult> Profile(ProfileModel model)
    {
        var id = AccessService.UserId(User);
        Normalize(model);
        ModelState.Clear();
        var validationResults = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), validationResults, validateAllProperties: true);
        foreach (var vr in validationResults)
        {
            var members = vr.MemberNames.Any() ? vr.MemberNames : [""];
            foreach (var member in members)
                ModelState.AddModelError(member, vr.ErrorMessage ?? "Dữ liệu không hợp lệ.");
        }
        await CheckDuplicates(model, id);
        if (!ModelState.IsValid) return View(model);
        var user = await db.NguoiDungs.FindAsync(id);
        if (user is null) return Challenge();
        user.HoVaTen = model.HoVaTen; user.SoDienThoai = model.SoDienThoai; user.Email = model.Email; user.NgayCapNhat = VietnamTime.Now;
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException ex) when (IsDuplicate(ex)) { ModelState.AddModelError("", "Số điện thoại hoặc email đã được sử dụng."); return View(model); }
        TempData["SuccessMessage"] = "Đã cập nhật hồ sơ.";
        return RedirectToAction(nameof(Profile));
    }
    [HttpGet] public IActionResult Denied() { Response.StatusCode = 403; return View(); }
    private static void Normalize(ProfileModel m) { m.HoVaTen = (m.HoVaTen ?? "").Trim(); m.SoDienThoai = (m.SoDienThoai ?? "").Trim(); m.Email = string.IsNullOrWhiteSpace(m.Email) ? null : m.Email.Trim().ToLowerInvariant(); }
    private void ValidateRegistration(RegisterModel m)
    {
        if (string.IsNullOrWhiteSpace(m.HoVaTen) || m.HoVaTen.Length > 100)
        {
            ModelState.Remove(nameof(m.HoVaTen));
            ModelState.AddModelError(nameof(m.HoVaTen), "Vui lòng nhập họ và tên.");
        }
        if (!PhoneRegex.IsMatch(m.SoDienThoai))
        {
            ModelState.Remove(nameof(m.SoDienThoai));
            ModelState.AddModelError(nameof(m.SoDienThoai), "Số điện thoại gồm 10 chữ số, bắt đầu bằng 0.");
        }
        if (!IsValidGmail(m.Email))
        {
            ModelState.Remove(nameof(m.Email));
            ModelState.AddModelError(nameof(m.Email), ProfileModel.GmailErrorMessage);
        }
        else
        {
            ModelState.Remove(nameof(m.Email));
        }
        if (string.IsNullOrEmpty(m.Password) || m.Password.Length is < 8 or > 128)
        {
            ModelState.Remove(nameof(m.Password));
            ModelState.AddModelError(nameof(m.Password), "Mật khẩu phải từ 8 đến 128 ký tự.");
        }
        if (!string.IsNullOrEmpty(m.ConfirmPassword) && m.ConfirmPassword != m.Password)
        {
            ModelState.Remove(nameof(m.ConfirmPassword));
            ModelState.AddModelError(nameof(m.ConfirmPassword), "Mật khẩu xác nhận không khớp.");
        }
    }
    private async Task CheckDuplicates(ProfileModel m, long id = 0)
    {
        if (await db.NguoiDungs.AnyAsync(u => u.Id != id && u.SoDienThoai == m.SoDienThoai)) ModelState.AddModelError(nameof(m.SoDienThoai), "Số điện thoại đã được sử dụng.");
        if (m.Email != null && await db.NguoiDungs.AnyAsync(u => u.Id != id && u.Email == m.Email)) ModelState.AddModelError(nameof(m.Email), "Email đã được sử dụng.");
    }
    private static bool IsDuplicate(DbUpdateException e) => e.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 };
}
