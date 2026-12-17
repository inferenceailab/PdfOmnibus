using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Layout;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// The layout contract: Measure says what fits without changing anything, Draw draws it and moves on,
/// and the renderer flows content across pages, counting them in a first pass. Tested with simple elements.
/// </summary>
public class LayoutContractTests
{
    /// <summary>Lines of a fixed height, as many as fit per page: an element that breaks across pages.</summary>
    internal sealed class Lines(int count, double height) : LayoutElement
    {
        private int _drawn;

        public List<(int Page, int First, int Count, double Top)> Draws { get; } = [];

        public override SpacePlan Measure(Size available)
        {
            int left = count - _drawn;
            int fit = (int)Math.Floor((available.Height + Tolerance) / height);
            return left == 0 ? SpacePlan.Empty
                : fit == 0 ? SpacePlan.Wrap
                : fit >= left ? SpacePlan.Full(available.Width, left * height)
                : SpacePlan.Partial(available.Width, fit * height);
        }

        public override void Draw(LayoutCanvas canvas, Size available)
        {
            SpacePlan plan = Measure(available);
            int lines = (int)Math.Round(plan.Height / height);
            if (canvas.Drawing)
            {
                Draws.Add((canvas.Context.PageNumber, _drawn, lines, canvas.Top));
            }

            canvas.Content?.Rectangle(canvas.Left, canvas.Top - plan.Height, 10, plan.Height).Stroke();
            _drawn += lines;
        }

        public override void Reset() => _drawn = 0;
    }

    /// <summary>Remembers the page context it was drawn with.</summary>
    private sealed class Probe : LayoutElement
    {
        private bool _drawn;

        public LayoutContext? Seen { get; private set; }

        public override SpacePlan Measure(Size available) => _drawn ? SpacePlan.Empty : SpacePlan.Full(0, 0);

        public override void Draw(LayoutCanvas canvas, Size available)
        {
            Seen = canvas.Context;
            _drawn = true;
        }

        public override void Reset() => _drawn = false;
    }

    private static readonly PageSize Page = new(200, 300);

    [Fact]
    public void Measuring_changes_nothing_and_drawing_moves_on()
    {
        var lines = new Lines(5, 20);
        var space = new Size(100, 50);

        Assert.Equal(SpacePlan.Partial(100, 40), lines.Measure(space));
        Assert.Equal(SpacePlan.Partial(100, 40), lines.Measure(space));
        lines.Draw(new LayoutCanvas(null, 0, 0, new LayoutContext(1, 0)), space);
        Assert.Equal(SpacePlan.Full(100, 60), lines.Measure(new Size(100, 100)));
        lines.Draw(new LayoutCanvas(null, 0, 0, new LayoutContext(1, 0)), new Size(100, 100));
        Assert.Equal(SpacePlan.Empty, lines.Measure(space));
    }

    [Fact]
    public void Content_too_long_for_a_page_continues_on_the_next()
    {
        var document = new PdfDocument();
        var lines = new Lines(25, 20); // 200 points of content area: 10 lines a page

        IReadOnlyList<PdfPage> pages = LayoutRenderer.Render(document, lines, Page, 50);

        Assert.Equal(3, pages.Count);
        Assert.Equal([(1, 0, 10, 250.0), (2, 10, 10, 250.0), (3, 20, 5, 250.0)], lines.Draws);
        Assert.Equal(3, document.Pages.Count);
    }

    [Fact]
    public void The_first_pass_counts_the_pages_and_the_second_draws_knowing_them()
    {
        var probe = new Probe();
        LayoutRenderer.Render(new PdfDocument(), probe, Page, 50);

        Assert.Equal(new LayoutContext(1, 1), probe.Seen);
    }

    [Fact]
    public void Content_that_does_not_fit_an_empty_page_is_refused()
    {
        var box = new Box(10, 500, Color.Black);

        var e = Assert.Throws<InvalidOperationException>(() => LayoutRenderer.Render(new PdfDocument(), box, Page, 50));

        Assert.Contains("doesn't fit on an empty page", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_to_draw_still_makes_a_page()
    {
        var document = new PdfDocument();

        Assert.Single(LayoutRenderer.Render(document, new Spacer(0), Page, 50));
    }

    [Fact]
    public void A_box_draws_from_the_canvas_corner_down()
    {
        var document = new PdfDocument { CompressContent = false };
        PdfPage page = LayoutRenderer.Render(document, new Box(30, 20, Color.Rgb(1, 0, 0)), Page, 50).Single();
        document.Save(new MemoryStream());

        string content = Encoding.Latin1.GetString(((PdfStream)document.Objects.Resolve((PdfReference)page.Dictionary["Contents"]!)).Data);
        Assert.Contains("50 230 30 20 re", content, StringComparison.Ordinal); // top-left at (50, 250), 20 points down
    }

    [Fact]
    public void Spacers_and_boxes_wrap_whole_and_are_drawn_once()
    {
        var spacer = new Spacer(40);

        Assert.Equal(SpacePlan.Wrap, spacer.Measure(new Size(100, 30)));
        Assert.Equal(SpacePlan.Full(0, 40), spacer.Measure(new Size(100, 40)));
        spacer.Draw(new LayoutCanvas(null, 0, 0, new LayoutContext(1, 0)), new Size(100, 40));
        Assert.Equal(SpacePlan.Empty, spacer.Measure(new Size(100, 40)));
        spacer.Reset();
        Assert.Equal(SpacePlan.Full(0, 40), spacer.Measure(new Size(100, 40)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Box(-1, 10, Color.Black));
    }

    [Fact]
    public void Margins_that_leave_no_room_are_refused()
    {
        Assert.Throws<ArgumentException>(() => LayoutRenderer.Render(new PdfDocument(), new Spacer(1), Page, 100));
    }
}
