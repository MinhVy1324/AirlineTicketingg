using AirlineTicketing.Domain;
using AirlineTicketing.Web.Infrastructure;
using static AirlineTicketing.Web.Infrastructure.UiLanguage;

namespace AirlineTicketing.Web.ViewModels;

public sealed record InvoiceFlight(string Number, string Airline, string Origin, string Destination,
    DateTimeOffset Departure, DateTimeOffset Arrival);

public sealed record InvoiceRow(string Reference, string Customer, DateTimeOffset BookedAt, decimal Total, string Currency)
{
    public IReadOnlyList<InvoiceFlight> Flights { get; init; } = [];
    public string TicketClassSummary { get; init; } = string.Empty;
    public int TicketCount { get; init; }
    public decimal Discount { get; init; }
    public string? PromoCode { get; init; }
    public decimal Collected { get; init; }
    public decimal Refunded { get; init; }
    public string PaymentMethodLabel { get; init; } = string.Empty;
    public string StatusText { get; init; } = string.Empty;
    public string StatusTone { get; init; } = "success";
}

public sealed record InvoicePage(string Query, int Page, int Pages, int Count, IReadOnlyList<InvoiceRow> Rows,
    InvoiceDetail? Selected)
{
    public string FromDate { get; init; } = string.Empty;
    public string ToDate { get; init; } = string.Empty;
    public string FlightFilter { get; init; } = string.Empty;
    public string RouteFilter { get; init; } = string.Empty;
    public string MethodFilter { get; init; } = string.Empty;
    public string StatusFilter { get; init; } = string.Empty;
    public string RangeFilter { get; init; } = string.Empty;
    public string CabinFilter { get; init; } = string.Empty;
    public decimal FilteredTotalAmount { get; init; }
    public int TotalAllCount { get; init; }
    public int PaidCount { get; init; }
    public int RefundedCount { get; init; }
    public int PromoCount { get; init; }
    public IReadOnlyList<(string Value, string Label)> FlightOptions { get; init; } = [];
    public IReadOnlyList<(string Value, string Label)> RouteOptions { get; init; } = [];
    public IReadOnlyList<(string Value, string Label)> MethodOptions { get; init; } = [];
    public IReadOnlyList<(string Value, string Label)> LookupOptions { get; init; } = [];

    public int ActiveFilterCount =>
        (FromDate.Length > 0 ? 1 : 0)
        + (ToDate.Length > 0 ? 1 : 0)
        + (FlightFilter.Length > 0 ? 1 : 0)
        + (RouteFilter.Length > 0 ? 1 : 0)
        + (MethodFilter.Length > 0 ? 1 : 0)
        + (StatusFilter.Length > 0 ? 1 : 0)
        + (RangeFilter.Length > 0 ? 1 : 0)
        + (CabinFilter.Length > 0 ? 1 : 0);

    public bool HasAnyFilter => Query.Length > 0 || ActiveFilterCount > 0;
}

public sealed record InvoiceDetail(DatVe Booking, IReadOnlyList<ThanhToan> Collections)
{
    public decimal Collected => Collections.Sum(payment => payment.SoTien);
    public IEnumerable<HoanTien> Refunds => Collections.SelectMany(payment => payment.HoanTiens)
        .Where(refund => refund.TrangThai == TrangThaiHoanTien.ThanhCong && refund.DonViTienTe == Booking.DonViTienTe)
        .OrderBy(refund => refund.NgayHoanTat ?? refund.NgayTao);
    public decimal Refunded => Refunds.Sum(refund => refund.SoTien);
    public decimal NetCollected => Collected - Refunded;

    public decimal TaxTotal
    {
        get
        {
            var ticketSum = Booking.Ves.Sum(v => v.ThuePhi);
            return ticketSum > 0m ? ticketSum : Booking.ThuePhi;
        }
    }

    public decimal ServiceFeeTotal
    {
        get
        {
            var ticketSum = Booking.Ves.Sum(v => v.PhiDichVu);
            return ticketSum > 0m ? ticketSum : Booking.PhiDichVu;
        }
    }

    public decimal BaggageFeeTotal
    {
        get
        {
            var ticketSum = Booking.Ves.Sum(v => v.PhiHanhLy);
            return ticketSum > 0m ? ticketSum : Booking.PhiHanhLy;
        }
    }

    public decimal SeatFeeTotal => Booking.Ves.Sum(v => v.PhiChoNgoi);
    public decimal ChangeFeeTotal => Booking.PhiDoiDaThu;
    public decimal DiscountTotal => Booking.GiamGia;

