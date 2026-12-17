using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Layout;
using PdfOmnibus.Objects;
using static PdfOmnibus.Tests.LayoutContractTests;

namespace PdfOmnibus.Tests;

/// <summary>
/// The basic containers: column and row, padding, background and border, alignment and fixed sizes, each
/// measured and drawn as the layout contract says, across pages too.
/// </summary>
public class LayoutContainerTests
{
    private static readonly LayoutCanvas Dry = new(null, 0, 0, new LayoutContext(1, 0));
    private static readonly PageSize Page = new(200, 300);

    private static Box Box(double width, double height) => new(width, height, Color.Black);

    // The page's content after rendering the element on a 200 x 300 page with 50-point margins.
    private static List<string> Rendered(LayoutElement element)
    {
        var document = new PdfDocument { CompressContent = false };
        IReadOnlyList<PdfPage> pages = LayoutRenderer.Render(document, element, Page, 50);
        document.Save(new MemoryStream());
        return [.. pages.Select(page => Encoding.Latin1.GetString(((PdfStream)document.Objects.Resolve((PdfReference)page.Dictionary["Contents"]!)).Data))];
    }

    [Fact]
    public void A_column_stacks_its_children_with_spacing_and_takes_the_full_width()
    {
        var column = new Column([Box(30, 20), Box(40, 30)], spacing: 5);

        Assert.Equal(SpacePlan.Full(100, 55), column.Measure(new Size(100, 200)));
        string content = Rendered(column).Single();
        Assert.Contains("50 230 30 20 re", content, StringComparison.Ordinal); // first at the top
        Assert.Contains("50 195 40 30 re", content, StringComparison.Ordinal); // 20 + 5 below it
    }

    [Fact]
    public void A_column_moves_what_does_not_fit_to_the_next_page_without_spacing_at_its_top()
    {
        var column = new Column([Box(10, 150), Box(10, 80), Box(10, 10)], spacing: 10);

        List<string> pages = Rendered(column);

        Assert.Equal(2, pages.Count);
        Assert.Contains("50 100 10 150 re", pages[0], StringComparison.Ordinal);
        Assert.Contains("50 170 10 80 re", pages[1], StringComparison.Ordinal); // at the top of page 2
        Assert.Contains("50 150 10 10 re", pages[1], StringComparison.Ordinal); // 80 + 10 below
    }

    [Fact]
    public void A_column_breaks_inside_a_child_that_fits_in_part()
    {
        var lines = new Lines(15, 20);
        var column = new Column([Box(10, 40), lines]);

        Assert.Equal(SpacePlan.Partial(100, 200), column.Measure(new Size(100, 200)));
        Assert.Equal(2, Rendered(column).Count);
        Assert.Equal([(1, 0, 8, 210.0), (2, 8, 7, 250.0)], lines.Draws);
    }

    [Fact]
    public void A_row_shares_the_width_after_constant_and_automatic_items()
    {
        var row = new Row([(RowWidth.Constant(20), Box(20, 10)), (RowWidth.Auto, Box(15, 30)), (RowWidth.Relative(1), Box(5, 5)), (RowWidth.Relative(3), Box(5, 5))], spacing: 5);

        Assert.Equal(SpacePlan.Full(100, 30), row.Measure(new Size(100, 200)));
        string content = Rendered(row).Single();
        Assert.Contains("50 240 20 10 re", content, StringComparison.Ordinal);
        Assert.Contains("75 220 15 30 re", content, StringComparison.Ordinal); // 20 + 5
        Assert.Contains("95 245 5 5 re", content, StringComparison.Ordinal); // 75 + 15 + 5; the rest (100 - 20 - 15 - 15 = 50) shared 1:3
        Assert.Contains("112.5 245 5 5 re", content, StringComparison.Ordinal); // 95 + 12.5 + 5
    }

