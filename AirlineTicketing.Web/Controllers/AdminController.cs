using System.Globalization;
using AirlineTicketing.BUS;
using AirlineTicketing.DAL;
using AirlineTicketing.Domain;
using AirlineTicketing.Web.Infrastructure;
using AirlineTicketing.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static AirlineTicketing.Web.Infrastructure.UiLanguage;

namespace AirlineTicketing.Web.Controllers;

[Authorize(Roles = AppRoles.Admin)]
public class AdminController(AppDbContext db) : Controller
{
    private static readonly TimeSpan Vn = TimeSpan.FromHours(7);
    private static readonly CultureInfo ViCulture = CultureInfo.GetCultureInfo("vi-VN");

    [HttpGet("/admin")]
    public async Task<IActionResult> Index(
        string? cheDo,
        int? thang,
        int? quy,
        int? nam,
        CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var nowVn = now.ToOffset(Vn);
        var mode = cheDo?.Trim().ToLowerInvariant() switch
        {
            "quy" or "quarter" => "quy",
            "nam" or "year" => "nam",
            _ => "thang"
        };

        var selectedYear = nam is >= 2 and <= 9998 ? nam.Value : nowVn.Year;
        var selectedMonth = thang is >= 1 and <= 12 ? thang.Value : nowVn.Month;
        var selectedQuarter = quy is >= 1 and <= 4 ? quy.Value : ((nowVn.Month - 1) / 3) + 1;

        DateTimeOffset from;
        DateTimeOffset to;
        DateTimeOffset prevFrom;
        DateTimeOffset trendStart;
        DateTimeOffset trendEnd;
        string periodText;
        string periodLabel;
        string revenueTitle;
        string revenueSubtitle;
        string reportHref;

        var buckets = new List<(string Label, DateTimeOffset From, DateTimeOffset To, bool IsCurrent)>();

        if (mode == "nam")
        {
            from = new DateTimeOffset(selectedYear, 1, 1, 0, 0, 0, Vn);
            to = from.AddYears(1);
            prevFrom = from.AddYears(-1);
            trendStart = from;
            trendEnd = to;
            periodText = T($"Năm {selectedYear}", $"Year {selectedYear}");
            periodLabel = T("năm", "year");
            revenueTitle = T($"Doanh thu 12 tháng năm {selectedYear}", $"Monthly revenue ({selectedYear})");
            revenueSubtitle = T($"Tháng 01–12/{selectedYear} · Doanh thu gộp", $"Jan–Dec {selectedYear} · Gross revenue");
            reportHref = $"/quan-ly/bao-cao?cheDo=nam&nam={selectedYear}";
            for (var m = 1; m <= 12; m++)
            {
                var mStart = new DateTimeOffset(selectedYear, m, 1, 0, 0, 0, Vn);
                buckets.Add(($"T{m:00}", mStart, mStart.AddMonths(1), selectedYear == nowVn.Year && m == nowVn.Month));
            }
        }
        else if (mode == "quy")
        {
            var startMonth = (selectedQuarter - 1) * 3 + 1;
            from = new DateTimeOffset(selectedYear, startMonth, 1, 0, 0, 0, Vn);
            to = from.AddMonths(3);
            prevFrom = from.AddMonths(-3);
            trendStart = new DateTimeOffset(selectedYear, 1, 1, 0, 0, 0, Vn);
            trendEnd = trendStart.AddYears(1);
            periodText = T($"Quý {selectedQuarter}/{selectedYear}", $"Q{selectedQuarter}/{selectedYear}");
            periodLabel = T("quý", "quarter");
            revenueTitle = T($"Doanh thu 4 quý năm {selectedYear}", $"Quarterly revenue ({selectedYear})");
            revenueSubtitle = T($"Quý 1–Quý 4/{selectedYear} · Đang chọn Quý {selectedQuarter}", $"Q1–Q4/{selectedYear} · Active Q{selectedQuarter}");
            reportHref = $"/quan-ly/bao-cao?cheDo=quy&quy={selectedQuarter}&nam={selectedYear}";
            for (var q = 1; q <= 4; q++)
            {
                var qStart = new DateTimeOffset(selectedYear, (q - 1) * 3 + 1, 1, 0, 0, 0, Vn);
                buckets.Add(($"Q{q}", qStart, qStart.AddMonths(3), q == selectedQuarter));
            }
        }
        else
        {
            from = new DateTimeOffset(selectedYear, selectedMonth, 1, 0, 0, 0, Vn);
            to = from.AddMonths(1);
            prevFrom = from.AddMonths(-1);
            trendStart = from.AddMonths(-5);
            trendEnd = to;
            periodText = T($"Tháng {selectedMonth:00}/{selectedYear}", $"Month {selectedMonth:00}/{selectedYear}");
            periodLabel = T("tháng", "month");
            revenueTitle = T("Doanh thu theo tháng", "Monthly revenue");
            revenueSubtitle = T($"Tháng {trendStart:MM/yyyy}–{from:MM/yyyy} · Doanh thu gộp", $"{trendStart:MM/yyyy}–{from:MM/yyyy} · Gross revenue");
            reportHref = $"/quan-ly/bao-cao?cheDo=thang&thang={selectedMonth}&nam={selectedYear}";
            for (var offset = 0; offset < 6; offset++)
            {
                var mStart = trendStart.AddMonths(offset);
                buckets.Add(($"T{mStart:MM}", mStart, mStart.AddMonths(1), mStart == from));
            }
        }

        var report = await new ThongKeBUS(db).LayBaoCaoAsync(from, to, prevFrom, trendStart, trendEnd, null, null, null, ct);
        var activeAccounts = await db.TaiKhoans.CountAsync(a => a.TrangThai == TrangThaiTaiKhoan.HoatDong, ct);
        var recent = await db.NhatKyHoatDongs.AsNoTracking().OrderByDescending(n => n.ThoiGian).Take(6).ToListAsync(ct);

        var bucketAmounts = buckets.Select(b => (
            b.Label,
            b.IsCurrent,
            Amount: report.XuHuongThu.Where(x => x.GhiNhanLuc >= b.From && x.GhiNhanLuc < b.To).Sum(x => x.SoTien)
        )).ToArray();

        var maxAmount = bucketAmounts.Length == 0 ? 0m : bucketAmounts.Max(b => b.Amount);
        decimal scale = 1m;
        string unitLabel = "VND";
        if (maxAmount >= 1_000_000_000m)
        {
            scale = 1_000_000_000m;
            unitLabel = T("tỷ VND", "billion VND");
        }
        else if (maxAmount >= 1_000_000m)
        {
            scale = 1_000_000m;
            unitLabel = T("triệu VND", "million VND");
        }
        else if (maxAmount >= 1_000m)
        {
            scale = 1_000m;
            unitLabel = T("nghìn VND", "thousand VND");
        }

        var minYear = Math.Min(nowVn.Year - 4, selectedYear);
        var maxYear = Math.Max(nowVn.Year + 1, selectedYear);

        return View(new AdminOverviewViewModel
        {
            StatusMeta = T($"Cập nhật {nowVn:HH:mm}, {nowVn:dd/MM/yyyy} (dữ liệu thực)", $"Updated at {nowVn:HH:mm} on {nowVn:dd/MM/yyyy} (live data)"),
            PeriodText = periodText,
            FilterMode = mode,
            SelectedMonth = selectedMonth,
            SelectedQuarter = selectedQuarter,
            SelectedYear = selectedYear,
            MonthOptions = Enumerable.Range(1, 12)
                .Select(m => new ManagerSelectOption(m.ToString(CultureInfo.InvariantCulture), T($"Tháng {m:00}", $"Month {m:00}"), m == selectedMonth))
                .ToArray(),
            QuarterOptions = Enumerable.Range(1, 4)
                .Select(q => new ManagerSelectOption(q.ToString(CultureInfo.InvariantCulture), T($"Quý {q} (T{(q - 1) * 3 + 1}–T{q * 3})", $"Q{q}"), q == selectedQuarter))
                .ToArray(),
            YearOptions = Enumerable.Range(minYear, maxYear - minYear + 1)
                .Reverse()
                .Select(y => new ManagerSelectOption(y.ToString(CultureInfo.InvariantCulture), T($"Năm {y}", $"{y}"), y == selectedYear))
                .ToArray(),
            Kpis = new[]
            {
                new AdminKpi(T($"Doanh thu gộp ({periodLabel})", $"Gross revenue ({periodLabel})"), Money.Vnd(report.DaThu), T($"Thu ròng: {Money.Vnd(report.ThuRong)}", $"Net revenue: {Money.Vnd(report.ThuRong)}"), report.ThuRong >= 0 ? "success" : "warning", "chart"),
                new AdminKpi(T($"Vé đã xuất ({periodLabel})", $"Tickets issued ({periodLabel})"), report.VeDaXuat.ToString("N0"), T($"Kỳ trước: {report.VeDaXuatKyTruoc:N0} vé", $"Previous: {report.VeDaXuatKyTruoc:N0} tickets"), "success", "ticket"),
                new AdminKpi(T("Tài khoản hoạt động", "Active accounts"), activeAccounts.ToString("N0"), T("Từ bảng TaiKhoans", "From account records"), "info", "users"),
                new AdminKpi(T("Chuyến bay trong hệ thống", "Flights in system"), (await db.ChuyenBays.CountAsync(ct)).ToString("N0"), T("Tổng bản ghi", "Total records"), "success", "activity")
            },
            Activity = recent.Select(n => new AdminActivityRow(
                n.ThoiGian.ToOffset(Vn).ToString("HH:mm"),
                n.TenNguoiDung, $"{n.HanhDong} · {n.DoiTuong}",
                n.KetQua.ToString(), n.KetQua == KetQuaNhatKy.ThanhCong ? "success" : "danger")).ToList(),
            Attention = new[]
            {
                new AdminAttentionItem("alert", T("Dữ liệu đang lấy từ cơ sở dữ liệu", "Database connection"), T("Các trang admin hiển thị số liệu thực từ PostgreSQL.", "The admin dashboard uses live PostgreSQL data."), "info", T("Xem báo cáo chi tiết", "View detailed reports"), reportHref)
            },
            Health = new[]
            {
                new AdminHealthRow(T("Cơ sở dữ liệu", "Database"), T("Đang kết nối", "Connected")),
                new AdminHealthRow(T("Tài khoản seed", "Demo accounts"), activeAccounts > 0 ? T("Có dữ liệu", "Available") : T("Chưa có dữ liệu", "No data")),
                new AdminHealthRow(T("Nhật ký", "Log"), recent.Count > 0 ? T("Có bản ghi", "Entries available") : T("Chưa có bản ghi", "No entries"))
            },
            RevenueTitle = revenueTitle,
            RevenueSubtitle = revenueSubtitle,
            RevenueLinkText = T("Xem báo cáo chi tiết", "View detailed reports"),
            RevenueLinkHref = reportHref,
            ChartUnitText = $"{T("Đơn vị:", "Unit:")} {unitLabel}",
            Revenue = bucketAmounts.Select(b =>
            {
                var scaled = b.Amount / scale;
                var valueText = scale >= 1_000_000m
                    ? scaled.ToString("0.##", ViCulture)
                    : scaled.ToString("N0", ViCulture);
                return new AdminRevenuePoint(b.Label, valueText, scaled, b.IsCurrent);
            }).ToArray()
        });
    }

