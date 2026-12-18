using System.Text;
using PdfOmnibus.Fo;
using PdfOmnibus.Reading;
using static PdfOmnibus.Tests.FoBlockTests;

namespace PdfOmnibus.Tests;

/// <summary>
/// SVG in fo:instream-foreign-object and cmyk() colors: shapes land where their coordinates, units,
/// viewBox and transforms put them, in their colors; anything outside the supported part is refused by name. Pages are
/// 200 by 200 points with no margins, so a drawing alone in the first block starts at the page's top-left corner.
/// </summary>
public class FoSvgTests
{
    private const double MmToPt = 72 / 25.4;

    private sealed class Recorder : IContentListener
    {
        public List<PathEvent> Paths { get; } = [];

        public void PaintPath(PathEvent path) => Paths.Add(path);
    }

    // The paths painted on the first page (fills and strokes; clips left out), with their points on the page, where
    // the interpreter puts them.
    private static List<(PathEvent Path, List<(double X, double Y)> Points)> Paths(string body)
    {
        var recorder = new Recorder();
        Format(body).Pages[0].ReadContent(recorder);
        return [.. recorder.Paths.Where(p => p.Fill || p.Stroke).Select(p => (p, p.Segments.SelectMany(s => s.Points).ToList()))];
    }

    private static string Drawing(string svg, string attributes = "") =>
        $"<fo:block font-size='0pt'><fo:instream-foreign-object {attributes}>{svg}</fo:instream-foreign-object></fo:block>";

    private static void Near(double expected, double actual) => Assert.Equal(expected, actual, Hundredth);

