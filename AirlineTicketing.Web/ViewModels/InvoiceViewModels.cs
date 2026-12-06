using AirlineTicketing.Domain;
using AirlineTicketing.Web.Infrastructure;
using static AirlineTicketing.Web.Infrastructure.UiLanguage;

namespace AirlineTicketing.Web.ViewModels;

public sealed record InvoiceFlight(string Number, string Airline, string Origin, string Destination,
    DateTimeOffset Departure, DateTimeOffset Arrival);

public sealed record InvoiceRow(string Reference, string Customer, DateTimeOffset BookedAt, decimal Total, string Currency)
{
    public IReadOnlyList<InvoiceFlight> Flights { get; init; } = [];
}

public sealed record InvoicePage(string Query, int Page, int Pages, int Count, IReadOnlyList<InvoiceRow> Rows,
    InvoiceDetail? Selected)
{
    public string FromDate { get; init; } = string.Empty;
    public string ToDate { get; init; } = string.Empty;
    public string FlightFilter { get; init; } = string.Empty;
    public string RouteFilter { get; init; } = string.Empty;
    public string MethodFilter { get; init; } = string.Empty;
    public IReadOnlyList<(string Value, string Label)> FlightOptions { get; init; } = [];
    public IReadOnlyList<(string Value, string Label)> RouteOptions { get; init; } = [];
    public IReadOnlyList<(string Value, string Label)> MethodOptions { get; init; } = [];
    public IReadOnlyList<(string Value, string Label)> LookupOptions { get; init; } = [];

    public int ActiveFilterCount =>
        (FromDate.Length > 0 ? 1 : 0)
        + (ToDate.Length > 0 ? 1 : 0)
        + (FlightFilter.Length > 0 ? 1 : 0)
        + (RouteFilter.Length > 0 ? 1 : 0)
        + (MethodFilter.Length > 0 ? 1 : 0);

    public bool HasAnyFilter => Query.Length > 0 || ActiveFilterCount > 0;
}

public sealed record InvoiceDetail(DatVe Booking, IReadOnlyList<ThanhToan> Collections)
{
    public decimal Collected => Collections.Sum(payment => payment.SoTien);
    public IEnumerable<HoanTien> Refunds => Collections.SelectMany(payment => payment.HoanTiens)
        .Where(refund => refund.TrangThai == TrangThaiHoanTien.ThanhCong && refund.DonViTienTe == Booking.DonViTienTe)
        .OrderBy(refund => refund.NgayHoanTat ?? refund.NgayTao);
    public decimal Refunded => Refunds.Sum(refund => refund.SoTien);

    public string Amount(decimal amount) =>
        Booking.DonViTienTe == "VND" ? Money.Vnd(amount) : $"{amount:N2} {Booking.DonViTienTe}";
    public static string DateTimeText(DateTimeOffset time) => FlightMapping.ToVietnamTime(time).ToString("dd/MM/yyyy HH:mm");
    public static decimal Fees(Ve ticket) => ticket.ThuePhi + ticket.PhiDichVu + ticket.PhiHanhLy + ticket.PhiChoNgoi;
    public static string TicketState(TrangThaiVe state) => state switch
    {
        TrangThaiVe.DaPhatHanh => T("Đã phát hành", "Issued"),
        TrangThaiVe.DaHuy => T("Đã hủy", "Cancelled"),
        TrangThaiVe.DaHoanTien => T("Đã hoàn tiền", "Refunded"),
        _ => T("Tạm giữ", "On hold")
    };
}
