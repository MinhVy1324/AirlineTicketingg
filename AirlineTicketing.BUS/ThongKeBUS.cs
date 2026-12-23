using System.Data;
using AirlineTicketing.DAL;
using AirlineTicketing.Domain;
using AirlineTicketing.DTO;
using Microsoft.EntityFrameworkCore;

namespace AirlineTicketing.BUS;

public sealed class ThongKeBUS(AppDbContext db)
{
    public const string DonViBaoCao = "VND";

    public async Task<BaoCaoDoanhThuDTO> LayBaoCaoAsync(DateTimeOffset tuLuc, DateTimeOffset denLuc,
        DateTimeOffset tuLucKyTruoc, DateTimeOffset tuLucXuHuong, DateTimeOffset denLucXuHuong,
        string? hang, string? tuyen, string? soHieu, CancellationToken ct)
    {
        var start = tuLuc.ToUniversalTime();
        var end = denLuc.ToUniversalTime();
        var previous = tuLucKyTruoc.ToUniversalTime();
        var trendStart = tuLucXuHuong.ToUniversalTime();
        var trendEnd = denLucXuHuong.ToUniversalTime();
        var paymentStart = previous < trendStart ? previous : trendStart;
        var paymentEnd = end > trendEnd ? end : trendEnd;
        bool Matches(ChuyenBaoCao flight) =>
            (hang is null || flight.Hang == hang) &&
            (tuyen is null || flight.Tuyen == tuyen) &&
            (soHieu is null || string.Equals(flight.SoHieu, soHieu, StringComparison.OrdinalIgnoreCase));

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var payments = await db.ThanhToans.AsNoTracking().AsSplitQuery()
            .Include(p => p.DatVe).ThenInclude(b => b.Ves).ThenInclude(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDi)
            .Include(p => p.DatVe).ThenInclude(b => b.Ves).ThenInclude(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDen)
            .Include(p => p.DatVe).ThenInclude(b => b.Ves).ThenInclude(v => v.ChuyenBay).ThenInclude(f => f.HangHangKhong)
            .Where(p => p.DonViTienTe == DonViBaoCao && p.TrangThai == TrangThaiThanhToan.ThanhCong
                && (p.NgayHoanTat ?? p.NgayTao) >= paymentStart && (p.NgayHoanTat ?? p.NgayTao) < paymentEnd)
            .ToListAsync(ct);
        var collections = payments.SelectMany(p => Allocate(p.Id, p.DatVe, p.NgayHoanTat ?? p.NgayTao, p.SoTien))
            .Where(p => Matches(p.Chuyen)).ToArray();

        var refunds = await db.HoanTiens.AsNoTracking().AsSplitQuery()
            .Include(r => r.ThanhToan).ThenInclude(p => p.DatVe).ThenInclude(b => b.Ves).ThenInclude(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDi)
            .Include(r => r.ThanhToan).ThenInclude(p => p.DatVe).ThenInclude(b => b.Ves).ThenInclude(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDen)
            .Include(r => r.ThanhToan).ThenInclude(p => p.DatVe).ThenInclude(b => b.Ves).ThenInclude(v => v.ChuyenBay).ThenInclude(f => f.HangHangKhong)
            .Where(r => r.DonViTienTe == DonViBaoCao && r.ThanhToan.DonViTienTe == DonViBaoCao
                && r.ThanhToan.TrangThai == TrangThaiThanhToan.ThanhCong
                && r.TrangThai == TrangThaiHoanTien.ThanhCong && r.NgayHoanTat >= start && r.NgayHoanTat < end)
            .ToListAsync(ct);
        var returns = refunds.SelectMany(r => Allocate(r.Id, r.ThanhToan.DatVe, r.NgayHoanTat!.Value, r.SoTien))
            .Where(r => Matches(r.Chuyen)).ToArray();

        var issued = await db.Ves.AsNoTracking()
            .Include(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDi)
            .Include(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDen)
            .Include(v => v.ChuyenBay).ThenInclude(f => f.HangHangKhong)
            .Where(v => v.NgayPhatHanh >= previous && v.NgayPhatHanh < end)
            .ToListAsync(ct);
        var ticketFacts = issued.Select(v => (When: v.NgayPhatHanh!.Value, Flight: Flight(v.ChuyenBay)))
            .Where(v => Matches(v.Flight)).ToArray();

        var bookingCounts = await db.DatVes.AsNoTracking().Where(b => b.NgayDat >= start && b.NgayDat < end)
            .GroupBy(b => b.TrangThai).Select(status => new { Status = status.Key, Count = status.Count() }).ToListAsync(ct);
        await transaction.CommitAsync(ct);

        var activity = collections.Where(p => p.GhiNhanLuc >= start && p.GhiNhanLuc < end)
            .Select(p => new DoanhThuTheoChuyen(p.Chuyen, 0, p.SoTien, 0))
            .Concat(returns.Select(r => new DoanhThuTheoChuyen(r.Chuyen, 0, 0, r.SoTien)))
            .Concat(ticketFacts.Where(v => v.When >= start).Select(v => new DoanhThuTheoChuyen(v.Flight, 1, 0, 0)));
        var byFlight = activity.GroupBy(row => row.Chuyen)
            .Select(group => new DoanhThuTheoChuyen(group.Key, group.Sum(x => x.VeDaXuat), group.Sum(x => x.DaThu), group.Sum(x => x.DaHoan)))
            .OrderBy(row => row.Chuyen.KhoiHanh).ThenBy(row => row.Chuyen.Id).ToArray();
        return new BaoCaoDoanhThuDTO(byFlight,
            collections.Where(p => p.GhiNhanLuc >= trendStart && p.GhiNhanLuc < trendEnd).ToArray(),
            collections.Where(p => p.GhiNhanLuc >= previous && p.GhiNhanLuc < start).Sum(p => p.SoTien),
            ticketFacts.Count(v => v.When < start),
            bookingCounts.Sum(x => x.Count),
            bookingCounts.Where(x => x.Status is TrangThaiDatVe.DaHuy or TrangThaiDatVe.HetHan).Sum(x => x.Count),
            returns.Select(r => r.Id).Distinct().Count());
    }

