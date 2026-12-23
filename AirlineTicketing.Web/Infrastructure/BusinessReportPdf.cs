using System.Globalization;
using AirlineTicketing.DTO;
using AirlineTicketing.Web.Infrastructure.Tickets;
using AirlineTicketing.Web.ViewModels;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using static AirlineTicketing.Web.Infrastructure.UiLanguage;

namespace AirlineTicketing.Web.Infrastructure;

public static class BusinessReportPdf
{
    private const string Ink = "#102E50";
    private const string Muted = "#475B73";
    private const string Line = "#DDE5EF";
    private const string Tint = "#EDF4FC";

    public static byte[] Create(ManagerReportsViewModel model, DateTimeOffset exportedAt, IReadOnlySet<string>? sections = null)
    {
        bool Has(string key) => sections is null || sections.Count == 0 || sections.Contains(key);
        var airline = model.AirlineOptions.FirstOrDefault(option => option.IsSelected)?.Label ?? model.AirlineValue;
        var route = model.RouteOptions.FirstOrDefault(option => option.IsSelected)?.Label ?? model.RouteValue;
        var flight = string.IsNullOrWhiteSpace(model.FlightValue) ? T("Tất cả", "All") : model.FlightValue;
        var timestamp = exportedAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

        return Document.Create(document => document.Page(page =>
        {
            page.Size(PageSizes.A4.Landscape());
            page.Margin(28);
            page.DefaultTextStyle(style => style.FontFamily(VeDienTuPdf.FontFamily).FontSize(9).FontColor(Ink));
            page.Header().BorderBottom(1).BorderColor(Line).PaddingBottom(9).Column(header =>
            {
                header.Spacing(4);
                header.Item().Row(row =>
                {
                    row.RelativeItem().Text("AeroViet").FontSize(12).SemiBold().FontColor("#1655A1");
                    row.AutoItem().Text(T($"Xuất lúc {timestamp} (UTC+7)", $"Exported {timestamp} (UTC+7)")).FontColor(Muted);
                });
                header.Item().Text(T("Báo cáo thống kê & kinh doanh", "Statistics & Business Report")).FontSize(22).Bold();
                header.Item().Text(string.IsNullOrWhiteSpace(model.PeriodBadgeText)
                    ? $"{model.PeriodLabel} · {model.PeriodValue}"
                    : $"{model.PeriodBadgeText} ({model.PeriodValue})").SemiBold();
                header.Item().Text(T($"Hãng: {airline}   |   Tuyến: {route}   |   Chuyến: {flight}",
                    $"Airline: {airline}   |   Route: {route}   |   Flight: {flight}")).FontColor(Muted);
            });

            page.Content().PaddingVertical(12).Column(content =>
            {
                content.Spacing(11);
                if (Has("overview"))
                {
                    content.Item().Background(Tint).Padding(9).Row(row =>
                    {
                        foreach (var metric in model.Kpis)
                        {
                            row.RelativeItem().PaddingRight(8).Column(card =>
                            {
                                card.Spacing(3);
                                card.Item().Text(metric.Label).FontColor(Muted);
                                card.Item().Text(metric.Value).FontSize(12).Bold();
                                card.Item().Text(metric.Meta).FontSize(8).FontColor(Muted);
                            });
                        }
                    });
                    content.Item().Text(model.Note).FontSize(8).FontColor(Muted);
                }

                if (Has("breakdown") && model.Bars.Count > 0)
                {
                    content.Item().Column(trend =>
                    {
                        trend.Spacing(6);
                        trend.Item().Text($"{model.TrendTitle} ({model.TrendSubtitle})").FontSize(12).SemiBold();
                        var barChunks = model.Bars.Chunk(6).ToArray();
                        foreach (var chunk in barChunks)
                        {
                            trend.Item().Row(row =>
                            {
                                foreach (var bar in chunk)
                                {
                                    var barAmount = bar.GrossAmount > 0m || bar.Value == 0m
                                        ? bar.GrossAmount
                                        : bar.Value * model.ScaleFactor;
                                    row.RelativeItem().PaddingRight(4).Background(Tint).Padding(6).Column(cell =>
                                    {
                                        cell.Item().Text(bar.FullLabel ?? bar.Label).FontColor(Muted);
                                        cell.Item().Text(Money.Vnd(barAmount)).SemiBold();
                                    });
                                }
                            });
                        }
                    });
                }

                if (Has("annual-cash"))
                {
                    var annualRows = model.AnnualCash
                        .Select(r => new[]
                        {
                            r.Year.ToString(CultureInfo.InvariantCulture),
                            r.Tickets.ToString("N0", CultureInfo.InvariantCulture),
                            Money.Vnd(r.Income),
                            Money.Vnd(r.Refund),
                            Money.Vnd(r.Discount),
                            Money.Vnd(r.Net)
                        })
                        .ToList();
                    if (model.AnnualCash.Count > 0)
                    {
                        var totalIn = model.AnnualCash.Sum(r => r.Income);
                        var totalOut = model.AnnualCash.Sum(r => r.Refund);
                        var totalDisc = model.AnnualCash.Sum(r => r.Discount);
                        var totalTix = model.AnnualCash.Sum(r => r.Tickets);
                        annualRows.Add([
                            T("Tổng 3 năm", "3-year total"),
                            totalTix.ToString("N0", CultureInfo.InvariantCulture),
                            Money.Vnd(totalIn),
                            Money.Vnd(totalOut),
                            Money.Vnd(totalDisc),
                            Money.Vnd(totalIn - totalOut)
                        ]);
                    }
                    WriteTable(content.Item(),
                        T("Tổng thu và tổng chi hoàn vé · 3 năm gần đây", "Total collections and refunds · last 3 years"),
                        [T("Năm", "Year"), T("Số vé", "Tickets"), T("Tổng thu", "Total collected"), T("Hoàn vé", "Refunded"), T("Giảm giá KM", "Promo discount"), T("Thu ròng", "Net cash")],
                        [0.8f, 0.7f, 1.4f, 1.3f, 1.3f, 1.4f],
                        annualRows, 1);
                }

                if (Has("product-year"))
                {
                    if (model.QuarterlyMatrix is { Rows.Count: > 0 } matrix)
                    {
                        WritePeriodicMatrixPdf(content.Item(), matrix);
                    }

                    WriteProductPeriodTable(content.Item(),
                        T($"Tổng tiền bán sản phẩm theo quý · Năm {model.CurrentYear}", $"Product sales by quarter · {model.CurrentYear}"),
                        T("Quý", "Quarter"),
                        model.CurrentYearProductQuarters);

                    WriteProductPeriodTable(content.Item(),
                        T($"Tổng tiền bán sản phẩm theo tháng · Năm {model.CurrentYear}", $"Product sales by month · {model.CurrentYear}"),
                        T("Tháng", "Month"),
                        model.CurrentYearProductMonths);
                }

                if (Has("product-top"))
                    WriteRankingTable(content.Item(),
                        T($"Top sản phẩm (tuyến bay) bán chạy · {model.PeriodBadgeText}", $"Top product sales (routes) · {model.PeriodBadgeText}"),
                        T("Sản phẩm (Tuyến bay)", "Product (Route)"),
                        T("Số vé", "Tickets"),
                        model.ByProduct,
                        model.ByProductTotal);

                if (Has("employee"))
                    WriteRankingTable(content.Item(),
                        T($"Tổng tiền bán hàng theo nhân viên · {model.PeriodBadgeText}", $"Sales by employee · {model.PeriodBadgeText}"),
                        T("Nhân viên", "Employee"),
                        T("Số GD", "Tx"),
                        model.ByCashier,
                        model.ByCashierTotal);

                if (Has("customer"))
                    WriteRankingTable(content.Item(),
                        T($"Tổng tiền bán hàng theo khách hàng · {model.PeriodBadgeText}", $"Sales by customer · {model.PeriodBadgeText}"),
                        T("Khách hàng", "Customer"),
                        T("Số GD", "Tx"),
                        model.ByCustomer,
                        model.ByCustomerTotal);

                if (Has("promotions"))
                {
                    var promoRows = model.PromotionReports.Select(p => new[]
                    {
                        p.Code,
                        p.Name,
                        p.DiscountRule,
                        p.Uses.ToString("N0", CultureInfo.InvariantCulture),
                        Money.Vnd(p.TotalDiscount),
                        Money.Vnd(p.TotalRevenue)
                    }).ToList();
                    if (model.PromotionReports.Count > 0)
                    {
                        promoRows.Add([
                            T("Tổng cộng", "Total"),
                            string.Empty,
                            string.Empty,
                            model.TotalPromotionUses.ToString("N0", CultureInfo.InvariantCulture),
                            Money.Vnd(model.TotalPromotionDiscount),
                            Money.Vnd(model.TotalPromotionRevenue)
                        ]);
                    }
                    WriteTable(content.Item(),
                        T($"Báo cáo hiệu quả khuyến mãi · {model.PeriodBadgeText}", $"Promotion performance · {model.PeriodBadgeText}"),
                        [T("Mã ưu đãi", "Code"), T("Tên ưu đãi", "Offer"), T("Hình thức", "Rule"),
                            T("Lượt dùng", "Uses"), T("Tổng giảm", "Total discount"), T("Doanh thu đơn", "Order revenue")],
                        [0.9f, 1.5f, 1.5f, 0.7f, 1.2f, 1.2f],
                        promoRows, 3);
                }

                if (Has("payment-source") && model.ByPaymentSource.Count > 0)
                {
                    var totalSrcGross = model.ByPaymentSource.Sum(x => x.GrossAmount);
                    var srcRows = model.ByPaymentSource.Select(s =>
                    {
                        var pct = totalSrcGross > 0 ? Math.Round(s.GrossAmount * 100m / totalSrcGross, 1) : 0m;
                        return new[]
                        {
                            s.Label,
                            s.Transactions.ToString("N0", CultureInfo.InvariantCulture),
                            Money.Vnd(s.GrossAmount),
                            Money.Vnd(s.RefundAmount),
                            Money.Vnd(s.NetAmount),
                            $"{pct:0.#}%"
                        };
                    }).ToList();
                    srcRows.Add([
                        T("Tổng cộng", "Total"),
                        model.ByPaymentSource.Sum(x => x.Transactions).ToString("N0", CultureInfo.InvariantCulture),
                        Money.Vnd(totalSrcGross),
                        Money.Vnd(model.ByPaymentSource.Sum(x => x.RefundAmount)),
                        Money.Vnd(model.ByPaymentSource.Sum(x => x.NetAmount)),
                        totalSrcGross > 0 ? "100%" : "0%"
                    ]);
                    WriteTable(content.Item(),
                        T($"Phân loại doanh thu theo nguồn tiền · {model.PeriodBadgeText}", $"Revenue by payment source · {model.PeriodBadgeText}"),
                        [T("Nguồn tiền", "Payment source"), T("Giao dịch", "Tx"), T("Tổng thu", "Collected"),
                            T("Đã hoàn", "Refunded"), T("Thu ròng", "Net"), T("Tỷ trọng", "Share")],
                        [1.8f, 0.7f, 1.2f, 1.1f, 1.2f, 0.7f],
                        srcRows, 1);
                }

                if (Has("breakdown") && model.PeriodBreakdowns.Count > 0)
                {
                    WriteTable(content.Item(), model.BreakdownTitle,
                        [T("Kỳ con", "Sub-period"), T("Khoảng ngày", "Date range"), T("Vé đã xuất", "Tickets"),
                            T("Doanh thu gộp", "Gross revenue"), T("Đã hoàn", "Refunded"), T("Thu ròng", "Net revenue")],
                        [1.4f, 1.8f, .8f, 1.2f, 1.2f, 1.2f],
                        model.PeriodBreakdowns.Select(item => new[]
                        {
                            item.PeriodName,
                            item.DateRange,
                            item.Tickets.ToString("N0", CultureInfo.InvariantCulture),
                            Money.Vnd(item.GrossAmount),
                            Money.Vnd(item.RefundAmount),
                            Money.Vnd(item.NetAmount)
                        }), 2);
                }

                if (Has("airlines"))
                    WriteTable(content.Item(), model.AirlineTitle,
                        [model.AirlineLabel, T("Đã thu", "Collected"), T("Tỷ trọng", "Share")],
                        [2.2f, 1.2f, 1.1f], model.Airlines.Select(airlineRow => new[] { airlineRow.Name, airlineRow.Amount, airlineRow.ShareText }), 1);

                if (Has("destinations"))
                    WriteTable(content.Item(), T("Địa điểm nổi bật", "Top destinations"),
                        [T("Hạng", "Rank"), T("Điểm đến", "Destination"), T("Tuyến bay đến", "Inbound routes"), T("Doanh thu gộp", "Gross revenue")],
                        [.5f, 1.5f, 2.4f, 1.3f], model.TopDestinations.Select(item => new[]
                        { item.Rank.ToString(), $"{item.City} ({item.Airport})", item.Routes, item.Gross }), 3);

                if (Has("routes"))
                    WriteTable(content.Item(), model.RoutesTitle,
                        [model.RouteLabel, T("Vé đã xuất", "Tickets issued"), T("Doanh thu gộp", "Gross revenue"),
                            T("Đã hoàn", "Refunded"), T("Thu ròng", "Net collections")],
                        [2.2f, .8f, 1.2f, 1.2f, 1.2f],
                        model.Routes.Select(item => new[] { item.Route, item.Tickets, item.Gross, item.Refunded, item.Net }), 1);

                if (Has("flights"))
                    WriteTable(content.Item(), T("Doanh thu theo chuyến bay", "Revenue by flight"),
                        [T("Chuyến bay", "Flight"), T("Khởi hành (UTC+7)", "Departure (UTC+7)"), model.RouteLabel,
                            T("Vé đã xuất", "Tickets issued"), T("Đã thu", "Collected"),
                            T("Đã hoàn", "Refunded"), T("Thu ròng", "Net collections")],
                        [1f, 1.25f, 1.7f, .75f, 1.15f, 1.15f, 1.15f],
                        model.Flights.Select(item => new[] { item.Flight, item.Departure, item.Route, item.Tickets, item.Gross, item.Refunded, item.Net }), 3);
            });

            page.Footer().BorderTop(1).BorderColor(Line).PaddingTop(6).Row(row =>
            {
                row.RelativeItem().Text(T("Báo cáo quản trị nội bộ · AeroViet", "Internal management report · AeroViet")).FontColor(Muted);
                row.AutoItem().Text(text =>
                {
                    text.Span(T("Trang ", "Page "));
                    text.CurrentPageNumber();
                    text.Span(" / ");
                    text.TotalPages();
                });
            });
        })).GeneratePdf();
    }

