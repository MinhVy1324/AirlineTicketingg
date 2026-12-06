using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using AirlineTicketing.DAL;
using AirlineTicketing.Domain;
using AirlineTicketing.Web.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AirlineTicketing.Tests;

[Collection(PostgresCollection.Name)]
public sealed class PaymentReconciliationTests
{
    private const string Checkout = "/dat-ve/thanh-toan";
    private const string Operations = "/quan-ly/doi-soat-thanh-toan";
    [PostgresFact]
    public async Task RetiredGatewayHasNoCheckoutOptionOrPublicHandlers()
    {
        await using var host = await PostgresTestHost.CreateAsync();
        await using var db = Database();
        using var owner = host.CreateClient(AppRoles.KhachHang);
        var booking = await HoldAsync(host, db, owner);
        var page = await owner.GetStringAsync(Checkout);
        Assert.DoesNotContain("vnpay", page, StringComparison.OrdinalIgnoreCase);
        using var refused = await SubmitAsync(owner, Checkout, Checkout, new() { ["payment"] = "vnpay" });
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.False(await db.ThanhToans.AnyAsync(p => p.DatVeId == booking.Id));
        using var manager = host.CreateClient(AppRoles.Manager);
        foreach (var route in new[] { "/dat-ve/vnpay/ipn", "/dat-ve/vnpay/ket-qua", "/dat-ve/vnpay/trang-thai", "/quan-ly/thanh-toan-vnpay" })
        {
            using var missing = await manager.GetAsync(route);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
    }

    [PostgresFact]
    public async Task VietQrRequiresMatchingUniqueEvidence_AndRefundsLateAndApprovedPayments()
    {
        await using var host = await PostgresTestHost.CreateAsync();
        await using var db = Database();
        using var owner = host.CreateClient();
        using var secondOwner = host.CreateClient();
        using var manager = await ManagerAsync(host, db);
        var booking = await HoldAsync(host, db, owner);
        var lateBooking = await HoldAsync(host, db, secondOwner, "3B");
        using var firstTransfer = await SubmitAsync(owner, Checkout, Checkout, new() { ["payment"] = "transfer" });
        using var secondTransfer = await SubmitAsync(secondOwner, Checkout, Checkout, new() { ["payment"] = "transfer" });
        var firstPayment = await db.ThanhToans.SingleAsync(p => p.DatVeId == booking.Id);
        var latePayment = await db.ThanhToans.SingleAsync(p => p.DatVeId == lateBooking.Id);
        var receipt = $"QR-COLLECT-{firstPayment.Id}";
        var lateReturnReceipt = $"QR-RETURN-{latePayment.Id}";
        var returnReceipt = $"QR-RETURN-{firstPayment.Id}";
        Assert.Equal("VietQR", firstPayment.NhaCungCap);
        lateBooking.HetHanGiuCho = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();

        using var legacy = await SubmitAsync(manager, Operations, "/quan-ly/dat-ve/xac-nhan-thanh-toan",
            new() { ["pnr"] = booking.MaDatVe });
        Assert.Contains("kenh=qr", legacy.Headers.Location?.OriginalString);
        var createdDay = firstPayment.NgayTao.ToOffset(TimeSpan.FromHours(7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var filters = $"?q={booking.MaDatVe}&kenh=qr&trangThai=waiting&ngay={createdDay}";
        using var mismatch = await SubmitAsync(manager, Operations + filters, $"{Operations}/doi-soat-thu{filters}", new()
        {
            ["id"] = firstPayment.Id.ToString(), ["reference"] = firstPayment.MaGiaoDich!, ["receipt"] = receipt,
            ["amount"] = (firstPayment.SoTien + 1).ToString(CultureInfo.InvariantCulture)
        });
        Assert.Equal(HttpStatusCode.Redirect, mismatch.StatusCode);
        var location = mismatch.Headers.Location!.OriginalString;
        Assert.Contains($"q={booking.MaDatVe}", location);
        Assert.Contains("kenh=qr", location);
        Assert.Contains("trangThai=waiting", location);
        Assert.Contains($"ngay={createdDay}", location);
        Assert.EndsWith($"#doi-soat-thu-{firstPayment.Id}", location);
        var formAfterError = WebUtility.HtmlDecode(await manager.GetStringAsync(location));
        Assert.Contains("Số tiền trên chứng từ phải khớp", formAfterError);
        Assert.Contains($"value=\"{receipt}\"", formAfterError);
        Assert.Contains("aria-invalid=\"true\"", formAfterError);
        Assert.Equal(TrangThaiThanhToan.ChoXuLy, (await db.ThanhToans.AsNoTracking().SingleAsync(p => p.Id == firstPayment.Id)).TrangThai);

        using var matched = await RecordTransferAsync(manager, firstPayment, receipt, firstPayment.SoTien);
        using var repeated = await RecordTransferAsync(manager, firstPayment, receipt, firstPayment.SoTien);
        Assert.Equal(TrangThaiDatVe.DaXacNhan, (await db.DatVes.AsNoTracking().SingleAsync(b => b.Id == booking.Id)).TrangThai);
        Assert.Equal(1, await db.EmailDeliveryJobs.CountAsync(e => e.BookingId == booking.Id));
        using var reused = await RecordTransferAsync(manager, latePayment, $" {receipt.ToLowerInvariant()} ", latePayment.SoTien);
        Assert.Equal(TrangThaiThanhToan.ChoXuLy, (await db.ThanhToans.AsNoTracking().SingleAsync(p => p.Id == latePayment.Id)).TrangThai);

        using var late = await RecordTransferAsync(manager, latePayment, $"QR-LATE-{latePayment.Id}", latePayment.SoTien);
        var unusedRefund = await db.HoanTiens.SingleAsync(r => r.ThanhToanId == latePayment.Id);
        Assert.Equal(latePayment.SoTien, unusedRefund.SoTien);
        Assert.Null(unusedRefund.YeuCauDoiHoanId);
        using var reusedForRefund = await RecordRefundAsync(manager, unusedRefund, receipt, unusedRefund.SoTien, "success");
        Assert.False(await db.ChungTuDoiSoats.AnyAsync(e => e.HoanTienId == unusedRefund.Id));
        using var refunded = await RecordRefundAsync(manager, unusedRefund, lateReturnReceipt, unusedRefund.SoTien, "success");
        await db.Entry(unusedRefund).ReloadAsync();
        Assert.Equal(TrangThaiHoanTien.ThanhCong, unusedRefund.TrangThai);
        Assert.False(await db.Ves.AnyAsync(v => v.DatVeId == lateBooking.Id && v.TrangThai == TrangThaiVe.DaPhatHanh));

        using var customer = host.CreateClient(AppRoles.KhachHang, booking.EmailLienHe, booking.KhachHangId);
        using var requested = await SubmitAsync(customer, "/tra-cuu", "/ve-cua-toi/yeu-cau-hoan",
            new() { ["pnr"] = booking.MaDatVe, ["reason"] = "Hoàn VietQR demo" });
        var request = await db.YeuCauDoiHoans.SingleAsync(r => r.DatVeId == booking.Id);
        using var approved = await SubmitAsync(manager, "/tra-cuu", "/quan-ly/doi-hoan/duyet",
            new() { ["yeu-cau-id"] = request.Id.ToString() });
        var approvedRefund = await db.HoanTiens.SingleAsync(r => r.YeuCauDoiHoanId == request.Id);
        using var paid = await RecordRefundAsync(manager, approvedRefund, returnReceipt, approvedRefund.SoTien, "success");
        await db.Entry(request).ReloadAsync();
        Assert.Equal(TrangThaiYeuCau.HoanTat, request.TrangThai);
        Assert.Equal(TrangThaiVe.DaHoanTien, (await db.Ves.AsNoTracking().SingleAsync(v => v.DatVeId == booking.Id)).TrangThai);
        Assert.Equal(4, await db.ChungTuDoiSoats.CountAsync(e => e.ThanhToanId == firstPayment.Id || e.ThanhToanId == latePayment.Id));
        await db.Entry(approvedRefund).ReloadAsync();
        var day = approvedRefund.NgayHoanTat!.Value.ToOffset(TimeSpan.FromHours(7));
        var ledger = WebUtility.HtmlDecode(await manager.GetStringAsync(
            $"{Operations}?tab=hoan&kenh=qr&q={returnReceipt}&trangThai=done&ngay={day:yyyy-MM-dd}"));
        Assert.Contains(booking.MaDatVe, ledger);
        Assert.Contains(returnReceipt, ledger);
        Assert.DoesNotContain(lateReturnReceipt, ledger);
        var previousDay = await manager.GetStringAsync($"{Operations}?tab=hoan&kenh=qr&q={returnReceipt}&ngay={day.AddDays(-1):yyyy-MM-dd}");
        Assert.DoesNotContain($"{returnReceipt}</strong>", previousDay);
    }

    private static async Task<HttpClient> ManagerAsync(PostgresTestHost host, AppDbContext db)
    {
        var login = "staff-" + Guid.NewGuid().ToString("N");
        var staff = new TaiKhoan
        {
            TenDangNhap = login, HoTen = "Test Manager", Email = login + "@example.test",
            VaiTro = VaiTro.Manager, MatKhauHash = "unused-in-test", NgayTao = DateTimeOffset.UtcNow
        };
        db.TaiKhoans.Add(staff);
        await db.SaveChangesAsync();
        return host.CreateClient(AppRoles.Manager, taiKhoanId: staff.Id);
    }

    private static Task<HttpResponseMessage> RecordTransferAsync(HttpClient staff, ThanhToan payment, string evidence, decimal amount) =>
        SubmitAsync(staff, Operations, $"{Operations}/doi-soat-thu", new()
        {
            ["id"] = payment.Id.ToString(), ["reference"] = payment.MaGiaoDich!, ["receipt"] = evidence,
            ["amount"] = amount.ToString(CultureInfo.InvariantCulture)
        });

    private static Task<HttpResponseMessage> RecordRefundAsync(HttpClient staff, HoanTien refund, string evidence, decimal amount,
        string result) =>
        SubmitAsync(staff, "/tra-cuu", $"{Operations}/doi-soat-hoan", new()
        {
            ["id"] = refund.Id.ToString(), ["reference"] = refund.MaGiaoDich!, ["receipt"] = evidence,
            ["amount"] = amount.ToString(CultureInfo.InvariantCulture), ["confirmed"] = "true",
            ["result"] = result
        });

    private static async Task<DatVe> HoldAsync(PostgresTestHost host, AppDbContext db, HttpClient owner, string seat = "3A")
    {
        var flightId = await db.Ves.Where(x => x.DatVe.MaDatVe == host.Data.PnrA).Select(x => x.ChuyenBayId).SingleAsync();
        var identity = Guid.NewGuid().ToString("N")[..16];
        var email = $"vietqr-{identity}@example.test";
        const string path = "/dat-ve/hanh-khach";
        using var held = await SubmitAsync(owner, $"{path}?flightId={flightId}", path, new()
        {
            ["flightId"] = flightId.ToString(), ["seat"] = seat, ["baggage"] = "none", ["lastName"] = "NGUYEN",
            ["firstName"] = "DEMO", ["gender"] = "Nam", ["dateOfBirth"] = "01/01/1990",
            ["nationality"] = "Việt Nam", ["identityNumber"] = identity, ["email"] = email, ["phone"] = "0900000000"
        });
        Assert.Equal(Checkout, held.Headers.Location?.OriginalString);
        return await db.DatVes.SingleAsync(x => x.EmailLienHe == email);
    }

    private static async Task<HttpResponseMessage> SubmitAsync(HttpClient client, string form, string target, Dictionary<string, string> fields)
    {
        var page = await client.GetStringAsync(form);
        fields["__RequestVerificationToken"] = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(fields["__RequestVerificationToken"]);
        return await client.PostAsync(target, new FormUrlEncodedContent(fields));
    }

    private static AppDbContext Database() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(PostgresTestConnection.Require()).Options);
}
