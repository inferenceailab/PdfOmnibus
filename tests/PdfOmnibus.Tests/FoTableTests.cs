using System.Text;
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;
using PdfOmnibus.Layout;
using static PdfOmnibus.Tests.FoBlockTests;

namespace PdfOmnibus.Tests;

/// <summary>
/// XSL-FO tables in the fixed layout: column widths, spans, headers repeated after a break, collapsed
/// borders, minimum heights and display-align, rows that break or keep. Pages are 200 points wide with no margins;
/// text is Helvetica 10pt in lines 12 points high.
/// </summary>
public class FoTableTests
{
    private static string Table(string columns, string rows, string attributes = "", string header = "") =>
        $"<fo:table table-layout='fixed' {attributes}>{columns}{(header.Length == 0 ? "" : $"<fo:table-header>{header}</fo:table-header>")}<fo:table-body>{rows}</fo:table-body></fo:table>";

    private static string Row(params string[] cells) =>
        "<fo:table-row>" + string.Concat(cells.Select(cell => $"<fo:table-cell><fo:block>{cell}</fo:block></fo:table-cell>")) + "</fo:table-row>";

    private static string Columns(params string[] widths) => string.Concat(widths.Select(width => $"<fo:table-column column-width='{width}'/>"));

    private static string[][] PageLines(Formatted formatted) => [.. formatted.Pages.Select(page => Lines(page).Select(line => line.Text).ToArray())];

    [Fact]
    public void Columns_take_lengths_percentages_and_proportions_of_what_is_left()
    {
        Formatted formatted = Format(Table(Columns("50pt", "25%", "proportional-column-width(1)", "proportional-column-width(2)"), Row("A", "B", "C", "D")));

        double[] lefts = [.. formatted.Pages[0].GetLetters().OrderBy(l => l.X).Select(l => l.X)];
        Assert.Equal([0, 50, 100, 100 + (100.0 / 3)], lefts, new Tolerance(0.01)); // 25% of 200, then 100 shared 1:2
    }

    [Fact]
    public void Separate_borders_keep_each_cells_own_and_the_separation_between_them()
    {
        // 4 points apart: half of it inside the table's border, half either side of each cell.
        const string Cell = "<fo:table-cell border='1pt solid' padding='2pt'><fo:block>{0}</fo:block></fo:table-cell>";
        Formatted formatted = Format(Table(Columns("50pt", "50pt"), $"<fo:table-row>{string.Format(System.Globalization.CultureInfo.InvariantCulture, Cell, "A")}{string.Format(System.Globalization.CultureInfo.InvariantCulture, Cell, "B")}</fo:table-row>",
            "border-collapse='separate' border-separation='4pt' border='1pt solid'"));

        var letters = formatted.Pages[0].GetLetters();
        Assert.Equal(1 + 2 + 2 + 1 + 2, letters.First(l => l.Text == "A").X, 3);
        Assert.Equal(1 + 2 + 50 + 2 + 1 + 2, letters.First(l => l.Text == "B").X, 3);
        Assert.Equal(12, Strokes(formatted.Content[0]).Count); // the table's four sides and each cell's
        Assert.DoesNotContain(formatted.Formatter.Warnings, w => w.Contains("separate", StringComparison.Ordinal));
    }

    [Fact]
    public void An_automatic_table_shares_its_width_as_its_columns_content_wants_it()
    {
        Formatted formatted = Format($"<fo:table table-layout='auto' width='200pt'><fo:table-body>{Row("Short", "A longer cell")}</fo:table-body></fo:table>");

        double first = Helvetica.MeasureText("Short", 10, kerning: true), second = Helvetica.MeasureText("A longer cell", 10, kerning: true);
        Assert.Equal(200 * first / (first + second), formatted.Pages[0].GetLetters().First(l => l.Text == "A").X, 2);
    }

    [Fact]
    public void An_automatic_table_without_a_width_is_as_wide_as_its_content_and_wraps_only_when_the_page_is_narrower()
    {
        Formatted narrow = Format($"<fo:table table-layout='auto'><fo:table-body>{Row("One", "Two")}</fo:table-body></fo:table>");
        Assert.Equal(Helvetica.MeasureText("One", 10, kerning: true), narrow.Pages[0].GetLetters().First(l => l.Text == "T").X, 2);

        string words = string.Join(' ', Enumerable.Repeat("word", 30));
        Formatted wide = Format($"<fo:table table-layout='auto'><fo:table-body>{Row("Label", words)}</fo:table-body></fo:table>");
        Assert.Equal(1, Lines(wide.Pages[0]).Count(l => l.Text.StartsWith("Label", StringComparison.Ordinal)));
        Assert.True(Lines(wide.Pages[0]).Count > 2); // the long cell wraps in what the label leaves
    }

