using AirlineTicketing.DTO;

namespace AirlineTicketing.Web.ViewModels;

public sealed class BookingAdminViewModel
{
    public string? TuKhoa { get; init; }
    public string TrangThai { get; init; } = string.Empty;
    public string TuNgay { get; init; } = string.Empty;
    public string DenNgay { get; init; } = string.Empty;
    public string ChuyenBay { get; init; } = string.Empty;
    public string HangVe { get; init; } = string.Empty;
    public string PhuongThuc { get; init; } = string.Empty;

    public IReadOnlyList<(string Value, string Label)> StatusOptions { get; init; } = Array.Empty<(string, string)>();
    public IReadOnlyList<(string Value, string Label)> FlightOptions { get; init; } = Array.Empty<(string, string)>();
    public IReadOnlyList<(string Value, string Label)> CabinOptions { get; init; } = Array.Empty<(string, string)>();
    public IReadOnlyList<(string Value, string Label)> MethodOptions { get; init; } = Array.Empty<(string, string)>();

    public IReadOnlyList<DatVeDTO> DatVes { get; init; } = Array.Empty<DatVeDTO>();
    public IReadOnlyList<DatVeDTO> LookupDatVes { get; init; } = Array.Empty<DatVeDTO>();
    public int Page { get; init; } = 1;
    public int TotalPages { get; init; } = 1;
    public int TotalCount { get; init; }
    public int PageSize { get; init; } = 15;
    public string? Message { get; init; }
    public string MessageTone { get; init; } = "info";

    public int ActiveFilterCount =>
        (TrangThai.Length > 0 ? 1 : 0)
        + (TuNgay.Length > 0 ? 1 : 0)
        + (DenNgay.Length > 0 ? 1 : 0)
        + (ChuyenBay.Length > 0 ? 1 : 0)
        + (HangVe.Length > 0 ? 1 : 0)
        + (PhuongThuc.Length > 0 ? 1 : 0);

    public bool HasAnyFilter => !string.IsNullOrWhiteSpace(TuKhoa) || ActiveFilterCount > 0;
}
