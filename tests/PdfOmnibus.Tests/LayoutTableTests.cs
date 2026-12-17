using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Layout;
using PdfOmnibus.Objects;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// Tables: columns sized constant, automatic or relative; cells spanning columns and rows, placed in
/// reading order; header rows drawn again on every page; rows moved to the next page whole or split when a cell fits
/// in part; backgrounds, borders and vertical alignment.
/// </summary>
public class LayoutTableTests
{
    private static readonly TextStyle Body = new(StandardFont.Helvetica, 10);

    // A 200 x 300 page with 50-point margins: an area of 100 x 200, its top-left corner at (50, 250).
    private static readonly PageTemplate Template = new(new PageSize(200, 300), 50);

    private static Box Box(double width, double height) => new(width, height, Color.Black);

    private static RowWidth[] Equal(int count) => [.. Enumerable.Repeat(RowWidth.Relative(), count)];

    private static (List<string> Content, PdfDocument Opened) Rendered(LayoutElement content)
    {
        var document = new PdfDocument { CompressContent = false };
        IReadOnlyList<PdfPage> pages = LayoutRenderer.Render(document, content, Template);
        using var stream = new MemoryStream();
        document.Save(stream);
        List<string> texts = [.. pages.Select(page => Encoding.Latin1.GetString(((PdfStream)document.Objects.Resolve((PdfReference)page.Dictionary["Contents"]!)).Data))];
        return (texts, PdfDocument.Open(stream.ToArray()));
    }

    // An element of a fixed size that records where it is drawn and the space it is given.
    private sealed class Recorder(double width, double height) : LayoutElement
    {
        private bool _drawn;

        public List<(int Page, double Left, double Top, Size Space)> Draws { get; } = [];

        public override SpacePlan Measure(Size available) =>
            _drawn ? SpacePlan.Empty
            : width <= available.Width + 1e-6 && height <= available.Height + 1e-6 ? SpacePlan.Full(width, height)
            : SpacePlan.Wrap;

        public override void Draw(LayoutCanvas canvas, Size available)
        {
            if (canvas.Drawing)
            {
                Draws.Add((canvas.Context.PageNumber, canvas.Left, canvas.Top, available));
            }

            _drawn = true;
        }

        public override void Reset() => _drawn = false;
    }

    [Fact]
    public void Columns_are_sized_constant_automatic_and_relative()
    {
        var table = new Table([RowWidth.Constant(30), RowWidth.Auto, RowWidth.Relative(1), RowWidth.Relative(3)]) { CellPadding = 0 }
            .Add(Box(10, 10)).Add(Box(25, 10)).Add(Box(5, 5)).Add(Box(5, 5));

        Assert.Equal(SpacePlan.Full(100, 10), table.Measure(new Size(100, 200)));
        string content = Rendered(table).Content.Single();
        Assert.Contains("50 240 10 10 re", content, StringComparison.Ordinal);
        Assert.Contains("80 240 25 10 re", content, StringComparison.Ordinal); // after 30
        Assert.Contains("105 245 5 5 re", content, StringComparison.Ordinal); // the rest, 45, shared 1:3
        Assert.Contains("116.25 245 5 5 re", content, StringComparison.Ordinal);
    }

    [Fact]
    public void A_cell_spanning_columns_and_rows_gets_their_space_and_makes_the_last_row_taller()
    {
        var spanning = new Recorder(10, 30);
        var (b, c, d, e) = (new Recorder(10, 10), new Recorder(10, 10), new Recorder(10, 10), new Recorder(10, 10));
        var table = new Table(Equal(4)) { CellPadding = 0 }
            .Add(new TableCell(spanning) { ColumnSpan = 2, RowSpan = 2 }).Add(b).Add(c).Add(d).Add(e);

        Rendered(table);

        Assert.Equal((1, 50.0, 250.0, new Size(50, 30)), spanning.Draws.Single()); // rows of 10 and 10 + 10
        Assert.Equal((1, 100.0, 250.0, new Size(25, 10)), b.Draws.Single());
        Assert.Equal((1, 100.0, 240.0, new Size(25, 20)), d.Draws.Single()); // beside the span, in the taller row
        Assert.Equal((1, 125.0, 240.0, new Size(25, 20)), e.Draws.Single());
    }

    [Fact]
    public void Cells_flow_in_reading_order_around_a_cell_spanning_rows()
    {
        var cells = Enumerable.Range(0, 6).Select(_ => new Recorder(5, 10)).ToList();
        var table = new Table(Equal(3)) { CellPadding = 0 }.Add(new TableCell(cells[0]) { RowSpan = 2 });
        foreach (Recorder cell in cells.Skip(1))
        {
            table.Add(cell);
        }

        Rendered(table);

        // Row 0: the span, 1, 2. Row 1: (the span), 3, 4. Row 2: 5.
        double width = 100 / 3.0;
        Assert.Equal([(Math.Round(50 + width, 6), 250.0), (Math.Round(50 + (2 * width), 6), 250.0), (Math.Round(50 + width, 6), 240.0), (Math.Round(50 + (2 * width), 6), 240.0), (50.0, 230.0)],
            cells.Skip(1).Select(cell => (Math.Round(cell.Draws.Single().Left, 6), cell.Draws.Single().Top)));
    }