    [Fact]
    public void An_automatic_tables_page_number_cells_are_measured_again_on_each_page()
    {
        // A column of page numbers is as wide as the number of the page being laid out: the table keeps its other cells'
        // widths from when it first measured them, but not those of cells whose content changes by page.
        string rows = string.Concat(Enumerable.Repeat("<fo:table-row><fo:table-cell><fo:block><fo:page-number/></fo:block></fo:table-cell><fo:table-cell><fo:block>X</fo:block></fo:table-cell></fo:table-row>", 200));
        Formatted formatted = Format($"<fo:table table-layout='auto'><fo:table-body>{rows}</fo:table-body></fo:table>");

        Assert.True(formatted.Pages.Count >= 10);
        double X(int page) => formatted.Pages[page - 1].GetLetters().First(l => l.Text == "X").X;
        Assert.Equal(Helvetica.MeasureText("9", 10, kerning: true), X(9), 2);
        Assert.Equal(Helvetica.MeasureText("10", 10, kerning: true), X(10), 2);
    }

    [Fact]
    public void A_cell_spans_columns_and_a_table_of_lengths_is_as_wide_as_they_are()
    {
        Formatted formatted = Format(Table(Columns("40pt", "60pt"), "<fo:table-row><fo:table-cell number-columns-spanned='2'><fo:block text-align='end'>X</fo:block></fo:table-cell></fo:table-row>"));

        var x = Assert.Single(formatted.Pages[0].GetLetters());
        Assert.Equal(100, x.X + x.Width, 2); // the end of both columns, not of the page
    }

    [Fact]
    public void The_header_is_repeated_on_every_page_unless_omitted_at_breaks()
    {
        string rows = string.Concat(Enumerable.Range(1, 7).Select(i => Row($"r{i}")));

        Formatted repeated = Format(Table(Columns("100pt"), rows, header: Row("H")), height: 50);
        Formatted omitted = Format(Table(Columns("100pt"), rows, "table-omit-header-at-break='true'", Row("H")), height: 50);

        Assert.Equal([["H", "r1", "r2", "r3"], ["H", "r4", "r5", "r6"], ["H", "r7"]], PageLines(repeated));
        Assert.Equal([["H", "r1", "r2", "r3"], ["r4", "r5", "r6", "r7"]], PageLines(omitted));
    }

    [Fact]
    public void Borders_collapse_onto_the_grid_lines_and_the_wider_one_wins()
    {
        string cell = "<fo:table-cell border='1pt solid black' padding='2pt'><fo:block>{0}</fo:block></fo:table-cell>";
        string Cells(string a, string b) => $"<fo:table-row>{string.Format(cell, a)}{string.Format(cell, b)}</fo:table-row>";

        Formatted formatted = Format(Table(Columns("100pt", "100pt"), Cells("a", "b") + Cells("c", "d"), "border='2pt solid black'"));

        // Row one: half the table's 2pt border, padding, a line, padding, half the 1pt border between the rows.
        var letters = formatted.Pages[0].GetLetters().ToDictionary(l => l.Text);
        Assert.Equal(1 + 2, letters["a"].X, 3);
        Assert.Equal(100 + 0.5 + 2, letters["b"].X, 3);
        Assert.Equal(200 - 1 - 2 - FirstBaseline, letters["a"].Y, 3);
        Assert.Equal(200 - 17.5 - 0.5 - 2 - FirstBaseline, letters["c"].Y, 3);

        var strokes = Strokes(formatted.Content[0]);
        Assert.All(strokes.Where(s => s.Y1 == s.Y2 && s.Y1 == 200), s => Assert.Equal(2, s.Width)); // the table's top
        Assert.All(strokes.Where(s => s.Y1 == s.Y2 && s.Y1 == 182.5), s => Assert.Equal(1, s.Width)); // between the rows
        Assert.All(strokes.Where(s => s.Y1 == s.Y2 && s.Y1 == 165), s => Assert.Equal(2, s.Width)); // the table's bottom
        Assert.Equal([2, 1, 2], strokes.Where(s => s.X1 == s.X2 && s.Y1 == 200).OrderBy(s => s.X1).Select(s => s.Width)); // left, middle, right
        Assert.Equal(2, strokes.Count(s => s.Y1 == s.Y2 && s.Y1 == 165));
    }

    [Fact]
    public void A_cells_height_is_a_minimum_and_display_align_places_the_content_in_it()
    {
        Formatted formatted = Format(Table(Columns("100pt", "100pt"),
            "<fo:table-row><fo:table-cell height='30pt' display-align='center'><fo:block>M</fo:block></fo:table-cell><fo:table-cell><fo:block>N</fo:block></fo:table-cell></fo:table-row>" + Row("O")));

        var letters = formatted.Pages[0].GetLetters().ToDictionary(l => l.Text);
        Assert.Equal(200 - 9 - FirstBaseline, letters["M"].Y, 3); // (30 - 12) / 2 under the row's top
        Assert.Equal(200 - FirstBaseline, letters["N"].Y, 3);
        Assert.Equal(200 - 30 - FirstBaseline, letters["O"].Y, 3);
    }

