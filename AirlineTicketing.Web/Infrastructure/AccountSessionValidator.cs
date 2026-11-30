using System.Security.Claims;
using AirlineTicketing.DAL;
using AirlineTicketing.Domain;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace AirlineTicketing.Web.Infrastructure;

/// <summary>
/// Kiểm tra trạng thái tài khoản và vai trò trực tiếp từ CSDL ở mỗi request đã đăng nhập:
/// 1) Nếu tài khoản bị khóa hoặc bị xóa -> vô hiệu hóa phiên ngay lập tức (SignOut + RejectPrincipal).
/// 2) Nếu vai trò / thông tin liên kết hồ sơ thay đổi -> cập nhật lại ClaimsPrincipal và làm mới cookie tức thì.
/// </summary>
public static class AccountSessionValidator
{
    public const string AccountLockedItemKey = "AccountSession.LockedOut";

    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        var accountId = principal?.TaiKhoanId();
        if (!accountId.HasValue)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        var account = await db.TaiKhoans
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == accountId.Value, context.HttpContext.RequestAborted);

        if (account is null || account.TrangThai == TrangThaiTaiKhoan.BiKhoa)
        {
            context.HttpContext.Items[AccountLockedItemKey] = true;
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        var currentRole = principal?.FindFirstValue(ClaimTypes.Role);
        var currentName = principal?.FindFirstValue("display_name");
        var currentEmail = principal?.FindFirstValue(ClaimTypes.Email);
        var currentKhachHangId = principal?.KhachHangId();
        var currentStaffCode = principal?.FindFirstValue("ma_nhan_su");

        var changed =
            !string.Equals(currentRole, account.VaiTro.ToString(), StringComparison.Ordinal)
            || !string.Equals(currentName, account.HoTen, StringComparison.Ordinal)
            || !string.Equals(currentEmail, account.Email, StringComparison.OrdinalIgnoreCase)
            || currentKhachHangId != account.KhachHangId
            || !string.Equals(currentStaffCode ?? string.Empty, account.MaNhanSu ?? string.Empty, StringComparison.Ordinal);

        if (changed)
        {
            context.ReplacePrincipal(AccountClaimsFactory.CreatePrincipal(account));
            context.ShouldRenew = true;
        }
    }
}
