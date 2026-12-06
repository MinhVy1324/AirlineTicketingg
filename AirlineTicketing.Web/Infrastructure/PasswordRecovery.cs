using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AirlineTicketing.BUS;
using AirlineTicketing.DAL;
using AirlineTicketing.Domain;
using AirlineTicketing.Web.Infrastructure.Email;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using static AirlineTicketing.Web.Infrastructure.UiLanguage;

namespace AirlineTicketing.Web.Infrastructure;

public sealed class PasswordRecovery(AppDbContext db, TaiKhoanBUS accounts, EmailDeliveryQueue mail,
    IDataProtectionProvider protection, TimeProvider clock)
{
    public const int Minutes = 10;
    private readonly ITimeLimitedDataProtector protector =
        protection.CreateProtector("AeroViet.PasswordRecovery.Code.v1").ToTimeLimitedDataProtector();

    private sealed record Challenge(string Email, string? Username, string Stamp, string Code);

    public async Task<string> RequestAsync(string gmail, string? username, CancellationToken ct)
    {
        var account = await FindAsync(gmail, username, ct);
        var code = RandomNumberGenerator.GetInt32(100_000_000).ToString("D8", CultureInfo.InvariantCulture);
        var stamp = account is null ? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) : Stamp(account);
        var expires = clock.GetUtcNow().AddMinutes(Minutes);
        var token = protector.Protect(JsonSerializer.Serialize(new Challenge(gmail, username, stamp, code)), expires);
        if (account is not null)
        {
            var subject = T("Mã xác minh khôi phục mật khẩu AeroViet", "AeroViet password recovery code");
            var instruction = T($"Nhập mã này trong {Minutes} phút để nhận mật khẩu mới.",
                $"Enter this code within {Minutes} minutes to receive a new password.");
            await mail.QueueAccountAsync(Message(gmail, subject, instruction, code), expires, ct);
        }
        return token;
    }

    public async Task<string?> ConfirmAsync(string? token, string? code, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 2048 || code?.Length != 8 || !code.All(char.IsAsciiDigit))
            return null;
        Challenge? challenge;
        try { challenge = JsonSerializer.Deserialize<Challenge>(protector.Unprotect(token)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
        if (challenge is null || !CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(code), Encoding.ASCII.GetBytes(challenge.Code))) return null;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = await FindAsync(challenge.Email, challenge.Username, ct);
        if (account is null || Stamp(account) != challenge.Stamp) return null;
        var password = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(15));
        if (!await accounts.DatLaiMatKhauAsync(account, password, ct)) return null;
        var subject = T("Mật khẩu AeroViet mới", "Your new AeroViet password");
        var instruction = T("Đã xác minh tài khoản. Dùng mật khẩu dưới đây để đăng nhập.",
            "Account verified. Use the password below to sign in.");
        await mail.QueueAccountAsync(Message(challenge.Email, subject, instruction, password),
            clock.GetUtcNow().AddMinutes(30), ct);
        await transaction.CommitAsync(ct);
        return password;
    }

    private async Task<TaiKhoan?> FindAsync(string gmail, string? username, CancellationToken ct)
    {
        var query = db.TaiKhoans.AsNoTracking().Where(a => a.VaiTro == VaiTro.KhachHang
            && a.TrangThai == TrangThaiTaiKhoan.HoatDong
            && (a.Email.ToLower() == gmail || (a.Email.EndsWith(TaiKhoan.InternalEmailSuffix)
                && a.GmailLienHe != null && a.GmailLienHe.ToLower() == gmail)));
        if (!string.IsNullOrEmpty(username))
            query = query.Where(a => a.TenDangNhap.ToLower() == username);
        var matches = await query.Take(2).ToListAsync(ct);
        return matches.Count == 1 ? matches[0] : null;
    }

    private static string Stamp(TaiKhoan account) => AccountLinks.Credential($"{account.Id}:{account.MatKhauHash}");

    private static EmailMessage Message(string to, string subject, string instruction, string secret) => new()
    {
        To = to, Subject = subject,
        HtmlBody = $"<p>{instruction}</p><p><strong>{secret}</strong></p>",
        TextBody = $"{instruction}\n{secret}"
    };
}
