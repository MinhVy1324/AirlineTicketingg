using AirlineTicketing.Domain;

namespace AirlineTicketing.Web.ViewModels;

public sealed record CustomerAccountRow(
    int Id,
    string Username,
    string Name,
    string? Email,
    string? Phone,
    TrangThaiTaiKhoan Status,
    string? StaffCode = null,
    DateTimeOffset? CreatedAt = null,
    DateTimeOffset? LastLogin = null,
    int BookingCount = 0);

public sealed record CustomerAccountList(string? Search, IReadOnlyList<CustomerAccountRow> Accounts)
{
    public string StatusFilter { get; init; } = string.Empty;
    public string FromDate { get; init; } = string.Empty;
    public string ToDate { get; init; } = string.Empty;
    public string BookingFilter { get; init; } = string.Empty;
    public string Sort { get; init; } = "newest";

    public int TotalAll { get; init; }
    public int ActiveCount { get; init; }
    public int LockedCount { get; init; }
    public int WithBookingsCount { get; init; }

    public int Page { get; init; } = 1;
    public int TotalPages { get; init; } = 1;
    public int TotalFiltered { get; init; }
    public int PageSize { get; init; } = 15;

    public int ActiveFilterCount =>
        (StatusFilter.Length > 0 ? 1 : 0)
        + (FromDate.Length > 0 ? 1 : 0)
        + (ToDate.Length > 0 ? 1 : 0)
        + (BookingFilter.Length > 0 ? 1 : 0)
        + (!string.Equals(Sort, "newest", StringComparison.OrdinalIgnoreCase) && Sort.Length > 0 ? 1 : 0);

    public bool HasAnyFilter => !string.IsNullOrWhiteSpace(Search) || ActiveFilterCount > 0;
}
