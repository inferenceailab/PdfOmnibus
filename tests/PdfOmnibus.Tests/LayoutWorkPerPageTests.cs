using System.Text;
using PdfOmnibus.Fonts;
using PdfOmnibus.Layout;
using PdfOmnibus.Text;
using static PdfOmnibus.Tests.FoBlockTests;

namespace PdfOmnibus.Tests;

/// <summary>
/// The work of a page stays with what is on it: containers give the page to their children as they reach
/// them, not to every element of the document on every page, and a table finds a row's spanning cells and a band's
/// cells without looking at all of them. Both made a long document's layout grow with the square of its pages.
/// </summary>
public class LayoutWorkPerPageTests
{
    // An element of fixed height, drawn once, that counts the pages it is told of.
    private sealed class Counted(double height) : LayoutElement
    {
        private bool _drawn;

        public int Told { get; private set; }

        public override SpacePlan Measure(Size available) =>
            _drawn ? SpacePlan.Empty : height <= available.Height ? SpacePlan.Full(available.Width, height) : SpacePlan.Wrap;

        public override void Draw(LayoutCanvas canvas, Size available) => _drawn = true;

        public override void Reset() => _drawn = false;

        public override void BeginPage(LayoutContext context) => Told++;
    }

    // A 200 x 300 page with 50-point margins: 200 points of height, twenty 10-point children a page.
    private static IReadOnlyList<PdfPage> Render(LayoutElement content) =>
        LayoutRenderer.Render(new PdfDocument(), content, new PageSize(200, 300), 50);

    [Fact]
    public void A_column_tells_each_child_of_the_pages_it_may_be_drawn_on_not_of_every_page()
    {
        List<Counted> children = [.. Enumerable.Range(0, 2000).Select(_ => new Counted(10))];
        int pages = Render(new Column(children)).Count;
        Assert.Equal(100, pages);

        // Three passes (the pages counted, counted again with their count, then drawn), each telling a child of its
        // page, and the first child of a page also of the page before, where it was measured and didn't fit. Telling
        // every child of every page would be 3 x 2,000 x 100.
        Assert.All(children, child => Assert.True(child.Told is 3 or 6, $"told {child.Told} times"));
        Assert.Equal(3 * (children.Count + pages - 1), children.Sum(child => child.Told));
    }

    [Fact]
    public void A_table_tells_each_cell_of_the_pages_it_may_be_drawn_on_and_its_header_of_every_page()
    {
        var table = new Table([RowWidth.Relative(), RowWidth.Relative()]) { CellPadding = 0 };
        var header = new Counted(10);
        table.AddHeader(header).AddHeader(new Counted(10));
        List<Counted> cells = [.. Enumerable.Range(0, 2000).Select(_ => new Counted(10))];
        foreach (Counted cell in cells)
        {
            table.Add(cell);
        }

        int pages = Render(table).Count;
        Assert.Equal(53, pages); // a header row and 19 body rows a page
        // As a column's children (three passes; a page's first row also measured on the page before), two cells a row.
        Assert.All(cells, cell => Assert.True(cell.Told is 3 or 6, $"told {cell.Told} times"));
        Assert.Equal(3 * (cells.Count + (2 * (pages - 1))), cells.Sum(cell => cell.Told));
        Assert.Equal(3 * pages, header.Told); // shown on every page
    }

    [Fact]
    public void A_table_with_cells_spanning_rows_lays_out_each_band_from_its_own_cells()
    {
        // Bands of rows tied together by a cell spanning three rows, between plain rows: each band stays on one page.
        var table = new Table([RowWidth.Relative(), RowWidth.Relative()]) { CellPadding = 0 };
        for (int band = 0; band < 30; band++)
        {
            table.Add(new TableCell(new Counted(10)) { RowSpan = 3 });
            for (int row = 0; row < 3; row++)
            {
                table.Add(new Counted(10));
            }

            table.Add(new Counted(10)).Add(new Counted(10));
        }

        // 30 bands of 4 rows, 40 points each: five bands a page.
        Assert.Equal(6, Render(table).Count);
    }