    private async Task<AdminAccountsViewModel> BuildAccountsVmAsync(int? id, CancellationToken ct, bool showLock = false, bool showForm = false, AdminAccountFormViewModel? form = null, string? msg = null, string tone = "info")
    {
        var query = db.TaiKhoans.AsNoTracking();
        var search = Request.Query["q"].ToString().Trim().ToLowerInvariant();
        if (search.Length != 0)
            query = query.Where(a => a.HoTen.ToLower().Contains(search) || a.TenDangNhap.ToLower().Contains(search)
                || a.Email.ToLower().Contains(search) || (a.GmailLienHe != null && a.GmailLienHe.ToLower().Contains(search)));
        if (Enum.TryParse<VaiTro>(Request.Query["vai-tro"], out var role) && Enum.IsDefined(role))
            query = query.Where(a => a.VaiTro == role);
        if (Enum.TryParse<TrangThaiTaiKhoan>(Request.Query["trang-thai"], out var status) && Enum.IsDefined(status))
            query = query.Where(a => a.TrangThai == status);
        const int pageSize = 20;
        var list = await query.OrderByDescending(a => a.NgayTao).ToListAsync(ct);
        var selected = list.FirstOrDefault(a => a.Id == id);
        var totalCount = list.Count;
        var totalPages = Math.Max(1, (totalCount + pageSize - 1) / pageSize);
        var page = int.TryParse(Request.Query["trang"], out var reqPage) ? Math.Clamp(reqPage, 1, totalPages) : 1;
        var pageItems = list.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        var rows = pageItems.Select(a => new AdminAccountRow(
            a.HoTen, a.UsesUsernameRegistration() ? a.GmailLienHe ?? a.TenDangNhap : a.Email, a.VaiTro.ToString(),
            a.TrangThai == TrangThaiTaiKhoan.HoatDong ? T("Hoạt động", "Active") : T("Đã khóa", "Locked"),
            a.TrangThai == TrangThaiTaiKhoan.HoatDong ? "success" : "danger",
            a.LanDangNhapCuoi?.ToOffset(Vn).ToString("dd/MM/yyyy HH:mm") ?? "—",
            T("Xem thông tin", "View details"), $"/admin/tai-khoan?id={a.Id}&trang={page}", a.Id == id, a.Id,
            a.TrangThai == TrangThaiTaiKhoan.BiKhoa)).ToList();

        var detail = selected == null ? new AdminAccountDetailViewModel() : new AdminAccountDetailViewModel
        {
            Id = selected.Id,
            Title = selected.HoTen,
            Subtitle = $"{selected.MaNhanSu ?? selected.TenDangNhap} · {selected.Email}",
            Fields = new[]
            {
                new AdminDetailField(T("Mã tài khoản", "Account ID"), selected.Id.ToString()),
                new AdminDetailField(T("Vai trò", "Role"), selected.VaiTro.ToString()),
                new AdminDetailField(T("Trạng thái", "Status"), selected.TrangThai == TrangThaiTaiKhoan.HoatDong ? T("Hoạt động", "Active") : T("Đã khóa", "Locked")),
                new AdminDetailField(T("Tên đăng nhập", "Username"), selected.TenDangNhap),
                new AdminDetailField("Email", selected.UsesUsernameRegistration() ? selected.GmailLienHe ?? "—" : selected.Email),
                new AdminDetailField(T("Điện thoại", "Phone"), selected.SoDienThoai ?? "—"),
                new AdminDetailField(T("Đăng nhập cuối", "Last sign-in"), selected.LanDangNhapCuoi?.ToOffset(Vn).ToString("dd/MM/yyyy HH:mm") ?? "—")
            },
            PrimaryActionHref = $"/admin/tai-khoan/sua",
            DangerActionText = selected.TrangThai == TrangThaiTaiKhoan.HoatDong ? T("Khóa tài khoản", "Lock account") : T("Mở khóa tài khoản", "Unlock account"),
            DangerActionHref = $"/admin/tai-khoan/khoa?id={selected.Id}"
        };

        var lockDialog = new AdminLockDialogViewModel();
        if (showLock && selected != null)
        {
            var isLocking = selected.TrangThai == TrangThaiTaiKhoan.HoatDong;
            lockDialog = new AdminLockDialogViewModel
            {
                IsLocking = isLocking,
                AccountName = selected.HoTen,
                Email = selected.Email,
                RoleStatus = $"{selected.VaiTro} · {(isLocking ? T("Hoạt động", "Active") : T("Đã khóa", "Locked"))}",
                Reason = isLocking ? "Tạm ngừng quyền truy cập theo yêu cầu quản trị." : "Mở lại quyền truy cập theo xác nhận.",
                SubmitHref = "/admin/tai-khoan/khoa",
                CancelHref = $"/admin/tai-khoan?id={selected.Id}"
            };
        }

        return new AdminAccountsViewModel
        {
            Stats = new[]
            {
                new AdminKpi(T("Tất cả tài khoản", "All accounts"), list.Count.ToString("N0"), T("Theo DB", "Database"), "info", "users"),
                new AdminKpi(T("Hoạt động", "Active"), list.Count(a => a.TrangThai == TrangThaiTaiKhoan.HoatDong).ToString("N0"), "", "success", "check-circle"),
                new AdminKpi(T("Đã khóa", "Locked"), list.Count(a => a.TrangThai != TrangThaiTaiKhoan.HoatDong).ToString("N0"), "", "warning", "lock"),
                new AdminKpi(T("Nội bộ", "Staff"), list.Count(a => a.VaiTro != VaiTro.KhachHang).ToString("N0"), "Admin / Manager / Staff", "info", "id-card")
            },
            Accounts = rows,
            ResultText = totalCount == 0
                ? T("Không có tài khoản phù hợp", "No matching accounts")
                : T($"Hiển thị {((page - 1) * pageSize) + 1}–{Math.Min(totalCount, ((page - 1) * pageSize) + rows.Count)} / {totalCount} tài khoản · Trang {page}/{totalPages}",
                    $"Showing {((page - 1) * pageSize) + 1}–{Math.Min(totalCount, ((page - 1) * pageSize) + rows.Count)} of {totalCount} accounts · Page {page}/{totalPages}"),
            Page = page,
            TotalPages = totalPages,
            TotalCount = totalCount,
            PageSize = pageSize,
            Detail = detail,
            ShowLockDialog = showLock && selected != null,
            LockDialog = lockDialog,
            ShowFormDialog = showForm,
            Form = form ?? new AdminAccountFormViewModel(),
            Message = msg ?? (TempData["msg"] as string),
            MessageTone = string.IsNullOrWhiteSpace(msg) ? (TempData["tone"] as string ?? tone) : tone
        };
    }

    private IActionResult ReturnToAccountList(int id)
    {
        var values = new RouteValueDictionary { ["id"] = id };
        foreach (var key in new[] { "q", "vai-tro", "trang-thai" })
            if (!string.IsNullOrWhiteSpace(Request.Query[key])) values[key] = Request.Query[key].ToString();
        return RedirectToAction(nameof(Accounts), values);
    }

    [HttpGet("/admin/tai-khoan")]
    public async Task<IActionResult> Accounts(int? id, CancellationToken ct)
        => View(await BuildAccountsVmAsync(id, ct));

    [HttpGet("/admin/tai-khoan/khoa")]
    public async Task<IActionResult> LockAccount(int? id, CancellationToken ct)
    {
        if (!id.HasValue) return RedirectToAction(nameof(Accounts));
        return View("Accounts", await BuildAccountsVmAsync(id, ct, showLock: true));
    }

