using System.Globalization;
using System.Text;
using System.Xml.Linq;
using PdfOmnibus.Content;
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// SVG drawn on a page of its own: text, nested frames, use, images and patterns land where SVG 1.1 puts them, or where
/// Antenna House does. Drawings are 100 by 100 points with a viewBox of 100, so a user unit is a point and an svg y is the
/// page's 100 - y. Text is in 10-unit Helvetica unless it says otherwise.
/// </summary>
public class SvgDrawingTests
{
    private sealed class Recorder : IContentListener
    {
        public List<PathEvent> Paths { get; } = [];

        public List<ImageEvent> Images { get; } = [];

        public void PaintPath(PathEvent path) => Paths.Add(path);

        public void DrawImage(ImageEvent image) => Images.Add(image);
    }

    private sealed record Drawn(PdfPage Page, string Content, FoFontSelector Fonts)
    {
        public List<Letter> Letters => [.. Page.GetLetters()];

        public string Text => string.Concat(Letters.Select(l => l.Text));

        // The shapes filled or stroked, then every clip but the drawing's own viewport.
        public (List<PathEvent> Shapes, List<PathEvent> Clips, List<ImageEvent> Images) Recorded
        {
            get
            {
                var recorder = new Recorder();
                Page.ReadContent(recorder);
                return ([.. recorder.Paths.Where(p => p.Fill || p.Stroke)], [.. recorder.Paths.Where(p => p.Clip).Skip(1)], recorder.Images);
            }
        }
    }

    private static MemoryStream Svg(string content, string attributes = "") => new(Encoding.UTF8.GetBytes(
        $"<svg xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink' width='100pt' height='100pt' viewBox='0 0 100 100' font-family='Helvetica' font-size='10' {attributes}>{content}</svg>"));

    private static Drawn Draw(string content, params IFontResolver[] fonts) => Draw(SvgDrawing.Load(Svg(content)), fonts);

    private static Drawn Draw(SvgDrawing svg, params IFontResolver[] fonts)
    {
        var pdf = new PdfDocument { CompressContent = false };
        var selector = new FoFontSelector(pdf, fonts);
        PdfPage page = pdf.AddPage(new PageSize(100, 100));
        svg.Draw(page.Content, selector, 0, 0);
        using var stream = new MemoryStream();
        pdf.Save(stream);
        string content = Encoding.Latin1.GetString(((PdfStream)pdf.Objects.Resolve((PdfReference)page.Dictionary["Contents"]!)).Data);
        return new Drawn(PdfDocument.Open(stream.ToArray()).Pages[0], content, selector);
    }

    private static double Width(string text, double size = 10) => ((Font)StandardFont.Helvetica).MeasureText(text, size);

    private static void At(double x, double y, Letter letter)
    {
        Assert.Equal(x, letter.X, 2);
        Assert.Equal(y, 100 - letter.Y, 2); // in the svg's y, down from the top
    }

    private static (double Left, double Top, double Right, double Bottom) Box(PathEvent path)
    {
        var points = path.Segments.SelectMany(s => s.Points).ToList();
        return (Math.Round(points.Min(p => p.X), 2), Math.Round(100 - points.Max(p => p.Y), 2), Math.Round(points.Max(p => p.X), 2), Math.Round(100 - points.Min(p => p.Y), 2));
    }

    // ---------------------------------------------------------------- text

    [Fact]
    public void Text_stands_on_its_point_in_its_font_size_and_color()
    {
        Drawn drawn = Draw("<text x='10' y='20' style='font-size:20;fill:#ff0000'>Hi</text>");

        Assert.Equal("Hi", drawn.Text);
        At(10, 20, drawn.Letters[0]);
        At(10 + Width("H", 20), 20, drawn.Letters[1]);
        Assert.Equal(20, drawn.Letters[0].FontSize, 3);
        Assert.Equal(0, drawn.Letters[0].Angle, 3);
        Assert.Equal([1.0, 0, 0], drawn.Letters[0].Color.Components);
    }

    [Theory]
    [InlineData("start", 0)]
    [InlineData("middle", 0.5)]
    [InlineData("end", 1)]
    public void Text_anchor_places_all_of_a_text_by_its_width(string anchor, double part)
    {
        Drawn drawn = Draw($"<text x='50' y='20' text-anchor='{anchor}'>Wide <tspan font-size='20'>and</tspan> on</text>");

        At(50 - (part * (Width("Wide ") + Width("and", 20) + Width(" on"))), 20, drawn.Letters[0]);
    }

    [Fact]
    public void A_tspan_with_a_position_starts_a_chunk_anchored_on_its_own()
    {
        Drawn drawn = Draw("<text x='50' y='20' text-anchor='end'>one<tspan x='50' y='40'>three</tspan><tspan dx='2' dy='3'>x</tspan></text>");

        At(50 - Width("one"), 20, drawn.Letters[0]);
        double start = 50 - Width("three") - 2 - Width("x");
        At(start, 40, drawn.Letters[3]);
        At(start + Width("three") + 2, 43, drawn.Letters[8]);
    }

    [Fact]
    public void The_position_of_a_tspan_goes_to_the_first_character_in_it_however_deep()
    {
        Drawn drawn = Draw("<text x='10' y='20'>A<tspan x='30' y='40'><tspan>B</tspan>C</tspan></text>");

        At(10, 20, drawn.Letters[0]);
        At(30, 40, drawn.Letters[1]);
        At(30 + Width("B"), 40, drawn.Letters[2]);
    }