    [Fact]
    public void Page_numbers_far_down_a_long_column_are_their_pages()
    {
        var seen = new List<int>();
        var style = new TextStyle(StandardFont.Helvetica, 8);
        List<LayoutElement> children = [.. Enumerable.Range(0, 95).Select(_ => (LayoutElement)new Counted(10))];
        children.Add(new PerPage(page =>
        {
            seen.Add(page.PageNumber);
            return new TextElement($"{page.PageNumber} of {page.PageCount}", style);
        }));
        Assert.Equal(5, Render(new Column(children)).Count);
        Assert.Equal(5, seen[^1]); // built on page 5, where it is drawn, not with the first page's number
    }

    [Fact]
    public void An_xsl_fo_table_allocates_as_much_per_row_however_long_it_is()
    {
        // Twelve rows a page; every tenth row has a cell spanning two. Telling every cell of the table of every page
        // and looking through all rows above for spanning cells made the bytes per row grow with the rows: twice as
        // many per row for 2,000 rows as for 500.
        static double PerRow(int rows)
        {
            var body = new StringBuilder("<fo:block>Before</fo:block><fo:table><fo:table-column column-width='100pt'/><fo:table-column column-width='100pt'/><fo:table-body>");
            for (int r = 0; r < rows; r++)
            {
                body.Append(r % 10 == 0
                    ? $"<fo:table-row><fo:table-cell number-rows-spanned='2'><fo:block>Span {r}</fo:block></fo:table-cell><fo:table-cell><fo:block>Row {r}</fo:block></fo:table-cell></fo:table-row>"
                    : r % 10 == 1
                        ? $"<fo:table-row><fo:table-cell><fo:block>Row {r}</fo:block></fo:table-cell></fo:table-row>"
                        : $"<fo:table-row><fo:table-cell><fo:block>Row {r}</fo:block></fo:table-cell><fo:table-cell><fo:block>Cell</fo:block></fo:table-cell></fo:table-row>");
            }

            body.Append("</fo:table-body></fo:table><fo:block>After</fo:block>");
            string fo = body.ToString();
            Format(fo); // compiled and warmed up
            long before = GC.GetAllocatedBytesForCurrentThread();
            Format(fo);
            return (GC.GetAllocatedBytesForCurrentThread() - before) / (double)rows;
        }

        double few = PerRow(500), many = PerRow(2000);
        Assert.True(many < few * 1.3, $"{many:0} bytes a row for 2,000 rows, {few:0} for 500");
    }

    [Fact]
    public void An_automatic_xsl_fo_table_measures_its_cells_once_however_long_it_is()
    {
        // Columns sized from their content, with separate borders as HTML's tables have them. Measuring every cell of
        // the table again for each page, twice, made the bytes per row grow with the rows: four times as
        // many per row for 600 rows as for 150.
        static double PerRow(int rows)
        {
            var body = new StringBuilder("<fo:table table-layout='auto' border-collapse='separate' border-separation='2pt'><fo:table-body>");
            for (int r = 0; r < rows; r++)
            {
                body.Append($"<fo:table-row><fo:table-cell><fo:block>Row {r}, a few words</fo:block></fo:table-cell><fo:table-cell><fo:block>{r},50</fo:block></fo:table-cell></fo:table-row>");
            }

            body.Append("</fo:table-body></fo:table>");
            string fo = body.ToString();
            Format(fo); // compiled and warmed up
            long before = GC.GetAllocatedBytesForCurrentThread();
            Format(fo);
            return (GC.GetAllocatedBytesForCurrentThread() - before) / (double)rows;
        }

        double few = PerRow(150), many = PerRow(600);
        Assert.True(many < few * 1.3, $"{many:0} bytes a row for 600 rows, {few:0} for 150");
    }
}
