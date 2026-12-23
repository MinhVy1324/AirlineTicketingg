using AirlineTicketing.Web.Infrastructure.Tickets;
using AirlineTicketing.Web.ViewModels;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using static AirlineTicketing.Web.Infrastructure.UiLanguage;

namespace AirlineTicketing.Web.Infrastructure;

public static class InvoicePdf
{
    private const string Ink = "#102E50";
    private const string Muted = "#475B73";
    private const string Line = "#DDE5EF";
    private const string Tint = "#EDF4FC";
    private const string Accent = "#1655A1";

    public static byte[] Create(InvoiceDetail invoice)
    {
        var booking = invoice.Booking;
        var printedAt = InvoiceDetail.DateTimeText(DateTimeOffset.UtcNow);
        var buyerName = (booking.TenLienHe ?? booking.KhachHang.HoTen).ToUpperInvariant();
        var buyerEmail = booking.EmailLienHe ?? booking.KhachHang.Email;
        var buyerPhone = string.IsNullOrWhiteSpace(booking.SoDienThoaiLienHe)
            ? (string.IsNullOrWhiteSpace(booking.KhachHang.SoDienThoai) ? "—" : booking.KhachHang.SoDienThoai)
            : booking.SoDienThoaiLienHe;
        var passengerCount = booking.Ves.Select(v => v.HanhKhachId).Distinct().Count();
        var legCount = booking.Ves.Select(v => v.ChuyenBayId).Distinct().Count();
        var totalTickets = booking.Ves.Count;

        var totals = new[]
        {
            (T("Tổng hóa đơn", "Invoice total"), booking.TongTien),
            (T("Đã thu", "Collected"), invoice.Collected),
            (T("Đã hoàn", "Refunded"), invoice.Refunded),
            (T("Thực thu ròng", "Net collected"), invoice.NetCollected)
        };

        return Document.Create(document => document.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(34);
            page.DefaultTextStyle(style => style.FontFamily(VeDienTuPdf.FontFamily).FontSize(9).FontColor(Ink));

            page.Header().PaddingBottom(14).BorderBottom(1).BorderColor(Line).Row(row =>
            {
                row.RelativeItem().Column(left =>
                {
                    left.Spacing(4);
                    left.Item().Text("AeroViet").FontSize(15).SemiBold().FontColor(Accent);
                    left.Item().Text(T("HÓA ĐƠN BÁN VÉ MÁY BAY", "AIRLINE TICKET INVOICE")).FontSize(20).Bold();
                    left.Item().Text(T("Chứng từ chi tiết giá vé, phí dịch vụ, giảm giá và hoàn tiền", "Itemized airline ticket invoice and payment record"))
                        .FontSize(9).FontColor(Muted);
                });
                row.AutoItem().AlignRight().Column(right =>
                {
                    right.Spacing(3);
                    right.Item().AlignRight().Text($"{T("Số HĐ", "Invoice no.")}: HD-{booking.MaDatVe}").FontSize(10).SemiBold();
                    right.Item().AlignRight().Text($"PNR: {booking.MaDatVe}").FontSize(10).SemiBold().FontColor(Accent);
                    right.Item().AlignRight().Text($"{T("Trạng thái", "Status")}: {invoice.InvoiceStatusText}").FontSize(8.5f).SemiBold();
                    right.Item().AlignRight().Text($"{T("Xuất in", "Printed")}: {printedAt} (UTC+7)").FontSize(8).FontColor(Muted);
                });
            });

            page.Content().PaddingVertical(14).Column(content =>
            {
                content.Spacing(12);

                content.Item().Border(1).BorderColor(Line).Padding(10).Row(row =>
                {
                    row.RelativeItem().PaddingRight(12).Column(left =>
                    {
                        left.Spacing(3);
                        left.Item().Text(T("THÔNG TIN KHÁCH HÀNG", "CUSTOMER DETAILS")).FontSize(8).SemiBold().FontColor(Muted);
                        left.Item().Text($"{T("Khách hàng", "Customer")}: {buyerName}").SemiBold();
                        left.Item().Text($"Email: {buyerEmail}");
                        left.Item().Text($"{T("Điện thoại", "Phone")}: {buyerPhone}");
                    });
                    row.RelativeItem().Column(right =>
                    {
                        right.Spacing(3);
                        right.Item().Text(T("THÔNG TIN ĐẶT CHỖ", "BOOKING DETAILS")).FontSize(8).SemiBold().FontColor(Muted);
                        right.Item().Text($"{T("Ngày đặt", "Booked")}: {InvoiceDetail.DateTimeText(booking.NgayDat)} (UTC+7)");
                        if (booking.NgayXacNhan is { } confirmed)
                            right.Item().Text($"{T("Xác nhận", "Confirmed")}: {InvoiceDetail.DateTimeText(confirmed)} (UTC+7)");
                        right.Item().Text($"{T("Phương thức TT", "Payment")}: {invoice.PrimaryPaymentMethodLabel}");
                        right.Item().Text($"{T("Hành khách / chặng bay", "Passengers / legs")}: {passengerCount} / {legCount}");
                    });
                });

                content.Item().Background(Tint).Padding(10).Row(row =>
                {
                    foreach (var (label, amount) in totals)
                    {
                        row.RelativeItem().PaddingRight(6).Column(metric =>
                        {
                            metric.Spacing(4);
                            metric.Item().Text(label).FontColor(Muted);
                            metric.Item().Text(invoice.Amount(amount)).FontSize(11).Bold();
                        });
                    }
                });

                content.Item().Text(T("Chi tiết vé và loại vé", "Tickets and ticket classes")).FontSize(12).SemiBold();
                content.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn(1.65f);
                        columns.RelativeColumn(1.25f);
                        columns.RelativeColumn(1.75f);
                        columns.RelativeColumn(0.95f);
                        columns.RelativeColumn(1.2f);
                    });
                    table.Header(header =>
                    {
                        Header(header.Cell(), T("Mã vé / hành khách", "Ticket / passenger"));
                        Header(header.Cell(), T("Loại vé", "Ticket class"));
                        Header(header.Cell(), T("Chuyến, giờ bay & ghế", "Flight, schedule & seat"));
                        Header(header.Cell(), T("Trạng thái", "Status"));
                        Header(header.Cell(), T("Giá vé & phí", "Fare & fees"), right: true);
                    });
                    foreach (var ticket in booking.Ves.OrderBy(ticket => ticket.ChuyenBay.GioKhoiHanh).ThenBy(ticket => ticket.Id))
                    {
                        var route = ticket.ChuyenBay.TuyenBay;
                        var seat = string.IsNullOrWhiteSpace(ticket.SoGhe) ? "-" : ticket.SoGhe;
                        var dep = InvoiceDetail.DateTimeText(ticket.ChuyenBay.GioKhoiHanh);
                        var className = InvoiceDetail.TicketClassName(ticket.HangVe);
                        var paxType = InvoiceDetail.PassengerTypeName(ticket.LoaiHanhKhach);
                        Cell(table.Cell(), $"{ticket.MaVe}\n{ticket.HanhKhach.HoTen.ToUpperInvariant()}");
                        Cell(table.Cell(), $"{className}\n{paxType}");
                        Cell(table.Cell(), $"{ticket.ChuyenBay.SoHieu} · {route.SanBayDi.MaSanBay} → {route.SanBayDen.MaSanBay}\n{dep} · {T("Ghế", "Seat")} {seat}\n{T("Xách tay", "Cabin")} {ticket.HanhLyXachTayKg}kg · {T("Ký gửi", "Checked")} {ticket.HanhLyKyGuiKg}kg");
                        Cell(table.Cell(), InvoiceDetail.TicketState(ticket.TrangThai));
                        Cell(table.Cell(), $"{invoice.Amount(ticket.GiaVe)}\n{T("Phí", "Fees")} {invoice.Amount(InvoiceDetail.Fees(ticket))}", right: true);
                    }
                });