    [HttpPost("/admin/tai-khoan/khoa")][ValidateAntiForgeryToken]
    public async Task<IActionResult> LockAccount(IFormCollection form, CancellationToken ct)
    {
        var id = int.TryParse(form["id"].ToString(), out var parsed) ? parsed : (int?)null;
        if (!id.HasValue && int.TryParse(Request.Query["id"], out var qid)) id = qid;
        var reason = (form["reason"].ToString() ?? "").Trim();
        if (!id.HasValue) return RedirectToAction(nameof(Accounts));

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAccountChangesAsync(ct);
        var account = await db.TaiKhoans.FirstOrDefaultAsync(a => a.Id == id.Value, ct);
        if (account == null) return RedirectToAction(nameof(Accounts));

        var myId = User.TaiKhoanId();
        if (myId.HasValue && account.Id == myId.Value)
        {
            TempData["msg"] = T("Không thể tự khóa tài khoản đang đăng nhập.", "You cannot lock the account you are signed in to.");
            TempData["tone"] = "danger";
            return ReturnToAccountList(account.Id);
        }

        if (account.TrangThai == TrangThaiTaiKhoan.HoatDong && account.VaiTro == VaiTro.Admin)
        {
            var activeAdmins = await db.TaiKhoans.CountAsync(a => a.VaiTro == VaiTro.Admin && a.TrangThai == TrangThaiTaiKhoan.HoatDong && a.Id != account.Id, ct);
            if (activeAdmins <= 0)
            {
                TempData["msg"] = T("Không thể khóa Admin hoạt động cuối cùng.", "The last active administrator cannot be locked.");
                TempData["tone"] = "danger";
                return ReturnToAccountList(account.Id);
            }
        }

        var locking = account.TrangThai == TrangThaiTaiKhoan.HoatDong;
        if (form.TryGetValue("targetStatus", out var target) && target == account.TrangThai.ToString())
            return ReturnToAccountList(account.Id);
        account.TrangThai = locking ? TrangThaiTaiKhoan.BiKhoa : TrangThaiTaiKhoan.HoatDong;
        account.GhiChu = string.IsNullOrWhiteSpace(reason) ? account.GhiChu : (account.GhiChu == null ? reason : account.GhiChu + " | " + reason);
        await db.SaveChangesAsync(ct);
        await WriteAuditAsync(locking ? "Khóa tài khoản" : "Mở khóa tài khoản", $"{account.HoTen} ({account.TenDangNhap})", "Thành công", reason, ct);
        await transaction.CommitAsync(ct);
        TempData["msg"] = locking ? T("Đã khóa tài khoản.", "Account locked.") : T("Đã mở khóa tài khoản.", "Account unlocked.");
        TempData["tone"] = "success";
        return ReturnToAccountList(account.Id);
    }

    [HttpGet("/admin/tai-khoan/tao")]
    public async Task<IActionResult> CreateAccount(CancellationToken ct)
        => View("Accounts", await BuildAccountsVmAsync(null, ct, showForm: true, form: new AdminAccountFormViewModel()));