    private static void WritePeriodicMatrixPdf(IContainer container, PeriodicMatrixReportDTO matrix)
    {
        var dimLabel = matrix.Dimension switch
        {
            "tuyen" => T("Tuyến bay", "Route"),
            "diem-den" => T("Điểm đến", "Destination"),
            _ => T("Hãng hàng không", "Airline")
        };

        if (matrix.Columns.Count <= 5)
        {
            var headers = new List<string> { dimLabel };
            headers.AddRange(matrix.Columns.Select(c => c.Label));
            headers.Add(T("Tổng cộng", "Total"));

            var widths = new List<float> { 1.8f };
            widths.AddRange(matrix.Columns.Select(_ => 1.15f));
            widths.Add(1.3f);

            var rows = matrix.Rows.Select(r =>
            {
                var line = new List<string> { r.Name };
                line.AddRange(r.PeriodGross.Select(Money.Vnd));
                line.Add(Money.Vnd(r.TotalGross));
                return line.ToArray();
            }).ToList();

            var totalLine = new List<string> { T("Tổng tiền vé trong kỳ", "Period total") };
            totalLine.AddRange(matrix.Columns.Select(c => Money.Vnd(c.TotalGross)));
            totalLine.Add(Money.Vnd(matrix.GrandTotalGross));
            rows.Add(totalLine.ToArray());

            WriteTable(container,
                T($"Tiền vé & doanh thu theo kỳ · Năm {matrix.Year}", $"Ticket revenue matrix · {matrix.Year}"),
                headers.ToArray(),
                widths.ToArray(),
                rows,
                1);
            return;
        }

        // > 5 columns (12 months): render two 6-month halves cleanly on landscape A4.
        container.Column(col =>
        {
            col.Spacing(8);
            var slices = new[] { (Start: 0, Count: 6, Title: T("Nửa đầu năm (T1–T6)", "H1 (M1–M6)")), (Start: 6, Count: matrix.Columns.Count - 6, Title: T("Nửa cuối năm (T7–T12)", "H2 (M7–M12)")) };
            foreach (var slice in slices)
            {
                if (slice.Count <= 0) continue;
                var cols = matrix.Columns.Skip(slice.Start).Take(slice.Count).ToArray();
                var headers = new List<string> { dimLabel };
                headers.AddRange(cols.Select(c => c.Label));
                headers.Add(T("Tổng năm", "Year total"));
                var widths = new List<float> { 1.7f };
                widths.AddRange(cols.Select(_ => 1.0f));
                widths.Add(1.2f);
                var rows = matrix.Rows.Select(r =>
                {
                    var line = new List<string> { r.Name };
                    line.AddRange(r.PeriodGross.Skip(slice.Start).Take(slice.Count).Select(Money.Vnd));
                    line.Add(Money.Vnd(r.TotalGross));
                    return line.ToArray();
                }).ToList();
                var totalLine = new List<string> { T("Tổng tiền vé trong kỳ", "Period total") };
                totalLine.AddRange(cols.Select(c => Money.Vnd(c.TotalGross)));
                totalLine.Add(Money.Vnd(matrix.GrandTotalGross));
                rows.Add(totalLine.ToArray());

                WriteTable(col.Item(),
                    T($"Tiền vé theo tháng · {slice.Title} / {matrix.Year}", $"Monthly ticket revenue · {slice.Title} / {matrix.Year}"),
                    headers.ToArray(),
                    widths.ToArray(),
                    rows,
                    1);
            }
        });
    }

