using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using AirlineTicketing.DTO;
using AirlineTicketing.Web.ViewModels;

namespace AirlineTicketing.Web.Infrastructure;

public static class ReportWorkbook
{
    private const int StyleNormal = 0;
    private const int StyleHeader = 1;
    private const int StyleCurrency = 2;
    private const int StyleTotalCurrency = 3;
    private const int StyleTotalText = 4;

    private sealed record SheetRow(object?[] Values, bool IsHeader = false, bool IsTotal = false);

    public static byte[] Create(ManagerReportsViewModel report, IReadOnlySet<string>? sections = null)
    {
        bool Has(string key) => sections is null || sections.Count == 0 || sections.Contains(key);

        var sheets = new Dictionary<string, List<SheetRow>>();
        if (Has("overview"))
        {
            var overview = new List<SheetRow>
            {
                Header("Chỉ tiêu", "Giá trị", "Ghi chú"),
                Row("Kỳ báo cáo", report.PeriodBadgeText, report.PeriodValue),
                Row("Hãng hàng không", report.AirlineValue, null),
                Row("Tuyến bay", report.RouteValue, null),
                Row("Chuyến bay", string.IsNullOrWhiteSpace(report.FlightValue) ? "Tất cả" : report.FlightValue, null),
                Row("Nguồn tiền", report.PaymentSourceLabel, null)
            };
            foreach (var k in report.Kpis)
                overview.Add(Row(k.Label, k.Value, k.Meta));
            sheets["Tổng quan"] = overview;
        }

        if (Has("payment-source"))
        {
            var srcSheet = new List<SheetRow> { Header("Nguồn tiền", "Số giao dịch", "Tổng thu (VND)", "Đã hoàn (VND)", "Thu ròng (VND)", "Tỷ trọng (%)") };
            var srcTotal = report.ByPaymentSource.Sum(x => x.GrossAmount);
            foreach (var s in report.ByPaymentSource)
            {
                var pct = srcTotal > 0 ? Math.Round(s.GrossAmount * 100m / srcTotal, 1) : 0m;
                srcSheet.Add(Row(s.Label, s.Transactions, s.GrossAmount, s.RefundAmount, s.NetAmount, pct));
            }
            if (report.ByPaymentSource.Count > 0)
            {
                srcSheet.Add(Total("Tổng cộng",
                    report.ByPaymentSource.Sum(x => x.Transactions),
                    srcTotal,
                    report.ByPaymentSource.Sum(x => x.RefundAmount),
                    report.ByPaymentSource.Sum(x => x.NetAmount),
                    srcTotal > 0 ? 100m : 0m));
            }
            sheets["Nguồn tiền"] = srcSheet;
        }

        if (Has("annual-cash"))
        {
            var cash = new List<SheetRow> { Header("Năm", "Tổng thu (VND)", "Chi hoàn vé (VND)", "Giảm giá KM (VND)", "Số vé", "Thu ròng (VND)") };
            foreach (var r in report.AnnualCash)
                cash.Add(Row(r.Year, r.Income, r.Refund, r.Discount, r.Tickets, r.Net));
            if (report.AnnualCash.Count > 0)
            {
                var totalIn = report.AnnualCash.Sum(x => x.Income);
                var totalOut = report.AnnualCash.Sum(x => x.Refund);
                var totalDisc = report.AnnualCash.Sum(x => x.Discount);
                var totalTix = report.AnnualCash.Sum(x => x.Tickets);
                cash.Add(Total("Tổng 3 năm", totalIn, totalOut, totalDisc, totalTix, totalIn - totalOut));
            }
            sheets["Thu chi 3 năm"] = cash;
        }

        if (Has("product-year"))
        {
            var quarters = new List<SheetRow> { Header("Quý", "Khoảng ngày", "Số vé", "Tổng tiền bán (VND)", "Đã hoàn (VND)", "Thu ròng (VND)") };
            AddProductPeriodRows(quarters, report.CurrentYearProductQuarters);

            if (report.QuarterlyMatrix is { Rows.Count: > 0 } qm)
            {
                quarters.Add(Row());
                var matrixHeaders = new List<object?> { $"Ma trận tiền vé theo kỳ ({qm.Year})" };
                foreach (var c in qm.Columns) matrixHeaders.Add(c.Label);
                matrixHeaders.Add("Tổng cộng (VND)");
                matrixHeaders.Add("Số vé");
                quarters.Add(Header(matrixHeaders.ToArray()));

                foreach (var mr in qm.Rows)
                {
                    var vals = new List<object?> { mr.Name };
                    foreach (var v in mr.PeriodGross) vals.Add(v);
                    vals.Add(mr.TotalGross);
                    vals.Add(mr.TotalTickets);
                    quarters.Add(Row(vals.ToArray()));
                }
                var totals = new List<object?> { "Tổng tiền vé trong kỳ" };
                foreach (var c in qm.Columns) totals.Add(c.TotalGross);
                totals.Add(qm.GrandTotalGross);
                totals.Add(qm.GrandTotalTickets);
                quarters.Add(Total(totals.ToArray()));
            }
            sheets["Bán SP theo quý"] = quarters;

            var months = new List<SheetRow> { Header("Tháng", "Khoảng ngày", "Số vé", "Tổng tiền bán (VND)", "Đã hoàn (VND)", "Thu ròng (VND)") };
            AddProductPeriodRows(months, report.CurrentYearProductMonths);
            sheets["Bán SP theo tháng"] = months;
        }

        if (Has("product-top"))
        {
            var topProducts = new List<SheetRow> { Header("Hạng", "Sản phẩm (Tuyến bay)", "Số vé", "Tổng tiền bán (VND)", "Tỷ trọng (%)") };
            AddRankingRows(topProducts, report.ByProduct, report.ByProductTotal);
            sheets["Top sản phẩm"] = topProducts;
        }

        if (Has("employee"))
        {
            var staff = new List<SheetRow> { Header("Hạng", "Nhân viên", "Số giao dịch", "Tổng tiền bán (VND)", "Tỷ trọng (%)") };
            AddRankingRows(staff, report.ByCashier, report.ByCashierTotal);
            sheets["Theo nhân viên"] = staff;
        }

        if (Has("customer"))
        {
            var customers = new List<SheetRow> { Header("Hạng", "Khách hàng", "Số giao dịch", "Tổng tiền bán (VND)", "Tỷ trọng (%)") };
            AddRankingRows(customers, report.ByCustomer, report.ByCustomerTotal);
            sheets["Theo khách hàng"] = customers;
        }

        if (Has("promotions"))
        {
            var promos = new List<SheetRow> { Header("Mã ưu đãi", "Tên ưu đãi", "Hình thức", "Trạng thái", "Lượt dùng", "Tổng giảm (VND)", "Doanh thu đơn (VND)") };
            foreach (var p in report.PromotionReports)
                promos.Add(Row(p.Code, p.Name, p.DiscountRule, p.StatusText, p.Uses, p.TotalDiscount, p.TotalRevenue));
            if (report.PromotionReports.Count > 0)
                promos.Add(Total("Tổng cộng", string.Empty, string.Empty, string.Empty, report.TotalPromotionUses, report.TotalPromotionDiscount, report.TotalPromotionRevenue));
            sheets["Khuyến mãi"] = promos;
        }

        if (Has("breakdown"))
        {
            var breakdown = new List<SheetRow> { Header("Kỳ", "Khoảng ngày", "Số vé", "Doanh thu gộp (VND)", "Đã hoàn (VND)", "Thu ròng (VND)") };
            foreach (var r in report.PeriodBreakdowns)
                breakdown.Add(Row(r.PeriodName, r.DateRange, r.Tickets, r.GrossAmount, r.RefundAmount, r.NetAmount));
            sheets["Doanh số theo kỳ"] = breakdown;
        }

        if (Has("destinations"))
        {
            var dest = new List<SheetRow> { Header("Hạng", "Điểm đến", "Mã sân bay", "Tuyến", "Doanh thu") };
            foreach (var r in report.TopDestinations)
                dest.Add(Row(r.Rank, r.City, r.Airport, r.Routes, r.Gross));
            sheets["Điểm đến"] = dest;
        }

        if (Has("flights"))
        {
            var flights = new List<SheetRow> { Header("Chuyến", "Khởi hành", "Tuyến", "Số vé", "Đã thu", "Đã hoàn", "Thu ròng") };
            foreach (var r in report.Flights)
                flights.Add(Row(r.Flight, r.Departure, r.Route, r.Tickets, r.Gross, r.Refunded, r.Net));
            sheets["Chuyến bay"] = flights;
        }

        if (sheets.Count == 0)
        {
            sheets["Tổng quan"] =
            [
                Header("Chỉ tiêu", "Giá trị", "Ghi chú"),
                Row("Kỳ báo cáo", report.PeriodBadgeText, report.PeriodValue)
            ];
        }

        return BuildWorkbookBytes(sheets);
    }