    [HttpGet("/admin/tai-khoan/sua")]
    public async Task<IActionResult> EditAccount(int? id, CancellationToken ct)
    {
        if (!id.HasValue) return RedirectToAction(nameof(Accounts));
        var a = await db.TaiKhoans.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id.Value, ct);
        if (a == null) return RedirectToAction(nameof(Accounts));
        return View("Accounts", await BuildAccountsVmAsync(id, ct, showForm: true, form: new AdminAccountFormViewModel
        {
            Id = a.Id,
            Title = T($"Chỉnh sửa tài khoản · {a.HoTen}", $"Edit account · {a.HoTen}"),
            SubmitHref = "/admin/tai-khoan/sua",
            CancelHref = $"/admin/tai-khoan?id={a.Id}",
            HoTen = a.HoTen, TenDangNhap = a.TenDangNhap, Email = a.Email,
            SoDienThoai = a.SoDienThoai ?? "", MaNhanSu = a.MaNhanSu ?? "",
            VaiTro = a.VaiTro.ToString(), QuyenQuanLy = a.QuyenQuanLy, TrangThai = a.TrangThai.ToString()
        }));
    }

    [HttpPost("/admin/tai-khoan/tao")][ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateAccount(IFormCollection form, CancellationToken ct)
    {
        var vm = ReadAccountForm(form);
        if (string.IsNullOrWhiteSpace(vm.HoTen) || string.IsNullOrWhiteSpace(vm.TenDangNhap) || string.IsNullOrWhiteSpace(vm.Email) || string.IsNullOrWhiteSpace(form["matKhau"].ToString()))
            return View("Accounts", await BuildAccountsVmAsync(null, ct, showForm: true, form: vm with { Error = T("Vui lòng nhập đầy đủ họ tên, tên đăng nhập, email và mật khẩu.", "Enter a full name, username, email and password.") }));
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAccountChangesAsync(ct);
        var email = vm.Email.Trim().ToLowerInvariant();
        if (await db.TaiKhoans.AnyAsync(a => a.TenDangNhap.ToLower() == vm.TenDangNhap.Trim().ToLower() || a.Email.ToLower() == email, ct))
            return View("Accounts", await BuildAccountsVmAsync(null, ct, showForm: true, form: vm with { Error = T("Tên đăng nhập hoặc email đã tồn tại.", "The username or email is already in use.") }));
        if (!ValidAccess(vm, out var vaiTro))
            return View("Accounts", await BuildAccountsVmAsync(null, ct, showForm: true, form: vm with { Error = InvalidAccessMessage }));
        if (!Enum.TryParse<TrangThaiTaiKhoan>(vm.TrangThai, out var trangThai) || !Enum.IsDefined(trangThai)) return BadRequest();
        var account = new TaiKhoan
        {
            TenDangNhap = vm.TenDangNhap.Trim(),
            MatKhauHash = PasswordHelper.Hash(form["matKhau"].ToString()!),
            HoTen = vm.HoTen.Trim(),
            Email = email,
            SoDienThoai = NullIfEmpty(vm.SoDienThoai),
            MaNhanSu = NullIfEmpty(vm.MaNhanSu),
            VaiTro = vaiTro,
            QuyenQuanLy = vaiTro == VaiTro.Manager ? vm.QuyenQuanLy : QuyenQuanLy.Khong,
            TrangThai = trangThai,
            NgayTao = DateTimeOffset.UtcNow
        };
        db.TaiKhoans.Add(account);
        await db.SaveChangesAsync(ct);
        await WriteAuditAsync("Tạo tài khoản", $"{account.HoTen} ({account.TenDangNhap})", "Thành công", $"Vai trò {account.VaiTro}", ct);
        await transaction.CommitAsync(ct);
        TempData["msg"] = T("Đã tạo tài khoản.", "Account created.");
        TempData["tone"] = "success";
        return ReturnToAccountList(account.Id);
    }

    [HttpPost("/admin/tai-khoan/sua")][ValidateAntiForgeryToken]
    public async Task<IActionResult> EditAccount(IFormCollection form, CancellationToken ct)
    {
        var vm = ReadAccountForm(form);
        if (vm.Id <= 0) return RedirectToAction(nameof(Accounts));
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAccountChangesAsync(ct);
        var account = await db.TaiKhoans.FirstOrDefaultAsync(a => a.Id == vm.Id, ct);
        if (account == null) return RedirectToAction(nameof(Accounts));
        if (string.IsNullOrWhiteSpace(vm.HoTen) || string.IsNullOrWhiteSpace(vm.Email))
            return View("Accounts", await BuildAccountsVmAsync(vm.Id, ct, showForm: true, form: vm with { Title = T($"Chỉnh sửa tài khoản · {account.HoTen}", $"Edit account · {account.HoTen}"), SubmitHref = "/admin/tai-khoan/sua", CancelHref = $"/admin/tai-khoan?id={vm.Id}", Error = T("Vui lòng nhập họ tên và email.", "Enter a full name and email.") }));
        var email = vm.Email.Trim().ToLowerInvariant();
        if (await db.TaiKhoans.AnyAsync(a => a.Email.ToLower() == email && a.Id != vm.Id, ct))
            return View("Accounts", await BuildAccountsVmAsync(vm.Id, ct, showForm: true, form: vm with { Title = T($"Chỉnh sửa tài khoản · {account.HoTen}", $"Edit account · {account.HoTen}"), SubmitHref = "/admin/tai-khoan/sua", CancelHref = $"/admin/tai-khoan?id={vm.Id}", Error = T("Email đã được sử dụng.", "The email is already in use.") }));
        if (!ValidAccess(vm, out var vaiTro))
            return View("Accounts", await BuildAccountsVmAsync(vm.Id, ct, showForm: true, form: vm with { Title = T("Chỉnh sửa tài khoản", "Edit account"), Error = InvalidAccessMessage }));
        var trangThai = account.TrangThai;
        if (form.ContainsKey("trangThai") && (!Enum.TryParse(vm.TrangThai, out trangThai) || !Enum.IsDefined(trangThai))) return BadRequest();
        if (account.Id == User.TaiKhoanId() && (vaiTro != VaiTro.Admin || trangThai != TrangThaiTaiKhoan.HoatDong))
            return View("Accounts", await BuildAccountsVmAsync(vm.Id, ct, showForm: true, form: vm with { Title = T("Chỉnh sửa tài khoản", "Edit account"), Error = T("Hãy giữ quyền Admin và trạng thái hoạt động cho tài khoản đang đăng nhập.", "Keep your signed-in administrator account active.") }));
        // protect last active admin from demotion/lock via edit
        var demotingLastAdmin = account.VaiTro == VaiTro.Admin && account.TrangThai == TrangThaiTaiKhoan.HoatDong && (vaiTro != VaiTro.Admin || trangThai != TrangThaiTaiKhoan.HoatDong)
            && await db.TaiKhoans.CountAsync(a => a.VaiTro == VaiTro.Admin && a.TrangThai == TrangThaiTaiKhoan.HoatDong && a.Id != account.Id, ct) <= 0;
        if (demotingLastAdmin)
            return View("Accounts", await BuildAccountsVmAsync(vm.Id, ct, showForm: true, form: vm with { Title = T($"Chỉnh sửa tài khoản · {account.HoTen}", $"Edit account · {account.HoTen}"), SubmitHref = "/admin/tai-khoan/sua", CancelHref = $"/admin/tai-khoan?id={vm.Id}", Error = T("Không thể hạ quyền hoặc khóa Admin hoạt động cuối cùng.", "The last active administrator must retain administrator access.") }));
        account.HoTen = vm.HoTen.Trim();
        account.Email = email;
        account.SoDienThoai = NullIfEmpty(vm.SoDienThoai);
        account.MaNhanSu = NullIfEmpty(vm.MaNhanSu);
        account.VaiTro = vaiTro;
        account.QuyenQuanLy = vaiTro == VaiTro.Manager ? vm.QuyenQuanLy : QuyenQuanLy.Khong;
        account.TrangThai = trangThai;
        var newPw = form["matKhau"].ToString();
        if (!string.IsNullOrWhiteSpace(newPw)) account.MatKhauHash = PasswordHelper.Hash(newPw);
        await db.SaveChangesAsync(ct);
        await WriteAuditAsync("Cập nhật tài khoản", $"{account.HoTen} ({account.TenDangNhap})", "Thành công", $"Vai trò {account.VaiTro} · Quyền quản lý {account.QuyenQuanLy}", ct);
        await transaction.CommitAsync(ct);
        TempData["msg"] = T("Đã cập nhật tài khoản.", "Account updated.");
        TempData["tone"] = "success";
        return ReturnToAccountList(account.Id);
    }

    private static AdminAccountFormViewModel ReadAccountForm(IFormCollection form) => new()
    {
        Id = int.TryParse(form["id"], out var id) ? id : 0,
        HoTen = form["hoTen"].ToString(),
        TenDangNhap = form["tenDangNhap"].ToString(),
        Email = form["email"].ToString(),
        SoDienThoai = form["soDienThoai"].ToString(),
        MaNhanSu = form["maNhanSu"].ToString(),
        VaiTro = form["vaiTro"].ToString(),
        QuyenQuanLy = (form["vanHanh"] == "on" ? QuyenQuanLy.VanHanh : 0)
            | (form["khuyenMai"] == "on" ? QuyenQuanLy.KhuyenMai : 0)
            | (form["khachHang"] == "on" ? QuyenQuanLy.TaiKhoanKhachHang : 0),
        TrangThai = string.IsNullOrWhiteSpace(form["trangThai"]) ? "HoatDong" : form["trangThai"].ToString(),
        SubmitHref = (int.TryParse(form["id"], out var id2) && id2 > 0) ? "/admin/tai-khoan/sua" : "/admin/tai-khoan/tao"
    };

    // Serialize role and status changes when checking for the last active administrator.
    private Task LockAccountChangesAsync(CancellationToken ct) => db.Database.IsNpgsql()
        ? db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(918273646)", ct)
        : Task.CompletedTask;

    private static string InvalidAccessMessage => T("Chọn vai trò hợp lệ và ít nhất một quyền cho Manager.", "Choose a valid role and at least one permission for a manager.");

    private static bool ValidAccess(AdminAccountFormViewModel vm, out VaiTro role) =>
        Enum.TryParse(vm.VaiTro, out role) && role.ToString() == vm.VaiTro && Enum.IsDefined(role)
        && (role != VaiTro.Manager || vm.QuyenQuanLy != QuyenQuanLy.Khong);

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    [HttpGet("/admin/vai-tro")]
    public async Task<IActionResult> Roles(CancellationToken ct)
    {
        var counts = await db.TaiKhoans.GroupBy(a => a.VaiTro).Select(g => new { Role = g.Key, Count = g.Count() }).ToListAsync(ct);
        int C(VaiTro r) => counts.FirstOrDefault(x => x.Role == r)?.Count ?? 0;
        return View(new AdminRolesViewModel
        {
            Roles = new[]
            {
                new AdminRoleCard("Admin", T($"{C(VaiTro.Admin)} tài khoản", $"{C(VaiTro.Admin)} accounts"), T("Toàn quyền quản trị", "Full administrator access")),
                new AdminRoleCard("Manager", T($"{C(VaiTro.Manager)} tài khoản", $"{C(VaiTro.Manager)} accounts"), T("Theo quyền Admin cấp cho từng tài khoản", "Permissions assigned per account")),
                new AdminRoleCard("Staff", T($"{C(VaiTro.Staff)} tài khoản", $"{C(VaiTro.Staff)} accounts"), T("Bán vé và thu tiền tại quầy", "Counter ticket sales and cash collection")),
                new AdminRoleCard(T("Khách hàng", "Customer"), T($"{C(VaiTro.KhachHang)} tài khoản", $"{C(VaiTro.KhachHang)} accounts"), T("Đặt vé và tra cứu", "Book and look up flights"))
            },
            Permissions = new[]
            {
                new AdminPermissionRow(T("Tài khoản & phân quyền", "Accounts & permissions"), "X · T · S · D", "—", T("X (cá nhân)", "X (personal)")),
                new AdminPermissionRow(T("Tạo khuyến mãi", "Create promotions"), "X · T", T("Khi được cấp", "When assigned"), "—"),
                new AdminPermissionRow(T("Quản lý khách hàng", "Manage customer accounts"), "X · S", T("Khi được cấp", "When assigned"), "—"),
                new AdminPermissionRow(T("Bán vé tại quầy", "Counter sales"), "X · T", "—", "—", "X · T"),
                new AdminPermissionRow(T("Danh mục & lịch bay", "Catalog & schedules"), "X · T · S · D", "X · T · S", "X"),
                new AdminPermissionRow(T("Đặt chỗ & vé", "Bookings & tickets"), "X · T · S · D", "X · T · S", T("X · T (của mình)", "X · T (own)")),
                new AdminPermissionRow(T("Đổi / hoàn", "Changes / refunds"), "X · T · S · D", "X · S · D", T("X · T (của mình)", "X · T (own)")),
                new AdminPermissionRow(T("Báo cáo & nhật ký", "Reports & logs"), "X", T("X (phạm vi)", "X (assigned scope)"), "—")
            },
            ControlUpdated = DateTimeOffset.UtcNow.ToOffset(Vn).ToString("dd/MM/yyyy · HH:mm")
        });
    }

    [HttpPost("/admin/vai-tro")][ValidateAntiForgeryToken]
    public IActionResult Roles(IFormCollection form) => RedirectToAction(nameof(Accounts));

    [HttpGet("/admin/danh-muc")]
    public async Task<IActionResult> Catalog(string? tab, int? id, string? q, int trang = 1, CancellationToken ct = default)
    {
        var tabQuery = (tab ?? "").Trim().ToLowerInvariant();
        var key = tabQuery switch { "hang-bay" => "airlines", "tuyen-bay" => "routes", "tau-bay" => "aircraft", "hang-ghe" => "cabin", _ => "airports" };
        string EditHref(string k, int eid) => k == "airports" ? $"/admin/danh-muc?id={eid}" : $"/admin/danh-muc?tab={tabQuery}&id={eid}";

        var airports = await db.SanBays.AsNoTracking().OrderBy(a => a.MaSanBay).ToListAsync(ct);
        var airlines = await db.HangHangKhongS.AsNoTracking().OrderBy(a => a.MaHang).ToListAsync(ct);
        var routes = await db.TuyenBays.AsNoTracking().Include(r => r.SanBayDi).Include(r => r.SanBayDen).OrderBy(r => r.SanBayDi.MaSanBay).ThenBy(r => r.SanBayDen.MaSanBay).ToListAsync(ct);
        var aircraft = await db.MayBays.AsNoTracking().OrderBy(a => a.MaMayBay).ToListAsync(ct);
        var totalFlights = await db.ChuyenBays.AsNoTracking().CountAsync(ct);
        var totalBusinessSeats = aircraft.Sum(a => AircraftSeatLayout.CountBusinessSeats(a.GheThuongGia, a.SoGhe));
        var totalEconomySeats = aircraft.Sum(a => Math.Max(0, a.SoGhe - AircraftSeatLayout.CountBusinessSeats(a.GheThuongGia, a.SoGhe)));
        var systemCabins = new[]
        {
            (
                Code: "ECO",
                Name: T("Phổ thông (Economy)", "Economy"),
                Group: T($"Giá cơ bản 100% · {totalEconomySeats:N0} ghế trên {aircraft.Count} tàu bay", $"100% base fare · {totalEconomySeats:N0} seats across {aircraft.Count} aircraft"),
                Baggage: T("7 kg xách tay · 20 kg ký gửi", "7 kg cabin · 20 kg checked"),
                Status: T($"Áp dụng {totalFlights:N0} chuyến", $"Applies to {totalFlights:N0} flights")
            ),
            (
                Code: "BUS",
                Name: T("Thương gia (Business)", "Business"),
                Group: T($"Giá 200% hạng thường · {totalBusinessSeats:N0} ghế (mặc định 5 hàng đầu)", $"200% of Economy · {totalBusinessSeats:N0} seats (first 5 rows default)"),
                Baggage: T("12 kg xách tay · 32 kg ký gửi", "12 kg cabin · 32 kg checked"),
                Status: T($"Áp dụng {totalFlights:N0} chuyến", $"Applies to {totalFlights:N0} flights")
            )
        };

        var tabs = new[]
        {
            new AdminCatalogTab("airports", T("Sân bay", "Airports"), airports.Count.ToString(), key == "airports", "/admin/danh-muc"),
            new AdminCatalogTab("airlines", T("Hãng bay", "Airlines"), airlines.Count.ToString(), key == "airlines", "/admin/danh-muc?tab=hang-bay"),
            new AdminCatalogTab("routes", T("Tuyến bay", "Route"), routes.Count.ToString(), key == "routes", "/admin/danh-muc?tab=tuyen-bay"),
            new AdminCatalogTab("aircraft", T("Tàu bay", "Aircraft"), aircraft.Count.ToString(), key == "aircraft", "/admin/danh-muc?tab=tau-bay"),
            new AdminCatalogTab("cabin", T("Hạng ghế", "Cabin"), systemCabins.Length.ToString(), key == "cabin", "/admin/danh-muc?tab=hang-ghe")
        };

        bool Has(string? hay, string? needle) => string.IsNullOrWhiteSpace(needle) || (hay ?? "").Contains(needle, StringComparison.OrdinalIgnoreCase);
        var editId = id.GetValueOrDefault();
        AdminCatalogViewModel vm;
        if (key == "airlines")
        {
            var filtered = airlines.Where(a => Has(a.MaHang, q) || Has(a.TenHang, q) || Has(a.QuocGia, q)).ToList();
            var sel = editId > 0 ? airlines.FirstOrDefault(a => a.Id == editId) : null;
            vm = new AdminCatalogViewModel { Tabs = tabs, SectionTitle = T("Hãng hàng không", "Airline"), SectionSubtitle = T($"{filtered.Count}/{airlines.Count} hãng bay", $"{filtered.Count} of {airlines.Count} airlines"), SearchLabel = T("Tìm", "Search"), SearchPlaceholder = T("Tên hoặc mã", "Name or code"), Columns = new AdminCatalogColumns(T("Mã", "Code"), T("Hãng bay / Quốc gia", "Airline / Country"), "ICAO", T("Trạng thái", "Status")),
                Rows = filtered.Select(a => new AdminCatalogRow(a.MaHang, a.TenHang, a.QuocGia, a.MaIcao ?? "—", a.DangHoatDong ? "Hoạt động" : "Tạm dừng", sel?.Id == a.Id, a.Id, EditHref(key, a.Id))).ToList(),
                ResultText = T($"Hiển thị {filtered.Count} hãng bay", $"Showing {filtered.Count} airlines"), EditorTitle = sel == null ? T("Thêm hãng bay", "Add airline") : T($"Sửa hãng bay · {sel.MaHang}", $"Edit airline · {sel.MaHang}"), EditorSubtitle = sel == null ? T("Tạo mới", "Create new") : T("Dữ liệu thực", "Live data"), EditorId = sel?.Id ?? 0, EditorTabKey = "airlines", AddText = T("Thêm hãng bay", "Add airline"),
                EditorFields = new[] { new AdminEditorField(T("Mã hãng", "Airline code"), sel?.MaHang ?? "", null, null, true, "MaHang"), new AdminEditorField(T("Tên hãng", "Airline name"), sel?.TenHang ?? "", null, null, true, "TenHang"), new AdminEditorField(T("Quốc gia", "Country"), sel?.QuocGia ?? "", null, null, false, "QuocGia"), new AdminEditorField("ICAO", sel?.MaIcao ?? "", null, null, false, "MaIcao"), new AdminEditorField(T("Trạng thái", "Status"), (sel?.DangHoatDong ?? true) ? "Hoạt động" : "Tạm dừng", null, null, false, "TrangThai", new[] { "Hoạt động", "Tạm dừng" }) } };
        }
        else if (key == "routes")
        {
            var filtered = routes.Where(r => Has(r.SanBayDi.MaSanBay + r.SanBayDen.MaSanBay, q) || Has(r.SanBayDi.ThanhPho, q)).ToList();
            var sel = editId > 0 ? routes.FirstOrDefault(r => r.Id == editId) : null;
            var apOpts = airports.Select(a => $"{a.Id}|{a.MaSanBay} - {a.TenSanBay}").ToList();
            string ApVal(int? aid) { var a = airports.FirstOrDefault(x => x.Id == aid); return a == null ? (apOpts.FirstOrDefault() ?? "") : $"{a.Id}|{a.MaSanBay} - {a.TenSanBay}"; }
            vm = new AdminCatalogViewModel { Tabs = tabs, SectionTitle = T("Tuyến bay", "Route"), SectionSubtitle = T($"{filtered.Count}/{routes.Count} tuyến bay", $"{filtered.Count} of {routes.Count} routes"), SearchLabel = T("Tìm", "Search"), SearchPlaceholder = T("Mã tuyến", "Route code"), Columns = new AdminCatalogColumns(T("Mã tuyến", "Route code"), T("Tuyến bay", "Route"), T("Thành phố", "City"), T("Trạng thái", "Status")),
                Rows = filtered.Select(r => new AdminCatalogRow($"{r.SanBayDi.MaSanBay}-{r.SanBayDen.MaSanBay}", $"{r.SanBayDi.MaSanBay} → {r.SanBayDen.MaSanBay}", $"{r.SanBayDi.ThanhPho} → {r.SanBayDen.ThanhPho}", r.DangKhaiThac ? "Đang khai thác" : "Ngừng", r.DangKhaiThac ? "Đang khai thác" : "Ngừng", sel?.Id == r.Id, r.Id, EditHref(key, r.Id))).ToList(),
                ResultText = T($"Hiển thị {filtered.Count} tuyến bay", $"Showing {filtered.Count} routes"), EditorTitle = sel == null ? T("Thêm tuyến bay", "Add route") : T($"Sửa tuyến bay · {sel.SanBayDi.MaSanBay}-{sel.SanBayDen.MaSanBay}", $"Edit route · {sel.SanBayDi.MaSanBay}-{sel.SanBayDen.MaSanBay}"), EditorSubtitle = sel == null ? T("Tạo mới", "Create new") : T("Dữ liệu thực", "Live data"), EditorId = sel?.Id ?? 0, EditorTabKey = "routes", AddText = T("Thêm tuyến bay", "Add route"),
                EditorFields = new[] { new AdminEditorField(T("Sân bay đi", "Origin airport"), ApVal(sel?.SanBayDiId), null, null, true, "SanBayDiId", apOpts), new AdminEditorField(T("Sân bay đến", "Destination airport"), ApVal(sel?.SanBayDenId), null, null, true, "SanBayDenId", apOpts), new AdminEditorField(T("Thời lượng dự kiến (phút)", "Scheduled duration (minutes)"), sel?.ThoiLuongDuKienPhut?.ToString() ?? "", null, null, false, "ThoiLuongDuKienPhut"), new AdminEditorField(T("Trạng thái", "Status"), (sel?.DangKhaiThac ?? true) ? "Đang khai thác" : "Ngừng", null, null, false, "TrangThai", new[] { "Đang khai thác", "Ngừng" }) } };
        }
        else if (key == "aircraft")
        {
            var filtered = aircraft.Where(a => Has(a.MaMayBay, q) || Has(a.TenMayBay, q) || Has(a.HangSanXuat, q)).ToList();
            var sel = editId > 0 ? aircraft.FirstOrDefault(a => a.Id == editId) : null;
            vm = new AdminCatalogViewModel
            {
                Tabs = tabs,
                SectionTitle = T("Đội tàu bay", "Aircraft fleet"),
                SectionSubtitle = T($"{filtered.Count}/{aircraft.Count} tàu bay · Hạng Thương gia giá 200%", $"{filtered.Count} of {aircraft.Count} aircraft · Business fare 200%"),
                SearchLabel = T("Tìm", "Search"),
                SearchPlaceholder = T("Mã hoặc dòng tàu", "Code or model"),
                Columns = new AdminCatalogColumns(T("Mã tàu", "Aircraft code"), T("Tàu bay", "Aircraft"), T("Sức chứa / Thương gia", "Seats / Business"), T("Trạng thái", "Status")),
                Rows = filtered.Select(a => new AdminCatalogRow(
                    a.MaMayBay,
                    a.TenMayBay,
                    a.HangSanXuat,
                    T($"{a.SoGhe} ghế · {AircraftSeatLayout.SummarizeBusinessSeats(a.GheThuongGia, a.SoGhe)}",
                        $"{a.SoGhe} seats · {AircraftSeatLayout.CountBusinessSeats(a.GheThuongGia, a.SoGhe)} Business"),
                    a.DangHoatDong ? "Hoạt động" : "Bảo trì",
                    sel?.Id == a.Id,
                    a.Id,
                    EditHref(key, a.Id))).ToList(),
                ResultText = T($"Hiển thị {filtered.Count} tàu bay", $"Showing {filtered.Count} aircraft"),
                EditorTitle = sel == null ? T("Thêm tàu bay", "Add aircraft") : T($"Sửa tàu bay · {sel.MaMayBay}", $"Edit aircraft · {sel.MaMayBay}"),
                EditorSubtitle = sel == null ? T("Tạo mới và cấu hình ghế Thương gia", "Create new and configure Business seats") : T("Chỉnh sửa thông tin và sơ đồ ghế Thương gia", "Edit details and Business seat map"),
                EditorId = sel?.Id ?? 0,
                EditorTabKey = "aircraft",
                AddText = T("Thêm tàu bay", "Add aircraft"),
                AircraftSeatEditor = AircraftSeatEditorViewModel.FromAircraft(sel),
                EditorFields = new[]
                {
                    new AdminEditorField(T("Mã tàu bay", "Aircraft code"), sel?.MaMayBay ?? "", null, null, true, "MaMayBay"),
                    new AdminEditorField(T("Tên tàu bay", "Aircraft name"), sel?.TenMayBay ?? "", null, null, true, "TenMayBay"),
                    new AdminEditorField(T("Hãng sản xuất", "Manufacturer"), sel?.HangSanXuat ?? "", null, null, false, "HangSanXuat"),
                    new AdminEditorField(T("Số ghế", "Seats"), sel?.SoGhe.ToString() ?? "180", T("Đổi số ghế sẽ cập nhật ngay sơ đồ chọn ghế Thương gia bên dưới.", "Changing seat count updates the Business seat map below."), null, true, "SoGhe"),
                    new AdminEditorField(T("Năm khai thác", "Entry into service year"), sel?.NamKhaiThac?.ToString() ?? "", null, null, false, "NamKhaiThac"),
                    new AdminEditorField(T("Trạng thái", "Status"), (sel?.DangHoatDong ?? true) ? "Hoạt động" : "Bảo trì", null, null, false, "TrangThai", new[] { "Hoạt động", "Bảo trì" })
                }
            };
        }
        else if (key == "cabin")
        {
            var filtered = systemCabins.Where(c => Has(c.Code, q) || Has(c.Name, q) || Has(c.Group, q)).ToList();
            vm = new AdminCatalogViewModel
            {
                Tabs = tabs,
                SectionTitle = T("Hạng ghế khai thác", "Operating cabin classes"),
                SectionSubtitle = T($"{filtered.Count} hạng ghế chính thức (Phổ thông 100% · Thương gia 200%)", $"{filtered.Count} active cabin classes (Economy 100% · Business 200%)"),
                SearchLabel = T("Tìm", "Search"),
                SearchPlaceholder = T("Mã hoặc tên hạng (ECO, BUS...)", "Cabin code or name (ECO, BUS...)"),
                Columns = new AdminCatalogColumns(T("Mã hạng", "Cabin code"), T("Hạng ghế / Quy tắc giá", "Cabin / Pricing rule"), T("Hành lý tiêu chuẩn", "Standard baggage"), T("Phạm vi áp dụng", "Coverage")),
                Rows = filtered.Select(c => new AdminCatalogRow(c.Code, c.Name, c.Group, c.Baggage, c.Status, false)).ToList(),
                ResultText = T($"Hiển thị {filtered.Count} hạng ghế hệ thống", $"Showing {filtered.Count} system cabin classes"),
                EditorTitle = T("Quy tắc hạng ghế hệ thống", "System cabin rules"),
                EditorSubtitle = T("Áp dụng đồng bộ cho tìm kiếm, đặt vé và sơ đồ tàu bay.", "Applied across search, booking and aircraft seat maps."),
                EditorNote = T("Hạng Phổ thông (ECO) tính 100% giá cơ bản. Hạng Thương gia (BUS) tính 200% giá cơ bản; tàu bay cũ mặc định 5 hàng đầu là Thương gia và có thể tùy chỉnh từng ghế hoặc tạo hàng loạt tại mục Quản lý tàu bay.",
                    "Economy (ECO) is 100% base fare. Business (BUS) is 200% base fare; existing aircraft default to the first 5 rows as Business and can be customized per seat or in bulk under Aircraft management."),
                EditorUpdated = T($"Cập nhật: {DateTimeOffset.UtcNow.ToOffset(Vn):dd/MM/yyyy HH:mm} · Hệ thống", $"Updated: {DateTimeOffset.UtcNow.ToOffset(Vn):dd/MM/yyyy HH:mm} · System"),
                EditorTabKey = "cabin",
                EditorFields = Array.Empty<AdminEditorField>(),
                AddText = T("Cấu hình ghế theo tàu bay", "Configure aircraft seats")
            };
        }
        else
        {
            var filtered = airports.Where(a => Has(a.MaSanBay, q) || Has(a.TenSanBay, q) || Has(a.ThanhPho, q)).ToList();
            var sel = editId > 0 ? airports.FirstOrDefault(a => a.Id == editId) : null;
            vm = new AdminCatalogViewModel { Tabs = tabs, SectionTitle = T("Sân bay", "Airports"), SectionSubtitle = T($"{filtered.Count}/{airports.Count} sân bay", $"{filtered.Count} of {airports.Count} airports"), SearchLabel = T("Tìm", "Search"), SearchPlaceholder = T("Tên hoặc IATA", "Name or IATA code"), Columns = new AdminCatalogColumns("IATA", T("Sân bay / Thành phố", "Airport / City"), T("Quốc gia", "Country"), T("Trạng thái", "Status")),
                Rows = filtered.Select(a => new AdminCatalogRow(a.MaSanBay, a.TenSanBay, a.ThanhPho, a.QuocGia, a.DangHoatDong ? "Hoạt động" : "Tạm dừng", sel?.Id == a.Id, a.Id, EditHref(key, a.Id))).ToList(),
                ResultText = T($"Hiển thị {filtered.Count} sân bay", $"Showing {filtered.Count} airports"), EditorTitle = sel == null ? T("Thêm sân bay", "Add airport") : T($"Sửa sân bay · {sel.MaSanBay}", $"Edit airport · {sel.MaSanBay}"), EditorSubtitle = sel == null ? T("Tạo mới", "Create new") : T("Dữ liệu thực", "Live data"), EditorId = sel?.Id ?? 0, EditorTabKey = "airports", AddText = T("Thêm sân bay", "Add airport"),
                EditorFields = new[] { new AdminEditorField(T("Mã IATA", "IATA code"), sel?.MaSanBay ?? "", null, null, true, "MaSanBay"), new AdminEditorField(T("Tên sân bay", "Airport name"), sel?.TenSanBay ?? "", null, null, true, "TenSanBay"), new AdminEditorField(T("Thành phố", "City"), sel?.ThanhPho ?? "", null, null, false, "ThanhPho"), new AdminEditorField(T("Quốc gia", "Country"), sel?.QuocGia ?? "", null, null, false, "QuocGia"), new AdminEditorField(T("Múi giờ", "Time zone"), sel?.MuiGio ?? "UTC+7", null, null, false, "MuiGio"), new AdminEditorField(T("Trạng thái", "Status"), (sel?.DangHoatDong ?? true) ? "Hoạt động" : "Tạm dừng", null, null, false, "TrangThai", new[] { "Hoạt động", "Tạm dừng" }) } };
        }
        const int catalogPageSize = 20;
        var catalogTotal = vm.Rows.Count;
        var catalogTotalPages = Math.Max(1, (catalogTotal + catalogPageSize - 1) / catalogPageSize);
        var catalogPage = Math.Clamp(trang, 1, catalogTotalPages);
        if (catalogTotal > catalogPageSize)
        {
            var pagedRows = vm.Rows.Skip((catalogPage - 1) * catalogPageSize).Take(catalogPageSize).ToList();
            var startIdx = ((catalogPage - 1) * catalogPageSize) + 1;
            var endIdx = Math.Min(catalogTotal, startIdx + pagedRows.Count - 1);
            vm = new AdminCatalogViewModel
            {
                Tabs = vm.Tabs,
                NoteTitle = vm.NoteTitle,
                NoteText = vm.NoteText,
                SectionTitle = vm.SectionTitle,
                SectionSubtitle = vm.SectionSubtitle,
                SearchLabel = vm.SearchLabel,
                SearchPlaceholder = vm.SearchPlaceholder,
                StatusLabel = vm.StatusLabel,
                StatusFilter = vm.StatusFilter,
                ApplyText = vm.ApplyText,
                Columns = vm.Columns,
                Rows = pagedRows,
                ResultText = T($"Hiển thị {startIdx}–{endIdx} / {catalogTotal} mục · Trang {catalogPage}/{catalogTotalPages}",
                    $"Showing {startIdx}–{endIdx} of {catalogTotal} items · Page {catalogPage}/{catalogTotalPages}"),
                EditorTitle = vm.EditorTitle,
                EditorSubtitle = vm.EditorSubtitle,
                EditorFields = vm.EditorFields,
                EditorNote = vm.EditorNote,
                EditorUpdated = vm.EditorUpdated,
                AddText = vm.AddText,
                EditorId = vm.EditorId,
                EditorTabKey = vm.EditorTabKey,
                AircraftSeatEditor = vm.AircraftSeatEditor,
                Page = catalogPage,
                TotalPages = catalogTotalPages,
                TotalCount = catalogTotal,
                PageSize = catalogPageSize
            };
        }
        else
        {
            vm.Page = 1;
            vm.TotalPages = 1;
            vm.TotalCount = catalogTotal;
            vm.PageSize = catalogPageSize;
        }
        vm.Message = TempData["msg"] as string ?? "Dữ liệu hiển thị từ cơ sở dữ liệu PostgreSQL.";
        vm.MessageTone = TempData["tone"] as string ?? (TempData["msg"] == null ? "success" : "success");
        return View(vm);
    }

    [HttpPost("/admin/danh-muc")][ValidateAntiForgeryToken]
    public async Task<IActionResult> Catalog(IFormCollection form, CancellationToken ct)
    {
        var tabQuery = (form["tab"].ToString() ?? "").Trim().ToLowerInvariant();
        var key = tabQuery switch { "hang-bay" => "airlines", "tuyen-bay" => "routes", "tau-bay" => "aircraft", "hang-ghe" => "cabin", _ => "airports" };
        var eid = int.TryParse(form["id"], out var parsedId) ? parsedId : 0;
        if (key == "cabin")
        {
            TempData["msg"] = "Hạng ghế được quản lý theo chuyến bay; không chỉnh sửa trực tiếp tại danh mục.";
            TempData["tone"] = "info";
            return RedirectToAction(nameof(Catalog), new { tab = tabQuery });
        }

        try
        {
            if (key == "airports")
            {
                var ma = (form["MaSanBay"].ToString() ?? "").Trim().ToUpperInvariant();
                var ten = (form["TenSanBay"].ToString() ?? "").Trim();
                if (string.IsNullOrWhiteSpace(ma) || string.IsNullOrWhiteSpace(ten)) throw new InvalidOperationException("Mã IATA và tên sân bay là bắt buộc.");
                var row = eid > 0 ? await db.SanBays.FirstOrDefaultAsync(x => x.Id == eid, ct) : null;
                if (eid > 0 && row == null) throw new InvalidOperationException("Không tìm thấy sân bay.");
                if (await db.SanBays.AnyAsync(x => x.MaSanBay == ma && x.Id != eid, ct)) throw new InvalidOperationException("Mã IATA đã tồn tại.");
                row ??= new SanBay();
                row.MaSanBay = ma; row.TenSanBay = ten; row.ThanhPho = (form["ThanhPho"].ToString() ?? "").Trim(); row.QuocGia = (form["QuocGia"].ToString() ?? "").Trim(); row.MuiGio = NullIfEmpty(form["MuiGio"].ToString()) ?? "UTC+7"; row.DangHoatDong = (form["TrangThai"].ToString() ?? "").Contains("Hoạt", StringComparison.OrdinalIgnoreCase);
                if (eid <= 0) db.SanBays.Add(row);
                await db.SaveChangesAsync(ct);
                await WriteAuditAsync(eid > 0 ? "Cập nhật danh mục" : "Thêm danh mục", $"Sân bay {row.MaSanBay}", "Thành công", row.TenSanBay, ct);
                eid = row.Id;
            }
            else if (key == "airlines")
            {
                var ma = (form["MaHang"].ToString() ?? "").Trim().ToUpperInvariant();
                var ten = (form["TenHang"].ToString() ?? "").Trim();
                if (string.IsNullOrWhiteSpace(ma) || string.IsNullOrWhiteSpace(ten)) throw new InvalidOperationException("Mã hãng và tên hãng là bắt buộc.");
                var row = eid > 0 ? await db.HangHangKhongS.FirstOrDefaultAsync(x => x.Id == eid, ct) : null;
                if (eid > 0 && row == null) throw new InvalidOperationException("Không tìm thấy hãng bay.");
                if (await db.HangHangKhongS.AnyAsync(x => x.MaHang == ma && x.Id != eid, ct)) throw new InvalidOperationException("Mã hãng đã tồn tại.");
                row ??= new HangHangKhong();
                row.MaHang = ma; row.TenHang = ten; row.QuocGia = (form["QuocGia"].ToString() ?? "").Trim(); row.MaIcao = NullIfEmpty(form["MaIcao"].ToString()); row.DangHoatDong = !(form["TrangThai"].ToString() ?? "").Contains("Tạm", StringComparison.OrdinalIgnoreCase);
                if (eid <= 0) db.HangHangKhongS.Add(row);
                await db.SaveChangesAsync(ct);
                await WriteAuditAsync(eid > 0 ? "Cập nhật danh mục" : "Thêm danh mục", $"Hãng bay {row.MaHang}", "Thành công", row.TenHang, ct);
                eid = row.Id;
            }
            else if (key == "aircraft")
            {
                var ma = (form["MaMayBay"].ToString() ?? "").Trim().ToUpperInvariant();
                var ten = (form["TenMayBay"].ToString() ?? "").Trim();
                var soGhe = (int)ParseDec(form["SoGhe"].ToString(), 0);
                if (string.IsNullOrWhiteSpace(ma) || string.IsNullOrWhiteSpace(ten) || soGhe <= 0) throw new InvalidOperationException("Mã tàu, tên tàu và số ghế hợp lệ là bắt buộc.");
                var row = eid > 0 ? await db.MayBays.FirstOrDefaultAsync(x => x.Id == eid, ct) : null;
                if (eid > 0 && row == null) throw new InvalidOperationException("Không tìm thấy tàu bay.");
                if (await db.MayBays.AnyAsync(x => x.MaMayBay == ma && x.Id != eid, ct)) throw new InvalidOperationException("Mã tàu bay đã tồn tại.");
                row ??= new MayBay();
                row.MaMayBay = ma;
                row.TenMayBay = ten;
                row.HangSanXuat = (form["HangSanXuat"].ToString() ?? "").Trim();
                row.SoGhe = soGhe;
                row.NamKhaiThac = int.TryParse(new string((form["NamKhaiThac"].ToString() ?? "").Where(char.IsDigit).ToArray()), out var nk) ? nk : null;
                row.DangHoatDong = !(form["TrangThai"].ToString() ?? "").Contains("Bảo", StringComparison.OrdinalIgnoreCase);
                if (form.ContainsKey("GheThuongGia"))
                {
                    row.GheThuongGia = AircraftSeatLayout.NormalizeForStorage(form["GheThuongGia"].ToString(), soGhe);
                }
                else if (eid <= 0)
                {
                    row.GheThuongGia = AircraftSeatLayout.NormalizeForStorage(null, soGhe);
                }
                if (eid <= 0) db.MayBays.Add(row);
                await db.SaveChangesAsync(ct);
                var bizCount = AircraftSeatLayout.CountBusinessSeats(row.GheThuongGia, row.SoGhe);
                await WriteAuditAsync(eid > 0 ? "Cập nhật danh mục" : "Thêm danh mục", $"Tàu bay {row.MaMayBay}", "Thành công", $"{row.TenMayBay} · {row.SoGhe} ghế ({bizCount} Thương gia)", ct);
                eid = row.Id;
            }
            else if (key == "routes")
            {
                int ParseApId(string? v) { var s = (v ?? "").Trim(); var p = s.IndexOf('|'); return int.TryParse(p >= 0 ? s[..p] : s, out var i) ? i : 0; }
                var di = ParseApId(form["SanBayDiId"].ToString());
                var den = ParseApId(form["SanBayDenId"].ToString());
                if (di <= 0 || den <= 0 || di == den) throw new InvalidOperationException("Vui lòng chọn sân bay đi/đến hợp lệ và khác nhau.");
                var row = eid > 0 ? await db.TuyenBays.FirstOrDefaultAsync(x => x.Id == eid, ct) : null;
                if (eid > 0 && row == null) throw new InvalidOperationException("Không tìm thấy tuyến bay.");
                if (await db.TuyenBays.AnyAsync(x => x.SanBayDiId == di && x.SanBayDenId == den && x.Id != eid, ct)) throw new InvalidOperationException("Tuyến bay này đã tồn tại.");
                row ??= new TuyenBay();
                row.SanBayDiId = di; row.SanBayDenId = den; row.ThoiLuongDuKienPhut = int.TryParse(new string((form["ThoiLuongDuKienPhut"].ToString() ?? "").Where(char.IsDigit).ToArray()), out var tl) ? tl : null; row.DangKhaiThac = !(form["TrangThai"].ToString() ?? "").Contains("Ngừng", StringComparison.OrdinalIgnoreCase);
                if (eid <= 0) db.TuyenBays.Add(row);
                await db.SaveChangesAsync(ct);
                await WriteAuditAsync(eid > 0 ? "Cập nhật danh mục" : "Thêm danh mục", $"Tuyến bay {di}->{den}", "Thành công", null, ct);
                eid = row.Id;
            }
            TempData["msg"] = "Đã lưu danh mục.";
            TempData["tone"] = "success";
        }
        catch (Exception ex)
        {
            TempData["msg"] = ex.Message;
            TempData["tone"] = "danger";
        }
        return RedirectToAction(nameof(Catalog), new { tab = key == "airports" ? null : tabQuery, id = eid > 0 ? eid : (int?)null });
    }

    [HttpGet("/admin/cau-hinh")]
    public async Task<IActionResult> Settings(CancellationToken ct)
    {
        var list = await db.CauHinhHeThongs.AsNoTracking().OrderBy(c => c.Nhom).ThenBy(c => c.Khoa).ToListAsync(ct);
        string Get(string key, string fallback) => list.FirstOrDefault(c => c.Khoa == key)?.GiaTri ?? fallback;
        var hold = Get("booking.hold_minutes", "15");
        var serviceFee = Get("booking.service_fee", "70000");
        var tax = Get("booking.tax_default", "380000");
        var changeFee = Get("policy.change_fee", "360000");
        var refundFee = Get("policy.refund_fee", "500000");
        var hotline = Get("contact.hotline", ChinhSachDatVe.DefaultHotline);
        var email = Get("contact.email", ChinhSachDatVe.DefaultSupportEmail);
        var sender = Get("notification.sender_email", Get("contact.sender_email", "no-reply@aeroviet.vn"));
        return View(new AdminSettingsViewModel
        {
            VersionText = T("Dữ liệu thực từ CauHinhHeThong", "Live system settings"),
            DirtyText = T($"{list.Count} cấu hình", $"{list.Count} settings"),
            UpdatedText = $"Cập nhật: {list.OrderByDescending(c => c.NgayCapNhat).FirstOrDefault()?.NgayCapNhat.ToOffset(Vn).ToString("dd/MM/yyyy HH:mm") ?? "—"}",
            BookingFields = new[]
            {
                new AdminSettingField(T("Thời gian giữ chỗ (phút)", "Hold duration (minutes)"), hold + T(" phút", " min"), T("Hết hạn tự hủy đơn chưa thanh toán.", "Unpaid bookings are cancelled when the hold expires."), Name: "booking.hold_minutes", FormValue: hold),
                new AdminSettingField(T("Phí dịch vụ (VNĐ)", "Service fee (VND)"), Money.Vnd(ParseDec(serviceFee, 70000m)), null, Name: "booking.service_fee", FormValue: serviceFee),
                new AdminSettingField(T("Thuế & phí mặc định (VNĐ)", "Default taxes & fees (VND)"), Money.Vnd(ParseDec(tax, 380000m)), null, Name: "booking.tax_default", FormValue: tax)
            },
            PolicyFields = new[]
            {
                new AdminSettingField(T("Phí đổi (VNĐ)", "Change fee (VND)"), Money.Vnd(ParseDec(changeFee, 360000m)) + T(" + chênh lệch", " + fare difference"), null, Name: "policy.change_fee", FormValue: changeFee),
                new AdminSettingField(T("Phí hoàn (VNĐ)", "Refund fee (VND)"), Money.Vnd(ParseDec(refundFee, 500000m)), null, Name: "policy.refund_fee", FormValue: refundFee),
                new AdminSettingField("Hotline", hotline, null, Name: "contact.hotline", FormValue: hotline)
            },
            NotificationFields = new[] { new AdminSettingField(T("Email hỗ trợ", "Support email"), email, null, Name: "contact.email", FormValue: email) },
            PolicyChecks = list.Select(c => $"{c.Khoa} = {c.GiaTri}").Take(8).ToList(),
            EmailSender = new AdminSettingField(T("Email gửi hệ thống", "System sender email"), sender, null, Name: "notification.sender_email", FormValue: sender)
        });
    }

    [HttpPost("/admin/cau-hinh")][ValidateAntiForgeryToken]
    public async Task<IActionResult> Settings(IFormCollection form, CancellationToken ct)
    {
        var keys = new (string Key, string Group, string Kind)[]
        {
            ("booking.hold_minutes","booking","int"), ("booking.service_fee","booking","money"), ("booking.tax_default","booking","money"),
            ("policy.change_fee","policy","money"), ("policy.refund_fee","policy","money"),
            ("contact.hotline","contact","text"), ("contact.email","contact","text"), ("notification.sender_email","notification","text")
        };
        var changed = 0;
        foreach (var (key, group, kind) in keys)
        {
            if (!form.ContainsKey(key)) continue;
            var raw = (form[key].ToString() ?? "").Trim();
            var value = kind switch { "int" => Math.Max(0, (int)ParseDec(raw, 0)).ToString(), "money" => Math.Max(0, ParseDec(raw, 0)).ToString("0"), _ => raw };
            if (string.IsNullOrWhiteSpace(value) && kind == "text") continue;
            var row = await db.CauHinhHeThongs.FirstOrDefaultAsync(c => c.Khoa == key, ct);
            if (row == null)
            {
                db.CauHinhHeThongs.Add(new CauHinhHeThong { Khoa = key, GiaTri = value, Nhom = group, NgayCapNhat = DateTimeOffset.UtcNow, NguoiCapNhat = User.DisplayName() });
                changed++;
            }
            else if (row.GiaTri != value)
            {
                row.GiaTri = value; row.NgayCapNhat = DateTimeOffset.UtcNow; row.NguoiCapNhat = User.DisplayName(); changed++;
            }
        }
        if (changed > 0)
        {
            await db.SaveChangesAsync(ct);
            await WriteAuditAsync("Cập nhật cấu hình", "CauHinhHeThong", "Thành công", $"Đã lưu {changed} cấu hình", ct);
            TempData["msg"] = T($"Đã lưu {changed} cấu hình nghiệp vụ.", $"Saved {changed} business settings.");
            TempData["tone"] = "success";
        }
        else
        {
            TempData["msg"] = T("Không có thay đổi cấu hình.", "No setting changes.");
            TempData["tone"] = "info";
        }
        return RedirectToAction(nameof(Settings));
    }

    private static decimal ParseDec(string? raw, decimal fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        var digits = new string(raw.Where(c => char.IsDigit(c) || c == '-' || c == ',').ToArray()).Replace(',', '.');
        // VN display may be 70.000 (thousand sep) - if multiple dots treat as thousand separators
        if (digits.Count(c => c == '.') > 1) digits = digits.Replace(".", "");
        return decimal.TryParse(digits, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : fallback;
    }

    [HttpGet("/admin/nhat-ky")]
    public async Task<IActionResult> Audit(string? tu_ngay, string? nguoi_thuc_hien, string? loai_thao_tac, string? q, string? export, int trang = 1, CancellationToken ct = default)
    {
        const int pageSize = 20;
        // view posts name="tu-ngay" etc; MVC binds hyphens variably, also accept Request.Query
        tu_ngay ??= Request.Query["tu-ngay"].ToString();
        nguoi_thuc_hien ??= Request.Query["nguoi-thuc-hien"].ToString();
        loai_thao_tac ??= Request.Query["loai-thao-tac"].ToString();

        var query = db.NhatKyHoatDongs.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(loai_thao_tac) && !loai_thao_tac.Contains("Tất cả", StringComparison.OrdinalIgnoreCase))
            query = query.Where(n => n.HanhDong.Contains(loai_thao_tac) || n.DoiTuong.Contains(loai_thao_tac));
        if (!string.IsNullOrWhiteSpace(nguoi_thuc_hien) && !nguoi_thuc_hien.Contains("Tất cả", StringComparison.OrdinalIgnoreCase))
        {
            var actor = nguoi_thuc_hien.Split('/')[0].Trim();
            if (!string.IsNullOrWhiteSpace(actor)) query = query.Where(n => n.TenNguoiDung.Contains(actor) || n.VaiTro.Contains(actor));
        }
        // best-effort date range parse from "dd/MM/yyyy – dd/MM/yyyy" or "dd/MM/yyyy - dd/MM/yyyy"
        if (!string.IsNullOrWhiteSpace(tu_ngay))
        {
            var parts = tu_ngay.Split(new[] { '–', '-', '—' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length >= 1 && DateTime.TryParseExact(parts[0].Trim(), "dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d1))
            {
                var fromUtc = new DateTimeOffset(d1, Vn).ToUniversalTime();
                query = query.Where(n => n.ThoiGian >= fromUtc);
                if (parts.Length >= 2 && DateTime.TryParseExact(parts[1].Trim(), "dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d2))
                {
                    var toUtc = new DateTimeOffset(d2.AddDays(1), Vn).ToUniversalTime();
                    query = query.Where(n => n.ThoiGian < toUtc);
                }
                else
                {
                    var toUtc = new DateTimeOffset(d1.AddDays(1), Vn).ToUniversalTime();
                    query = query.Where(n => n.ThoiGian < toUtc);
                }
            }
        }

        if (string.Equals(export, "csv", StringComparison.OrdinalIgnoreCase))
        {
            var exportList = await query.OrderByDescending(n => n.ThoiGian).Take(2000).ToListAsync(ct);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("ThoiDiem,NguoiThucHien,VaiTro,ThaoTac,DoiTuong,KetQua,ChiTiet,IP");
            foreach (var n in exportList)
            {
                string Esc(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
                sb.AppendLine(string.Join(",", Esc(n.ThoiGian.ToOffset(Vn).ToString("dd/MM/yyyy HH:mm:ss")), Esc(n.TenNguoiDung), Esc(n.VaiTro), Esc(n.HanhDong), Esc(n.DoiTuong), Esc(n.KetQua.ToString()), Esc(n.ChiTiet), Esc(n.DiaChiIp)));
            }
            return File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray(), "text/csv; charset=utf-8", $"nhat-ky-{DateTimeOffset.UtcNow:yyyyMMddHHmm}.csv");
        }

        var totalCount = await query.CountAsync(ct);
        var totalPages = Math.Max(1, (totalCount + pageSize - 1) / pageSize);
        var page = Math.Clamp(trang, 1, totalPages);
        var pageList = await query.OrderByDescending(n => n.ThoiGian)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        var rows = pageList.Select(n => new AdminAuditRow(
            n.ThoiGian.ToOffset(Vn).ToString("dd/MM/yyyy HH:mm:ss"),
            $"{n.TenNguoiDung} / {n.VaiTro}", n.HanhDong, n.DoiTuong,
            n.KetQua.ToString(), n.KetQua == KetQuaNhatKy.ThanhCong ? "success" : "danger")).ToList();
        var first = pageList.FirstOrDefault();
        var fromDisp = ""; var toDisp = "";
        if (!string.IsNullOrWhiteSpace(tu_ngay))
        {
            var dp = tu_ngay.Split(new[] { '–', '-', '—' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            fromDisp = dp.Length > 0 ? dp[0] : tu_ngay; toDisp = dp.Length > 1 ? dp[1] : fromDisp;
        }
        var startIdx = totalCount == 0 ? 0 : ((page - 1) * pageSize) + 1;
        var endIdx = totalCount == 0 ? 0 : Math.Min(totalCount, startIdx + rows.Count - 1);
        return View(new AdminAuditViewModel
        {
            FromDate = fromDisp, ToDate = toDisp, ActorFilter = string.IsNullOrWhiteSpace(nguoi_thuc_hien) ? "Tất cả người dùng" : nguoi_thuc_hien, TypeFilter = string.IsNullOrWhiteSpace(loai_thao_tac) ? "Tất cả thao tác" : loai_thao_tac,
            Rows = rows,
            Page = page,
            TotalPages = totalPages,
            TotalCount = totalCount,
            PageSize = pageSize,
            ResultText = totalCount == 0
                ? T("Không có sự kiện phù hợp", "No matching events")
                : T($"Hiển thị {startIdx}–{endIdx} / {totalCount} sự kiện · Trang {page}/{totalPages} (20 log/trang)",
                    $"Showing {startIdx}–{endIdx} of {totalCount} events · Page {page}/{totalPages} (20/page)"),
            Detail = first == null ? new AdminAuditDetailViewModel { Title = "Chưa có sự kiện phù hợp", Subtitle = "", Left = Array.Empty<AdminDetailField>(), Right = Array.Empty<AdminDetailField>(), Content = "" } : new AdminAuditDetailViewModel
            {
                Title = $"Chi tiết · {first.MaNhatKy}",
                Subtitle = $"{first.HanhDong} · {first.ThoiGian.ToOffset(Vn):dd/MM/yyyy HH:mm:ss}",
                Left = new[] { new AdminDetailField("Người thực hiện", first.TenNguoiDung), new AdminDetailField("Vai trò", first.VaiTro), new AdminDetailField("IP", first.DiaChiIp ?? "—") },
                Right = new[] { new AdminDetailField("Đối tượng", first.DoiTuong), new AdminDetailField("Kết quả", first.KetQua.ToString()), new AdminDetailField("Chi tiết", first.ChiTiet ?? "—") },
                Content = first.ChiTiet ?? ""
            }
        });
    }

    [HttpPost("/admin/nhat-ky")][ValidateAntiForgeryToken]
    public IActionResult Audit(IFormCollection form) => RedirectToAction(nameof(Audit));

    private async Task WriteAuditAsync(string hanhDong, string doiTuong, string ketQuaText, string? chiTiet, CancellationToken ct)
    {
        var ketQua = ketQuaText.Contains("Thất bại", StringComparison.OrdinalIgnoreCase) || ketQuaText.Contains("Lỗi", StringComparison.OrdinalIgnoreCase)
            ? KetQuaNhatKy.ThatBai : KetQuaNhatKy.ThanhCong;
        db.NhatKyHoatDongs.Add(new NhatKyHoatDong
        {
            MaNhatKy = NhatKyHoatDong.TaoMa(),
            TaiKhoanId = User.TaiKhoanId(),
            TenNguoiDung = User.DisplayName(),
            VaiTro = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value ?? "Admin",
            HanhDong = hanhDong,
            DoiTuong = string.Concat(doiTuong.EnumerateRunes().Take(100)),
            KetQua = ketQua,
            ChiTiet = string.IsNullOrWhiteSpace(chiTiet) ? ketQuaText : $"{ketQuaText}. {chiTiet}",
            DiaChiIp = HttpContext?.Connection?.RemoteIpAddress?.ToString(),
            ThoiGian = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }
}
