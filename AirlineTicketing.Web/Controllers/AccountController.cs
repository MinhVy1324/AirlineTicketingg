using AirlineTicketing.BUS;
using AirlineTicketing.Domain;
using AirlineTicketing.Web.Infrastructure;
using AirlineTicketing.Web.Infrastructure.Email;
using AirlineTicketing.Web.ViewModels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Security.Claims;
using static AirlineTicketing.Web.Infrastructure.UiLanguage;

namespace AirlineTicketing.Web.Controllers;

[AllowAnonymous]
public class AccountController(TaiKhoanBUS accounts, AccountLinks links, EmailDeliveryQueue emailQueue, PasswordRecovery recovery,
    ILogger<AccountController> logger) : Controller
{
    private const string ResetPurpose = "reset";

    [HttpGet("/dang-ky")]
    public IActionResult Register() => User.Identity?.IsAuthenticated == true
        ? RedirectToAction(nameof(Login))
        : View(new RegisterViewModel());

    [HttpPost("/dang-ky")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(AppRateLimits.AccountLinks)]
    public async Task<IActionResult> Register(RegisterViewModel form, CancellationToken ct)
    {
        if (User.Identity?.IsAuthenticated == true) return RedirectToAction(nameof(Login));
        form.Username = form.Username?.Trim() ?? "";
        if (form.Username.Length is 0 or > RegisterViewModel.MaxUsernameLength
            || form.Username.Contains('@') || form.Username.Any(char.IsControl))
            form.Error = T($"Nhập tên đăng nhập dài 1–{RegisterViewModel.MaxUsernameLength} ký tự, không dùng @ hoặc ký tự điều khiển.",
                $"Enter a username of 1–{RegisterViewModel.MaxUsernameLength} characters without @ or control characters.");
        else if (form.Password is not { Length: >= RegisterViewModel.MinPasswordLength and <= RegisterViewModel.MaxPasswordLength }
                 || string.IsNullOrWhiteSpace(form.Password))
            form.Error = T($"Mật khẩu cần từ {RegisterViewModel.MinPasswordLength} đến {RegisterViewModel.MaxPasswordLength} ký tự.",
                $"Use a password between {RegisterViewModel.MinPasswordLength} and {RegisterViewModel.MaxPasswordLength} characters.");
        else if (!await accounts.TaoKhachHangAsync(form.Username, form.Password!, ct))
            form.Error = T("Tên đăng nhập đã được sử dụng.", "That username is already taken.");
        else
        {
            TempData["AccountMessage"] = T("Đã tạo tài khoản. Đăng nhập để hoàn thiện hồ sơ.",
                "Account created. Sign in to complete your profile.");
            return RedirectToAction(nameof(Login));
        }
        return View(form);
    }

    [HttpGet("/quen-mat-khau")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult ForgotPassword() => View("RequestLink", new AccountFormViewModel());

    [HttpPost("/quen-mat-khau")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(AppRateLimits.AccountLinks)]
    public Task<IActionResult> ForgotPassword([Bind("Email,Username")] AccountFormViewModel form, CancellationToken ct) =>
        RequestLinkAsync(form, ct);

    [HttpPost("/quen-mat-khau/xac-nhan")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(AppRateLimits.AccountLinks)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> ConfirmRecovery([Bind("Token,Code")] AccountFormViewModel form, CancellationToken ct)
    {
        var password = await recovery.ConfirmAsync(form.Token, form.Code?.Trim(), ct);
        if (password is null)
            return View("RequestLink", new AccountFormViewModel { Sent = true, Token = form.Token ?? "",
                Error = T("Mã không đúng, đã dùng hoặc hết hạn.", "The code is incorrect, already used or expired.") });
        HttpContext.Session.Clear();
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return View("RequestLink", new AccountFormViewModel { IssuedPassword = password });
    }

    [HttpGet("/dang-ky/xac-nhan")]
    public IActionResult OldRegistrationLink() => RedirectToAction(nameof(Register));

    [HttpGet("/dat-lai-mat-khau")]
    public Task<IActionResult> ResetPassword(string? token, CancellationToken ct) =>
        PasswordFormAsync(new AccountFormViewModel { Token = token }, false, ct);

    [HttpPost("/dat-lai-mat-khau")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(AppRateLimits.AccountLinks)]
    public Task<IActionResult> ResetPassword(AccountFormViewModel form, CancellationToken ct) =>
        PasswordFormAsync(form, true, ct);

    private async Task<IActionResult> RequestLinkAsync(AccountFormViewModel form, CancellationToken ct)
    {
        form.Email = form.Email?.Trim().ToLowerInvariant() ?? "";
        if (form.Email.Length is < 3 or > 254 || form.Email.Any(char.IsWhiteSpace)
            || !new EmailAddressAttribute().IsValid(form.Email))
        {
            form.Error = T("Vui lòng nhập địa chỉ email hợp lệ.", "Enter a valid email address.");
            return View("RequestLink", form);
        }

        if (form.Email.EndsWith("@gmail.com", StringComparison.Ordinal))
        {
            var username = form.Username?.Trim().ToLowerInvariant();
            if (username?.Length > RegisterViewModel.MaxUsernameLength)
            {
                form.Error = T("Tên đăng nhập quá dài.", "The username is too long.");
                return View("RequestLink", form);
            }
            var token = await recovery.RequestAsync(form.Email, username, ct);
            return View("RequestLink", new AccountFormViewModel { Sent = true, Token = token });
        }

        var account = await accounts.TimTheoEmailAsync(form.Email, ct);
        var proof = account is { VaiTro: VaiTro.KhachHang, TrangThai: TrangThaiTaiKhoan.HoatDong }
            && !account.UsesUsernameRegistration()
            ? new AccountLinks.Proof(account.Email, account.Id, AccountLinks.Credential(account.MatKhauHash))
            : null;
        if (proof is not null)
        {
            var link = links.Create(ResetPurpose, "/dat-lai-mat-khau", proof);
            var title = T("Đặt lại mật khẩu AeroViet", "Reset your AeroViet password");
            var expiry = T(
                $"Liên kết có hiệu lực trong {AccountLinks.LifetimeMinutes} phút.",
                $"The link is valid for {AccountLinks.LifetimeMinutes} minutes.");
            var continueText = T("Tiếp tục", "Continue");
            var ignoreText = T("Bỏ qua thư này nếu bạn không yêu cầu.", "Ignore this email if you did not request it.");
            try
            {
                await emailQueue.QueueAccountAsync(new EmailMessage
                {
                    To = proof.Email,
                    Subject = title,
                    HtmlBody = $"<p>{title}</p><p><a href=\"{WebUtility.HtmlEncode(link)}\">{continueText}</a></p><p>{expiry} {ignoreText}</p>",
                    TextBody = $"{title}\n{link}\n{expiry}"
                }, DateTimeOffset.UtcNow.AddMinutes(AccountLinks.LifetimeMinutes).AddSeconds(-30), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Không gửi được email tài khoản ({Purpose}, {ErrorType}).", ResetPurpose, ex.GetType().Name);
            }
        }
        return View("RequestLink", new AccountFormViewModel { Sent = true });
    }

    private async Task<IActionResult> PasswordFormAsync(AccountFormViewModel form, bool submit, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        var proof = links.Read(ResetPurpose, form.Token);
        if (proof is null) return InvalidPasswordLink(form);
        form.Email = proof.Email;
        var account = await accounts.TimTheoEmailAsync(proof.Email, ct);
        if (!MatchesResetAccount(account, proof))
            return InvalidPasswordLink(form);
        if (!submit) return View("SetPassword", form);

        if (!ValidPassword(form.Password))
            form.Error = T("Mật khẩu cần từ 12 đến 128 ký tự.", "Use a password between 12 and 128 characters.");
        else if (form.Password != form.ConfirmPassword)
            form.Error = T("Hai mật khẩu chưa khớp.", "Your passwords do not match.");
        if (form.Error is not null) return View("SetPassword", form);

        if (!await accounts.DatLaiMatKhauAsync(account!, form.Password!, ct))
            return InvalidPasswordLink(form);
        HttpContext.Session.Clear();
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        TempData["AccountMessage"] = T("Đã đặt lại mật khẩu. Hãy đăng nhập bằng mật khẩu mới.", "Your password was reset. Sign in using your new password.");
        return RedirectToAction(nameof(Login));
    }

    private static bool MatchesResetAccount(TaiKhoan? account, AccountLinks.Proof proof) =>
        account is { VaiTro: VaiTro.KhachHang, TrangThai: TrangThaiTaiKhoan.HoatDong }
        && !account.UsesUsernameRegistration()
        && account.Id == proof.AccountId && AccountLinks.Credential(account.MatKhauHash) == proof.Credential;

    private static bool ValidPassword(string? password) =>
        password is { Length: >= 12 and <= 128 } && !string.IsNullOrWhiteSpace(password);

    private IActionResult InvalidPasswordLink(AccountFormViewModel form)
    {
        form.InvalidLink = true;
        form.Token = null;
        return View("SetPassword", form);
    }
    [HttpGet("/dang-nhap")]
    public IActionResult Login(string? returnUrl = null, bool tuChoi = false)
    {
        if (User.Identity?.IsAuthenticated == true && !tuChoi)
        {
            return LocalRedirect(AppRoles.HomePathFor(User));
        }

        return View(new LoginViewModel
        {
            ReturnUrl = returnUrl,
            ErrorMessage = tuChoi ? T("Bạn không có quyền truy cập khu vực này.", "You do not have permission to access this area.") : null,
            Email = string.Empty,
            Password = string.Empty
        });
    }

    [HttpPost("/dang-nhap")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(AppRateLimits.Login)]
    public async Task<IActionResult> Login(LoginViewModel model, CancellationToken ct)
    {
        model.Email = model.Email?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(model.Email) || string.IsNullOrWhiteSpace(model.Password))
        {
            model.ErrorMessage = T("Vui lòng nhập tên đăng nhập/email và mật khẩu.", "Enter your username or email and your password.");
            model.Password = string.Empty;
            return View(model);
        }

        var login = await accounts.DangNhapAsync(model.Email, model.Password, RemoteIp, ct);
        if (login.TaiKhoan is not { } account)
        {
            model.ErrorMessage = login.BiKhoa
                ? T("Tài khoản đã bị khóa. Vui lòng liên hệ quản trị viên.", "Your account is locked. Contact an administrator.")
                : T("Tên đăng nhập/email hoặc mật khẩu không đúng.", "The username, email, or password is incorrect.");
            model.Password = string.Empty;
            return View(model);
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, account.Id.ToString()),
            new(ClaimTypes.Name, account.TenDangNhap),
            new("display_name", account.HoTen),
            new(ClaimTypes.Role, account.VaiTro.ToString()),
            new(AccountLinks.CredentialClaim, AccountLinks.Credential(account.MatKhauHash))
        };
        if (account.UsesUsernameRegistration()) claims.Add(new(AccountLinks.UsernameAccountClaim, "true"));
        else claims.Add(new(ClaimTypes.Email, account.Email));

        if (account.KhachHangId is int khachHangId)
        {
            claims.Add(new Claim("khach_hang_id", khachHangId.ToString()));
        }

        if (account.VaiTro == VaiTro.Manager)
            claims.Add(new Claim(AppRoles.ManagerPermissionsClaim, account.QuyenQuanLy.ToString()));

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var authProps = new AuthenticationProperties
        {
            IsPersistent = model.RememberMe,
            ExpiresUtc = model.RememberMe ? DateTimeOffset.UtcNow.AddDays(14) : DateTimeOffset.UtcNow.AddHours(8),
            AllowRefresh = true
        };

        var principal = new ClaimsPrincipal(identity);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, authProps);

        if ((model.ReturnUrl == "/quan-ly" && !principal.CanManage(QuyenQuanLy.VanHanh))
            || (model.ReturnUrl == "/admin" && !principal.IsInRole(AppRoles.Admin)))
            model.ReturnUrl = null;
        if (account.NeedsProfile())
            return RedirectToAction(nameof(ProfileController.Index), "Profile",
                new { returnUrl = Url.IsLocalUrl(model.ReturnUrl) ? model.ReturnUrl : null });
        if (!string.IsNullOrWhiteSpace(model.ReturnUrl) && Url.IsLocalUrl(model.ReturnUrl))
        {
            // Prevent cross-area open redirects in practice: only allow safe local URLs.
            return LocalRedirect(model.ReturnUrl);
        }

        return LocalRedirect(AppRoles.HomePathFor(principal));
    }

    [HttpGet("/dang-xuat")]
    public Task<IActionResult> LogoutGet(CancellationToken ct) => SignOutAndRedirect(ct);

    [HttpPost("/dang-xuat")]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> Logout(CancellationToken ct) => SignOutAndRedirect(ct);

    private async Task<IActionResult> SignOutAndRedirect(CancellationToken ct)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            await accounts.GhiNhatKyAsync(User.TaiKhoanId(), User.DisplayName(), User.FindFirstValue(ClaimTypes.Role) ?? "Khách",
                "Đăng xuất", User.Identity.Name ?? "", KetQuaNhatKy.ThanhCong, RemoteIp, null, ct);
        }

        HttpContext.Session.Clear();
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction(nameof(Login));
    }

    private string? RemoteIp => HttpContext.Connection.RemoteIpAddress?.ToString();
}
