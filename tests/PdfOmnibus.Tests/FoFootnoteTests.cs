using System.Text;
using PdfOmnibus.Fo;

namespace PdfOmnibus.Tests;

/// <summary>
/// fo:footnote (XSL 1.1, 6.10.3): the citation where it stands, the body at the foot of the body region of
/// the page the citation is drawn on, under xsl-footnote-separator's content; the body's room shrinks by them, and a
/// line goes to the next page with its footnote when they don't both fit. Pages are 200 by 200 points with no margins;
/// text Helvetica 10pt in 12-point lines, 16 to a page.
/// </summary>
public class FoFootnoteTests
{
    private static (List<PdfPage> Pages, FoFormatter Formatter) Format(string flow, string separator = "")
    {
        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" font-family="Helvetica" font-size="10pt">
              <fo:layout-master-set>
                <fo:simple-page-master master-name="m" page-width="200pt" page-height="200pt"><fo:region-body/></fo:simple-page-master>
              </fo:layout-master-set>
              <fo:page-sequence master-reference="m">
                {(separator.Length > 0 ? $"<fo:static-content flow-name=\"xsl-footnote-separator\">{separator}</fo:static-content>" : "")}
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

    private static string Lines(string word, int count) =>
        $"<fo:block linefeed-treatment=\"preserve\">{string.Join("&#10;", Enumerable.Range(1, count).Select(i => $"{word} {i}"))}</fo:block>";

    private static string Note(string citation, string body) =>
        $"<fo:footnote><fo:inline>{citation}</fo:inline><fo:footnote-body><fo:block>{body}</fo:block></fo:footnote-body></fo:footnote>";

    // The page's lines of text, top to bottom, with their baselines.
    private static List<(string Text, double Baseline)> Text(PdfPage page) =>
        [.. FoBlockTests.Lines(page).Select(l => (l.Text, l.Baseline))];

    [Fact]
    public void A_footnote_goes_to_the_foot_of_the_page_and_the_body_gives_up_its_room()
    {
        var (pages, _) = Format($"<fo:block>Cited{Note("*", "The note.")} here.</fo:block>" + Lines("line", 20));

        List<(string Text, double Baseline)> first = Text(pages[0]);
        Assert.Equal("Cited* here.", first[0].Text);
        Assert.Equal("The note.", first[^1].Text);
        Assert.True(first[^1].Baseline < 12); // the last line of the page: the body's foot
        Assert.Equal(16, first.Count); // 15 lines of the body and the note's, where 16 would fit without it
        Assert.Equal("line 14", first[^2].Text);
    }

    [Fact]
    public void A_line_whose_footnote_doesnt_fit_goes_to_the_next_page_with_it()
    {
        // 15 lines fill all but one line; the 16th cites a note of two lines, which can't both fit there.
        var (pages, _) = Format(Lines("line", 15) + $"<fo:block>Cited{Note("*", "Note line one&#10;note line two").Replace("<fo:block>", "<fo:block linefeed-treatment=\"preserve\">", StringComparison.Ordinal)}</fo:block>");

        Assert.Equal(15, Text(pages[0]).Count);
        Assert.Equal(["Cited*", "Note line one", "note line two"], Text(pages[1]).Select(l => l.Text));
    }

    [Fact]
    public void Several_footnotes_stack_in_the_order_of_their_citations_under_the_separator()
    {
        var (pages, _) = Format(
            $"<fo:block>First{Note("1", "Note one.")} and second{Note("2", "Note two.")}.</fo:block>",
            "<fo:block><fo:leader leader-pattern=\"rule\" leader-length=\"50pt\" rule-thickness=\"1pt\"/></fo:block>");

        List<(string Text, double Baseline)> lines = Text(pages[0]);
        Assert.Equal(["First1 and second2.", "Note one.", "Note two."], lines.Select(l => l.Text));
        Assert.Equal(12, lines[1].Baseline - lines[2].Baseline, 3);
        Assert.True(lines[2].Baseline < 12);
    }

    [Fact]
    public void A_block_whose_text_cites_a_footnote_gives_up_its_room_to_what_comes_after_in_it()
    {
        // The citation and 20 lines inside one block: the lines after it stop above the footnote, not under it.
        var (pages, _) = Format($"<fo:block><fo:block>Cited{Note("*", "The note.")}</fo:block>{Lines("line", 20)}</fo:block>");

        List<(string Text, double Baseline)> first = Text(pages[0]);
        Assert.Equal("The note.", first[^1].Text);
        Assert.Equal(16, first.Count); // the citation's line, 14 more, and the note: 16 lines of 12 points
        Assert.True(first[^2].Baseline - first[^1].Baseline >= 12 - 1e-6, "the last line of the block stays above the note's");
        Assert.Equal("line 15", Text(pages[1])[0].Text);
    }

    [Fact]
    public void A_footnote_without_a_body_is_refused_by_name()
    {
        var error = Assert.Throws<FoException>(() => Format("<fo:block>x<fo:footnote><fo:inline>1</fo:inline></fo:footnote></fo:block>"));

        Assert.Contains("fo:footnote has no fo:footnote-body", error.Message, StringComparison.Ordinal);
    }
}
