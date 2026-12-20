using System.Text;
using PdfOmnibus.Fo;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// reference-orientation on block-containers, as Antenna House turns them (measured with synthetic
/// documents): a container 60 points wide and 20 high, placed at left 100, top 50 on a 300-point page, takes 20 by 60
/// points of the page when turned a quarter; its text runs up at 90, upside down at 180, down at 270. Also the two
/// things the measurements showed about containers in general: content taller than its box is aligned all the same,
/// and an absolute container without a height reaches its reference area's bottom.
/// </summary>
public class FoRotationTests
{
    private const double Page = 300;

    private sealed class Recorder : IContentListener
    {
        public List<PathEvent> Paths { get; } = [];

        public void PaintPath(PathEvent path) => Paths.Add(path);
    }

    private static (PdfPage Page, FoFormatter Formatter) Format(string flow, string master = "", FoOptions? options = null)
    {
        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" font-family="Helvetica" font-size="10pt">
              <fo:layout-master-set>
                <fo:simple-page-master master-name="m" page-width="300pt" page-height="300pt" {master}><fo:region-body/></fo:simple-page-master>
              </fo:layout-master-set>
              <fo:page-sequence master-reference="m"><fo:flow flow-name="xsl-region-body">{flow}</fo:flow></fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument();
        var formatter = new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo)), options));
        formatter.Format(document);
        using var stream = new MemoryStream();
        document.Save(stream);
        return (PdfDocument.Open(stream.ToArray()).Pages[0], formatter);
    }

    private static string Turned(int angle, string align = "before", string size = "width='60pt' height='20pt'") =>
        $"<fo:block-container absolute-position='absolute' top='50pt' left='100pt' {size} reference-orientation='{angle}' " +
        $"background-color='#ff0000' display-align='{align}'><fo:block>AB</fo:block></fo:block-container>";

    // The filled background's box on the page, from the top: (left, top, right, bottom).
    private static (double, double, double, double) Background(PdfPage page)
    {
        var recorder = new Recorder();
        page.ReadContent(recorder);
        var points = recorder.Paths.Single(p => p.Fill).Segments.SelectMany(s => s.Points).ToList();
        return (Math.Round(points.Min(p => p.X), 2), Math.Round(Page - points.Max(p => p.Y), 2), Math.Round(points.Max(p => p.X), 2), Math.Round(Page - points.Min(p => p.Y), 2));
    }

    private static Letter Letter(PdfPage page, string text) => page.GetLetters().Single(l => l.Text == text);

    [Theory]
    [InlineData(0, 100, 50, 160, 70)]
    [InlineData(90, 100, 50, 120, 110)]
    [InlineData(180, 100, 50, 160, 70)]
    [InlineData(270, 100, 50, 120, 110)]
    [InlineData(-90, 100, 50, 120, 110)]
    public void The_box_takes_its_width_down_the_page_when_turned_a_quarter(int angle, double left, double top, double right, double bottom) =>
        Assert.Equal((left, top, right, bottom), Background(Format(Turned(angle)).Page));

    private const string Edges = "padding-left='1pt' padding-top='2pt' padding-right='4pt' padding-bottom='8pt' " +
        "border-left='1pt solid black' border-top='2pt solid black' border-right='4pt solid black' border-bottom='8pt solid black'";

    // A 60 by 20 box at (100, 50), its right at 160 or 120, its bottom at 70 or 110; the page is 300 by 300.
    [Theory]
    [InlineData(0, "left='100pt' top='50pt'", 60, 20)]
    [InlineData(0, "right='140pt' bottom='230pt'", 60, 20)]
    [InlineData(90, "left='100pt' top='50pt'", 20, 60)]
    [InlineData(90, "right='180pt' bottom='190pt'", 20, 60)]
    [InlineData(180, "left='100pt' top='50pt'", 60, 20)]
    [InlineData(270, "left='100pt' top='50pt'", 20, 60)]
    [InlineData(270, "right='180pt' bottom='190pt'", 20, 60)]
    public void Padding_and_border_go_outside_the_box_placed_and_dont_turn_with_its_content(int angle, string place, double across, double down)
    {
        PdfPage page = Format($"<fo:block-container absolute-position='absolute' {place} width='60pt' height='20pt' reference-orientation='{angle}' background-color='#ff0000' {Edges}><fo:block>AB</fo:block></fo:block-container>").Page;

        // The background reaches to the borders: the left padding on the page's left, however the content is turned.
        Assert.Equal((100 - 1, 50 - 2, 100 + across + 4, 50 + down + 8), Background(page));
        Letter plain = Letter(Format($"<fo:block-container absolute-position='absolute' left='100pt' top='50pt' width='60pt' height='20pt' reference-orientation='{angle}'><fo:block>AB</fo:block></fo:block-container>").Page, "A");
        Letter a = Letter(page, "A");
        Assert.Equal((plain.X, plain.Y), (a.X, a.Y)); // the content is where it is without them
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void Without_a_size_the_content_reaches_from_side_to_side_and_padding_and_border_go_past_them(int angle)
    {
        PdfPage page = Format($"<fo:block-container absolute-position='absolute' left='100pt' top='50pt' right='140pt' bottom='190pt' reference-orientation='{angle}' background-color='#ff0000' {Edges}><fo:block>AB</fo:block></fo:block-container>").Page;

        Assert.Equal((99, 48, 164, 118), Background(page));
    }

    [Theory]
    [InlineData(0, 60, 20)]
    [InlineData(90, 20, 60)]
    public void With_css_positions_the_border_is_inside_the_box_placed(int angle, double across, double down)
    {
        PdfPage page = Format($"<fo:block-container absolute-position='absolute' left='100pt' top='50pt' width='60pt' height='20pt' reference-orientation='{angle}' background-color='#ff0000' {Edges}><fo:block>AB</fo:block></fo:block-container>",
            options: new FoOptions { CssPositions = true }).Page;

        Assert.Equal((101, 52, 101 + 1 + across + 4, 52 + 2 + down + 8), Background(page));
    }

    [Fact]
    public void In_the_flow_a_turned_container_takes_its_borders_room_on_the_pages_sides()
    {
        PdfPage page = Format($"<fo:block-container width='60pt' height='20pt' reference-orientation='90' background-color='#ff0000' {Edges}><fo:block>AB</fo:block></fo:block-container><fo:block>C</fo:block>").Page;

        Assert.Equal((1, 2, 1 + 1 + 20 + 4, 2 + 2 + 60 + 8), Background(page));
        double line = Letter(Format("<fo:block>C</fo:block>").Page, "C").Y;
        Assert.Equal(line - (60 + 4 + 16), Letter(page, "C").Y, 3); // under the box: its width, its top and bottom
    }

    [Fact]
    public void At_90_text_runs_up_from_the_bottom_left()
    {
        PdfPage page = Format(Turned(90)).Page;
        Letter a = Letter(page, "A"), b = Letter(page, "B");

        Assert.Equal(90, a.Angle, 3);
        Assert.True(b.Y > a.Y, "B is above A");
        Assert.Equal(Page - 110, a.Y, 1);                   // the line starts at the box's bottom
        Assert.InRange(a.X, 100, 120 - 10);                 // the first line along the box's left, its baseline inside
    }

    [Fact]
    public void At_180_text_runs_upside_down_from_the_bottom_right()
    {
        PdfPage page = Format(Turned(180)).Page;
        Letter a = Letter(page, "A"), b = Letter(page, "B");

        Assert.Equal(180, Math.Abs(a.Angle), 3);
        Assert.True(b.X < a.X, "B is left of A");
        Assert.Equal(160, a.X, 1);                           // the line starts at the box's right
        Assert.InRange(a.Y, Page - 70, Page - 60);           // the first line along the bottom
    }

    [Theory]
    [InlineData(270)]
    [InlineData(-90)]
    public void At_270_text_runs_down_from_the_top_right(int angle)
    {
        PdfPage page = Format(Turned(angle)).Page;
        Letter a = Letter(page, "A"), b = Letter(page, "B");

        Assert.Equal(-90, a.Angle > 180 ? a.Angle - 360 : a.Angle, 3);
        Assert.True(b.Y < a.Y, "B is below A");
        Assert.Equal(Page - 50, a.Y, 1);                     // the line starts at the box's top
        Assert.InRange(a.X, 110, 120);                       // the first line along the box's right
    }

    [Fact]
    public void Display_align_works_across_the_turned_box()
    {
        // Upright the content is one 12-point line in a 20-point box: after puts it 8 points further from the box's
        // left when turned 90, where the box's top is.
        double before = Letter(Format(Turned(90, "before")).Page, "A").X, after = Letter(Format(Turned(90, "after")).Page, "A").X;

        Assert.Equal(8, after - before, 3);
    }

    [Fact]
    public void A_turned_container_in_the_flow_takes_its_width_down_the_page()
    {
        var (page, _) = Format("<fo:block>Before</fo:block><fo:block-container reference-orientation='90' width='60pt' height='20pt' background-color='#00ff00'>" +
            "<fo:block>XY</fo:block></fo:block-container><fo:block>After</fo:block>");

        Assert.Equal((0, 12, 20, 72), Background(page));
        Assert.Equal(Page - 72 - FoBlockTests.FirstBaseline, Letter(page, "A").Y, 3); // After's line starts under it
    }

    [Theory]
    [InlineData("<fo:block-container reference-orientation='90' width='60pt'><fo:block>X</fo:block></fo:block-container>", "needs a height and a width")]
    [InlineData("<fo:block-container reference-orientation='45' height='20pt'><fo:block>X</fo:block></fo:block-container>", "\"45\"")]
    public void What_cant_be_turned_is_refused_by_name(string flow, string named)
    {
        var error = Assert.Throws<FoException>(() => Format(flow));
        Assert.Contains(named, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_turned_page_master_is_refused_by_name()
    {
        var error = Assert.Throws<FoException>(() => Format("<fo:block>X</fo:block>", "reference-orientation='90'"));
        Assert.Contains("simple-page-master", error.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- containers in general

    [Theory]
    [InlineData("center", -6)]
    [InlineData("after", -12)]
    public void Content_taller_than_its_box_is_aligned_over_its_top(string align, double shift)
    {
        // Three 12-point lines in a 24-point box: 12 points over, half of it for center.
        string box(string a) => "<fo:block-container absolute-position='absolute' top='50pt' left='100pt' width='60pt' height='24pt' " +
            $"display-align='{a}'><fo:block>A</fo:block><fo:block>B</fo:block><fo:block>C</fo:block></fo:block-container>";
        double top = Letter(Format(box("before")).Page, "A").Y, aligned = Letter(Format(box(align)).Page, "A").Y;

        Assert.Equal(-shift, aligned - top, 3);
    }

    [Fact]
    public void An_absolute_container_without_a_height_reaches_the_bottom_of_its_reference_area()
    {
        Assert.Equal((100, 50, 160, 300), Background(Format(Turned(0, size: "width='60pt'")).Page));
        Assert.Equal((100, 50, 300, 110), Background(Format(Turned(90, size: "width='60pt'")).Page)); // turned: across, to the right
    }
}
