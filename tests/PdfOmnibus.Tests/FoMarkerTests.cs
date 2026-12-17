using System.Text;
using PdfOmnibus.Fo;
using static PdfOmnibus.Tests.FoBlockTests;

namespace PdfOmnibus.Tests;

/// <summary>
/// fo:marker and fo:retrieve-marker (XSL 1.1, 6.13.5, 6.13.6): running headers that show, on each page,
/// the marker its retrieve-position and retrieve-boundary choose, inheriting from where they are retrieved. Pages are
/// 200 by 200 points: a 20-point header region over the body; text Helvetica 10pt in 12-point lines.
/// </summary>
public class FoMarkerTests
{
    private static (List<PdfPage> Pages, FoFormatter Formatter) Format(string header, string flow)
    {
        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" font-family="Helvetica" font-size="10pt">
              <fo:layout-master-set>
                <fo:simple-page-master master-name="m" page-width="200pt" page-height="200pt">
                  <fo:region-body margin-top="20pt"/><fo:region-before extent="20pt"/>
                </fo:simple-page-master>
              </fo:layout-master-set>
              <fo:page-sequence master-reference="m">
                <fo:static-content flow-name="xsl-region-before">{header}</fo:static-content>
                <fo:flow flow-name="xsl-region-body">{flow}</fo:flow>
              </fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument();
        var formatter = new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo))));
        formatter.Format(document);
        using var stream = new MemoryStream();
        document.Save(stream);
        return ([.. PdfDocument.Open(stream.ToArray()).Pages], formatter);
    }

    // The header line of each page: its text above the body.
    private static List<string> Headers(List<PdfPage> pages) =>
        [.. pages.Select(page => string.Concat(page.GetLetters().Where(l => l.Y > 180).OrderBy(l => l.X).Select(l => l.Text)))];

    // An entry of exactly so many lines, its first line starting with its marker's word: 15 lines fill a page's body.
    private static string Entry(string word, int lines) =>
        $"<fo:block linefeed-treatment=\"preserve\"><fo:marker marker-class-name=\"word\">{word}</fo:marker>{string.Join("&#10;", Enumerable.Range(1, lines).Select(i => $"{word} line {i}"))}</fo:block>";

    [Theory]
    [InlineData("first-starting-within-page", new[] { "A", "C", "C" })]
    [InlineData("first-including-carryover", new[] { "A", "B", "C" })]
    [InlineData("last-starting-within-page", new[] { "B", "C", "C" })]
    [InlineData("last-ending-within-page", new[] { "A", "B", "C" })]
    public void Each_retrieve_position_picks_its_marker_on_each_page(string position, string[] expected)
    {
        // A: 6 lines on page 1. B: starts on page 1, ends on page 2. C: starts on page 2, runs over page 3, which no
        // marker starts on: there, every position but carryover and last-ending falls back to C, the last before.
        var (pages, _) = Format(
            $"<fo:block><fo:retrieve-marker retrieve-class-name=\"word\" retrieve-position=\"{position}\"/></fo:block>",
            Entry("A", 6) + Entry("B", 12) + Entry("C", 20));

        Assert.Equal(3, pages.Count);
        Assert.Equal(expected, Headers(pages));
    }

    [Fact]
    public void With_the_page_boundary_a_page_without_a_marker_shows_nothing()
    {
        var (pages, _) = Format(
            "<fo:block>[<fo:retrieve-marker retrieve-class-name=\"word\" retrieve-boundary=\"page\"/>]</fo:block>",
            Entry("A", 6) + Entry("C", 26));

        Assert.Equal(["[A]", "[]", "[]"], Headers(pages)[..3]);
    }

    [Fact]
    public void Retrieved_content_inherits_from_where_it_is_retrieved()
    {
        var (pages, _) = Format(
            "<fo:block font-size=\"8pt\" font-weight=\"bold\"><fo:retrieve-marker retrieve-class-name=\"title\"/></fo:block>",
            "<fo:block font-size=\"20pt\"><fo:marker marker-class-name=\"title\">Chapter <fo:inline font-style=\"italic\">one</fo:inline></fo:marker>Chapter one</fo:block>");

        var header = pages[0].GetLetters().Where(l => l.Y > 180).ToList();
        Assert.Equal("Chapter one", string.Concat(header.Select(l => l.Text)));
        Assert.All(header, l => Assert.Equal(8, l.FontSize, 3));
        Assert.All(header, l => Assert.Contains("Bold", l.FontName, StringComparison.Ordinal));
        Assert.Contains(header, l => l.FontName!.Contains("Oblique", StringComparison.Ordinal)); // the inline's own style kept
    }

    [Fact]
    public void A_retrieve_marker_among_the_static_contents_blocks_takes_a_markers_blocks()
    {
        var (pages, _) = Format(
            "<fo:retrieve-marker retrieve-class-name=\"head\"/>",
            "<fo:block><fo:marker marker-class-name=\"head\"><fo:block text-align=\"end\">Right</fo:block></fo:marker>Body</fo:block>");

        var right = pages[0].GetLetters().Where(l => l.Y > 180).ToList();
        Assert.Equal("Right", string.Concat(right.Select(l => l.Text)));
        Assert.Equal(200, right[^1].X + right[^1].Width, 1); // its block's text-align
    }

    [Fact]
    public void A_marker_inside_text_is_left_out_with_a_warning()
    {
        var (_, formatter) = Format("<fo:block/>", "<fo:block>Text <fo:inline><fo:marker marker-class-name=\"x\">x</fo:marker>in an inline</fo:inline></fo:block>");

        Assert.Contains(formatter.Warnings, w => w.Contains("An fo:marker inside text is not formatted yet", StringComparison.Ordinal));
    }
}
