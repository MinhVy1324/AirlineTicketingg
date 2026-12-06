using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AirlineTicketing.BUS;
using AirlineTicketing.DAL;
using AirlineTicketing.Domain;
using AirlineTicketing.DTO;
using AirlineTicketing.Web.Infrastructure;
using AirlineTicketing.Web.Infrastructure.Payments;
using AirlineTicketing.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Primitives;
using static AirlineTicketing.Web.Infrastructure.UiLanguage;

namespace AirlineTicketing.Web.Controllers;

[Authorize(Policy = "StaffOnly")]
public class ManagerController(
    AppDbContext dbContext,
    DatVeBUS datVeBUS,
    TicketAfterSalesService afterSales,
    FlightDisruptionService disruptions,
    ThongKeBUS thongKe) : Controller
{
    private const string AllText = "Tất cả";
    private const string AllAirlines = "Tất cả hãng";
    private const string AllRoutes = "Tất cả tuyến";

    private static readonly TimeSpan Vn = TimeSpan.FromHours(7);
    private static readonly CultureInfo ViCulture = CultureInfo.GetCultureInfo("vi-VN");

    private static readonly string[] StatusChoices = ["Mở bán", "Đang bay", "Hoàn tất", "Đã hủy"];

    [HttpGet("/quan-ly")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var nowVn = now.ToOffset(Vn);
        var dayStart = new DateTimeOffset(nowVn.Year, nowVn.Month, nowVn.Day, 0, 0, 0, Vn);
        var dayEnd = dayStart.AddDays(1);
        var dayStartUtc = dayStart.ToUniversalTime();
        var dayEndUtc = dayEnd.ToUniversalTime();

        var todayFlights = await dbContext.ChuyenBays.AsNoTracking()
            .Include(x => x.MayBay)
            .Include(x => x.TuyenBay).ThenInclude(x => x.SanBayDi)
            .Include(x => x.TuyenBay).ThenInclude(x => x.SanBayDen)
            .Where(x => x.GioKhoiHanh >= dayStartUtc && x.GioKhoiHanh < dayEndUtc)
            .OrderBy(x => x.GioKhoiHanh)
            .ToListAsync(cancellationToken);

        var usage = await LoadSeatUsageAsync(todayFlights.Select(x => x.Id), cancellationToken);

        var activeFlights = todayFlights.Where(x => x.TrangThai != TrangThaiChuyenBay.BiHuy).ToList();
        var canceledFlights = todayFlights.Count(x => x.TrangThai == TrangThaiChuyenBay.BiHuy);
        var completedFlights = activeFlights.Count(x =>
            x.TrangThai == TrangThaiChuyenBay.HoanTat || x.GioHaCanh <= now);

        var capacity = activeFlights.Sum(x => x.MayBay?.SoGhe ?? 0);
        var soldSeats = 0;
        var heldSeats = 0;
        foreach (var flight in activeFlights)
        {
            var (daBan, dangGiu) = usage.GetValueOrDefault(flight.Id);
            soldSeats += daBan;
            heldSeats += dangGiu;
        }

        var occupiedSeats = soldSeats + heldSeats;
        var loadFactor = capacity <= 0 ? 0m : occupiedSeats * 100m / capacity;

        var holds = await dbContext.DatVes.AsNoTracking()
            .Include(x => x.KhachHang)
            .Where(x => x.TrangThai == TrangThaiDatVe.ChoThanhToan)
            .OrderBy(x => x.HetHanGiuCho)
            .ToListAsync(cancellationToken);
        var expiringSoon = holds.Count(x => x.HetHanGiuCho > now && x.HetHanGiuCho <= now.AddMinutes(10));
        var expiredHolds = holds.Count(x => x.HetHanGiuCho <= now);

        var pendingRequestCounts = await dbContext.YeuCauDoiHoans.AsNoTracking()
            .Where(x => x.TrangThai == TrangThaiYeuCau.ChoDuyet)
            .GroupBy(x => x.LoaiYeuCau)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        var pendingChanges = pendingRequestCounts.FirstOrDefault(x => x.Key == LoaiYeuCau.DoiVe)?.Count ?? 0;
        var pendingRefunds = pendingRequestCounts.FirstOrDefault(x => x.Key == LoaiYeuCau.HoanVe)?.Count ?? 0;
        var pendingRequests = pendingChanges + pendingRefunds;

        var pendingTransfers = await dbContext.ThanhToans.AsNoTracking()
            .CountAsync(x => x.TrangThai == TrangThaiThanhToan.ChoXuLy, cancellationToken);

        var attentionFlights = activeFlights
            .Select(flight =>
            {
                var (daBan, dangGiu) = usage.GetValueOrDefault(flight.Id);
                var flightCapacity = flight.MayBay?.SoGhe ?? 0;
                return (Flight: flight, DaBan: daBan, DangGiu: dangGiu, Remaining: flightCapacity - daBan - dangGiu);
            })
            .Where(x => x.Remaining <= 10 || (x.Flight.GioKhoiHanh <= now && x.Flight.GioHaCanh > now))
            .Take(5)
            .ToList();

        var attentionNotes = new List<string>();
        if (canceledFlights > 0)
        {
            attentionNotes.Add(T($"{canceledFlights} chuyến đã hủy, cần thông báo hành khách.", $"{canceledFlights} flights were cancelled. Notify the affected passengers."));
        }

        foreach (var item in attentionFlights.Where(x => x.Remaining <= 10 && x.Flight.GioKhoiHanh > now).Take(2))
        {
            attentionNotes.Add(T($"{item.Flight.SoHieu}: còn {Math.Max(0, item.Remaining)} ghế.", $"{item.Flight.SoHieu}: {Math.Max(0, item.Remaining)} seats remaining."));
        }

        foreach (var item in attentionFlights.Where(x =>
                     x.Flight.GioKhoiHanh < now
                     && x.Flight.TrangThai == TrangThaiChuyenBay.DuKien).Take(2))
        {
            attentionNotes.Add(T($"{item.Flight.SoHieu}: đã qua giờ khởi hành nhưng chưa cập nhật trạng thái.", $"{item.Flight.SoHieu}: departure time has passed and status needs an update."));
        }

        var rows = attentionFlights
            .Select(item => ToOverviewFlightRow(item.Flight, item.DaBan, item.DangGiu, now))
            .Concat(todayFlights
                .Where(x => x.TrangThai == TrangThaiChuyenBay.BiHuy)
                .Take(2)
                .Select(x => ToOverviewFlightRow(x, 0, 0, now)))
            .Take(5)
            .ToArray();

        var changePercent = pendingRequests == 0
            ? 0
            : (int)Math.Round(pendingChanges * 100m / pendingRequests, MidpointRounding.AwayFromZero);
        var refundPercent = pendingRequests == 0
            ? 0
            : 100 - changePercent;

        var shift = nowVn.Hour switch
        {
            >= 6 and < 14 => T("Ca sáng · 06:00–14:00", "Morning shift · 06:00–14:00"),
            >= 14 and < 22 => T("Ca chiều · 14:00–22:00", "Afternoon shift · 14:00–22:00"),
            _ => T("Ca đêm · 22:00–06:00", "Night shift · 22:00–06:00")
        };

        var model = new ManagerOverviewViewModel
        {
            Subtitle = T($"{Money.LongDate(nowVn)} · Theo dõi chuyến bay, đặt chỗ và yêu cầu trong ngày.",
                $"{nowVn.DayOfWeek}, {Money.Date(nowVn)} · Monitor today's flights, bookings and requests."),
            ShiftText = shift,
            UpdatedText = T($"Cập nhật lúc {nowVn:HH:mm} · Giờ Việt Nam (UTC+7)", $"Updated at {nowVn:HH:mm} · Vietnam time (UTC+7)"),
            Kpis = new[]
            {
                new ManagerKpi(
                    T("Chuyến bay hôm nay", "Today's flights"),
                    activeFlights.Count.ToString("N0", ViCulture),
                    T($"{completedFlights} hoàn tất · {activeFlights.Count - completedFlights} chưa khởi hành", $"{completedFlights} completed · {activeFlights.Count - completedFlights} not departed") +
                    (canceledFlights > 0 ? T($" · {canceledFlights} đã hủy", $" · {canceledFlights} cancelled") : string.Empty),
                    "info",
                    "plane"),
                new ManagerKpi(
                    T("Đặt chỗ chờ thanh toán", "Bookings awaiting payment"),
                    holds.Count.ToString("N0", ViCulture),
                    expiringSoon > 0
                        ? T($"{expiringSoon} đơn hết hạn trong 10 phút", $"{expiringSoon} bookings expire within 10 minutes")
                        : expiredHolds > 0
                            ? T($"{expiredHolds} đơn đã quá hạn giữ chỗ", $"{expiredHolds} booking holds have expired")
                            : T("Chưa có đơn sắp hết hạn", "No holds expiring soon"),
                    expiringSoon > 0 || expiredHolds > 0 ? "warning" : "success",
                    "clock"),
                new ManagerKpi(
                    T("Tỷ lệ lấp đầy hôm nay", "Today's load factor"),
                    PercentText(loadFactor),
                    T($"{occupiedSeats.ToString("N0", ViCulture)} / {capacity.ToString("N0", ViCulture)} ghế đã bán hoặc đang giữ",
                        $"{occupiedSeats.ToString("N0", ViCulture)} / {capacity.ToString("N0", ViCulture)} seats sold or held"),
                    "success",
                    "users"),
                new ManagerKpi(
                    T("Yêu cầu cần xử lý", "Requests to process"),
                    pendingRequests.ToString("N0", ViCulture),
                    T($"{pendingChanges} đổi vé · {pendingRefunds} hoàn vé", $"{pendingChanges} changes · {pendingRefunds} refunds"),
                    pendingRequests > 0 ? "warning" : "success",
                    "inbox")
            },
            AttentionTitle = attentionNotes.Count > 0
                ? T($"{attentionNotes.Count} điểm cần chú ý trong ca trực", $"{attentionNotes.Count} items need attention this shift")
                : T("Không có điểm cần chú ý trong ca trực", "No items need attention this shift"),
            AttentionText = attentionNotes.Count > 0
                ? string.Join(" ", attentionNotes)
                : T("Các chuyến trong ngày đang đúng lịch. Tiếp tục theo dõi đặt chỗ chờ thanh toán và yêu cầu đổi / hoàn.", "Today's flights are on schedule. Monitor pending payments and change or refund requests."),
            FlightsSubtitle = T($"Lịch khai thác ngày {dayStart:dd/MM/yyyy}", $"Operations schedule for {dayStart:dd/MM/yyyy}"),
            Flights = rows,
            Workload = new[]
            {
                new ManagerWorkloadRow(
                    T("Đổi vé chờ duyệt", "Changes awaiting approval"),
                    T($"{pendingChanges} yêu cầu", $"{pendingChanges} requests"),
                    changePercent,
                    pendingChanges > 0 ? "warning" : "neutral"),
                new ManagerWorkloadRow(
                    T("Hoàn vé chờ duyệt", "Refunds awaiting approval"),
                    T($"{pendingRefunds} yêu cầu", $"{pendingRefunds} requests"),
                    refundPercent,
                    pendingRefunds > 0 ? "success" : "neutral")
            },
            WorkloadDetailLabel = T("Chờ đối soát thanh toán", "Payments awaiting reconciliation"),
            WorkloadDetailValue = T($"{pendingTransfers} giao dịch", $"{pendingTransfers} transactions"),
            Holds = holds.Take(5).Select(hold => new ManagerHoldRow(
                hold.MaDatVe,
                hold.KhachHang.HoTen,
                Money.Vnd(hold.TongTien),
                HoldExpiryText(hold.HetHanGiuCho, nowVn))).ToArray(),
            Checklist = new[]
            {
                new ManagerChecklistItem(
                    pendingTransfers == 0
                        ? T("Đối soát thanh toán ca trước", "Reconcile payments from the previous shift")
                        : T($"Đối soát thanh toán ca trước (còn {pendingTransfers} giao dịch)", $"Reconcile payments from the previous shift ({pendingTransfers} remaining)"),
                    pendingTransfers == 0),
                new ManagerChecklistItem(T("Kiểm tra lịch khai thác hôm nay", "Review today's flight schedule"), todayFlights.Count > 0),
                new ManagerChecklistItem(
                    pendingRequests == 0
                        ? T("Xử lý yêu cầu đổi / hoàn", "Process change and refund requests")
                        : T($"Xử lý {pendingRequests} yêu cầu đổi / hoàn", $"Process {pendingRequests} change or refund requests"),
                    pendingRequests == 0),
                new ManagerChecklistItem(
                    expiredHolds == 0
                        ? T("Không còn đặt chỗ quá hạn giữ chỗ", "All expired booking holds are resolved")
                        : T($"Xử lý {expiredHolds} đặt chỗ đã quá hạn giữ chỗ", $"Clear {expiredHolds} expired booking holds"),
                    expiredHolds == 0)
            }
        };

        return View(model);
    }

    private async Task<IReadOnlyDictionary<int, (int DaBan, int DangGiu)>> LoadSeatUsageAsync(
        IEnumerable<int> flightIds,
        CancellationToken cancellationToken)
    {
        var ids = flightIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<int, (int DaBan, int DangGiu)>();
        }

        var rows = await dbContext.Ves.AsNoTracking()
            .Where(x => ids.Contains(x.ChuyenBayId)
                && x.SoGhe != "" && (x.TrangThai == TrangThaiVe.DaPhatHanh || x.TrangThai == TrangThaiVe.TamGiu))
            .GroupBy(x => new { x.ChuyenBayId, x.TrangThai })
            .Select(group => new
            {
                group.Key.ChuyenBayId,
                group.Key.TrangThai,
                Count = group.Count()
            })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(x => x.ChuyenBayId)
            .ToDictionary(
                group => group.Key,
                group => (
                    DaBan: group.Where(x => x.TrangThai == TrangThaiVe.DaPhatHanh).Sum(x => x.Count),
                    DangGiu: group.Where(x => x.TrangThai == TrangThaiVe.TamGiu).Sum(x => x.Count)));
    }

    private static ManagerFlightRow ToOverviewFlightRow(
        ChuyenBay flight,
        int soldSeats,
        int heldSeats,
        DateTimeOffset now)
    {
        var capacity = flight.MayBay?.SoGhe ?? 0;
        var remaining = capacity - soldSeats - heldSeats;
        var (condition, tone) = flight.TrangThai switch
        {
            TrangThaiChuyenBay.BiHuy => (T("Đã hủy", "Cancelled"), "danger"),
            TrangThaiChuyenBay.HoanTat => (T("Hoàn tất", "Completed"), "neutral"),
            TrangThaiChuyenBay.DangBay => (T("Đang bay", "In flight"), "info"),
            _ when flight.GioKhoiHanh <= now && flight.GioHaCanh > now => (T("Đang bay", "In flight"), "info"),
            _ when remaining <= 0 => (T("Hết chỗ", "Sold out"), "danger"),
            _ when remaining <= 10 => (T($"Gần hết chỗ · còn {remaining}", $"Almost full · {remaining} seats left"), "warning"),
            _ => (T("Đúng lịch", "On schedule"), "success")
        };

        return new ManagerFlightRow(
            $"{flight.SoHieu} · {flight.TuyenBay.SanBayDi.MaSanBay} → {flight.TuyenBay.SanBayDen.MaSanBay}",
            $"{Money.Time(flight.GioKhoiHanh.ToOffset(Vn))}–{Money.Time(flight.GioHaCanh.ToOffset(Vn))}",
            $"{soldSeats} / {capacity}",
            condition,
            tone);
    }

    private static string HoldExpiryText(DateTimeOffset expires, DateTimeOffset nowVn)
    {
        if (expires == DateTimeOffset.MinValue)
        {
            return "—";
        }

        var value = expires.ToOffset(Vn);
        if (value <= nowVn)
        {
            return T($"Quá hạn {value:HH:mm}", $"Expired at {value:HH:mm}");
        }

        return value.Date == nowVn.Date
            ? T($"{value:HH:mm} hôm nay", $"{value:HH:mm} today")
            : value.Date == nowVn.Date.AddDays(1)
                ? T($"{value:HH:mm} ngày mai", $"{value:HH:mm} tomorrow")
                : $"{value:dd/MM HH:mm}";
    }

    private static string PercentText(decimal percent) =>
        percent.ToString("0.0", ViCulture) + "%";

    [HttpGet("/quan-ly/tau-bay")]
    public async Task<IActionResult> Aircraft(int? id, string? q, [FromQuery(Name = "tao-moi")] string? taoMoi, CancellationToken ct)
    {
        var all = await dbContext.MayBays.AsNoTracking().OrderBy(a => a.MaMayBay).ToListAsync(ct);
        var needle = (q ?? string.Empty).Trim();
        var filtered = string.IsNullOrWhiteSpace(needle)
            ? all
            : all.Where(a =>
                a.MaMayBay.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || a.TenMayBay.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || a.HangSanXuat.Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();

        var isNew = string.Equals(taoMoi, "1", StringComparison.OrdinalIgnoreCase) || id == 0;
        var selected = isNew
            ? null
            : id.HasValue
                ? all.FirstOrDefault(a => a.Id == id.Value)
                : filtered.FirstOrDefault() ?? all.FirstOrDefault();

        var rows = filtered.Select(a =>
        {
            var biz = AircraftSeatLayout.CountBusinessSeats(a.GheThuongGia, a.SoGhe);
            return new ManagerAircraftRow(
                a.Id,
                a.MaMayBay,
                a.TenMayBay,
                a.HangSanXuat,
                a.SoGhe,
                biz,
                Math.Max(0, a.SoGhe - biz),
                AircraftSeatLayout.SummarizeBusinessSeats(a.GheThuongGia, a.SoGhe),
                a.NamKhaiThac,
                a.DangHoatDong,
                selected?.Id == a.Id);
        }).ToArray();

        return View(new ManagerAircraftViewModel
        {
            Query = needle,
            Rows = rows,
            SelectedId = selected?.Id ?? 0,
            Code = selected?.MaMayBay ?? string.Empty,
            Name = selected?.TenMayBay ?? string.Empty,
            Manufacturer = selected?.HangSanXuat ?? string.Empty,
            TotalSeats = selected?.SoGhe ?? 180,
            EntryYear = selected?.NamKhaiThac,
            IsActive = selected?.DangHoatDong ?? true,
            SeatEditor = AircraftSeatEditorViewModel.FromAircraft(selected, "input[name='SoGhe']"),
            Message = TempData["AircraftMessage"] as string,
            MessageTone = TempData["AircraftTone"] as string ?? "info"
        });
    }

    [HttpPost("/quan-ly/tau-bay")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Aircraft(IFormCollection form, CancellationToken ct)
    {
        var id = ParseInt(form["id"]);
        var ma = (form["MaMayBay"].ToString() ?? string.Empty).Trim().ToUpperInvariant();
        var ten = (form["TenMayBay"].ToString() ?? string.Empty).Trim();
        var hang = (form["HangSanXuat"].ToString() ?? string.Empty).Trim();
        var soGhe = ParseInt(form["SoGhe"]);
        var namRaw = new string((form["NamKhaiThac"].ToString() ?? string.Empty).Where(char.IsDigit).ToArray());
        var namKhaiThac = int.TryParse(namRaw, out var parsedYear) && parsedYear >= 1950 ? parsedYear : (int?)null;
        var dangHoatDong = !string.Equals(form["TrangThai"].ToString(), "BaoTri", StringComparison.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(ma) || string.IsNullOrWhiteSpace(ten) || soGhe <= 0 || soGhe > 600)
        {
            TempData["AircraftMessage"] = T("Mã tàu bay, tên tàu bay và số ghế (1–600) là bắt buộc.", "Aircraft code, name and seat count (1–600) are required.");
            TempData["AircraftTone"] = "danger";
            return RedirectToAction(nameof(Aircraft), new { id = id > 0 ? id : (int?)null, taoMoi = id <= 0 ? "1" : null });
        }

        if (await dbContext.MayBays.AnyAsync(a => a.MaMayBay == ma && a.Id != id, ct))
        {
            TempData["AircraftMessage"] = T($"Mã tàu bay {ma} đã tồn tại.", $"Aircraft code {ma} already exists.");
            TempData["AircraftTone"] = "danger";
            return RedirectToAction(nameof(Aircraft), new { id = id > 0 ? id : (int?)null });
        }

        MayBay entity;
        if (id > 0)
        {
            var found = await dbContext.MayBays.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (found is null)
            {
                TempData["AircraftMessage"] = T("Không tìm thấy tàu bay cần cập nhật.", "Aircraft not found.");
                TempData["AircraftTone"] = "danger";
                return RedirectToAction(nameof(Aircraft));
            }

            if (soGhe < found.SoGhe)
            {
                var maxUsage = await dbContext.Ves.AsNoTracking()
                    .Where(v => v.ChuyenBay.MayBayId == found.Id && v.SoGhe != ""
                        && (v.TrangThai == TrangThaiVe.TamGiu || v.TrangThai == TrangThaiVe.DaPhatHanh))
                    .GroupBy(v => v.ChuyenBayId)
                    .Select(g => g.Count())
                    .OrderByDescending(c => c)
                    .FirstOrDefaultAsync(ct);
                if (soGhe < maxUsage)
                {
                    TempData["AircraftMessage"] = T($"Không thể giảm sức chứa xuống {soGhe} ghế vì đã có chuyến bán/giữ {maxUsage} ghế.",
                        $"Cannot reduce capacity to {soGhe} seats because a flight already has {maxUsage} sold/held seats.");
                    TempData["AircraftTone"] = "danger";
                    return RedirectToAction(nameof(Aircraft), new { id = found.Id });
                }
            }

            entity = found;
        }
        else
        {
            entity = new MayBay();
            dbContext.MayBays.Add(entity);
        }

        entity.MaMayBay = ma;
        entity.TenMayBay = ten;
        entity.HangSanXuat = string.IsNullOrWhiteSpace(hang) ? "Airbus" : hang;
        entity.SoGhe = soGhe;
        entity.NamKhaiThac = namKhaiThac;
        entity.DangHoatDong = dangHoatDong;
        entity.GheThuongGia = form.ContainsKey("GheThuongGia")
            ? AircraftSeatLayout.NormalizeForStorage(form["GheThuongGia"].ToString(), soGhe)
            : AircraftSeatLayout.NormalizeForStorage(entity.GheThuongGia, soGhe);

        await dbContext.SaveChangesAsync(ct);

        var bizCount = AircraftSeatLayout.CountBusinessSeats(entity.GheThuongGia, entity.SoGhe);
        TempData["AircraftMessage"] = T(
            $"Đã lưu tàu bay {entity.MaMayBay} ({entity.SoGhe} ghế · {bizCount} ghế Thương gia giá 200%).",
            $"Saved aircraft {entity.MaMayBay} ({entity.SoGhe} seats · {bizCount} Business seats at 200%).");
        TempData["AircraftTone"] = "success";
        return RedirectToAction(nameof(Aircraft), new { id = entity.Id });
    }

    [HttpGet("/quan-ly/lich-bay")]
    public async Task<IActionResult> Schedules(
        string? ngay,
        string? tuyen,
        [FromQuery(Name = "trang-thai")] string? trangThai,
        string? gio,
        int trang = 1,
        int? chon = null,
        [FromQuery(Name = "hop-thoai")] string? hopThoai = null,
        [FromQuery(Name = "tao-moi")] string? taoMoi = null,
        CancellationToken cancellationToken = default)
    {
        const int pageSize = 25;
        var date = FlightMapping.TryParseDate(ngay, out var parsedDate)
            ? parsedDate
            : DateOnly.FromDateTime(FlightMapping.ToVietnamTime(DateTimeOffset.UtcNow).DateTime);
        var dateText = FlightMapping.DisplayDate(date);

        var danhMuc = FlightServices.DanhMuc(dbContext);
        var chuyenBay = FlightServices.ChuyenBay(dbContext);

        var routes = await danhMuc.LayTuyenBayAsync(cancellationToken: cancellationToken);
        var aircraft = await danhMuc.LayMayBayAsync(cancellationToken: cancellationToken);
        var airlines = await danhMuc.LayHangHangKhongAsync(true, cancellationToken);

        var routeId = ResolveRouteId(routes, tuyen);
        var allFlights = await chuyenBay.LayLichBayAsync(date, routeId, trangThai, cancellationToken);
        var timeSlot = NormalizeScheduleTimeSlot(gio);
        var flights = string.IsNullOrEmpty(timeSlot)
            ? allFlights
            : allFlights.Where(item => MatchesScheduleTimeSlot(FlightMapping.ToVietnamTime(item.GioKhoiHanh).Hour, timeSlot)).ToArray();

        var totalCount = flights.Count;
        var totalPages = Math.Max(1, (totalCount + pageSize - 1) / pageSize);
        var page = Math.Clamp(trang, 1, totalPages);
        var pageFlights = flights.Skip((page - 1) * pageSize).Take(pageSize).ToArray();
        var startItem = totalCount == 0 ? 0 : ((page - 1) * pageSize) + 1;
        var endItem = totalCount == 0 ? 0 : Math.Min(totalCount, startItem + pageFlights.Length - 1);

        var isNew = string.Equals(taoMoi, "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(taoMoi, "true", StringComparison.OrdinalIgnoreCase);

        ChuyenBayDTO? selected = null;
        if (!isNew)
        {
            selected = chon is > 0
                ? await chuyenBay.LayChuyenBayAsync(chon.Value, cancellationToken)
                : pageFlights.FirstOrDefault();

            selected ??= pageFlights.FirstOrDefault();
        }

        string ScheduleRowHref(int id)
        {
            var qs = new Dictionary<string, string?>
            {
                ["ngay"] = dateText,
                ["tuyen"] = string.IsNullOrWhiteSpace(tuyen) ? null : tuyen,
                ["trang-thai"] = string.IsNullOrWhiteSpace(trangThai) ? null : trangThai,
                ["gio"] = string.IsNullOrEmpty(timeSlot) ? null : timeSlot,
                ["trang"] = page > 1 ? page.ToString(CultureInfo.InvariantCulture) : null,
                ["chon"] = id.ToString(CultureInfo.InvariantCulture)
            };
            return Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(
                "/quan-ly/lich-bay",
                qs.Where(p => !string.IsNullOrWhiteSpace(p.Value))!);
        }

        var model = new ManagerSchedulesViewModel
        {
            Subtitle = T("Quản lý lịch khai thác và giá cơ bản. Không thay đổi dữ liệu danh mục nền.", "Manage flight schedules and base fares."),
            DateValue = dateText,
            RouteValue = routeId is null
                ? AllText
                : routes.FirstOrDefault(item => item.Id == routeId) is { } route
                    ? $"{route.SanBayDi.MaSanBay} → {route.SanBayDen.MaSanBay}"
                    : AllText,
            AirlineStatusValue = string.IsNullOrWhiteSpace(trangThai) ? AllText : trangThai,
            ListTitle = T($"Lịch khai thác · {dateText}", $"Flight schedule · {dateText}"),
            Rows = pageFlights.Select(item => new ManagerScheduleRow(
                $"{item.SoHieu} · {item.MaMayBay}",
                $"{item.MaSanBayDi} → {item.MaSanBayDen}",
                $"{FlightMapping.DisplayTime(item.GioKhoiHanh)}–{FlightMapping.DisplayTime(item.GioHaCanh)}",
                ChuyenBayBUS.HienThiTrangThai(ParseStatus(item.TrangThai)),
                StatusTone(item.TrangThai),
                $"{item.TongSoGhe} / {item.SoGheDaBan} / {item.SoGheDangGiu} / {item.SoGheTrong}",
                Money.Vnd(item.GiaCoBan),
                item.Id == selected?.Id,
                item.Id,
                ScheduleRowHref(item.Id))).ToArray(),
            ResultText = totalCount == 0
                ? T($"Không có chuyến bay nào khớp bộ lọc ngày {dateText}", $"No flights match filters on {dateText}")
                : T($"Hiển thị {startItem}–{endItem} trong tổng {totalCount} chuyến ngày {dateText} · Trang {page}/{totalPages}",
                    $"Showing {startItem}–{endItem} of {totalCount} flights on {dateText} · Page {page}/{totalPages}"),
            RouteOptions = BuildRouteOptions(routes, routeId),
            StatusOptions = BuildStatusOptions(trangThai),
            TimeOptions = BuildScheduleTimeOptions(timeSlot),
            RouteQuery = string.IsNullOrWhiteSpace(tuyen) ? null : tuyen,
            StatusQuery = string.IsNullOrWhiteSpace(trangThai) ? null : trangThai,
            TimeQuery = string.IsNullOrEmpty(timeSlot) ? null : timeSlot,
            Page = page,
            TotalPages = totalPages,
            TotalCount = totalCount,
            PageSize = pageSize,
            EditorRouteOptions = routes.Select(item => new ManagerSelectOption(
                item.Id.ToString(CultureInfo.InvariantCulture),
                $"{item.SanBayDi.MaSanBay} → {item.SanBayDen.MaSanBay}",
                item.Id == selected?.TuyenBayId)).ToArray(),
            EditorAircraftOptions = aircraft.Select(item => new ManagerSelectOption(
                item.Id.ToString(CultureInfo.InvariantCulture),
                T($"{item.MaMayBay} · {item.TenMayBay} ({item.SoGhe} ghế · {item.SoGheThuongGia} Thương gia)",
                    $"{item.MaMayBay} · {item.TenMayBay} ({item.SoGhe} seats · {item.SoGheThuongGia} Business)"),
                item.Id == selected?.MayBayId)).ToArray(),
            EditorAirlineOptions = airlines.Select(item => new ManagerSelectOption(
                item.Id.ToString(CultureInfo.InvariantCulture),
                $"{item.MaHang} · {item.TenHang}",
                item.Id == selected?.HangHangKhongId)).ToArray(),
            EditorIsNew = selected is null,
            SelectedFlightId = selected?.Id ?? 0,
            EditorRouteId = selected?.TuyenBayId ?? routes.FirstOrDefault()?.Id ?? 0,
            EditorAircraftId = selected?.MayBayId ?? aircraft.FirstOrDefault()?.Id ?? 0,
            EditorAirlineId = selected?.HangHangKhongId ?? airlines.FirstOrDefault()?.Id ?? 0,
            EditorFlightNumber = selected?.SoHieu ?? string.Empty,
            EditorTitle = selected is null ? T("Thêm lịch khai thác", "Add flight schedule") : T($"Chỉnh sửa chuyến · {selected.SoHieu}", $"Edit flight · {selected.SoHieu}"),
            EditorSubtitle = selected is null
                ? T("Tạo chuyến mới cho tuyến và tàu bay đang khai thác", "Create a new flight on an active route and aircraft")
                : T($"{dateText} · {FlightMapping.AirlineNameFor(selected.SoHieu)} · Đã bán {selected.SoGheDaBan} ghế",
                    $"{dateText} · {FlightMapping.AirlineNameFor(selected.SoHieu)} · {selected.SoGheDaBan} seats sold"),
            EditorDateValue = selected is null ? dateText : FlightMapping.DisplayDate(selected.GioKhoiHanh),
            EditorTimeValue = selected is null
                ? "08:00 / 10:10"
                : $"{FlightMapping.DisplayTime(selected.GioKhoiHanh)} / {FlightMapping.DisplayTime(selected.GioHaCanh)}",
            EditorStatusValue = selected is null
                ? "Mở bán"
                : ChuyenBayBUS.HienThiTrangThai(ParseStatus(selected.TrangThai)),
            Fares = selected is null
                ? Array.Empty<ManagerFareRow>()
                : BuildScheduleFares(selected, aircraft),
            EconomyPriceValue = selected is null ? string.Empty : Money.Vnd(selected.GiaCoBan),
            BusinessPriceValue = selected is null
                ? string.Empty
                : Money.Vnd(decimal.Round(selected.GiaCoBan * AircraftSeatLayout.BusinessFareMultiplier, 0, MidpointRounding.AwayFromZero)),
            EditorNote = selected is null
                ? "Giá cơ bản chưa gồm thuế/phí. Hệ thống kiểm tra trùng số hiệu và trùng lịch tàu bay trước khi lưu."
                : $"Giá cơ bản chưa gồm thuế/phí. Số ghế đang giữ: {selected.SoGheDangGiu} · " +
                  $"Còn trống: {selected.SoGheTrong}.",
            Message = TempData["ScheduleMessage"] as string,
            MessageTone = TempData["ScheduleTone"] as string ?? "info"
        };

        if (selected is not null)
        {
            model.CancelDialog = BuildCancelDialog(selected, dateText);
            model.PriceDialog = BuildPriceDialog(selected, dateText);
            model.ShowCancelDialog = string.Equals(hopThoai, "huy-chuyen", StringComparison.OrdinalIgnoreCase);
            model.ShowPriceDialog = string.Equals(hopThoai, "doi-gia", StringComparison.OrdinalIgnoreCase);
        }

        return View(model);
    }

    private static IReadOnlyList<ManagerFareRow> BuildScheduleFares(
        ChuyenBayDTO selected,
        IReadOnlyList<MayBayDTO> aircraftList)
    {
        var ac = aircraftList.FirstOrDefault(x => x.Id == selected.MayBayId);
        var businessCapacity = ac?.SoGheThuongGia ?? AircraftSeatLayout.CountBusinessSeats(null, selected.TongSoGhe);
        var economyCapacity = Math.Max(0, selected.TongSoGhe - businessCapacity);
        var totalUsed = selected.SoGheDaBan + selected.SoGheDangGiu;
        var businessPrice = decimal.Round(selected.GiaCoBan * AircraftSeatLayout.BusinessFareMultiplier, 0, MidpointRounding.AwayFromZero);

        return new[]
        {
            new ManagerFareRow(
                T("Phổ thông (Economy)", "Economy"),
                economyCapacity.ToString(CultureInfo.InvariantCulture),
                totalUsed.ToString(CultureInfo.InvariantCulture),
                Money.Vnd(selected.GiaCoBan)),
            new ManagerFareRow(
                T("Thương gia (Business · 200%)", "Business · 200%"),
                businessCapacity.ToString(CultureInfo.InvariantCulture),
                "—",
                Money.Vnd(businessPrice))
        };
    }

    [HttpPost("/quan-ly/lich-bay")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Schedules(IFormCollection form, CancellationToken cancellationToken)
    {
        var id = ParseInt(form["chuyen-bay-id"]);
        if (!FlightMapping.TryParseDate(form["ngay-bay"], out var date))
        {
            TempData["ScheduleMessage"] = "Ngày bay không hợp lệ. Nhập theo dạng ngày/tháng/năm.";
            TempData["ScheduleTone"] = "danger";
            return RedirectToAction(nameof(Schedules), new { chon = id > 0 ? id : (int?)null });
        }
        var dateText = FlightMapping.DisplayDate(date);

        if (!TryParseTimeRange(form["gio-bay"], out var start, out var end))
        {
            TempData["ScheduleMessage"] = "Giờ bay không hợp lệ. Nhập theo dạng 08:00 / 10:10.";
            TempData["ScheduleTone"] = "danger";
            return RedirectToAction(nameof(Schedules), new { ngay = dateText, chon = id > 0 ? id : (int?)null });
        }

        if (end <= start)
        {
            end = end.Add(TimeSpan.FromDays(1));
        }

        var midnight = date.ToDateTime(TimeOnly.MinValue);
        var departure = new DateTimeOffset(midnight.Add(start), ChuyenBayBUS.VietnamOffset);
        var arrival = new DateTimeOffset(midnight.Add(end), ChuyenBayBUS.VietnamOffset);
        var price = ParseMoney(form["gia-pho-thong"]);
        var status = string.IsNullOrWhiteSpace(form["trang-thai"]) ? "Mở bán" : form["trang-thai"].ToString();

        var chuyenBay = FlightServices.ChuyenBay(dbContext);
        KetQuaXuLy result;

        if (id == 0)
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            await BookingCheckoutService.LockAsync(dbContext, cancellationToken);
            result = await chuyenBay.TaoChuyenBayAsync(new TaoChuyenBayDTO
            {
                SoHieu = form["so-hieu"].ToString(),
                TuyenBayId = ParseInt(form["tuyen-bay-id"]),
                MayBayId = ParseInt(form["may-bay-id"]),
                HangHangKhongId = ParseInt(form["hang-hang-khong-id"]),
                GioKhoiHanh = departure,
                GioHaCanh = arrival,
                GiaCoBan = price,
                TrangThai = status
            }, cancellationToken);
            if (result.ThanhCong)
                await transaction.CommitAsync(cancellationToken);
        }
        else
        {
            var current = await chuyenBay.LayChuyenBayAsync(id, cancellationToken);
            if (current is null)
            {
                TempData["ScheduleMessage"] = "Không tìm thấy chuyến bay cần cập nhật.";
                TempData["ScheduleTone"] = "danger";
                return RedirectToAction(nameof(Schedules), new { ngay = dateText });
            }

            result = await disruptions.UpdateScheduleAsync(new CapNhatChuyenBayDTO
            {
                Id = id,
                SoHieu = string.IsNullOrWhiteSpace(form["so-hieu"]) ? current.SoHieu : form["so-hieu"].ToString(),
                TuyenBayId = current.TuyenBayId,
                MayBayId = current.MayBayId,
                GioKhoiHanh = departure,
                GioHaCanh = arrival,
                GiaCoBan = price,
                TrangThai = status
            }, User.DisplayName(), cancellationToken);
        }

        TempData["ScheduleMessage"] = result.ThanhCong ? "Đã lưu lịch khai thác. Xem các đặt chỗ bị ảnh hưởng ở mục Biến động chuyến bay." : result.Loi;
        TempData["ScheduleTone"] = result.ThanhCong ? "success" : "danger";

        return RedirectToAction(nameof(Schedules), new
        {
            ngay = dateText,
            chon = id > 0 ? id : (int?)null
        });
    }

    [HttpPost("/quan-ly/lich-bay/huy-chuyen")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelFlight(IFormCollection form, CancellationToken cancellationToken)
    {
        var id = ParseInt(form["chuyen-bay-id"]);
        var result = await disruptions.CancelAsync(id, form["ly-do"], form["thong-bao"], User.DisplayName(), cancellationToken);

        TempData["ScheduleMessage"] = result.ThanhCong ? "Đã hủy chuyến. Mở mục Biến động chuyến bay để xử lý vé bị ảnh hưởng." : result.Loi;
        TempData["ScheduleTone"] = result.ThanhCong ? "success" : "danger";

        return RedirectToAction(nameof(Schedules), new { ngay = form["ngay"].ToString() });
    }

    [HttpPost("/quan-ly/lich-bay/doi-gia")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangePrice(IFormCollection form, CancellationToken cancellationToken)
    {
        var id = ParseInt(form["chuyen-bay-id"]);
        var price = ParseMoney(form["gia-moi"]);
        var chuyenBay = FlightServices.ChuyenBay(dbContext);
        var result = await chuyenBay.DoiGiaAsync(id, price, cancellationToken);

        TempData["ScheduleMessage"] = result.ThanhCong ? "Đã cập nhật giá cơ bản." : result.Loi;
        TempData["ScheduleTone"] = result.ThanhCong ? "success" : "danger";

        return RedirectToAction(nameof(Schedules), new { ngay = form["ngay"].ToString(), chon = id });
    }

    [HttpGet("/quan-ly/dat-ve")]
    public async Task<IActionResult> Bookings(
        string? q,
        string? trangThai,
        string? tuNgay,
        string? denNgay,
        string? chuyenBay,
        string? hangVe,
        string? phuongThuc,
        int trang = 1,
        CancellationToken cancellationToken = default)
    {
        const int pageSize = 15;
        var allRaw = await datVeBUS.DanhSachQuanLyAsync(q, gioiHan: 500, cancellationToken: cancellationToken);

        var statusFilter = (trangThai ?? string.Empty).Trim();
        var flightFilter = (chuyenBay ?? string.Empty).Trim().ToUpperInvariant();
        var cabinFilter = (hangVe ?? string.Empty).Trim();
        var methodFilter = (phuongThuc ?? string.Empty).Trim();

        var normalizedFrom = string.Empty;
        DateOnly? fromDate = null;
        if (FlightMapping.TryParseDate(tuNgay, out var parsedFrom))
        {
            fromDate = parsedFrom;
            normalizedFrom = parsedFrom.ToString("yyyy-MM-dd");
        }

        var normalizedTo = string.Empty;
        DateOnly? toDate = null;
        if (FlightMapping.TryParseDate(denNgay, out var parsedTo))
        {
            toDate = parsedTo;
            normalizedTo = parsedTo.ToString("yyyy-MM-dd");
        }

        IEnumerable<DatVeDTO> filtered = allRaw;
        if (statusFilter.Length > 0)
        {
            filtered = filtered.Where(b => string.Equals(b.TrangThai, statusFilter, StringComparison.OrdinalIgnoreCase));
        }
        if (fromDate.HasValue)
        {
            filtered = filtered.Where(b => DateOnly.FromDateTime(FlightMapping.ToVietnamTime(b.NgayDat).DateTime) >= fromDate.Value);
        }
        if (toDate.HasValue)
        {
            filtered = filtered.Where(b => DateOnly.FromDateTime(FlightMapping.ToVietnamTime(b.NgayDat).DateTime) <= toDate.Value);
        }
        if (flightFilter.Length > 0)
        {
            filtered = filtered.Where(b => b.Ves.Any(v => string.Equals(v.SoHieuChuyenBay, flightFilter, StringComparison.OrdinalIgnoreCase)));
        }
        if (cabinFilter.Length > 0)
        {
            var isBiz = string.Equals(cabinFilter, "ThuongGia", StringComparison.OrdinalIgnoreCase);
            filtered = filtered.Where(b => b.Ves.Any(v =>
            {
                var ticketIsBiz = string.Equals(v.HangVe, "ThuongGia", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(v.HangVe, "Thương gia", StringComparison.OrdinalIgnoreCase);
                return isBiz ? ticketIsBiz : !ticketIsBiz;
            }));
        }
        if (methodFilter.Length > 0)
        {
            filtered = filtered.Where(b => b.ThanhToans.Any(p => string.Equals(p.PhuongThuc, methodFilter, StringComparison.OrdinalIgnoreCase)));
        }

        var allMatching = filtered.ToArray();
        var totalCount = allMatching.Length;
        var totalPages = Math.Max(1, (totalCount + pageSize - 1) / pageSize);
        var page = Math.Clamp(trang, 1, totalPages);
        var pageItems = allMatching.Skip((page - 1) * pageSize).Take(pageSize).ToArray();

        var flightOptions = allRaw
            .SelectMany(b => b.Ves)
            .Where(v => !string.IsNullOrWhiteSpace(v.SoHieuChuyenBay))
            .Select(v => v.SoHieuChuyenBay.Trim().ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(code => code, StringComparer.OrdinalIgnoreCase)
            .Select(code => (code, code))
            .ToArray();

        var statusOptions = new (string Value, string Label)[]
        {
            (nameof(TrangThaiDatVe.DaXacNhan), T("Đã xác nhận", "Confirmed")),
            (nameof(TrangThaiDatVe.ChoThanhToan), T("Chờ thanh toán", "Awaiting payment")),
            (nameof(TrangThaiDatVe.HetHan), T("Hết hạn giữ chỗ", "Hold expired")),
            (nameof(TrangThaiDatVe.DaHuy), T("Đã hủy", "Cancelled")),
            (nameof(TrangThaiDatVe.HoanTien), T("Đã hoàn tiền", "Refunded"))
        };

        var cabinOptions = new (string Value, string Label)[]
        {
            ("PhoThong", T("Phổ thông (Economy)", "Economy")),
            ("ThuongGia", T("Thương gia (Business)", "Business"))
        };

        var methodOptions = new (string Value, string Label)[]
        {
            (nameof(PhuongThucThanhToan.TheNganHang), T("Thẻ ngân hàng", "Bank card")),
            (nameof(PhuongThucThanhToan.ChuyenKhoan), T("Chuyển khoản · VietQR", "Bank transfer · VietQR")),
            (nameof(PhuongThucThanhToan.TienMat), T("Tiền mặt tại quầy", "Cash at counter"))
        };

        return View(new BookingAdminViewModel
        {
            TuKhoa = q,
            TrangThai = statusFilter,
            TuNgay = normalizedFrom,
            DenNgay = normalizedTo,
            ChuyenBay = flightFilter,
            HangVe = cabinFilter,
            PhuongThuc = methodFilter,
            StatusOptions = statusOptions,
            FlightOptions = flightOptions,
            CabinOptions = cabinOptions,
            MethodOptions = methodOptions,
            DatVes = pageItems,
            Page = page,
            TotalPages = totalPages,
            TotalCount = totalCount,
            PageSize = pageSize,
            Message = TempData["BookingMessage"] as string,
            MessageTone = TempData["BookingTone"] as string ?? "info"
        });
    }

    [HttpPost("/quan-ly/dat-ve")]
    [ValidateAntiForgeryToken]
    public IActionResult Bookings(IFormCollection form) => RedirectToAction(nameof(Bookings));

    [HttpPost("/quan-ly/dat-ve/xac-nhan-thanh-toan")]
    [ValidateAntiForgeryToken]
    public IActionResult ConfirmTransferPayment([FromForm] string? pnr) =>
        RedirectToAction(nameof(PaymentLedgerController.Index), "PaymentLedger", new { q = pnr, kenh = "qr" });

    [HttpGet("/quan-ly/doi-hoan")]
    public async Task<IActionResult> ChangeRefunds(
        string? tab,
        int? id,
        string? q,
        string? loai,
        string? ngay,
        [FromQuery(Name = "hop-thoai")] string? hopThoai,
        CancellationToken cancellationToken)
    {
        var activeTab = NormalizeRefundTab(tab);
        var statusCounts = await dbContext.YeuCauDoiHoans.AsNoTracking()
            .GroupBy(x => x.TrangThai)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);

        var total = statusCounts.Sum(x => x.Count);
        var pending = CountOf(statusCounts.Select(x => (x.Key, x.Count)), TrangThaiYeuCau.ChoDuyet);
        var approved = CountOf(statusCounts.Select(x => (x.Key, x.Count)), TrangThaiYeuCau.DaDuyet);
        var completed = CountOf(statusCounts.Select(x => (x.Key, x.Count)), TrangThaiYeuCau.HoanTat)
            + CountOf(statusCounts.Select(x => (x.Key, x.Count)), TrangThaiYeuCau.TuChoi);

        var pendingSplit = await dbContext.YeuCauDoiHoans.AsNoTracking()
            .Where(x => x.TrangThai == TrangThaiYeuCau.ChoDuyet)
            .GroupBy(x => x.LoaiYeuCau)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        var pendingChanges = pendingSplit.FirstOrDefault(x => x.Key == LoaiYeuCau.DoiVe)?.Count ?? 0;
        var pendingRefunds = pendingSplit.FirstOrDefault(x => x.Key == LoaiYeuCau.HoanVe)?.Count ?? 0;

        IQueryable<YeuCauDoiHoan> query = dbContext.YeuCauDoiHoans.AsNoTracking()
            .Include(x => x.DatVe).ThenInclude(x => x.KhachHang)
            .Include(x => x.DatVe).ThenInclude(x => x.Ves).ThenInclude(x => x.ChuyenBay).ThenInclude(x => x.TuyenBay).ThenInclude(x => x.SanBayDi)
            .Include(x => x.DatVe).ThenInclude(x => x.Ves).ThenInclude(x => x.ChuyenBay).ThenInclude(x => x.TuyenBay).ThenInclude(x => x.SanBayDen)
            .Include(x => x.DatVe).ThenInclude(x => x.ThanhToans).ThenInclude(x => x.HoanTiens)
            .Include(x => x.ChuyenBayMoi)
            .Include(x => x.NguoiXuLy);

        query = activeTab switch
        {
            "cho-duyet" => query.Where(x => x.TrangThai == TrangThaiYeuCau.ChoDuyet),
            "da-duyet" => query.Where(x => x.TrangThai == TrangThaiYeuCau.DaDuyet),
            "hoan-tat" => query.Where(x =>
                x.TrangThai == TrangThaiYeuCau.HoanTat || x.TrangThai == TrangThaiYeuCau.TuChoi),
            _ => query
        };

        var keyword = q?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(keyword))
        {
            query = query.Where(x =>
                x.MaYeuCau.ToLower().Contains(keyword)
                || x.DatVe.MaDatVe.ToLower().Contains(keyword));
        }

        if (!string.IsNullOrWhiteSpace(loai))
        {
            if (loai.Contains("Hoàn", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(x => x.LoaiYeuCau == LoaiYeuCau.HoanVe);
            }
            else if (loai.Contains("Đổi", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(x => x.LoaiYeuCau == LoaiYeuCau.DoiVe);
            }
        }

        if (FlightMapping.TryParseDate(ngay, out var dateFilter))
        {
            var start = new DateTimeOffset(dateFilter.ToDateTime(TimeOnly.MinValue), Vn);
            var end = start.AddDays(1);
            var startUtc = start.ToUniversalTime();
            var endUtc = end.ToUniversalTime();
            query = query.Where(x => x.NgayTao >= startUtc && x.NgayTao < endUtc);
        }

        var list = await query
            .OrderByDescending(x => x.NgayTao)
            .Take(200)
            .ToListAsync(cancellationToken);

        var selected = id is > 0
            ? list.FirstOrDefault(x => x.Id == id.Value)
            : null;
        selected ??= list.FirstOrDefault();

        var rows = list.Select(item =>
        {
            var (statusText, statusTone) = RequestStatus(item.TrangThai, item.LoaiYeuCau);
            return new ManagerRequestRow(
                item.MaYeuCau,
                item.DatVe.MaDatVe,
                item.DatVe.KhachHang.HoTen,
                item.LoaiYeuCau == LoaiYeuCau.HoanVe ? T("Hoàn vé", "Refund") : T("Đổi vé", "Ticket change"),
                item.NgayTao.ToOffset(Vn).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
                statusText,
                statusTone,
                selected != null && item.Id == selected.Id,
                item.Id,
                Url.Action(nameof(ChangeRefunds), null, new { tab = activeTab, id = item.Id, q, loai, ngay }, null, null, "chi-tiet-yeu-cau"));
        }).ToArray();

        var model = new ManagerChangeRefundsViewModel
        {
            Tabs = new[]
            {
                new ManagerQueueTab(T($"Tất cả ({total})", $"All ({total})"), "/quan-ly/doi-hoan", activeTab == "all"),
                new ManagerQueueTab(T($"Chờ duyệt ({pending})", $"Pending approval ({pending})"), "/quan-ly/doi-hoan?tab=cho-duyet", activeTab == "cho-duyet"),
                new ManagerQueueTab(T($"Đã duyệt ({approved})", $"Approved ({approved})"), "/quan-ly/doi-hoan?tab=da-duyet", activeTab == "da-duyet"),
                new ManagerQueueTab(T($"Hoàn tất ({completed})", $"Completed ({completed})"), "/quan-ly/doi-hoan?tab=hoan-tat", activeTab == "hoan-tat")
            },
            QueueSubtitle = T($"Chờ duyệt: {pendingChanges} đổi vé · {pendingRefunds} hoàn vé",
                $"Awaiting approval: {pendingChanges} changes · {pendingRefunds} refunds"),
            Rows = rows,
            ResultText = rows.Length == 0
                ? T("Không có yêu cầu phù hợp bộ lọc", "No requests match the filters")
                : T($"Hiển thị {rows.Length} yêu cầu", $"Showing {rows.Length} requests"),
            SearchValue = q?.Trim(),
            TypeValue = string.IsNullOrWhiteSpace(loai) ? AllText : loai,
            DateValue = ngay ?? string.Empty,
            Message = TempData["RefundMessage"] as string,
            MessageTone = TempData["RefundTone"] as string ?? "info"
        };

        if (selected == null)
        {
            return View(model);
        }

        ViewData["SelectedRequestId"] = selected.Id;
        BuildRequestDetail(model, selected, hopThoai, pendingChanges, pendingRefunds);
        return View(model);
    }

    /// <summary>
    /// Duyệt yêu cầu đổi/hoàn. Với hoàn vé, tạo bản ghi <see cref="HoanTien"/> ở trạng thái
    /// chờ xử lý: duyệt không đồng nghĩa tiền đã về tài khoản khách.
    /// </summary>
    [HttpPost("/quan-ly/doi-hoan/duyet")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApproveRefund(IFormCollection form, CancellationToken cancellationToken)
    {
        var id = ParseInt(form["yeu-cau-id"]);
        var reason = NormalizeReason(form["ly-do"].ToString(), "Đã kiểm tra điều kiện vé và duyệt yêu cầu.");

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await BookingCheckoutService.LockAsync(dbContext, cancellationToken);
        var request = await LoadRequestForDecisionAsync(id, cancellationToken);
        if (request == null)
        {
            return RefundMessage("Không tìm thấy yêu cầu cần duyệt.", "danger", "cho-duyet");
        }

        if (request.TrangThai != TrangThaiYeuCau.ChoDuyet)
        {
            return RefundMessage($"Yêu cầu {request.MaYeuCau} đã được xử lý trước đó.", "info", "cho-duyet", request.Id);
        }

        var now = DateTimeOffset.UtcNow;
        var booking = request.DatVe;

        try
        {
            if (request.LoaiYeuCau == LoaiYeuCau.HoanVe)
                afterSales.PrepareRefund(request, now);
            else
                await afterSales.PrepareChangeAsync(request, cancellationToken);
        }
        catch (BookingValidationException error)
        {
            return RefundMessage(error.Message, "danger", "cho-duyet", request.Id);
        }

        var previous = request.TrangThai;
        request.TrangThai = TrangThaiYeuCau.DaDuyet;
        request.NgayXuLy = now;
        request.NguoiXuLyId = User.TaiKhoanId();
        request.GhiChuXuLy = Truncate(reason, 500);

        dbContext.LichSuDatVes.Add(new LichSuDatVe
        {
            DatVeId = booking.Id,
            HanhDong = request.LoaiYeuCau == LoaiYeuCau.HoanVe ? "DuyetYeuCauHoan" : "DuyetYeuCauDoi",
            TrangThaiTruoc = previous.ToString(),
            TrangThaiSau = request.TrangThai.ToString(),
            LyDo = Truncate(reason, 300),
            NguoiThucHien = User.DisplayName(),
            ThoiDiem = now,
            DuLieuBoSung = JsonSerializer.Serialize(new
            {
                request.MaYeuCau,
                Loai = request.LoaiYeuCau.ToString(),
                request.SoTienHoan
            })
        });

        AddAuditLog(
            request.LoaiYeuCau == LoaiYeuCau.HoanVe ? "Duyệt yêu cầu hoàn" : "Duyệt yêu cầu đổi",
            request.MaYeuCau,
            $"PNR {booking.MaDatVe}. {reason}",
            now);

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return RefundMessage(
            request.LoaiYeuCau == LoaiYeuCau.HoanVe
                ? $"Đã duyệt hoàn {request.MaYeuCau}. Lệnh hoàn {Money.Vnd(request.SoTienHoan)} đang chờ chi trả."
                : $"Đã duyệt báo giá {request.MaYeuCau}. Khách có thể xác nhận trong Vé của tôi.",
            "success",
            "da-duyet",
            request.Id);
    }

    [HttpPost("/quan-ly/doi-hoan/hoan-tat-demo")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CompleteDemoRefund(int id, bool confirmed, CancellationToken cancellationToken)
    {
        if (!confirmed)
            return RefundMessage("Vui lòng xác nhận thao tác hoàn tiền mô phỏng.", "warning", "da-duyet", id);
        try
        {
            await afterSales.CompleteDemoRefundAsync(id, User.TaiKhoanId(), User.DisplayName(), cancellationToken);
            return RefundMessage("Đã hoàn tiền mô phỏng và giải phóng ghế của đặt chỗ.", "success", "hoan-tat", id);
        }
        catch (BookingValidationException error)
        {
            return RefundMessage(error.Message, "danger", "da-duyet", id);
        }
    }

    [HttpPost("/quan-ly/doi-hoan/tu-choi")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RejectRefund(IFormCollection form, CancellationToken cancellationToken)
    {
        var id = ParseInt(form["yeu-cau-id"]);
        var reason = NormalizeReason(form["ly-do"].ToString(), "Không đáp ứng điều kiện đổi / hoàn vé.");

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await BookingCheckoutService.LockAsync(dbContext, cancellationToken);
        var request = await LoadRequestForDecisionAsync(id, cancellationToken);
        if (request == null)
        {
            return RefundMessage("Không tìm thấy yêu cầu cần từ chối.", "danger", "cho-duyet");
        }

        if (request.TrangThai != TrangThaiYeuCau.ChoDuyet)
        {
            return RefundMessage($"Yêu cầu {request.MaYeuCau} đã được xử lý trước đó.", "info", "cho-duyet", request.Id);
        }

        var now = DateTimeOffset.UtcNow;
        var previous = request.TrangThai;
        request.TrangThai = TrangThaiYeuCau.TuChoi;
        request.NgayXuLy = now;
        request.NguoiXuLyId = User.TaiKhoanId();
        request.GhiChuXuLy = Truncate(reason, 500);

        dbContext.LichSuDatVes.Add(new LichSuDatVe
        {
            DatVeId = request.DatVeId,
            HanhDong = "TuChoiYeuCau",
            TrangThaiTruoc = previous.ToString(),
            TrangThaiSau = request.TrangThai.ToString(),
            LyDo = Truncate(reason, 300),
            NguoiThucHien = User.DisplayName(),
            ThoiDiem = now,
            DuLieuBoSung = JsonSerializer.Serialize(new { request.MaYeuCau, Loai = request.LoaiYeuCau.ToString() })
        });

        AddAuditLog(
            "Từ chối yêu cầu đổi/hoàn",
            request.MaYeuCau,
            $"PNR {request.DatVe.MaDatVe}. {reason}",
            now);

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return RefundMessage($"Đã từ chối yêu cầu {request.MaYeuCau}.", "info", "hoan-tat", request.Id);
    }

    private IActionResult RefundMessage(string message, string tone, string tab, int? id = null)
    {
        TempData["RefundMessage"] = message;
        TempData["RefundTone"] = tone;
        return RedirectToAction(nameof(ChangeRefunds), new { tab, id });
    }

    private Task<YeuCauDoiHoan?> LoadRequestForDecisionAsync(int id, CancellationToken cancellationToken) =>
        dbContext.YeuCauDoiHoans
            .Include(x => x.DatVe).ThenInclude(x => x.BienDongs.Where(change => change.NgayXuLy == null))
            .Include(x => x.DatVe).ThenInclude(x => x.KhachHang)
            .Include(x => x.DatVe).ThenInclude(x => x.Ves).ThenInclude(x => x.ChuyenBay).ThenInclude(x => x.TuyenBay).ThenInclude(x => x.SanBayDi)
            .Include(x => x.DatVe).ThenInclude(x => x.Ves).ThenInclude(x => x.ChuyenBay).ThenInclude(x => x.TuyenBay).ThenInclude(x => x.SanBayDen)
            .Include(x => x.DatVe).ThenInclude(x => x.Ves).ThenInclude(x => x.HanhKhach)
            .Include(x => x.DatVe).ThenInclude(x => x.ThanhToans)
                .ThenInclude(x => x.HoanTiens)
            .Include(x => x.ChuyenBayMoi!).ThenInclude(x => x.TuyenBay).ThenInclude(x => x.SanBayDi)
            .Include(x => x.ChuyenBayMoi!).ThenInclude(x => x.TuyenBay).ThenInclude(x => x.SanBayDen)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    private static string NormalizeRefundTab(string? tab) => tab?.Trim().ToLowerInvariant() switch
    {
        "cho-duyet" => "cho-duyet",
        "da-duyet" => "da-duyet",
        "hoan-tat" => "hoan-tat",
        _ => "all"
    };

    private static int CountOf(IEnumerable<(TrangThaiYeuCau Status, int Count)> counts, TrangThaiYeuCau status) =>
        counts.Where(x => x.Status == status).Sum(x => x.Count);

    private static (string Text, string Tone) RequestStatus(TrangThaiYeuCau status, LoaiYeuCau type) => status switch
    {
        TrangThaiYeuCau.ChoDuyet => (T("Chờ duyệt", "Pending approval"), "warning"),
        TrangThaiYeuCau.DaDuyet => type == LoaiYeuCau.HoanVe
            ? (T("Đã duyệt · Chờ hoàn tiền", "Approved · Awaiting refund"), "info")
            : (T("Đã duyệt · Chờ đổi vé", "Approved · Awaiting change"), "info"),
        TrangThaiYeuCau.HoanTat => (T("Hoàn tất", "Completed"), "success"),
        TrangThaiYeuCau.TuChoi => (T("Từ chối", "Rejected"), "danger"),
        _ => (status.ToString(), "neutral")
    };

    private static void BuildRequestDetail(
        ManagerChangeRefundsViewModel model,
        YeuCauDoiHoan request,
        string? hopThoai,
        int pendingChanges,
        int pendingRefunds)
    {
        var booking = request.DatVe;
        var ve = booking.Ves.OrderBy(x => x.Id).FirstOrDefault();
        var flight = ve?.ChuyenBay;
        var route = flight == null
            ? booking.MaDatVe
            : $"{flight.TuyenBay.SanBayDi.MaSanBay} → {flight.TuyenBay.SanBayDen.MaSanBay}";
        var paid = TicketAfterSalesService.Captures(booking).Sum(x => x.SoTien);
        if (paid <= 0)
        {
            paid = booking.TongTien;
        }

        model.DetailTitle = T($"Chi tiết yêu cầu · {request.MaYeuCau}", $"Request details · {request.MaYeuCau}");
        model.DetailSubtitle =
            $"{booking.KhachHang.HoTen} · {booking.MaDatVe} · Vé {(string.IsNullOrWhiteSpace(ve?.MaVe) ? "chưa phát hành" : ve.MaVe)}";
        model.DetailFields = new[]
        {
            new AdminDetailField(T("Chuyến trên vé", "Ticketed flight"), flight == null ? "—" : $"{flight.SoHieu} · {route}"),
            new AdminDetailField(T("Khởi hành", "Departure"), flight == null
                ? "—"
                : $"{FlightMapping.DisplayDate(flight.GioKhoiHanh)} · {FlightMapping.DisplayTime(flight.GioKhoiHanh)} (UTC+7)"),
            new AdminDetailField(T("Loại vé", "Cabin"), UiLanguage.Label(string.IsNullOrWhiteSpace(ve?.HangVe) ? "Phổ thông" : ve.HangVe)),
            new AdminDetailField(T("Lý do của khách", "Customer's reason"), request.LyDo),
            new AdminDetailField(T("Thông tin bổ sung", "Additional information"), string.IsNullOrWhiteSpace(request.ThongTinBoSung) ? "—" : request.ThongTinBoSung)
        };

        model.IsRefundRequest = request.LoaiYeuCau == LoaiYeuCau.HoanVe;
        model.CanDecide = request.TrangThai == TrangThaiYeuCau.ChoDuyet;
        model.CanCompleteDemoRefund = TicketAfterSalesService.CanCompleteDemoRefund(request);
        if (request.TrangThai == TrangThaiYeuCau.DaDuyet
            && booking.ThanhToans.Any(p => p.NhaCungCap is PaymentReconciliationService.RetiredProvider or VietQr.Provider
                && p.HoanTiens.Any(r => r.YeuCauDoiHoanId == request.Id)))
            model.RefundLedgerBookingCode = booking.MaDatVe;
        if (request.LoaiYeuCau == LoaiYeuCau.HoanVe)
        {
            model.ProcessTitle = $"Quy trình hoàn vé · {pendingRefunds} yêu cầu đang chờ";
            model.ProcessText =
                "Kiểm tra điều kiện vé → xác nhận phí hoàn và phần không hoàn → duyệt để tạo lệnh hoàn đang chờ chi trả → " +
                "xác nhận chi trả mô phỏng hoặc đối chiếu chứng từ hoàn tiền. " +
                $"Hiện còn {pendingChanges} yêu cầu đổi vé chờ duyệt.";
        }
        else
        {
            model.ProcessTitle = $"Quy trình đổi vé · {pendingChanges} yêu cầu đang chờ";
            model.ProcessText =
                "Kiểm tra chỗ trên chuyến mới → tính phí đổi + chênh lệch giá → khách xác nhận và thanh toán thêm → xuất lại vé. " +
                $"Hiện còn {pendingRefunds} yêu cầu hoàn vé chờ duyệt.";
        }

        model.RefundMethodValue = !string.IsNullOrWhiteSpace(request.PhuongThucHoan)
            ? request.PhuongThucHoan
            : PaymentMethodText(booking.ThanhToans.OrderByDescending(x => x.NgayTao).FirstOrDefault());

        if (request.LoaiYeuCau == LoaiYeuCau.HoanVe)
        {
            var amount = request.SoTienHoan > 0
                ? request.SoTienHoan
                : TicketAfterSalesService.RefundAmount(booking, request);

            model.RefundTitle = "Tính hoàn tiền dự kiến";
            model.RefundRows = new[]
            {
                new ManagerRefundRow("Tổng đã thanh toán", Money.Vnd(paid)),
                new ManagerRefundRow("Phí hoàn vé", "−" + Money.Vnd(request.PhiHoan)),
                new ManagerRefundRow("Phí đổi vé đã thu", "−" + Money.Vnd(booking.PhiDoiDaThu)),
                new ManagerRefundRow("Phí dịch vụ không hoàn", "−" + Money.Vnd(request.PhiDichVuKhongHoan)),
                new ManagerRefundRow("Hành lý thêm không hoàn", "−" + Money.Vnd(request.PhiHanhLyKhongHoan)),
                new ManagerRefundRow("Dự kiến hoàn", Money.Vnd(amount), true)
            };
            model.ConditionText =
                $"Điều kiện: phí hoàn {Money.Vnd(request.PhiHoan)}; không hoàn phí dịch vụ {Money.Vnd(request.PhiDichVuKhongHoan)}" +
                (request.PhiHanhLyKhongHoan > 0
                    ? $" và hành lý mua thêm {Money.Vnd(request.PhiHanhLyKhongHoan)}."
                    : ".");
            model.ApproveText = "Phê duyệt hoàn vé";
        }
        else
        {
            var newFlight = request.ChuyenBayMoi;
            var oldFare = ve?.GiaVe ?? flight?.GiaCoBan ?? 0m;
            var newFare = request.GiaVeMoi ?? newFlight?.GiaCoBan ?? oldFare;
            var charge = TicketAfterSalesService.ExtraCharge(oldFare, newFare, request.PhiDoi);

            model.RefundTitle = request.TrangThai == TrangThaiYeuCau.HoanTat ? "Kết quả đổi vé" : "Chi phí đổi vé";
            model.RefundRows = new[]
            {
                new ManagerRefundRow("Tổng đã thanh toán", Money.Vnd(paid)),
                new ManagerRefundRow("Phí đổi vé", Money.Vnd(request.PhiDoi)),
                new ManagerRefundRow("Giá vé chuyến mới", Money.Vnd(newFare)),
                new ManagerRefundRow("Cần thu thêm", Money.Vnd(charge), true)
            };
            if (request.TrangThai == TrangThaiYeuCau.HoanTat)
                model.RefundRows = [new ManagerRefundRow("Phát hành lại", request.GhiChuXuLy ?? "Đã phát hành vé mới.")];
            model.ConditionText = newFlight == null
                ? $"Điều kiện: phí đổi {Money.Vnd(request.PhiDoi)}. Chưa chọn được chuyến mới, vận hành cần liên hệ khách."
                : $"Điều kiện: phí đổi {Money.Vnd(request.PhiDoi)}; chuyến mới {newFlight.SoHieu} " +
                  $"{FlightMapping.DisplayDate(newFlight.GioKhoiHanh)} {FlightMapping.DisplayTime(newFlight.GioKhoiHanh)}. " +
                  "Khách thanh toán chênh lệch trước khi xuất lại vé.";
            model.ApproveText = "Phê duyệt đổi vé";
        }

        var (statusText, statusTone) = RequestStatus(request.TrangThai, request.LoaiYeuCau);
        model.EligibleTitle = request.TrangThai switch
        {
            TrangThaiYeuCau.ChoDuyet => request.LoaiYeuCau == LoaiYeuCau.HoanVe
                ? "Yêu cầu hoàn vé đang chờ duyệt"
                : "Yêu cầu đổi vé đang chờ duyệt",
            TrangThaiYeuCau.DaDuyet => request.LoaiYeuCau == LoaiYeuCau.DoiVe ? "Đã duyệt · Chờ khách xác nhận" : "Đã duyệt · Chờ hoàn tiền",
            TrangThaiYeuCau.TuChoi => "Yêu cầu đã bị từ chối",
            _ => "Yêu cầu đã hoàn tất"
        };
        model.EligibleTone = statusTone == "warning" ? "warning" : statusTone == "danger" ? "danger" : "success";
        model.EligibleText = request.TrangThai == TrangThaiYeuCau.ChoDuyet
            ? (request.LoaiYeuCau == LoaiYeuCau.HoanVe
                ? "Vé đã thanh toán và chưa sử dụng. Kiểm tra điều kiện vé trước khi duyệt tạo lệnh hoàn."
                : "Kiểm tra chỗ trống trên chuyến mới và xác nhận mức phí đổi với khách trước khi duyệt.")
            : $"Trạng thái hiện tại: {statusText}. {request.GhiChuXuLy ?? "Không có ghi chú xử lý."}";

        if (model.CanDecide && request.LoaiYeuCau == LoaiYeuCau.HoanVe
            && string.Equals(hopThoai, "duyet-hoan", StringComparison.OrdinalIgnoreCase))
        {
            var amount = request.SoTienHoan > 0
                ? request.SoTienHoan
                : TicketAfterSalesService.RefundAmount(booking, request);
            var amountText = Money.Vnd(amount);

            model.ShowApproveDialog = true;
            model.ApproveDialog = new ManagerApproveRefundDialogViewModel
            {
                Title = "Duyệt và tạo lệnh hoàn vé?",
                Subtitle = $"{request.MaYeuCau} / {booking.MaDatVe} · {booking.KhachHang.HoTen} · Trạng thái: Chờ duyệt",
                TicketValue = string.IsNullOrWhiteSpace(ve?.MaVe) ? "Chưa phát hành" : ve.MaVe,
                FlightValue = flight == null
                    ? route
                    : $"{flight.SoHieu} · {route} · {FlightMapping.DisplayDate(flight.GioKhoiHanh)} {FlightMapping.DisplayTime(flight.GioKhoiHanh)}",
                TotalValue = Money.Vnd(paid),
                FeeValue = "−" + Money.Vnd(request.PhiHoan),
                ServiceValue = "−" + Money.Vnd(request.PhiDichVuKhongHoan),
                BaggageValue = "−" + Money.Vnd(request.PhiHanhLyKhongHoan),
                AmountValue = amountText,
                MethodValue = model.RefundMethodValue,
                ReasonValue = "Vé đủ điều kiện; khách xác nhận mức phí hoàn.",
                ConfirmCheckText = $"Tôi đã kiểm tra số tiền {amountText} và nguồn nhận hoàn {model.RefundMethodValue}.",
                CancelHref = $"/quan-ly/doi-hoan?tab={NormalizeRefundTab(null)}&id={request.Id}"
            };
        }

        if (request.TrangThai != TrangThaiYeuCau.ChoDuyet)
        {
            model.ReasonValue = request.GhiChuXuLy ?? "Yêu cầu đã được xử lý.";
        }
    }

    private static string PaymentMethodText(ThanhToan? payment)
    {
        if (payment == null)
        {
            return "Nguồn thanh toán gốc";
        }

        var name = payment.PhuongThuc switch
        {
            PhuongThucThanhToan.TienMat => "Tiền mặt",
            PhuongThucThanhToan.TheNganHang => "Thẻ ngân hàng",
            PhuongThucThanhToan.ChuyenKhoan => "Chuyển khoản",
            PhuongThucThanhToan.ViDienTu => "Ví điện tử",
            _ => "Nguồn thanh toán gốc"
        };

        return string.IsNullOrWhiteSpace(payment.MaGiaoDich)
            ? name
            : $"{name} · {payment.MaGiaoDich}";
    }

    private static string NormalizeReason(string? value, string fallback)
    {
        var reason = (value ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(reason) ? fallback : reason;
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private void AddAuditLog(string action, string target, string detail, DateTimeOffset at)
    {
        dbContext.NhatKyHoatDongs.Add(new NhatKyHoatDong
        {
            MaNhatKy = NhatKyHoatDong.TaoMa(),
            TaiKhoanId = User.TaiKhoanId(),
            TenNguoiDung = User.DisplayName(),
            VaiTro = User.FindFirstValue(ClaimTypes.Role) ?? "Manager",
            HanhDong = Truncate(action, 200),
            DoiTuong = Truncate(target, 100),
            KetQua = KetQuaNhatKy.ThanhCong,
            ChiTiet = Truncate(detail, 1000),
            DiaChiIp = HttpContext?.Connection?.RemoteIpAddress?.ToString(),
            ThoiGian = at
        });
    }

    [HttpGet("/quan-ly/bao-cao")]
    public async Task<IActionResult> Reports(
        string? cheDo,
        int? thang,
        int? quy,
        int? nam,
        string? ky,
        string? tuNgay,
        string? denNgay,
        string? hang,
        string? tuyen,
        string? chuyen,
        string? nguonTien,
        CancellationToken cancellationToken) =>
        View(await BuildReportsAsync(cheDo, thang, quy, nam, ky, tuNgay, denNgay, hang, tuyen, chuyen, Request.Query["top"], nguonTien, cancellationToken));

    [HttpPost("/quan-ly/bao-cao")]
    [ValidateAntiForgeryToken]
    public IActionResult Reports(IFormCollection form)
    {
        var mode = NormalizeReportMode(form["cheDo"].ToString());
        return RedirectToAction(nameof(Reports), new
        {
            cheDo = mode,
            top = form["top"].ToString(),
            thang = mode == "thang" ? ParseFirstInt(form["thang"]) : null,
            quy = mode == "quy" ? ParseFirstInt(form["quy"]) : null,
            nam = mode is "thang" or "quy" or "nam" ? ParseFirstInt(form["nam"]) : null,
            ky = mode == "tuy-chon" ? NullIfWhiteSpace(form["ky"].ToString()) : null,
            tuNgay = mode == "tuy-chon" ? NullIfWhiteSpace(form["tuNgay"].ToString()) : null,
            denNgay = mode == "tuy-chon" ? NullIfWhiteSpace(form["denNgay"].ToString()) : null,
            hang = NullIfWhiteSpace(form["hang"].ToString()),
            tuyen = NullIfWhiteSpace(form["tuyen"].ToString()),
            chuyen = NullIfWhiteSpace(form["chuyen"].ToString()),
            nguonTien = NullIfWhiteSpace(form["nguonTien"].ToString())
        });
    }

    [HttpPost("/quan-ly/bao-cao/xuat")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ExportReport(IFormCollection form, CancellationToken cancellationToken)
    {
        var model = await BuildReportsAsync(
            form["cheDo"].ToString(),
            ParseFirstInt(form["thang"]),
            ParseFirstInt(form["quy"]),
            ParseFirstInt(form["nam"]),
            form["ky"].ToString(),
            form["tuNgay"].ToString(),
            form["denNgay"].ToString(),
            form["hang"].ToString(),
            form["tuyen"].ToString(),
            form["chuyen"].ToString(),
            form["top"].ToString(),
            form["nguonTien"].ToString(),
            cancellationToken);
        if (model.PeriodError is not null)
            return View("Reports", model);

        var selectedSections = form["mucXuat"]
            .Select(v => v?.Trim())
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        IReadOnlySet<string>? sections = selectedSections.Count > 0 ? selectedSections : null;
        bool HasSection(string key) => sections is null || sections.Contains(key);

        var exportedAt = DateTimeOffset.UtcNow.ToOffset(Vn);
        if (form["dinhDang"] == "xlsx")
            return File(ReportWorkbook.Create(model, sections), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"bao-cao-{exportedAt:yyyyMMddHHmm}.xlsx");
        if (form["dinhDang"].ToString() == "pdf-print")
        {
            Response.Headers.CacheControl = "no-store";
            Response.Headers.ContentDisposition = $"inline; filename=\"bao-cao-kinh-doanh-{exportedAt:yyyyMMddHHmm}.pdf\"";
            return File(BusinessReportPdf.Create(model, exportedAt, sections), "application/pdf");
        }
        if (form["dinhDang"].ToString() == "pdf")
        {
            Response.Headers.CacheControl = "no-store";
            return File(BusinessReportPdf.Create(model, exportedAt, sections), "application/pdf",
                $"bao-cao-kinh-doanh-{exportedAt:yyyyMMddHHmm}.pdf");
        }

        var sb = new StringBuilder();
        sb.AppendLine("Bao cao kinh doanh - AeroViet");
        sb.AppendLine($"Che do thong ke,{Csv(ReportModeName(model.FilterMode))}");
        sb.AppendLine($"Ky bao cao,{Csv(model.PeriodBadgeText)}");
        sb.AppendLine($"Khoang thoi gian,{Csv(model.PeriodValue)}");
        sb.AppendLine($"Hang,{Csv(model.AirlineValue)}");
        sb.AppendLine($"Tuyen,{Csv(model.RouteValue)}");
        sb.AppendLine($"Chuyen,{Csv(model.FlightValue)}");
        sb.AppendLine($"Nguon tien,{Csv(model.PaymentSourceLabel)}");
        sb.AppendLine($"Xuat luc,{Csv(DateTimeOffset.UtcNow.ToOffset(Vn).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture))}");

        if (HasSection("overview"))
        {
            sb.AppendLine();
            sb.AppendLine("Chi so,Gia tri,Ghi chu");
            foreach (var kpi in model.Kpis)
                sb.AppendLine($"{Csv(kpi.Label)},{Csv(kpi.Value)},{Csv(kpi.Meta)}");
        }

        if (HasSection("payment-source") && model.ByPaymentSource.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Phan loai theo nguon tien");
            sb.AppendLine("Nguon tien,So giao dich,Tong thu,Da hoan,Thu rong");
            foreach (var row in model.ByPaymentSource)
                sb.AppendLine($"{Csv(row.Label)},{row.Transactions},{Csv(Money.Vnd(row.GrossAmount))},{Csv(Money.Vnd(row.RefundAmount))},{Csv(Money.Vnd(row.NetAmount))}");
        }

        if (HasSection("annual-cash") && model.AnnualCash.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Thu chi 3 nam");
            sb.AppendLine("Nam,Tong thu,Chi hoan ve,Thu rong");
            foreach (var row in model.AnnualCash)
                sb.AppendLine($"{row.Year},{Csv(Money.Vnd(row.Income))},{Csv(Money.Vnd(row.Refund))},{Csv(Money.Vnd(row.Net))}");
        }

        if (HasSection("product-year"))
        {
            sb.AppendLine();
            sb.AppendLine($"Ban san pham theo quy nam {model.CurrentYear}");
            sb.AppendLine("Quy,Khoang ngay,So ve,Tong tien ban,Da hoan,Thu rong");
            foreach (var row in model.CurrentYearProductQuarters)
                sb.AppendLine($"{Csv(row.Label)},{Csv(row.DateRange)},{row.Tickets},{Csv(Money.Vnd(row.GrossAmount))},{Csv(Money.Vnd(row.RefundAmount))},{Csv(Money.Vnd(row.NetAmount))}");
            sb.AppendLine();
            sb.AppendLine($"Ban san pham theo thang nam {model.CurrentYear}");
            sb.AppendLine("Thang,Khoang ngay,So ve,Tong tien ban,Da hoan,Thu rong");
            foreach (var row in model.CurrentYearProductMonths)
                sb.AppendLine($"{Csv(row.Label)},{Csv(row.DateRange)},{row.Tickets},{Csv(Money.Vnd(row.GrossAmount))},{Csv(Money.Vnd(row.RefundAmount))},{Csv(Money.Vnd(row.NetAmount))}");
        }

        if (HasSection("product-top") && model.ByProduct.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Top san pham (tuyen bay)");
            sb.AppendLine("San pham,So ve,Tong tien ban");
            foreach (var row in model.ByProduct)
                sb.AppendLine($"{Csv(row.Label)},{row.Count},{Csv(Money.Vnd(row.Amount))}");
        }

        if (HasSection("employee") && model.ByCashier.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Doanh so theo nhan vien");
            sb.AppendLine("Nhan vien,So giao dich,Tong tien ban");
            foreach (var row in model.ByCashier)
                sb.AppendLine($"{Csv(row.Label)},{row.Count},{Csv(Money.Vnd(row.Amount))}");
        }

        if (HasSection("customer") && model.ByCustomer.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Doanh so theo khach hang");
            sb.AppendLine("Khach hang,So giao dich,Tong tien ban");
            foreach (var row in model.ByCustomer)
                sb.AppendLine($"{Csv(row.Label)},{row.Count},{Csv(Money.Vnd(row.Amount))}");
        }

        if (HasSection("promotions") && model.PromotionReports.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Bao cao hieu qua khuyen mai");
            sb.AppendLine("Ma uu dai,Ten uu dai,Hinh thuc,Luot dung,Tong giam,Doanh thu don");
            foreach (var row in model.PromotionReports)
                sb.AppendLine($"{Csv(row.Code)},{Csv(row.Name)},{Csv(row.DiscountRule)},{row.Uses},{Csv(Money.Vnd(row.TotalDiscount))},{Csv(Money.Vnd(row.TotalRevenue))}");
        }

        if (HasSection("breakdown") && model.PeriodBreakdowns.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"{Csv(model.BreakdownTitle)},Khoang ngay,Ve da xuat,Doanh thu gop,Tien da hoan,Thu rong,Ty trong");
            foreach (var row in model.PeriodBreakdowns)
                sb.AppendLine($"{Csv(row.PeriodName)},{Csv(row.DateRange)},{row.Tickets},{Csv(Money.Vnd(row.GrossAmount))},{Csv(Money.Vnd(row.RefundAmount))},{Csv(Money.Vnd(row.NetAmount))},{row.SharePercent}%");
        }

        if (HasSection("destinations"))
        {
            sb.AppendLine();
            sb.AppendLine("Dia diem noi bat");
            sb.AppendLine("Hang,Diem den,San bay,Tuyen bay den,Doanh thu gop");
            foreach (var row in model.TopDestinations)
                sb.AppendLine($"{row.Rank},{Csv(row.City)},{Csv(row.Airport)},{Csv(row.Routes)},{Csv(row.Gross)}");
        }

        if (HasSection("routes"))
        {
            sb.AppendLine();
            sb.AppendLine("Tuyen bay,Ve da xuat,Doanh thu gop,Tien da hoan,Doanh thu sau hoan");
            foreach (var row in model.Routes)
                sb.AppendLine($"{Csv(row.Route)},{Csv(row.Tickets)},{Csv(row.Gross)},{Csv(row.Refunded)},{Csv(row.Net)}");
        }

        if (HasSection("flights"))
        {
            sb.AppendLine();
            sb.AppendLine("Chuyen bay,Khoi hanh (UTC+7),Tuyen bay,Ve da xuat,Doanh thu gop,Tien da hoan,Doanh thu sau hoan");
            foreach (var row in model.Flights)
                sb.AppendLine($"{Csv(row.Flight)},{Csv(row.Departure)},{Csv(row.Route)},{Csv(row.Tickets)},{Csv(row.Gross)},{Csv(row.Refunded)},{Csv(row.Net)}");
        }

        if (HasSection("airlines"))
        {
            sb.AppendLine();
            sb.AppendLine("Hang hang khong,Doanh thu,Ty trong");
            foreach (var airline in model.Airlines)
                sb.AppendLine($"{Csv(airline.Name)},{Csv(airline.Amount)},{Csv(airline.ShareText)}");
        }

        var bytes = Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes(sb.ToString()))
            .ToArray();

        return File(bytes, "text/csv; charset=utf-8", $"bao-cao-{DateTimeOffset.UtcNow:yyyyMMddHHmm}.csv");
    }

    private static string Csv(string? value)
    {
        var text = value ?? string.Empty;
        var first = text.TrimStart().FirstOrDefault();
        if (first is '=' or '+' or '-' or '@' || text.StartsWith('\t') || text.StartsWith('\r'))
            text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    private async Task<ManagerReportsViewModel> BuildReportsAsync(
        string? modeText,
        int? monthParam,
        int? quarterParam,
        int? yearParam,
        string? periodText,
        string? startDateText,
        string? endDateText,
        string? airlineText,
        string? routeText,
        string? flightText,
        string? top,
        string? paymentSourceText,
        CancellationToken ct)
    {
        var nowVn = DateTimeOffset.UtcNow.ToOffset(Vn);
        var annual = new List<AnnualCash>();
        for (var year = nowVn.Year - 2; year <= nowVn.Year; year++)
        {
            var start = new DateTimeOffset(year, 1, 1, 0, 0, 0, Vn).ToUniversalTime();
            var end = start.AddYears(1);
            var income = await dbContext.ThanhToans.Where(p => p.DonViTienTe == "VND" && p.TrangThai == TrangThaiThanhToan.ThanhCong
                && (p.NgayHoanTat ?? p.NgayTao) >= start && (p.NgayHoanTat ?? p.NgayTao) < end).SumAsync(p => p.SoTien, ct);
            var refund = await dbContext.HoanTiens.Where(r => r.DonViTienTe == "VND" && r.ThanhToan.DonViTienTe == "VND"
                && r.TrangThai == TrangThaiHoanTien.ThanhCong && r.ThanhToan.TrangThai == TrangThaiThanhToan.ThanhCong
                && r.NgayHoanTat >= start && r.NgayHoanTat < end).SumAsync(r => r.SoTien, ct);
            annual.Add(new AnnualCash(year, income, refund));
        }
        var resolved = ResolveReportPeriod(nowVn, modeText, monthParam, quarterParam, yearParam, periodText, startDateText, endDateText);
        var from = resolved.From;
        var to = resolved.To;
        var mode = resolved.Mode;
        var selectedMonth = resolved.Month;
        var selectedQuarter = resolved.Quarter;
        var selectedYear = resolved.Year;

        var airline = IsAllValue(airlineText, AllAirlines) ? null : airlineText!.Trim();
        var route = IsAllValue(routeText, AllRoutes) ? null : routeText!.Trim();
        var flight = flightText?.Trim();
        if (string.IsNullOrEmpty(flight)) flight = null;

        var airlineNames = await dbContext.HangHangKhongS.AsNoTracking()
            .Where(x => x.DangHoatDong).OrderBy(x => x.TenHang).Select(x => x.TenHang).ToListAsync(ct);
        var routes = await dbContext.TuyenBays.AsNoTracking()
            .Include(x => x.SanBayDi).Include(x => x.SanBayDen).Where(x => x.DangKhaiThac)
            .OrderBy(x => x.SanBayDi.MaSanBay).ThenBy(x => x.SanBayDen.MaSanBay).ToListAsync(ct);

        var (trendStart, trendEnd, barBuckets, breakdownBuckets, trendTitle, trendSubtitle, breakdownTitle, breakdownSubtitle) =
            BuildReportBuckets(mode, from, to, selectedMonth, selectedQuarter, selectedYear, airline, route, flight, top);

        PhuongThucThanhToan? paymentSource = Enum.TryParse<PhuongThucThanhToan>((paymentSourceText ?? string.Empty).Trim(), true, out var parsedSource) && Enum.IsDefined(parsedSource)
            ? parsedSource
            : null;
        var paymentSourceValue = paymentSource?.ToString() ?? string.Empty;
        var paymentSourceLabel = paymentSource switch
        {
            PhuongThucThanhToan.TienMat => T("Tiền mặt tại quầy", "Cash at counter"),
            PhuongThucThanhToan.TheNganHang => T("Thẻ ngân hàng", "Bank card"),
            PhuongThucThanhToan.ChuyenKhoan => T("Chuyển khoản · VietQR", "Bank transfer · VietQR"),
            _ => T("Tất cả nguồn tiền", "All payment sources")
        };

        var report = await thongKe.LayBaoCaoAsync(from, to, resolved.PreviousFrom, trendStart,
            trendEnd, airline, route, flight, ct, paymentSource);
        var currentYearProducts = await thongKe.LayDoanhSoSanPhamNamHienHanhAsync(nowVn.Year, airline, route, flight, ct);
        var gross = report.DaThu;

        var bucketFacts = barBuckets.Select(bucket =>
        {
            var bucketGross = report.XuHuongThu
                .Where(x => x.GhiNhanLuc >= bucket.From && x.GhiNhanLuc < bucket.To)
                .Sum(x => x.SoTien);
            var bucketRefund = report.XuHuongHoan
                .Where(x => x.GhiNhanLuc >= bucket.From && x.GhiNhanLuc < bucket.To)
                .Sum(x => x.SoTien);
            var bucketTickets = report.XuHuongVe
                .Count(x => x.PhatHanhLuc >= bucket.From && x.PhatHanhLuc < bucket.To);
            return (Bucket: bucket, Gross: bucketGross, Refund: bucketRefund, Net: bucketGross - bucketRefund, Tickets: bucketTickets);
        }).ToArray();

        var maxGross = bucketFacts.Length == 0 ? 0m : bucketFacts.Max(x => x.Gross);
        var (scaleFactor, unitLabel, formatScaled) = ResolveChartScale(maxGross);
        var bars = bucketFacts.Select(item => new ManagerRevenueBar(
            item.Bucket.ShortLabel,
            formatScaled(item.Gross),
            item.Gross / scaleFactor,
            item.Bucket.IsCurrent,
            item.Bucket.FullLabel,
            item.Gross,
            item.Refund,
            item.Net,
            item.Tickets,
            item.Bucket.DrillHref)).ToArray();

        var breakdownFacts = breakdownBuckets.Select(bucket =>
        {
            var bGross = report.XuHuongThu
                .Where(x => x.GhiNhanLuc >= bucket.From && x.GhiNhanLuc < bucket.To)
                .Sum(x => x.SoTien);
            var bRefund = report.XuHuongHoan
                .Where(x => x.GhiNhanLuc >= bucket.From && x.GhiNhanLuc < bucket.To)
                .Sum(x => x.SoTien);
            var bTickets = report.XuHuongVe
                .Count(x => x.PhatHanhLuc >= bucket.From && x.PhatHanhLuc < bucket.To);
            var share = gross > 0m ? (int)Math.Round(bGross * 100m / gross, MidpointRounding.AwayFromZero) : 0;
            return new ManagerPeriodBreakdownRow(
                bucket.FullLabel,
                $"{bucket.From:dd/MM/yyyy} – {bucket.To.AddDays(-1):dd/MM/yyyy}",
                bTickets,
                bGross,
                bRefund,
                bGross - bRefund,
                share,
                bucket.IsCurrent,
                bucket.DrillHref);
        }).ToArray();

        var tones = new[] { "primary", "success", "muted", "info" };
        var airlines = report.TheoChuyen.GroupBy(x => x.Chuyen.Hang)
            .Select(group => new { Name = group.Key, Amount = group.Sum(x => x.DaThu) })
            .Where(group => group.Amount > 0).OrderByDescending(group => group.Amount).Select((group, index) =>
            {
                var share = gross > 0m ? group.Amount * 100m / gross : 0m;
                return new ManagerAirlineRevenue(
                    group.Name,
                    Money.Vnd(group.Amount),
                    T($"{PercentText(share)} tổng đã thu", $"{PercentText(share)} of total collected"),
                    (int)Math.Round(share, MidpointRounding.AwayFromZero),
                    tones[index % tones.Length],
                    share,
                    group.Amount);
            }).ToArray();

        var routeRows = report.TheoChuyen.GroupBy(x => x.Chuyen.Tuyen).OrderByDescending(group => group.Sum(x => x.ThuRong)).ThenBy(group => group.Key)
            .Select(group =>
            {
                var routeGross = group.Sum(x => x.DaThu);
                var share = gross > 0m ? (int)Math.Round(routeGross * 100m / gross, MidpointRounding.AwayFromZero) : 0;
                return FormatReportRow(group.Key, group.Sum(x => x.VeDaXuat), routeGross, group.Sum(x => x.DaHoan), false, share);
            })
            .ToList();
        if (routeRows.Count > 0) routeRows.Add(FormatReportRow(T("Tổng cộng", "Total"), report.VeDaXuat, gross, report.DaHoan, true, 100));
        var destinationLimit = top switch { "all" => int.MaxValue, "10" => 10, _ => 5 };
        var topDestinations = report.TheoChuyen
            .Where(row => row.Chuyen.MaSanBayDen != null && row.DaThu > 0)
            .GroupBy(row => new { Airport = row.Chuyen.MaSanBayDen!, City = row.Chuyen.ThanhPhoDen })
            .Select(group => new
            {
                group.Key.Airport, group.Key.City,
                Gross = group.Sum(row => row.DaThu),
                Routes = group.GroupBy(row => row.Chuyen.MaSanBayDi)
                    .OrderByDescending(route => route.Sum(row => row.DaThu)).ThenBy(route => route.Key, StringComparer.Ordinal)
                    .Select(route => $"{route.Key} → {group.Key.Airport}")
            })
            .OrderByDescending(destination => destination.Gross).ThenBy(destination => destination.Airport, StringComparer.Ordinal)
            .Take(destinationLimit)
            .Select((destination, index) => new DestinationRevenue(index + 1, destination.City ?? destination.Airport,
                destination.Airport, string.Join(", ", destination.Routes), Money.Vnd(destination.Gross)))
            .ToArray();
        var flightRows = report.TheoChuyen.Select(row => new ManagerFlightRevenue(
            row.Chuyen.SoHieu ?? T("Chưa gắn chuyến", "Unassigned flight"),
            row.Chuyen.KhoiHanh is { } date ? $"{FlightMapping.DisplayDate(date)} {FlightMapping.DisplayTime(date)}" : "—",
            row.Chuyen.Tuyen, row.VeDaXuat.ToString("N0", ViCulture), Money.Vnd(row.DaThu), Money.Vnd(row.DaHoan),
            Money.Vnd(row.ThuRong))).ToArray();

        var canceled = report.SoDatChoDaHuy;
        var bookings = report.SoDatChoTrongKy;
        var cancelRate = bookings == 0 ? 0m : canceled * 100m / bookings;
        var netMargin = gross <= 0m ? 0m : report.ThuRong * 100m / gross;
        var minYear = Math.Min(nowVn.Year - 4, selectedYear);
        var maxYear = Math.Max(nowVn.Year + 1, selectedYear);

        var allProducts = report.TheoChuyen
            .Where(x => x.DaThu > 0)
            .GroupBy(x => x.Chuyen.Tuyen)
            .Select(g => new SalesTotal(g.Key, g.Sum(x => x.DaThu), g.Sum(x => x.VeDaXuat)))
            .OrderByDescending(x => x.Amount).ThenBy(x => x.Label).ToArray();

        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        var promoBookings = await dbContext.DatVes.AsNoTracking()
            .Where(b => b.MaKhuyenMai != null && b.MaKhuyenMai != "" && b.GiamGia > 0
                && b.DonViTienTe == "VND"
                && b.ThanhToans.Any(p => p.DonViTienTe == "VND"
                    && p.TrangThai == TrangThaiThanhToan.ThanhCong
                    && (p.NgayHoanTat ?? p.NgayTao) >= fromUtc
                    && (p.NgayHoanTat ?? p.NgayTao) < toUtc))
            .Select(b => new
            {
                Code = b.MaKhuyenMai!,
                b.GiamGia,
                b.TongTien,
                Flights = b.Ves.Select(v => new
                {
                    Hang = v.ChuyenBay.HangHangKhong.TenHang,
                    Tuyen = v.ChuyenBay.TuyenBay.SanBayDi.MaSanBay + " ↔ " + v.ChuyenBay.TuyenBay.SanBayDen.MaSanBay,
                    v.ChuyenBay.SoHieu
                }).ToList()
            })
            .ToListAsync(ct);

        var filteredPromoBookings = promoBookings.Where(b =>
            (airline is null || b.Flights.Any(f => f.Hang == airline)) &&
            (route is null || b.Flights.Any(f => f.Tuyen == route)) &&
            (flight is null || b.Flights.Any(f => string.Equals(f.SoHieu, flight, StringComparison.OrdinalIgnoreCase))))
            .ToList();

        var promoCatalog = await dbContext.KhuyenMais.AsNoTracking()
            .ToDictionaryAsync(x => x.Ma, StringComparer.OrdinalIgnoreCase, ct);
        var todayVn = DateOnly.FromDateTime(nowVn.DateTime);
        var allPromotionRows = filteredPromoBookings
            .GroupBy(b => b.Code, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var code = g.Key.ToUpperInvariant();
                if (promoCatalog.TryGetValue(code, out var offer))
                {
                    var (st, tone) = offer.DaKhoa
                        ? (T("Đã khóa", "Locked"), "danger")
                        : offer.DenNgay < todayVn
                            ? (T("Đã hết hạn", "Expired"), "neutral")
                            : offer.TuNgay > todayVn
                                ? (T("Sắp diễn ra", "Scheduled"), "info")
                                : (T("Đang áp dụng", "Active"), "success");
                    var rule = offer.PhanTramGiam is > 0
                        ? T($"Giảm {offer.PhanTramGiam}% (tối đa {Money.Vnd(offer.GiamToiDa)})", $"{offer.PhanTramGiam}% off (up to {Money.Vnd(offer.GiamToiDa)})")
                        : T($"Tối đa {Money.Vnd(offer.GiamToiDa)}", $"Up to {Money.Vnd(offer.GiamToiDa)}");
                    return new PromotionReportRow(code, offer.Ten, rule, st, tone, g.Count(), g.Sum(x => x.GiamGia), g.Sum(x => x.TongTien));
                }
                if (string.Equals(code, BookingPromotion.Code, StringComparison.OrdinalIgnoreCase))
                {
                    return new PromotionReportRow(
                        code,
                        T("Ưu đãi mặc định hệ thống", "Default system offer"),
                        T($"Tối đa {Money.Vnd(BookingPromotion.MaximumDiscount)}", $"Up to {Money.Vnd(BookingPromotion.MaximumDiscount)}"),
                        T("Đang áp dụng", "Active"),
                        "success",
                        g.Count(), g.Sum(x => x.GiamGia), g.Sum(x => x.TongTien));
                }
                return new PromotionReportRow(code, T("Mã khuyến mãi", "Promo code"), "—", T("Đã ghi nhận", "Recorded"), "neutral",
                    g.Count(), g.Sum(x => x.GiamGia), g.Sum(x => x.TongTien));
            })
            .OrderByDescending(x => x.TotalDiscount)
            .ThenByDescending(x => x.Uses)
            .ThenBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new ManagerReportsViewModel
        {
            CurrentYear = currentYearProducts.Year,
            CurrentYearProductQuarters = currentYearProducts.ByQuarter,
            CurrentYearProductMonths = currentYearProducts.ByMonth,
            FilterMode = mode,
            SelectedMonth = selectedMonth,
            SelectedQuarter = selectedQuarter,
            SelectedYear = selectedYear,
            StartDateValue = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            EndDateValue = to.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            PeriodBadgeText = resolved.BadgeText,
            PeriodComparisonText = resolved.ComparisonLabel,
            MonthOptions = Enumerable.Range(1, 12)
                .Select(m => new ManagerSelectOption(m.ToString(CultureInfo.InvariantCulture), T($"Tháng {m:00}", $"Month {m:00}"), m == selectedMonth))
                .ToArray(),
            QuarterOptions = Enumerable.Range(1, 4)
                .Select(q => new ManagerSelectOption(q.ToString(CultureInfo.InvariantCulture), QuarterLabel(q), q == selectedQuarter))
                .ToArray(),
            YearOptions = Enumerable.Range(minYear, maxYear - minYear + 1)
                .Reverse()
                .Select(y => new ManagerSelectOption(y.ToString(CultureInfo.InvariantCulture), T($"Năm {y}", $"{y}"), y == selectedYear))
                .ToArray(),
            PeriodValue = from.Date == to.AddDays(-1).Date
                ? $"{from:dd/MM/yyyy}"
                : $"{from:dd/MM/yyyy} – {to.AddDays(-1):dd/MM/yyyy}",
            PeriodError = resolved.Error,
            AirlineValue = airline ?? AllAirlines,
            RouteValue = route ?? AllRoutes,
            FlightValue = flight ?? string.Empty,
            PaymentSourceValue = paymentSourceValue,
            PaymentSourceLabel = paymentSourceLabel,
            PaymentSourceOptions = new[]
            {
                new ManagerSelectOption(string.Empty, T("Tất cả nguồn tiền", "All payment sources"), paymentSource is null),
                new ManagerSelectOption(nameof(PhuongThucThanhToan.TienMat), T("Tiền mặt tại quầy", "Cash at counter"), paymentSource == PhuongThucThanhToan.TienMat),
                new ManagerSelectOption(nameof(PhuongThucThanhToan.TheNganHang), T("Thẻ ngân hàng", "Bank card"), paymentSource == PhuongThucThanhToan.TheNganHang),
                new ManagerSelectOption(nameof(PhuongThucThanhToan.ChuyenKhoan), T("Chuyển khoản · VietQR", "Bank transfer · VietQR"), paymentSource == PhuongThucThanhToan.ChuyenKhoan)
            },
            ByPaymentSource = report.ByPaymentSource,
            AirlineOptions = new[] { new ManagerSelectOption(string.Empty, T(AllAirlines, "All airlines"), airline is null) }
                .Concat(airlineNames.Select(name => new ManagerSelectOption(name, name, name == airline))).ToArray(),
            RouteOptions = new[] { new ManagerSelectOption(string.Empty, T(AllRoutes, "All routes"), route is null) }
                .Concat(routes.Select(ThongKeBUS.TenTuyen).Distinct().Select(label => new ManagerSelectOption(label, label, label == route))).ToArray(),
            TotalGrossAmount = gross,
            TotalRefundAmount = report.DaHoan,
            TotalNetAmount = report.ThuRong,
            NetMarginPercent = netMargin,
            Kpis =
            [
                new(T("Doanh thu gộp", "Gross revenue"), Money.Vnd(gross), GrowthText(gross, report.DaThuKyTruoc, resolved.ComparisonLabel),
                    gross >= report.DaThuKyTruoc ? "success" : "warning", "chart"),
                new(T("Thu ròng thực nhận", "Net revenue"), Money.Vnd(report.ThuRong),
                    T($"Đã hoàn {Money.Vnd(report.DaHoan)} ({report.SoGiaoDichHoan} GD) · Biên ròng {PercentText(netMargin)}",
                        $"Refunded {Money.Vnd(report.DaHoan)} ({report.SoGiaoDichHoan} tx) · Net margin {PercentText(netMargin)}"),
                    report.ThuRong >= 0 ? "success" : "warning", "wallet"),
                new(T("Vé đã xuất", "Tickets issued"), report.VeDaXuat.ToString("N0", ViCulture),
                    TicketGrowthText(report.VeDaXuat, report.VeDaXuatKyTruoc, resolved.ComparisonLabel),
                    report.VeDaXuat >= report.VeDaXuatKyTruoc ? "success" : "warning", "ticket"),
                new(T("Tỷ lệ hủy đặt chỗ", "Booking cancellation rate"), PercentText(cancelRate),
                    T($"{canceled} / {bookings} đặt chỗ toàn hệ thống", $"{canceled} / {bookings} bookings system-wide"),
                    cancelRate > 5m ? "warning" : "success", "x")
            ],
            TrendTitle = trendTitle,
            TrendSubtitle = $"{trendSubtitle} · {T("Đơn vị:", "Unit:")} {unitLabel}",
            ChartUnit = $"{T("Đơn vị:", "Unit:")} {unitLabel}",
            ScaleFactor = scaleFactor,
            Bars = bars,
            BreakdownTitle = breakdownTitle,
            BreakdownSubtitle = breakdownSubtitle,
            PeriodBreakdowns = breakdownFacts,
            AirlineSubtitle = T($"{resolved.BadgeText} · Tổng đã thu {Money.Vnd(gross)}", $"{resolved.BadgeText} · Total collected {Money.Vnd(gross)}"),
            Airlines = airlines,
            RoutesSubtitle = T("Thu và hoàn theo ngày ghi nhận (UTC+7) · VND", "Collections and refunds by recording date (UTC+7) · VND"),
            Routes = routeRows,
            TopDestinations = topDestinations,
            AnnualCash = annual,
            ByCustomer = report.ByCustomer.Take(destinationLimit).ToArray(),
            ByCashier = report.ByCashier.Take(destinationLimit).ToArray(),
            ByProduct = allProducts.Take(destinationLimit).ToArray(),
            ByProductTotal = allProducts.Sum(x => x.Amount),
            ByCashierTotal = report.ByCashier.Sum(x => x.Amount),
            ByCustomerTotal = report.ByCustomer.Sum(x => x.Amount),
            PromotionReports = allPromotionRows.Take(destinationLimit).ToArray(),
            TotalPromotionUses = allPromotionRows.Sum(x => x.Uses),
            TotalPromotionDiscount = allPromotionRows.Sum(x => x.TotalDiscount),
            TotalPromotionRevenue = allPromotionRows.Sum(x => x.TotalRevenue),
            DestinationLimit = destinationLimit,
            Flights = flightRows,
            Note = T("Thu và hoàn tính theo giao dịch thành công bằng VND. Đơn nhiều chặng được phân bổ theo giá và phí trên vé của từng chuyến.", "Totals use successful transactions in VND. Multi-segment bookings are allocated by the fare and fees of each flight ticket.")
        };
    }

    private sealed record ReportBucket(
        string ShortLabel,
        string FullLabel,
        DateTimeOffset From,
        DateTimeOffset To,
        bool IsCurrent,
        string? DrillHref);

    private sealed record ResolvedReportPeriod(
        string Mode,
        DateTimeOffset From,
        DateTimeOffset To,
        DateTimeOffset PreviousFrom,
        int Month,
        int Quarter,
        int Year,
        string BadgeText,
        string ComparisonLabel,
        string? Error);

    private ResolvedReportPeriod ResolveReportPeriod(
        DateTimeOffset nowVn,
        string? modeText,
        int? monthParam,
        int? quarterParam,
        int? yearParam,
        string? periodText,
        string? startDateText,
        string? endDateText)
    {
        var defaultMonthStart = new DateTimeOffset(nowVn.Year, nowVn.Month, 1, 0, 0, 0, Vn);
        var defaultQuarter = ((nowVn.Month - 1) / 3) + 1;
        var mode = NormalizeReportMode(modeText);

        // Preserve direct legacy/bookmark URLs like ?ky=12/11/2026 or ?ky=01/01/0001 when cheDo is not specified.
        if (string.IsNullOrWhiteSpace(modeText))
        {
            if (!string.IsNullOrWhiteSpace(periodText))
            {
                if (TryParsePeriod(periodText, out var parsedFrom, out var parsedTo, out var detectedMode, out var dMonth, out var dQuarter, out var dYear)
                    && parsedTo > parsedFrom)
                {
                    return BuildResolvedPeriod(detectedMode, parsedFrom, parsedTo, dMonth ?? parsedFrom.Month, dQuarter ?? (((parsedFrom.Month - 1) / 3) + 1), dYear ?? parsedFrom.Year, null);
                }

                return BuildResolvedPeriod("tuy-chon", defaultMonthStart, defaultMonthStart.AddMonths(1), nowVn.Month, defaultQuarter, nowVn.Year,
                    T("Kỳ báo cáo chưa hợp lệ. Nhập ngày, khoảng ngày, tháng (MM/yyyy), quý (Q1/2026) hoặc năm (2026).",
                        "Invalid reporting period. Enter a date, date range, month (MM/yyyy), quarter (Q1/2026) or year (2026)."));
            }

            if (!string.IsNullOrWhiteSpace(startDateText) || !string.IsNullOrWhiteSpace(endDateText))
                mode = "tuy-chon";
        }

        var year = yearParam ?? nowVn.Year;
        if (year is < 2 or > 9998)
        {
            return BuildResolvedPeriod(mode, defaultMonthStart, defaultMonthStart.AddMonths(1), nowVn.Month, defaultQuarter, nowVn.Year,
                T("Năm báo cáo không hợp lệ.", "Invalid reporting year."));
        }

        if (mode == "thang")
        {
            var month = monthParam ?? nowVn.Month;
            if (month is < 1 or > 12)
            {
                return BuildResolvedPeriod("thang", defaultMonthStart, defaultMonthStart.AddMonths(1), nowVn.Month, defaultQuarter, nowVn.Year,
                    T("Tháng báo cáo phải từ 1 đến 12.", "Reporting month must be between 1 and 12."));
            }

            var from = new DateTimeOffset(year, month, 1, 0, 0, 0, Vn);
            return BuildResolvedPeriod("thang", from, from.AddMonths(1), month, ((month - 1) / 3) + 1, year, null);
        }

        if (mode == "quy")
        {
            var quarter = quarterParam ?? defaultQuarter;
            if (quarter is < 1 or > 4)
            {
                return BuildResolvedPeriod("quy", defaultMonthStart, defaultMonthStart.AddMonths(1), nowVn.Month, defaultQuarter, nowVn.Year,
                    T("Quý báo cáo phải từ Quý 1 đến Quý 4.", "Reporting quarter must be between Q1 and Q4."));
            }

            var startMonth = (quarter - 1) * 3 + 1;
            var from = new DateTimeOffset(year, startMonth, 1, 0, 0, 0, Vn);
            return BuildResolvedPeriod("quy", from, from.AddMonths(3), startMonth, quarter, year, null);
        }

        if (mode == "nam")
        {
            var from = new DateTimeOffset(year, 1, 1, 0, 0, 0, Vn);
            return BuildResolvedPeriod("nam", from, from.AddYears(1), nowVn.Month, defaultQuarter, year, null);
        }

        // Custom range mode ("tuy-chon")
        if (TryParseDatePair(startDateText, endDateText, out var rangeFrom, out var rangeTo))
        {
            return BuildResolvedPeriod("tuy-chon", rangeFrom, rangeTo, rangeFrom.Month, ((rangeFrom.Month - 1) / 3) + 1, rangeFrom.Year, null);
        }

        if (!string.IsNullOrWhiteSpace(periodText))
        {
            if (TryParsePeriod(periodText, out var parsedFrom, out var parsedTo, out _, out var dMonth, out var dQuarter, out var dYear)
                && parsedTo > parsedFrom)
            {
                return BuildResolvedPeriod("tuy-chon", parsedFrom, parsedTo, dMonth ?? parsedFrom.Month, dQuarter ?? (((parsedFrom.Month - 1) / 3) + 1), dYear ?? parsedFrom.Year, null);
            }

            return BuildResolvedPeriod("tuy-chon", defaultMonthStart, defaultMonthStart.AddMonths(1), nowVn.Month, defaultQuarter, nowVn.Year,
                T("Kỳ báo cáo chưa hợp lệ. Nhập ngày, khoảng ngày, tháng (MM/yyyy), quý (Q1/2026) hoặc năm (2026).",
                    "Invalid reporting period. Enter a date, date range, month (MM/yyyy), quarter (Q1/2026) or year (2026)."));
        }

        return BuildResolvedPeriod("tuy-chon", defaultMonthStart, defaultMonthStart.AddMonths(1), nowVn.Month, defaultQuarter, nowVn.Year,
            string.IsNullOrWhiteSpace(startDateText) && string.IsNullOrWhiteSpace(endDateText)
                ? null
                : T("Kỳ báo cáo chưa hợp lệ. Chọn ngày bắt đầu và ngày kết thúc hợp lệ.",
                    "Invalid reporting period. Choose valid start and end dates."));
    }

    private static ResolvedReportPeriod BuildResolvedPeriod(
        string mode,
        DateTimeOffset from,
        DateTimeOffset to,
        int month,
        int quarter,
        int year,
        string? error)
    {
        var earliest = DateTimeOffset.MinValue.ToOffset(Vn);
        DateTimeOffset prevFrom;
        string badge;
        string comparison;

        switch (mode)
        {
            case "thang":
                prevFrom = from.Year > 1 || from.Month > 1 ? from.AddMonths(-1) : earliest;
                badge = T($"Tháng {month:00}/{year}", $"Month {month:00}/{year}");
                comparison = T($"Tháng {prevFrom:MM/yyyy}", $"Month {prevFrom:MM/yyyy}");
                break;
            case "quy":
                prevFrom = from.Year > 1 || from.Month > 3 ? from.AddMonths(-3) : earliest;
                var prevQuarter = ((prevFrom.Month - 1) / 3) + 1;
                badge = T($"Quý {quarter}/{year}", $"Q{quarter}/{year}");
                comparison = T($"Quý {prevQuarter}/{prevFrom.Year}", $"Q{prevQuarter}/{prevFrom.Year}");
                break;
            case "nam":
                prevFrom = from.Year > 1 ? from.AddYears(-1) : earliest;
                badge = T($"Năm {year}", $"Year {year}");
                comparison = T($"Năm {prevFrom.Year}", $"Year {prevFrom.Year}");
                break;
            default:
                var duration = to - from;
                prevFrom = from - earliest < duration ? earliest : from - duration;
                var endInclusive = to.AddDays(-1);
                badge = from.Date == endInclusive.Date
                    ? $"{from:dd/MM/yyyy}"
                    : $"{from:dd/MM/yyyy} – {endInclusive:dd/MM/yyyy}";
                comparison = T("kỳ trước", "previous period");
                break;
        }

        return new ResolvedReportPeriod(mode, from, to, prevFrom, month, quarter, year, badge, comparison, error);
    }

    private (
        DateTimeOffset TrendStart,
        DateTimeOffset TrendEnd,
        IReadOnlyList<ReportBucket> Bars,
        IReadOnlyList<ReportBucket> Breakdowns,
        string TrendTitle,
        string TrendSubtitle,
        string BreakdownTitle,
        string BreakdownSubtitle) BuildReportBuckets(
            string mode,
            DateTimeOffset from,
            DateTimeOffset to,
            int selectedMonth,
            int selectedQuarter,
            int selectedYear,
            string? airline,
            string? route,
            string? flight,
            string? top = null)
    {
        string DrillUrl(string targetMode, int? m = null, int? q = null, int? y = null, string? start = null, string? end = null) =>
            Url.Action(nameof(Reports), new
            {
                cheDo = targetMode,
                thang = m,
                quy = q,
                nam = y,
                tuNgay = start,
                denNgay = end,
                hang = airline,
                tuyen = route,
                chuyen = flight,
                top = string.IsNullOrWhiteSpace(top) ? null : top
            }) ?? "/quan-ly/bao-cao";

        if (mode == "nam")
        {
            var yearStart = new DateTimeOffset(selectedYear, 1, 1, 0, 0, 0, Vn);
            var yearEnd = yearStart.AddYears(1);
            var bars = Enumerable.Range(1, 12).Select(m =>
            {
                var mStart = new DateTimeOffset(selectedYear, m, 1, 0, 0, 0, Vn);
                return new ReportBucket(
                    $"T{m:00}",
                    T($"Tháng {m:00}/{selectedYear}", $"Month {m:00}/{selectedYear}"),
                    mStart,
                    mStart.AddMonths(1),
                    false,
                    DrillUrl("thang", m: m, y: selectedYear));
            }).ToArray();

            var quarters = Enumerable.Range(1, 4).Select(q =>
            {
                var qStart = new DateTimeOffset(selectedYear, (q - 1) * 3 + 1, 1, 0, 0, 0, Vn);
                return new ReportBucket(
                    $"Q{q}",
                    T($"Quý {q}/{selectedYear}", $"Q{q}/{selectedYear}"),
                    qStart,
                    qStart.AddMonths(3),
                    false,
                    DrillUrl("quy", q: q, y: selectedYear));
            }).ToArray();

            return (
                yearStart,
                yearEnd,
                bars,
                quarters,
                T($"Xu hướng 12 tháng năm {selectedYear}", $"12-month trend in {selectedYear}"),
                T($"Tháng 01–12/{selectedYear}", $"Jan–Dec {selectedYear}"),
                T($"Phân tích theo 4 quý năm {selectedYear}", $"Quarterly breakdown ({selectedYear})"),
                T("Nhấn vào từng quý để xem báo cáo chi tiết theo tháng", "Select a quarter to drill down by month"));
        }

        if (mode == "quy")
        {
            var yearStart = new DateTimeOffset(selectedYear, 1, 1, 0, 0, 0, Vn);
            var yearEnd = yearStart.AddYears(1);
            var bars = Enumerable.Range(1, 4).Select(q =>
            {
                var qStart = new DateTimeOffset(selectedYear, (q - 1) * 3 + 1, 1, 0, 0, 0, Vn);
                return new ReportBucket(
                    $"Q{q}",
                    T($"Quý {q}/{selectedYear}", $"Q{q}/{selectedYear}"),
                    qStart,
                    qStart.AddMonths(3),
                    q == selectedQuarter,
                    DrillUrl("quy", q: q, y: selectedYear));
            }).ToArray();

            var qFirstMonth = (selectedQuarter - 1) * 3 + 1;
            var months = Enumerable.Range(qFirstMonth, 3).Select(m =>
            {
                var mStart = new DateTimeOffset(selectedYear, m, 1, 0, 0, 0, Vn);
                return new ReportBucket(
                    $"T{m:00}",
                    T($"Tháng {m:00}/{selectedYear}", $"Month {m:00}/{selectedYear}"),
                    mStart,
                    mStart.AddMonths(1),
                    false,
                    DrillUrl("thang", m: m, y: selectedYear));
            }).ToArray();

            return (
                yearStart,
                yearEnd,
                bars,
                months,
                T($"So sánh 4 quý năm {selectedYear}", $"Quarterly comparison ({selectedYear})"),
                T($"Quý 1 – Quý 4/{selectedYear} · Đang chọn Quý {selectedQuarter}", $"Q1 – Q4/{selectedYear} · Active Q{selectedQuarter}"),
                T($"Chi tiết 3 tháng trong Quý {selectedQuarter}/{selectedYear}", $"Monthly breakdown for Q{selectedQuarter}/{selectedYear}"),
                T("Nhấn vào từng tháng để xem chi tiết theo tuần", "Select a month to view weekly details"));
        }

        if (mode == "thang")
        {
            var monthStart = new DateTimeOffset(selectedYear, selectedMonth, 1, 0, 0, 0, Vn);
            var monthEnd = monthStart.AddMonths(1);
            var trendStart = monthStart.AddMonths(-5);
            var bars = Enumerable.Range(0, 6).Select(offset =>
            {
                var mStart = trendStart.AddMonths(offset);
                return new ReportBucket(
                    $"T{mStart:MM}",
                    T($"Tháng {mStart:MM/yyyy}", $"Month {mStart:MM/yyyy}"),
                    mStart,
                    mStart.AddMonths(1),
                    mStart == monthStart,
                    DrillUrl("thang", m: mStart.Month, y: mStart.Year));
            }).ToArray();

            var daysInMonth = DateTime.DaysInMonth(selectedYear, selectedMonth);
            var weeks = new List<ReportBucket>();
            for (var startDay = 1; startDay <= daysInMonth; startDay += 7)
            {
                var endDay = Math.Min(startDay + 6, daysInMonth);
                var wStart = new DateTimeOffset(selectedYear, selectedMonth, startDay, 0, 0, 0, Vn);
                var wEnd = new DateTimeOffset(selectedYear, selectedMonth, endDay, 0, 0, 0, Vn).AddDays(1);
                weeks.Add(new ReportBucket(
                    $"Tuần {weeks.Count + 1}",
                    T($"Tuần {weeks.Count + 1} ({startDay:00}–{endDay:00}/{selectedMonth:00})", $"Week {weeks.Count + 1} ({startDay:00}–{endDay:00}/{selectedMonth:00})"),
                    wStart,
                    wEnd,
                    false,
                    DrillUrl("tuy-chon", start: wStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), end: wEnd.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));
            }

            return (
                trendStart,
                monthEnd,
                bars,
                weeks,
                T("Xu hướng 6 tháng gần nhất", "6-month revenue trend"),
                T($"{trendStart:MM/yyyy} – {monthStart:MM/yyyy}", $"{trendStart:MM/yyyy} – {monthStart:MM/yyyy}"),
                T($"Phân tích theo tuần · Tháng {selectedMonth:00}/{selectedYear}", $"Weekly breakdown · Month {selectedMonth:00}/{selectedYear}"),
                T("Tổng hợp doanh thu và vé phát hành theo từng tuần trong tháng", "Revenue and issued tickets grouped by week"));
        }

        // Custom range ("tuy-chon")
        var totalDays = Math.Max(1, (int)Math.Ceiling((to - from).TotalDays));
        if (totalDays <= 31)
        {
            var days = Enumerable.Range(0, totalDays).Select(offset =>
            {
                var dStart = from.AddDays(offset);
                return new ReportBucket(
                    dStart.ToString("dd/MM", CultureInfo.InvariantCulture),
                    dStart.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                    dStart,
                    dStart.AddDays(1),
                    totalDays == 1,
                    null);
            }).ToArray();

            return (
                from,
                to,
                days,
                days,
                T("Doanh thu theo ngày trong kỳ", "Daily revenue in period"),
                totalDays == 1
                    ? $"{from:dd/MM/yyyy}"
                    : $"{from:dd/MM/yyyy} – {to.AddDays(-1):dd/MM/yyyy} ({totalDays} ngày)",
                T("Chi tiết từng ngày trong khoảng chọn", "Daily breakdown"),
                T("Theo ngày ghi nhận giao dịch (UTC+7)", "By transaction settlement date (UTC+7)"));
        }

        var firstMonth = new DateTimeOffset(from.Year, from.Month, 1, 0, 0, 0, Vn);
        var lastInclusive = to.AddDays(-1);
        var lastMonth = new DateTimeOffset(lastInclusive.Year, lastInclusive.Month, 1, 0, 0, 0, Vn);
        var customMonths = new List<ReportBucket>();
        for (var cursor = firstMonth; cursor <= lastMonth && customMonths.Count < 24; cursor = cursor.AddMonths(1))
        {
            var sliceStart = cursor < from ? from : cursor;
            var nextMonth = cursor.AddMonths(1);
            var sliceEnd = nextMonth > to ? to : nextMonth;
            customMonths.Add(new ReportBucket(
                $"T{cursor:MM/yy}",
                T($"Tháng {cursor:MM/yyyy}", $"Month {cursor:MM/yyyy}"),
                sliceStart,
                sliceEnd,
                false,
                DrillUrl("thang", m: cursor.Month, y: cursor.Year)));
        }

        return (
            from,
            to,
            customMonths,
            customMonths,
            T("Doanh thu theo tháng trong kỳ", "Monthly revenue in period"),
            $"{from:dd/MM/yyyy} – {to.AddDays(-1):dd/MM/yyyy}",
            T("Chi tiết theo tháng trong khoảng chọn", "Monthly breakdown"),
            T("Tổng hợp các tháng nằm trong khoảng thời gian đã lọc", "Months covered by the selected range"));
    }

    private static (decimal Scale, string UnitLabel, Func<decimal, string> Format) ResolveChartScale(decimal maxGross)
    {
        if (maxGross >= 1_000_000_000m)
            return (1_000_000_000m, T("tỷ VND", "billion VND"), v => (v / 1_000_000_000m).ToString("0.##", ViCulture));
        if (maxGross >= 1_000_000m)
            return (1_000_000m, T("triệu VND", "million VND"), v => (v / 1_000_000m).ToString("0.##", ViCulture));
        if (maxGross >= 1_000m)
            return (1_000m, T("nghìn VND", "thousand VND"), v => (v / 1_000m).ToString("N0", ViCulture));
        return (1m, "VND", v => v.ToString("N0", ViCulture));
    }

    private static string NormalizeReportMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "quy" or "quarter" => "quy",
        "nam" or "year" => "nam",
        "tuy-chon" or "custom" => "tuy-chon",
        _ => "thang"
    };

    private static string ReportModeName(string mode) => mode switch
    {
        "quy" => T("Theo quý", "Quarterly"),
        "nam" => T("Theo năm", "Yearly"),
        "tuy-chon" => T("Khoảng ngày tùy chọn", "Custom range"),
        _ => T("Theo tháng", "Monthly")
    };

    private static string QuarterLabel(int quarter) => quarter switch
    {
        1 => T("Quý 1 (Tháng 1–3)", "Q1 (Jan–Mar)"),
        2 => T("Quý 2 (Tháng 4–6)", "Q2 (Apr–Jun)"),
        3 => T("Quý 3 (Tháng 7–9)", "Q3 (Jul–Sep)"),
        _ => T("Quý 4 (Tháng 10–12)", "Q4 (Oct–Dec)")
    };

    private static int? ParseFirstInt(StringValues values)
    {
        foreach (var item in values)
        {
            if (int.TryParse(item?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }
        return null;
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool TryParseDatePair(string? startText, string? endText, out DateTimeOffset from, out DateTimeOffset toExclusive)
    {
        from = default;
        toExclusive = default;
        if (string.IsNullOrWhiteSpace(startText) && string.IsNullOrWhiteSpace(endText))
            return false;

        var firstText = string.IsNullOrWhiteSpace(startText) ? endText! : startText!;
        var secondText = string.IsNullOrWhiteSpace(endText) ? firstText : endText!;
        if (!TryParseAnyDate(firstText, out var startDate) || !TryParseAnyDate(secondText, out var endDate))
            return false;

        if (endDate < startDate)
            (startDate, endDate) = (endDate, startDate);

        if (startDate.Year <= 1 || endDate.Year >= 9999)
            return false;

        from = new DateTimeOffset(startDate.ToDateTime(TimeOnly.MinValue), Vn);
        toExclusive = new DateTimeOffset(endDate.ToDateTime(TimeOnly.MinValue), Vn).AddDays(1);
        return true;
    }

    private static bool TryParseAnyDate(string? value, out DateOnly date)
    {
        date = default;
        var text = (value ?? string.Empty).Trim();
        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
            || FlightMapping.TryParseDate(text, out date);
    }

    private static ManagerRouteRevenue FormatReportRow(string route, int tickets, decimal gross, decimal refunded, bool isTotal = false, int sharePercent = 0) =>
        new(route, tickets.ToString("N0", ViCulture), Money.Vnd(gross), Money.Vnd(refunded), Money.Vnd(gross - refunded), isTotal, sharePercent);

    private static bool IsAllValue(string? value, string allText) =>
        string.IsNullOrWhiteSpace(value)
        || string.Equals(value.Trim(), allText, StringComparison.OrdinalIgnoreCase)
        || value.Contains(AllText, StringComparison.OrdinalIgnoreCase);

    private static string GrowthText(decimal current, decimal previous, string comparisonLabel)
    {
        if (previous <= 0)
        {
            return current > 0
                ? T($"Phát sinh mới · {comparisonLabel}: 0 ₫", $"New revenue · {comparisonLabel}: 0 ₫")
                : T("Chưa có doanh thu trong kỳ", "No revenue during this period");
        }

        var percent = (current - previous) * 100m / previous;
        return T($"{(percent >= 0 ? "↑" : "↓")} {Math.Abs(percent).ToString("0.#", ViCulture)}% so với {comparisonLabel}",
            $"{(percent >= 0 ? "↑" : "↓")} {Math.Abs(percent).ToString("0.#", ViCulture)}% vs {comparisonLabel}");
    }

    private static string TicketGrowthText(int current, int previous, string comparisonLabel)
    {
        if (previous <= 0)
        {
            return T($"{comparisonLabel}: {previous} vé", $"{comparisonLabel}: {previous} tickets");
        }

        var percent = (current - previous) * 100m / previous;
        return T($"{(percent >= 0 ? "↑" : "↓")} {Math.Abs(percent).ToString("0.#", ViCulture)}% · {comparisonLabel}: {previous:N0} vé",
            $"{(percent >= 0 ? "↑" : "↓")} {Math.Abs(percent).ToString("0.#", ViCulture)}% · {comparisonLabel}: {previous:N0} tickets");
    }

    private static bool TryParsePeriod(
        string? value,
        out DateTimeOffset from,
        out DateTimeOffset toExclusive,
        out string mode,
        out int? monthOut,
        out int? quarterOut,
        out int? yearOut)
    {
        from = default;
        toExclusive = default;
        mode = "tuy-chon";
        monthOut = null;
        quarterOut = null;
        yearOut = null;

        var text = (value ?? string.Empty).Trim();
        if (text.Length is 0 or > 42)
        {
            return false;
        }

        var dateMatches = Regex.Matches(text, @"\d{1,2}/\d{1,2}/\d{4}");
        if (dateMatches.Count is 1 or 2)
        {
            var first = dateMatches[0].Value;
            if (!FlightMapping.TryParseDate(first, out var startDate))
            {
                return false;
            }

            var endDate = startDate;
            if (dateMatches.Count >= 2 && !FlightMapping.TryParseDate(dateMatches[1].Value, out endDate))
            {
                return false;
            }

            if (endDate < startDate)
            {
                (startDate, endDate) = (endDate, startDate);
            }
            if (startDate.Year <= 1 || endDate.Year >= 9999) return false;

            from = new DateTimeOffset(startDate.ToDateTime(TimeOnly.MinValue), Vn);
            toExclusive = new DateTimeOffset(endDate.ToDateTime(TimeOnly.MinValue), Vn).AddDays(1);
            mode = "tuy-chon";
            return true;
        }

        var quarterFirst = Regex.Match(text, @"^(?:q|qu[ýy])\s*(?<q>[1-4])\s*[-/]\s*(?<year>\d{4})$", RegexOptions.IgnoreCase);
        var quarterLast = Regex.Match(text, @"^(?<year>\d{4})\s*[-/]\s*(?:q|qu[ýy])\s*(?<q>[1-4])$", RegexOptions.IgnoreCase);
        var qMatch = quarterFirst.Success ? quarterFirst : quarterLast;
        if (qMatch.Success
            && int.TryParse(qMatch.Groups["year"].Value, out var qYear)
            && qYear is >= 2 and <= 9998
            && int.TryParse(qMatch.Groups["q"].Value, out var quarter))
        {
            from = new DateTimeOffset(qYear, (quarter - 1) * 3 + 1, 1, 0, 0, 0, Vn);
            toExclusive = from.AddMonths(3);
            mode = "quy";
            quarterOut = quarter;
            yearOut = qYear;
            return true;
        }

        var yearMonth = Regex.Match(text, @"^(?<year>\d{4})[-/](?<month>\d{1,2})$");
        var monthYear = Regex.Match(text, @"^(?<month>\d{1,2})/(?<year>\d{4})$");
        var match = yearMonth.Success ? yearMonth : monthYear;
        if (match.Success
            && int.TryParse(match.Groups["year"].Value, out var year)
            && year is >= 2 and <= 9998
            && int.TryParse(match.Groups["month"].Value, out var month)
            && month is >= 1 and <= 12)
        {
            from = new DateTimeOffset(year, month, 1, 0, 0, 0, Vn);
            toExclusive = from.AddMonths(1);
            mode = "thang";
            monthOut = month;
            yearOut = year;
            return true;
        }

        if (Regex.IsMatch(text, @"^\d{4}$")
            && int.TryParse(text, out var onlyYear)
            && onlyYear is >= 2 and <= 9998)
        {
            from = new DateTimeOffset(onlyYear, 1, 1, 0, 0, 0, Vn);
            toExclusive = from.AddYears(1);
            mode = "nam";
            yearOut = onlyYear;
            return true;
        }

        return false;
    }

    private static ManagerCancelFlightDialogViewModel BuildCancelDialog(ChuyenBayDTO flight, string dateText) => new()
    {
        Title = $"Xác nhận hủy chuyến {flight.SoHieu}?",
        Subtitle = $"Lịch bay & tồn chỗ / {flight.SoHieu} · {ChuyenBayBUS.HienThiTrangThai(ParseStatus(flight.TrangThai))}",
        FlightValue = $"{flight.SoHieu} · {FlightMapping.AirlineNameFor(flight.SoHieu)} · " +
                      $"{flight.MaSanBayDi} → {flight.MaSanBayDen}",
        DepartureValue = $"{FlightMapping.DisplayDate(flight.GioKhoiHanh)} · {FlightMapping.DisplayTime(flight.GioKhoiHanh)} (UTC+7)",
        SeatsValue = $"{flight.SoGheDaBan} / {flight.SoGheDangGiu}",
        ImpactTitle = $"Ảnh hưởng đến hành khách trên {flight.SoGheDaBan} ghế đã bán",
        MessageValue = $"Chuyến {flight.SoHieu} ngày {FlightMapping.DisplayDate(flight.GioKhoiHanh)} đã bị hủy. AeroViet sẽ hỗ trợ phương án cho đặt chỗ bị ảnh hưởng.",
        CancelHref = $"/quan-ly/lich-bay?ngay={Uri.EscapeDataString(dateText)}&chon={flight.Id}"
    };

    private static ManagerPriceDialogViewModel BuildPriceDialog(ChuyenBayDTO flight, string dateText)
    {
        var next = decimal.Round(flight.GiaCoBan * 1.1m, 0, MidpointRounding.AwayFromZero);
        var delta = next - flight.GiaCoBan;
        var percent = flight.GiaCoBan == 0 ? 0 : decimal.Round(delta / flight.GiaCoBan * 100, 0);

        return new ManagerPriceDialogViewModel
        {
            Subtitle = $"{flight.SoHieu} · {flight.MaSanBayDi} → {flight.MaSanBayDen} · " +
                       $"{dateText} · {FlightMapping.DisplayTime(flight.GioKhoiHanh)} (UTC+7)",
            CurrentValue = Money.Vnd(flight.GiaCoBan),
            NewValue = Money.Vnd(next),
            NewAmount = next,
            DeltaValue = $"+{Money.Vnd(delta)} / khách (+{percent}%)",
            CancelHref = $"/quan-ly/lich-bay?ngay={Uri.EscapeDataString(dateText)}&chon={flight.Id}"
        };
    }

    private static IReadOnlyList<ManagerSelectOption> BuildRouteOptions(
        IReadOnlyList<TuyenBayDTO> routes,
        int? routeId) =>
        new[] { new ManagerSelectOption(string.Empty, AllText, routeId is null) }
            .Concat(routes.Select(route => new ManagerSelectOption(
                $"{route.SanBayDi.MaSanBay}-{route.SanBayDen.MaSanBay}",
                $"{route.SanBayDi.MaSanBay} → {route.SanBayDen.MaSanBay}",
                route.Id == routeId)))
            .ToArray();

    private static IReadOnlyList<ManagerSelectOption> BuildStatusOptions(string? status)
    {
        var current = string.IsNullOrWhiteSpace(status) ? AllText : status;
        return new[] { new ManagerSelectOption(string.Empty, AllText, current == AllText) }
            .Concat(StatusChoices.Select(item => new ManagerSelectOption(item, item, item == current)))
            .ToArray();
    }

    private static string NormalizeScheduleTimeSlot(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "00-06" => "00-06",
        "06-12" => "06-12",
        "12-18" => "12-18",
        "18-24" => "18-24",
        _ => string.Empty
    };

    private static bool MatchesScheduleTimeSlot(int hour, string slot) => slot switch
    {
        "00-06" => hour is >= 0 and < 6,
        "06-12" => hour is >= 6 and < 12,
        "12-18" => hour is >= 12 and < 18,
        "18-24" => hour is >= 18 and <= 23,
        _ => true
    };

    private static IReadOnlyList<ManagerSelectOption> BuildScheduleTimeOptions(string selected) =>
    [
        new(string.Empty, T("Tất cả khung giờ", "All time slots"), string.IsNullOrEmpty(selected)),
        new("00-06", T("Đêm / Sáng sớm (00:00–05:59)", "Early morning (00:00–05:59)"), selected == "00-06"),
        new("06-12", T("Buổi sáng (06:00–11:59)", "Morning (06:00–11:59)"), selected == "06-12"),
        new("12-18", T("Buổi chiều (12:00–17:59)", "Afternoon (12:00–17:59)"), selected == "12-18"),
        new("18-24", T("Buổi tối (18:00–23:59)", "Evening (18:00–23:59)"), selected == "18-24")
    ];

    private static int? ResolveRouteId(IReadOnlyList<TuyenBayDTO> routes, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value == AllText)
        {
            return null;
        }

        var normalized = value
            .Replace("→", "-", StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();

        return routes.FirstOrDefault(route =>
                $"{route.SanBayDi.MaSanBay}-{route.SanBayDen.MaSanBay}" == normalized)?.Id
            ?? routes.FirstOrDefault(route =>
                normalized.Contains(route.SanBayDi.MaSanBay, StringComparison.Ordinal)
                && normalized.Contains(route.SanBayDen.MaSanBay, StringComparison.Ordinal))?.Id;
    }

    private static bool TryParseTimeRange(string? value, out TimeSpan start, out TimeSpan end)
    {
        start = default;
        end = default;

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var parts = value.Split(['/', '-', '–', '→'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 2)
        {
            return false;
        }

        return TimeSpan.TryParse(parts[0], CultureInfo.InvariantCulture, out start)
            && TimeSpan.TryParse(parts[1], CultureInfo.InvariantCulture, out end)
            && start >= TimeSpan.Zero && start < TimeSpan.FromDays(1)
            && end >= TimeSpan.Zero && end < TimeSpan.FromDays(1);
    }

    private static AirlineTicketing.Domain.TrangThaiChuyenBay ParseStatus(string value) =>
        Enum.TryParse<AirlineTicketing.Domain.TrangThaiChuyenBay>(value, ignoreCase: true, out var status)
            ? status
            : value.Trim().ToLowerInvariant() switch
            {
                "mở bán" or "đang mở bán" => AirlineTicketing.Domain.TrangThaiChuyenBay.DuKien,
                "đang bay" => AirlineTicketing.Domain.TrangThaiChuyenBay.DangBay,
                "hoàn tất" => AirlineTicketing.Domain.TrangThaiChuyenBay.HoanTat,
                "đã hủy" or "hủy" => AirlineTicketing.Domain.TrangThaiChuyenBay.BiHuy,
                _ => AirlineTicketing.Domain.TrangThaiChuyenBay.DuKien
            };

    private static string StatusTone(string status) => ParseStatus(status) switch
    {
        AirlineTicketing.Domain.TrangThaiChuyenBay.DuKien => "success",
        AirlineTicketing.Domain.TrangThaiChuyenBay.DangBay => "info",
        AirlineTicketing.Domain.TrangThaiChuyenBay.HoanTat => "neutral",
        _ => "warning"
    };

    private static int ParseInt(string? value) =>
        int.TryParse(value, out var parsed) ? parsed : 0;

    private static decimal ParseMoney(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0;
        }

        var digits = new string(value.Where(char.IsDigit).ToArray());
        return decimal.TryParse(digits, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
            ? amount
            : 0;
    }
}