    private static SheetRow Header(params object?[] values) => new(values, IsHeader: true);
    private static SheetRow Row(params object?[] values) => new(values);
    private static SheetRow Total(params object?[] values) => new(values, IsTotal: true);

    private static void AddProductPeriodRows(List<SheetRow> target, IReadOnlyList<ProductPeriodSale> rows)
    {
        foreach (var r in rows)
            target.Add(Row(r.Label, r.DateRange, r.Tickets, r.GrossAmount, r.RefundAmount, r.NetAmount));
        if (rows.Count > 0)
        {
            target.Add(Total(
                "Tổng cộng",
                "—",
                rows.Sum(x => x.Tickets),
                rows.Sum(x => x.GrossAmount),
                rows.Sum(x => x.RefundAmount),
                rows.Sum(x => x.NetAmount)));
        }
    }

    private static void AddRankingRows(List<SheetRow> target, IReadOnlyList<SalesTotal> rows, decimal total)
    {
        var denom = total > 0m ? total : rows.Sum(x => x.Amount);
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var share = denom > 0m ? Math.Round(r.Amount * 100m / denom, 1, MidpointRounding.AwayFromZero) : 0m;
            target.Add(Row(i + 1, r.Label, r.Count, r.Amount, $"{share.ToString("0.0", CultureInfo.InvariantCulture)}%"));
        }
        if (rows.Count > 0)
            target.Add(Total("Tổng hiển thị", string.Empty, rows.Sum(x => x.Count), rows.Sum(x => x.Amount), string.Empty));
    }

    private static byte[] BuildWorkbookBytes(Dictionary<string, List<SheetRow>> sheets)
    {
        XNamespace x = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        XNamespace doc = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types";

        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            void Write(string path, XElement xml)
            {
                using var stream = zip.CreateEntry(path).Open();
                xml.Save(stream, SaveOptions.DisableFormatting);
            }

            XElement Link(string id, string kind, string path) => new(rel + "Relationship",
                new XAttribute("Id", id),
                new XAttribute("Type", doc.NamespaceName + "/" + kind),
                new XAttribute("Target", path));

            XElement Part(string path, string type) => new(types + "Override",
                new XAttribute("PartName", "/" + path),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml." + type + "+xml"));

            var manifest = new XElement(types + "Types",
                new XElement(types + "Default",
                    new XAttribute("Extension", "rels"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                Part("xl/workbook.xml", "sheet.main"),
                Part("xl/styles.xml", "styles"));

            var names = new XElement(x + "sheets");
            var links = new XElement(rel + "Relationships",
                Link("rStyles", "styles", "styles.xml"));

            foreach (var (name, rows) in sheets)
            {
                var index = names.Elements().Count() + 1;
                var path = $"worksheets/sheet{index}.xml";
                names.Add(new XElement(x + "sheet",
                    new XAttribute("name", name),
                    new XAttribute("sheetId", index),
                    new XAttribute(doc + "id", $"r{index}")));
                links.Add(Link($"r{index}", "worksheet", path));
                manifest.Add(Part("xl/" + path, "worksheet"));

                var maxCols = Math.Max(1, rows.Max(r => r.Values.Length));
                var sheetData = new XElement(x + "sheetData",
                    rows.Select((row, rIdx) => BuildRowXml(x, rIdx + 1, row)));

                Write("xl/" + path, new XElement(x + "worksheet",
                    new XElement(x + "cols",
                        new XElement(x + "col",
                            new XAttribute("min", 1),
                            new XAttribute("max", maxCols),
                            new XAttribute("width", 24),
                            new XAttribute("customWidth", 1))),
                    sheetData));
            }

            Write("xl/styles.xml", BuildStylesXml(x));
            Write("xl/workbook.xml", new XElement(x + "workbook", new XAttribute(XNamespace.Xmlns + "r", doc), names));
            Write("xl/_rels/workbook.xml.rels", links);
            Write("_rels/.rels", new XElement(rel + "Relationships", Link("r1", "officeDocument", "xl/workbook.xml")));
            Write("[Content_Types].xml", manifest);
        }

        return output.ToArray();
    }

    private static XElement BuildRowXml(XNamespace x, int rowNumber, SheetRow row)
    {
        var cells = new List<XElement>(row.Values.Length);
        for (var cIdx = 0; cIdx < row.Values.Length; cIdx++)
        {
            var cellRef = $"{ColumnName(cIdx + 1)}{rowNumber}";
            var value = row.Values[cIdx];

            if (value is null)
            {
                var style = row.IsHeader ? StyleHeader : row.IsTotal ? StyleTotalText : StyleNormal;
                cells.Add(new XElement(x + "c",
                    new XAttribute("r", cellRef),
                    new XAttribute("s", style),
                    new XAttribute("t", "inlineStr"),
                    new XElement(x + "is", new XElement(x + "t", string.Empty))));
            }
            else if (value is decimal dec)
            {
                var style = row.IsHeader ? StyleHeader : row.IsTotal ? StyleTotalCurrency : StyleCurrency;
                cells.Add(new XElement(x + "c",
                    new XAttribute("r", cellRef),
                    new XAttribute("s", style),
                    new XElement(x + "v", dec.ToString(CultureInfo.InvariantCulture))));
            }
            else if (value is int or long or double or float)
            {
                var style = row.IsHeader ? StyleHeader : row.IsTotal ? StyleTotalText : StyleNormal;
                var formatted = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0";
                cells.Add(new XElement(x + "c",
                    new XAttribute("r", cellRef),
                    new XAttribute("s", style),
                    new XElement(x + "v", formatted)));
            }
            else
            {
                var style = row.IsHeader ? StyleHeader : row.IsTotal ? StyleTotalText : StyleNormal;
                var safeText = SanitizeCellText(value.ToString() ?? string.Empty);
                cells.Add(new XElement(x + "c",
                    new XAttribute("r", cellRef),
                    new XAttribute("s", style),
                    new XAttribute("t", "inlineStr"),
                    new XElement(x + "is", new XElement(x + "t", safeText))));
            }
        }

        return new XElement(x + "row", new XAttribute("r", rowNumber), cells);
    }

    private static string SanitizeCellText(string text)
    {
        var first = text.TrimStart().FirstOrDefault();
        if (first is '=' or '+' or '-' or '@' || text.StartsWith('\t') || text.StartsWith('\r'))
            return "'" + text;
        return text;
    }

    private static string ColumnName(int oneBasedIndex)
    {
        var name = string.Empty;
        var index = oneBasedIndex;
        while (index > 0)
        {
            index--;
            name = (char)('A' + (index % 26)) + name;
            index /= 26;
        }
        return name;
    }

    private static XElement BuildStylesXml(XNamespace x) =>
        new(x + "styleSheet",
            new XElement(x + "fonts", new XAttribute("count", 2),
                new XElement(x + "font",
                    new XElement(x + "sz", new XAttribute("val", 11)),
                    new XElement(x + "name", new XAttribute("val", "Calibri"))),
                new XElement(x + "font",
                    new XElement(x + "b"),
                    new XElement(x + "sz", new XAttribute("val", 11)),
                    new XElement(x + "name", new XAttribute("val", "Calibri")))),
            new XElement(x + "fills", new XAttribute("count", 3),
                new XElement(x + "fill", new XElement(x + "patternFill", new XAttribute("patternType", "none"))),
                new XElement(x + "fill", new XElement(x + "patternFill", new XAttribute("patternType", "gray125"))),
                new XElement(x + "fill",
                    new XElement(x + "patternFill", new XAttribute("patternType", "solid"),
                        new XElement(x + "fgColor", new XAttribute("rgb", "FFEDF4FC"))))),
            new XElement(x + "borders", new XAttribute("count", 2),
                new XElement(x + "border"),
                new XElement(x + "border",
                    new XElement(x + "bottom", new XAttribute("style", "thin"),
                        new XElement(x + "color", new XAttribute("rgb", "FFCBD5E1"))))),
            new XElement(x + "cellStyleXfs", new XAttribute("count", 1),
                new XElement(x + "xf", new XAttribute("numFmtId", 0), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0))),
            new XElement(x + "cellXfs", new XAttribute("count", 5),
                new XElement(x + "xf", new XAttribute("numFmtId", 0), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0), new XAttribute("xfId", 0)),
                new XElement(x + "xf", new XAttribute("numFmtId", 0), new XAttribute("fontId", 1), new XAttribute("fillId", 2), new XAttribute("borderId", 1), new XAttribute("xfId", 0), new XAttribute("applyFont", 1), new XAttribute("applyFill", 1), new XAttribute("applyBorder", 1)),
                new XElement(x + "xf", new XAttribute("numFmtId", 3), new XAttribute("fontId", 0), new XAttribute("fillId", 0), new XAttribute("borderId", 0), new XAttribute("xfId", 0), new XAttribute("applyNumberFormat", 1)),
                new XElement(x + "xf", new XAttribute("numFmtId", 3), new XAttribute("fontId", 1), new XAttribute("fillId", 2), new XAttribute("borderId", 1), new XAttribute("xfId", 0), new XAttribute("applyNumberFormat", 1), new XAttribute("applyFont", 1), new XAttribute("applyFill", 1), new XAttribute("applyBorder", 1)),
                new XElement(x + "xf", new XAttribute("numFmtId", 0), new XAttribute("fontId", 1), new XAttribute("fillId", 2), new XAttribute("borderId", 1), new XAttribute("xfId", 0), new XAttribute("applyFont", 1), new XAttribute("applyFill", 1), new XAttribute("applyBorder", 1))));
}
