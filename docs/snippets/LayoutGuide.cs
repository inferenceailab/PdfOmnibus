using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Layout;
using PdfOmnibus.Text;

namespace Snippets;

/// <summary>The examples of docs/site/guide/layout.md.</summary>
internal static class LayoutGuide
{
    public static void Run()
    {
        #region page
        var document = new PdfDocument();
        document.Compose(PageSize.A4, page =>
        {
            page.Margin(56);
            page.DefaultTextStyle(text => text with { Family = FontFamily.Times, Size = 11 });
            page.Header().PerPage((p, header) =>
            {
                if (p.PageNumber > 1)
                {
                    header.Text("A report").FontSize(8).AlignRight();
                }
            });
            page.Footer().Text(p => $"Page {p.PageNumber} of {p.PageCount}").FontSize(8).AlignCenter();
            page.Content().Column(column => Report(column));
        });
        document.Save("report.pdf");
        #endregion

        Elements();
    }

    #region content
    private static void Report(ColumnBuilder column)
    {
        var accent = Color.Rgb(0.13, 0.33, 0.47);
        column.Spacing(10);
        column.Item().Text("A report").FontFamily(FontFamily.Helvetica).FontSize(22).Bold().FontColor(accent);
        column.Item().Text(text =>
        {
            text.Justify();
            text.Span("Text is a list of spans: ");
            text.Span("bold").Bold();
            text.Span(", ");
            text.Span("italic").Italic();
            text.Span(", any size or color, broken into lines and across pages.");
        });

        // Two columns side by side, the left one twice as wide.
        column.Item().Row(row =>
        {
            row.Spacing(12);
            row.RelativeItem(2).Background(Color.Gray(0.95)).Padding(8).Text("A note on a gray background.");
            row.RelativeItem().Border(0.5, accent).Padding(8).Text("A box with a border.");
        });

        // A table whose header row comes back on every page it continues on.
        column.Item().Table(table =>
        {
            table.Columns(RowWidth.Constant(40), RowWidth.Relative(), RowWidth.Constant(80)).CellPadding(4);
            table.HeaderCell(background: accent).Text("No.").Bold().FontColor(Color.White);
            table.HeaderCell(background: accent).Text("Item").Bold().FontColor(Color.White);
            table.HeaderCell(background: accent).Text("Amount").Bold().FontColor(Color.White).AlignRight();
            for (int i = 1; i <= 60; i++)
            {
                Color? shade = i % 2 == 0 ? Color.Gray(0.95) : null;
                table.Cell(background: shade).Text($"{i}");
                table.Cell(background: shade).Text($"Item {i}");
                table.Cell(background: shade).Text($"{i * 12.5:0.00}").AlignRight();
            }

            table.Cell(columnSpan: 2).Text("Total").Bold().AlignRight();
            table.Cell().Text($"{Enumerable.Range(1, 60).Sum(i => i * 12.5):0.00}").Bold().AlignRight();
        });

        column.Item().PageBreak();
        column.Item().Text("This starts a new page.");
    }
    #endregion

    private static void Elements()
    {
        #region elements
        // The same engine without the builders: elements, put together and rendered.
        var body = new TextStyle(StandardFont.Helvetica, 11);
        var content = new Column(
        [
            new TextElement("Elements", new TextStyle(StandardFont.HelveticaBold, 18)),
            new Padding(new Background(new TextElement("Padding inside a background.", body), Color.Gray(0.9)), 6),
            new Row([(RowWidth.Relative(), new TextElement("Left", body)), (RowWidth.Relative(), new TextElement("Right", body))], spacing: 12),
        ], spacing: 8);

        var document = new PdfDocument();
        LayoutRenderer.Render(document, content, new PageTemplate(PageSize.A5, margin: 36));
        document.Save("elements.pdf");
        #endregion
    }
}
