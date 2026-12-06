using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using AirlineTicketing.Domain;
using AirlineTicketing.DTO;
using AirlineTicketing.Web.Infrastructure;
using AirlineTicketing.Web.Infrastructure.Tickets;
using AirlineTicketing.Web.ViewModels;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace AirlineTicketing.Tests;

public sealed class InvoiceReportAndStatsTests
{
    [Fact]
    public void InvoiceAndBusinessReportPdf_RenderValidVietnamesePdfDocuments()
    {
        VeDienTuPdf.KhoiTao(CreateWebEnvironment());

        var now = new DateTimeOffset(2026, 11, 15, 3, 30, 0, TimeSpan.Zero);
        var origin = new SanBay { MaSanBay = "SGN", TenSanBay = "Tân Sơn Nhất", ThanhPho = "TP. Hồ Chí Minh", QuocGia = "Việt Nam" };
        var dest = new SanBay { MaSanBay = "HAN", TenSanBay = "Nội Bài", ThanhPho = "Hà Nội", QuocGia = "Việt Nam" };
        var flight = new ChuyenBay
        {
            SoHieu = "VN210",
            GioKhoiHanh = now.AddDays(5),
            GioHaCanh = now.AddDays(5).AddHours(2),
            TuyenBay = new TuyenBay { SanBayDi = origin, SanBayDen = dest, SanBayDiId = 1, SanBayDenId = 2 },
            MayBay = new MayBay { MaMayBay = "A321", TenMayBay = "Airbus A321" }
        };
        var payment = new ThanhToan
        {
            SoTien = 2_450_000m,
            DonViTienTe = "VND",
            PhuongThuc = PhuongThucThanhToan.TheNganHang,
            NhaCungCap = "Sandbox Visa",
            MaGiaoDich = "TX2026111501",
            TrangThai = TrangThaiThanhToan.ThanhCong,
            NgayTao = now,
            NgayHoanTat = now.AddMinutes(1),
            HoanTiens =
            [
                new HoanTien
                {
                    SoTien = 450_000m,
                    DonViTienTe = "VND",
                    NhaCungCap = "Sandbox Visa",
                    MaGiaoDich = "RF2026111501",
                    TrangThai = TrangThaiHoanTien.ThanhCong,
                    NgayTao = now.AddHours(1),
                    NgayHoanTat = now.AddHours(1).AddMinutes(5)
                }
            ]
        };
        var booking = new DatVe
        {
            MaDatVe = "AVINV01",
            TrangThai = TrangThaiDatVe.DaXacNhan,
            NgayDat = now,
            NgayXacNhan = now.AddMinutes(1),
            HetHanGiuCho = now.AddMinutes(15),
            TongTien = 2_450_000m,
            DonViTienTe = "VND",
            MaKhuyenMai = "AERO50",
            GiamGia = 50_000m,
            TenLienHe = "Nguyễn Minh Anh",
            EmailLienHe = "minhanh@example.com",
            SoDienThoaiLienHe = "0901234567",
            KhachHang = new KhachHang { HoTen = "Nguyễn Minh Anh", Email = "minhanh@example.com", SoDienThoai = "0901234567" },
            ThanhToans = [payment],
            Ves =
            [
                new Ve
                {
                    MaVe = "7382400099112",
                    SoGhe = "12A",
                    GiaVe = 2_000_000m,
                    ThuePhi = 380_000m,
                    PhiDichVu = 70_000m,
                    TrangThai = TrangThaiVe.DaPhatHanh,
                    HanhLyXachTayKg = 10,
                    HanhLyKyGuiKg = 23,
                    HanhKhach = new HanhKhach { HoTen = "Nguyễn Minh Anh" },
                    ChuyenBay = flight
                }
            ]
        };

        var invoicePdf = InvoicePdf.Create(new InvoiceDetail(booking, [payment]));
        Assert.True(invoicePdf.Length > 10_000);
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(invoicePdf, 0, 8));
        Assert.Contains("/Type /Page", Encoding.ASCII.GetString(invoicePdf));

