using AirlineTicketing.DAL;
using AirlineTicketing.Domain;
using AirlineTicketing.Web.Infrastructure;
using AirlineTicketing.Web.ViewModels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace AirlineTicketing.Web.Controllers;

[AllowAnonymous]
public class AccountController(AppDbContext db) : Controller
{
    [HttpGet("/dang-nhap")]
    public IActionResult Login(
        string? returnUrl = null,
        [FromQuery(Name = "tu-choi")] string? tuChoiQuery = null,
        [FromQuery(Name = "bi-khoa")] string? biKhoaQuery = null,
        bool tuChoi = false)
    {
        var isDenied = tuChoi || IsTruthyFlag(tuChoiQuery);
        var isLocked = IsTruthyFlag(biKhoaQuery);

        if (User.Identity?.IsAuthenticated == true && !isDenied && !isLocked)
        {
            return LocalRedirect(AppRoles.HomePathFor(User.FindFirstValue(ClaimTypes.Role)));
        }

        string? error = null;
        if (isLocked)
        {
            error = "Tài khoản của bạn đã bị khóa bởi quản trị viên. Phiên đăng nhập đã được kết thúc.";
        }
        else if (isDenied)
        {
            error = "Bạn không có quyền truy cập khu vực này. Vui lòng đăng nhập bằng tài khoản phù hợp.";
        }

        return View(new LoginViewModel
        {
            ReturnUrl = returnUrl,
            ErrorMessage = error,
            Email = string.Empty,
            Password = string.Empty
        });
    }