    private static void WriteProductPeriodTable(IContainer container, string title, string periodCol, IReadOnlyList<ProductPeriodSale> rows)
    {
        var tableRows = rows.Select(item => new[]
        {
            item.Label,
            item.DateRange,
            item.Tickets.ToString("N0", CultureInfo.InvariantCulture),
            Money.Vnd(item.GrossAmount),
            Money.Vnd(item.RefundAmount),
            Money.Vnd(item.NetAmount)
        }).ToList();

        if (rows.Count > 0)
        {
            tableRows.Add([
                T("Tổng cộng", "Total"),
                "—",
                rows.Sum(x => x.Tickets).ToString("N0", CultureInfo.InvariantCulture),
                Money.Vnd(rows.Sum(x => x.GrossAmount)),
                Money.Vnd(rows.Sum(x => x.RefundAmount)),
                Money.Vnd(rows.Sum(x => x.NetAmount))
            ]);
        }

        WriteTable(container, title,
            [periodCol, T("Khoảng ngày", "Date range"), T("Số vé", "Tickets"),
                T("Tổng tiền bán", "Product sales"), T("Đã hoàn", "Refunded"), T("Thu ròng", "Net")],
            [1.2f, 1.8f, 0.8f, 1.3f, 1.2f, 1.3f],
            tableRows, 2);
    }

