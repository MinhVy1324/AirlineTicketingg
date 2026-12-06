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
        string? hang, string? tuyen, string? soHieu, CancellationToken ct,
        PhuongThucThanhToan? phuongThuc = null)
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
        var allPayments = await db.ThanhToans.AsNoTracking().AsSplitQuery()
            .Include(p => p.DatVe).ThenInclude(b => b.KhachHang)
            .Include(p => p.DatVe).ThenInclude(b => b.LichSus.Where(h => h.HanhDong == "ThuTienTaiQuay" || h.HanhDong == "DoiSoatThuVietQR"))
            .Include(p => p.DatVe).ThenInclude(b => b.Ves).ThenInclude(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDi)
            .Include(p => p.DatVe).ThenInclude(b => b.Ves).ThenInclude(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDen)
            .Include(p => p.DatVe).ThenInclude(b => b.Ves).ThenInclude(v => v.ChuyenBay).ThenInclude(f => f.HangHangKhong)
            .Where(p => p.DonViTienTe == DonViBaoCao && p.TrangThai == TrangThaiThanhToan.ThanhCong
                && (p.NgayHoanTat ?? p.NgayTao) >= paymentStart && (p.NgayHoanTat ?? p.NgayTao) < paymentEnd)
            .ToListAsync(ct);

        var allRefundEntities = await db.HoanTiens.AsNoTracking().AsSplitQuery()
            .Include(r => r.ThanhToan).ThenInclude(p => p.DatVe).ThenInclude(b => b.Ves).ThenInclude(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDi)
            .Include(r => r.ThanhToan).ThenInclude(p => p.DatVe).ThenInclude(b => b.Ves).ThenInclude(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDen)
            .Include(r => r.ThanhToan).ThenInclude(p => p.DatVe).ThenInclude(b => b.Ves).ThenInclude(v => v.ChuyenBay).ThenInclude(f => f.HangHangKhong)
            .Where(r => r.DonViTienTe == DonViBaoCao && r.ThanhToan.DonViTienTe == DonViBaoCao
                && r.ThanhToan.TrangThai == TrangThaiThanhToan.ThanhCong
                && r.TrangThai == TrangThaiHoanTien.ThanhCong && r.NgayHoanTat >= paymentStart && r.NgayHoanTat < paymentEnd)
            .ToListAsync(ct);

        var methodDefs = new (PhuongThucThanhToan Method, string Label)[]
        {
            (PhuongThucThanhToan.TienMat, "Tiền mặt tại quầy"),
            (PhuongThucThanhToan.TheNganHang, "Thẻ ngân hàng"),
            (PhuongThucThanhToan.ChuyenKhoan, "Chuyển khoản · VietQR")
        };
        var byPaymentSource = methodDefs.Select(def =>
        {
            var mPayments = allPayments.Where(p => p.PhuongThuc == def.Method).ToArray();
            var mCols = mPayments
                .SelectMany(p => Allocate(p.Id, p.DatVe, p.NgayHoanTat ?? p.NgayTao, p.SoTien))
                .Where(c => Matches(c.Chuyen) && c.GhiNhanLuc >= start && c.GhiNhanLuc < end)
                .ToArray();
            var mRefunds = allRefundEntities.Where(r => r.ThanhToan.PhuongThuc == def.Method)
                .SelectMany(r => Allocate(r.Id, r.ThanhToan.DatVe, r.NgayHoanTat!.Value, r.SoTien))
                .Where(c => Matches(c.Chuyen) && c.GhiNhanLuc >= start && c.GhiNhanLuc < end)
                .ToArray();
            return new PaymentSourceSale(
                def.Method.ToString(),
                def.Label,
                mCols.Select(c => c.Id).Distinct().Count(),
                mCols.Sum(c => c.SoTien),
                mRefunds.Sum(c => c.SoTien));
        }).ToArray();

        var payments = phuongThuc.HasValue
            ? allPayments.Where(p => p.PhuongThuc == phuongThuc.Value).ToList()
            : allPayments;
        var collections = payments.SelectMany(p => Allocate(p.Id, p.DatVe, p.NgayHoanTat ?? p.NgayTao, p.SoTien))
            .Where(p => Matches(p.Chuyen)).ToArray();

        var refunds = phuongThuc.HasValue
            ? allRefundEntities.Where(r => r.ThanhToan.PhuongThuc == phuongThuc.Value).ToList()
            : allRefundEntities;
        var allReturns = refunds.SelectMany(r => Allocate(r.Id, r.ThanhToan.DatVe, r.NgayHoanTat!.Value, r.SoTien))
            .Where(r => Matches(r.Chuyen)).ToArray();
        var returns = allReturns.Where(r => r.GhiNhanLuc >= start && r.GhiNhanLuc < end).ToArray();

        var issuedQuery = db.Ves.AsNoTracking()
            .Include(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDi)
            .Include(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDen)
            .Include(v => v.ChuyenBay).ThenInclude(f => f.HangHangKhong)
            .Where(v => v.NgayPhatHanh >= paymentStart && v.NgayPhatHanh < paymentEnd);
        if (phuongThuc.HasValue)
        {
            var m = phuongThuc.Value;
            issuedQuery = issuedQuery.Where(v => v.DatVe.ThanhToans.Any(p => p.TrangThai == TrangThaiThanhToan.ThanhCong && p.PhuongThuc == m));
        }
        var issued = await issuedQuery.ToListAsync(ct);
        var ticketFacts = issued.Select(v => (When: v.NgayPhatHanh!.Value, Flight: Flight(v.ChuyenBay)))
            .Where(v => Matches(v.Flight)).ToArray();

        var bookingCounts = await db.DatVes.AsNoTracking().Where(b => b.NgayDat >= start && b.NgayDat < end)
            .GroupBy(b => b.TrangThai).Select(status => new { Status = status.Key, Count = status.Count() }).ToListAsync(ct);
        await transaction.CommitAsync(ct);

        var periodCollections = collections.Where(p => p.GhiNhanLuc >= start && p.GhiNhanLuc < end).ToArray();
        var receipts = periodCollections.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.Sum(p => p.SoTien));
        var sales = payments.Where(p => receipts.ContainsKey(p.Id)).ToArray();
        var activity = periodCollections
            .Select(p => new DoanhThuTheoChuyen(p.Chuyen, 0, p.SoTien, 0))
            .Concat(returns.Select(r => new DoanhThuTheoChuyen(r.Chuyen, 0, 0, r.SoTien)))
            .Concat(ticketFacts.Where(v => v.When >= start && v.When < end).Select(v => new DoanhThuTheoChuyen(v.Flight, 1, 0, 0)));
        var byFlight = activity.GroupBy(row => row.Chuyen)
            .Select(group => new DoanhThuTheoChuyen(group.Key, group.Sum(x => x.VeDaXuat), group.Sum(x => x.DaThu), group.Sum(x => x.DaHoan)))
            .OrderBy(row => row.Chuyen.KhoiHanh).ThenBy(row => row.Chuyen.Id).ToArray();
        return new BaoCaoDoanhThuDTO(byFlight,
            collections.Where(p => p.GhiNhanLuc >= trendStart && p.GhiNhanLuc < trendEnd).ToArray(),
            collections.Where(p => p.GhiNhanLuc >= previous && p.GhiNhanLuc < start).Sum(p => p.SoTien),
            ticketFacts.Count(v => v.When >= previous && v.When < start),
            bookingCounts.Sum(x => x.Count),
            bookingCounts.Where(x => x.Status is TrangThaiDatVe.DaHuy or TrangThaiDatVe.HetHan).Sum(x => x.Count),
            returns.Select(r => r.Id).Distinct().Count())
        {
            XuHuongHoan = allReturns.Where(r => r.GhiNhanLuc >= trendStart && r.GhiNhanLuc < trendEnd).ToArray(),
            ByCustomer = sales.GroupBy(p => new { p.DatVe.KhachHangId, p.DatVe.KhachHang.HoTen })
                .Select(g => new SalesTotal($"{g.Key.HoTen} (#{g.Key.KhachHangId})", g.Sum(p => receipts[p.Id]), g.Count()))
                .OrderByDescending(x => x.Amount).ThenBy(x => x.Label).ToArray(),
            ByCashier = sales
                .Select(p => new
                {
                    Payment = p,
                    Staff = p.PhuongThuc == PhuongThucThanhToan.TienMat
                        ? p.DatVe.LichSus.Where(h => h.HanhDong == "ThuTienTaiQuay").OrderBy(h => h.Id).FirstOrDefault()?.NguoiThucHien ?? "Chưa ghi nhận nhân viên"
                        : p.DatVe.LichSus.Where(h => h.HanhDong == "DoiSoatThuVietQR").OrderBy(h => h.Id).FirstOrDefault()?.NguoiThucHien
                })
                .Where(x => !string.IsNullOrWhiteSpace(x.Staff))
                .GroupBy(x => x.Staff!)
                .Select(g => new SalesTotal(g.Key, g.Sum(x => receipts[x.Payment.Id]), g.Count()))
                .OrderByDescending(x => x.Amount).ThenBy(x => x.Label).ToArray(),
            XuHuongVe = ticketFacts.Where(v => v.When >= trendStart && v.When < trendEnd).Select(v => new VeBaoCao(v.When, v.Flight)).ToArray(),
            DaHoanKyTruoc = allReturns.Where(r => r.GhiNhanLuc >= previous && r.GhiNhanLuc < start).Sum(r => r.SoTien),
            ByPaymentSource = byPaymentSource
        };
    }

    public async Task<CurrentYearProductSalesDTO> LayDoanhSoSanPhamNamHienHanhAsync(
        int nam,
        string? hang,
        string? tuyen,
        string? soHieu,
        CancellationToken ct)
    {
        var vn = TimeSpan.FromHours(7);
        var yearStartVn = new DateTimeOffset(nam, 1, 1, 0, 0, 0, vn);
        var yearEndVn = yearStartVn.AddYears(1);
        var startUtc = yearStartVn.ToUniversalTime();
        var endUtc = yearEndVn.ToUniversalTime();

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
                && (p.NgayHoanTat ?? p.NgayTao) >= startUtc && (p.NgayHoanTat ?? p.NgayTao) < endUtc)
            .ToListAsync(ct);
        var collections = payments.SelectMany(p => Allocate(p.Id, p.DatVe, p.NgayHoanTat ?? p.NgayTao, p.SoTien))
            .Where(p => Matches(p.Chuyen)).ToArray();

        var refunds = await db.HoanTiens.AsNoTracking().AsSplitQuery()
            .Include(r => r.ThanhToan).ThenInclude(p => p.DatVe).ThenInclude(b => b.Ves).ThenInclude(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDi)
            .Include(r => r.ThanhToan).ThenInclude(p => p.DatVe).ThenInclude(b => b.Ves).ThenInclude(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDen)
            .Include(r => r.ThanhToan).ThenInclude(p => p.DatVe).ThenInclude(b => b.Ves).ThenInclude(v => v.ChuyenBay).ThenInclude(f => f.HangHangKhong)
            .Where(r => r.DonViTienTe == DonViBaoCao && r.ThanhToan.DonViTienTe == DonViBaoCao
                && r.ThanhToan.TrangThai == TrangThaiThanhToan.ThanhCong
                && r.TrangThai == TrangThaiHoanTien.ThanhCong && r.NgayHoanTat >= startUtc && r.NgayHoanTat < endUtc)
            .ToListAsync(ct);
        var returns = refunds.SelectMany(r => Allocate(r.Id, r.ThanhToan.DatVe, r.NgayHoanTat!.Value, r.SoTien))
            .Where(r => Matches(r.Chuyen)).ToArray();

        var issued = await db.Ves.AsNoTracking()
            .Include(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDi)
            .Include(v => v.ChuyenBay).ThenInclude(f => f.TuyenBay).ThenInclude(t => t.SanBayDen)
            .Include(v => v.ChuyenBay).ThenInclude(f => f.HangHangKhong)
            .Where(v => v.NgayPhatHanh >= startUtc && v.NgayPhatHanh < endUtc)
            .ToListAsync(ct);
        var ticketFacts = issued.Select(v => (When: v.NgayPhatHanh!.Value, Flight: Flight(v.ChuyenBay)))
            .Where(v => Matches(v.Flight)).ToArray();
        await transaction.CommitAsync(ct);

        ProductPeriodSale Bucket(string label, DateTimeOffset fromVn, DateTimeOffset toVn)
        {
            var fromUtc = fromVn.ToUniversalTime();
            var toUtc = toVn.ToUniversalTime();
            var gross = collections.Where(x => x.GhiNhanLuc >= fromUtc && x.GhiNhanLuc < toUtc).Sum(x => x.SoTien);
            var refund = returns.Where(x => x.GhiNhanLuc >= fromUtc && x.GhiNhanLuc < toUtc).Sum(x => x.SoTien);
            var tickets = ticketFacts.Count(x => x.When >= fromUtc && x.When < toUtc);
            return new ProductPeriodSale(label, $"{fromVn:dd/MM/yyyy} – {toVn.AddDays(-1):dd/MM/yyyy}", tickets, gross, refund);
        }

        var byQuarter = Enumerable.Range(1, 4).Select(q =>
        {
            var qStart = new DateTimeOffset(nam, (q - 1) * 3 + 1, 1, 0, 0, 0, vn);
            return Bucket($"Quý {q}/{nam}", qStart, qStart.AddMonths(3));
        }).ToArray();

        var byMonth = Enumerable.Range(1, 12).Select(m =>
        {
            var mStart = new DateTimeOffset(nam, m, 1, 0, 0, 0, vn);
            return Bucket($"Tháng {m:00}/{nam}", mStart, mStart.AddMonths(1));
        }).ToArray();

        return new CurrentYearProductSalesDTO(nam, byQuarter, byMonth);
    }

    private static IEnumerable<KhoanBaoCao> Allocate(int id, DatVe booking, DateTimeOffset at, decimal amount) =>
        JourneyAmounts.Allocate(booking, amount).Select(part => new KhoanBaoCao(id, at, part.Amount, Flight(part.Ticket?.ChuyenBay)));

    private static ChuyenBaoCao Flight(ChuyenBay? flight) =>
        flight is null
            ? new(null, null, null, "Khác", "Khác")
            : new(flight.Id, flight.SoHieu, flight.GioKhoiHanh, TenTuyen(flight.TuyenBay), flight.HangHangKhong?.TenHang ?? "Khác",
                flight.TuyenBay.SanBayDi.MaSanBay, flight.TuyenBay.SanBayDen.MaSanBay, flight.TuyenBay.SanBayDen.ThanhPho);

    public static string TenTuyen(TuyenBay route) => $"{route.SanBayDi.MaSanBay} ↔ {route.SanBayDen.MaSanBay}";
}
