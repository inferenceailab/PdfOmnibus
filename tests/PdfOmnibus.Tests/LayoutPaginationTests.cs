using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Layout;
using PdfOmnibus.Objects;
using PdfOmnibus.Text;
using static PdfOmnibus.Tests.LayoutContractTests;

namespace PdfOmnibus.Tests;

/// <summary>
/// Pagination: a page template with a header and footer on every page, the content flowing between them
/// onto as many pages as it needs, page breaks, and "Page X of Y" from elements built for each page.
/// </summary>
public class LayoutPaginationTests
{
    private static readonly TextStyle Small = new(StandardFont.Helvetica, 9);

    // A 200 x 300 page with 50-point margins: an area of 100 x 200, its top-left corner at (50, 250).
    private static PageTemplate Template => new(new PageSize(200, 300), 50) { HeaderSpacing = 5, FooterSpacing = 5 };

    private static Box Box(double width, double height) => new(width, height, Color.Black);

    private static (List<string> Content, PdfDocument Opened) Rendered(LayoutElement content, PageTemplate template)
    {
        var document = new PdfDocument { CompressContent = false };
        IReadOnlyList<PdfPage> pages = LayoutRenderer.Render(document, content, template);
        using var stream = new MemoryStream();
        document.Save(stream);
        List<string> texts = [.. pages.Select(page => Encoding.Latin1.GetString(((PdfStream)document.Objects.Resolve((PdfReference)page.Dictionary["Contents"]!)).Data))];
        return (texts, PdfDocument.Open(stream.ToArray()));
    }

    [Fact]
    public void The_header_and_footer_are_on_every_page_and_the_content_flows_between_them()
    {
        var lines = new Lines(30, 20);
        PageTemplate template = Template with { Header = Box(10, 20), Footer = Box(10, 10) };

        List<string> pages = Rendered(lines, template).Content;

        // The content area is 200 - (20 + 5) - (10 + 5) = 160 high: 8 lines a page, the first under the header.
        Assert.Equal(4, pages.Count);
        Assert.Equal([(1, 0, 8, 225.0), (2, 8, 8, 225.0), (3, 16, 8, 225.0), (4, 24, 6, 225.0)], lines.Draws);
        Assert.All(pages, page => Assert.Contains("50 230 10 20 re", page, StringComparison.Ordinal)); // the header at the top
        Assert.All(pages, page => Assert.Contains("50 50 10 10 re", page, StringComparison.Ordinal)); // the footer on the bottom margin
    }

    [Fact]
    public void Page_x_of_y_is_built_for_each_page()
    {
        PageTemplate template = Template with { Footer = new PerPage(page => new TextElement($"Page {page.PageNumber} of {page.PageCount}", Small)) };

        PdfDocument opened = Rendered(new Lines(25, 20), template).Opened;

        Assert.Equal(["Page 1 of 3", "Page 2 of 3", "Page 3 of 3"], opened.Pages.Select(page => page.ExtractText().Trim()));
    }

    [Fact]
    public void A_header_built_for_each_page_can_be_left_out_on_the_first()
    {
        PageTemplate template = Template with { Header = new PerPage(page => page.PageNumber == 1 ? new Column([]) : Box(10, 20)) };
        var lines = new Lines(15, 20);

        List<string> pages = Rendered(lines, template).Content;

        Assert.DoesNotContain(" 10 20 re", pages[0], StringComparison.Ordinal);
        Assert.Contains("50 230 10 20 re", pages[1], StringComparison.Ordinal);
        Assert.Equal([(1, 0, 10, 250.0), (2, 10, 5, 225.0)], lines.Draws); // the first page's content starts at the top margin
    }

    [Fact]
    public void A_page_break_starts_the_next_page_and_one_at_the_end_adds_none()
    {
        var content = new Column([Box(10, 10), new PageBreak(), Box(20, 10), new PageBreak()]);

        List<string> pages = Rendered(content, Template).Content;

        Assert.Equal(2, pages.Count);
        Assert.Contains("50 240 10 10 re", pages[0], StringComparison.Ordinal);
        Assert.Contains("50 240 20 10 re", pages[1], StringComparison.Ordinal); // at the top
    }

    [Fact]
    public void The_page_count_is_counted_again_until_it_settles()
    {
        // Content that grows once it knows the count: 10 high while the count is 0, then 150, which with the box
        // after it takes two pages. Counted once, the footer would say "of 1" on two pages.
        var seen = new List<LayoutContext>();
        var content = new Column([new PerPage(page => { seen.Add(page); return Box(10, page.PageCount == 0 ? 10 : 150); }), Box(10, 150)]);

        IReadOnlyList<PdfPage> pages = LayoutRenderer.Render(new PdfDocument(), content, Template);

        Assert.Equal(2, pages.Count);
        Assert.Equal(new LayoutContext(1, 2), seen[^1]);
    }

    [Fact]
    public void A_header_that_does_not_fit_whole_is_refused()
    {
        PageTemplate template = Template with { Header = new Lines(20, 20) };

        Assert.Throws<InvalidOperationException>(() => LayoutRenderer.Render(new PdfDocument(), Box(10, 10), template));
    }

    [Fact]
    public void A_header_and_footer_that_leave_no_room_are_refused()
    {
        PageTemplate template = Template with { Header = Box(10, 100), Footer = Box(10, 95) };

        Assert.Throws<InvalidOperationException>(() => LayoutRenderer.Render(new PdfDocument(), Box(10, 10), template));
    }

    [Fact]
    public void A_horizontal_rule_takes_the_full_width()
    {
        var rule = new HorizontalRule(0.5, Color.Black);

        Assert.Equal(SpacePlan.Full(100, 0.5), rule.Measure(new Size(100, 200)));
        Assert.Contains("50 249.5 100 0.5 re", Assert.Single(Rendered(rule, Template).Content), StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_content_still_makes_one_page_with_its_header()
    {
        List<string> pages = Rendered(new Column([]), Template with { Header = Box(10, 20) }).Content;

        Assert.Contains("50 230 10 20 re", Assert.Single(pages), StringComparison.Ordinal);
    }
}
