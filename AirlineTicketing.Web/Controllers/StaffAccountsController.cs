using System.Security.Claims;
using AirlineTicketing.BUS;
using AirlineTicketing.DAL;
using AirlineTicketing.Domain;
using AirlineTicketing.Web.Infrastructure;
using AirlineTicketing.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AirlineTicketing.Web.Controllers;

[Authorize(Policy = "ManageCustomers")]
[Route("quan-ly/nhan-vien")]
public sealed class StaffAccountsController(AppDbContext db, TaiKhoanBUS accounts) : Controller
{
    private const int PageSize = 15;
    private static readonly TimeSpan Vn = TimeSpan.FromHours(7);

    private IQueryable<TaiKhoan> StaffOnly => db.TaiKhoans.Where(a => a.VaiTro == VaiTro.Staff);

    [HttpGet]
    public async Task<IActionResult> Index(
        string? q,
        string? trangThai,
        string? tuNgay,
        string? denNgay,
        string? sapXep,
        int trang = 1,
        CancellationToken ct = default)
    {
        var allStats = await StaffOnly.AsNoTracking()
            .Select(a => new { a.TrangThai, a.LanDangNhapCuoi })
            .ToListAsync(ct);

        var list = StaffOnly.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            list = list.Where(a => a.HoTen.ToLower().Contains(term)
                || a.TenDangNhap.ToLower().Contains(term)
                || a.Email.ToLower().Contains(term)
                || (a.MaNhanSu != null && a.MaNhanSu.ToLower().Contains(term))
                || (a.SoDienThoai != null && a.SoDienThoai.ToLower().Contains(term)));
        }

        var statusFilter = (trangThai ?? string.Empty).Trim();
        if (Enum.TryParse<TrangThaiTaiKhoan>(statusFilter, true, out var parsedStatus) && Enum.IsDefined(parsedStatus))
        {
            statusFilter = parsedStatus.ToString();
            list = list.Where(a => a.TrangThai == parsedStatus);
        }
        else
        {
            statusFilter = string.Empty;
        }

        var normalizedFrom = string.Empty;
        if (FlightMapping.TryParseDate(tuNgay, out var parsedFrom))
        {
            normalizedFrom = parsedFrom.ToString("yyyy-MM-dd");
            var fromUtc = new DateTimeOffset(parsedFrom.ToDateTime(TimeOnly.MinValue), Vn).ToUniversalTime();
            list = list.Where(a => a.NgayTao >= fromUtc);
        }

        var normalizedTo = string.Empty;
        if (FlightMapping.TryParseDate(denNgay, out var parsedTo))
        {
            normalizedTo = parsedTo.ToString("yyyy-MM-dd");
            var toUtc = new DateTimeOffset(parsedTo.AddDays(1).ToDateTime(TimeOnly.MinValue), Vn).ToUniversalTime();
            list = list.Where(a => a.NgayTao < toUtc);
        }

        var sort = (sapXep ?? "newest").Trim().ToLowerInvariant();
        if (sort is not ("newest" or "name" or "login")) sort = "newest";

        var totalFiltered = await list.CountAsync(ct);
        var totalPages = Math.Max(1, (totalFiltered + PageSize - 1) / PageSize);
        var page = Math.Clamp(trang, 1, totalPages);

        var ordered = sort switch
        {
            "name" => list.OrderBy(a => a.HoTen).ThenBy(a => a.TenDangNhap),
            "login" => list.OrderByDescending(a => a.LanDangNhapCuoi.HasValue).ThenByDescending(a => a.LanDangNhapCuoi).ThenByDescending(a => a.NgayTao),
            _ => list.OrderByDescending(a => a.NgayTao).ThenByDescending(a => a.Id)
        };

        var rows = await ordered
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .Select(a => new CustomerAccountRow(
                a.Id,
                a.TenDangNhap,
                a.HoTen,
                a.Email,
                a.SoDienThoai,
                a.TrangThai,
                a.MaNhanSu,
                a.NgayTao,
                a.LanDangNhapCuoi,
                0))
            .ToListAsync(ct);

