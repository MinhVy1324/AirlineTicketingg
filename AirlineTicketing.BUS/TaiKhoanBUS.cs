using AirlineTicketing.DAL;
using AirlineTicketing.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AirlineTicketing.BUS;

public sealed record KetQuaDangNhap(TaiKhoan? TaiKhoan = null, bool BiKhoa = false);
public sealed record HoSoTaiKhoan(string HoTen, string Email, string? SoDienThoai,
    string? GmailLienHe, bool UsernameAccount, bool NeedsProfile);

public sealed class TaiKhoanBUS(AppDbContext db, TimeProvider clock)
{
    public Task<TaiKhoan?> TimTheoEmailAsync(string email, CancellationToken ct)
    {
        var normalized = email.Trim().ToLowerInvariant();
        return db.TaiKhoans.AsNoTracking().FirstOrDefaultAsync(a => a.Email.ToLower() == normalized, ct);
    }

    public async Task<bool> TaoKhachHangAsync(string tenDangNhap, string matKhau, CancellationToken ct)
    {
        var username = tenDangNhap.ToLowerInvariant();
        if (await db.TaiKhoans.AnyAsync(a => a.TenDangNhap == username || a.TenDangNhap.ToLower() == username, ct))
            return false;
        db.TaiKhoans.Add(new TaiKhoan
        {
            TenDangNhap = username,
            Email = Guid.NewGuid().ToString("N") + TaiKhoan.InternalEmailSuffix,
            HoTen = username,
            MatKhauHash = PasswordHelper.Hash(matKhau),
            VaiTro = VaiTro.KhachHang,
            TrangThai = TrangThaiTaiKhoan.HoatDong,
            NgayTao = clock.GetUtcNow()
        });
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return false;
        }
    }

    public async Task<bool> DatLaiMatKhauAsync(TaiKhoan account, string matKhau, CancellationToken ct)
    {
        var hash = PasswordHelper.Hash(matKhau);
        return await ActiveCustomer(account.Id)
            .Where(a => a.MatKhauHash == account.MatKhauHash && a.Email == account.Email
                && a.GmailLienHe == account.GmailLienHe)
            .ExecuteUpdateAsync(update => update.SetProperty(a => a.MatKhauHash, hash), ct) == 1;
    }

    public async Task<KetQuaDangNhap> DangNhapAsync(string tenDangNhap, string matKhau, string? diaChiIp, CancellationToken ct)
    {
        var identifier = tenDangNhap.ToLowerInvariant();
        var account = await db.TaiKhoans.AsNoTracking()
            .Where(a => a.TenDangNhap == identifier || a.TenDangNhap.ToLower() == identifier
                || (!a.Email.EndsWith(TaiKhoan.InternalEmailSuffix) && a.Email.ToLower() == identifier))
            .OrderByDescending(a => a.TenDangNhap == identifier)
            .FirstOrDefaultAsync(ct);
        if (account is null || !PasswordHelper.Verify(matKhau, account.MatKhauHash))
        {
            await GhiNhatKyAsync(null, tenDangNhap, "Khách", "Đăng nhập thất bại", tenDangNhap,
                KetQuaNhatKy.ThatBai, diaChiIp, "Sai tên đăng nhập hoặc mật khẩu.", ct);
            return new();
        }
        if (account.TrangThai == TrangThaiTaiKhoan.BiKhoa)
        {
            await GhiNhatKyAsync(account.Id, account.HoTen, account.VaiTro.ToString(), "Đăng nhập bị chặn", account.TenDangNhap,
                KetQuaNhatKy.ThatBai, diaChiIp, "Tài khoản đã bị khóa.", ct);
            return new(BiKhoa: true);
        }

        var customerId = account.KhachHangId;
        if (account.VaiTro == VaiTro.KhachHang && !customerId.HasValue && !account.UsesUsernameRegistration())
        {
            var email = account.Email.ToLowerInvariant();
            customerId = await db.KhachHangs.AsNoTracking().Where(k => k.Email.ToLower() == email)
                .OrderBy(k => k.Id).Select(k => (int?)k.Id).FirstOrDefaultAsync(ct);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        var updated = await db.TaiKhoans.Where(a => a.Id == account.Id
                && a.TrangThai == TrangThaiTaiKhoan.HoatDong && a.VaiTro == account.VaiTro
                && a.MatKhauHash == account.MatKhauHash && a.Email == account.Email)
            .ExecuteUpdateAsync(update => update
                .SetProperty(a => a.LanDangNhapCuoi, a => a.LanDangNhapCuoi > now ? a.LanDangNhapCuoi : now)
                .SetProperty(a => a.KhachHangId, a => a.KhachHangId ?? customerId), ct);
        if (updated == 0) return new();

        await GhiNhatKyAsync(account.Id, account.HoTen, account.VaiTro.ToString(), "Đăng nhập", account.TenDangNhap,
            KetQuaNhatKy.ThanhCong, diaChiIp, null, ct);
        var signedIn = await db.TaiKhoans.AsNoTracking().SingleAsync(a => a.Id == account.Id, ct);
        await transaction.CommitAsync(ct);
        return new(signedIn);
    }

    public async Task<HoSoTaiKhoan?> LayHoSoAsync(int id, CancellationToken ct)
    {
        var account = await ActiveCustomer(id).AsNoTracking().SingleOrDefaultAsync(ct);
        return account is null ? null : new(account.NeedsProfile() ? "" : account.HoTen, account.Email,
            account.SoDienThoai, account.GmailLienHe, account.UsesUsernameRegistration(), account.NeedsProfile());
    }

    public async Task<bool> CapNhatHoSoAsync(int id, string hoTen, string? soDienThoai, string? gmail, string? diaChiIp, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = await ActiveCustomer(id).AsNoTracking().SingleOrDefaultAsync(ct);
        if (account is null) return false;
        // An unverified contact address never identifies a booking owner.
        int? customerId = account.KhachHangId;
        if (account.NeedsProfile())
        {
            var customer = new KhachHang { HoTen = hoTen, Email = account.Email, SoDienThoai = soDienThoai!, NgayTao = clock.GetUtcNow() };
            db.KhachHangs.Add(customer);
            await db.SaveChangesAsync(ct);
            customerId = customer.Id;
        }
        var updated = await ActiveCustomer(id).Where(a => a.KhachHangId == account.KhachHangId)
            .ExecuteUpdateAsync(update => update
            .SetProperty(a => a.HoTen, hoTen)
            .SetProperty(a => a.SoDienThoai, soDienThoai)
            .SetProperty(a => a.GmailLienHe, a => account.UsesUsernameRegistration() ? gmail : a.GmailLienHe)
            .SetProperty(a => a.KhachHangId, a => a.KhachHangId ?? customerId), ct);
        if (updated == 0) return false;
        await GhiNhatKyAsync(id, hoTen, VaiTro.KhachHang.ToString(), "Cập nhật hồ sơ", "Hồ sơ cá nhân",
            KetQuaNhatKy.ThanhCong, diaChiIp, null, ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public Task GhiNhatKyAsync(int? id, string hoTen, string vaiTro, string hanhDong, string doiTuong,
        KetQuaNhatKy ketQua, string? diaChiIp, string? chiTiet, CancellationToken ct)
    {
        db.NhatKyHoatDongs.Add(new NhatKyHoatDong
        {
            MaNhatKy = NhatKyHoatDong.TaoMa(),
            TaiKhoanId = id,
            TenNguoiDung = GioiHan(hoTen, 150),
            VaiTro = vaiTro,
            HanhDong = hanhDong,
            DoiTuong = GioiHan(doiTuong, 100),
            KetQua = ketQua,
            ChiTiet = chiTiet,
            DiaChiIp = diaChiIp,
            ThoiGian = clock.GetUtcNow()
        });
        return db.SaveChangesAsync(ct);
    }

    private IQueryable<TaiKhoan> ActiveCustomer(int id) => db.TaiKhoans.Where(a =>
        a.Id == id && a.VaiTro == VaiTro.KhachHang && a.TrangThai == TrangThaiTaiKhoan.HoatDong);

    private static string GioiHan(string value, int length)
    {
        var clean = value.Replace("\0", "");
        return string.Concat(clean.EnumerateRunes().Take(length).Select(rune => rune.ToString()));
    }
}