    [Fact]
    public void The_header_rows_are_drawn_again_at_the_top_of_every_page()
    {
        var table = new Table([RowWidth.Constant(40), RowWidth.Relative()]).AddHeader(new TextElement("No.", Body)).AddHeader(new TextElement("Item", Body));
        for (int i = 1; i <= 40; i++)
        {
            table.Add(new TextElement($"{i}", Body)).Add(new TextElement($"Item {i}", Body));
        }

        PdfDocument opened = Rendered(table).Opened;

        Assert.True(opened.Pages.Count > 2);
        List<string[]> pages = [.. opened.Pages.Select(page => page.ExtractText().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))];
        // Text extraction reads the two columns one after the other: "No.", the numbers, then "Item", the items.
        var numbers = new List<string>();
        var items = new List<string>();
        foreach (string[] lines in pages)
        {
            int item = Array.IndexOf(lines, "Item");
            Assert.Equal("No.", lines[0]);
            Assert.True(item > 1);
            numbers.AddRange(lines[1..item]);
            items.AddRange(lines[(item + 1)..]);
        }

        Assert.Equal(Enumerable.Range(1, 40).Select(i => $"{i}"), numbers);
        Assert.Equal(Enumerable.Range(1, 40).Select(i => $"Item {i}"), items);
    }

    [Fact]
    public void A_row_that_does_not_fit_goes_to_the_next_page_whole_and_the_header_never_stays_alone()
    {
        var header = new Recorder(10, 10);
        var rows = Enumerable.Range(0, 10).Select(_ => new Recorder(10, 30)).ToList();
        var table = new Table(Equal(1)) { CellPadding = 0 }.AddHeader(header);
        rows.ForEach(row => table.Add(row));

        Rendered(new Column([Box(10, 170), table]));

        // 30 left under the box: the header and a row need 40, so the table starts on page 2. There the header and 6
        // rows fill 190; the 7th row goes to page 3, under the header again.
        Assert.Equal([2, 3], header.Draws.Select(draw => draw.Page));
        Assert.Equal([2, 2, 2, 2, 2, 2, 3, 3, 3, 3], rows.Select(row => row.Draws.Single().Page));
        Assert.Equal(240, rows[6].Draws.Single().Top);
    }

    [Fact]
    public void A_row_with_a_cell_that_fits_in_part_is_split_across_pages()
    {
        string text = string.Join(' ', Enumerable.Range(1, 60).Select(i => $"w{i}"));
        var table = new Table([RowWidth.Constant(40), RowWidth.Relative()])
            .Add(new TextElement("Short", Body)).Add(new TextElement(text, Body));

        PdfDocument opened = Rendered(table).Opened;

        Assert.True(opened.Pages.Count > 1);
        string read = string.Join(' ', opened.Pages.Select(page => page.ExtractText().Replace('\n', ' ').Trim()));
        Assert.Equal("Short " + text, read);
    }

    [Fact]
    public void A_background_fills_the_whole_cell_and_borders_go_around_every_cell()
    {
        var table = new Table(Equal(2)) { BorderWidth = 1, BorderColor = Color.Gray(0.5) }
            .Add(Box(10, 30)).Add(new TableCell(Box(10, 10)) { Background = Color.Gray(0.9) });

        string content = Rendered(table).Content.Single();

        // The row is 30 + 2 x 4 high; the short cell's background takes all of it.
        Assert.Contains("0.9 g\n100 212 50 38 re\nf", content, StringComparison.Ordinal);
        Assert.Contains("0.5 G\n1 w\n50 212 50 38 re\n100 212 50 38 re\nS", content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(VerticalAlignment.Top, 230)]
    [InlineData(VerticalAlignment.Middle, 220)]
    [InlineData(VerticalAlignment.Bottom, 210)]
    public void A_cell_places_its_content_in_a_taller_row(VerticalAlignment alignment, double bottom)
    {
        var table = new Table(Equal(2)) { CellPadding = 0 }.Add(Box(10, 40)).Add(new TableCell(Box(20, 20)) { VerticalAlignment = alignment });

        Assert.Contains($"100 {bottom} 20 20 re", Rendered(table).Content.Single(), StringComparison.Ordinal);
    }

    [Fact]
    public void Without_repeating_the_header_is_on_the_first_page_only()
    {
        var header = new Recorder(10, 10);
        var table = new Table(Equal(1)) { CellPadding = 0, RepeatHeader = false }.AddHeader(header);
        for (int i = 0; i < 10; i++)
        {
            table.Add(Box(10, 30));
        }

        Rendered(table);

        Assert.Equal([1], header.Draws.Select(draw => draw.Page));
    }

    [Fact]
    public void A_table_of_header_rows_only_draws_them_once()
    {
        var header = new Recorder(10, 10);
        var table = new Table(Equal(1)).AddHeader(header);

        Assert.Single(Rendered(table).Content);
        Assert.Single(header.Draws);
        Assert.Equal(SpacePlan.Empty, table.Measure(new Size(100, 200)));
    }

    [Fact]
    public void Spans_outside_the_table_are_refused()
    {
        var table = new Table(Equal(3));

        Assert.Throws<ArgumentOutOfRangeException>(() => table.Add(new TableCell(Box(1, 1)) { ColumnSpan = 4 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => table.Add(new TableCell(Box(1, 1)) { RowSpan = 0 }));
        Assert.Throws<ArgumentException>(() => new Table([]));
    }

    [Fact]
    public void A_drawn_table_starts_over_after_a_reset()
    {
        var table = new Table(Equal(2)) { CellPadding = 0 }.Add(Box(10, 10)).Add(Box(10, 10));
        Rendered(table);
        Assert.Equal(SpacePlan.Empty, table.Measure(new Size(100, 200)));

        table.Reset();

        Assert.Equal(SpacePlan.Full(100, 10), table.Measure(new Size(100, 200)));
    }
}