    [Fact]
    public void Lists_place_and_turn_each_character()
    {
        // Two x for three characters: the third goes on after the second. The last angle holds for the rest (SVG 1.1, 10.5).
        Drawn drawn = Draw("<text x='10 30' y='20' rotate='0 90'>ABC</text>");

        At(10, 20, drawn.Letters[0]);
        At(30, 20, drawn.Letters[1]);
        At(30 + Width("B"), 20, drawn.Letters[2]);
        Assert.Equal([0.0, -90, -90], drawn.Letters.Select(l => Math.Round(l.Angle, 3))); // clockwise
    }

    [Fact]
    public void A_list_counts_the_characters_left_once_white_space_is_collapsed()
    {
        Drawn drawn = Draw("<text x='10 30 50' y='20'>\n    A\n    <tspan>B</tspan>\n  </text>");

        Assert.Equal(["A", " ", "B"], drawn.Letters.Select(l => l.Text));
        At(10, 20, drawn.Letters[0]);
        At(50, 20, drawn.Letters[2]);
    }

    [Theory]
    [InlineData("<text y='20'>  a   b\n c  </text>", "a b c")]
    [InlineData("<text y='20'>a\nb\tc</text>", "ab c")] // a line break is nothing, a tab a space
    [InlineData("<text y='20'><tspan>a</tspan>  <tspan> b</tspan></text>", "a b")]
    [InlineData("<text y='20' xml:space='preserve'> a\nb </text>", " a b ")]
    [InlineData("<g xml:space='preserve'><text y='20'> a  b<tspan xml:space='default'>  c  </tspan></text></g>", " a  b c")]
    public void White_space_is_as_xml_space_says(string text, string shown) => Assert.Equal(shown, Draw(text).Text);