    public decimal BaseFareTotal
    {
        get
        {
            var rawFare = Booking.Ves.Sum(v => v.GiaVe);
            var fees = TaxTotal + ServiceFeeTotal + BaggageFeeTotal + SeatFeeTotal + ChangeFeeTotal;
            var expected = rawFare + fees - DiscountTotal;
            if (Math.Abs(expected - Booking.TongTien) <= 1000m && rawFare >= 0m)
                return rawFare;
            return Math.Max(0m, Booking.TongTien + DiscountTotal - fees);
        }
    }

    public decimal SubtotalBeforeDiscount =>
        BaseFareTotal + TaxTotal + ServiceFeeTotal + BaggageFeeTotal + SeatFeeTotal + ChangeFeeTotal;

    public string InvoiceStatusText =>
        Refunded > 0m && Refunded >= Collected ? T("Đã hoàn tiền", "Refunded")
        : Refunded > 0m ? T("Hoàn một phần", "Partially refunded")
        : T("Đã thanh toán", "Paid");

    public string InvoiceStatusTone =>
        Refunded > 0m && Refunded >= Collected ? "danger"
        : Refunded > 0m ? "warning"
        : "success";

    public string PrimaryPaymentMethodLabel
    {
        get
        {
            var method = Collections.OrderByDescending(p => p.NgayHoanTat ?? p.NgayTao).FirstOrDefault()?.PhuongThuc;
            return PaymentMethodLabel(method);
        }
    }

    public string Amount(decimal amount) =>
        Booking.DonViTienTe == "VND" ? Money.Vnd(amount) : $"{amount:N2} {Booking.DonViTienTe}";
    public static string DateTimeText(DateTimeOffset time) => FlightMapping.ToVietnamTime(time).ToString("dd/MM/yyyy HH:mm");
    public static decimal Fees(Ve ticket) => ticket.ThuePhi + ticket.PhiDichVu + ticket.PhiHanhLy + ticket.PhiChoNgoi;

    public static string PaymentMethodLabel(PhuongThucThanhToan? method) => method switch
    {
        PhuongThucThanhToan.TienMat => T("Tiền mặt tại quầy", "Cash at counter"),
        PhuongThucThanhToan.ChuyenKhoan => T("Chuyển khoản · VietQR", "Bank transfer · VietQR"),
        PhuongThucThanhToan.TheNganHang => T("Thẻ ngân hàng", "Bank card"),
        PhuongThucThanhToan.ViDienTu => T("Ví điện tử", "E-wallet"),
        _ => "—"
    };

    public static bool IsBusinessClass(string? hangVe)
    {
        if (string.IsNullOrWhiteSpace(hangVe)) return false;
        var norm = hangVe.Trim();
        return norm.Contains("Thương gia", StringComparison.OrdinalIgnoreCase)
            || norm.Contains("ThuongGia", StringComparison.OrdinalIgnoreCase)
            || norm.Contains("Business", StringComparison.OrdinalIgnoreCase)
            || string.Equals(norm, "BUS", StringComparison.OrdinalIgnoreCase);
    }

    public static string TicketClassName(string? hangVe)
    {
        if (IsBusinessClass(hangVe)) return T("Vé Thương gia (Business)", "Business Class");
        if (!string.IsNullOrWhiteSpace(hangVe) &&
            (hangVe.Contains("Tiêu chuẩn", StringComparison.OrdinalIgnoreCase) || string.Equals(hangVe.Trim(), "STD", StringComparison.OrdinalIgnoreCase)))
            return T("Vé Phổ thông Tiêu chuẩn", "Standard Economy");
        return T("Vé Phổ thông (Economy)", "Economy Class");
    }

    public static string TicketClassShort(string? hangVe) =>
        IsBusinessClass(hangVe) ? T("Thương gia", "Business") : T("Phổ thông", "Economy");

    public static string PassengerTypeName(LoaiHanhKhach type) => type switch
    {
        LoaiHanhKhach.TreEm => T("Trẻ em", "Child"),
        LoaiHanhKhach.EmBe => T("Em bé", "Infant"),
        _ => T("Người lớn", "Adult")
    };

    public static string TicketState(TrangThaiVe state) => state switch
    {
        TrangThaiVe.DaPhatHanh => T("Đã phát hành", "Issued"),
        TrangThaiVe.DaHuy => T("Đã hủy", "Cancelled"),
        TrangThaiVe.DaHoanTien => T("Đã hoàn tiền", "Refunded"),
        _ => T("Tạm giữ", "On hold")
    };
}
