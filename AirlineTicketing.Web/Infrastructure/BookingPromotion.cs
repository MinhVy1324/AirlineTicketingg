using System.Security.Cryptography;
using AirlineTicketing.BUS;
using AirlineTicketing.DAL;
using AirlineTicketing.Domain;
using Microsoft.EntityFrameworkCore;

namespace AirlineTicketing.Web.Infrastructure;

public sealed class BookingPromotion(IConfiguration configuration, TimeProvider clock, AppDbContext db)
{
    public const string Code = "AERONEW";
    public const decimal Minimum = 3_000_000m;
    public const decimal MaximumDiscount = 100_000m;
    private const string RandomLetters = "ABCDEFGHJKLMNPQRSTUVWXYZ";

    public DateTimeOffset EndsAt { get; } = configuration.GetValue<DateTimeOffset?>("Promotion:EndsAt")
        ?? new DateTimeOffset(2027, 1, 1, 0, 0, 0, ChuyenBayBUS.VietnamOffset);

    public bool IsActive => clock.GetUtcNow() < EndsAt;
    public string EndsAtText => EndsAt.ToOffset(ChuyenBayBUS.VietnamOffset).AddMinutes(-1).ToString("HH:mm dd/MM/yyyy");

    public DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(ChuyenBayBUS.VietnamOffset).DateTime);

    public static string GenerateRandomCode(int length = 6)
    {
        Span<char> chars = stackalloc char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = RandomLetters[RandomNumberGenerator.GetInt32(RandomLetters.Length)];
        }
        return new string(chars);
    }

    private KhuyenMai DefaultOffer => new()
    {
        Ma = Code,
        Ten = UiLanguage.T("Ưu đãi đặt vé", "Booking offer"),
        DonToiThieu = Minimum,
        GiamToiDa = MaximumDiscount,
        TuNgay = new DateOnly(2026, 1, 1),
        DenNgay = DateOnly.FromDateTime(EndsAt.ToOffset(ChuyenBayBUS.VietnamOffset).AddTicks(-1).DateTime),
        DaKhoa = false
    };

    public async Task EnsureDefaultOfferInDbAsync(CancellationToken ct = default)
    {
        if (await db.KhuyenMais.AsNoTracking().AnyAsync(x => x.Ma == Code, ct)) return;
        db.KhuyenMais.Add(DefaultOffer);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Ignore concurrent insert race if another request seeded it first.
        }
    }

    private IQueryable<KhuyenMai> ActiveOffers()
    {
        var today = Today;
        return db.KhuyenMais.AsNoTracking().Where(x => !x.DaKhoa && x.TuNgay <= today && x.DenNgay >= today);
    }

    public async Task<IReadOnlyList<KhuyenMai>> ActiveAsync(CancellationToken ct, int? customerId = null)
    {
        await EnsureDefaultOfferInDbAsync(ct);
        var query = ActiveOffers().Where(x => x.KhachHangId == null || (customerId.HasValue && x.KhachHangId == customerId.Value));
        return await query
            .OrderByDescending(x => x.KhachHangId.HasValue)
            .ThenByDescending(x => x.TuNgay)
            .ThenBy(x => x.Ma)
            .ToListAsync(ct);
    }

    public async Task<KhuyenMai?> FindActiveAsync(string code, CancellationToken ct)
    {
        await EnsureDefaultOfferInDbAsync(ct);
        return await ActiveOffers().SingleOrDefaultAsync(x => x.Ma == code, ct);
    }

    public async Task<decimal> GetCustomerAnnualSpendAsync(int customerId, int year, CancellationToken ct)
    {
        var startUtc = new DateTimeOffset(year, 1, 1, 0, 0, 0, ChuyenBayBUS.VietnamOffset).ToUniversalTime();
        var endUtc = new DateTimeOffset(year + 1, 1, 1, 0, 0, 0, ChuyenBayBUS.VietnamOffset).ToUniversalTime();
        return await db.DatVes.AsNoTracking()
            .Where(b => b.KhachHangId == customerId
                && b.NgayDat >= startUtc && b.NgayDat < endUtc
                && (b.TrangThai == TrangThaiDatVe.DaXacNhan
                    || b.ThanhToans.Any(p => p.TrangThai == TrangThaiThanhToan.ThanhCong)))
            .SumAsync(b => b.TongTien, ct);
    }

    public async Task<IReadOnlyList<KhuyenMai>> IssueAnnualSpendRewardsAsync(
        string? templateCode = null,
        int? specificCustomerId = null,
        CancellationToken ct = default)
    {
        var today = Today;
        var year = today.Year;
        var startUtc = new DateTimeOffset(year, 1, 1, 0, 0, 0, ChuyenBayBUS.VietnamOffset).ToUniversalTime();
        var endUtc = new DateTimeOffset(year + 1, 1, 1, 0, 0, 0, ChuyenBayBUS.VietnamOffset).ToUniversalTime();

        var templateQuery = db.KhuyenMais.AsNoTracking()
            .Where(x => !x.DaKhoa && x.KhachHangId == null && x.NguongChiTieuNam.HasValue && x.NguongChiTieuNam > 0
                && x.TuNgay <= today && x.DenNgay >= today);
        if (!string.IsNullOrWhiteSpace(templateCode))
        {
            var normalized = templateCode.Trim().ToUpperInvariant();
            templateQuery = templateQuery.Where(x => x.Ma == normalized);
        }

        var templates = await templateQuery.ToListAsync(ct);
        if (templates.Count == 0) return [];

        var spendQuery = db.DatVes.AsNoTracking()
            .Where(b => b.NgayDat >= startUtc && b.NgayDat < endUtc
                && (b.TrangThai == TrangThaiDatVe.DaXacNhan
                    || b.ThanhToans.Any(p => p.TrangThai == TrangThaiThanhToan.ThanhCong)));
        if (specificCustomerId.HasValue)
        {
            spendQuery = spendQuery.Where(b => b.KhachHangId == specificCustomerId.Value);
        }

        var customerSpends = await spendQuery
            .GroupBy(b => b.KhachHangId)
            .Select(g => new { CustomerId = g.Key, TotalSpent = g.Sum(x => x.TongTien) })
            .ToListAsync(ct);
        if (customerSpends.Count == 0) return [];

        var existingCodes = new HashSet<string>(
            await db.KhuyenMais.AsNoTracking().Select(x => x.Ma).ToListAsync(ct),
            StringComparer.OrdinalIgnoreCase);
        var yearStartDate = new DateOnly(year, 1, 1);
        var alreadyIssuedPairs = new HashSet<(int CustomerId, string SourceCode)>(
            await db.KhuyenMais.AsNoTracking()
                .Where(x => x.KhachHangId.HasValue && x.MaNguon != null && x.TuNgay >= yearStartDate)
                .Select(x => new { CustomerId = x.KhachHangId!.Value, SourceCode = x.MaNguon! })
                .ToListAsync(ct)
                .ContinueWith(t => t.Result.Select(x => (x.CustomerId, x.SourceCode.ToUpperInvariant())), ct));

        var created = new List<KhuyenMai>();
        foreach (var template in templates)
        {
            var threshold = template.NguongChiTieuNam!.Value;
            foreach (var customer in customerSpends.Where(c => c.TotalSpent >= threshold))
            {
                var pair = (customer.CustomerId, template.Ma.ToUpperInvariant());
                if (alreadyIssuedPairs.Contains(pair)) continue;

                string randomCode;
                do
                {
                    randomCode = GenerateRandomCode(6);
                } while (!existingCodes.Add(randomCode));

                var reward = new KhuyenMai
                {
                    Ma = randomCode,
                    Ten = $"{template.Ten} · Quà tri ân chi tiêu năm {year}",
                    DonToiThieu = template.DonToiThieu,
                    GiamToiDa = template.GiamToiDa,
                    PhanTramGiam = template.PhanTramGiam,
                    DaKhoa = false,
                    ChiDungMotLanMoiTaiKhoan = true,
                    NguongChiTieuNam = template.NguongChiTieuNam,
                    KhachHangId = customer.CustomerId,
                    MaNguon = template.Ma,
                    TuNgay = today,
                    DenNgay = template.DenNgay
                };
                db.KhuyenMais.Add(reward);
                created.Add(reward);
                alreadyIssuedPairs.Add(pair);
            }
        }

        if (created.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        return created;
    }

    public async Task<IReadOnlyList<AirlineTicketing.Web.ViewModels.SuggestedPromotion>> FindEligibleForBookingAsync(
        DatVe booking,
        CancellationToken ct = default)
    {
        var candidates = await ActiveAsync(ct, booking.KhachHangId);
        if (candidates.Count == 0) return [];

        var subtotal = booking.TongTien + booking.GiamGia;
        var emailLower = (booking.EmailLienHe ?? booking.KhachHang?.Email ?? string.Empty).Trim().ToLowerInvariant();
        var usedCodes = new HashSet<string>(
            await db.DatVes.AsNoTracking()
                .Where(b => b.Id != booking.Id
                    && b.MaKhuyenMai != null && b.MaKhuyenMai != ""
                    && b.TrangThai != TrangThaiDatVe.DaHuy
                    && b.TrangThai != TrangThaiDatVe.HetHan
                    && (b.KhachHangId == booking.KhachHangId
                        || (emailLower.Length > 0 && ((b.EmailLienHe != null && b.EmailLienHe.ToLower() == emailLower)
                            || b.KhachHang.Email.ToLower() == emailLower))))
                .Select(b => b.MaKhuyenMai!)
                .Distinct()
                .ToListAsync(ct),
            StringComparer.OrdinalIgnoreCase);

        decimal? yearlySpendCache = null;
        var eligible = new List<AirlineTicketing.Web.ViewModels.SuggestedPromotion>();
        foreach (var offer in candidates)
        {
            if (offer.KhachHangId.HasValue && offer.KhachHangId.Value != booking.KhachHangId) continue;
            if (offer.ChiDungMotLanMoiTaiKhoan && usedCodes.Contains(offer.Ma)) continue;

            if (offer.NguongChiTieuNam is > 0 && !offer.KhachHangId.HasValue)
            {
                yearlySpendCache ??= await GetCustomerAnnualSpendAsync(booking.KhachHangId, Today.Year, ct);
                if (yearlySpendCache.Value < offer.NguongChiTieuNam.Value) continue;
            }

            decimal discount;
            string rule;
            if (offer.PhanTramGiam is > 0 and <= 100)
            {
                if (subtotal < offer.DonToiThieu) continue;
                var pct = decimal.Round(subtotal * offer.PhanTramGiam.Value / 100m, 0, MidpointRounding.AwayFromZero);
                discount = Math.Min(Math.Min(pct, offer.GiamToiDa), subtotal);
                rule = UiLanguage.T($"Giảm {offer.PhanTramGiam}% · tối đa {Money.Vnd(offer.GiamToiDa)}",
                    $"{offer.PhanTramGiam}% off · up to {Money.Vnd(offer.GiamToiDa)}");
            }
            else
            {
                if (subtotal < offer.DonToiThieu || booking.PhiDichVu <= 0) continue;
                discount = Math.Min(offer.GiamToiDa, booking.PhiDichVu);
                rule = UiLanguage.T($"Giảm tối đa {Money.Vnd(offer.GiamToiDa)} phí dịch vụ",
                    $"Up to {Money.Vnd(offer.GiamToiDa)} off service fee");
            }

            if (discount <= 0) continue;
            eligible.Add(new AirlineTicketing.Web.ViewModels.SuggestedPromotion(
                offer.Ma,
                offer.Ten,
                discount,
                offer.KhachHangId.HasValue,
                offer.ChiDungMotLanMoiTaiKhoan,
                offer.NguongChiTieuNam,
                rule));
        }

        return eligible
            .OrderByDescending(x => x.IsPersonal)
            .ThenByDescending(x => x.EstimatedDiscount)
            .ThenBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public string EndText(KhuyenMai offer) => offer.DenNgay.ToString("dd/MM/yyyy");
}
