// An invoice with a long table, in the fluent layout API: the header row comes back on page 2, the totals span four
// columns and the footer counts the pages. `dotnet run --project samples/Invoice` writes invoice.pdf; all made up.
using System.Globalization;
using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Layout;
using PdfOmnibus.Text;

var accent = Color.Rgb(0.13, 0.33, 0.47);
string Money(decimal amount) => "€ " + amount.ToString("N2", CultureInfo.InvariantCulture);
string[] products = ["Copy paper A4, 500 sheets", "Ballpoint pens, box of 50", "Lever arch files", "Sticky notes, 76 × 76 mm", "Stapler, 25 sheets",
    "Staples 24/6, box of 1000", "Whiteboard markers", "Envelopes C4, pack of 250", "Printer toner, black", "Notebooks A5, ruled", "Scissors, 21 cm"];
var items = Enumerable.Range(0, 48).Select(i => (Name: products[i % products.Length], Quantity: 1 + (i * 7 % 12), Price: 2.35m + (i * 37 % 90 * 0.5m))).ToList();
decimal subtotal = items.Sum(item => item.Quantity * item.Price), vat = Math.Round(subtotal * 0.21m, 2);
var document = new PdfDocument { Info = { Title = "Invoice 2026-0042" } };
document.Compose(PageSize.A4, page =>
{
    page.Margin(56).DefaultTextStyle(text => text with { Size = 9 });
    page.Footer().Text(p => $"Invoice 2026-0042 · page {p.PageNumber} of {p.PageCount}").AlignRight();
    page.Content().Column(column =>
    {
        column.Spacing(16).Item().Row(row =>
        {
            row.RelativeItem().Text(t => { t.Span("Lumen Paper Co.\n").FontSize(16).Bold().FontColor(accent); t.Span("1 Example Street\n1234 AB Exampletown"); });
            row.ConstantItem(180).Text(t => { t.AlignRight().Span("INVOICE\n").FontSize(16).Bold(); t.Span("Number 2026-0042\nDate 30 November 2026"); });
        });
        column.Item().HorizontalRule(1, accent);
        column.Item().Text(t => { t.Span("Bill to\n").Bold(); t.Span("A Customer Ltd.\n2 Sample Road\n5678 CD Sampleville"); });
        column.Item().Table(table =>
        {
            table.Columns(RowWidth.Auto, RowWidth.Relative(), RowWidth.Constant(36), RowWidth.Constant(64), RowWidth.Constant(70)).CellPadding(5);
            void Cells(Func<LayoutSlot> cell, params string[] texts) => texts.Select((text, c) => cell().Text(text).Alignment(c < 2 ? TextAlignment.Start : TextAlignment.Right)).ToList();
            Cells(() => table.HeaderCell(background: accent).DefaultTextStyle(text => text with { FontStyle = FontStyle.Bold, Color = Color.White }), "No.", "Description", "Qty", "Unit price", "Amount");
            foreach (var (item, i) in items.Select((item, i) => (item, i)))
            {
                Cells(() => table.Cell(background: i % 2 == 1 ? Color.Gray(0.95) : null), $"{i + 1}", item.Name, $"{item.Quantity}", Money(item.Price), Money(item.Quantity * item.Price));
            }
            foreach (var (label, amount) in new[] { ("Subtotal", subtotal), ("VAT 21%", vat), ("Total due", subtotal + vat) })
            {
                table.Cell(columnSpan: 4).Text(label).AlignRight();
                table.Cell().Text(Money(amount)).AlignRight();
            }
        });
        column.Item().Text("Please pay within 30 days, quoting the invoice number. Thank you for your order.");
    });
});
document.Save("invoice.pdf");
Console.WriteLine($"Wrote {Path.GetFullPath("invoice.pdf")}: total {Money(subtotal + vat)}");