    [Fact]
    public void A_row_kept_with_the_next_moves_with_it()
    {
        string rows = Row("r1") + Row("r2") + Row("r3") + "<fo:table-row keep-with-next='always'><fo:table-cell><fo:block>r4</fo:block></fo:table-cell></fo:table-row>" + Row("r5");

        Formatted formatted = Format(Table(Columns("100pt"), rows), height: 50);

        Assert.Equal([["r1", "r2", "r3"], ["r4", "r5"]], PageLines(formatted));
    }

    [Fact]
    public void A_row_too_long_for_the_page_breaks_with_each_cell_showing_what_fits()
    {
        string lines = string.Join('\n', Enumerable.Range(1, 6).Select(i => $"l{i}"));

        Formatted formatted = Format(Table(Columns("100pt", "100pt"),
            $"<fo:table-row><fo:table-cell><fo:block linefeed-treatment='preserve'>{lines}</fo:block></fo:table-cell><fo:table-cell><fo:block>x</fo:block></fo:table-cell></fo:table-row>"), height: 50);

        Assert.Equal([["l1x", "l2", "l3", "l4"], ["l5", "l6"]], PageLines(formatted));
    }

    [Fact]
    public void A_table_kept_together_moves_to_the_next_page_whole()
    {
        string table = Table(Columns("100pt"), Row("t1") + Row("t2") + Row("t3"), "keep-together.within-page='always'");

        Formatted formatted = Format("<fo:block linefeed-treatment='preserve'>f1\nf2</fo:block>" + table, height: 50);

        Assert.Equal([["f1", "f2"], ["t1", "t2", "t3"]], PageLines(formatted));
    }

    // A cell spanning rows, its lines kept as given.
    private static string Spanning(int rows, string lines, string attributes = "") =>
        $"<fo:table-cell number-rows-spanned='{rows}' {attributes}><fo:block linefeed-treatment='preserve'>{lines}</fo:block></fo:table-cell>";

    [Fact]
    public void A_cell_spanning_rows_that_needs_more_room_makes_the_last_of_them_higher()
    {
        // A spans three rows and has five lines; B1, B2 and B3 have one each: the third row takes the two lines over.
        Formatted formatted = Format(Table(Columns("100pt", "100pt"),
            $"<fo:table-row>{Spanning(3, "a1&#10;a2&#10;a3&#10;a4&#10;a5")}<fo:table-cell><fo:block>B1</fo:block></fo:table-cell></fo:table-row>"
            + Row("B2") + Row("B3") + Row("C1", "C2")));

        var lines = Lines(formatted.Pages[0]);
        Assert.Equal(["a1B1", "a2B2", "a3B3", "a4", "a5", "C1C2"], lines.Select(l => l.Text));
        Assert.Equal(12 * 5, lines[0].Baseline - lines[5].Baseline, 3); // C below the fifth line of A
        Assert.Equal(100, formatted.Pages[0].GetLetters().First(l => l.Text == "B" && l.Y < lines[0].Baseline - 1).X, 3); // B2 in the second column
    }

    [Fact]
    public void Cells_of_the_rows_under_a_span_go_in_the_columns_it_leaves()
    {
        Formatted formatted = Format(Table(Columns("50pt", "50pt", "50pt"),
            $"<fo:table-row><fo:table-cell><fo:block>A</fo:block></fo:table-cell>{Spanning(2, "S")}<fo:table-cell><fo:block>C</fo:block></fo:table-cell></fo:table-row>"
            + Row("D", "E")));

        var letters = formatted.Pages[0].GetLetters();
        Assert.Equal(0, letters.First(l => l.Text == "D").X, 3);
        Assert.Equal(100, letters.First(l => l.Text == "E").X, 3); // past the span's column
    }

