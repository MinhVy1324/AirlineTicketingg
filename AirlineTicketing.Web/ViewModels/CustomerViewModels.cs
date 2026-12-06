using AirlineTicketing.Web.Infrastructure;

namespace AirlineTicketing.Web.ViewModels;

public sealed record AirportInfo(string Code, string City, string Name)
{
    public string Display => $"{City} ({Code})";
}

/// <summary>Static demo flight used by the customer flow (mirrors the Figma sample data).</summary>
public sealed record FlightOffer(
    string Id,
    string AirlineName,
    string FlightNumber,
    string Aircraft,
    string FareName,
    AirportInfo From,
    AirportInfo To,
    DateTimeOffset Departure,
    DateTimeOffset Arrival,
    decimal PricePerPassenger,
    string Stops,
    string CabinBaggage,
    string CheckedBaggage,
    decimal ChangeFee,
    decimal RefundFee)
{
    public TimeSpan Duration => Arrival - Departure;
}

public sealed record FlightSearchCriteria
{
    public string OriginCity { get; init; } = "TP. Hồ Chí Minh";
    public string OriginCode { get; init; } = "SGN";
    public string DestinationCity { get; init; } = "Hà Nội";
    public string DestinationCode { get; init; } = "HAN";
    public string DepartDateText { get; init; } = "20/11/2026";
    public string TripTypeText { get; init; } = "Một chiều";
    public int Passengers { get; init; } = 1;
    public string Cabin { get; init; } = "Phổ thông";
    public string PriceRangeText { get; init; } = "1.500.000 ₫ – 4.000.000 ₫";
    public AirlineTicketing.BUS.PassengerParty? Party { get; init; }
    public AirlineTicketing.BUS.PassengerParty EffectiveParty => Party ?? new(Passengers);
    public string? ReturnDateText { get; init; }
    public string? OutboundDateText { get; init; }
    public string? JourneyOriginCode { get; init; }
    public string? JourneyDestinationCode { get; init; }
    public int? SelectedOutboundId { get; init; }
    public bool SelectingReturn => SelectedOutboundId.HasValue;

    public string RouteText => $"{OriginCity} ({OriginCode}) → {DestinationCity} ({DestinationCode})";
    public string ShortRouteText => $"{OriginCity} → {DestinationCity}";
    public string SummaryText => $"{TripTypeText} · {DepartDateText} · {EffectiveParty.Summary} · {Cabin}";
}

public sealed class SearchFormModel
{
    public string From { get; set; } = "TP. Hồ Chí Minh (SGN)";
    public string To { get; set; } = "Hà Nội (HAN)";
    public string DepartDate { get; set; } = "20/11/2026";
    public string ReturnDate { get; set; } = "";
    public string Passengers { get; set; } = "1 người lớn";
    public string Cabin { get; set; } = "Phổ thông";
    public string Trip { get; set; } = "oneway";
    public int Adults { get; set; } = 1;
    public int Children { get; set; }
    public int Infants { get; set; }
}

public sealed record DestinationCard(string Name, string Code, decimal FromPrice, string ImageFile);

public sealed record AirportPickerModel(string Field, string Label, string Value, IReadOnlyList<AirportInfo> Airports);

public sealed class HomeViewModel
{
    public string CustomerName { get; init; } = "Minh Anh";
    public string CustomerInitials { get; init; } = "MA";
    public SearchFormModel Search { get; init; } = new();
    public IReadOnlyList<AirportInfo> Airports { get; init; } = [];
    public IReadOnlyList<DestinationCard> Destinations { get; init; } = Array.Empty<DestinationCard>();
}

public sealed class FlightResultsViewModel
{
    public FlightSearchCriteria Criteria { get; init; } = new();
    public IReadOnlyList<FlightCardModel> Flights { get; init; } = Array.Empty<FlightCardModel>();
    public IReadOnlyList<DayPriceChip> DayPrices { get; init; } = Array.Empty<DayPriceChip>();
    public bool IsEmpty { get; init; }
    public string EmptyTitle { get; init; } = "Không có chuyến phù hợp bộ lọc";
    public string EmptyText { get; init; } =
        "Chưa tìm thấy chuyến Vietnam Airlines bay buổi sáng trong khoảng giá đã chọn. " +
        "Bạn có thể mở rộng khoảng giá, bỏ bộ lọc hoặc đổi ngày bay.";