    [Fact]
    public void Baseline_shift_raises_an_elements_own_characters_only()
    {
        // As Antenna House draws it: the text element's own shift counts, and a tspan's isn't added to it.
        Drawn drawn = Draw("<text x='10' y='20' baseline-shift='3'>A<tspan>B</tspan><tspan baseline-shift='2'>C</tspan><tspan baseline-shift='-50%'>D</tspan></text>");

        Assert.Equal([17.0, 20, 18, 25], drawn.Letters.Select(l => Math.Round(100 - l.Y, 2)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("PdfLibTest-Regular.ttf")] // embedded, with two-byte codes, which PDF's own word spacing skips
    public void Letter_and_word_spacing_move_what_follows(string? file)
    {
        FontRegistry fonts = new();
        if (file is not null)
        {
            fonts.AddFile("Own", FontStyle.Regular, Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", file));
        }

        string family = file is null ? "Helvetica" : "Own";
        List<Letter> plain = Draw($"<text x='10' y='20' font-family='{family}'>A A A</text>", fonts).Letters;
        List<Letter> spaced = Draw($"<text x='10' y='20' font-family='{family}' letter-spacing='1' word-spacing='-0.5'>A A A</text>", fonts).Letters;

        Assert.Equal(plain[2].X + 2 - 0.5, spaced[2].X, 2);
        Assert.Equal(plain[4].X + 4 - 1, spaced[4].X, 2);
    }

    [Fact]
    public void Text_with_a_stroke_is_outlined()
    {
        Assert.Contains("2 Tr", Draw("<text y='20' fill='white' stroke='black' stroke-width='0.5'>A</text>").Content, StringComparison.Ordinal);
        Assert.Contains("1 Tr", Draw("<text y='20' fill='none' stroke='black'>A</text>").Content, StringComparison.Ordinal);
        Assert.DoesNotContain(" Tr", Draw("<text y='20'>A</text>").Content, StringComparison.Ordinal);
        Assert.Empty(Draw("<text y='20' fill='none'>A</text><text y='20' visibility='hidden'>A</text>").Letters);
    }

    [Fact]
    public void Hidden_characters_keep_their_place()
    {
        Letter letter = Assert.Single(Draw("<text x='10' y='20'>A<tspan visibility='hidden'>BC</tspan>D</text>").Letters, l => l.Text == "D");

        At(10 + Width("ABC"), 20, letter);
    }

    [Fact]
    public void A_character_the_font_lacks_comes_from_the_next_font_that_has_it()
    {
        Drawn drawn = Draw("<text x='10' y='20' font-family='Symbol, Helvetica'>αA</text>");

        Assert.Equal("αA", drawn.Text);
        Assert.Equal(["Symbol", "Helvetica"], drawn.Letters.Select(l => l.FontName));
        At(10 + ((Font)StandardFont.Symbol).MeasureText("α", 10), 20, drawn.Letters[1]);
    }

    [Fact]
    public void A_character_no_font_has_is_a_question_mark_with_a_warning()
    {
        Drawn drawn = Draw("<text x='10' y='20'>A\u4E00</text>");

        Assert.Equal("A?", drawn.Text);
        Assert.Contains("U+4E00", Assert.Single(drawn.Fonts.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void Font_properties_are_inherited_from_the_svg_down()
    {
        Drawn drawn = Draw("<g font-size='20' font-weight='bold'><text y='50'>A<tspan font-size='50%' font-weight='normal' font-style='italic'>B</tspan></text></g>");

        Assert.Equal([20.0, 10], drawn.Letters.Select(l => Math.Round(l.FontSize, 3)));
        Assert.Equal(["Helvetica-Bold", "Helvetica-Oblique"], drawn.Letters.Select(l => l.FontName));
    }

    [Theory]
    [InlineData("xx-small", 9)]
    [InlineData("small", 13)]
    [InlineData("medium", 16)]
    [InlineData("xxx-large", 48)]
    [InlineData("larger", 12)]
    [InlineData("smaller", 8.333)]
    [InlineData("1.5em", 15)]
    [InlineData("inherit", 10)]
    public void A_font_size_may_be_a_word_or_relative(string size, double expected) =>
        Assert.Equal(expected, Assert.Single(Draw($"<text y='50' font-size='{size}'>A</text>").Letters).FontSize, 2);

    [Theory]
    [InlineData("<text x='10' y='20' letter-spacing='0.1em' font-size='20'>AA</text>", 20, 2)] // of its own size, whichever comes first
    [InlineData("<g letter-spacing='0.1em'><text x='10' y='20' font-size='20'>AA</text></g>", 20, 1)] // worked out where it is set, as browsers do
    public void Spacing_in_em_is_of_the_font_size_where_it_is_set(string text, double size, double spacing) =>
        At(10 + Width("A", size) + spacing, 20, Draw(text).Letters[1]);

    [Fact]
    public void Text_may_be_placed_in_percent_and_in_em()
    {
        Letter letter = Assert.Single(Draw("<svg x='10' width='80' height='50'><text x='50%' y='40%' dx='-1em' dy='0.35em'>A</text></svg>").Letters);

        At(10 + 40 - 10, 20 + 3.5, letter);
    }

    [Fact]
    public void Text_in_xsl_fo_takes_the_formatters_fonts()
    {
        FoBlockTests.Formatted formatted = FoBlockTests.Format(
            "<fo:block font-size='0pt'><fo:instream-foreign-object><svg width='100pt' height='50pt' viewBox='0 0 100 50'><text x='10' y='20' font-family='Helvetica' font-size='10'>Hi</text></svg></fo:instream-foreign-object></fo:block>");

        Assert.Equal(("Hi", 180.0, 10.0), FoBlockTests.Lines(formatted.Pages[0]).Select(l => (l.Text, Math.Round(l.Baseline, 3), Math.Round(l.Left, 3))).Single());
    }

    // ---------------------------------------------------------------- shapes

    [Theory]
    [InlineData("<rect x='10%' y='20%' width='50%' height='10%'/>", 8, 8, 48, 12)]
    [InlineData("<rect width='100%' height='100%'/>", 0, 0, 80, 40)]
    [InlineData("<ellipse cx='50%' cy='50%' rx='10%' ry='10%'/>", 32, 16, 48, 24)]
    [InlineData("<circle cx='50%' cy='50%' r='10%'/>", 33.68, 13.68, 46.32, 26.32)] // of the root of half of 80² + 40²
    [InlineData("<line x1='25%' y1='50%' x2='75%' y2='100%' stroke='black'/>", 20, 20, 60, 40)]
    public void A_percentage_is_of_the_frame_a_shape_is_in(string shape, double left, double top, double right, double bottom)
    {
        var (shapes, _, _) = Draw($"<svg width='40' height='20' viewBox='0 0 80 40' overflow='visible'><g transform='scale(2)'>{shape}</g></svg>").Recorded;

        Assert.Equal((left, top, right, bottom), Box(Assert.Single(shapes)));
    }

    [Fact]
    public void Lines_clips_and_references_may_be_given_in_percent()
    {
        Drawn drawn = Draw(
            "<clipPath id='c'><rect width='50%' height='25%'/></clipPath><rect width='90' height='90' clip-path='url(#c)'/><defs><rect id='r' width='5' height='5'/></defs><use href='#r' x='50%' y='10%'/>" +
            "<path d='M0 0H50' stroke='black' stroke-width='2%' stroke-dasharray='4%,2%' stroke-dashoffset='1%'/>");
        var (shapes, clips, _) = drawn.Recorded;

        Assert.Equal((0, 0, 50, 25), Box(Assert.Single(clips)));
        Assert.Equal((50, 10, 55, 15), Box(shapes[1]));
        Assert.Contains("2 w", drawn.Content, StringComparison.Ordinal);
        Assert.Contains("[4 2] 1 d", drawn.Content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<rect width='9' height='9' fill='currentColor'/>", 0, 0, 0)] // black unless color says otherwise
    [InlineData("<rect width='9' height='9' color='#ff0000' fill='currentcolor'/>", 1, 0, 0)]
    [InlineData("<g color='red' style='color:#0000ff'><rect width='9' height='9' fill='currentColor'/></g>", 0, 0, 1)]
    [InlineData("<g color='#0000ff' fill='currentColor'><rect width='9' height='9' color='#00ff00'/></g>", 0, 1, 0)] // the color of the shape itself
    [InlineData("<g fill='#00ff00'><g fill='currentColor'><rect width='9' height='9' color='inherit' fill='#ff0000'/></g></g>", 1, 0, 0)]
    public void CurrentColor_is_the_color_property(string shape, double red, double green, double blue)
    {
        double[] components = [.. Assert.Single(Draw(shape).Recorded.Shapes).FillColor.Components];

        Assert.Equal([red, green, blue], components.Length == 1 ? [components[0], components[0], components[0]] : components);
    }

    [Fact]
    public void CurrentColor_draws_lines_and_text_too()
    {
        Drawn drawn = Draw("<g color='#ff0000'><path d='M0 0H50' fill='none' stroke='currentColor'/><text y='20' fill='currentColor'>A<tspan color='#0000ff'>B</tspan></text></g><rect width='9' height='9' color='transparent' fill='currentColor'/>");

        Assert.Equal([1.0, 0, 0], Assert.Single(drawn.Recorded.Shapes).StrokeColor.Components); // and no rect
        Assert.Equal([[1.0, 0, 0], [0.0, 0, 1]], drawn.Letters.Select(l => l.Color.Components.ToArray()));
    }

    [Theory]
    [InlineData("<path d='M10 50H90' {0}/>", false)]
    [InlineData("<polyline points='10,10 50,50 90,90' {0}/>", false)]
    [InlineData("<path d='M10 10C20 20 30 30 40 40Z' {0}/>", false)]
    [InlineData("<path d='M10 10H50ZV50' {0}/>", false)] // two lines, one after the other
    [InlineData("<path d='M10 10H50V10.1Z' {0}/>", true)]
    [InlineData("<path d='M10 10C10 20 30 20 30 10' {0}/>", true)]
    public void A_shape_all_on_one_line_has_nothing_to_fill(string shape, bool filled)
    {
        // Viewers draw a fill without an inside as a thin line; browsers and Antenna House draw nothing.
        Assert.Equal(filled, Draw(shape.Replace("{0}", "", StringComparison.Ordinal)).Recorded.Shapes.Count == 1);

        PathEvent stroked = Assert.Single(Draw(shape.Replace("{0}", "stroke='red'", StringComparison.Ordinal)).Recorded.Shapes);
        Assert.Equal((filled, true), (stroked.Fill, stroked.Stroke));
    }

    // ---------------------------------------------------------------- frames, symbols and use

    [Fact]
    public void A_nested_svg_has_user_units_of_its_own_and_is_clipped_to_its_frame()
    {
        var (shapes, clips, _) = Draw("<svg x='10' y='20' width='40' height='20' viewBox='0 0 20 10'><rect x='5' y='5' width='100' height='5'/></svg>").Recorded;

        Assert.Equal((20, 30, 220, 40), Box(Assert.Single(shapes)));
        Assert.Equal((10, 20, 50, 40), Box(Assert.Single(clips)));
    }

    [Theory]
    [InlineData("", 30, 20, 50, 40)] // xMidYMid meet
    [InlineData("xMinYMin", 20, 20, 40, 40)]
    [InlineData("xMaxYMax meet", 40, 20, 60, 40)]
    [InlineData("none", 20, 20, 60, 40)]
    [InlineData("xMidYMin slice", 20, 20, 60, 60)]
    [InlineData("middle", 30, 20, 50, 40)] // not a value: as if it weren't given
    [InlineData("middle slice", 30, 20, 50, 40)]
    public void PreserveAspectRatio_fits_the_viewbox_into_the_frame(string value, double left, double top, double right, double bottom)
    {
        string attribute = value.Length == 0 ? "" : $"preserveAspectRatio='{value}'";
        var (shapes, _, _) = Draw($"<svg x='20' y='20' width='40' height='20' viewBox='0 0 10 10' {attribute}><rect width='10' height='10'/></svg>").Recorded;

        Assert.Equal((left, top, right, bottom), Box(Assert.Single(shapes)));
    }

    [Fact]
    public void A_frame_may_be_sized_in_percent_or_show_what_overflows()
    {
        var (shapes, clips, _) = Draw("<svg width='50%' height='50%' viewBox='0 0 10 10' overflow='visible'><rect width='20' height='10'/></svg><svg><rect width='5' height='5'/></svg>").Recorded;

        Assert.Equal((0, 0, 100, 50), Box(shapes[0]));
        Assert.Equal((0, 0, 100, 100), Box(Assert.Single(clips))); // the second one's: a frame without a size is all there is
    }

    [Theory]
    [InlineData("href")]
    [InlineData("xlink:href")]
    public void Use_draws_an_element_again_moved_and_in_its_own_paint(string href)
    {
        var (shapes, _, _) = Draw(
            $"<defs><g id='mark'><rect width='10' height='10'/><rect x='20' width='10' height='10' fill='blue'/></g></defs><use {href}='#mark' x='5' y='40' fill='red'/><use {href}='#mark' transform='scale(2)'/>").Recorded;

        Assert.Equal([(5, 40, 15, 50), (25, 40, 35, 50), (0, 0, 20, 20), (40, 0, 60, 20)], shapes.Select(Box));
        Assert.Equal([[1.0, 0, 0], [0.0, 0, 1], [0.0], [0.0, 0, 1]], shapes.Select(s => s.FillColor.Components.ToArray()));
    }

    [Fact]
    public void A_symbol_is_drawn_only_through_use_at_the_size_use_gives()
    {
        var (shapes, clips, _) = Draw("<symbol id='s' viewBox='0 0 10 10'><rect width='10' height='10'/></symbol><use href='#s' x='10' y='20' width='30' height='40'/>").Recorded;

        Assert.Equal((10, 25, 40, 55), Box(Assert.Single(shapes))); // whole and centered
        Assert.Equal((10, 20, 40, 60), Box(Assert.Single(clips)));
    }

    [Fact]
    public void A_clip_path_may_use_a_shape()
    {
        var (_, clips, _) = Draw("<defs><rect id='r' width='20' height='10' transform='translate(5,5)'/><clipPath id='c'><use href='#r' x='10'/></clipPath></defs><rect width='90' height='90' clip-path='url(#c)'/>").Recorded;

        Assert.Equal((15, 5, 35, 15), Box(Assert.Single(clips)));
    }

    [Fact]
    public void Data_of_another_vocabulary_is_left_out()
    {
        Drawn drawn = Draw("<d:points xmlns:d='urn:data'><d:point name='A'>text</d:point></d:points><rect width='10' height='10'/><text y='50'>A<d:note xmlns:d='urn:data'>no</d:note></text>");

        Assert.Single(drawn.Recorded.Shapes);
        Assert.Equal("A", drawn.Text);
    }

    // ---------------------------------------------------------------- images

    // Two pixels wide and one high.
    private static readonly string Bitmap = "data:;base64," + Convert.ToBase64String(
        [.. "BM"u8, 62, 0, 0, 0, 0, 0, 0, 0, 54, 0, 0, 0, 40, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0, 1, 0, 24, 0, 0, 0, 0, 0, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 255, 255, 0, 0, 0, 0]);

    [Theory]
    [InlineData("", 10, 25, 40, 20, 0)] // whole and centered
    [InlineData("preserveAspectRatio='none'", 10, 20, 40, 30, 0)]
    [InlineData("preserveAspectRatio='xMinYMid slice'", 10, 20, 60, 30, 1)]
    public void An_embedded_image_is_fitted_into_its_box(string attribute, double left, double top, double width, double height, int clips)
    {
        var recorded = Draw($"<image x='10' y='20' width='40' height='30' {attribute} xlink:href='{Bitmap}'/>").Recorded;

        Matrix ctm = Assert.Single(recorded.Images).Ctm;
        Assert.Equal((left, top, width, height), (Math.Round(ctm.E, 2), Math.Round(100 - ctm.F - ctm.D, 2), Math.Round(ctm.A, 2), Math.Round(ctm.D, 2)));
        Assert.Equal(clips, recorded.Clips.Count);
    }

    // ---------------------------------------------------------------- patterns

    private const string Dots = "<pattern id='dots' x='5' width='10' height='10' patternUnits='userSpaceOnUse'><rect width='4' height='4' fill='red'/></pattern>";

    [Fact]
    public void A_pattern_is_repeated_over_the_shape_and_clipped_to_it()
    {
        var (shapes, clips, _) = Draw($"{Dots}<rect x='10' y='10' width='20' height='10' fill='url(#dots)' stroke='black'/>").Recorded;

        // Tiles begin at 5, 15, 25; the rect shows half of the first and of the last. Then its own line.
        Assert.Equal([(5, 10, 9, 14), (15, 10, 19, 14), (25, 10, 29, 14), (10, 10, 30, 20)], shapes.Select(Box));
        Assert.True(shapes[^1].Stroke && !shapes[^1].Fill);
        Assert.Equal((10, 10, 30, 20), Box(Assert.Single(clips)));
    }

    [Theory]
    [InlineData("x='5' y='5' width='20' height='20' patternUnits='userSpaceOnUse'", 4, 4, 25, 25, 29, 29)]
    [InlineData("width='0.5' height='0.5'", 4, 4, 30, 30, 34, 34)]
    [InlineData("x='0.1' y='0.2' width='0.5' height='0.5'", 4, 4, 22, 24, 26, 28)]
    [InlineData("x='0.1' y='0.2' width='0.5' height='0.5' patternContentUnits='objectBoundingBox'", 0.2, 0.2, 22, 24, 26, 28)]
    [InlineData("x='22' y='24' width='10' height='10' patternUnits='userSpaceOnUse' patternContentUnits='objectBoundingBox'", 0.2, 0.2, 22, 24, 26, 28)]
    [InlineData("x='5' width='10' height='10' patternUnits='userSpaceOnUse' patternTransform='rotate(90)'", 4, 2, 28, 25, 30, 29)]
    public void A_patterns_drawing_begins_at_the_corner_of_its_tile(string pattern, double width, double height, double left, double top, double right, double bottom)
    {
        // As browsers draw it. Antenna House does too, but for the last two here: units mixed, and a turned pattern with an x.
        var (shapes, _, _) = Draw(string.Create(CultureInfo.InvariantCulture, $"<pattern id='p' {pattern}><rect width='{width}' height='{height}'/></pattern><rect x='20' y='20' width='20' height='20' fill='url(#p)'/>")).Recorded;

        Assert.Contains((left, top, right, bottom), shapes.Select(Box));
    }

    [Theory]
    [InlineData("<rect width='10' height='10'/>", false)]
    [InlineData("<rect width='11' height='10'/>", true)]
    [InlineData("<path d='M5 0V10' stroke='red' stroke-width='4'/>", false)]
    [InlineData("<path d='M5 0V10' stroke='red' stroke-width='4' stroke-linecap='square'/>", true)]
    [InlineData("<path d='M1 0V10' stroke='red' stroke-width='4'/>", true)]
    [InlineData("<circle cx='5' cy='5' r='4' fill='none' stroke='red' stroke-width='2'/>", false)]
    [InlineData("<circle cx='5' cy='5' r='4' fill='none' stroke='red' stroke-width='3'/>", true)]
    [InlineData("<svg width='10' height='10'><rect width='50' height='50'/></svg>", false)] // clipped already
    [InlineData("<g transform='scale(2)'><rect width='6' height='5'/></g>", true)]
    [InlineData("<text y='8'>A</text>", true)] // its size comes with its font
    public void A_tile_is_clipped_where_its_drawing_could_leave_it(string content, bool clipped)
    {
        // A clip on every tile shows in viewers as thin lines between the tiles of a turned pattern.
        var (_, clips, _) = Draw($"<pattern id='p' width='10' height='10' patternUnits='userSpaceOnUse'>{content}</pattern><rect x='20' width='20' height='10' fill='url(#p)'/>").Recorded;

        int inTiles = content.StartsWith("<svg", StringComparison.Ordinal) ? 2 : 0;
        Assert.Equal((20, 0, 40, 10), Box(clips[0]));
        Assert.Equal(1 + inTiles + (clipped ? 2 : 0), clips.Count);
        if (clipped)
        {
            Assert.Equal([(20, 0, 30, 10), (30, 0, 40, 10)], clips.Skip(1).Select(Box));
        }
    }

    [Fact]
    public void A_fine_pattern_may_repeat_tens_of_thousands_of_times()
    {
        var (shapes, _, _) = Draw("<pattern id='p' width='0.5' height='0.5' patternUnits='userSpaceOnUse'><rect width='0.25' height='0.5'/></pattern><rect width='100' height='100' fill='url(#p)'/>").Recorded;

        Assert.Equal(40000, shapes.Count);
        Assert.Equal((99.5, 99.5, 99.75, 100), Box(shapes[^1]));
    }

    [Theory]
    [InlineData("x='1e17'")]
    [InlineData("y='-1e17'")]
    [InlineData("patternTransform='translate(1e17 1e17) rotate(30)'")]
    public void A_pattern_that_begins_far_away_comes_to_an_end(string far) =>
        Assert.InRange(Draw($"<pattern id='p' width='10' height='10' patternUnits='userSpaceOnUse' {far}><rect width='5' height='5'/></pattern><rect width='40' height='40' fill='url(#p)'/>").Recorded.Shapes.Count, 0, 100);

    [Fact]
    public void Tiles_of_a_turned_pattern_that_miss_the_shape_arent_drawn()
    {
        // A bar of 4 by 80 covers 320 square units, 80 tiles of 2 by 2. In a grid turned by 45 degrees its box holds about 900.
        var (shapes, _, _) = Draw("<pattern id='p' width='2' height='2' patternUnits='userSpaceOnUse' patternTransform='rotate(45)'><rect width='1' height='2'/></pattern><rect x='10' y='10' width='4' height='80' fill='url(#p)'/>").Recorded;

        Assert.InRange(shapes.Count, 80, 200);
        Assert.All(shapes.Select(Box), box => Assert.True(box.Right > 10 - 2 && box.Left < 14 + 2 && box.Bottom > 10 - 2 && box.Top < 90 + 2));
    }

    [Fact]
    public void A_pattern_may_be_in_a_pattern_and_clip_its_drawing()
    {
        var (shapes, clips, _) = Draw(
            "<clipPath id='half' clipPathUnits='objectBoundingBox'><rect width='0.5' height='1'/></clipPath>" +
            "<pattern id='in' width='5' height='5' patternUnits='userSpaceOnUse'><rect width='2' height='2' fill='blue'/></pattern>" +
            "<pattern id='out' x='10' width='20' height='20' patternUnits='userSpaceOnUse'><rect width='10' height='5' fill='url(#in)'/><rect y='10' width='8' height='8' clip-path='url(#half)'/></pattern>" +
            "<rect x='10' y='20' width='40' height='20' fill='url(#out)' stroke='none'/>").Recorded;

        Assert.Equal([(10, 20, 12, 22), (15, 20, 17, 22), (10, 30, 18, 38), (30, 20, 32, 22), (35, 20, 37, 22), (30, 30, 38, 38)], shapes.Select(Box));
        Assert.Equal([(10, 20, 50, 40), (10, 20, 20, 25), (10, 30, 14, 38), (30, 20, 40, 25), (30, 30, 34, 38)], clips.Select(Box));
    }

    [Fact]
    public void A_pattern_may_be_sized_by_the_shape_and_take_the_rest_from_another_one()
    {
        // Half the shape wide and as high, its drawing in a viewBox; everything but the size comes from #base.
        var (shapes, _, _) = Draw(
            "<pattern id='base' viewBox='0 0 10 10' preserveAspectRatio='none'><rect width='5' height='10' fill='blue'/></pattern><pattern id='p' width='0.5' height='100%' href='#base'/>" +
            "<rect x='10' y='20' width='40' height='30' fill='url(#p)'/>").Recorded;

        Assert.Equal([(10, 20, 20, 50), (30, 20, 40, 50)], shapes.Select(Box));
    }

    [Fact]
    public void A_pattern_may_be_turned_and_keeps_the_shapes_opacity()
    {
        Drawn drawn = Draw("<pattern id='p' width='50' height='10' patternUnits='userSpaceOnUse' patternTransform='rotate(90)'><rect width='50' height='5'/></pattern><rect width='10' height='50' fill='url(#p)' opacity='0.5'/>");

        Assert.Equal((5, 0, 10, 50), Box(Assert.Single(drawn.Recorded.Shapes))); // a vertical bar at the right: x' = -y
        Assert.Contains(" gs", drawn.Content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("M20 20 H60", "stroke-width='4'", 20, 18, 60, 22)]
    [InlineData("M20 20 H60", "stroke-width='4' stroke-linecap='square'", 18, 18, 62, 22)]
    [InlineData("M20 20 H60", "stroke-width='4' stroke-linecap='round'", 18, 18, 62, 22)]
    [InlineData("M20 60 L40 60 L40 20", "stroke-width='4'", 20, 20, 42, 62)] // a mitered corner
    [InlineData("M20 60 L40 60 L40 20", "stroke-width='4' stroke-linejoin='bevel'", 20, 20, 42, 62)]
    [InlineData("M20 20 H60 V60 H20 Z", "stroke-width='4'", 18, 18, 62, 62)]
    public void A_pattern_may_paint_a_stroke(string path, string stroke, double left, double top, double right, double bottom)
    {
        var (shapes, clips, _) = Draw($"{Dots}<path d='{path}' fill='none' stroke='url(#dots)' {stroke}/>").Recorded;

        Assert.NotEmpty(shapes);
        Assert.All(shapes, s => Assert.True(s.Fill)); // the pattern's dots, no line
        Assert.Equal((left, top, right, bottom), Box(clips[0]));
    }

    [Theory]
    [InlineData("", true)] // the corner's tip is filled
    [InlineData("stroke-linejoin='bevel'", false)]
    [InlineData("stroke-miterlimit='1'", false)]
    public void A_painted_strokes_corner_is_joined_as_the_line_would_be(string join, bool tip)
    {
        PathEvent area = Draw($"{Dots}<path d='M20 60 L40 60 L40 20' fill='none' stroke='url(#dots)' stroke-width='4' {join}/>").Recorded.Clips[0];

        Assert.Equal(tip, area.Segments.SelectMany(s => s.Points).Any(p => Math.Abs(p.X - 42) < 0.01 && Math.Abs(p.Y - 38) < 0.01));
    }

    [Fact]
    public void A_gradient_or_pattern_where_nothing_shows_is_no_reason_to_refuse()
    {
        // Tick marks with a fill left over from a drawing program: lines without an inside.
        var (shapes, _, _) = Draw("<linearGradient id='g'/><path d='M10 10v5M20 10v5' fill='url(#g)' stroke='black'/><path d='M10 10' fill='none' stroke='url(#g)'/>").Recorded;

        Assert.True(Assert.Single(shapes).Stroke);
    }

    // ---------------------------------------------------------------- lines

    [Theory]
    [InlineData("stroke-dasharray='4 2' stroke-dashoffset='1'", "[4 2] 1 d")]
    [InlineData("stroke-dasharray='4 2' stroke-dashoffset='-1'", "[4 2] 5 d")]
    [InlineData("stroke-dasharray='3' stroke-dashoffset='7'", "[3 3] 1 d")]
    public void Dashes_start_where_the_offset_says(string attributes, string expected) =>
        Assert.Contains(expected, Draw($"<path d='M0 0 H50' stroke='black' {attributes}/>").Content, StringComparison.Ordinal);

    [Fact]
    public void Numbers_need_no_separator_before_a_sign()
    {
        Assert.Equal((5, 10, 30, 40), Box(Assert.Single(Draw("<polygon points='10-5,30 25-5 5' transform='translate(5 15)rotate(0)'/>".Replace("10-5,30 25-5 5", "25-5,25 25 0-5", StringComparison.Ordinal)).Recorded.Shapes)));
    }

    // ---------------------------------------------------------------- what isn't drawn

    [Theory]
    [InlineData("<text><textPath href='#p'>A</textPath></text>", "<textPath>")]
    [InlineData("<text textLength='50'>A</text>", "textLength")]
    [InlineData("<text writing-mode='tb'>A</text>", "writing-mode=\"tb\"")]
    [InlineData("<g text-decoration='underline'><text>A</text></g>", "text-decoration=\"underline\"")]
    [InlineData("<text>\u05D0</text>", "U+05D0")]
    [InlineData("<linearGradient id='g'/><text fill='url(#g)'>A</text>", "painted with #g")]
    [InlineData("<foreignObject/>", "<foreignObject>")]
    [InlineData("<use href='other.svg#a'/>", "other.svg#a")]
    [InlineData("<use href='#a'/>", "#a, which this svg doesn't have")]
    [InlineData("<use/>", "needs href")]
    [InlineData("<g id='a'><use href='#a'/></g>", "lead back to themselves")]
    [InlineData("<image width='10' height='10' href='logo.png'/>", "logo.png")]
    [InlineData("<image width='10' height='10' href='data:image/png;base64,AAAA'/>", "can't be read")]
    [InlineData("<linearGradient id='g'/><rect width='10' height='10' fill='url(#g)'/>", "<linearGradient>")]
    [InlineData("<rect width='10' height='10' fill='url(#g)'/>", "#g, which this svg doesn't have")]
    [InlineData("<pattern id='p' href='#p' width='1' height='1'/><rect width='10' height='10' fill='url(#p)'/>", "refers to itself")]
    [InlineData("<pattern id='p' width='0.001' height='0.001'/><rect width='10' height='10' fill='url(#p)'/>", "250000 times")]
    [InlineData("<pattern id='p' width='1' height='1'/><path d='M0 0 H9' stroke-dasharray='1' stroke='url(#p)'/>", "dashed")]
    [InlineData("<clipPath id='c' clipPathUnits='objectBoundingBox'><rect width='1' height='1'/></clipPath><text clip-path='url(#c)'>A</text>", "around text")]
    [InlineData("<style>text { fill: red }</style><text>A</text>", "<style>")]
    [InlineData("<text font-size='1rem'>A</text>", "font-size=\"1rem\"")]
    [InlineData("<g font-size='1rem'><text font-size='2em'>A</text></g>", "font-size=\"2em\"")] // of a size that isn't known
    [InlineData("<g font-size='1rem' letter-spacing='1em'><text font-size='9'>A</text></g>", "letter-spacing=\"1em\"")]
    [InlineData("<text font-weight='heavy'>A</text>", "font-weight=\"heavy\"")]
    [InlineData("<text word-spacing='5%'>A</text>", "word-spacing=\"5%\"")]
    [InlineData("<g font-variant='small-caps' text-decoration='underline'><text text-decoration='none'>A</text></g>", "font-variant=\"small-caps\"")]
    [InlineData("<path d='M0 0H9' stroke='black' stroke-dasharray='1' stroke-dashoffset='1em'/>", "stroke-dashoffset=\"1em\"")]
    [InlineData("<text stroke='black' stroke-dasharray='1' stroke-dashoffset='1em'>A</text>", "stroke-dashoffset=\"1em\"")]
    [InlineData("<rect width='9' height='9' color='var(--c)' fill='currentColor'/>", "var(--c)")]
    public void What_isnt_supported_is_refused_by_name(string content, string named)
    {
        var error = Assert.Throws<FoException>(() => SvgDrawing.Load(Svg(content)));
        Assert.Contains(named, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<g text-decoration='underline'><rect width='5' height='5'/><text text-decoration='none'>A</text></g>")]
    [InlineData("<text writing-mode='lr-tb' dominant-baseline='auto' font-variant='normal'>A</text>")]
    [InlineData("<style>\n</style><text>A</text>")]
    public void What_changes_nothing_isnt_refused(string content) => Assert.Equal("A", Draw(content).Text);

    [Theory]
    [InlineData("font-size='medium'")] // what drawing programs write on every shape
    [InlineData("font-size='1rem'")]
    [InlineData("font-size='-1'")]
    [InlineData("font-weight='heavy'")]
    [InlineData("letter-spacing='0.05em'")]
    [InlineData("word-spacing='1rem'")]
    [InlineData("stroke-dashoffset='5%'")]
    [InlineData("stroke-dashoffset='1em'")]
    [InlineData("stroke='black' stroke-dasharray='none' stroke-dashoffset='1em'")]
    [InlineData("color='var(--c)'")]
    public void A_value_a_shape_has_no_use_for_is_no_reason_to_refuse_it(string attribute)
    {
        Assert.Single(Draw($"<rect width='5' height='5' {attribute}/>").Recorded.Shapes);
        Assert.Equal("A", Draw($"<g {attribute}><text y='9' font-size='9' font-weight='bold' letter-spacing='0' word-spacing='0'>A</text></g>").Text);
    }

    [Fact]
    public void Elements_that_multiply_without_end_are_refused()
    {
        // Each of 30 groups uses the one before it ten times: 10 to the 30th rects.
        string groups = string.Concat(Enumerable.Range(1, 30).Select(i => $"<g id='g{i}'>{string.Concat(Enumerable.Repeat($"<use href='#g{i - 1}'/>", 10))}</g>"));

        var error = Assert.Throws<FoException>(() => SvgDrawing.Load(Svg($"<defs><rect id='g0' width='1' height='1'/>{groups}</defs><use href='#g30'/>")));
        Assert.Contains("repeat too often", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<rect width='1' height='1' fill='url(#p3)'/>")] // each of 10,000 tiles fills 10,000 of another pattern
    [InlineData("<path d='{0}'/>")] // each draws 20,000 lines
    public void Patterns_that_multiply_without_end_are_refused(string content)
    {
        string patterns = string.Concat(Enumerable.Range(1, 3).Select(i =>
            $"<pattern id='p{i}' width='0.01' height='0.01' patternUnits='userSpaceOnUse'>{(i == 1 ? "<rect width='1' height='1'/>" : $"<rect width='1' height='1' fill='url(#p{i - 1})'/>")}</pattern>"));
        string drawing = content.Replace("{0}", "M0 0" + string.Concat(Enumerable.Repeat("L1 1", 20000)), StringComparison.Ordinal);

        var error = Assert.Throws<FoException>(() => SvgDrawing.Load(Svg(
            $"{patterns}<pattern id='p' width='1' height='1' patternUnits='userSpaceOnUse'>{drawing}</pattern><rect width='100' height='100' fill='url(#p)'/>")));
        Assert.Contains("repeat too often", error.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- the drawing

    [Fact]
    public void A_drawing_has_its_size_in_points_and_scales_into_a_box()
    {
        var svg = SvgDrawing.Load(new MemoryStream("<!DOCTYPE svg PUBLIC '-//W3C//DTD SVG 1.1//EN' 'http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd'><svg width='50mm' height='96px' viewBox='0 0 10 10'><rect width='10' height='10'/></svg>"u8.ToArray()));
        Assert.Equal((50 * 72 / 25.4, 72.0), (svg.Width, svg.Height));

        var pdf = new PdfDocument();
        PdfPage page = pdf.AddPage(new PageSize(100, 100));
        svg.Draw(page.Content, new FoFontSelector(pdf), 20, 10, 60, 40);
        using var stream = new MemoryStream();
        pdf.Save(stream);
        var recorder = new Recorder();
        PdfDocument.Open(stream.ToArray()).Pages[0].ReadContent(recorder);

        Assert.Equal((30, 50, 70, 90), Box(recorder.Paths.Single(p => p.Fill))); // 40 by 40, centered in the box
    }

    [Fact]
    public void A_drawing_can_go_on_several_documents()
    {
        var svg = SvgDrawing.Load(Svg("<text x='10' y='20'>Hi</text>"));

        Assert.Equal("Hi", Draw(svg).Text);
        Assert.Equal("Hi", Draw(svg).Text);
    }

    [Fact]
    public void Only_an_svg_element_is_a_drawing()
    {
        var error = Assert.Throws<FoException>(() => SvgDrawing.Load(new XElement("html")));
        Assert.Contains("html, not svg", error.Message, StringComparison.Ordinal);
    }
}