                content.Item().Text(T("Bảng kê chi tiết số tiền hóa đơn", "Itemized invoice amount breakdown")).FontSize(12).SemiBold();
                content.Item().Border(1).BorderColor(Line).Padding(10).Column(breakdown =>
                {
                    breakdown.Spacing(4);
                    void LineItem(string label, string value, bool bold = false, string? color = null)
                    {
                        breakdown.Item().Row(r =>
                        {
                            var left = r.RelativeItem().Text(label);
                            var right = r.AutoItem().AlignRight().Text(value);
                            if (bold) { left.SemiBold(); right.Bold(); }
                            if (color is not null) right.FontColor(color);
                        });
                    }
                    LineItem(T($"Giá vé cơ bản ({totalTickets} vé)", $"Base fare ({totalTickets} tickets)"), invoice.Amount(invoice.BaseFareTotal));
                    LineItem(T("Thuế & phí sân bay", "Taxes & airport fees"), invoice.Amount(invoice.TaxTotal));
                    LineItem(T("Phí dịch vụ", "Service fee"), invoice.Amount(invoice.ServiceFeeTotal));
                    LineItem(T("Phí hành lý ký gửi mua thêm", "Extra baggage fee"), invoice.Amount(invoice.BaggageFeeTotal));
                    if (invoice.SeatFeeTotal > 0m)
                        LineItem(T("Phí chọn chỗ ngồi", "Seat selection fee"), invoice.Amount(invoice.SeatFeeTotal));
                    if (invoice.ChangeFeeTotal > 0m)
                        LineItem(T("Phí đổi vé đã thu", "Change fee collected"), invoice.Amount(invoice.ChangeFeeTotal));
                    breakdown.Item().PaddingVertical(2).LineHorizontal(0.8f).LineColor(Line);
                    LineItem(T("Tạm tính", "Subtotal"), invoice.Amount(invoice.SubtotalBeforeDiscount), bold: true);
                    var promoLabel = invoice.DiscountTotal > 0m && !string.IsNullOrWhiteSpace(booking.MaKhuyenMai)
                        ? T($"Phí giảm giá / Khuyến mãi ({booking.MaKhuyenMai})", $"Discount ({booking.MaKhuyenMai})")
                        : T("Phí giảm giá / Khuyến mãi", "Promotion discount");
                    LineItem(promoLabel, invoice.DiscountTotal > 0m ? $"−{invoice.Amount(invoice.DiscountTotal)}" : invoice.Amount(0m),
                        bold: invoice.DiscountTotal > 0m, color: invoice.DiscountTotal > 0m ? "#B42318" : null);
                    breakdown.Item().PaddingVertical(2).LineHorizontal(1.2f).LineColor(Accent);
                    LineItem(T("Tổng thanh toán sau giảm", "Total after discount"), invoice.Amount(booking.TongTien), bold: true, color: "#0E7050");
                });

