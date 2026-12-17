using System.Text;
using PdfOmnibus.Fo;

namespace PdfOmnibus.Tests;

/// <summary>
/// page-number-citation: the page a formatting object with that id starts on, in static content ("Page 1
/// of 3") and in the flow, before or after the object it cites. Pages are 200 by 60 points with a 12-point footer:
/// four lines of the flow to a page.
/// </summary>
public class FoCitationTests
{
    private static (string[] Pages, FoFormatter Formatter) Format(string flow, string footer = "")
    {
        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" font-family="Helvetica" font-size="10pt">
              <fo:layout-master-set>
                <fo:simple-page-master master-name="m" page-width="200pt" page-height="60pt">
                  <fo:region-body margin-bottom="12pt"/><fo:region-after extent="12pt"/>
                </fo:simple-page-master>
              </fo:layout-master-set>
              <fo:page-sequence master-reference="m">
                <fo:static-content flow-name="xsl-region-after">{footer}</fo:static-content>
                <fo:flow flow-name="xsl-region-body">{flow}</fo:flow>
              </fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument();
        var formatter = new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo))));
        formatter.Format(document);
        using var stream = new MemoryStream();
        document.Save(stream);
        return ([.. PdfDocument.Open(stream.ToArray()).Pages.Select(page => page.ExtractText().Trim().ReplaceLineEndings("|"))], formatter);
    }

    private static string Lines(int from, int to) => string.Concat(Enumerable.Range(from, to - from + 1).Select(i => $"<fo:block>L{i}</fo:block>"));

    [Fact]
    public void A_footer_cites_the_last_page()
    {
        var (pages, formatter) = Format(Lines(1, 10) + "<fo:block id='last-page'/>",
            "<fo:block>Page <fo:page-number/> of <fo:page-number-citation ref-id='last-page'/></fo:block>");

        Assert.Equal(["L1|L2|L3|L4|Page 1 of 3", "L5|L6|L7|L8|Page 2 of 3", "L9|L10|Page 3 of 3"], pages);
        Assert.Empty(formatter.Warnings);
    }

    [Fact]
    public void A_citation_in_the_flow_shows_the_page_of_what_it_cites_before_or_after_it()
    {
        var (pages, _) = Format(
            "<fo:block>See <fo:page-number-citation ref-id='end'/></fo:block>" + Lines(1, 5) +
            "<fo:block>Here <fo:inline id='end'>end</fo:inline></fo:block><fo:block>Back <fo:page-number-citation ref-id='start'/></fo:block>",
            "<fo:block id='start'>footer</fo:block>");

        Assert.Equal("See 2", pages[0].Split('|')[0]);
        Assert.Contains("Back 1", pages[1], StringComparison.Ordinal); // the footer's id is first drawn on page 1
    }

    [Fact]
    public void A_citation_of_an_id_nobody_has_shows_nothing_and_warns()
    {
        var (pages, formatter) = Format("<fo:block>Page <fo:page-number-citation ref-id='nowhere'/></fo:block>");

        Assert.Equal(["Page"], pages);
        Assert.Contains(formatter.Warnings, w => w.Contains("id=\"nowhere\"", StringComparison.Ordinal));
    }

    [Fact]
    public void An_id_given_twice_warns_and_citations_show_the_first()
    {
        var (pages, formatter) = Format(
            "<fo:block id='twice'>A</fo:block>" + Lines(1, 4) + "<fo:block id='twice'>B</fo:block><fo:block><fo:page-number-citation ref-id='twice'/></fo:block>");

        Assert.True(pages[^1].EndsWith("|1", StringComparison.Ordinal), string.Join(" / ", pages));
        Assert.Contains(formatter.Warnings, w => w.Contains("\"twice\" is given more than once", StringComparison.Ordinal));
    }
}
