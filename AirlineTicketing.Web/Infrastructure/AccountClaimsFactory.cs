using System.Security.Claims;
using AirlineTicketing.Domain;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace AirlineTicketing.Web.Infrastructure;

/// <summary>
/// Tạo ClaimsPrincipal chuẩn từ bản ghi TaiKhoan để dùng thống nhất khi đăng nhập,
/// đăng ký, liên kết hồ sơ khách hàng và làm mới phiên khi vai trò thay đổi.
/// </summary>
public static class AccountClaimsFactory
{
    public static ClaimsPrincipal CreatePrincipal(TaiKhoan account, int? khachHangIdOverride = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, account.Id.ToString()),
            new(ClaimTypes.Name, account.TenDangNhap),
            new("display_name", account.HoTen),
            new(ClaimTypes.Email, account.Email),
            new(ClaimTypes.Role, account.VaiTro.ToString())
        };

        var khachHangId = khachHangIdOverride ?? account.KhachHangId;
        if (khachHangId.HasValue)
        {
            claims.Add(new Claim("khach_hang_id", khachHangId.Value.ToString()));
        }

        if (!string.IsNullOrWhiteSpace(account.MaNhanSu))
        {
            claims.Add(new Claim("ma_nhan_su", account.MaNhanSu));
        }

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }
}
