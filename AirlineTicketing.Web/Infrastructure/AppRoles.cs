using AirlineTicketing.Domain;

namespace AirlineTicketing.Web.Infrastructure;

public static class AppRoles
{
    public const string Admin = "Admin";
    public const string Manager = "Manager";
    public const string KhachHang = "KhachHang";
    public const string Staff = "Admin,Manager";

    public static string HomePathFor(string? role) => role switch
    {
        Admin => "/admin",
        Manager => "/quan-ly",
        KhachHang => "/ve-cua-toi",
        _ => "/"
    };

    public static string DisplayNameFor(VaiTro role) => role switch
    {
        VaiTro.Admin => "Admin (Quản trị viên)",
        VaiTro.Manager => "Staff / Manager (Nhân viên)",
        VaiTro.KhachHang => "Khách hàng (Customer)",
        _ => role.ToString()
    };

    public static string DisplayNameFor(string? role) => role switch
    {
        Admin => "Admin (Quản trị viên)",
        Manager => "Staff / Manager (Nhân viên)",
        KhachHang => "Khách hàng (Customer)",
        _ => "Khách"
    };
}
