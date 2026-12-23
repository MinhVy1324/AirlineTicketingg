using System.Globalization;
using System.Text;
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
    private const int PageSize = 12;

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
        CancellationToken ct,
        string? trangThai = null,
        string? khoangNgay = null,
        string? loaiVe = null)
    {
        var search = (q ?? "").Trim();
        search = search[..Math.Min(search.Length, 100)];
        var fromDateRaw = (tuNgay ?? "").Trim();
        var toDateRaw = (denNgay ?? "").Trim();
        var flightFilter = (chuyenBay ?? "").Trim().ToUpperInvariant();
        var routeFilter = (tuyenBay ?? "").Trim().ToUpperInvariant();
        var methodFilter = (phuongThuc ?? "").Trim();
        var statusFilter = (trangThai ?? "").Trim().ToLowerInvariant() switch
        {
            "paid" or "refunded" or "promo" => (trangThai ?? "").Trim().ToLowerInvariant(),
            _ => ""
        };
        var rangeFilter = (khoangNgay ?? "").Trim().ToLowerInvariant() switch
        {
            "7d" or "15d" or "30d" => (khoangNgay ?? "").Trim().ToLowerInvariant(),
            _ => ""
        };
        var cabinFilter = (loaiVe ?? "").Trim() switch
        {
            var v when string.Equals(v, "ThuongGia", StringComparison.OrdinalIgnoreCase) => "ThuongGia",
            var v when string.Equals(v, "PhoThong", StringComparison.OrdinalIgnoreCase) => "PhoThong",
            _ => ""
        };

        var vn = TimeSpan.FromHours(7);
        var collectionQuery = EligibleCollections();
        var baseBookings = db.DatVes.AsNoTracking().Where(booking => collectionQuery.Any(payment => payment.DatVeId == booking.Id));

        var totalAllCount = await baseBookings.CountAsync(ct);
        var refundedCount = await baseBookings.CountAsync(booking => booking.ThanhToans.Any(p =>
            p.TrangThai == TrangThaiThanhToan.ThanhCong && p.HoanTiens.Any(r => r.TrangThai == TrangThaiHoanTien.ThanhCong)), ct);
        var paidCount = Math.Max(0, totalAllCount - refundedCount);
        var promoCount = await baseBookings.CountAsync(booking => booking.GiamGia > 0, ct);

        var (bookings, normalizedFrom, normalizedTo, normalizedMethod) = ApplyFilters(
            baseBookings, search, fromDateRaw, toDateRaw, flightFilter, routeFilter, methodFilter, statusFilter, rangeFilter, cabinFilter, vn);

        var count = await bookings.CountAsync(ct);
        var filteredTotalAmount = count == 0 ? 0m : await bookings.SumAsync(booking => booking.TongTien, ct);
        var pages = Math.Max(1, (count + PageSize - 1) / PageSize);
        var page = Math.Clamp(trang, 1, pages);
        var rawRows = await bookings.OrderByDescending(booking => booking.NgayDat).ThenByDescending(booking => booking.Id)
            .Skip((page - 1) * PageSize).Take(PageSize)
            .Select(booking => new
            {
                booking.Id,
                booking.MaDatVe,
                Customer = booking.TenLienHe ?? booking.KhachHang.HoTen,
                booking.NgayDat,
                booking.TongTien,
                booking.DonViTienTe,
                booking.GiamGia,
                booking.MaKhuyenMai
            })
            .ToListAsync(ct);

        var rows = new List<InvoiceRow>(rawRows.Count);
        if (rawRows.Count > 0)
        {
            var bookingIds = rawRows.Select(row => row.Id).ToArray();
            var ticketsMeta = await db.Ves.AsNoTracking()
                .Where(ticket => bookingIds.Contains(ticket.DatVeId))
                .Select(ticket => new
                {
                    ticket.DatVeId,
                    ticket.HangVe,
                    ticket.ChuyenBayId,
                    ticket.ChuyenBay.SoHieu,
                    ticket.ChuyenBay.HangHangKhong.TenHang,
                    Origin = ticket.ChuyenBay.TuyenBay.SanBayDi.MaSanBay,
                    Destination = ticket.ChuyenBay.TuyenBay.SanBayDen.MaSanBay,
                    ticket.ChuyenBay.GioKhoiHanh,
                    ticket.ChuyenBay.GioHaCanh
                })
                .ToListAsync(ct);

            var paymentsMeta = await collectionQuery
                .Where(p => bookingIds.Contains(p.DatVeId))
                .Select(p => new
                {
                    p.DatVeId,
                    p.SoTien,
                    p.PhuongThuc,
                    p.NgayHoanTat,
                    p.NgayTao,
                    Refunded = p.HoanTiens
                        .Where(r => r.TrangThai == TrangThaiHoanTien.ThanhCong && r.DonViTienTe == p.DonViTienTe)
                        .Sum(r => (decimal?)r.SoTien) ?? 0m
                })
                .ToListAsync(ct);

            var ticketsByBooking = ticketsMeta.ToLookup(x => x.DatVeId);
            var paymentsByBooking = paymentsMeta.ToLookup(x => x.DatVeId);

            foreach (var r in rawRows)
            {
                var tList = ticketsByBooking[r.Id].ToArray();
                var pList = paymentsByBooking[r.Id].ToArray();
                var flights = tList
                    .GroupBy(x => x.ChuyenBayId)
                    .Select(g => g.First())
                    .OrderBy(f => f.GioKhoiHanh).ThenBy(f => f.ChuyenBayId)
                    .Select(f => new InvoiceFlight(f.SoHieu, f.TenHang, f.Origin, f.Destination, f.GioKhoiHanh, f.GioHaCanh))
                    .ToArray();

                var hasBiz = tList.Any(x => InvoiceDetail.IsBusinessClass(x.HangVe));
                var hasEco = tList.Any(x => !InvoiceDetail.IsBusinessClass(x.HangVe));
                var classSummary = (hasBiz, hasEco) switch
                {
                    (true, true) => UiLanguage.T("Thương gia · Phổ thông", "Business · Economy"),
                    (true, false) => UiLanguage.T("Thương gia", "Business"),
                    _ => UiLanguage.T("Phổ thông", "Economy")
                };

                var collected = pList.Sum(p => p.SoTien);
                var refunded = pList.Sum(p => p.Refunded);
                var mainMethod = pList.OrderByDescending(p => p.NgayHoanTat ?? p.NgayTao).FirstOrDefault()?.PhuongThuc;
                var statusText = refunded > 0m && refunded >= collected
                    ? UiLanguage.T("Đã hoàn tiền", "Refunded")
                    : refunded > 0m
                        ? UiLanguage.T("Hoàn một phần", "Partial refund")
                        : UiLanguage.T("Đã thanh toán", "Paid");
                var statusTone = refunded > 0m && refunded >= collected
                    ? "danger"
                    : refunded > 0m ? "warning" : "success";

                rows.Add(new InvoiceRow(r.MaDatVe, r.Customer, r.NgayDat, r.TongTien, r.DonViTienTe)
                {
                    Flights = flights,
                    TicketClassSummary = classSummary,
                    TicketCount = tList.Length,
                    Discount = r.GiamGia,
                    PromoCode = r.MaKhuyenMai,
                    Collected = collected,
                    Refunded = refunded,
                    PaymentMethodLabel = InvoiceDetail.PaymentMethodLabel(mainMethod),
                    StatusText = statusText,
                    StatusTone = statusTone
                });
            }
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
                phuongThuc = normalizedMethod.Length == 0 ? null : normalizedMethod,
                trangThai = statusFilter.Length == 0 ? null : statusFilter,
                khoangNgay = rangeFilter.Length == 0 ? null : rangeFilter,
                loaiVe = cabinFilter.Length == 0 ? null : cabinFilter,
                trang = page,
                ma = detail?.Booking.MaDatVe
            });
        return View(new InvoicePage(search, page, pages, count, rows, detail)
        {
            FromDate = normalizedFrom,
            ToDate = normalizedTo,
            FlightFilter = flightFilter,
            RouteFilter = routeFilter,
            MethodFilter = normalizedMethod,
            StatusFilter = statusFilter,
            RangeFilter = rangeFilter,
            CabinFilter = cabinFilter,
            FilteredTotalAmount = filteredTotalAmount,
            TotalAllCount = totalAllCount,
            PaidCount = paidCount,
            RefundedCount = refundedCount,
            PromoCount = promoCount,
            FlightOptions = flightOptions,
            RouteOptions = routeOptions,
            MethodOptions = methodOptions
        });
    }

    [HttpGet("/quan-ly/hoa-don/xuat-excel")]
    public async Task<IActionResult> ExportCsv(
        string? q,
        string? tuNgay,
        string? denNgay,
        string? chuyenBay,
        string? tuyenBay,
        string? phuongThuc,
        string? trangThai,
        string? khoangNgay,
        string? loaiVe,
        CancellationToken ct)
    {
        var vn = TimeSpan.FromHours(7);
        var collectionQuery = EligibleCollections();
        var baseBookings = db.DatVes.AsNoTracking().Where(booking => collectionQuery.Any(payment => payment.DatVeId == booking.Id));
        var (bookings, _, _, _) = ApplyFilters(
            baseBookings,
            (q ?? "").Trim(),
            (tuNgay ?? "").Trim(),
            (denNgay ?? "").Trim(),
            (chuyenBay ?? "").Trim().ToUpperInvariant(),
            (tuyenBay ?? "").Trim().ToUpperInvariant(),
            (phuongThuc ?? "").Trim(),
            (trangThai ?? "").Trim().ToLowerInvariant(),
            (khoangNgay ?? "").Trim().ToLowerInvariant(),
            (loaiVe ?? "").Trim(),
            vn);

        var list = await bookings.AsSplitQuery()
            .Include(b => b.KhachHang)
            .Include(b => b.Ves)
            .Include(b => b.ThanhToans).ThenInclude(p => p.HoanTiens)
            .OrderByDescending(b => b.NgayDat).ThenByDescending(b => b.Id)
            .Take(500)
            .ToListAsync(ct);

        var sb = new StringBuilder();
        sb.AppendLine("So hoa don,Ma PNR,Khach hang,Ngay dat (UTC+7),Loai ve,So ve,Gia ve co ban,Thue phi,Phi dich vu,Phi hanh ly,Ma khuyen mai,Giam gia,Tong sau giam,Da thu,Da hoan,Thuc thu rong,Trang thai");
        foreach (var booking in list)
        {
            var cols = booking.ThanhToans
                .Where(p => p.TrangThai == TrangThaiThanhToan.ThanhCong && p.DonViTienTe == booking.DonViTienTe)
                .ToArray();
            var d = new InvoiceDetail(booking, cols);
            var hasBiz = booking.Ves.Any(v => InvoiceDetail.IsBusinessClass(v.HangVe));
            var hasEco = booking.Ves.Any(v => !InvoiceDetail.IsBusinessClass(v.HangVe));
            var classText = (hasBiz, hasEco) switch
            {
                (true, true) => "Thuong gia / Pho thong",
                (true, false) => "Thuong gia",
                _ => "Pho thong"
            };
            sb.AppendLine(string.Join(",",
                Csv($"HD-{booking.MaDatVe}"),
                Csv(booking.MaDatVe),
                Csv(booking.TenLienHe ?? booking.KhachHang.HoTen),
                Csv(InvoiceDetail.DateTimeText(booking.NgayDat)),
                Csv(classText),
                booking.Ves.Count,
                d.BaseFareTotal.ToString("0", CultureInfo.InvariantCulture),
                d.TaxTotal.ToString("0", CultureInfo.InvariantCulture),
                d.ServiceFeeTotal.ToString("0", CultureInfo.InvariantCulture),
                d.BaggageFeeTotal.ToString("0", CultureInfo.InvariantCulture),
                Csv(booking.MaKhuyenMai ?? ""),
                d.DiscountTotal.ToString("0", CultureInfo.InvariantCulture),
                booking.TongTien.ToString("0", CultureInfo.InvariantCulture),
                d.Collected.ToString("0", CultureInfo.InvariantCulture),
                d.Refunded.ToString("0", CultureInfo.InvariantCulture),
                d.NetCollected.ToString("0", CultureInfo.InvariantCulture),
                Csv(d.InvoiceStatusText)));
        }

        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"danh-sach-hoa-don-{DateTimeOffset.UtcNow.ToOffset(vn):yyyyMMddHHmm}.csv");
    }

    private static string Csv(string? value)
    {
        var text = value ?? string.Empty;
        var first = text.TrimStart().FirstOrDefault();
        if (first is '=' or '+' or '-' or '@' || text.StartsWith('\t') || text.StartsWith('\r'))
            text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    private static (IQueryable<DatVe> Query, string FromDate, string ToDate, string Method) ApplyFilters(
        IQueryable<DatVe> bookings,
        string search,
        string fromDateRaw,
        string toDateRaw,
        string flightFilter,
        string routeFilter,
        string methodFilter,
        string statusFilter,
        string rangeFilter,
        string cabinFilter,
        TimeSpan vn)
    {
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

        if (normalizedFrom.Length == 0 && normalizedTo.Length == 0 && rangeFilter.Length > 0)
        {
            var nowVn = DateTimeOffset.UtcNow.ToOffset(vn);
            var days = rangeFilter switch { "7d" => 7, "15d" => 15, "30d" => 30, _ => 0 };
            if (days > 0)
            {
                var startUtc = new DateTimeOffset(nowVn.Date.AddDays(-(days - 1)), vn).ToUniversalTime();
                bookings = bookings.Where(booking => booking.NgayDat >= startUtc);
            }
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

        string normalizedMethod = "";
        if (Enum.TryParse<PhuongThucThanhToan>(methodFilter, ignoreCase: true, out var parsedMethod) && Enum.IsDefined(parsedMethod))
        {
            normalizedMethod = parsedMethod.ToString();
            bookings = bookings.Where(booking => booking.ThanhToans.Any(payment =>
                payment.TrangThai == TrangThaiThanhToan.ThanhCong && payment.PhuongThuc == parsedMethod));
        }

        if (statusFilter == "promo")
        {
            bookings = bookings.Where(booking => booking.GiamGia > 0);
        }
        else if (statusFilter == "refunded")
        {
            bookings = bookings.Where(booking => booking.ThanhToans.Any(p =>
                p.TrangThai == TrangThaiThanhToan.ThanhCong && p.HoanTiens.Any(r => r.TrangThai == TrangThaiHoanTien.ThanhCong)));
        }
        else if (statusFilter == "paid")
        {
            bookings = bookings.Where(booking => !booking.ThanhToans.Any(p =>
                p.TrangThai == TrangThaiThanhToan.ThanhCong && p.HoanTiens.Any(r => r.TrangThai == TrangThaiHoanTien.ThanhCong)));
        }

        if (string.Equals(cabinFilter, "ThuongGia", StringComparison.OrdinalIgnoreCase))
        {
            bookings = bookings.Where(booking => booking.Ves.Any(v =>
                v.HangVe.Contains("Thương gia") || v.HangVe.Contains("ThuongGia") || v.HangVe.Contains("Business") || v.HangVe == "BUS"));
        }
        else if (string.Equals(cabinFilter, "PhoThong", StringComparison.OrdinalIgnoreCase))
        {
            bookings = bookings.Where(booking => booking.Ves.Any(v =>
                !(v.HangVe.Contains("Thương gia") || v.HangVe.Contains("ThuongGia") || v.HangVe.Contains("Business") || v.HangVe == "BUS")));
        }

        return (bookings, normalizedFrom, normalizedTo, normalizedMethod);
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
