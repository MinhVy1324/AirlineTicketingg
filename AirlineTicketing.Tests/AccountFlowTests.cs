using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AirlineTicketing.BUS;
using AirlineTicketing.DAL;
using AirlineTicketing.Domain;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace AirlineTicketing.Tests;

[Collection(PostgresCollection.Name)]
public sealed class AccountFlowTests
{
    [PostgresFact]
    public async Task ParallelLogins_KeepUniqueAuditEntries_AndProfileUpdatesOnlyCurrentCustomer()
    {
        await using var host = await PostgresTestHost.CreateAsync(useCookieAuth: true);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(PostgresTestConnection.Require()).Options);
        const string password = "Example-Profile-001";
        var account = new TaiKhoan
        {
            TenDangNhap = "test-" + Guid.NewGuid().ToString("N"),
            Email = host.Data.CustomerAEmail,
            HoTen = "Khách gốc",
            MatKhauHash = PasswordHelper.Hash(password),
            VaiTro = VaiTro.KhachHang
        };
        db.TaiKhoans.Add(account);
        await db.SaveChangesAsync();

        using var first = host.CreateClient();
        using var second = host.CreateClient();
        using var third = host.CreateClient();
        using var guest = host.CreateClient();
        using var guestProfile = await guest.GetAsync("/ho-so");
        Assert.Equal(HttpStatusCode.Redirect, guestProfile.StatusCode);
        var logins = await Task.WhenAll(LoginAsync(first, account.Email, password),
            LoginAsync(second, account.Email, password), LoginAsync(third, account.Email, password));
        foreach (var response in logins)
        {
            using (response) Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        }
        var codes = await db.NhatKyHoatDongs.Where(a => a.TaiKhoanId == account.Id && a.HanhDong == "Đăng nhập")
            .Select(a => a.MaNhatKy).ToListAsync();
        Assert.Equal(3, codes.Distinct().Count());
        await db.Entry(account).ReloadAsync();
        Assert.NotNull(account.LanDangNhapCuoi);
        Assert.Equal(host.Data.CustomerAId, account.KhachHangId);

