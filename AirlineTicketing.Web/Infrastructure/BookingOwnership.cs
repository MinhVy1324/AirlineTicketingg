using System.Security.Claims;
using AirlineTicketing.Domain;

namespace AirlineTicketing.Web.Infrastructure;

/// <summary>
/// Kiểm tra quyền sở hữu đặt chỗ dùng chung cho BookingController và TicketsController:
/// chỉ Admin, Staff/Manager, chủ đặt chỗ (theo KhachHangId/Email) hoặc đúng phiên vừa đặt vé được truy cập.
/// </summary>
public static class BookingOwnership
{
    public static bool CanAccess(ClaimsPrincipal user, ISession session, DatVe booking)
    {
        if (user.IsInRole(AppRoles.Admin) || user.IsInRole(AppRoles.Manager))
        {
            return true;
        }

        var khachHangId = user.KhachHangId();
        if (khachHangId.HasValue && booking.KhachHangId == khachHangId.Value)
        {
            return true;
        }

        var email = user.FindFirstValue(ClaimTypes.Email)?.Trim();
        if (!string.IsNullOrWhiteSpace(email))
        {
            if (string.Equals(booking.KhachHang?.Email?.Trim(), email, StringComparison.OrdinalIgnoreCase)
                || string.Equals(booking.EmailLienHe?.Trim(), email, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return session.GetInt32(BookingSession.BookingId) == booking.Id;
    }
}