    private static void WriteRankingTable(
        IContainer container,
        string title,
        string subjectLabel,
        string countLabel,
        IReadOnlyList<SalesTotal> rows,
        decimal total)
    {
        var denom = total > 0m ? total : rows.Sum(r => r.Amount);
        var formatted = rows.Select((r, index) =>
        {
            var share = denom > 0m ? (r.Amount * 100m / denom).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "0%";
            return new[]
            {
                (index + 1).ToString(CultureInfo.InvariantCulture),
                r.Label,
                r.Count.ToString("N0", CultureInfo.InvariantCulture),
                Money.Vnd(r.Amount),
                share
            };
        });

        WriteTable(container, title,
            [T("Hạng", "Rank"), subjectLabel, countLabel, T("Tổng tiền bán", "Sales amount"), T("Tỷ trọng", "Share")],
            [0.6f, 2.4f, 0.8f, 1.4f, 0.9f],
            formatted, 2);
    }

    private static void WriteTable(IContainer container, string title, string[] labels, float[] widths,
        IEnumerable<string[]> rows, int firstNumericColumn)
    {
        container.Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                foreach (var width in widths) columns.RelativeColumn(width);
            });
            table.Header(header =>
            {
                header.Cell().ColumnSpan((uint)labels.Length).PaddingBottom(5).Text(title).FontSize(12).SemiBold();
                for (var i = 0; i < labels.Length; i++)
                {
                    var cell = header.Cell().Background(Tint).Padding(6);
                    (i >= firstNumericColumn ? cell.AlignRight() : cell).Text(labels[i]).SemiBold();
                }
            });
            var hasRows = false;
            foreach (var row in rows)
            {
                hasRows = true;
                for (var i = 0; i < row.Length; i++)
                {
                    var cell = table.Cell().BorderBottom(1).BorderColor(Line).Padding(6);
                    (i >= firstNumericColumn ? cell.AlignRight() : cell).Text(row[i]);
                }
            }
            if (!hasRows)
                table.Cell().ColumnSpan((uint)labels.Length).Padding(6)
                    .Text(T("Không có dữ liệu theo bộ lọc.", "No data matches the selected filters.")).FontColor(Muted);
        });
    }
}
