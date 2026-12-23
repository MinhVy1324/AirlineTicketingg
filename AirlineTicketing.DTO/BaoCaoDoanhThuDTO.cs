namespace AirlineTicketing.DTO;

public sealed record ChuyenBaoCao(int? Id, string? SoHieu, DateTimeOffset? KhoiHanh, string Tuyen, string Hang);
public sealed record KhoanBaoCao(int Id, DateTimeOffset GhiNhanLuc, decimal SoTien, ChuyenBaoCao Chuyen);
<<<<<<< Updated upstream
=======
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

public sealed record PeriodicMatrixColumn(
    string Key,
    string Label,
    string DateRange,
    decimal TotalGross,
    decimal TotalRefund,
    decimal TotalNet,
    int TotalTickets);

public sealed record PeriodicMatrixRow(
    string Name,
    string? SubLabel,
    int TotalTickets,
    IReadOnlyList<decimal> PeriodGross,
    IReadOnlyList<decimal> PeriodNet,
    IReadOnlyList<int> PeriodTickets,
    decimal TotalGross,
    decimal TotalRefund,
    decimal TotalNet);

public sealed record PeriodicTopItem(
    string Name,
    decimal GrossAmount,
    decimal NetAmount,
    int Tickets,
    int ColorIndex);

public sealed record PeriodicCluster(
    string Key,
    string Label,
    decimal TotalGross,
    IReadOnlyList<PeriodicTopItem> TopItems);

public sealed record PeriodicMatrixReportDTO(
    int Year,
    string Dimension,
    string Granularity,
    int Limit,
    IReadOnlyList<PeriodicMatrixColumn> Columns,
    IReadOnlyList<PeriodicMatrixRow> Rows,
    int TotalDimensionCount,
    decimal GrandTotalGross,
    decimal GrandTotalRefund,
    decimal GrandTotalNet,
    int GrandTotalTickets,
    IReadOnlyList<string> TopSeriesNames,
    IReadOnlyList<PeriodicCluster> ChartClusters,
    decimal Top5TotalGross,
    decimal Top5TotalNet,
    int Top5TotalTickets);
>>>>>>> Stashed changes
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
    public decimal DaThu => TheoChuyen.Sum(x => x.DaThu);
    public decimal DaHoan => TheoChuyen.Sum(x => x.DaHoan);
    public decimal ThuRong => DaThu - DaHoan;
    public int VeDaXuat => TheoChuyen.Sum(x => x.VeDaXuat);
}
