using System.Security.Claims;
using AirlineTicketing.Domain;

namespace AirlineTicketing.Web.Infrastructure;

public static class AppRoles
{
    public const string Admin = "Admin";
    public const string Manager = "Manager";
    public const string KhachHang = "KhachHang";
    public const string Staff = "Staff";
    public const string ManagerPermissionsClaim = "manager_permissions";

    public static bool CanManage(this ClaimsPrincipal user, QuyenQuanLy permission) =>
        user.IsInRole(Admin) || (user.IsInRole(Manager)
            && Enum.TryParse<QuyenQuanLy>(user.FindFirstValue(ManagerPermissionsClaim), out var assigned)
            && assigned.HasFlag(permission));

    public static bool CanSellAtCounter(this ClaimsPrincipal user) => user.IsInRole(Staff) || user.IsInRole(Admin);

    public static string HomePathFor(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.Role) switch
    {
        Admin => "/admin",
        Staff => "/quay-ve",
        Manager when user.CanManage(QuyenQuanLy.VanHanh) => "/quan-ly",
        Manager when user.CanManage(QuyenQuanLy.KhuyenMai) => "/quan-ly/khuyen-mai",
        Manager when user.CanManage(QuyenQuanLy.TaiKhoanKhachHang) => "/quan-ly/khach-hang",
        _ => "/"
    };
}
