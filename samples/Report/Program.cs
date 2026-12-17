// A multi-page report, written with the fluent layout API: a title page, chapters that each start a new page, and an
// appendix whose table of paper sizes breaks across pages by itself, its header row repeated. Every page after the
// title has a running header, and every page says "Page X of Y" in its footer.
//
//     dotnet run --project samples/Report
//
// Writes report.pdf.
using System.Globalization;
using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Layout;

const string Title = "How PdfOmnibus lays out a document";
var accent = Color.Rgb(0.1, 0.3, 0.6);
TextFormat Small(TextFormat text) => text with { Family = FontFamily.Helvetica, Size = 8 };

// A chapter: a numbered heading over a rule, then its paragraphs, justified.
void Chapter(ColumnBuilder column, string number, string title, params Action<TextBuilder>[] paragraphs)
{
    column.Item().PageBreak();
    column.Item().Text(text =>
    {
        text.FontFamily(FontFamily.Helvetica).FontSize(18).Bold();
        text.Span(number + "   ").FontColor(accent);
        text.Span(title);
    });
    column.Item().HorizontalRule(1, accent);
    foreach (Action<TextBuilder> paragraph in paragraphs)
    {
        column.Item().Text(text => paragraph(text.Justify().LineSpacing(1.25)));
    }
}

// The ISO 216 A and B series and the ISO 269 C series: each size is the one before halved across its longer side,
// rounded down to the millimetre.
IEnumerable<(string Name, int Width, int Height)> Series(char letter, int width, int height)
{
    for (int n = 0; n <= 10; n++)
    {
        yield return ($"{letter}{n}", width, height);
        (width, height) = (height / 2, width);
    }
}

string Points(int millimetres) => (millimetres * 72 / 25.4).ToString("0.0", CultureInfo.InvariantCulture);
var sizes = Series('A', 841, 1189).Concat(Series('B', 1000, 1414)).Concat(Series('C', 917, 1297)).ToList();

var document = new PdfDocument { Info = { Title = Title } };
IReadOnlyList<PdfPage> pages = document.Compose(PageSize.A4, page =>
{
    page.Margin(64).Spacing(header: 24, footer: 12).DefaultTextStyle(text => text with { Family = FontFamily.Times, Size = 11 });
    page.Header().PerPage((p, header) =>
    {
        if (p.PageNumber > 1)
        {
            header.DefaultTextStyle(Small).Column(column =>
            {
                column.Spacing(4).Item().Row(row =>
                {
                    row.RelativeItem().Text(Title);
                    row.AutoItem().Text("PdfOmnibus layout sample");
                });
                column.Item().HorizontalRule(0.5, Color.Gray(0.6));
            });
        }
    });
    page.Footer().DefaultTextStyle(Small).Text(p => $"Page {p.PageNumber} of {p.PageCount}").AlignCenter();
    page.Content().Column(column =>
    {
        column.Spacing(10);
        column.Item().Spacer(220);
        column.Item().Text(Title).FontFamily(FontFamily.Helvetica).FontSize(28).Bold();
        column.Item().Text("A report written by the layout engine it describes").FontSize(14).Italic().FontColor(accent);

        Chapter(column, "1", "Measuring and drawing",
            t =>
            {
                t.Span("Every piece of a layout, from a word to a table, is an ");
                t.Span("element").Italic();
                t.Span(", laid out in two steps. ");
                t.Span("Measuring").Bold();
                t.Span(" asks an element what it can draw in the space offered: nothing more, all of it, a part of it, or nothing at all because it doesn't fit. ");
                t.Span("Drawing").Bold();
                t.Span(" then draws what the measurement promised, and the element remembers how far it got.");
            },
            t => t.Span("Measuring changes nothing, so a container can ask its children as often as it needs: a row measures each item in its own width, "
                + "a column keeps asking until the page is full. Only drawing moves an element on, and only by as much as it said would fit."));
        Chapter(column, "2", "Pages",
            t =>
            {
                t.Span("The renderer offers each page's content area to the layout. An element that fits ");
                t.Span("in part").Italic();
                t.Span(" draws that part and ends the page; the rest waits for the next. One that doesn't fit ");
                t.Span("at all").Italic();
                t.Span(" moves to the next page whole, as a heading should rather than be left alone at the bottom of a page.");
            },
            t => t.Span("A page template puts a header and a footer on every page and gives the content the space between them. They are laid out anew "
                + "for each page, so they can change from page to page: this report leaves its header off the title page, and its footer counts the pages."),
            t =>
            {
                t.Span("To say ");
                t.Span("of Y").Italic();
                t.Span(", the renderer must know Y before it draws. It lays the document out first without drawing, to count the pages, "
                    + "and again with that count until the count stays the same; then it draws for real.");
            });
        Chapter(column, "3", "Containers",
            t =>
            {
                t.Span("Containers arrange other elements. A ");
                t.Span("column").Bold();
                t.Span(" stacks them, a ");
                t.Span("row").Bold();
                t.Span(" puts them side by side, and a ");
                t.Span("table").Bold();
                t.Span(" lines them up in both directions, its cells spanning columns and rows. Padding, a background, a border and alignment "
                    + "wrap a single element, and a fixed size gives it a width or a height of its own.");
            },
            t => t.Span("A container breaks across pages as its children do: a column ends the page inside the child that fits in part, a row as soon as "
                + "any of its items does, and a table between its rows, drawing its header rows again at the top of the next page."));
        Chapter(column, "4", "Text",
            t =>
            {
                t.Span("A paragraph is a list of ");
                t.Span("spans").Italic();
                t.Span(", each with its own font, size and color. Lines break where Unicode's line breaking rules allow, and every span on a line "
                    + "sits on the same baseline, so a word set larger than the rest doesn't lift the line out of place.");
            },
            t => t.Span("Text breaks across pages by whole lines. What is left is laid out again on the next page, in whatever width that page offers."));
        Chapter(column, "A", "Paper sizes",
            t => t.Span("The A series starts from a sheet of one square metre whose sides are in the ratio 1 to the square root of 2; halving it keeps "
                + "that ratio. The B series lies between the A sizes, and the C series, for envelopes, between the A and B: a C4 envelope holds an A4 "
                + "sheet flat. The table is long enough to break across pages on its own."));
        column.Item().DefaultTextStyle(text => text with { Family = FontFamily.Helvetica, Size = 9 }).Table(table =>
        {
            table.Columns(RowWidth.Constant(60), RowWidth.Relative(), RowWidth.Relative()).CellPadding(4);
            table.HeaderCell(background: Color.Gray(0.85)).Text("Size").Bold();
            table.HeaderCell(background: Color.Gray(0.85)).Text("Millimetres").Bold().AlignRight();
            table.HeaderCell(background: Color.Gray(0.85)).Text("Points").Bold().AlignRight();
            foreach (var (size, i) in sizes.Select((size, i) => (size, i)))
            {
                Color? shade = i % 2 == 1 ? Color.Gray(0.95) : null;
                table.Cell(background: shade).Text(size.Name);
                table.Cell(background: shade).Text($"{size.Width} × {size.Height}").AlignRight();
                table.Cell(background: shade).Text($"{Points(size.Width)} × {Points(size.Height)}").AlignRight();
            }
        });
    });
});

string output = Path.GetFullPath("report.pdf");
document.Save(output);
Console.WriteLine($"Wrote {output}: {pages.Count} pages");