                content.Item().Text(T("Giao dịch đã hoàn tất", "Completed transactions")).FontSize(12).SemiBold();
                content.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn(2.05f);
                        columns.RelativeColumn(1.4f);
                        columns.RelativeColumn();
                    });
                    table.Header(header =>
                    {
                        Header(header.Cell(), T("Giao dịch", "Transaction"));
                        Header(header.Cell(), T("Thời điểm (UTC+7)", "Time (UTC+7)"));
                        Header(header.Cell(), T("Số tiền", "Amount"), right: true);
                    });
                    void Transaction(string kind, string provider, string? reference, DateTimeOffset time, decimal amount)
                    {
                        Cell(table.Cell(), $"{kind} · {provider}\n{reference ?? "-"}");
                        Cell(table.Cell(), InvoiceDetail.DateTimeText(time));
                        Cell(table.Cell(), invoice.Amount(amount), right: true);
                    }
                    foreach (var payment in invoice.Collections)
                        Transaction(T("Thu", "Collection"), payment.NhaCungCap, payment.MaGiaoDich,
                            payment.NgayHoanTat ?? payment.NgayTao, payment.SoTien);
                    foreach (var refund in invoice.Refunds)
                        Transaction(T("Hoàn", "Refund"), refund.NhaCungCap, refund.MaGiaoDich,
                            refund.NgayHoanTat ?? refund.NgayTao, refund.SoTien);
                });

                content.Item().Text(T(
                    "Giá vé, thuế phí, phí dịch vụ và ưu đãi đối chiếu trực tiếp từ hồ sơ đặt chỗ và vé đã phát hành.",
                    "Fares, taxes, service fees and discounts come directly from the booking and issued ticket records."))
                    .FontSize(8).FontColor(Muted);

                content.Item().PaddingTop(14).Row(signatures =>
                {
                    signatures.RelativeItem().AlignCenter().Column(left =>
                    {
                        left.Item().AlignCenter().Text(T("Khách hàng", "Customer")).SemiBold();
                        left.Item().AlignCenter().Text(T("(Ký, ghi rõ họ tên)", "(Signature & full name)")).FontSize(8).FontColor(Muted);
                    });
                    signatures.RelativeItem().AlignCenter().Column(right =>
                    {
                        right.Item().AlignCenter().Text(T("Người lập hóa đơn", "Prepared by")).SemiBold();
                        right.Item().AlignCenter().Text(T("(Ký, ghi rõ họ tên)", "(Signature & full name)")).FontSize(8).FontColor(Muted);
                    });
                });
            });

            page.Footer().PaddingTop(6).BorderTop(1).BorderColor(Line).PaddingTop(8).Row(row =>
            {
                row.RelativeItem().Text(T("Hóa đơn và chứng từ thanh toán · AeroViet", "Invoice & payment record · AeroViet")).FontColor(Muted);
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

    private static void Header(IContainer cell, string text, bool right = false)
    {
        var content = cell.Background(Tint).Padding(7);
        (right ? content.AlignRight() : content).Text(text).SemiBold();
    }

    private static void Cell(IContainer cell, string text, bool right = false)
    {
        var content = cell.BorderBottom(1).BorderColor(Line).Padding(7);
        (right ? content.AlignRight() : content).Text(text);
    }
}
