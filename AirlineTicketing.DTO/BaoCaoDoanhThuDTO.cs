namespace AirlineTicketing.DTO;

public sealed record ChuyenBaoCao(int? Id, string? SoHieu, DateTimeOffset? KhoiHanh, string Tuyen, string Hang,
    string? MaSanBayDi = null, string? MaSanBayDen = null, string? ThanhPhoDen = null);
public sealed record KhoanBaoCao(int Id, DateTimeOffset GhiNhanLuc, decimal SoTien, ChuyenBaoCao Chuyen);
public sealed record VeBaoCao(DateTimeOffset PhatHanhLuc, ChuyenBaoCao Chuyen);
public sealed record SalesTotal(string Label, decimal Amount, int Count = 0);

public sealed record PaymentSourceSale(
    string Code,
    string Label,
    int Transactions,
    decimal GrossAmount,
    decimal RefundAmount)
{
    public decimal NetAmount => GrossAmount - RefundAmount;
}

public sealed record ProductPeriodSale(
    string Label,
    string DateRange,
    int Tickets,
    decimal GrossAmount,
    decimal RefundAmount)
{
    public decimal NetAmount => GrossAmount - RefundAmount;
}

public sealed record CurrentYearProductSalesDTO(
    int Year,
    IReadOnlyList<ProductPeriodSale> ByQuarter,
    IReadOnlyList<ProductPeriodSale> ByMonth);
public sealed record DoanhThuTheoChuyen(ChuyenBaoCao Chuyen, int VeDaXuat, decimal DaThu, decimal DaHoan)
{
    public decimal ThuRong => DaThu - DaHoan;
}

public sealed record BaoCaoDoanhThuDTO(
    IReadOnlyList<DoanhThuTheoChuyen> TheoChuyen,
    IReadOnlyList<KhoanBaoCao> XuHuongThu,
    decimal DaThuKyTruoc,
    int VeDaXuatKyTruoc,
    int SoDatChoTrongKy,
    int SoDatChoDaHuy,
    int SoGiaoDichHoan)
{
    public IReadOnlyList<KhoanBaoCao> XuHuongHoan { get; init; } = Array.Empty<KhoanBaoCao>();
    public IReadOnlyList<VeBaoCao> XuHuongVe { get; init; } = Array.Empty<VeBaoCao>();
    public decimal DaHoanKyTruoc { get; init; }
    public IReadOnlyList<SalesTotal> ByCustomer { get; init; } = [];
    public IReadOnlyList<SalesTotal> ByCashier { get; init; } = [];
    public IReadOnlyList<PaymentSourceSale> ByPaymentSource { get; init; } = [];
    public decimal ThuRongKyTruoc => DaThuKyTruoc - DaHoanKyTruoc;
    public decimal DaThu => TheoChuyen.Sum(x => x.DaThu);
    public decimal DaHoan => TheoChuyen.Sum(x => x.DaHoan);
    public decimal ThuRong => DaThu - DaHoan;
    public int VeDaXuat => TheoChuyen.Sum(x => x.VeDaXuat);
}