    [Fact]
    public void A_row_wraps_whole_when_an_item_does_not_fit()
    {
        var row = new Row([(RowWidth.Relative(), Box(10, 10)), (RowWidth.Relative(), Box(10, 250))]);

        Assert.Equal(SpacePlan.Wrap, row.Measure(new Size(100, 200)));
    }

    [Fact]
    public void A_row_breaks_across_pages_with_its_tallest_item()
    {
        var lines = new Lines(15, 20);
        var row = new Row([(RowWidth.Relative(), Box(10, 10)), (RowWidth.Relative(), lines)]);

        List<string> pages = Rendered(row);

        Assert.Equal(2, pages.Count);
        Assert.Contains("50 240 10 10 re", pages[0], StringComparison.Ordinal);
        Assert.DoesNotContain(" 10 10 re", pages[1], StringComparison.Ordinal); // drawn once
        Assert.Equal([(1, 0, 10, 250.0), (2, 10, 5, 250.0)], lines.Draws);
    }

    [Fact]
    public void Padding_adds_space_around_and_wraps_when_the_space_is_smaller()
    {
        var padded = new Padding(Box(20, 10), 5, 6, 7, 8);

        Assert.Equal(SpacePlan.Full(32, 24), padded.Measure(new Size(100, 100)));
        Assert.Equal(SpacePlan.Wrap, padded.Measure(new Size(100, 20)));
        Assert.Contains("55 234 20 10 re", Rendered(padded).Single(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_background_fills_and_a_border_strokes_the_space_the_element_takes()
    {
        string content = Rendered(new Border(new Background(new Padding(Box(20, 10), 5), Color.Gray(0.9)), 2, Color.Black)).Single();

        Assert.Contains("0.9 g\n50 230 30 20 re\nf", content, StringComparison.Ordinal); // under the box
        Assert.Contains("2 w\n51 231 28 18 re\nS", content, StringComparison.Ordinal); // on the edge, over it
        Assert.True(content.IndexOf("0.9 g", StringComparison.Ordinal) < content.IndexOf("55 235 20 10 re", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HorizontalAlignment.Left, VerticalAlignment.Top, "50 240")]
    [InlineData(HorizontalAlignment.Center, VerticalAlignment.Top, "90 240")]
    [InlineData(HorizontalAlignment.Right, VerticalAlignment.Top, "130 240")]
    [InlineData(HorizontalAlignment.Center, VerticalAlignment.Middle, "90 145")]
    [InlineData(HorizontalAlignment.Right, VerticalAlignment.Bottom, "130 50")]
    public void Alignment_places_the_element_in_the_space(HorizontalAlignment horizontal, VerticalAlignment vertical, string corner)
    {
        var aligned = new Align(Box(20, 10), horizontal, vertical);

        Assert.Equal(vertical == VerticalAlignment.Top ? 10 : 200, aligned.Measure(new Size(100, 200)).Height);
        Assert.Contains($"{corner} 20 10 re", Rendered(aligned).Single(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_fixed_size_is_taken_and_wraps_when_it_does_not_fit()
    {
        var fixedSize = new Constrain(Box(20, 10), width: 60, height: 40);

        Assert.Equal(SpacePlan.Full(60, 40), fixedSize.Measure(new Size(100, 100)));
        Assert.Equal(SpacePlan.Wrap, fixedSize.Measure(new Size(50, 100)));
        Assert.Equal(SpacePlan.Full(20, 10), new Constrain(Box(20, 10), width: 60).Measure(new Size(100, 100)) with { Width = 20 });
        Assert.Equal(60, new Constrain(Box(20, 10), width: 60).Measure(new Size(100, 100)).Width);
    }

    [Fact]
    public void Containers_reset_their_children()
    {
        var box = Box(10, 10);
        var column = new Column([new Padding(new Background(box, Color.White), 1)]);
        column.Draw(Dry, new Size(100, 100));
        Assert.Equal(SpacePlan.Empty, column.Measure(new Size(100, 100)));

        column.Reset();

        Assert.Equal(SpacePlan.Full(100, 12), column.Measure(new Size(100, 100)));
    }
}
