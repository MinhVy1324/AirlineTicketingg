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
[Route("quan-ly/khach-hang")]
public sealed class CustomerAccountsController(AppDbContext db, TaiKhoanBUS accounts) : Controller
{
    private const int PageSize = 15;
    private static readonly TimeSpan Vn = TimeSpan.FromHours(7);

    private IQueryable<TaiKhoan> Customers => db.TaiKhoans.Where(a => a.VaiTro == VaiTro.KhachHang);

    [HttpGet]
    public async Task<IActionResult> Index(
        string? q,
        string? trangThai,
        string? tuNgay,
        string? denNgay,
        string? datVe,
        string? sapXep,
        int trang = 1,
        CancellationToken ct = default)
    {
        var allStats = await Customers.AsNoTracking()
            .Select(a => new
            {
                a.TrangThai,
                HasBooking = a.KhachHangId.HasValue && db.DatVes.Any(d => d.KhachHangId == a.KhachHangId.Value)
            })
            .ToListAsync(ct);

        var list = Customers.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            list = list.Where(a => a.HoTen.ToLower().Contains(term)
                || a.TenDangNhap.ToLower().Contains(term)
                || (a.GmailLienHe != null && a.GmailLienHe.ToLower().Contains(term))
                || a.Email.ToLower().Contains(term)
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

        var bookingFilter = (datVe ?? string.Empty).Trim().ToLowerInvariant();
        if (bookingFilter == "co")
        {
            list = list.Where(a => a.KhachHangId.HasValue && db.DatVes.Any(d => d.KhachHangId == a.KhachHangId.Value));
        }
        else if (bookingFilter == "chua")
        {
            list = list.Where(a => !a.KhachHangId.HasValue || !db.DatVes.Any(d => d.KhachHangId == a.KhachHangId.Value));
        }
        else
        {
            bookingFilter = string.Empty;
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
                a.Email.EndsWith(TaiKhoan.InternalEmailSuffix) ? a.GmailLienHe : a.Email,
                a.SoDienThoai,
                a.TrangThai,
                null,
                a.NgayTao,
                a.LanDangNhapCuoi,
                a.KhachHangId.HasValue ? db.DatVes.Count(d => d.KhachHangId == a.KhachHangId.Value) : 0))
            .ToListAsync(ct);

        return View(new CustomerAccountList(q, rows)
        {
            StatusFilter = statusFilter,
            FromDate = normalizedFrom,
            ToDate = normalizedTo,
            BookingFilter = bookingFilter,
            Sort = sort,
            TotalAll = allStats.Count,
            ActiveCount = allStats.Count(x => x.TrangThai == TrangThaiTaiKhoan.HoatDong),
            LockedCount = allStats.Count(x => x.TrangThai == TrangThaiTaiKhoan.BiKhoa),
            WithBookingsCount = allStats.Count(x => x.HasBooking),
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
        string password,
        string? q,
        CancellationToken ct)
    {
        name = (name ?? string.Empty).Trim();
        username = (username ?? string.Empty).Trim();
        email = (email ?? string.Empty).Trim().ToLowerInvariant();
        phone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        password = (password ?? string.Empty).Trim();

        if (name.Length is 0 or > 150 || username.Length is < 3 or > 50 || email.Length is 0 or > 150 || password.Length < 6)
        {
            TempData["CustomerError"] = UiLanguage.T(
                "Vui lòng nhập đầy đủ họ tên, tên đăng nhập (từ 3 ký tự), email hợp lệ và mật khẩu (từ 6 ký tự).",
                "Enter full name, username (3+ chars), valid email and password (6+ chars).");
            return RedirectToAction(nameof(Index), new { q, dialog = "create" });
        }

        if (await db.TaiKhoans.AnyAsync(a => a.TenDangNhap.ToLower() == username.ToLower() || a.Email.ToLower() == email, ct))
        {
            TempData["CustomerError"] = UiLanguage.T(
                "Tên đăng nhập hoặc email đã tồn tại trong hệ thống.",
                "Username or email already exists.");
            return RedirectToAction(nameof(Index), new { q, dialog = "create" });
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var khach = await db.KhachHangs.FirstOrDefaultAsync(k => k.Email.ToLower() == email, ct);
        if (khach is null)
        {
            khach = new KhachHang
            {
                HoTen = name,
                Email = email,
                SoDienThoai = phone ?? string.Empty,
                NgayTao = now
            };
            db.KhachHangs.Add(khach);
            await db.SaveChangesAsync(ct);
        }

        var account = new TaiKhoan
        {
            TenDangNhap = username,
            MatKhauHash = PasswordHelper.Hash(password),
            HoTen = name,
            Email = email,
            SoDienThoai = phone,
            VaiTro = VaiTro.KhachHang,
            QuyenQuanLy = QuyenQuanLy.Khong,
            TrangThai = TrangThaiTaiKhoan.HoatDong,
            KhachHangId = khach.Id,
            NgayTao = now
        };
        db.TaiKhoans.Add(account);
        await db.SaveChangesAsync(ct);

        await accounts.GhiNhatKyAsync(User.TaiKhoanId(), User.DisplayName(), User.FindFirstValue(ClaimTypes.Role)!,
            "Phát hành tài khoản khách hàng", $"{account.HoTen} ({account.TenDangNhap})", KetQuaNhatKy.ThanhCong,
            HttpContext.Connection.RemoteIpAddress?.ToString(), $"Email {account.Email}", ct);
        await transaction.CommitAsync(ct);

        TempData["CustomerMessage"] = UiLanguage.T(
            $"Đã phát hành tài khoản khách hàng {account.HoTen} (tên đăng nhập: {account.TenDangNhap}).",
            $"Issued customer account for {account.HoTen} (username: {account.TenDangNhap}).");
        return RedirectToAction(nameof(Index), new { q });
    }

    [HttpPost("{id:int}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(
        int id,
        string name,
        string? email,
        string? phone,
        string? status,
        string? newPassword,
        string? q,
        CancellationToken ct)
    {
        name = name?.Trim() ?? "";
        phone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        email = string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();
        newPassword = string.IsNullOrWhiteSpace(newPassword) ? null : newPassword.Trim();
        var state = TrangThaiTaiKhoan.HoatDong;
        if (name.Length is 0 or > 150 || name.Any(char.IsControl) || phone?.Length > 20 ||
            (phone != null && !new System.ComponentModel.DataAnnotations.PhoneAttribute().IsValid(phone))
            || (newPassword != null && newPassword.Length < 6)
            || (status != null && (!Enum.TryParse(status, out state) || state.ToString() != status || !Enum.IsDefined(state))))
        {
            TempData["CustomerEditError"] = true;
            TempData["CustomerEnteredName"] = name;
            TempData["CustomerEnteredPhone"] = phone;
            return RedirectToAction(nameof(Index), new { q, id, dialog = "edit" });
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var entity = await Customers.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (entity is null) return NotFound();

        entity.HoTen = name;
        entity.SoDienThoai = phone;
        if (email is not null)
        {
            if (entity.UsesUsernameRegistration())
            {
                entity.GmailLienHe = email;
            }
            else if (!string.Equals(entity.Email, email, StringComparison.OrdinalIgnoreCase)
                && !await db.TaiKhoans.AnyAsync(a => a.Id != id && a.Email.ToLower() == email, ct))
            {
                entity.Email = email;
            }
        }
        if (status != null) entity.TrangThai = state;
        if (newPassword != null) entity.MatKhauHash = PasswordHelper.Hash(newPassword);

        await db.SaveChangesAsync(ct);
        await accounts.GhiNhatKyAsync(User.TaiKhoanId(), User.DisplayName(), User.FindFirstValue(ClaimTypes.Role)!,
            "Cập nhật tài khoản khách hàng", $"#{id} ({entity.TenDangNhap})", KetQuaNhatKy.ThanhCong,
            HttpContext.Connection.RemoteIpAddress?.ToString(),
            newPassword != null ? "Cập nhật thông tin & cấp mật khẩu mới" : "Cập nhật thông tin", ct);
        await transaction.CommitAsync(ct);

        TempData["CustomerMessage"] = UiLanguage.T(
            newPassword != null
                ? $"Đã cập nhật tài khoản và cấp mật khẩu mới cho {name}."
                : $"Đã cập nhật tài khoản của {name}.",
            newPassword != null
                ? $"Updated account and issued new password for {name}."
                : $"Updated the account for {name}.");
        return RedirectToAction(nameof(Index), new { q });
    }

    [HttpPost("{id:int}/trang-thai"), ValidateAntiForgeryToken]
    public async Task<IActionResult> SetStatus(int id, string status, string? q, CancellationToken ct)
    {
        if (!Enum.TryParse<TrangThaiTaiKhoan>(status, out var target) || !Enum.IsDefined(target) || target.ToString() != status)
            return BadRequest();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = Customers.Where(a => a.Id == id);
        var changed = await account.Where(a => a.TrangThai != target)
            .ExecuteUpdateAsync(update => update.SetProperty(a => a.TrangThai, target), ct);
        var name = await account.Select(a => a.HoTen).SingleOrDefaultAsync(ct);
        if (name == null) return NotFound();
        if (changed > 0)
            await accounts.GhiNhatKyAsync(User.TaiKhoanId(), User.DisplayName(), User.FindFirstValue(ClaimTypes.Role)!,
                target == TrangThaiTaiKhoan.BiKhoa ? "Khóa tài khoản khách hàng" : "Mở khóa tài khoản khách hàng",
                $"#{id}", KetQuaNhatKy.ThanhCong, HttpContext.Connection.RemoteIpAddress?.ToString(), $"Trạng thái {target}", ct);
        await transaction.CommitAsync(ct);
        TempData["CustomerMessage"] = target == TrangThaiTaiKhoan.BiKhoa
            ? UiLanguage.T($"Đã khóa tài khoản khách hàng {name}.", $"Locked customer account {name}.")
            : UiLanguage.T($"Đã mở khóa tài khoản khách hàng {name}.", $"Unlocked customer account {name}.");
        return RedirectToAction(nameof(Index), new { q });
    }
}