    public int ResultCount => Flights.Count;

    /// <summary>Số chuyến còn chỗ sau khi áp dụng bộ lọc.</summary>
    public int TotalCount { get; init; }
    public int AvailableCount { get; init; }
    public FlightFilters Filters { get; init; } = FlightFilters.Parse();
    public IReadOnlyList<FlightFilterOption> AirlineOptions { get; init; } = [];
    public IReadOnlyList<FlightFilterOption> DepartureOptions { get; init; } = [];
    public string SearchUrl(DateOnly? date = null, bool clearFilters = false) => FlightSearchUrl.Build(this, date, clearFilters);
    public FlightOffer? SelectedOutbound { get; init; }

    /// <summary>Kiểu sắp xếp đang áp dụng (xem <see cref="Infrastructure.FlightSort"/>).</summary>
    public string SortKey { get; init; } = Infrastructure.FlightSort.Recommended;
    public IReadOnlyList<FlightSortOption> SortOptions => Infrastructure.FlightSort.Options;
    public string SortLabel => Infrastructure.FlightSort.LabelFor(SortKey);

    /// <summary>Khoảng ngày của tuần đang hiển thị trên biểu đồ giá.</summary>
    public string WeekRangeText => DayPrices.Count == 0
        ? string.Empty
        : $"{DayPrices[0].Date.ToString("dd/MM", System.Globalization.CultureInfo.InvariantCulture)} – " +
          $"{DayPrices[^1].Date.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture)}";

    public DateOnly? PreviousWeek => DayPrices.Count == 0 ? null : DayPrices[0].Date.AddDays(-7);
    public DateOnly? NextWeek => DayPrices.Count == 0 ? null : DayPrices[^1].Date.AddDays(7);
}

public sealed record FlightFilterOption(string Value, string Label, int Count, bool Selected);

public sealed record DayPriceChip(
    DateOnly Date,
    string DateText,
    string WeekdayText,
    decimal Price,
    bool IsActive)
{
    public bool HasPrice => Price > 0m;
}

