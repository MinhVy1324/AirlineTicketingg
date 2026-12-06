using AirlineTicketing.DAL;
using AirlineTicketing.Domain;
using AirlineTicketing.Web.Infrastructure;
using AirlineTicketing.Web.Infrastructure.Payments;
using AirlineTicketing.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AirlineTicketing.Web.Controllers;

[Authorize(Policy = "StaffOnly")]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class InvoicesController(AppDbContext db) : Controller
{
    private const int PageSize = 10;

    [HttpGet("/quan-ly/hoa-don")]
    public async Task<IActionResult> Index(
        string? q,
        string? tuNgay,
        string? denNgay,
        string? chuyenBay,
        string? tuyenBay,
        string? phuongThuc,
        string? ma,
        int trang,
        CancellationToken ct)
    {
        var search = (q ?? "").Trim();
        search = search[..Math.Min(search.Length, 100)];
        var fromDateRaw = (tuNgay ?? "").Trim();
        var toDateRaw = (denNgay ?? "").Trim();
        var flightFilter = (chuyenBay ?? "").Trim().ToUpperInvariant();
        var routeFilter = (tuyenBay ?? "").Trim().ToUpperInvariant();
        var methodFilter = (phuongThuc ?? "").Trim();

        var vn = TimeSpan.FromHours(7);
        var collectionQuery = EligibleCollections();
        var baseBookings = db.DatVes.AsNoTracking().Where(booking => collectionQuery.Any(payment => payment.DatVeId == booking.Id));
        var bookings = baseBookings;

        if (search.Length > 0)
        {
            var keyword = search.ToUpperInvariant();
            bookings = bookings.Where(booking => booking.MaDatVe.ToUpper().Contains(keyword)
                || (booking.TenLienHe ?? booking.KhachHang.HoTen).ToUpper().Contains(keyword)
                || (booking.EmailLienHe ?? booking.KhachHang.Email).ToUpper().Contains(keyword)
                || booking.Ves.Any(ticket => ticket.MaVe.ToUpper().Contains(keyword))
                || booking.ThanhToans.Any(payment => payment.MaGiaoDich != null && payment.MaGiaoDich.ToUpper().Contains(keyword)));
        }

        string normalizedFrom = "";
        if (FlightMapping.TryParseDate(fromDateRaw, out var parsedFrom))
        {
            normalizedFrom = parsedFrom.ToString("yyyy-MM-dd");
            var fromUtc = new DateTimeOffset(parsedFrom.ToDateTime(TimeOnly.MinValue), vn).ToUniversalTime();
            bookings = bookings.Where(booking => booking.NgayDat >= fromUtc);
        }

        string normalizedTo = "";
        if (FlightMapping.TryParseDate(toDateRaw, out var parsedTo))
        {
            normalizedTo = parsedTo.ToString("yyyy-MM-dd");
            var toUtc = new DateTimeOffset(parsedTo.AddDays(1).ToDateTime(TimeOnly.MinValue), vn).ToUniversalTime();
            bookings = bookings.Where(booking => booking.NgayDat < toUtc);
        }

        if (flightFilter.Length > 0)
        {
            bookings = bookings.Where(booking => booking.Ves.Any(ticket => ticket.ChuyenBay.SoHieu.ToUpper() == flightFilter));
        }

        if (routeFilter.Length > 0)
        {
            var parts = routeFilter.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 2)
            {
                var orig = parts[0];
                var dest = parts[1];
                bookings = bookings.Where(booking => booking.Ves.Any(ticket =>
                    ticket.ChuyenBay.TuyenBay.SanBayDi.MaSanBay.ToUpper() == orig
                    && ticket.ChuyenBay.TuyenBay.SanBayDen.MaSanBay.ToUpper() == dest));
            }
        }

        if (Enum.TryParse<PhuongThucThanhToan>(methodFilter, ignoreCase: true, out var parsedMethod) && Enum.IsDefined(parsedMethod))
        {
            methodFilter = parsedMethod.ToString();
            bookings = bookings.Where(booking => booking.ThanhToans.Any(payment =>
                payment.TrangThai == TrangThaiThanhToan.ThanhCong && payment.PhuongThuc == parsedMethod));
        }
        else
        {
            methodFilter = "";
        }

        var count = await bookings.CountAsync(ct);
        var pages = Math.Max(1, (count + PageSize - 1) / PageSize);
        var page = Math.Clamp(trang, 1, pages);
        var rows = await bookings.OrderByDescending(booking => booking.NgayDat).ThenByDescending(booking => booking.Id)
            .Skip((page - 1) * PageSize).Take(PageSize)
            .Select(booking => new InvoiceRow(booking.MaDatVe, booking.TenLienHe ?? booking.KhachHang.HoTen,
                booking.NgayDat, booking.TongTien, booking.DonViTienTe))
            .ToListAsync(ct);

        if (rows.Count > 0)
        {
            var references = rows.Select(row => row.Reference).ToArray();
            var flights = await db.Ves.AsNoTracking().Where(ticket => references.Contains(ticket.DatVe.MaDatVe))
                .Select(ticket => new { Reference = ticket.DatVe.MaDatVe, ticket.ChuyenBayId, ticket.ChuyenBay.SoHieu, ticket.ChuyenBay.HangHangKhong.TenHang,
                    Origin = ticket.ChuyenBay.TuyenBay.SanBayDi.MaSanBay, Destination = ticket.ChuyenBay.TuyenBay.SanBayDen.MaSanBay,
                    ticket.ChuyenBay.GioKhoiHanh, ticket.ChuyenBay.GioHaCanh })
                .Distinct().OrderBy(flight => flight.GioKhoiHanh).ThenBy(flight => flight.ChuyenBayId).ToListAsync(ct);
            var byReference = flights.ToLookup(f => f.Reference,
                f => new InvoiceFlight(f.SoHieu, f.TenHang, f.Origin, f.Destination, f.GioKhoiHanh, f.GioHaCanh));
            rows = rows.Select(row => row with { Flights = byReference[row.Reference].ToArray() }).ToList();
        }

        var rawFlightMeta = await db.Ves.AsNoTracking()
            .Where(ticket => collectionQuery.Any(payment => payment.DatVeId == ticket.DatVeId))
            .Select(ticket => new
            {
                ticket.ChuyenBay.SoHieu,
                Origin = ticket.ChuyenBay.TuyenBay.SanBayDi.MaSanBay,
                Destination = ticket.ChuyenBay.TuyenBay.SanBayDen.MaSanBay
            })
            .Distinct()
            .OrderBy(x => x.SoHieu)
            .ToListAsync(ct);

        var flightOptions = rawFlightMeta
            .GroupBy(x => x.SoHieu, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var first = g.First();
                return (first.SoHieu, $"{first.SoHieu} · {first.Origin} → {first.Destination}");
            })
            .ToArray();

        var routeOptions = rawFlightMeta
            .Select(x => (Value: $"{x.Origin}-{x.Destination}", Label: $"{x.Origin} → {x.Destination}"))
            .Distinct()
            .OrderBy(x => x.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var methodOptions = new (string Value, string Label)[]
        {
            (nameof(PhuongThucThanhToan.TheNganHang), UiLanguage.T("Thẻ ngân hàng", "Bank card")),
            (nameof(PhuongThucThanhToan.ChuyenKhoan), UiLanguage.T("Chuyển khoản · VietQR", "Bank transfer · VietQR")),
            (nameof(PhuongThucThanhToan.TienMat), UiLanguage.T("Tiền mặt tại quầy", "Cash at counter"))
        };

        var requestedRef = string.IsNullOrWhiteSpace(ma) ? null : ma.Trim().ToUpperInvariant();
        var selected = rows.FirstOrDefault(row => string.Equals(row.Reference, requestedRef, StringComparison.OrdinalIgnoreCase));
        var detail = selected is not null
            ? await LoadDetailAsync(selected.Reference, ct)
            : requestedRef is not null
                ? await LoadDetailAsync(requestedRef, ct)
                : null;
        detail ??= rows.FirstOrDefault() is { } firstRow
            ? await LoadDetailAsync(firstRow.Reference, ct)
            : null;

        ViewData["LanguageReturnUrl"] = Url.Action(nameof(Index),
            new
            {
                q = search.Length == 0 ? null : search,
                tuNgay = normalizedFrom.Length == 0 ? null : normalizedFrom,
                denNgay = normalizedTo.Length == 0 ? null : normalizedTo,
                chuyenBay = flightFilter.Length == 0 ? null : flightFilter,
                tuyenBay = routeFilter.Length == 0 ? null : routeFilter,
                phuongThuc = methodFilter.Length == 0 ? null : methodFilter,
                trang = page,
                ma = detail?.Booking.MaDatVe
            });
        return View(new InvoicePage(search, page, pages, count, rows, detail)
        {
            FromDate = normalizedFrom,
            ToDate = normalizedTo,
            FlightFilter = flightFilter,
            RouteFilter = routeFilter,
            MethodFilter = methodFilter,
            FlightOptions = flightOptions,
            RouteOptions = routeOptions,
            MethodOptions = methodOptions
        });
    }

    [HttpGet("/quan-ly/hoa-don/pdf")]
    public async Task<IActionResult> Download(string? ma, CancellationToken ct, bool print = false)
    {
        var reference = ma?.Trim().ToUpperInvariant();
        if (reference is not { Length: > 0 and <= 64 } || await LoadDetailAsync(reference, ct) is not { } detail)
            return NotFound();

        Response.Headers.CacheControl = "no-store";
        var pdf = InvoicePdf.Create(detail);
        if (print)
        {
            Response.Headers.ContentDisposition = $"inline; filename=\"hoa-don-{detail.Booking.MaDatVe}.pdf\"";
            return File(pdf, "application/pdf");
        }
        return File(pdf, "application/pdf", $"bao-cao-hoa-don-{detail.Booking.MaDatVe}.pdf");
    }

    private IQueryable<ThanhToan> EligibleCollections() =>
        db.ThanhToans.AsNoTracking().Where(payment => payment.TrangThai == TrangThaiThanhToan.ThanhCong
            && payment.DonViTienTe == payment.DatVe.DonViTienTe
            && !((payment.NhaCungCap == PaymentReconciliationService.RetiredProvider || payment.NhaCungCap == VietQr.Provider)
                && payment.HoanTiens.Any(refund => !refund.YeuCauDoiHoanId.HasValue)));

    private async Task<InvoiceDetail?> LoadDetailAsync(string reference, CancellationToken ct)
    {
        var collections = await EligibleCollections().Include(payment => payment.HoanTiens)
            .Where(payment => payment.DatVe.MaDatVe == reference)
            .OrderBy(payment => payment.NgayHoanTat ?? payment.NgayTao).ThenBy(payment => payment.Id)
            .ToListAsync(ct);
        if (collections.Count == 0) return null;

        var booking = await db.DatVes.AsNoTracking().AsSplitQuery()
            .Include(item => item.KhachHang)
            .Include(item => item.Ves).ThenInclude(ticket => ticket.HanhKhach)
            .Include(item => item.Ves).ThenInclude(ticket => ticket.ChuyenBay).ThenInclude(flight => flight.HangHangKhong)
            .Include(item => item.Ves).ThenInclude(ticket => ticket.ChuyenBay).ThenInclude(flight => flight.TuyenBay).ThenInclude(route => route.SanBayDi)
            .Include(item => item.Ves).ThenInclude(ticket => ticket.ChuyenBay).ThenInclude(flight => flight.TuyenBay).ThenInclude(route => route.SanBayDen)
            .SingleOrDefaultAsync(item => item.Id == collections[0].DatVeId, ct);
        return booking is null ? null : new InvoiceDetail(booking, collections);
    }
}