        var reportModel = BuildSampleReportModel();
        var reportPdf = BusinessReportPdf.Create(reportModel, now);
        Assert.True(reportPdf.Length > 15_000);
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(reportPdf, 0, 8));
        Assert.Contains("/Type /Page", Encoding.ASCII.GetString(reportPdf));
    }

    [Fact]
    public void ReportWorkbook_ExportsValidExcelWithAllStatisticSheetsAndFormulaSafety()
    {
        var model = BuildSampleReportModel(includeFormulaInjectionName: true);
        var xlsxBytes = ReportWorkbook.Create(model);

        Assert.True(xlsxBytes.Length > 1_000);

        using var ms = new MemoryStream(xlsxBytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);

        string ReadEntry(string entryPath)
        {
            var entry = zip.GetEntry(entryPath);
            Assert.NotNull(entry);
            using var reader = new StreamReader(entry!.Open(), Encoding.UTF8);
            return reader.ReadToEnd();
        }

        var contentTypes = XDocument.Parse(ReadEntry("[Content_Types].xml"));
        var rels = XDocument.Parse(ReadEntry("_rels/.rels"));
        var workbook = XDocument.Parse(ReadEntry("xl/workbook.xml"));
        var workbookRels = XDocument.Parse(ReadEntry("xl/_rels/workbook.xml.rels"));
        var styles = XDocument.Parse(ReadEntry("xl/styles.xml"));

        Assert.NotNull(contentTypes.Root);
        Assert.NotNull(rels.Root);
        Assert.NotNull(workbookRels.Root);
        Assert.NotNull(styles.Root);

        XNamespace x = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var sheetNames = workbook.Descendants(x + "sheet")
            .Select(s => s.Attribute("name")?.Value)
            .ToArray();

        Assert.Equal(11, sheetNames.Length);
        Assert.Contains("Thu chi 3 năm", sheetNames);
        Assert.Contains("Bán SP theo quý", sheetNames);
        Assert.Contains("Bán SP theo tháng", sheetNames);
        Assert.Contains("Top sản phẩm", sheetNames);
        Assert.Contains("Theo nhân viên", sheetNames);
        Assert.Contains("Theo khách hàng", sheetNames);
        Assert.Contains("Khuyến mãi", sheetNames);

        for (var i = 1; i <= sheetNames.Length; i++)
        {
            var sheetXml = XDocument.Parse(ReadEntry($"xl/worksheets/sheet{i}.xml"));
            Assert.NotNull(sheetXml.Root);
        }

        var customerSheetIndex = Array.IndexOf(sheetNames, "Theo khách hàng") + 1;
        var customerXml = ReadEntry($"xl/worksheets/sheet{customerSheetIndex}.xml");
        Assert.Contains("'=SUM(A1:A2)", customerXml);
        Assert.DoesNotContain("<t>=SUM(A1:A2)</t>", customerXml);
    }

    private static ManagerReportsViewModel BuildSampleReportModel(bool includeFormulaInjectionName = false) => new()
    {
        CurrentYear = 2026,
        FilterMode = "thang",
        SelectedMonth = 11,
        SelectedQuarter = 4,
        SelectedYear = 2026,
        PeriodBadgeText = "Tháng 11/2026",
        PeriodValue = "01/11/2026 – 30/11/2026",
        PeriodComparisonText = "Tháng 10/2026",
        AirlineValue = "Tất cả hãng",
        RouteValue = "Tất cả tuyến",
        FlightValue = string.Empty,
        TotalGrossAmount = 12_500_000m,
        TotalRefundAmount = 1_200_000m,
        TotalNetAmount = 11_300_000m,
        Kpis =
        [
            new("Doanh thu gộp", "12.500.000 ₫", "↑ 12% so với Tháng 10/2026", "success", "chart"),
            new("Thu ròng thực nhận", "11.300.000 ₫", "Đã hoàn 1.200.000 ₫", "success", "wallet")
        ],
        AnnualCash =
        [
            new(2024, 5_000_000m, 200_000m),
            new(2025, 8_500_000m, 450_000m),
            new(2026, 12_500_000m, 1_200_000m)
        ],
        CurrentYearProductQuarters =
        [
            new("Quý 1/2026", "01/01/2026 – 31/03/2026", 12, 3_000_000m, 100_000m),
            new("Quý 2/2026", "01/04/2026 – 30/06/2026", 15, 3_500_000m, 200_000m),
            new("Quý 3/2026", "01/07/2026 – 30/09/2026", 14, 3_200_000m, 300_000m),
            new("Quý 4/2026", "01/10/2026 – 31/12/2026", 10, 2_800_000m, 600_000m)
        ],
        CurrentYearProductMonths =
        [
            new("Tháng 11/2026", "01/11/2026 – 30/11/2026", 8, 2_450_000m, 450_000m)
        ],
        ByProduct = [new("SGN ↔ HAN", 8_200_000m, 18), new("SGN ↔ DAD", 4_300_000m, 11)],
        ByProductTotal = 12_500_000m,
        ByCashier = [new("Quản lý Minh", 6_500_000m, 7)],
        ByCashierTotal = 6_500_000m,
        ByCustomer = [new(includeFormulaInjectionName ? "=SUM(A1:A2)" : "Nguyễn Minh Anh (#1)", 4_200_000m, 3)],
        ByCustomerTotal = 4_200_000m,
        PeriodBreakdowns = [new("Tuần 1", "01/11/2026 – 07/11/2026", 5, 4_000_000m, 0m, 4_000_000m, 32, true)],
        Airlines = [new("Vietnam Airlines", "8.200.000 ₫", "65.6% tổng đã thu", 66, "primary", 65.6m, 8_200_000m)],
        TopDestinations = [new(1, "Hà Nội", "HAN", "SGN → HAN", "8.200.000 ₫")],
        Routes = [new("SGN ↔ HAN", "18", "8.200.000 ₫", "0 ₫", "8.200.000 ₫", false, 66)],
        Flights = [new("VN210", "20/11/2026 08:00", "SGN ↔ HAN", "18", "8.200.000 ₫", "0 ₫", "8.200.000 ₫")]
    };

    private static IWebHostEnvironment CreateWebEnvironment()
    {
        var wwwroot = FindWwwroot();
        var contentRoot = Path.GetDirectoryName(wwwroot.TrimEnd(Path.DirectorySeparatorChar))!;
        return new TestWebEnvironment
        {
            ApplicationName = "AirlineTicketing.Web",
            EnvironmentName = Environments.Development,
            ContentRootPath = contentRoot,
            WebRootPath = wwwroot,
            ContentRootFileProvider = new PhysicalFileProvider(contentRoot),
            WebRootFileProvider = new PhysicalFileProvider(wwwroot)
        };
    }

    private static string FindWwwroot([System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "")
    {
        foreach (var root in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(sourceFile)!, Directory.GetCurrentDirectory() })
        {
            var dir = new DirectoryInfo(root);
            while (dir is not null)
            {
                var candidate = Path.Combine(dir.FullName, "AirlineTicketing.Web", "wwwroot");
                if (Directory.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
        }
        throw new DirectoryNotFoundException("Không tìm thấy AirlineTicketing.Web/wwwroot.");
    }

    private sealed class TestWebEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