public sealed class PassengerFormModel
{
    public string LastName { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string Gender { get; set; } = "Nữ";
    public string DateOfBirth { get; set; } = "";
    public string Nationality { get; set; } = "Việt Nam";
    public string IdentityNumber { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";

    public string FullName => $"{LastName} {FirstName}".Trim();
}

public sealed class PriceSummary
{
    public string Title { get; init; } = "Chi tiết thanh toán";
    public string BaseFareLabel { get; init; } = "Giá vé cơ bản";
    public decimal BaseFare { get; init; }
    public decimal Taxes { get; init; }
    public decimal ServiceFee { get; init; }
    public decimal BaggageFee { get; init; }
    public string BaggageLabel { get; init; } = "Hành lý thêm 10 kg";
    public decimal SeatFee { get; init; }
    public decimal ChangeFeePaid { get; init; }
    public decimal Discount { get; init; }
    public string? PromotionCode { get; init; }
    public string SeatLabel { get; init; } = "Chọn chỗ ngồi";
    public string TotalLabel { get; init; } = "Tổng thanh toán";
    public string? Note { get; init; } = "Giá đã bao gồm thuế, phí · Thanh toán bằng VND";

    public decimal Total => BaseFare + Taxes + ServiceFee + BaggageFee + SeatFee + ChangeFeePaid - Discount;
}

public sealed record FlightTimelineModel(
    FlightOffer Flight,
    bool ShowAirportName = false,
    bool Compact = false,
    string? MidFooter = null);

public sealed record FlightCardModel(FlightOffer Flight, bool Expanded = false, bool Highlighted = false)
{
    public string? SelectUrl { get; init; }
    public string SelectLabel { get; init; } = "Chọn chuyến";
    public decimal? PartyTotal { get; init; }
    public string? PartySummary { get; init; }
}

public sealed record SuggestedPromotion(
    string Code,
    string Name,
    decimal EstimatedDiscount,
    bool IsPersonal,
    bool IsOneUsePerAccount,
    decimal? AnnualSpendThreshold,
    string RuleSummary);

public sealed class BookingViewModel
{
    public FlightOffer Flight { get; init; } = null!;
    public FlightSearchCriteria Criteria { get; init; } = new();
    public PriceSummary Price { get; init; } = new();
    public PassengerFormModel Passenger { get; init; } = new();
    public AccountAutofillProfile? AccountAutofill { get; set; }
    public string SeatCode { get; init; } = "18A";
    public string SeatPosition { get; init; } = "Cạnh cửa sổ";
    public IReadOnlyList<SeatRow> SeatRows { get; init; } = Array.Empty<SeatRow>();
    public string SeatTypeName { get; init; } = "Ghế tiêu chuẩn";
    public string? SeatError { get; set; }
    public Dictionary<string, string> ValidationErrors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string BaggageCode { get; init; } = AirlineTicketing.BUS.BaggageCatalog.None;
    public DateTimeOffset? HoldUntil { get; init; }
    public string? ErrorFor(string field) => ValidationErrors.GetValueOrDefault(field);
    public string ExtraBaggage { get; init; } = "Không";
    public string BaggageText { get; init; } = "Không mua thêm";
    public string PaymentMethod { get; init; } = "Thẻ ngân hàng";
    public string PaymentDisplayText { get; init; } = "Thẻ ngân hàng";
    public string SelectedPayment { get; set; } = "card";
    public string? PendingPayment { get; set; }
    public string DemoCard { get; set; } = "visa";
    public string CardNumber { get; set; } = string.Empty;
    public string CardHolder { get; set; } = string.Empty;
    public string CardExpiry { get; set; } = string.Empty;
    public string? PaymentError { get; set; }
    public bool CanEditPromotion { get; init; }
    public IReadOnlyList<SuggestedPromotion> EligiblePromotions { get; set; } = Array.Empty<SuggestedPromotion>();

    /// <summary>Lỗi nghiệp vụ khi đặt vé (ví dụ hành khách đã có vé trên chuyến bay).</summary>
    public string? BookingError { get; set; }
    public string CardBrand { get; init; } = "Visa";
    public string CardLast4 { get; init; } = "4242";
    public string Pnr { get; init; } = "AV8K2M";
    public string TicketNumber { get; init; } = "738 2400012865";
    public string TransactionCode { get; init; } = "TX0111260942";
    public string HoldUntilText { get; init; } = "09:45 ngày 01/11/2026";
    public string HoldRemainingText { get; init; } = "Còn 12 phút";
    public string CreatedAtText { get; init; } = "09:30 ngày 01/11/2026";
    public string IssuedAtText { get; init; } = "01/11/2026 · 09:43";
    public string PaidAtText { get; init; } = "09:42 ngày 01/11/2026";
    public string Email { get; init; } = "minhanh@example.com";
    public string Phone { get; init; } = "+84 912 345 678";
    public string TotalText { get; init; } = "2.200.000 ₫";

    /// <summary>Frame 21: the passenger step rendered with validation errors.</summary>
    public bool ShowValidationErrors { get; init; }
    public JourneyBookingViewModel? Journey { get; set; }
}

public sealed record SeatCell(
    string Label,
    SeatState State,
    string Code = "",
    string Type = "TieuChuan",
    string TypeName = "Ghế tiêu chuẩn",
    decimal Surcharge = 0m,
    string Position = "");

public enum SeatState
{
    Free,
    Selected,
    Taken
}

public sealed record SeatRow(string Number, IReadOnlyList<SeatCell> Seats);
public sealed record SeatGridViewModel(string Id, string Aircraft, IReadOnlyList<SeatRow> Rows);

public sealed class QrPaymentViewModel
{
    public JourneyBookingViewModel? Journey { get; init; }
    public string Pnr { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public string AmountText => Money.Vnd(Amount);
    public string BankName { get; init; } = "Vietcombank";
    public string AccountNumber { get; init; } = "0123456789";
    public string AccountName { get; init; } = "CONG TY AEROVIET";
    public string Memo { get; init; } = string.Empty;
    public string HoldUntilText { get; init; } = string.Empty;
    public string QrUrl { get; init; } = string.Empty;
    public string SeatCode { get; init; } = string.Empty;
    public string FlightNumber { get; init; } = string.Empty;
    public string PassengerName { get; init; } = string.Empty;
    /// <summary>Khách đã báo chuyển khoản; đặt chỗ vẫn chờ nhân viên đối soát.</summary>
    public bool Reported { get; init; }
}

public sealed class LoginViewModel
{
    public string Email { get; set; } = "";
    public string Password { get; set; } = "";
    public bool RememberMe { get; set; } = true;
    public string? ReturnUrl { get; set; }
    public string? ErrorMessage { get; set; }
}
