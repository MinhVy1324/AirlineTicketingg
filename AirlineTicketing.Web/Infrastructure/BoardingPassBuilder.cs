using AirlineTicketing.BUS;
using AirlineTicketing.Domain;
using AirlineTicketing.DTO;
using AirlineTicketing.Web.ViewModels;
using static AirlineTicketing.Web.Infrastructure.UiLanguage;

namespace AirlineTicketing.Web.Infrastructure;

/// <summary>Dựng danh sách thẻ vé (boarding pass) hiển thị trên web cho từng hành khách / chặng.</summary>
public static class BoardingPassBuilder
{
    public static IReadOnlyList<BoardingPassItem> FromBooking(DatVe booking, Func<string, string>? maskName = null)
    {
        var ordered = booking.Ves
            .OrderBy(x => x.ChuyenBay?.GioKhoiHanh ?? DateTimeOffset.MaxValue)
            .ThenBy(x => x.Id)
            .ToArray();
        return ordered.Select(ticket =>
        {
            var flight = ticket.ChuyenBay;
            var companion = ticket.NguoiDiKemId.HasValue
                ? ordered.FirstOrDefault(x => x.HanhKhachId == ticket.NguoiDiKemId)?.HanhKhach?.HoTen
                : null;
            var name = ticket.HanhKhach?.HoTen ?? T("Hành khách", "Passenger");
            return Build(
                booking.MaDatVe,
                maskName is null ? name.ToUpperInvariant() : maskName(name),
                ticket.LoaiHanhKhach,
                flight?.SoHieu ?? "—",
                flight?.TuyenBay?.SanBayDi?.MaSanBay ?? "---",
                flight?.TuyenBay?.SanBayDi?.ThanhPho ?? "—",
                flight?.TuyenBay?.SanBayDen?.MaSanBay ?? "---",
                flight?.TuyenBay?.SanBayDen?.ThanhPho ?? "—",
                flight?.GioKhoiHanh,
                flight?.GioHaCanh,
                ticket.HangVe,
                ticket.SoGhe,
                ticket.HanhLyXachTayKg,
                ticket.HanhLyKyGuiKg,
                ticket.MaVe,
                ticket.TrangThai,
                companion is null ? null : (maskName is null ? companion.ToUpperInvariant() : maskName(companion)));
        }).ToArray();
    }

    public static IReadOnlyList<BoardingPassItem> FromDto(DatVeDTO booking, Func<string, string> maskName)
    {
        return booking.Ves.OrderBy(x => x.GioKhoiHanh).ThenBy(x => x.Id).Select(ticket =>
            Build(
                booking.MaDatVe,
                maskName(ticket.HanhKhach.HoTen),
                Enum.TryParse<LoaiHanhKhach>(ticket.LoaiHanhKhach, out var type) ? type : LoaiHanhKhach.NguoiLon,
                ticket.SoHieuChuyenBay,
                ticket.MaSanBayDi,
                ticket.TenThanhPhoDi,
                ticket.MaSanBayDen,
                ticket.TenThanhPhoDen,
                ticket.GioKhoiHanh,
                ticket.GioHaCanh,
                ticket.HangVe,
                ticket.SoGhe,
                ticket.HanhLyXachTayKg,
                ticket.HanhLyKyGuiKg,
                ticket.MaVe,
                Enum.TryParse<TrangThaiVe>(ticket.TrangThai, out var status) ? status : TrangThaiVe.TamGiu,
                null)).ToArray();
    }

    private static BoardingPassItem Build(string pnr, string passenger, LoaiHanhKhach type, string flightNumber,
        string fromCode, string fromCity, string toCode, string toCity, DateTimeOffset? departUtc, DateTimeOffset? arriveUtc,
        string cabinCode, string seat, int cabinKg, int checkedKg, string ticketNumber, TrangThaiVe status, string? companion)
    {
        var cabin = JourneyBookingBuilder.CabinOf(cabinCode);
        var dep = departUtc is null ? (DateTimeOffset?)null : FlightMapping.ToVietnamTime(departUtc.Value);
        var arr = arriveUtc is null ? (DateTimeOffset?)null : FlightMapping.ToVietnamTime(arriveUtc.Value);
        var duration = dep is not null && arr is not null && arr > dep ? arr.Value - dep.Value : (TimeSpan?)null;
        var infant = type == LoaiHanhKhach.EmBe;
        var (statusText, tone) = status switch
        {
            TrangThaiVe.DaPhatHanh => (T("Đã xuất vé", "Issued"), "success"),
            TrangThaiVe.DaHuy => (T("Đã hủy", "Cancelled"), "danger"),
            TrangThaiVe.DaHoanTien => (T("Đã hoàn tiền", "Refunded"), "info"),
            _ => (T("Chờ thanh toán", "Awaiting payment"), "warning")
        };
        var issued = status is TrangThaiVe.DaPhatHanh or TrangThaiVe.DaHoanTien or TrangThaiVe.DaHuy
                     && !string.IsNullOrWhiteSpace(ticketNumber) && !ticketNumber.StartsWith("HOLD", StringComparison.OrdinalIgnoreCase);

        return new BoardingPassItem(
            Pnr: pnr,
            PassengerName: passenger,
            PassengerType: Label(JourneyRules.TypeName(type)),
            FlightNumber: flightNumber,
            FromCode: fromCode,
            FromCity: fromCity,
            ToCode: toCode,
            ToCity: toCity,
            DateText: dep?.ToString("dd/MM/yyyy") ?? "—",
            DepartTime: dep?.ToString("HH:mm") ?? "--:--",
            ArriveTime: arr?.ToString("HH:mm") ?? "--:--",
            DurationText: duration is null ? T("Bay thẳng", "Non-stop")
                : $"{(int)duration.Value.TotalHours}h{duration.Value.Minutes:00}",
            Cabin: Label(cabin.Name),
            IsBusiness: cabin.Multiplier >= 2m,
            Seat: infant ? T("Bế cùng", "On lap") : string.IsNullOrWhiteSpace(seat) ? "—" : seat,
            Baggage: infant
                ? (companion is null ? T("Đi cùng người lớn", "With an adult") : T($"Đi cùng {companion}", $"With {companion}"))
                : T($"{cabinKg} kg xách tay · {checkedKg} kg ký gửi", $"{cabinKg} kg carry-on · {checkedKg} kg checked"),
            TicketNumber: issued ? ticketNumber : T("Chưa phát hành", "Not issued"),
            StatusText: statusText,
            StatusTone: tone);
    }
}