    [HttpGet("/dang-ky")]
    public IActionResult Register()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return LocalRedirect(AppRoles.HomePathFor(User.FindFirstValue(ClaimTypes.Role)));
        }

        return View(new RegisterViewModel());
    }

    [HttpPost("/dang-ky")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(AppRateLimits.Login)]
    public async Task<IActionResult> Register(RegisterViewModel model, CancellationToken ct)
    {
        model.HoTen = model.HoTen?.Trim() ?? string.Empty;
        model.TenDangNhap = model.TenDangNhap?.Trim() ?? string.Empty;
        model.Email = model.Email?.Trim().ToLowerInvariant() ?? string.Empty;
        model.SoDienThoai = model.SoDienThoai?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(model.HoTen)
            || string.IsNullOrWhiteSpace(model.TenDangNhap)
            || string.IsNullOrWhiteSpace(model.Email)
            || string.IsNullOrWhiteSpace(model.SoDienThoai)
            || string.IsNullOrWhiteSpace(model.Password))
        {
            model.ErrorMessage = "Vui lòng nhập đầy đủ họ tên, tên đăng nhập, email, số điện thoại và mật khẩu.";
            model.Password = string.Empty;
            model.ConfirmPassword = string.Empty;
            return View(model);
        }

        if (model.Password.Length < 6)
        {
            model.ErrorMessage = "Mật khẩu phải có ít nhất 6 ký tự.";
            model.Password = string.Empty;
            model.ConfirmPassword = string.Empty;
            return View(model);
        }

        if (!string.Equals(model.Password, model.ConfirmPassword, StringComparison.Ordinal))
        {
            model.ErrorMessage = "Mật khẩu xác nhận không khớp.";
            model.Password = string.Empty;
            model.ConfirmPassword = string.Empty;
            return View(model);
        }

        var usernameLower = model.TenDangNhap.ToLowerInvariant();
        var exists = await db.TaiKhoans.AnyAsync(
            a => a.TenDangNhap.ToLower() == usernameLower || a.Email.ToLower() == model.Email, ct);
        if (exists)
        {
            model.ErrorMessage = "Tên đăng nhập hoặc email đã được sử dụng.";
            model.Password = string.Empty;
            model.ConfirmPassword = string.Empty;
            return View(model);
        }

        var now = DateTimeOffset.UtcNow;
        var customer = await db.KhachHangs
            .FirstOrDefaultAsync(k => k.Email.ToLower() == model.Email, ct);

        if (customer is null)
        {
            customer = new KhachHang
            {
                HoTen = model.HoTen,
                Email = model.Email,
                SoDienThoai = model.SoDienThoai,
                NgayTao = now
            };
            db.KhachHangs.Add(customer);
            await db.SaveChangesAsync(ct);
        }
        else if (string.IsNullOrWhiteSpace(customer.SoDienThoai))
        {
            customer.SoDienThoai = model.SoDienThoai;
        }

        var account = new TaiKhoan
        {
            TenDangNhap = model.TenDangNhap,
            MatKhauHash = PasswordHelper.Hash(model.Password),
            HoTen = model.HoTen,
            Email = model.Email,
            SoDienThoai = model.SoDienThoai,
            VaiTro = VaiTro.KhachHang,
            TrangThai = TrangThaiTaiKhoan.HoatDong,
            KhachHangId = customer.Id,
            NgayTao = now,
            LanDangNhapCuoi = now
        };
        db.TaiKhoans.Add(account);
        await db.SaveChangesAsync(ct);

        await WriteAuditAsync(
            account.Id, account.HoTen, account.VaiTro.ToString(),
            "Đăng ký tài khoản khách hàng", account.TenDangNhap,
            KetQuaNhatKy.ThanhCong, $"Liên kết hồ sơ KhachHang #{customer.Id}", ct);

        var principal = AccountClaimsFactory.CreatePrincipal(account, customer.Id);
        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            principal,
            new AuthenticationProperties
            {
                IsPersistent = true,
                ExpiresUtc = DateTimeOffset.UtcNow.AddDays(14),
                AllowRefresh = true
            });

        return LocalRedirect("/ve-cua-toi");
    }

    private static bool IsTruthyFlag(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));

    [HttpPost("/dang-nhap")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(AppRateLimits.Login)]
    public async Task<IActionResult> Login(LoginViewModel model, CancellationToken ct)
    {
        model.Email = model.Email?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(model.Email) || string.IsNullOrWhiteSpace(model.Password))
        {
            model.ErrorMessage = "Vui lòng nhập tên đăng nhập/email và mật khẩu.";
            model.Password = string.Empty;
            return View(model);
        }

        var identifier = model.Email.ToLowerInvariant();
        var account = await db.TaiKhoans
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenDangNhap.ToLower() == identifier || x.Email.ToLower() == identifier, ct);

        if (account is null || !PasswordHelper.Verify(model.Password, account.MatKhauHash))
        {
            await WriteAuditAsync(null, model.Email, "Khách", "Đăng nhập thất bại", model.Email, KetQuaNhatKy.ThatBai, "Sai tên đăng nhập hoặc mật khẩu.", ct);
            model.ErrorMessage = "Tên đăng nhập/email hoặc mật khẩu không đúng.";
            model.Password = string.Empty;
            return View(model);
        }

        if (account.TrangThai == TrangThaiTaiKhoan.BiKhoa)
        {
            await WriteAuditAsync(account.Id, account.HoTen, account.VaiTro.ToString(), "Đăng nhập bị chặn", account.TenDangNhap, KetQuaNhatKy.ThatBai, "Tài khoản đã bị khóa.", ct);
            model.ErrorMessage = "Tài khoản đã bị khóa. Vui lòng liên hệ quản trị viên.";
            model.Password = string.Empty;
            return View(model);
        }

        // Tài khoản khách hàng được seed chưa gắn hồ sơ KhachHang; tự liên kết theo email
        // để trang "Vé của tôi" chỉ hiển thị đúng đặt chỗ của khách đang đăng nhập.
        var khachHangId = account.KhachHangId;
        if (account.VaiTro == VaiTro.KhachHang && !khachHangId.HasValue)
        {
            var email = account.Email.Trim().ToLowerInvariant();
            var linked = await db.KhachHangs.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Email.ToLower() == email, ct);
            if (linked is not null) khachHangId = linked.Id;
        }

        var principal = AccountClaimsFactory.CreatePrincipal(account, khachHangId);
        var authProps = new AuthenticationProperties
        {
            IsPersistent = model.RememberMe,
            ExpiresUtc = model.RememberMe ? DateTimeOffset.UtcNow.AddDays(14) : DateTimeOffset.UtcNow.AddHours(8),
            AllowRefresh = true
        };

        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, authProps);

        // Update last login (tracked in a separate lightweight operation)
        var tracked = await db.TaiKhoans.FirstAsync(x => x.Id == account.Id, ct);
        tracked.LanDangNhapCuoi = DateTimeOffset.UtcNow;
        if (khachHangId.HasValue && !tracked.KhachHangId.HasValue)
        {
            tracked.KhachHangId = khachHangId;
        }
        await db.SaveChangesAsync(ct);
        await WriteAuditAsync(account.Id, account.HoTen, account.VaiTro.ToString(), "Đăng nhập", account.TenDangNhap, KetQuaNhatKy.ThanhCong, null, ct);

        var role = account.VaiTro.ToString();
        if (!string.IsNullOrWhiteSpace(model.ReturnUrl) && Url.IsLocalUrl(model.ReturnUrl))
        {
            // Prevent cross-area open redirects in practice: only allow safe local URLs.
            return LocalRedirect(model.ReturnUrl);
        }

        return LocalRedirect(AppRoles.HomePathFor(role));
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
            await WriteAuditAsync(User.TaiKhoanId(), User.DisplayName(), User.FindFirstValue(ClaimTypes.Role) ?? "Khách", "Đăng xuất", User.Identity.Name ?? "", KetQuaNhatKy.ThanhCong, null, ct);
        }

        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction(nameof(Login));
    }

    private async Task WriteAuditAsync(int? taiKhoanId, string ten, string vaiTro, string hanhDong, string doiTuong, KetQuaNhatKy ketQua, string? chiTiet, CancellationToken ct)
    {
        db.NhatKyHoatDongs.Add(new NhatKyHoatDong
        {
            MaNhatKy = $"LOG-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}",
            TaiKhoanId = taiKhoanId,
            TenNguoiDung = ten,
            VaiTro = vaiTro,
            HanhDong = hanhDong,
            DoiTuong = doiTuong,
            KetQua = ketQua,
            ChiTiet = chiTiet,
            DiaChiIp = HttpContext.Connection.RemoteIpAddress?.ToString(),
            ThoiGian = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }
}