    [Fact]
    public void A_span_goes_on_on_the_next_page_and_a_row_that_goes_on_has_no_top_border_or_padding()
    {
        // Sixteen 12-point lines fill a page: the span's rows take five, then three on the next page.
        string cell = "border='1pt solid black' padding='2pt'";
        string rows = string.Concat(Enumerable.Range(1, 12).Select(i => Row($"R{i}")));
        Formatted formatted = Format(Table(Columns("100pt", "100pt"),
            rows + $"<fo:table-row>{Spanning(2, "s1&#10;s2&#10;s3&#10;s4&#10;s5&#10;s6&#10;s7&#10;s8", cell)}<fo:table-cell><fo:block>T1</fo:block></fo:table-cell></fo:table-row>" + Row("T2")));

        Assert.Equal(2, formatted.Pages.Count);
        string[] second = PageLines(formatted)[1];
        Assert.Contains(second, l => l.StartsWith("s", StringComparison.Ordinal));
        var first = Lines(formatted.Pages[1])[0];
        Assert.True(first.Baseline > 200 - 12, "the span's text goes on at the page's top, no border or padding above it");
    }

    [Fact]
    public void A_footer_ends_the_table_and_each_page_it_breaks_on_unless_omitted_there()
    {
        string rows = string.Concat(Enumerable.Range(1, 24).Select(i => Row($"R{i}")));
        string Footer(string attributes) =>
            $"<fo:table table-layout='fixed' {attributes}>{Columns("200pt")}<fo:table-footer>{Row("Foot")}</fo:table-footer><fo:table-body>{rows}</fo:table-body></fo:table>";

        string[][] repeated = PageLines(Format(Footer("")));
        string[][] omitted = PageLines(Format(Footer("table-omit-footer-at-break='true'")));

        Assert.Equal(["Foot", "Foot"], repeated.Select(page => page[^1]));
        Assert.Equal(15, repeated[0].Length - 1); // the footer's room kept on the first page: 15 rows and it
        Assert.NotEqual("Foot", omitted[0][^1]);
        Assert.Equal(16, omitted[0].Length); // a full page of rows
        Assert.Equal("Foot", omitted[^1][^1]);
    }

    [Fact]
    public void A_span_in_a_header_is_refused_by_name()
    {
        var error = Assert.Throws<FoException>(() => Format(Table(Columns("100pt"), Row("x"),
            header: $"<fo:table-row>{Spanning(2, "h")}</fo:table-row><fo:table-row><fo:table-cell><fo:block>h2</fo:block></fo:table-cell></fo:table-row>")));

        Assert.Contains("number-rows-spanned in a table-header", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_table_has_only_the_cells_of_the_page_being_laid_out_built()
    {
        FoDocument document = FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes($"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" font-family="Helvetica" font-size="10pt">
              {Table(Columns("50pt", "50pt"), string.Concat(Enumerable.Range(1, 400).Select(i => Row($"a{i}", $"b{i}"))))}
            </fo:root>
            """)));
        var state = new FoState(new FoFontSelector(new PdfDocument(), new FontRegistry()), document.Root.Options);
        var table = new FoTable(document.Root.Elements.Single(), state);
        state.Building = false;
        Assert.Equal(0, table.BuiltCells); // built for their errors alone, and given up

        var page = new Size(100, 200);
        int pages = 0, most = 0;
        for (bool more = true; more; pages++)
        {
            table.BeginPage(new LayoutContext(pages + 1, 0));
            more = table.Measure(page).Kind == SpacePlanKind.PartialRender;
            most = Math.Max(most, table.BuiltCells);
            table.Draw(new LayoutCanvas(null, 0, 0, new LayoutContext(pages + 1, 0)), page);
        }

        Assert.Equal(25, pages); // 16 rows of 12pt on each
        Assert.InRange(most, 32, 2 * 18); // a page's rows, and at most the next ones tried
        Assert.InRange(table.BuiltCells, 0, 4);

        table.Reset(); // the next pass lays the same cells out again
        Assert.Equal(SpacePlanKind.PartialRender, table.Measure(page).Kind);
    }

    [Fact]
    public void A_cells_content_is_checked_before_any_page_is_laid_out()
    {
        string rows = string.Concat(Enumerable.Repeat(Row("x"), 100)) + "<fo:table-row><fo:table-cell><fo:block font-size='big'>y</fo:block></fo:table-cell></fo:table-row>";
        FoDocument document = FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes($"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" font-family="Helvetica">
              <fo:layout-master-set><fo:simple-page-master master-name="m" page-width="200pt" page-height="200pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="m"><fo:flow flow-name="xsl-region-body">{Table(Columns("100pt"), rows)}</fo:flow></fo:page-sequence>
            </fo:root>
            """)));
        var output = new PdfDocument();

        var error = Assert.Throws<FoException>(() => new FoFormatter(document).Format(output));

        Assert.StartsWith("/root/page-sequence[1]/flow[1]/table[1]/table-body[1]/table-row[101]/table-cell[1]/block[1]: font-size=\"big\"", error.Message, StringComparison.Ordinal);
        Assert.Empty(output.Pages);
    }

    private sealed class Tolerance(double tolerance) : IEqualityComparer<double>
    {
        public bool Equals(double x, double y) => Math.Abs(x - y) <= tolerance;

        public int GetHashCode(double obj) => 0;
    }
}