    private static (double Left, double Bottom, double Right, double Top) Box(List<(double X, double Y)> points) =>
        (points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));

    [Fact]
    public void A_rect_in_millimeters_fills_the_drawing_at_its_size()
    {
        var (path, points) = Assert.Single(Paths(Drawing("<svg width='34mm' height='0.8mm'><rect width='34mm' height='0.8mm' style='fill:black'/></svg>")));

        Assert.True(path.Fill);
        Assert.False(path.Stroke);
        var (left, bottom, right, top) = Box(points);
        Near(0, left);
        Near(34 * MmToPt, right);
        Near(200, top);
        Near(200 - (0.8 * MmToPt), bottom);
    }

    [Fact]
    public void A_line_is_stroked_in_its_cmyk_color_and_width()
    {
        var (path, points) = Assert.Single(Paths(Drawing(
            "<svg width='5mm' height='5mm'><line x1='0mm' y1='5mm' x2='4mm' y2='5mm' style='stroke:cmyk(0,0,0,1);stroke-width:0.25mm'/></svg>")));

        Assert.True(path.Stroke);
        Assert.False(path.Fill); // a line has no inside, whatever fill says
        Assert.Equal("DeviceCMYK", path.StrokeColor.Space);
        Assert.Equal([0.0, 0, 0, 1], path.StrokeColor.Components);
        Near(0.25 * MmToPt, path.LineWidth * Math.Abs(path.Ctm.A));
        Assert.Equal(2, points.Count);
        Near((0, 200 - (5 * MmToPt), 4 * MmToPt, 200 - (5 * MmToPt)), (points[0].X, points[0].Y, points[1].X, points[1].Y));
    }

    [Fact]
    public void A_viewbox_maps_user_units_onto_the_drawing()
    {
        var (_, points) = Assert.Single(Paths(Drawing("<svg width='100pt' height='50pt' viewBox='0 0 10 5'><rect x='1' y='1' width='2' height='1' fill='red'/></svg>")));

        var (left, bottom, right, top) = Box(points);
        Near(10, left);
        Near(30, right);
        Near(190, top);
        Near(180, bottom);
    }

    [Fact]
    public void Group_transforms_and_paint_are_inherited()
    {
        List<(PathEvent Path, List<(double X, double Y)> Points)> paths = Paths(Drawing(
            "<svg width='100px' height='100px'><g transform='translate(10,0) scale(2)' fill='#00ff00' stroke='blue'><rect width='5' height='5'/><circle cx='10' cy='10' r='2' fill='none'/></g></svg>"));

        Assert.Equal(2, paths.Count);
        var (left, _, right, top) = Box(paths[0].Points);
        Near(10 * 0.75, left);     // px are 0.75pt
        Near(20 * 0.75, right);
        Near(200, top);
        Assert.True(paths[0].Path.Fill && paths[0].Path.Stroke);
        Assert.Equal([0.0, 1, 0], paths[0].Path.FillColor.Components);
        Assert.False(paths[1].Path.Fill); // fill="none" on the circle itself
        Near((10 + (2 * 12)) * 0.75, Box(paths[1].Points).Right); // cx + r = 12, scaled by 2, moved by 10
    }

    [Fact]
    public void Content_width_scales_the_drawing_as_it_scales_images()
    {
        var (_, points) = Assert.Single(Paths(Drawing("<svg width='10pt' height='10pt'><rect width='10pt' height='10pt'/></svg>", "content-width='30pt'")));

        var (left, bottom, right, top) = Box(points);
        Near(30, right - left);
        Near(30, top - bottom); // uniform scaling
    }

    [Fact]
    public void The_drawing_is_clipped_to_its_viewport()
    {
        var recorder = new Recorder();
        Format(Drawing("<svg width='10pt' height='10pt'><rect x='-5pt' width='30pt' height='10pt'/></svg>")).Pages[0].ReadContent(recorder);
        PathEvent clip = Assert.Single(recorder.Paths, p => p.Clip);

        var corners = clip.Segments.SelectMany(s => s.Points).ToList();
        Assert.Equal((0, 190, 10, 200), (Math.Round(corners.Min(p => p.X), 3), Math.Round(corners.Min(p => p.Y), 3), Math.Round(corners.Max(p => p.X), 3), Math.Round(corners.Max(p => p.Y), 3)));
    }

    [Fact]
    public void Svg_in_the_svg_namespace_is_read_too()
    {
        Assert.Single(Paths(Drawing("<svg xmlns='http://www.w3.org/2000/svg' width='10pt' height='10pt'><rect width='5' height='5'/></svg>")));
    }

    [Theory]
    [InlineData("<svg width='10pt' height='10pt'><foreignObject/></svg>", "<foreignObject>")]
    [InlineData("<svg width='10pt' height='10pt'><rect width='5em' height='5'/></svg>", "5em")]
    [InlineData("<svg width='10pt'><rect width='5' height='5'/></svg>", "no height")]
    [InlineData("<math/>", "one svg element")]
    [InlineData("PHN2Zz4=", "holds text")]
    [InlineData("&lt;not svg", "holds text")]
    [InlineData("<svg width='10pt' height='10pt'><path d='M0 0 X 5'/></svg>", "'X'")]
    public void What_isnt_supported_is_refused_by_name(string content, string named)
    {
        var error = Assert.Throws<FoException>(() => Format($"<fo:block><fo:instream-foreign-object>{content}</fo:instream-foreign-object></fo:block>"));
        Assert.Contains(named, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Svg_given_as_text_is_read_as_markup()
    {
        // What xsl:value-of makes of SVG kept in the data as text (CDATA): Antenna House draws it, and so does PdfOmnibus.
        string escaped = "&lt;svg xmlns='http://www.w3.org/2000/svg' width='60mm' height='20mm' viewBox='0 0 60 20'&gt;&lt;rect width='60' height='20' fill='red'/&gt;&lt;/svg&gt;";
        var (path, points) = Assert.Single(Paths(Drawing(escaped)));

        Assert.Equal([1.0, 0, 0], path.FillColor.Components);
        Near(60 * MmToPt, points.Max(p => p.X) - points.Min(p => p.X));
    }

    [Fact]
    public void An_empty_foreign_object_draws_nothing_and_says_so()
    {
        Formatted formatted = Format("<fo:block font-size='0pt'><fo:instream-foreign-object width='60mm' height='20mm'>  </fo:instream-foreign-object></fo:block><fo:block>After</fo:block>");

        Assert.Contains(formatted.Formatter.Warnings, w => w.Contains("is empty", StringComparison.Ordinal));
        Assert.Equal("After", Lines(formatted.Pages[0]).Single().Text);
    }

    // ---------------------------------------------------------------- an svg of zero width or height

    private const string Scaled = "content-width='60mm' content-height='scale-down-to-fit' scaling='uniform'";

    private static double After(string middle) =>
        Lines(Format($"<fo:block>before</fo:block>{middle}<fo:block>after</fo:block>").Pages[0]).Single(line => line.Text == "after").Baseline;

    [Theory]
    [InlineData("<svg width='0' height='0'/>", Scaled)] // a "no logo" placeholder
    [InlineData("<svg width='0' height='0'/>", "")]
    [InlineData("<svg width='100' height='0'><rect width='10' height='10'/></svg>", Scaled)]
    [InlineData("<svg width='0' height='0' viewBox='0 0 10 10'><rect width='10' height='10'/></svg>", Scaled)]
    public void An_svg_without_height_draws_nothing_and_its_block_keeps_one_line(string svg, string attributes)
    {
        // Measured with Antenna House: nothing drawn, and the block is one line high, as if it held a word.
        string block = $"<fo:block><fo:instream-foreign-object {attributes}>{svg}</fo:instream-foreign-object></fo:block>";

        Assert.Empty(Paths(block));
        Near(After("<fo:block>x</fo:block>"), After(block));
    }

    [Fact]
    public void An_svg_without_width_draws_nothing_and_keeps_its_height_whatever_the_content_width()
    {
        // Antenna House can't scale uniformly from a width of 0, so the height stays the svg's own: 50px, 37.5pt.
        string block = $"<fo:block><fo:instream-foreign-object {Scaled}><svg width='0' height='50'><rect width='10' height='10'/></svg></fo:instream-foreign-object></fo:block>";

        Assert.Empty(Paths(block));
        Near(After("<fo:block><fo:instream-foreign-object><svg width='1' height='50'/></fo:instream-foreign-object></fo:block>"), After(block));
    }

    [Theory]
    [InlineData("<svg width='-10' height='10'/>")]
    [InlineData("<svg width='10' height='-1pt'/>")]
    public void A_negative_width_or_height_is_an_error(string svg)
    {
        var error = Assert.Throws<FoException>(() => Format($"<fo:block><fo:instream-foreign-object>{svg}</fo:instream-foreign-object></fo:block>"));
        Assert.Contains("negative", error.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- display and visibility

    private static List<double[]> Fills(string content) =>
        [.. Paths(Drawing($"<svg width='100pt' height='50pt'>{content}</svg>")).Select(p => p.Path.FillColor.Components.ToArray())];

    [Fact]
    public void Display_none_leaves_an_element_out_with_everything_in_it()
    {
        // A drawing program's hidden layer, as Antenna House leaves it out: only the blue shows.
        List<double[]> fills = Fills(
            "<rect width='100' height='50' fill='#0000ff'/>" +
            "<g style='display:none;stroke:none;'><rect width='100' height='50' fill='#ff0000'/></g>" +
            "<rect width='10' height='10' display='none' fill='#ff0000'/>" +
            "<g display='none'><rect width='10' height='10' fill='#ff0000' display='inline'/></g>");

        Assert.Equal([[0.0, 0, 1]], fills);
    }

    [Fact]
    public void Visibility_hidden_is_inherited_and_a_child_can_show_again()
    {
        List<double[]> fills = Fills(
            "<rect width='100' height='50' fill='#0000ff'/>" +
            "<g visibility='hidden'><rect width='20' height='20' fill='#ff0000'/><rect x='30' width='20' height='20' fill='#00ff00' visibility='visible'/></g>" +
            "<rect x='60' width='20' height='20' fill='#ff0000' style='visibility:collapse'/>");

        Assert.Equal([[0.0, 0, 1], [0.0, 1, 0]], fills);
    }

    [Fact]
    public void What_display_none_hides_isnt_read()
    {
        // Antenna House draws such a file; an element PdfOmnibus doesn't support is no reason to refuse it when it's hidden.
        Assert.Single(Fills("<rect width='100' height='50' fill='#0000ff'/><g display='none'><foreignObject>old logo</foreignObject></g>"));
    }

    // ---------------------------------------------------------------- clip paths

    // Each shape painted, with the clips written before it since the shape before, outermost first; the svg's viewport
    // clip, the first path of all, is left out. At 100pt with a viewBox of 100, a user unit is a point: an svg y is the
    // page's 200 - y.
    private static List<(PathEvent Shape, List<PathEvent> Clips)> Clipped(string content)
    {
        var recorder = new Recorder();
        Format(Drawing($"<svg width='100pt' height='100pt' viewBox='0 0 100 100'>{content}</svg>")).Pages[0].ReadContent(recorder);
        Assert.True(recorder.Paths[0].Clip && !recorder.Paths[0].Fill, "the viewport's clip comes first");
        var shapes = new List<(PathEvent, List<PathEvent>)>();
        var clips = new List<PathEvent>();
        foreach (PathEvent path in recorder.Paths.Skip(1))
        {
            if (path.Fill || path.Stroke)
            {
                shapes.Add((path, clips));
                clips = [];
            }
            else
            {
                Assert.True(path.Clip);
                clips.Add(path);
            }
        }

        return shapes;
    }

    private static (double Left, double Bottom, double Right, double Top) BoxOf(PathEvent path) =>
        Box([.. path.Segments.SelectMany(s => s.Points)]);

    private static void Near((double, double, double, double) expected, (double, double, double, double) actual)
    {
        Near(expected.Item1, actual.Item1);
        Near(expected.Item2, actual.Item2);
        Near(expected.Item3, actual.Item3);
        Near(expected.Item4, actual.Item4);
    }

    [Theory]
    [InlineData("<defs><clipPath id='c'><rect x='10' y='10' width='50' height='40'/></clipPath></defs><rect width='100' height='100' style='fill:#000;clip-path:url(#c)'/>")]
    [InlineData("<rect width='100' height='100' clip-path='url(#c)'/><clipPath id='c'><rect x='10' y='10' width='50' height='40'/></clipPath>")]
    [InlineData("<clipPath id='c'><rect x='10' y='10' width='50' height='40'/></clipPath><rect width='100' height='100' clip-path='url(\"#c\")'/>")]
    [InlineData("<g><defs><clipPath id='c'><rect x='10' y='10' width='50' height='40'/></clipPath></defs></g><rect width='100' height='100' clip-path=' url( #c ) '/>")]
    public void A_shape_is_drawn_inside_its_clipPath_wherever_the_clipPath_is(string content)
    {
        // In defs or not, before the shape or after it; the url quoted or not (CSS allows both).
        var (shape, clips) = Assert.Single(Clipped(content));
        Near((0, 100, 100, 200), BoxOf(shape));
        PathEvent clip = Assert.Single(clips);
        Near((10, 150, 60, 190), BoxOf(clip));
        Assert.False(clip.EvenOdd);
    }

    [Fact]
    public void A_clipPath_is_in_the_user_units_of_the_shape_and_its_own_transform_applies_inside_them()
    {
        // The shape's transform scales the clip with it; the clipPath's rotation turns the square on its corner.
        var (_, clips) = Assert.Single(Clipped(
            "<clipPath id='c' transform='rotate(45 25 25)'><rect x='15' y='15' width='20' height='20'/></clipPath>" +
            "<rect width='50' height='50' clip-path='url(#c)' transform='scale(2)'/>"));
        List<(double X, double Y)> corners = [.. Assert.Single(clips).Segments.SelectMany(s => s.Points)];
        double half = 10 * Math.Sqrt(2) * 2; // half the diagonal, doubled by the scale
        Near((50 - half, 150 - half, 50 + half, 150 + half), Box(corners));
        Assert.Contains(corners, c => Math.Abs(c.X - 50) < Hundredth && Math.Abs(c.Y - (150 + half)) < Hundredth);
    }

    [Fact]
    public void ObjectBoundingBox_units_are_the_box_around_the_shapes_geometry()
    {
        // The curve's top is at 12.5, not at its control points' 0: the box is the geometry's (SVG 1.1, 7.11).
        var shapes = Clipped(
            "<clipPath id='half' clipPathUnits='objectBoundingBox'><rect width='0.5' height='1'/></clipPath>" +
            "<rect x='10' y='20' width='80' height='60' clip-path='url(#half)'/>" +
            "<path d='M0 50 C0 0 100 0 100 50 Z' clip-path='url(#half)'/>");
        Near((10, 120, 50, 180), BoxOf(Assert.Single(shapes[0].Clips)));
        Near((0, 150, 50, 187.5), BoxOf(Assert.Single(shapes[1].Clips)));
    }

    [Fact]
    public void A_groups_clip_goes_around_each_of_its_shapes_in_the_groups_user_units()
    {
        var shapes = Clipped(
            "<clipPath id='c'><rect width='30' height='30'/></clipPath>" +
            "<g clip-path='url(#c)' transform='translate(10,10)'><rect width='60' height='60'/><rect x='70' width='10' height='10'/></g>" +
            "<clipPath id='box' clipPathUnits='objectBoundingBox'><rect width='0.5' height='0.5'/></clipPath>" +
            "<g clip-path='url(#box)'><rect x='10' y='10' width='20' height='20'/><circle cx='70' cy='70' r='20'/></g>");
        Assert.Equal(4, shapes.Count);

        // Written once for the group: the second shape is drawn inside the first one's clip.
        Near((10, 160, 40, 190), BoxOf(Assert.Single(shapes[0].Clips)));
        Assert.Empty(shapes[1].Clips);
        Near((10, 150, 50, 190), BoxOf(Assert.Single(shapes[2].Clips))); // the box is 10 to 90
        Assert.Empty(shapes[3].Clips);
    }

    [Fact]
    public void Shapes_share_the_clips_they_have_in_common_and_leave_the_others()
    {
        string content = Format(Drawing(
            "<svg width='100pt' height='100pt' viewBox='0 0 100 100'><clipPath id='a'><rect width='50' height='50'/></clipPath><clipPath id='b'><rect width='20' height='20'/></clipPath>" +
            "<g clip-path='url(#a)'><rect width='1' height='1'/><g clip-path='url(#b)'><rect width='2' height='2'/><rect width='3' height='3'/></g><rect width='4' height='4'/></g><rect width='5' height='5'/></svg>")).Content[0];

        // How many clips are in force where each shape is filled, the svg's own viewport among them.
        var clips = new Stack<int>([0]);
        var around = new List<int>();
        foreach (string token in content.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            switch (token)
            {
                case "q":
                    clips.Push(clips.Peek());
                    break;
                case "Q":
                    clips.Pop();
                    break;
                case "W":
                    clips.Push(clips.Pop() + 1);
                    break;
                case "f":
                    around.Add(clips.Peek());
                    break;
            }
        }

        Assert.Equal([2, 3, 3, 2, 1], around);
        Assert.Equal(3, content.Split([' ', '\n']).Count(token => token == "W")); // each written once
    }

    [Theory]
    [InlineData("<clipPath id='c'><path clip-rule='evenodd' d='{0}'/></clipPath>", true)]
    [InlineData("<clipPath id='c' clip-rule='evenodd'><path d='{0}'/></clipPath>", true)]
    [InlineData("<defs style='clip-rule:evenodd'><clipPath id='c'><path d='{0}'/></clipPath></defs>", true)]
    [InlineData("<clipPath id='c' clip-rule='evenodd'><path clip-rule='nonzero' d='{0}'/></clipPath>", false)]
    [InlineData("<clipPath id='c'><path d='{0}'/></clipPath>", false)]
    public void Clip_rule_is_the_childs_or_inherited_from_the_clipPath_and_what_holds_it(string clipPath, bool evenOdd)
    {
        // Inherited from the clipPath's own ancestors, never from the element it clips (14.3.5): the rect's evenodd is no clip-rule.
        string content = string.Format(System.Globalization.CultureInfo.InvariantCulture, clipPath, "M10 10 H90 V90 H10 Z M30 30 H70 V70 H30 Z") +
            "<g clip-rule='evenodd'><rect width='100' height='100' clip-path='url(#c)'/></g>";
        Assert.Equal(evenOdd, Assert.Single(Assert.Single(Clipped(content)).Clips).EvenOdd);
    }

    [Fact]
    public void Clips_nest_by_intersecting_outermost_first()
    {
        // A group's clip, then the shape's; a clipPath's own clip-path after its region.
        var shapes = Clipped(
            "<clipPath id='outer'><rect width='70' height='100'/></clipPath>" +
            "<clipPath id='inner' clip-path='url(#outer)'><circle cx='50' cy='50' r='40'/></clipPath>" +
            "<g clip-path='url(#outer)'><rect width='100' height='100' clip-path='url(#inner)'/></g>");
        List<PathEvent> clips = Assert.Single(shapes).Clips;
        Assert.Equal(3, clips.Count);
        Near((0, 100, 70, 200), BoxOf(clips[0]));
        Near((10, 110, 90, 190), BoxOf(clips[1]));
        Near((0, 100, 70, 200), BoxOf(clips[2]));
    }

    [Fact]
    public void A_clipPath_of_several_children_clips_to_all_of_them_as_one_path()
    {
        PathEvent clip = Assert.Single(Assert.Single(Clipped(
            "<clipPath id='c'><rect width='40' height='40'/><circle cx='70' cy='70' r='25' transform='translate(5,0)'/><line x1='0' y1='0' x2='100' y2='100'/></clipPath>" +
            "<rect width='100' height='100' clip-path='url(#c)'/>")).Clips);
        Assert.Equal(2, clip.Segments.Count(s => s.Kind == PathSegmentKind.MoveTo)); // the line has no inside, so it adds nothing
        Near((0, 105, 100, 200), BoxOf(clip));
        Assert.False(clip.EvenOdd);
    }

    [Theory]
    [InlineData("<clipPath id='c'/>")]
    [InlineData("<clipPath id='c'><line x1='0' y1='0' x2='100' y2='100'/></clipPath>")]
    [InlineData("<clipPath id='c'><rect width='50' height='50' display='none'/></clipPath>")]
    [InlineData("<clipPath id='c' visibility='hidden'><rect width='50' height='50'/></clipPath>")]
    [InlineData("<clipPath id='c' clipPathUnits='objectBoundingBox'><rect width='1' height='1'/></clipPath>", "<line x1='0' y1='0' x2='100' y2='0' stroke='#000' clip-path='url(#c)'/>")]
    public void Nothing_is_drawn_where_a_clip_leaves_nothing(string clipPath, string shape = "<rect width='100' height='100' clip-path='url(#c)'/>")
    {
        // An empty region, a line (no inside), a hidden child, and a bounding box without area all clip everything away.
        var shapes = Clipped(clipPath + shape + "<rect width='10' height='10' fill='#00f'/>");
        Assert.Equal([0.0, 0, 1], Assert.Single(shapes).Shape.FillColor.Components);
    }

    [Fact]
    public void A_hidden_child_of_a_clipPath_can_show_again()
    {
        PathEvent clip = Assert.Single(Assert.Single(Clipped(
            "<clipPath id='c' visibility='hidden'><rect width='50' height='50' visibility='visible'/><rect x='60' width='10' height='10'/></clipPath>" +
            "<rect width='100' height='100' clip-path='url(#c)'/>")).Clips);
        Near((0, 150, 50, 200), BoxOf(clip));
    }

    [Theory]
    [InlineData("<rect width='10' height='10' clip-path='url(#nowhere)'/>", "#nowhere, which this svg doesn't have")]
    [InlineData("<rect id='r' width='1' height='1'/><rect width='10' height='10' clip-path='url(#r)'/>", "a <rect>, not a <clipPath>")]
    [InlineData("<rect width='10' height='10' clip-path='inset(5px)'/>", "inset(5px)")]
    [InlineData("<rect width='10' height='10' clip-path='url(other.svg#c)'/>", "url(other.svg#c)")]
    [InlineData("<clipPath id='c' clipPathUnits='box'/><rect width='10' height='10' clip-path='url(#c)'/>", "clipPathUnits=\"box\"")]
    [InlineData("<clipPath id='c'><rect width='5' height='5' clip-path='url(#c)'/></clipPath><rect width='10' height='10' clip-path='url(#c)'/>", "inside a clipPath")]
    [InlineData("<clipPath id='c' clip-path='url(#c)'><rect width='5' height='5'/></clipPath><rect width='10' height='10' clip-path='url(#c)'/>", "clips itself")]
    [InlineData("<clipPath id='c'><text>A</text></clipPath><rect width='10' height='10' clip-path='url(#c)'/>", "<text>")]
    [InlineData("<defs><style>rect { fill: red }</style></defs><rect width='10' height='10'/>", "<style>")]
    [InlineData("<defs><mask id='m'/></defs><rect width='10' height='10' mask='url(#m)'/>", "mask=")]
    [InlineData("<defs><filter id='f'/></defs><g style='filter:url(#f)'><rect width='10' height='10'/></g>", "filter=")]
    [InlineData("<defs><marker id='m'/></defs><path d='M0 0 L5 5' stroke='#000' marker-end='url(#m)'/>", "marker-end=")]
    public void A_clip_PdfOmnibus_cant_draw_is_refused_by_name(string content, string named)
    {
        var error = Assert.Throws<FoException>(() => Clipped(content));
        Assert.Contains(named, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_clipPath_nobody_refers_to_draws_nothing_and_isnt_read()
    {
        // Like defs, a clipPath isn't drawn where it stands; what it holds is checked only when it is used.
        Assert.Single(Clipped("<clipPath id='unused'><text>A</text></clipPath><defs><rect width='100' height='100' fill='#f00'/></defs><rect width='10' height='10'/>"));
    }

    // ---------------------------------------------------------------- a graphic in its line

    private static string Rect(string blockAttributes, string objectAttributes = "") =>
        $"<fo:block {blockAttributes}><fo:instream-foreign-object {objectAttributes}><svg width='50pt' height='30pt'><rect width='50pt' height='30pt'/></svg></fo:instream-foreign-object></fo:block>";

    [Theory]
    [InlineData("font-size='0pt'", 0)]
    [InlineData("font-size='10pt'", 1)]                       // (12 - 10) / 2: the normal line height is 1.2
    [InlineData("font-size='10pt' line-height='20pt'", 5)]
    [InlineData("font-size='20pt'", 2)]
    public void A_graphic_has_the_half_leading_over_it(string block, double below)
    {
        // Measured with Antenna House: a graphic taller than the line sits under the line's half-leading.
        var (_, points) = Assert.Single(Paths(Rect(block)));
        Near(200 - below, points.Max(p => p.Y));
    }

    [Fact]
    public void Content_smaller_than_its_viewport_is_placed_by_text_align_and_display_align()
    {
        // A 100 by 50 viewport in the middle of the 200-point line; the 50 by 30 drawing in the middle of it.
        var (_, points) = Assert.Single(Paths(Rect("font-size='10pt' text-align='center' display-align='center'", "width='100pt' height='50pt'")));

        Near(50 + 25, points.Min(p => p.X));
        Near(200 - 1 - 10, points.Max(p => p.Y));
    }

    [Fact]
    public void What_takes_no_room_stays_on_a_page_a_graphic_overflowed()
    {
        // A drawing a little taller than the page, as stationery 100% high is with its line's descent, then an
        // absolutely placed block: Antenna House keeps both on the one page.
        Formatted formatted = Format(
            "<fo:block font-size='10pt'><fo:instream-foreign-object><svg width='50pt' height='199pt'><rect width='50pt' height='199pt'/></svg></fo:instream-foreign-object></fo:block>" +
            "<fo:block-container absolute-position='absolute' top='10pt' left='100pt' width='50pt' height='20pt'><fo:block>Logo</fo:block></fo:block-container>");

        Assert.Single(formatted.Pages);
        Assert.Equal("Logo", formatted.Pages[0].ExtractText().Trim());
    }

    // ---------------------------------------------------------------- path data

    private static List<FoSvg.Segment> Path(string d) => FoSvgPath.Parse(d, "test");

    [Fact]
    public void Path_commands_absolute_and_relative()
    {
        List<FoSvg.Segment> path = Path("M10 10 h5 v5 H10 z m1,1 l-1-1 L0 0");
        Assert.Equal(
            [(FoSvg.Op.Move, "10 10"), (FoSvg.Op.Line, "15 10"), (FoSvg.Op.Line, "15 15"), (FoSvg.Op.Line, "10 15"), (FoSvg.Op.Close, ""),
             (FoSvg.Op.Move, "11 11"), (FoSvg.Op.Line, "10 10"), (FoSvg.Op.Line, "0 0")],
            path.Select(s => (s.Op, string.Join(' ', s.Points))));
    }

    [Fact]
    public void Numbers_need_no_separators_where_a_sign_or_dot_starts_the_next()
    {
        Assert.Equal([0.5, 0.5, -1, 2e1], Path("M.5.5L-1 2e1").SelectMany(s => s.Points));
    }

    [Fact]
    public void Smooth_and_quadratic_curves_become_cubic_ones()
    {
        List<FoSvg.Segment> path = Path("M0 0 C 0 10 10 10 10 0 S 20 -10 20 0 Q 25 10 30 0 T 40 0");
        Assert.Equal([10.0, -10, 20, -10, 20, 0], path[2].Points); // S mirrors C's second control point (10, 10) through (10, 0)
        Assert.Equal([20 + (2.0 / 3 * 5), 2.0 / 3 * 10, 30 + (2.0 / 3 * -5), 2.0 / 3 * 10, 30, 0], path[3].Points);
        Assert.Equal(-20.0 / 3, path[4].Points[1], 9); // T mirrors Q's control point (25, 10) through (30, 0) to (35, -10)
    }

    [Fact]
    public void An_arc_becomes_curves_through_its_end_point()
    {
        List<FoSvg.Segment> half = Path("M0 5 A5 5 0 0 1 10 5");
        Assert.Equal(2, half.Count - 1); // a half circle: two quarter curves
        Assert.Equal([10.0, 5], half[^1].Points[4..]);
        Assert.Equal(0, half[1].Points[5], 9); // the first quarter ends at the top, (5, 0), sweeping clockwise on screen
        Assert.Equal(5, half[1].Points[4], 9);
        List<FoSvg.Segment> big = Path("M0 0 A1 1 0 1 0 10 0"); // radius too small: grows to 5; large arc → still the half circle below
        Assert.Equal(5, big[1].Points[5], 9);
    }

    // ---------------------------------------------------------------- cmyk() in XSL-FO properties

    [Fact]
    public void Cmyk_colors_in_properties_are_devicecmyk()
    {
        var recorder = new Recorder();
        Format("<fo:block background-color='cmyk(0,0.30,1,0)'>Text</fo:block>").Pages[0].ReadContent(recorder);
        PathEvent background = recorder.Paths.First(p => p.Fill);

        Assert.Equal("DeviceCMYK", background.FillColor.Space);
        Assert.Equal([0, 0.3, 1, 0], background.FillColor.Components);
        Assert.Equal(PdfOmnibus.Content.Color.Cmyk(0.1, 0.2, 0.3, 0.4), FoValues.Color("color", "device-cmyk(10%, 20%, 30%, 40%)"));
    }

    // The CMYK values are the grays Antenna House Formatter 7.0 writes with PdfRGBConversion 3.
    [Theory]
    [InlineData("#ff0000", 0.3)]
    [InlineData("cmyk(0,0,0,0)", 1)]
    [InlineData("cmyk(0,0,0,0.6)", 0.4)]
    [InlineData("cmyk(0,0,0,1)", 0)]
    [InlineData("cmyk(1,0,0,0)", 0.7)]
    [InlineData("cmyk(0,0.3,1,0)", 0.71416)]
    [InlineData("cmyk(0.5,0.5,0.5,0.5)", 0.25098)]
    [InlineData("cmyk(0.2,0.4,0.6,0.1)", 0.57545)]
    [InlineData("cmyk(1,0.9,0.9,0.75)", 0.01647)]
    [InlineData("device-cmyk(0%,30%,100%,0%)", 0.71416)]
    [InlineData("rgb-icc(255,0,0,#CMYK,0,0.3,1,0)", 0.71416)]
    public void Grayscale_turns_colors_gray(string value, double gray)
    {
        FoElement Block(string color) => FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(
            $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format"><fo:layout-master-set><fo:simple-page-master master-name="m">
            <fo:region-body/></fo:simple-page-master></fo:layout-master-set><fo:page-sequence master-reference="m">
            <fo:flow flow-name="xsl-region-body"><fo:block color="{color}"/></fo:flow></fo:page-sequence></fo:root>
            """)), new FoOptions { Grayscale = true }).Root.Elements.Last().Elements.Single().Elements.Single();

        PdfOmnibus.Content.Color color = Block(value).Color("color")!.Value;
        Assert.Equal(PdfOmnibus.Content.DeviceColorSpace.DeviceGray, color.Space);
        Assert.Equal(gray, Assert.Single(color.Components), 5);
    }

    [Fact]
    public void Grayscale_leaves_no_color_on_the_page()
    {
        const string Orange = "cmyk(0,0.3,1,0)";
        PdfPage page = Format(
            $"""
            <fo:block color="{Orange}" background-color="{Orange}" border="2pt solid {Orange}">Text
              <fo:inline background-color="{Orange}" text-decoration="underline">inline</fo:inline></fo:block>
            <fo:table table-layout="fixed" width="100pt"><fo:table-body><fo:table-row background-color="{Orange}">
              <fo:table-cell border="1pt dashed {Orange}"><fo:block>Cell</fo:block></fo:table-cell></fo:table-row></fo:table-body></fo:table>
            {Drawing($"<svg width='20pt' height='20pt'><rect width='20pt' height='20pt' fill='{Orange}' stroke='{Orange}'/></svg>")}
            """, options: new FoOptions { Grayscale = true }).Pages[0];
        var recorder = new Recorder();
        page.ReadContent(recorder);

        List<PathEvent> paths = [.. recorder.Paths.Where(p => p.Fill || p.Stroke)];
        Assert.True(paths.Count >= 6, $"{paths.Count} paths");
        IEnumerable<PaintColor> colors = [.. paths.Where(p => p.Fill).Select(p => p.FillColor), .. paths.Where(p => p.Stroke).Select(p => p.StrokeColor), .. page.GetLetters().Select(letter => letter.Color)];
        Assert.All(colors, color => Assert.Equal("DeviceGray", color.Space));
        Assert.Contains(colors, color => Math.Abs(color.Components[0] - 0.71416) < 1e-5);
    }
}