        return View(new CustomerAccountList(q, rows)
        {
            StatusFilter = statusFilter,
            FromDate = normalizedFrom,
            ToDate = normalizedTo,
            Sort = sort,
            TotalAll = allStats.Count,
            ActiveCount = allStats.Count(x => x.TrangThai == TrangThaiTaiKhoan.HoatDong),
            LockedCount = allStats.Count(x => x.TrangThai == TrangThaiTaiKhoan.BiKhoa),
            WithBookingsCount = allStats.Count(x => x.LanDangNhapCuoi.HasValue),
            Page = page,
            TotalPages = totalPages,
            TotalFiltered = totalFiltered,
            PageSize = PageSize
        });
    }

    [HttpPost("tao"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(
        string name,
        string username,
        string email,
        string? phone,
        string? staffCode,
        string password,
        string? q,
        CancellationToken ct)
    {
        name = (name ?? string.Empty).Trim();
        username = (username ?? string.Empty).Trim();
        email = (email ?? string.Empty).Trim().ToLowerInvariant();
        phone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        staffCode = string.IsNullOrWhiteSpace(staffCode) ? null : staffCode.Trim().ToUpperInvariant();
        password = (password ?? string.Empty).Trim();

        if (name.Length is 0 or > 150 || username.Length is < 3 or > 50 || email.Length is 0 or > 150 || password.Length < 6)
        {
            TempData["StaffError"] = UiLanguage.T(
                "Vui lòng nhập đầy đủ họ tên, tên đăng nhập (từ 3 ký tự), email hợp lệ và mật khẩu (từ 6 ký tự).",
                "Enter full name, username (3+ chars), valid email and password (6+ chars).");
            return RedirectToAction(nameof(Index), new { q, dialog = "create" });
        }

        if (await db.TaiKhoans.AnyAsync(a => a.TenDangNhap.ToLower() == username.ToLower() || a.Email.ToLower() == email, ct))
        {
            TempData["StaffError"] = UiLanguage.T(
                "Tên đăng nhập hoặc email đã được sử dụng.",
                "Username or email is already in use.");
            return RedirectToAction(nameof(Index), new { q, dialog = "create" });
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = new TaiKhoan
        {
            TenDangNhap = username,
            MatKhauHash = PasswordHelper.Hash(password),
            HoTen = name,
            Email = email,
            SoDienThoai = phone,
            MaNhanSu = staffCode,
            VaiTro = VaiTro.Staff,
            QuyenQuanLy = QuyenQuanLy.Khong,
            TrangThai = TrangThaiTaiKhoan.HoatDong,
            NgayTao = DateTimeOffset.UtcNow
        };
        db.TaiKhoans.Add(account);
        await db.SaveChangesAsync(ct);

        await accounts.GhiNhatKyAsync(User.TaiKhoanId(), User.DisplayName(), User.FindFirstValue(ClaimTypes.Role)!,
            "Phát hành tài khoản Staff", $"{account.HoTen} ({account.TenDangNhap})", KetQuaNhatKy.ThanhCong,
            HttpContext.Connection.RemoteIpAddress?.ToString(), $"Mã NV: {account.MaNhanSu ?? "—"} · Email: {account.Email}", ct);
        await transaction.CommitAsync(ct);

        TempData["StaffMessage"] = UiLanguage.T(
            $"Đã phát hành tài khoản Staff cho {account.HoTen} (tên đăng nhập: {account.TenDangNhap} · mật khẩu: {password}).",
            $"Issued Staff account for {account.HoTen} (username: {account.TenDangNhap} · password: {password}).");
        return RedirectToAction(nameof(Index), new { q });
    }

    [HttpPost("{id:int}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(
        int id,
        string name,
        string email,
        string? phone,
        string? staffCode,
        string? q,
        CancellationToken ct)
    {
        name = (name ?? string.Empty).Trim();
        email = (email ?? string.Empty).Trim().ToLowerInvariant();
        phone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        staffCode = string.IsNullOrWhiteSpace(staffCode) ? null : staffCode.Trim().ToUpperInvariant();

        if (name.Length is 0 or > 150 || email.Length is 0 or > 150 || phone?.Length > 20)
        {
            TempData["StaffError"] = UiLanguage.T("Vui lòng kiểm tra lại họ tên, email và số điện thoại.", "Check full name, email and phone.");
            return RedirectToAction(nameof(Index), new { q, id, dialog = "edit" });
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var entity = await StaffOnly.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (entity is null) return NotFound();

        if (await db.TaiKhoans.AnyAsync(a => a.Id != id && a.Email.ToLower() == email, ct))
        {
            TempData["StaffError"] = UiLanguage.T("Email đã được tài khoản khác sử dụng.", "Email is already used by another account.");
            return RedirectToAction(nameof(Index), new { q, id, dialog = "edit" });
        }

        entity.HoTen = name;
        entity.Email = email;
        entity.SoDienThoai = phone;
        entity.MaNhanSu = staffCode;
        await db.SaveChangesAsync(ct);

        await accounts.GhiNhatKyAsync(User.TaiKhoanId(), User.DisplayName(), User.FindFirstValue(ClaimTypes.Role)!,
            "Cập nhật tài khoản Staff", $"#{id} ({entity.TenDangNhap})", KetQuaNhatKy.ThanhCong,
            HttpContext.Connection.RemoteIpAddress?.ToString(), $"Họ tên: {entity.HoTen} · Mã NV: {entity.MaNhanSu ?? "—"}", ct);
        await transaction.CommitAsync(ct);

        TempData["StaffMessage"] = UiLanguage.T($"Đã cập nhật thông tin tài khoản Staff {entity.HoTen}.", $"Updated Staff account {entity.HoTen}.");
        return RedirectToAction(nameof(Index), new { q });
    }

    [HttpPost("{id:int}/mat-khau"), ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetPassword(int id, string newPassword, string? q, CancellationToken ct)
    {
        newPassword = (newPassword ?? string.Empty).Trim();
        if (newPassword.Length < 6 || newPassword.Length > 100)
        {
            TempData["StaffError"] = UiLanguage.T("Mật khẩu mới phải có ít nhất 6 ký tự.", "New password must be at least 6 characters.");
            return RedirectToAction(nameof(Index), new { q, id, dialog = "password" });
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var entity = await StaffOnly.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (entity is null) return NotFound();

        entity.MatKhauHash = PasswordHelper.Hash(newPassword);
        await db.SaveChangesAsync(ct);

        await accounts.GhiNhatKyAsync(User.TaiKhoanId(), User.DisplayName(), User.FindFirstValue(ClaimTypes.Role)!,
            "Cấp phát mật khẩu mới cho Staff", $"#{id} ({entity.TenDangNhap})", KetQuaNhatKy.ThanhCong,
            HttpContext.Connection.RemoteIpAddress?.ToString(), "Đặt lại mật khẩu đăng nhập", ct);
        await transaction.CommitAsync(ct);

        TempData["StaffMessage"] = UiLanguage.T(
            $"Đã cấp phát mật khẩu mới cho Staff {entity.HoTen} ({entity.TenDangNhap}): {newPassword}",
            $"Issued new password for Staff {entity.HoTen} ({entity.TenDangNhap}): {newPassword}");
        return RedirectToAction(nameof(Index), new { q });
    }

    [HttpPost("{id:int}/trang-thai"), ValidateAntiForgeryToken]
    public async Task<IActionResult> SetStatus(int id, string status, string? q, CancellationToken ct)
    {
        if (!Enum.TryParse<TrangThaiTaiKhoan>(status, out var target) || !Enum.IsDefined(target) || target.ToString() != status)
            return BadRequest();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var entity = await StaffOnly.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (entity is null) return NotFound();

        entity.TrangThai = target;
        await db.SaveChangesAsync(ct);

        await accounts.GhiNhatKyAsync(User.TaiKhoanId(), User.DisplayName(), User.FindFirstValue(ClaimTypes.Role)!,
            target == TrangThaiTaiKhoan.BiKhoa ? "Khóa tài khoản Staff" : "Mở khóa tài khoản Staff",
            $"#{id} ({entity.TenDangNhap})", KetQuaNhatKy.ThanhCong,
            HttpContext.Connection.RemoteIpAddress?.ToString(), $"Trạng thái {target}", ct);
        await transaction.CommitAsync(ct);

        TempData["StaffMessage"] = target == TrangThaiTaiKhoan.BiKhoa
            ? UiLanguage.T($"Đã khóa tài khoản Staff {entity.HoTen}.", $"Locked Staff account {entity.HoTen}.")
            : UiLanguage.T($"Đã mở khóa tài khoản Staff {entity.HoTen}.", $"Unlocked Staff account {entity.HoTen}.");
        return RedirectToAction(nameof(Index), new { q });
    }
}
