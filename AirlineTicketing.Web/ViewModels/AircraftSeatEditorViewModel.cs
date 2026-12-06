using AirlineTicketing.Domain;

namespace AirlineTicketing.Web.ViewModels;

public sealed class AircraftSeatEditorViewModel
{
    public int TotalSeats { get; init; } = 180;
    public string BusinessSeatsCsv { get; init; } = string.Empty;
    public string SeatCountInputSelector { get; init; } = "input[name='SoGhe']";
    public string FieldName { get; init; } = "GheThuongGia";

    public static AircraftSeatEditorViewModel FromAircraft(MayBay? aircraft, string seatCountInputSelector = "input[name='SoGhe']")
    {
        var total = aircraft?.SoGhe > 0 ? aircraft.SoGhe : 180;
        var csv = AircraftSeatLayout.NormalizeForStorage(aircraft?.GheThuongGia, total);
        return new AircraftSeatEditorViewModel
        {
            TotalSeats = total,
            BusinessSeatsCsv = csv,
            SeatCountInputSelector = seatCountInputSelector
        };
    }
}
