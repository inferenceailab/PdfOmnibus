using System.Text;
using PdfOmnibus.Fo;

namespace PdfOmnibus.Tests;

/// <summary>
/// Bodies in columns and breaks: the flow fills the body's columns in turn, then the next page's;
/// break-before and break-after end a column or a page. Blocks with span="all" go across the columns, as Antenna
/// House lays them out (measured with synthetic documents, docs/research/xsl-fo-antenna-house.md): the columns above
/// are balanced, the first as tall as any; those at the end of the flow aren't. Pages are 200 by 50 points with no
/// margins (taller where said), text Helvetica 10pt in 12-point lines: four lines to a column.
/// </summary>
public class FoColumnTests
{
    private static (List<PdfPage> Pages, FoFormatter Formatter) Format(string flow, int columns = 3, string gap = "10pt", int height = 50)
    {
        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" font-family="Helvetica" font-size="10pt">
              <fo:layout-master-set>
                <fo:simple-page-master master-name="m" page-width="200pt" page-height="{height}pt">
                  <fo:region-body column-count="{columns}" column-gap="{gap}"/>
                </fo:simple-page-master>
              </fo:layout-master-set>
              <fo:page-sequence master-reference="m"><fo:flow flow-name="xsl-region-body">{flow}</fo:flow></fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument();
        var formatter = new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo))));
        formatter.Format(document);
        using var stream = new MemoryStream();
        document.Save(stream);
        return ([.. PdfDocument.Open(stream.ToArray()).Pages], formatter);
    }

    private static string Blocks(int from, int to, string attributes = "") =>
        string.Concat(Enumerable.Range(from, to - from + 1).Select(i => $"<fo:block {attributes}>L{i}</fo:block>"));

    // Each page's words as (text, left edge), in the order they are on the page: columns left to right, lines down.
    private static string[][] Where(List<PdfPage> pages) =>
        [.. pages.Select(page => page.GetWords().OrderBy(w => Math.Round(w.Left)).ThenByDescending(w => w.Bottom).Select(w => $"{w.Text}@{w.Left:0}").ToArray())];

    [Fact]
    public void The_flow_fills_the_columns_in_turn_then_the_next_page()
    {
        // Three columns of (200 - 2 x 10) / 3 = 60 points: at 0, 70 and 140.
        var (pages, _) = Format(Blocks(1, 14));

        Assert.Equal(
            [
                ["L1@0", "L2@0", "L3@0", "L4@0", "L5@70", "L6@70", "L7@70", "L8@70", "L9@140", "L10@140", "L11@140", "L12@140"],
                ["L13@0", "L14@0"],
            ],
            Where(pages));
    }

    [Fact]
    public void Lines_break_at_the_column_width()
    {
        var (pages, _) = Format("<fo:block>aaaa bbbb cccc dddd eeee ffff</fo:block>", columns: 2, gap: "100pt");

        // Two columns 50 points wide: a line holds two words, so three lines, all in the first column.
        Assert.All(pages[0].GetWords(), word => Assert.True(word.Right <= 50.01, $"{word.Text} ends at {word.Right}"));
        Assert.Equal(3, pages[0].GetWords().Select(word => Math.Round(word.Bottom, 2)).Distinct().Count());
    }

    [Fact]
    public void Break_before_column_starts_the_next_column_and_page_the_next_page()
    {
        var (column, _) = Format(Blocks(1, 2) + "<fo:block break-before='column'>L3</fo:block>" + Blocks(4, 4));
        var (page, _) = Format(Blocks(1, 2) + "<fo:block break-before='page'>L3</fo:block>" + Blocks(4, 4));

        Assert.Equal([["L1@0", "L2@0", "L3@70", "L4@70"]], Where(column));
        Assert.Equal([["L1@0", "L2@0"], ["L3@0", "L4@0"]], Where(page));
    }

    [Fact]
    public void Break_after_ends_the_column_and_a_first_childs_break_is_its_parents()
    {
        var (after, _) = Format("<fo:block break-after='column'>L1</fo:block>" + Blocks(2, 2));
        var (nested, _) = Format(Blocks(1, 1) + "<fo:block><fo:block break-before='page'>L2</fo:block>L3</fo:block>");

        Assert.Equal([["L1@0", "L2@70"]], Where(after));
        Assert.Equal([["L1@0"], ["L2@0", "L3@0"]], Where(nested));
    }

    [Fact]
    public void A_break_at_the_start_of_the_flow_makes_no_empty_page()
    {
        var (pages, _) = Format("<fo:block break-before='page'>L1</fo:block>");

        Assert.Equal([["L1@0"]], Where(pages));
    }

    [Fact]
    public void Even_and_odd_page_breaks_go_to_the_next_page_with_a_warning()
    {
        var (pages, formatter) = Format(Blocks(1, 1) + "<fo:block break-before='odd-page'>L2</fo:block>");

        Assert.Equal([["L1@0"], ["L2@0"]], Where(pages));
        Assert.Contains(formatter.Warnings, w => w.Contains("odd-page", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- span="all"

    // Each word with its left edge and its line's top, counted in 12-point lines from the page's top.
    private static string[] Placed(PdfPage page, double height) =>
        [.. page.GetWords().OrderBy(w => Math.Round(w.Left)).ThenByDescending(w => w.Bottom)
            .Select(w => $"{w.Text}@{w.Left:0},{Math.Round((height - w.Bottom - 9.5) / 12):0}")];

    [Fact]
    public void Columns_above_a_spanning_block_are_balanced_and_those_at_the_end_are_not()
    {
        // Antenna House: seven lines balance four and three; the five after the span stay in the first column.
        var (pages, _) = Format("<fo:block span='all'>H</fo:block>" + Blocks(1, 7) + "<fo:block span='all'>S</fo:block>" + Blocks(8, 12), columns: 2, height: 200);

        Assert.Equal(
            ["H@0,0", "L1@0,1", "L2@0,2", "L3@0,3", "L4@0,4", "S@0,5", "L8@0,6", "L9@0,7", "L10@0,8", "L11@0,9", "L12@0,10", "L5@105,1", "L6@105,2", "L7@105,3"],
            Placed(pages[0], 200));
    }

    [Fact]
    public void A_column_break_above_a_span_is_kept_and_the_span_goes_under_the_taller_column()
    {
        var (pages, _) = Format(Blocks(1, 2) + "<fo:block break-before='column'>L3</fo:block>" + Blocks(4, 6) + "<fo:block span='all'>S</fo:block>", columns: 2, height: 200);

        Assert.Equal(["L1@0,0", "L2@0,1", "S@0,4", "L3@105,0", "L4@105,1", "L5@105,2", "L6@105,3"], Placed(pages[0], 200));
    }

    [Fact]
    public void Columns_fill_whole_pages_until_the_rest_balances_on_the_last()
    {
        // Two columns of 4 lines a page: 13 lines take one full page, then five balance as three and two over the span.
        var (pages, _) = Format(Blocks(1, 13) + "<fo:block span='all'>S</fo:block>", columns: 2);

        Assert.Equal(["L1@0,0", "L2@0,1", "L3@0,2", "L4@0,3", "L5@105,0", "L6@105,1", "L7@105,2", "L8@105,3"], Placed(pages[0], 50));
        Assert.Equal(["L9@0,0", "L10@0,1", "L11@0,2", "S@0,3", "L12@105,0", "L13@105,1"], Placed(pages[1], 50));
    }

    [Fact]
    public void A_spanning_blocks_space_before_is_dropped_and_its_margin_kept()
    {
        // At the top of its area, as at a page's top: space-before goes, margin-top stays (24pt: two lines).
        var (spaced, _) = Format(Blocks(1, 2) + "<fo:block span='all' space-before='24pt'>S</fo:block>", columns: 2, height: 200);
        var (margined, _) = Format(Blocks(1, 2) + "<fo:block span='all' margin-top='24pt'>S</fo:block>", columns: 2, height: 200);

        Assert.Contains("S@0,1", Placed(spaced[0], 200));
        Assert.Contains("S@0,3", Placed(margined[0], 200));
    }

    [Fact]
    public void Space_after_ends_with_its_column_and_doesnt_start_the_next()
    {
        // Four lines with 12pt after each balance two and two; the second column starts at the top, not 12pt down.
        var (pages, _) = Format(Blocks(1, 4, "space-after='12pt'") + "<fo:block span='all'>S</fo:block>", columns: 2, height: 200);

        Assert.Equal(["L1@0,0", "L2@0,2", "S@0,3", "L3@105,0", "L4@105,2"], Placed(pages[0], 200));
    }

    [Fact]
    public void A_space_before_at_the_top_of_a_page_is_dropped_and_a_margin_kept()
    {
        Assert.Equal(["P@0,0", "L1@0,1"], Placed(Format("<fo:block space-before='24pt'>P</fo:block>" + Blocks(1, 1), columns: 1).Pages[0], 50));
        Assert.Equal(["P@0,2", "L1@0,3"], Placed(Format("<fo:block margin-top='24pt'>P</fo:block>" + Blocks(1, 1), columns: 1).Pages[0], 50));
    }

    [Fact]
    public void A_page_break_before_a_spanning_block_starts_the_next_page_with_it()
    {
        var (pages, _) = Format(Blocks(1, 2) + "<fo:block span='all' break-before='page'>S</fo:block>" + Blocks(3, 3), columns: 2, height: 200);

        Assert.Equal(["L1@0,0", "L2@0,1"], Placed(pages[0], 200));
        Assert.Equal(["S@0,0", "L3@0,1"], Placed(pages[1], 200));
    }

    [Fact]
    public void Span_is_ignored_in_a_body_of_one_column()
    {
        var (pages, formatter) = Format(Blocks(1, 2) + "<fo:block span='all'>S</fo:block>", columns: 1, height: 200);

        Assert.Equal(["L1@0,0", "L2@0,1", "S@0,2"], Placed(pages[0], 200));
        Assert.Empty(formatter.Warnings);
    }
}