        using var profile = await SubmitAsync(first, "/ho-so", "/ho-so", new()
        {
            ["FullName"] = "Khách Đã Cập Nhật", ["Phone"] = "+84912345678", ["Email"] = host.Data.CustomerBEmail,
            ["Id"] = "1", ["VaiTro"] = "Admin"
        });
        Assert.Equal("/ho-so", profile.Headers.Location?.OriginalString);
        Assert.Contains("Đã lưu hồ sơ", WebUtility.HtmlDecode(await first.GetStringAsync("/ho-so")));
        Assert.Contains("Khách Đã Cập Nhật", WebUtility.HtmlDecode(await second.GetStringAsync("/ho-so")));
        await db.Entry(account).ReloadAsync();
        Assert.Equal("+84912345678", account.SoDienThoai);
        Assert.Equal(host.Data.CustomerAEmail, account.Email);
        Assert.Equal(VaiTro.KhachHang, account.VaiTro);
        Assert.Equal(host.Data.CustomerAId, account.KhachHangId);
        Assert.Equal("0900000001", await db.DatVes.Where(b => b.MaDatVe == host.Data.PnrA).Select(b => b.SoDienThoaiLienHe).SingleAsync());
    }

    [PostgresFact]
    public async Task UsernameRegistration_RequiresProfile_AndDoesNotClaimBookingsByContactGmail()
    {
        await using var host = await PostgresTestHost.CreateAsync(useCookieAuth: true);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(PostgresTestConnection.Require()).Options);
        using var customer = host.CreateClient();
        const string username = "ổ";
        const string password = "123456";
        const string gmail = "onboarding.fixture@gmail.com";
        var existing = await db.KhachHangs.SingleAsync(x => x.Id == host.Data.CustomerAId);
        existing.Email = gmail;
        await db.SaveChangesAsync();

        using var tooShort = await SubmitAsync(customer, "/dang-ky", "/dang-ky",
            new() { ["Username"] = username, ["Password"] = "12345" });
        Assert.Equal(HttpStatusCode.OK, tooShort.StatusCode);
        Assert.False(await db.TaiKhoans.AnyAsync(x => x.TenDangNhap == username));

        using var register = await SubmitAsync(customer, "/dang-ky", "/dang-ky",
            new() { ["Username"] = username, ["Password"] = password, ["VaiTro"] = "Admin" });
        Assert.Equal("/dang-nhap", register.Headers.Location?.OriginalString);
        Assert.False(Directory.Exists(host.OutboxPath));
        using var login = await LoginAsync(customer, username.ToUpperInvariant(), password);
        Assert.Equal("/ho-so", login.Headers.Location?.OriginalString);
        using var blocked = await customer.GetAsync("/ve-cua-toi");
        Assert.StartsWith("/ho-so?", blocked.Headers.Location?.OriginalString);
        using var invalid = await SubmitAsync(customer, "/ho-so", "/ho-so",
            new() { ["FullName"] = "Khách mới", ["Email"] = gmail });
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        using var saved = await SubmitAsync(customer, "/ho-so", "/ho-so",
            new() { ["FullName"] = "Khách mới", ["Phone"] = "0900000010", ["Email"] = gmail });
        Assert.Equal("/", saved.Headers.Location?.OriginalString);
        var account = await db.TaiKhoans.AsNoTracking().SingleAsync(x => x.TenDangNhap == username);
        Assert.Equal(VaiTro.KhachHang, account.VaiTro);
        Assert.NotEqual(password, account.MatKhauHash);
        Assert.Equal(gmail, account.GmailLienHe);
        Assert.NotNull(account.KhachHangId);
        Assert.NotEqual(existing.Id, account.KhachHangId);
        Assert.DoesNotContain(host.Data.PnrA, await customer.GetStringAsync("/ve-cua-toi"));
    }

    [PostgresFact]
    public async Task ContactGmailRecovery_VerifiesMailboxBeforeIssuingExactlyOneNewPassword()
    {
        await using var host = await PostgresTestHost.CreateAsync(useCookieAuth: true);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(PostgresTestConnection.Require()).Options);
        var username = $"recover-{Guid.NewGuid():N}";
        var gmail = $"{username}@gmail.com";
        const string oldPassword = "Example-Recover-001";
        var target = new TaiKhoan { TenDangNhap = username, Email = username + TaiKhoan.InternalEmailSuffix,
            GmailLienHe = gmail, MatKhauHash = PasswordHelper.Hash(oldPassword), HoTen = "Khách thử" };
        db.Add(target);
        await db.SaveChangesAsync();
        using var owner = host.CreateClient();
        using var browser = host.CreateClient();
        using var signedIn = await LoginAsync(owner, username, oldPassword);
        using var response = await SubmitAsync(browser, "/quen-mat-khau", "/quen-mat-khau",
            new() { ["Email"] = gmail.ToUpperInvariant() });
        var page = await response.Content.ReadAsStringAsync();
        var token = Regex.Match(page, "name=\"Token\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(token);
        var code = await ReadMailValueAsync(host.OutboxPath, gmail, "<strong>([0-9]{8})</strong>");
        Assert.DoesNotContain(code, Regex.Replace(page, Regex.Escape(token), ""));
        const string confirm = "/quen-mat-khau/xac-nhan";
        var wrongCode = code == "00000000" ? "11111111" : "00000000";
        using var wrong = await SubmitAsync(browser, "/quen-mat-khau", confirm, new() { ["Token"] = token, ["Code"] = wrongCode });
        Assert.DoesNotContain("id=\"recovery-result\"", await wrong.Content.ReadAsStringAsync());
        await db.Entry(target).ReloadAsync();
        Assert.True(PasswordHelper.Verify(oldPassword, target.MatKhauHash));
        var fields = new Dictionary<string, string> { ["Token"] = token, ["Code"] = code };
        using var success = await SubmitAsync(browser, "/quen-mat-khau", confirm, fields);
        var result = WebUtility.HtmlDecode(await success.Content.ReadAsStringAsync());
        Assert.Contains("Đã xác minh tài khoản", result);
        Assert.True(success.Headers.CacheControl?.NoStore);
        var password = await ReadMailValueAsync(host.OutboxPath, gmail, "<strong>([A-Za-z0-9_-]{20})</strong>");
        Assert.Contains($">{password}</code>", result);
        using var replay = await browser.PostAsync(confirm, new FormUrlEncodedContent(fields));
        Assert.DoesNotContain("id=\"recovery-result\"", await replay.Content.ReadAsStringAsync());
        using var revoked = await owner.GetAsync("/ho-so");
        Assert.Equal(HttpStatusCode.Redirect, revoked.StatusCode);
        using var login = await LoginAsync(browser, username, password);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        await db.Entry(target).ReloadAsync();
        Assert.False(PasswordHelper.Verify(oldPassword, target.MatKhauHash));
    }

    [PostgresFact]
    public async Task SharedContactGmail_RequiresUsername_AndChangedContactInvalidatesTheCode()
    {
        await using var host = await PostgresTestHost.CreateAsync(useCookieAuth: true);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(PostgresTestConnection.Require()).Options);
        var prefix = Guid.NewGuid().ToString("N");
        var gmail = $"{prefix}@gmail.com";
        var hash = PasswordHelper.Hash("Example-Shared-001");
        var accounts = new[] { "one", "two" }.Select(suffix => new TaiKhoan { TenDangNhap = prefix + suffix,
            Email = prefix + suffix + TaiKhoan.InternalEmailSuffix, GmailLienHe = gmail,
            HoTen = suffix, MatKhauHash = hash }).ToArray();
        db.AddRange(accounts);
        await db.SaveChangesAsync();
        using var browser = host.CreateClient();
        var jobCount = await db.EmailDeliveryJobs.CountAsync();
        using var ambiguous = await SubmitAsync(browser, "/quen-mat-khau", "/quen-mat-khau", new() { ["Email"] = gmail });
        Assert.Contains("name=\"Code\"", await ambiguous.Content.ReadAsStringAsync());
        Assert.Equal(jobCount, await db.EmailDeliveryJobs.CountAsync());
        using var request = await SubmitAsync(browser, "/quen-mat-khau", "/quen-mat-khau",
            new() { ["Email"] = gmail, ["Username"] = accounts[0].TenDangNhap });
        var page = await request.Content.ReadAsStringAsync();
        var token = Regex.Match(page, "name=\"Token\" value=\"([^\"]+)\"").Groups[1].Value;
        var code = await ReadMailValueAsync(host.OutboxPath, gmail, "<strong>([0-9]{8})</strong>");
        accounts[0].GmailLienHe = prefix + "changed@gmail.com";
        await db.SaveChangesAsync();
        using var rejected = await SubmitAsync(browser, "/quen-mat-khau", "/quen-mat-khau/xac-nhan",
            new() { ["Token"] = token, ["Code"] = code });
        Assert.DoesNotContain("id=\"recovery-result\"", await rejected.Content.ReadAsStringAsync());
        Assert.All(await db.TaiKhoans.Where(a => a.TenDangNhap.StartsWith(prefix)).Select(a => a.MatKhauHash).ToListAsync(),
            actual => Assert.Equal(hash, actual));
    }

    [PostgresFact]
    public async Task LegacyAccountReset_UpdatesLoginAndRevokesExistingSession()
    {
        await using var host = await PostgresTestHost.CreateAsync(useCookieAuth: true);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(PostgresTestConnection.Require()).Options);
        using var customer = host.CreateClient();
        using var recovery = host.CreateClient();
        var email = host.Data.CustomerAEmail;
        const string firstPassword = "Example-Password-001";
        const string newPassword = "Example-Password-002";

        db.TaiKhoans.Add(new TaiKhoan
        {
            TenDangNhap = "reset-" + Guid.NewGuid().ToString("N"), Email = email,
            HoTen = "Khách Kiểm Thử", MatKhauHash = PasswordHelper.Hash(firstPassword)
        });
        await db.SaveChangesAsync();

        using var login = await LoginAsync(customer, email, firstPassword);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        var tickets = await customer.GetStringAsync("/ve-cua-toi");
        Assert.Contains(host.Data.PnrA, tickets);
        Assert.DoesNotContain(host.Data.PnrB, tickets);

        using var resetRequest = await SubmitAsync(recovery, "/quen-mat-khau", "/quen-mat-khau", new() { ["Email"] = email });
        Assert.Equal(HttpStatusCode.OK, resetRequest.StatusCode);
        var resetLink = new Uri(await ReadMailValueAsync(host.OutboxPath, email, "href=\"([^\"]+)\""));
        Assert.Equal("/dat-lai-mat-khau", resetLink.AbsolutePath);
        using var resetForm = await recovery.GetAsync(resetLink.PathAndQuery);
        Assert.Equal("no-referrer", Assert.Single(resetForm.Headers.GetValues("Referrer-Policy")));
        var resetFields = new Dictionary<string, string>
        {
            ["Token"] = QueryHelpers.ParseQuery(resetLink.Query)["token"].ToString(),
            ["Password"] = newPassword, ["ConfirmPassword"] = newPassword
        };
        using var reset = await SubmitAsync(recovery, resetLink.PathAndQuery, "/dat-lai-mat-khau", resetFields);
        Assert.Equal("/dang-nhap", reset.Headers.Location?.OriginalString);
        using var revoked = await customer.GetAsync("/ve-cua-toi");
        Assert.Equal(HttpStatusCode.Redirect, revoked.StatusCode);
        using var replay = await recovery.PostAsync("/dat-lai-mat-khau", new FormUrlEncodedContent(resetFields));
        Assert.Contains("đã sử dụng", WebUtility.HtmlDecode(await replay.Content.ReadAsStringAsync()));
        using var oldLogin = await LoginAsync(recovery, email, firstPassword);
        Assert.Contains("mật khẩu không đúng", WebUtility.HtmlDecode(await oldLogin.Content.ReadAsStringAsync()));
        using var newLogin = await LoginAsync(recovery, email, newPassword);
        Assert.Equal(HttpStatusCode.Redirect, newLogin.StatusCode);
    }

    [PostgresFact]
    public async Task UnknownEmailGetsGenericRecoveryPageWithoutEmail()
    {
        await using var host = await PostgresTestHost.CreateAsync();
        using var client = host.CreateClient();
        using var response = await SubmitAsync(client, "/quen-mat-khau", "/quen-mat-khau",
            new() { ["Email"] = "unregistered@example.test" });
        Assert.Contains("Nếu email đủ điều kiện", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        Assert.False(Directory.Exists(host.OutboxPath));
    }

    [PostgresFact]
    public async Task AdminGrantsManagerPermissionsPerAccount_AndChangesApplyToOpenSessions()
    {
        await using var host = await PostgresTestHost.CreateAsync(useCookieAuth: true);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(PostgresTestConnection.Require()).Options);
        const string password = "Test-Specialist-2026";
        var adminName = $"admin-{Guid.NewGuid():N}";
        var admin = new TaiKhoan { TenDangNhap = adminName, HoTen = adminName, Email = adminName + "@example.test",
            MatKhauHash = PasswordHelper.Hash(password), VaiTro = VaiTro.Admin };
        var customer = new TaiKhoan { TenDangNhap = $"customer-{Guid.NewGuid():N}", HoTen = "Khách thử",
            Email = host.Data.CustomerAEmail, MatKhauHash = PasswordHelper.Hash(password), VaiTro = VaiTro.KhachHang };
        db.AddRange(admin, customer);
        await db.SaveChangesAsync();
        using var owner = host.CreateClient();
        using var specialist = host.CreateClient();
        using var login = await LoginAsync(owner, adminName, password);
        Assert.Equal("/admin", login.Headers.Location?.OriginalString);
        var name = $"manager-{Guid.NewGuid():N}";
        var form = new Dictionary<string, string> { ["hoTen"] = name, ["tenDangNhap"] = name, ["email"] = name + "@example.test",
            ["vaiTro"] = "Manager", ["matKhau"] = password, ["khachHang"] = "on", ["trangThai"] = "HoatDong" };
        using var created = await SubmitAsync(owner, "/admin/tai-khoan/tao", "/admin/tai-khoan/tao", form);
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        var account = await db.TaiKhoans.AsNoTracking().SingleAsync(a => a.TenDangNhap == name);
        using var signedIn = await LoginAsync(specialist, name, password);
        Assert.Equal("/quan-ly/khach-hang", signedIn.Headers.Location?.OriginalString);
        Assert.DoesNotContain(adminName, await specialist.GetStringAsync("/quan-ly/khach-hang"));
        using var saved = await SubmitAsync(specialist, "/quan-ly/khach-hang", $"/quan-ly/khach-hang/{customer.Id}",
            new() { ["name"] = "Tên mới", ["status"] = "BiKhoa", ["vaiTro"] = "Admin" });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        await db.Entry(customer).ReloadAsync();
        Assert.Equal(TrangThaiTaiKhoan.BiKhoa, customer.TrangThai);
        Assert.Equal(VaiTro.KhachHang, customer.VaiTro);
        using var outsideScope = await SubmitAsync(specialist, "/quan-ly/khach-hang", $"/quan-ly/khach-hang/{admin.Id}",
            new() { ["name"] = "Invalid", ["status"] = "BiKhoa" });
        Assert.Equal(HttpStatusCode.NotFound, outsideScope.StatusCode);

        form.Remove("khachHang");
        form.Remove("matKhau");
        form["khuyenMai"] = "on";
        form["id"] = account.Id.ToString();
        using var edited = await SubmitAsync(owner, $"/admin/tai-khoan/sua?id={account.Id}", "/admin/tai-khoan/sua", form);
        Assert.Equal(HttpStatusCode.Redirect, edited.StatusCode);
        using var denied = await specialist.GetAsync("/quan-ly/khach-hang");
        Assert.Equal("/dang-nhap?tu-choi=1", denied.Headers.Location?.OriginalString);
        using var permitted = await specialist.GetAsync("/quan-ly/khuyen-mai");
        Assert.Equal(HttpStatusCode.OK, permitted.StatusCode);
        using var operations = await specialist.GetAsync("/quan-ly");
        Assert.Equal("/dang-nhap?tu-choi=1", operations.Headers.Location?.OriginalString);

        var second = "admin-" + Guid.NewGuid().ToString("N");
        using var added = await SubmitAsync(owner, "/admin/tai-khoan/tao", "/admin/tai-khoan/tao", new()
        {
            ["tenDangNhap"] = second, ["hoTen"] = second, ["email"] = second + "@example.test",
            ["vaiTro"] = "Admin", ["matKhau"] = password, ["trangThai"] = "HoatDong"
        });
        Assert.Equal(HttpStatusCode.Redirect, added.StatusCode);
        using var additionalAdmin = host.CreateClient();
        using var additionalLogin = await LoginAsync(additionalAdmin, second, password);
        Assert.Equal("/admin", additionalLogin.Headers.Location?.OriginalString);
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string password) =>
        SubmitAsync(client, "/dang-nhap", "/dang-nhap", new() { ["Email"] = email, ["Password"] = password });

    private static async Task<HttpResponseMessage> SubmitAsync(HttpClient client, string formPath, string target,
        Dictionary<string, string> fields)
    {
        string html = await client.GetStringAsync(formPath);
        string token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(token);
        fields["__RequestVerificationToken"] = token;
        return await client.PostAsync(target, new FormUrlEncodedContent(fields));
    }

    private static async Task<string> ReadMailValueAsync(string outbox, string recipient, string pattern)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!deadline.IsCancellationRequested)
        {
            foreach (var path in Directory.Exists(outbox) ? Directory.GetFiles(outbox, recipient + "-*.eml") : [])
            {
                var mime = File.ReadAllText(path);
                var part = Regex.Match(mime, "Content-Type: text/html; charset=utf-8\\r\\nContent-Transfer-Encoding: base64\\r\\n\\r\\n([A-Za-z0-9+/=\\r\\n]+)\\r\\n--");
                if (!part.Success) continue;
                var html = Encoding.UTF8.GetString(Convert.FromBase64String(part.Groups[1].Value));
                var match = Regex.Match(html, pattern);
                if (match.Success) return WebUtility.HtmlDecode(match.Groups[1].Value);
            }
            await Task.Delay(150);
        }
        throw new InvalidOperationException("Missing recovery email in the test outbox.");
    }
}
