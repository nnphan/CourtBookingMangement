using System.Globalization;
using CourtBookingManagement.Application.Sales.Models.Responses;
using CourtBookingManagement.Application.Sales.Services;
using PdfSharpCore.Drawing;
using PdfSharpCore.Fonts;
using PdfSharpCore.Pdf;

namespace CourtBookingManagement.Infrastructure.Sales;

public sealed class PdfInvoiceGenerator : IInvoicePdfGenerator
{
    private const string BrandName = "LN BADMINTION";
    private const string LogoResource = "CourtBookingManagement.Infrastructure.Assets.ln-badmintion.png";
    private const double Left = 30;
    private const double Right = 565;
    private const double LineHeight = 15;
    private const double TotalsHeight = 242;
    private static readonly Lazy<bool> ConfigureFonts = new(() =>
    {
        GlobalFontSettings.FontResolver = new NotoSansFontResolver();
        return true;
    });
    private static readonly CultureInfo VietnameseCulture = CultureInfo.GetCultureInfo("vi-VN");
    private static readonly TimeSpan VietnamTimeOffset = TimeSpan.FromHours(7);
    private static readonly XColor Green = XColor.FromArgb(13, 109, 54);
    private static readonly XColor Red = XColor.FromArgb(187, 33, 33);
    private static readonly XColor Gray = XColor.FromArgb(200, 200, 200);
    private static readonly XStringFormat AlignRight = new() { Alignment = XStringAlignment.Far };

    public byte[] Generate(InvoiceSnapshotResponse invoice)
    {
        _ = ConfigureFonts.Value;

        using var document = new PdfDocument();
        document.Info.Title = $"Hóa đơn bán hàng {invoice.InvoiceNumber} | {BrandName}";
        using var logo = XImage.FromStream(() => typeof(PdfInvoiceGenerator).Assembly.GetManifestResourceStream(LogoResource)
            ?? throw new InvalidOperationException($"Missing invoice logo '{LogoResource}'."));
        var issuedAt = new DateTimeOffset(DateTime.SpecifyKind(invoice.IssuedAt, DateTimeKind.Utc))
            .ToOffset(VietnamTimeOffset);
        var date = issuedAt.ToString("dd/MM/yyyy", VietnameseCulture);
        var body = new XFont("Noto Sans", 11, XFontStyle.Regular);

        PdfPage page = AddPage(document);
        var graphics = XGraphics.FromPdfPage(page);
        try
        {
            var y = DrawHeader(graphics, invoice, logo, body);
            foreach (var item in invoice.Items)
            {
                var nameLines = WrapText(graphics, item.ProductName, body, 212);
                var rowHeight = Math.Max(31, nameLines.Count * LineHeight + 13);
                if (y + rowHeight > page.Height.Point - 36)
                {
                    graphics.Dispose();
                    page = AddPage(document);
                    graphics = XGraphics.FromPdfPage(page);
                    y = DrawHeader(graphics, invoice, logo, body);
                }

                DrawItem(graphics, item, date, body, nameLines, y, rowHeight);
                y += rowHeight;
            }

            if (y + TotalsHeight > page.Height.Point - 30)
            {
                graphics.Dispose();
                page = AddPage(document);
                graphics = XGraphics.FromPdfPage(page);
                DrawBrandHeader(graphics, invoice, logo, body);
                y = 238;
            }

            DrawTotals(graphics, invoice, issuedAt, body, y);
        }
        finally
        {
            graphics.Dispose();
        }

        using var output = new MemoryStream();
        document.Save(output, closeStream: false);
        return output.ToArray();
    }

    private static PdfPage AddPage(PdfDocument document)
    {
        var page = document.AddPage();
        page.Size = PdfSharpCore.PageSize.A4;
        return page;
    }

    private static void DrawBrandHeader(XGraphics graphics, InvoiceSnapshotResponse invoice, XImage logo, XFont body)
    {
        const double logoSize = 89;
        graphics.DrawImage(logo, (Left + Right - logoSize) / 2, 21, logoSize, logoSize);
        DrawCentered(graphics, BrandName, new XFont("Noto Sans", 28, XFontStyle.Bold), XBrushes.Black, 127, 34);
        DrawCentered(graphics, "HÓA ĐƠN BÁN HÀNG", new XFont("Noto Sans", 29, XFontStyle.Bold),
            new XSolidBrush(Green), 171, 36);
        DrawCentered(graphics, $"Thu ngân: {invoice.CashierName}", body, XBrushes.Black, 205, 19);
        DrawCentered(graphics, $"Mã đơn hàng: {invoice.OrderCode ?? invoice.SalesOrderId.ToString()}",
            body, XBrushes.Black, 224, 19);
    }

    private static double DrawHeader(XGraphics graphics, InvoiceSnapshotResponse invoice, XImage logo, XFont body)
    {
        DrawBrandHeader(graphics, invoice, logo, body);
        const double top = 246;
        DrawRule(graphics, top);
        var heading = new XFont("Noto Sans", 12, XFontStyle.Bold);
        DrawCell(graphics, "Ngày", heading, XBrushes.Black, 37, 87, top, 31);
        DrawCell(graphics, "Dịch vụ", heading, XBrushes.Black, 132, 212, top, 31);
        DrawCell(graphics, "Đ.Giá", heading, XBrushes.Black, 352, 75, top, 31, AlignRight);
        DrawCell(graphics, "SL", heading, XBrushes.Black, 432, 38, top, 31, AlignRight);
        DrawCell(graphics, "T.Tiền", heading, XBrushes.Black, 476, 82, top, 31, AlignRight);
        DrawRule(graphics, top + 31);
        return top + 31;
    }

