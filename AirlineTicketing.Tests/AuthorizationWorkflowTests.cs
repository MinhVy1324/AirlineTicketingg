using System.Net;
using System.Text.RegularExpressions;
using AirlineTicketing.DAL;
using AirlineTicketing.Domain;
using AirlineTicketing.Web.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace AirlineTicketing.Tests;

/// <summary>
/// Kiểm thử tích hợp toàn bộ 8 kịch bản phân quyền và quản lý tài khoản (Task 1–7)
/// với Cookie Authentication thật, Antiforgery thật và AccountSessionValidator thật.
/// </summary>
public sealed class AuthorizationWorkflowTests
{
    private static readonly Regex VerificationTokenRegex = new(
        @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    [Fact]
    public async Task Task7_01_DangNhapTungVaiTro_VaTruyCapDashboardTuongUng()
    {
        await using var host = await AuthTestHost.CreateAsync();

        using var adminClient = host.CreateBrowserClient();
        var adminLogin = await host.LoginAsync(adminClient, "admin", "123456");
        Assert.Equal(HttpStatusCode.Redirect, adminLogin.StatusCode);
        Assert.Equal("/admin", adminLogin.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/admin")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/quan-ly")).StatusCode);

        var adminHomeHtml = await (await adminClient.GetAsync("/")).Content.ReadAsStringAsync();
        Assert.Contains("href=\"/admin\"", adminHomeHtml);
        Assert.Contains("href=\"/quan-ly\"", adminHomeHtml);