    public async Task<PeriodicMatrixReportDTO> LayBaoCaoMaTranTheoKyAsync(
        int nam,
        string dimension,
        string granularity,
        int limit,
        string? hang,
        string? tuyen,
        string? soHieu,
        PhuongThucThanhToan? phuongThuc,
        CancellationToken ct)
    {
        var vn = TimeSpan.FromHours(7);
        var dim = dimension?.Trim().ToLowerInvariant() switch
        {
            "tuyen" or "route" => "tuyen",
            "diem-den" or "destination" => "diem-den",
            _ => "hang"
        };
        var gran = granularity?.Trim().ToLowerInvariant() switch
        {
            "thang" or "month" => "thang",
            "nam" or "year" => "nam",
            _ => "quy"
        };
        var effectiveLimit = limit <= 0 ? 10 : limit;

        var columnDefs = new List<(string Key, string Label, DateTimeOffset FromVn, DateTimeOffset ToVn)>();
        if (gran == "nam")
        {
            for (var y = nam - 2; y <= nam; y++)
            {
                var yStart = new DateTimeOffset(y, 1, 1, 0, 0, 0, vn);
                columnDefs.Add((y.ToString(), y.ToString(), yStart, yStart.AddYears(1)));
            }
        }
        else if (gran == "thang")
        {
            for (var m = 1; m <= 12; m++)
            {
                var mStart = new DateTimeOffset(nam, m, 1, 0, 0, 0, vn);
                columnDefs.Add(($"T{m:00}", $"T{m}", mStart, mStart.AddMonths(1)));
            }
        }
        else
        {
            for (var q = 1; q <= 4; q++)
            {
                var qStart = new DateTimeOffset(nam, (q - 1) * 3 + 1, 1, 0, 0, 0, vn);
                columnDefs.Add(($"Q{q}", $"Quý {q}", qStart, qStart.AddMonths(3)));
            }
        }

        var startUtc = columnDefs[0].FromVn.ToUniversalTime();
        var endUtc = columnDefs[^1].ToVn.ToUniversalTime();
        var colCount = columnDefs.Count;

        bool Matches(string fHang, string fTuyen, string? fSoHieu) =>
            (hang is null || fHang == hang) &&
            (tuyen is null || fTuyen == tuyen) &&
            (soHieu is null || string.Equals(fSoHieu, soHieu, StringComparison.OrdinalIgnoreCase));

        string GroupKey(string fHang, string fTuyen, string? destCode, string? destCity) => dim switch
        {
            "tuyen" => fTuyen,
            "diem-den" => $"{destCity ?? destCode ?? "Khác"} ({destCode ?? "N/A"})",
            _ => fHang
        };

        int BucketIndex(DateTimeOffset utcAt)
        {
            for (var i = 0; i < colCount; i++)
            {
                var fromU = columnDefs[i].FromVn.ToUniversalTime();
                var toU = columnDefs[i].ToVn.ToUniversalTime();
                if (utcAt >= fromU && utcAt < toU) return i;
            }
            return -1;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        var payQuery = db.ThanhToans.AsNoTracking()
            .Where(p => p.DonViTienTe == DonViBaoCao && p.TrangThai == TrangThaiThanhToan.ThanhCong
                && (p.NgayHoanTat ?? p.NgayTao) >= startUtc && (p.NgayHoanTat ?? p.NgayTao) < endUtc);
        if (phuongThuc.HasValue)
        {
            var m = phuongThuc.Value;
            payQuery = payQuery.Where(p => p.PhuongThuc == m);
        }

        var paymentRows = await payQuery
            .Select(p => new
            {
                At = p.NgayHoanTat ?? p.NgayTao,
                p.SoTien,
                Legs = p.DatVe.Ves
                    .OrderBy(v => v.Id)
                    .Select(v => new
                    {
                        v.ChuyenBayId,
                        Weight = v.GiaVe + v.ThuePhi + v.PhiDichVu + v.PhiHanhLy + v.PhiChoNgoi,
                        SoHieu = v.ChuyenBay.SoHieu,
                        Hang = v.ChuyenBay.HangHangKhong.TenHang,
                        MaDi = v.ChuyenBay.TuyenBay.SanBayDi.MaSanBay,
                        MaDen = v.ChuyenBay.TuyenBay.SanBayDen.MaSanBay,
                        CityDen = v.ChuyenBay.TuyenBay.SanBayDen.ThanhPho
                    }).ToList()
            })
            .ToListAsync(ct);

        var refundQuery = db.HoanTiens.AsNoTracking()
            .Where(r => r.DonViTienTe == DonViBaoCao && r.ThanhToan.DonViTienTe == DonViBaoCao
                && r.ThanhToan.TrangThai == TrangThaiThanhToan.ThanhCong
                && r.TrangThai == TrangThaiHoanTien.ThanhCong
                && r.NgayHoanTat >= startUtc && r.NgayHoanTat < endUtc);
        if (phuongThuc.HasValue)
        {
            var m = phuongThuc.Value;
            refundQuery = refundQuery.Where(r => r.ThanhToan.PhuongThuc == m);
        }

        var refundRows = await refundQuery
            .Select(r => new
            {
                At = r.NgayHoanTat!.Value,
                r.SoTien,
                Legs = r.ThanhToan.DatVe.Ves
                    .OrderBy(v => v.Id)
                    .Select(v => new
                    {
                        v.ChuyenBayId,
                        Weight = v.GiaVe + v.ThuePhi + v.PhiDichVu + v.PhiHanhLy + v.PhiChoNgoi,
                        SoHieu = v.ChuyenBay.SoHieu,
                        Hang = v.ChuyenBay.HangHangKhong.TenHang,
                        MaDi = v.ChuyenBay.TuyenBay.SanBayDi.MaSanBay,
                        MaDen = v.ChuyenBay.TuyenBay.SanBayDen.MaSanBay,
                        CityDen = v.ChuyenBay.TuyenBay.SanBayDen.ThanhPho
                    }).ToList()
            })
            .ToListAsync(ct);

        var ticketQuery = db.Ves.AsNoTracking()
            .Where(v => v.NgayPhatHanh >= startUtc && v.NgayPhatHanh < endUtc);
        if (phuongThuc.HasValue)
        {
            var m = phuongThuc.Value;
            ticketQuery = ticketQuery.Where(v => v.DatVe.ThanhToans.Any(p => p.TrangThai == TrangThaiThanhToan.ThanhCong && p.PhuongThuc == m));
        }

        var ticketRows = await ticketQuery
            .Select(v => new
            {
                At = v.NgayPhatHanh!.Value,
                SoHieu = v.ChuyenBay.SoHieu,
                Hang = v.ChuyenBay.HangHangKhong.TenHang,
                MaDi = v.ChuyenBay.TuyenBay.SanBayDi.MaSanBay,
                MaDen = v.ChuyenBay.TuyenBay.SanBayDen.MaSanBay,
                CityDen = v.ChuyenBay.TuyenBay.SanBayDen.ThanhPho
            })
            .ToListAsync(ct);

        await transaction.CommitAsync(ct);

        var matrix = new Dictionary<string, (decimal[] Gross, decimal[] Refund, int[] Tickets, string? SubLabel)>(StringComparer.Ordinal);
        (decimal[] Gross, decimal[] Refund, int[] Tickets, string? SubLabel) EnsureEntry(string key, string? sub)
        {
            if (!matrix.TryGetValue(key, out var entry))
            {
                entry = (new decimal[colCount], new decimal[colCount], new int[colCount], sub);
                matrix[key] = entry;
            }
            return entry;
        }

        var colGross = new decimal[colCount];
        var colRefund = new decimal[colCount];
        var colTickets = new int[colCount];

        void AddAllocated(DateTimeOffset at, decimal amount, IReadOnlyList<(int ChuyenBayId, decimal Weight, string SoHieu, string Hang, string MaDi, string MaDen, string CityDen)> legs, bool isRefund)
        {
            var idx = BucketIndex(at);
            if (idx < 0) return;

            var grouped = legs.GroupBy(x => x.ChuyenBayId).ToArray();
            if (grouped.Length == 0)
            {
                if (!Matches("Khác", "Khác", null)) return;
                var entry = EnsureEntry("Khác", null);
                if (isRefund) { entry.Refund[idx] += amount; colRefund[idx] += amount; }
                else { entry.Gross[idx] += amount; colGross[idx] += amount; }
                return;
            }

            var weights = grouped.Select(g => g.Sum(x => x.Weight)).ToArray();
            var totalWeight = weights.Sum();
            var remaining = amount;
            for (var i = 0; i < grouped.Length; i++)
            {
                var part = i == grouped.Length - 1
                    ? remaining
                    : decimal.Round(totalWeight > 0 ? amount * weights[i] / totalWeight : amount / grouped.Length, 2, MidpointRounding.AwayFromZero);
                remaining -= part;

                var rep = grouped[i].First();
                var fTuyen = $"{rep.MaDi} ↔ {rep.MaDen}";
                var fHang = string.IsNullOrWhiteSpace(rep.Hang) ? "Khác" : rep.Hang;
                if (!Matches(fHang, fTuyen, rep.SoHieu)) continue;

                var key = GroupKey(fHang, fTuyen, rep.MaDen, rep.CityDen);
                var sub = dim == "diem-den" ? $"{rep.MaDen}" : null;
                var entry = EnsureEntry(key, sub);
                if (isRefund) { entry.Refund[idx] += part; colRefund[idx] += part; }
                else { entry.Gross[idx] += part; colGross[idx] += part; }
            }
        }

        foreach (var p in paymentRows)
        {
            AddAllocated(p.At, p.SoTien,
                p.Legs.Select(l => (l.ChuyenBayId, l.Weight, l.SoHieu, l.Hang, l.MaDi, l.MaDen, l.CityDen)).ToArray(),
                isRefund: false);
        }

        foreach (var r in refundRows)
        {
            AddAllocated(r.At, r.SoTien,
                r.Legs.Select(l => (l.ChuyenBayId, l.Weight, l.SoHieu, l.Hang, l.MaDi, l.MaDen, l.CityDen)).ToArray(),
                isRefund: true);
        }

        foreach (var t in ticketRows)
        {
            var idx = BucketIndex(t.At);
            if (idx < 0) continue;
            var fTuyen = $"{t.MaDi} ↔ {t.MaDen}";
            var fHang = string.IsNullOrWhiteSpace(t.Hang) ? "Khác" : t.Hang;
            if (!Matches(fHang, fTuyen, t.SoHieu)) continue;
            var key = GroupKey(fHang, fTuyen, t.MaDen, t.CityDen);
            var sub = dim == "diem-den" ? $"{t.MaDen}" : null;
            var entry = EnsureEntry(key, sub);
            entry.Tickets[idx] += 1;
            colTickets[idx] += 1;
        }

        var allRows = matrix
            .Select(kv =>
            {
                var grossArr = kv.Value.Gross;
                var refundArr = kv.Value.Refund;
                var netArr = new decimal[colCount];
                for (var i = 0; i < colCount; i++) netArr[i] = grossArr[i] - refundArr[i];
                var tGross = grossArr.Sum();
                var tRefund = refundArr.Sum();
                var tNet = tGross - tRefund;
                var tTickets = kv.Value.Tickets.Sum();
                return new PeriodicMatrixRow(
                    kv.Key,
                    kv.Value.SubLabel,
                    tTickets,
                    grossArr,
                    netArr,
                    kv.Value.Tickets,
                    tGross,
                    tRefund,
                    tNet);
            })
            .Where(r => r.TotalGross > 0 || r.TotalTickets > 0 || r.TotalRefund > 0)
            .OrderByDescending(r => r.TotalGross)
            .ThenBy(r => r.Name, StringComparer.Ordinal)
            .ToArray();

        var top5Overall = allRows.Take(5).ToArray();
        var topSeriesNames = top5Overall.Select(r => r.Name).ToArray();
        var colorMap = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < topSeriesNames.Length; i++) colorMap[topSeriesNames[i]] = i;

        var clusters = new List<PeriodicCluster>(colCount);
        for (var c = 0; c < colCount; c++)
        {
            var colIdx = c;
            var topInCol = allRows
                .Where(r => r.PeriodGross[colIdx] > 0 || r.PeriodTickets[colIdx] > 0)
                .OrderByDescending(r => r.PeriodGross[colIdx])
                .ThenBy(r => r.Name, StringComparer.Ordinal)
                .Take(5)
                .ToArray();

            var usedColors = new HashSet<int>();
            var items = new List<PeriodicTopItem>(topInCol.Length);
            foreach (var r in topInCol)
            {
                if (colorMap.TryGetValue(r.Name, out var fixedColor))
                    usedColors.Add(fixedColor);
            }
            var fallback = 0;
            foreach (var r in topInCol)
            {
                int colorIdx;
                if (colorMap.TryGetValue(r.Name, out var fixedColor))
                {
                    colorIdx = fixedColor;
                }
                else
                {
                    while (usedColors.Contains(fallback) && fallback < 5) fallback++;
                    colorIdx = fallback % 5;
                    usedColors.Add(colorIdx);
                    fallback++;
                }
                items.Add(new PeriodicTopItem(r.Name, r.PeriodGross[colIdx], r.PeriodNet[colIdx], r.PeriodTickets[colIdx], colorIdx));
            }
            clusters.Add(new PeriodicCluster(columnDefs[c].Key, columnDefs[c].Label, colGross[c], items));
        }

        var columns = columnDefs.Select((def, i) => new PeriodicMatrixColumn(
            def.Key,
            def.Label,
            $"{def.FromVn:dd/MM/yyyy} – {def.ToVn.AddDays(-1):dd/MM/yyyy}",
            colGross[i],
            colRefund[i],
            colGross[i] - colRefund[i],
            colTickets[i])).ToArray();

        return new PeriodicMatrixReportDTO(
            nam,
            dim,
            gran,
            effectiveLimit,
            columns,
            allRows.Take(effectiveLimit).ToArray(),
            allRows.Length,
            colGross.Sum(),
            colRefund.Sum(),
            colGross.Sum() - colRefund.Sum(),
            colTickets.Sum(),
            topSeriesNames,
            clusters,
            top5Overall.Sum(r => r.TotalGross),
            top5Overall.Sum(r => r.TotalNet),
            top5Overall.Sum(r => r.TotalTickets));
    }

    private static IEnumerable<KhoanBaoCao> Allocate(int id, DatVe booking, DateTimeOffset at, decimal amount) =>
        JourneyAmounts.Allocate(booking, amount).Select(part => new KhoanBaoCao(id, at, part.Amount, Flight(part.Ticket?.ChuyenBay)));

    private static ChuyenBaoCao Flight(ChuyenBay? flight) =>
        flight is null
            ? new(null, null, null, "Khác", "Khác")
            : new(flight.Id, flight.SoHieu, flight.GioKhoiHanh, TenTuyen(flight.TuyenBay), flight.HangHangKhong?.TenHang ?? "Khác");

    public static string TenTuyen(TuyenBay route) => $"{route.SanBayDi.MaSanBay} ↔ {route.SanBayDen.MaSanBay}";
}
