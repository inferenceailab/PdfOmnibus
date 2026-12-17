using System.Text;
using PdfOmnibus.Annotations;
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// fo:basic-link and fo:bookmark-tree (XSL 1.1, 6.9.2, 6.12): a link annotation over each line of a link's
/// text, as high as its font size and centered in the line, as Antenna House draws them; internal destinations to the
/// top left of the element with the id, external ones to their web address; bookmarks as the outline. Pages are 200
/// by 200 points with no margins, text Helvetica 10pt in 12-point lines.
/// </summary>
public class FoLinkTests
{
    private static (PdfDocument Read, FoFormatter Formatter) Format(string flow, string bookmarks = "")
    {
        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" font-family="Helvetica" font-size="10pt">
              <fo:layout-master-set>
                <fo:simple-page-master master-name="m" page-width="200pt" page-height="200pt"><fo:region-body/></fo:simple-page-master>
              </fo:layout-master-set>
              {bookmarks}
              <fo:page-sequence master-reference="m"><fo:flow flow-name="xsl-region-body">{flow}</fo:flow></fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument();
        var formatter = new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo))));
        formatter.Format(document);
        using var stream = new MemoryStream();
        document.Save(stream);
        return (PdfDocument.Open(stream.ToArray()), formatter);
    }

    private static double[] Numbers(PdfObject? array) => [.. ((PdfArray)array!).Select(n => ((PdfNumber)n).ToDouble())];

    [Fact]
    public void A_link_in_a_paragraph_continued_on_the_next_page_covers_its_text_there()
    {
        // 16 lines of 12 points fit on a 200-point page; 200 words take 25 lines, so the link is on the second page.
        string plain = string.Join(' ', Enumerable.Repeat("word", 200));
        var (read, _) = Format($"<fo:block><fo:inline>{plain}</fo:inline> <fo:basic-link external-destination=\"url('https://example.org/a')\">linked</fo:basic-link> after</fo:block>");

        Assert.Empty(read.Pages[0].Annotations);
        PdfAnnotation link = Assert.Single(read.Pages[1].Annotations);
        var first = read.Pages[1].GetLetters().First(l => l.Text == "l");
        Assert.Equal(first.X, link.Rectangle.Left, 3);
    }

    [Fact]
    public void A_web_link_covers_each_line_of_its_text()
    {
        string text = string.Join(' ', Enumerable.Repeat("linked", 8));
        var (read, _) = Format($"<fo:block>See <fo:basic-link external-destination=\"url('https://example.org/a')\">{text}</fo:basic-link> here.</fo:block>");

        List<PdfAnnotation> links = [.. read.Pages[0].Annotations];
        Assert.True(links.Count >= 2); // the link's text takes more than one line
        Assert.All(links, link => Assert.Equal("Link", link.Subtype));
        Assert.All(links, link => Assert.Equal("https://example.org/a", ((PdfString)((PdfDictionary)link.Dictionary["A"]!)["URI"]!).ToText()));

        // The first line's rectangle: after "See ", 10 points high, its top 1 point under the line's (12 - 10) / 2.
        var (left, bottom, _, top) = links[0].Rectangle;
        Assert.Equal(Font.FromStandardFont(StandardFont.Helvetica).MeasureText("See ", 10), left, 3);
        Assert.Equal((200 - 1, 200 - 11), (top, bottom));
        Assert.Equal(200 - 12 - 1, links[1].Rectangle.Top, 3);
        Assert.Equal(0, links[1].Rectangle.Left, 3);
    }

    [Fact]
    public void An_internal_link_leads_to_the_top_left_of_the_element_with_its_id()
    {
        var (read, formatter) = Format("""
            <fo:block>Go to <fo:basic-link internal-destination="target">the target</fo:basic-link>.</fo:block>
            <fo:block break-before="page" space-before="20pt" margin-left="30pt" id="target">Target</fo:block>
            <fo:block>A <fo:basic-link internal-destination="nowhere">dead link</fo:basic-link>.</fo:block>
            """);

        PdfAnnotation link = Assert.Single(read.Pages[0].Annotations);
        PdfArray destination = (PdfArray)link.Dictionary["Dest"]!;
        Assert.Equal(read.Pages[1].Dictionary, read.Objects.Resolve<PdfDictionary>(destination[0]));
        Assert.Equal("XYZ", ((PdfName)destination[1]).Value);
        Assert.Equal(200, ((PdfNumber)destination[3]).ToDouble(), 3); // the page's top: a space-before is dropped there
        Assert.Empty(read.Pages[1].Annotations); // the dead link has none
        Assert.Contains(formatter.Warnings, w => w.Contains("id=\"nowhere\"", StringComparison.Ordinal));
    }

    [Fact]
    public void Bookmarks_become_the_outline_nested_and_open_unless_hidden()
    {
        var (read, formatter) = Format(
            """
            <fo:block id="one">One</fo:block><fo:block id="one-a">One a</fo:block>
            <fo:block break-before="page" id="two">Two</fo:block><fo:block id="two-a">Two a</fo:block>
            """,
            """
            <fo:bookmark-tree>
              <fo:bookmark internal-destination="one"><fo:bookmark-title>Part
                one</fo:bookmark-title><fo:bookmark internal-destination="one-a"><fo:bookmark-title>One a</fo:bookmark-title></fo:bookmark></fo:bookmark>
              <fo:bookmark internal-destination="two" starting-state="hide"><fo:bookmark-title>Part two</fo:bookmark-title>
                <fo:bookmark internal-destination="two-a"><fo:bookmark-title>Two a</fo:bookmark-title></fo:bookmark></fo:bookmark>
              <fo:bookmark internal-destination="missing"><fo:bookmark-title>Missing</fo:bookmark-title></fo:bookmark>
              <fo:bookmark external-destination="https://example.org/"><fo:bookmark-title>Web</fo:bookmark-title></fo:bookmark>
            </fo:bookmark-tree>
            """);

        IReadOnlyList<OutlineItem> items = read.Outline.Items;
        Assert.Equal(["Part one", "Part two"], items.Select(i => i.Title)); // white space collapsed; the missing and web ones left out
        Assert.Equal(["One a"], items[0].Children.Select(i => i.Title));
        Assert.True(items[0].IsOpen);
        Assert.False(items[1].IsOpen);
        Assert.Contains(formatter.Warnings, w => w.Contains("id=\"missing\"", StringComparison.Ordinal));
        Assert.Contains(formatter.Warnings, w => w.Contains("A bookmark to a web address", StringComparison.Ordinal));
    }

    [Fact]
    public void A_links_text_is_styled_as_an_inline()
    {
        var (read, _) = Format("<fo:block>A <fo:basic-link external-destination=\"https://example.org/\" color=\"#0000ff\">blue link</fo:basic-link></fo:block>");

        var blue = read.Pages[0].GetLetters().Where(l => l.Text is "b" or "k").ToList();
        Assert.All(blue, l => Assert.Equal([0, 0, 1], l.Color.Components));
    }
}