        using var staffClient = host.CreateBrowserClient();
        var staffLogin = await host.LoginAsync(staffClient, "manager", "123456");
        Assert.Equal(HttpStatusCode.Redirect, staffLogin.StatusCode);
        Assert.Equal("/quan-ly", staffLogin.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await staffClient.GetAsync("/quan-ly")).StatusCode);

        var staffHomeHtml = await (await staffClient.GetAsync("/")).Content.ReadAsStringAsync();
        Assert.Contains("href=\"/quan-ly\"", staffHomeHtml);
        Assert.DoesNotContain("href=\"/admin\"", staffHomeHtml);

        using var customerClient = host.CreateBrowserClient();
        var customerLogin = await host.LoginAsync(customerClient, "minhanh", "123456");
        Assert.Equal(HttpStatusCode.Redirect, customerLogin.StatusCode);
        Assert.Equal("/ve-cua-toi", customerLogin.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await customerClient.GetAsync("/ve-cua-toi")).StatusCode);

        var customerHomeHtml = await (await customerClient.GetAsync("/")).Content.ReadAsStringAsync();
        Assert.Contains("href=\"/ve-cua-toi\"", customerHomeHtml);
        Assert.DoesNotContain("href=\"/admin\"", customerHomeHtml);
        Assert.DoesNotContain("href=\"/quan-ly\"", customerHomeHtml);
    }

    [Fact]
    public async Task Task7_02_NguoiChuaDangNhap_TruyCapTrangBaoVe_ChuyenVeDangNhap()
    {
        await using var host = await AuthTestHost.CreateAsync();
        using var anonymous = host.CreateBrowserClient();

        foreach (var path in new[] { "/admin", "/admin/tai-khoan", "/admin/vai-tro", "/quan-ly", "/ve-cua-toi" })
        {
            var resp = await anonymous.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
            Assert.Contains("/dang-nhap", resp.Headers.Location?.OriginalString);
        }
    }

    [Fact]
    public async Task Task7_03_NhanVienVaKhachHang_TruyCapKhuVucTraiPhep_BiTuChoiVaHienThongBao()
    {
        await using var host = await AuthTestHost.CreateAsync();

        using var staffClient = host.CreateBrowserClient();
        await host.LoginAsync(staffClient, "manager", "123456");

        var staffAdminResp = await staffClient.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.Redirect, staffAdminResp.StatusCode);
        Assert.Equal("/dang-nhap?tu-choi=1", staffAdminResp.Headers.Location?.OriginalString);

        // Theo dõi trang chuyển hướng /dang-nhap?tu-choi=1 phải hiển thị đúng thông báo từ chối (không bị đá về Home).
        var deniedPage = await staffClient.GetAsync("/dang-nhap?tu-choi=1");
        Assert.Equal(HttpStatusCode.OK, deniedPage.StatusCode);
        var deniedHtml = await deniedPage.Content.ReadAsStringAsync();
        Assert.Contains("không có quyền truy cập", deniedHtml);

        // Nhân viên cố gửi POST tự nâng quyền cũng bị chặn hoàn toàn.
        var selfPromote = await host.PostFormAsync(staffClient, "/quan-ly", "/admin/vai-tro/doi-vai-tro", new Dictionary<string, string>
        {
            ["accountId"] = host.ManagerId.ToString(),
            ["vaiTro"] = "Admin",
            ["maNhanSu"] = "NV-002"
        });
        Assert.Equal(HttpStatusCode.Redirect, selfPromote.StatusCode);
        Assert.Equal("/dang-nhap?tu-choi=1", selfPromote.Headers.Location?.OriginalString);

        using var customerClient = host.CreateBrowserClient();
        await host.LoginAsync(customerClient, "minhanh", "123456");
        var custManagerResp = await customerClient.GetAsync("/quan-ly");
        Assert.Equal(HttpStatusCode.Redirect, custManagerResp.StatusCode);
        Assert.Equal("/dang-nhap?tu-choi=1", custManagerResp.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Task7_04_KhachHang_ChiXemDuocVeCuaMinh_VaXuLyTaiKhoanChuaLienKet()
    {
        await using var host = await AuthTestHost.CreateAsync();

        // Khách A chỉ thấy PNR của mình, không truy cập được PDF hay trang thành công của Khách B.
        using var custA = host.CreateBrowserClient();
        await host.LoginAsync(custA, "minhanh", "123456");

        var myTicketsHtml = await (await custA.GetAsync("/ve-cua-toi")).Content.ReadAsStringAsync();
        Assert.Contains(host.PnrA, myTicketsHtml);
        Assert.DoesNotContain(host.PnrB, myTicketsHtml);

        Assert.Equal(HttpStatusCode.OK, (await custA.GetAsync($"/ve/{host.PnrA}/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await custA.GetAsync($"/ve/{host.PnrB}/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await custA.GetAsync($"/dat-ve/thanh-cong?pnr={host.PnrB}")).StatusCode);

        // Tài khoản khách hàng chưa liên kết hồ sơ KhachHang -> hiện cảnh báo và tự liên kết thành công.
        using var unlinkedClient = host.CreateBrowserClient();
        await host.LoginAsync(unlinkedClient, "unlinked.user", "123456");
        var unlinkedHtml = await (await unlinkedClient.GetAsync("/ve-cua-toi")).Content.ReadAsStringAsync();
        Assert.Contains("chưa liên kết hồ sơ khách hàng", unlinkedHtml, StringComparison.OrdinalIgnoreCase);

        var linkResp = await host.PostFormAsync(unlinkedClient, "/ve-cua-toi", "/ve-cua-toi/lien-ket-ho-so", new Dictionary<string, string>());
        Assert.Equal(HttpStatusCode.Redirect, linkResp.StatusCode);

        await using (var scope = host.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var updated = await db.TaiKhoans.SingleAsync(x => x.TenDangNhap == "unlinked.user");
            Assert.NotNull(updated.KhachHangId);
        }

        // Khách hàng tự đăng ký tài khoản mới từ thông tin khách hàng -> tự liên kết KhachHang có sẵn theo email.
        using var newClient = host.CreateBrowserClient();
        var regResp = await host.PostFormAsync(newClient, "/dang-ky", "/dang-ky", new Dictionary<string, string>
        {
            ["hoTen"] = "Khách Mới",
            ["tenDangNhap"] = "khachmoi01",
            ["email"] = "existing.guest@example.com",
            ["soDienThoai"] = "0909123456",
            ["password"] = "123456",
            ["confirmPassword"] = "123456"
        });
        Assert.Equal(HttpStatusCode.Redirect, regResp.StatusCode);
        Assert.Equal("/ve-cua-toi", regResp.Headers.Location?.OriginalString);

        await using (var scope = host.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var created = await db.TaiKhoans.SingleAsync(x => x.TenDangNhap == "khachmoi01");
            Assert.Equal(VaiTro.KhachHang, created.VaiTro);
            Assert.Equal(host.ExistingGuestCustomerId, created.KhachHangId);
        }
    }

    [Fact]
    public async Task Task7_05_AdminQuanLyTaiKhoanNhanVien_ValidateMaNhanSu_VaLocTimKiem()
    {
        await using var host = await AuthTestHost.CreateAsync();
        using var adminClient = host.CreateBrowserClient();
        await host.LoginAsync(adminClient, "admin", "123456");

        // Tạo nhân viên thiếu MaNhanSu -> bị từ chối.
        var missingCode = await host.PostFormAsync(adminClient, "/admin/tai-khoan/tao", "/admin/tai-khoan/tao", new Dictionary<string, string>
        {
            ["hoTen"] = "Nhân Viên Thiếu Mã",
            ["tenDangNhap"] = "nv.thieuma",
            ["email"] = "nv.thieuma@example.com",
            ["soDienThoai"] = "0911222333",
            ["maNhanSu"] = "",
            ["vaiTro"] = "Manager",
            ["trangThai"] = "HoatDong",
            ["matKhau"] = "123456"
        });
        Assert.Equal(HttpStatusCode.OK, missingCode.StatusCode);
        Assert.Contains("bắt buộc phải có Mã nhân sự", await missingCode.Content.ReadAsStringAsync());

        // Tạo nhân viên hợp lệ với MaNhanSu mới -> thành công & lưu viết hoa.
        var validStaff = await host.PostFormAsync(adminClient, "/admin/tai-khoan/tao", "/admin/tai-khoan/tao", new Dictionary<string, string>
        {
            ["hoTen"] = "Nguyễn Nhân Viên",
            ["tenDangNhap"] = "nv.moi",
            ["email"] = "nv.moi@example.com",
            ["soDienThoai"] = "0911222333",
            ["maNhanSu"] = "nv-099",
            ["vaiTro"] = "Manager",
            ["trangThai"] = "HoatDong",
            ["matKhau"] = "123456"
        });
        Assert.Equal(HttpStatusCode.Redirect, validStaff.StatusCode);

        await using (var scope = host.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var staff = await db.TaiKhoans.SingleAsync(x => x.TenDangNhap == "nv.moi");
            Assert.Equal("NV-099", staff.MaNhanSu);
            Assert.Equal(VaiTro.Manager, staff.VaiTro);
        }

        // Kiểm tra bộ lọc tìm kiếm theo mã nhân sự + vai trò + trạng thái trên /admin/tai-khoan.
        var searchHtml = await (await adminClient.GetAsync("/admin/tai-khoan?q=NV-099&vai-tro=Manager&trang-thai=Ho%E1%BA%A1t%20%C4%91%E1%BB%99ng"))
            .Content.ReadAsStringAsync();
        Assert.Contains("Nguyễn Nhân Viên", searchHtml);
        Assert.DoesNotContain("minhanh@example.com", searchHtml);
    }

    [Fact]
    public async Task Task7_06_TaiKhoanBiKhoa_ChanDangNhap_VaVoHieuHoaPhienDangHoatDong()
    {
        await using var host = await AuthTestHost.CreateAsync();

        // 1. Tài khoản bị khóa sẵn không thể đăng nhập.
        using var lockedLoginClient = host.CreateBrowserClient();
        var blockedLogin = await host.LoginAsync(lockedLoginClient, "nam.user", "123456");
        Assert.Equal(HttpStatusCode.OK, blockedLogin.StatusCode);
        Assert.Contains("đã bị khóa", await blockedLogin.Content.ReadAsStringAsync());

        // 2. Nhân viên đang đăng nhập bình thường -> Admin khóa -> phiên cũ bị vô hiệu hóa ngay lập tức.
        using var staffClient = host.CreateBrowserClient();
        await host.LoginAsync(staffClient, "manager", "123456");
        Assert.Equal(HttpStatusCode.OK, (await staffClient.GetAsync("/quan-ly")).StatusCode);

        using var adminClient = host.CreateBrowserClient();
        await host.LoginAsync(adminClient, "admin", "123456");
        var lockResp = await host.PostFormAsync(adminClient, $"/admin/tai-khoan/khoa?id={host.ManagerId}", "/admin/tai-khoan/khoa", new Dictionary<string, string>
        {
            ["id"] = host.ManagerId.ToString(),
            ["reason"] = "Kiểm thử khóa phiên tức thì"
        });
        Assert.Equal(HttpStatusCode.Redirect, lockResp.StatusCode);

        // Request tiếp theo bằng cookie cũ của nhân viên -> bị RejectPrincipal & đá về /dang-nhap?bi-khoa=1.
        var kickedResp = await staffClient.GetAsync("/quan-ly");
        Assert.Equal(HttpStatusCode.Redirect, kickedResp.StatusCode);
        Assert.Equal("/dang-nhap?bi-khoa=1", kickedResp.Headers.Location?.OriginalString);

        var lockedNoticeHtml = await (await staffClient.GetAsync("/dang-nhap?bi-khoa=1")).Content.ReadAsStringAsync();
        Assert.Contains("Phiên đăng nhập đã được kết thúc", lockedNoticeHtml);
    }

    [Fact]
    public async Task Task7_07_DoiVaiTro_CapNhatPhienTucThi_VaBaoVeAdminCuoiCung()
    {
        await using var host = await AuthTestHost.CreateAsync();

        using var adminClient = host.CreateBrowserClient();
        await host.LoginAsync(adminClient, "admin", "123456");

        // 1. Không cho hạ quyền Admin hoạt động cuối cùng.
        var demoteLastAdmin = await host.PostFormAsync(adminClient, "/admin/vai-tro", "/admin/vai-tro/doi-vai-tro", new Dictionary<string, string>
        {
            ["accountId"] = host.AdminId.ToString(),
            ["vaiTro"] = "Manager",
            ["maNhanSu"] = "NV-001",
            ["reason"] = "Thử hạ quyền Admin cuối cùng"
        });
        Assert.Equal(HttpStatusCode.Redirect, demoteLastAdmin.StatusCode);

        await using (var scope = host.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stillAdmin = await db.TaiKhoans.SingleAsync(x => x.Id == host.AdminId);
            Assert.Equal(VaiTro.Admin, stillAdmin.VaiTro);
        }

        // 2. Khách hàng đang đăng nhập (chưa vào được /quan-ly) -> Admin nâng lên Manager -> vào được /quan-ly ngay lập tức.
        using var customerClient = host.CreateBrowserClient();
        await host.LoginAsync(customerClient, "minhanh", "123456");
        Assert.Equal(HttpStatusCode.Redirect, (await customerClient.GetAsync("/quan-ly")).StatusCode);

        var promoteResp = await host.PostFormAsync(adminClient, "/admin/vai-tro", "/admin/vai-tro/doi-vai-tro", new Dictionary<string, string>
        {
            ["accountId"] = host.CustomerAUserId.ToString(),
            ["vaiTro"] = "Manager",
            ["maNhanSu"] = "NV-088",
            ["reason"] = "Bổ nhiệm nhân viên vận hành"
        });
        Assert.Equal(HttpStatusCode.Redirect, promoteResp.StatusCode);

        // Không cần đăng nhập lại: OnValidatePrincipal tự cập nhật ClaimsPrincipal sang Manager.
        var afterPromote = await customerClient.GetAsync("/quan-ly");
        Assert.Equal(HttpStatusCode.OK, afterPromote.StatusCode);
    }

    private sealed class AuthTestHost : IAsyncDisposable
    {
        private readonly WebApplicationFactory<Program> _factory;
        private readonly string _dbName;
        private readonly string _tempRoot;

        public int AdminId { get; private set; }
        public int ManagerId { get; private set; }
        public int CustomerAUserId { get; private set; }
        public int ExistingGuestCustomerId { get; private set; }
        public string PnrA { get; } = "AV111A";
        public string PnrB { get; } = "AV222B";

        private AuthTestHost(WebApplicationFactory<Program> factory, string dbName, string tempRoot)
        {
            _factory = factory;
            _dbName = dbName;
            _tempRoot = tempRoot;
        }

        public static async Task<AuthTestHost> CreateAsync()
        {
            var dbName = $"AuthWorkflowTest_{Guid.NewGuid():N}";
            var tempRoot = Path.Combine(Path.GetTempPath(), "airline-auth-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);

            var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                var keysPath = Path.Combine(tempRoot, "keys");
                var outboxPath = Path.Combine(tempRoot, "outbox");

                builder.UseEnvironment("Development");
                builder.UseSetting("Database:Provider", "SqlServer");
                builder.UseSetting("Database:ApplyMigrationsOnStartup", "false");
                builder.UseSetting("ConnectionStrings:DefaultConnection", "Server=(localdb)\\mssqllocaldb;Database=UnusedInMemory;");
                builder.UseSetting("DataProtection:KeysPath", keysPath);
                builder.UseSetting("Email:OutboxPath", outboxPath);
                builder.UseSetting("Auth:LoginPermitLimit", "1000");
                builder.UseSetting("Auth:LoginWindowSeconds", "60");
                builder.UseSetting("App:DefaultArea", "all");

                builder.ConfigureAppConfiguration((_, cfg) =>
                {
                    cfg.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Database:Provider"] = "SqlServer",
                        ["Database:ApplyMigrationsOnStartup"] = "false",
                        ["ConnectionStrings:DefaultConnection"] = "Server=(localdb)\\mssqllocaldb;Database=UnusedInMemory;",
                        ["DataProtection:KeysPath"] = keysPath,
                        ["Email:OutboxPath"] = outboxPath,
                        ["Auth:LoginPermitLimit"] = "1000",
                        ["Auth:LoginWindowSeconds"] = "60",
                        ["App:DefaultArea"] = "all"
                    });
                });

                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<DbContextOptions<AppDbContext>>();
                    services.RemoveAll<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsConfiguration<AppDbContext>>();
                    services.RemoveAll<AppDbContext>();
                    services.RemoveAll<IHostedService>();
                    services.AddDbContext<AppDbContext>(options =>
                        options.UseInMemoryDatabase(dbName)
                            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
                });
            });

            var host = new AuthTestHost(factory, dbName, tempRoot);
            await host.SeedAsync();
            return host;
        }

        public AsyncServiceScope CreateScope() => _factory.Services.CreateAsyncScope();

        public HttpClient CreateBrowserClient() =>
            _factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });

        public async Task<HttpResponseMessage> LoginAsync(HttpClient client, string username, string password) =>
            await PostFormAsync(client, "/dang-nhap", "/dang-nhap", new Dictionary<string, string>
            {
                ["email"] = username,
                ["password"] = password,
                ["rememberMe"] = "true"
            });

        public async Task<HttpResponseMessage> PostFormAsync(
            HttpClient client,
            string tokenPageUrl,
            string postUrl,
            IDictionary<string, string> fields)
        {
            var getResp = await client.GetAsync(tokenPageUrl);
            var html = await getResp.Content.ReadAsStringAsync();
            var match = VerificationTokenRegex.Match(html);
            var payload = new Dictionary<string, string>(fields);
            if (match.Success)
            {
                payload["__RequestVerificationToken"] = match.Groups[1].Value;
            }

            return await client.PostAsync(postUrl, new FormUrlEncodedContent(payload));
        }

        private async Task SeedAsync()
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTimeOffset.UtcNow;

            var sgn = new SanBay { MaSanBay = "SGN", TenSanBay = "Tân Sơn Nhất", ThanhPho = "TP. Hồ Chí Minh", QuocGia = "Việt Nam", DangHoatDong = true };
            var han = new SanBay { MaSanBay = "HAN", TenSanBay = "Nội Bài", ThanhPho = "Hà Nội", QuocGia = "Việt Nam", DangHoatDong = true };
            var vn = new HangHangKhong { MaHang = "VN", TenHang = "Vietnam Airlines", QuocGia = "Việt Nam", DangHoatDong = true };
            var plane = new MayBay { MaMayBay = "VN-A321", TenMayBay = "Airbus A321", HangSanXuat = "Airbus", SoGhe = 180, DangHoatDong = true };
            db.SanBays.AddRange(sgn, han);
            db.HangHangKhongS.Add(vn);
            db.MayBays.Add(plane);
            await db.SaveChangesAsync();

            var route = new TuyenBay { SanBayDiId = sgn.Id, SanBayDenId = han.Id, ThoiLuongDuKienPhut = 125, DangKhaiThac = true };
            db.TuyenBays.Add(route);
            await db.SaveChangesAsync();

            var flight = new ChuyenBay
            {
                SoHieu = "VN210",
                TuyenBayId = route.Id,
                MayBayId = plane.Id,
                HangHangKhongId = vn.Id,
                GioKhoiHanh = now.AddDays(5),
                GioHaCanh = now.AddDays(5).AddHours(2),
                GiaCoBan = 1_500_000m,
                TrangThai = TrangThaiChuyenBay.DuKien
            };
            db.ChuyenBays.Add(flight);

            var custA = new KhachHang { HoTen = "Nguyễn Minh Anh", Email = "minhanh@example.com", SoDienThoai = "0912345678", NgayTao = now };
            var custB = new KhachHang { HoTen = "Trần Mai Linh", Email = "linh.tran@example.com", SoDienThoai = "0987654321", NgayTao = now };
            var guestExisting = new KhachHang { HoTen = "Khách Từng Đặt Vé", Email = "existing.guest@example.com", SoDienThoai = "0909000111", NgayTao = now };
            db.KhachHangs.AddRange(custA, custB, guestExisting);
            await db.SaveChangesAsync();
            ExistingGuestCustomerId = guestExisting.Id;

            var paxA = new HanhKhach { HoTen = "NGUYEN MINH ANH", QuocTich = "Việt Nam", SoHoChieu = "079098001234" };
            var paxB = new HanhKhach { HoTen = "TRAN MAI LINH", QuocTich = "Việt Nam", SoHoChieu = "079099005678" };
            db.HanhKhachs.AddRange(paxA, paxB);
            await db.SaveChangesAsync();

            var dvA = new DatVe
            {
                MaDatVe = PnrA, KhachHangId = custA.Id, NgayDat = now, HetHanGiuCho = now.AddMinutes(15),
                NgayXacNhan = now, TrangThai = TrangThaiDatVe.DaXacNhan, TongTien = 1_950_000m, DonViTienTe = "VND",
                ThuePhi = 380_000m, PhiDichVu = 70_000m, EmailLienHe = custA.Email, SoDienThoaiLienHe = custA.SoDienThoai
            };
            var dvB = new DatVe
            {
                MaDatVe = PnrB, KhachHangId = custB.Id, NgayDat = now, HetHanGiuCho = now.AddMinutes(15),
                NgayXacNhan = now, TrangThai = TrangThaiDatVe.DaXacNhan, TongTien = 1_950_000m, DonViTienTe = "VND",
                ThuePhi = 380_000m, PhiDichVu = 70_000m, EmailLienHe = custB.Email, SoDienThoaiLienHe = custB.SoDienThoai
            };
            db.DatVes.AddRange(dvA, dvB);
            await db.SaveChangesAsync();

            db.Ves.AddRange(
                new Ve { MaVe = "7382400000001", ChuyenBayId = flight.Id, DatVeId = dvA.Id, HanhKhachId = paxA.Id, SoGhe = "12A", HangVe = "Phổ thông", GiaVe = 1_500_000m, TrangThai = TrangThaiVe.DaPhatHanh, NgayPhatHanh = now },
                new Ve { MaVe = "7382400000002", ChuyenBayId = flight.Id, DatVeId = dvB.Id, HanhKhachId = paxB.Id, SoGhe = "12B", HangVe = "Phổ thông", GiaVe = 1_500_000m, TrangThai = TrangThaiVe.DaPhatHanh, NgayPhatHanh = now }
            );

            var admin = new TaiKhoan { TenDangNhap = "admin", MatKhauHash = PasswordHelper.Hash("123456"), HoTen = "Trần Hoàng Tùng", Email = "admin@aeroviet.vn", VaiTro = VaiTro.Admin, TrangThai = TrangThaiTaiKhoan.HoatDong, MaNhanSu = "NV-001", NgayTao = now };
            var manager = new TaiKhoan { TenDangNhap = "manager", MatKhauHash = PasswordHelper.Hash("123456"), HoTen = "Lê Quốc Long", Email = "long.manager@example.com", VaiTro = VaiTro.Manager, TrangThai = TrangThaiTaiKhoan.HoatDong, MaNhanSu = "NV-002", NgayTao = now };
            var userA = new TaiKhoan { TenDangNhap = "minhanh", MatKhauHash = PasswordHelper.Hash("123456"), HoTen = "Nguyễn Minh Anh", Email = "minhanh@example.com", VaiTro = VaiTro.KhachHang, TrangThai = TrangThaiTaiKhoan.HoatDong, KhachHangId = custA.Id, NgayTao = now };
            var lockedUser = new TaiKhoan { TenDangNhap = "nam.user", MatKhauHash = PasswordHelper.Hash("123456"), HoTen = "Đỗ Đức Nam", Email = "nam.user@example.com", VaiTro = VaiTro.KhachHang, TrangThai = TrangThaiTaiKhoan.BiKhoa, NgayTao = now };
            var unlinkedUser = new TaiKhoan { TenDangNhap = "unlinked.user", MatKhauHash = PasswordHelper.Hash("123456"), HoTen = "Khách Chưa Liên Kết", Email = "unlinked@example.com", VaiTro = VaiTro.KhachHang, TrangThai = TrangThaiTaiKhoan.HoatDong, KhachHangId = null, NgayTao = now };
            db.TaiKhoans.AddRange(admin, manager, userA, lockedUser, unlinkedUser);
            await db.SaveChangesAsync();

            AdminId = admin.Id;
            ManagerId = manager.Id;
            CustomerAUserId = userA.Id;
        }

        public ValueTask DisposeAsync()
        {
            _factory.Dispose();
            try
            {
                if (Directory.Exists(_tempRoot))
                {
                    Directory.Delete(_tempRoot, recursive: true);
                }
            }
            catch (IOException)
            {
            }

            return ValueTask.CompletedTask;
        }
    }
}