    private static void DrawItem(
        XGraphics graphics, InvoiceSnapshotItemResponse item, string date, XFont font,
        IReadOnlyList<string> nameLines, double y, double height)
    {
        DrawCell(graphics, date, font, XBrushes.Black, 37, 87, y, 31);
        for (var line = 0; line < nameLines.Count; line++)
        {
            DrawCell(graphics, nameLines[line], font, XBrushes.Black, 132, 212, y + line * LineHeight, 31);
        }
        DrawCell(graphics, FormatMoney(item.UnitPrice), font, XBrushes.Black, 352, 75, y, 31, AlignRight);
        DrawCell(graphics, item.Quantity.ToString("0.###", VietnameseCulture), font, XBrushes.Black,
            432, 38, y, 31, AlignRight);
        DrawCell(graphics, FormatMoney(item.LineTotal), font, XBrushes.Black, 476, 82, y, 31, AlignRight);
        DrawRule(graphics, y + height);
    }

    private static void DrawTotals(
        XGraphics graphics, InvoiceSnapshotResponse invoice, DateTimeOffset issuedAt, XFont body, double y)
    {
        var green = new XSolidBrush(Green);
        var bold = new XFont("Noto Sans", 13, XFontStyle.Bold);
        var due = new XFont("Noto Sans", 17, XFontStyle.Bold);

        DrawTotalRow(graphics, "Tổng tiền đơn trước giảm giá", FormatMoney(invoice.SubtotalAmount), body, XBrushes.Black, y, 28);
        y += 28;
        DrawTotalRow(graphics, "Tổng giảm giá dịch vụ",
            invoice.DiscountAmount > 0 ? $"-{FormatMoney(invoice.DiscountAmount)}" : FormatMoney(0),
            body, new XSolidBrush(Red), y, 26);
        y += 26;
        DrawRule(graphics, y, XDashStyle.Dash);
        DrawTotalRow(graphics, "Tổng tiền đơn", FormatMoney(invoice.TotalAmount), bold, green, y, 31);
        y += 31;
        DrawRule(graphics, y);
        DrawTotalRow(graphics, "Tổng cần T.Toán", FormatMoney(invoice.TotalAmount), due, green, y, 34);
        y += 34;
        DrawRule(graphics, y);

        y += 15;
        if (invoice.PaymentMethodCode == "BANK_TRANSFER")
        {
            DrawCentered(graphics, "Nội dung chuyển khoản: “Mã đơn hàng + Số điện thoại”", body, XBrushes.Black, y, 20);
            y += 21;
        }

        if (invoice.IsBookingSale)
        {
            DrawCentered(graphics, "Lưu ý: Quý khách khi hủy sân sau khi đã đặt sẽ không được hoàn tiền.",
                body, XBrushes.Black, y, 20);
            y += 21;
        }

        DrawRule(graphics, y);
        DrawCentered(graphics, $"© {BrandName} - Phần mềm quản lý & đặt lịch sân cầu lông", body, XBrushes.Black, y + 12, 21);
        DrawCentered(graphics, issuedAt.ToString("HH:mm - dd/MM/yyyy", VietnameseCulture),
            body, XBrushes.Black, y + 33, 20);
    }

    private static void DrawTotalRow(
        XGraphics graphics, string label, string value, XFont font, XBrush brush, double y, double height)
    {
        DrawCell(graphics, label, font, brush, 37, 320, y, height);
        DrawCell(graphics, value, font, brush, 360, 198, y, height, AlignRight);
    }

    private static void DrawRule(XGraphics graphics, double y, XDashStyle dash = XDashStyle.Solid) =>
        graphics.DrawLine(new XPen(Gray, 0.6) { DashStyle = dash }, Left, y, Right, y);

    private static void DrawCentered(
        XGraphics graphics, string text, XFont font, XBrush brush, double y, double height) =>
        DrawCell(graphics, text, font, brush, Left, Right - Left, y - height / 2, height, XStringFormats.TopCenter);

    private static void DrawCell(
        XGraphics graphics, string text, XFont font, XBrush brush,
        double x, double width, double y, double height, XStringFormat? format = null)
    {
        var textWidth = graphics.MeasureString(text, font).Width;
        if (textWidth > width)
        {
            font = new XFont(font.Name, font.Size * width / textWidth, font.Style);
        }
        var top = y + (height - graphics.MeasureString(text, font).Height) / 2;
        graphics.DrawString(text, font, brush, new XRect(x, top, width, height), format ?? XStringFormats.TopLeft);
    }

    private static List<string> WrapText(XGraphics graphics, string text, XFont font, double width)
    {
        var lines = new List<string>();
        var current = string.Empty;
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = current.Length == 0 ? word : $"{current} {word}";
            if (current.Length > 0 && graphics.MeasureString(candidate, font).Width > width)
            {
                lines.Add(current);
                current = word;
            }
            else
            {
                current = candidate;
            }
        }
        if (current.Length > 0)
        {
            lines.Add(current);
        }
        return lines;
    }

    private static string FormatMoney(decimal amount) =>
        $"{amount.ToString("#,##0.##", VietnameseCulture)} ₫";
}
