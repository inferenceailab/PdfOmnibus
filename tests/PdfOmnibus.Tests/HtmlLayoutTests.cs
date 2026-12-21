using PdfOmnibus.Fo;
using PdfOmnibus.Html;
using PdfOmnibus.Html.Layout;
using static PdfOmnibus.Tests.FoBlockTests;

namespace PdfOmnibus.Tests;

/// <summary>
/// Styled HTML laid out as formatting objects: blocks and their box model, inline text and white space,
/// lists with markers and counters, tables, images, links and breaks, and the layout modes refused by name. Pages are
/// A4 with the user agent's 75px (56.25pt) margins and the body's 8px (6pt) margin, unless a test sets them.
/// </summary>
public class HtmlLayoutTests
{
    private const double Margin = 56.25 + 6;

    private static (List<PdfPage> Pages, FoFormatter Formatter, FoDocument Fo) Render(string html) =>
        RenderWithContent(html) is var (pages, formatter, fo, _) ? (pages, formatter, fo) : default;

    private static (List<PdfPage> Pages, FoFormatter Formatter, FoDocument Fo, List<string> Content) RenderWithContent(string html, PdfOmnibus.Fonts.IFontResolver? fonts = null)
    {
        FoDocument fo = HtmlLayout.Build(HtmlDocument.Parse(html), new Uri(Path.GetTempPath()), null, null, out PdfOmnibus.Fonts.IFontResolver faces);
        var document = new PdfDocument { CompressContent = false };
        var formatter = fonts is null ? new FoFormatter(fo, faces) : new FoFormatter(fo, faces, fonts);
        IReadOnlyList<PdfPage> written = formatter.Format(document);
        using var stream = new MemoryStream();
        document.Save(stream);
        List<string> content = [.. written.Select(page => System.Text.Encoding.Latin1.GetString(((PdfOmnibus.Objects.PdfStream)document.Objects.Resolve((PdfOmnibus.Objects.PdfReference)page.Dictionary["Contents"]!)).Data))];
        return ([.. PdfDocument.Open(stream.ToArray()).Pages], formatter, fo, content);
    }

    private static List<string> Text(PdfPage page) => [.. Lines(page).Select(l => l.Text)];

    [Fact]
    public void Paragraphs_are_blocks_inside_the_page_and_body_margins()
    {
        var (pages, _, _) = Render("<p>First paragraph.</p><p>Second paragraph.</p>");

        PdfPage page = Assert.Single(pages);
        Assert.Equal(595.28, page.Width, 2);
        Assert.Equal(841.89, page.Height, 2);
        var lines = Lines(page);
        Assert.Equal(["First paragraph.", "Second paragraph."], lines.Select(l => l.Text));
        Assert.Equal(Margin, lines[0].Left, 2);

        // 1em margins between paragraphs (collapsed to one); a line-height: normal line is the font's ascent and descent,
        // Times-Roman's 0.683 and 0.217 of the em: 10.8 points at 12.
        Assert.Equal(10.8 + 12, lines[0].Baseline - lines[1].Baseline, 2);
    }

    [Fact]
    public void White_space_collapses_across_inline_elements_and_goes_at_line_ends()
    {
        var (pages, _, _) = Render("<p>\n   one   <b> two </b>\t three\n</p><pre>a  b\n  c</pre>");

        Assert.Equal(["one two three", "a  b", "  c"], Text(pages[0]));
    }

    [Fact]
    public void Headings_are_bold_and_larger_and_br_breaks_a_line()
    {
        var (pages, _, _) = Render("<h1>Title</h1><p>one<br>two</p>");

        var letters = pages[0].GetLetters();
        var t = letters.First(l => l.Text == "T");
        Assert.Equal(24, t.FontSize, 2);
        Assert.Contains("Bold", t.FontName, StringComparison.Ordinal);
        Assert.Equal(["Title", "one", "two"], Text(pages[0]));
    }

    [Fact]
    public void List_items_get_markers_from_their_counter_and_list_style()
    {
        var (pages, _, _) = Render("""
            <ul><li>apple</li><li>pear</li></ul>
            <ol start="3"><li>three</li><li>four</li><li value="10">ten</li></ol>
            <ol reversed><li>c</li><li>b</li></ol>
            <ol style="list-style-type: lower-roman"><li>i</li><li>ii</li></ol>
            <ul style="list-style-type: '- '"><li>dash</li></ul>
            """);

        Assert.Equal(["• apple", "• pear", "3. three", "4. four", "10. ten", "2. c", "1. b", "i. i", "ii. ii", "- dash"], Text(pages[0]));
        var lines = Lines(pages[0]);
        var letters = pages[0].GetLetters();

        // The marker hangs before the item's content, which starts 40px (30pt) in.
        Assert.Equal(Margin + 30, letters.First(l => l.Text == "a").X, 2);
        Assert.True(lines[0].Left < Margin + 30);
    }

    // An outside marker keeps the space it ends with ("1. ", "• ") between it and the content, as WeasyPrint lays it
    // out: in Noto Sans, the "1" starts that string's width before the content.
    [Theory]
    [InlineData("<ol><li>One</li></ol>", "1.")]
    [InlineData("<ul><li>One</li></ul>", "•")]
    public void An_outside_marker_ends_a_space_before_the_content(string list, string marker)
    {
        string file = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf");
        var noto = new PdfOmnibus.Fonts.FontRegistry().AddFile("T", PdfOmnibus.Fonts.FontStyle.Regular, file);
        var (pages, _, _, _) = RenderWithContent($"<style>body {{ font: 10pt T }}</style>{list}", noto);

        PdfOmnibus.Fonts.PdfFont font = new PdfDocument().EmbedFont(File.ReadAllBytes(file));
        var letters = pages[0].GetLetters();
        double content = letters.First(l => l.Text == "O").X;
        Assert.Equal(Margin + 30, content, 2);
        Assert.Equal(content - font.MeasureText(marker + " ", 10, kerning: true), letters.First(l => l.Text == marker[..1]).X, 2);
    }

    // A right-aligned line ending in spaces: white-space: pre and pre-wrap keep them, so the text ends that far before the
    // edge, as WeasyPrint aligns it; normal white space collapses them away.
    [Fact]
    public void Preserved_spaces_at_a_lines_end_keep_it_off_the_edge()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf");
        var noto = new PdfOmnibus.Fonts.FontRegistry().AddFile("T", PdfOmnibus.Fonts.FontStyle.Regular, file);
        var (pages, _, _, _) = RenderWithContent("""
            <style>body { font: 12pt T } p { margin: 0; text-align: right }</style>
            <p>Bb  </p><p style="white-space: pre">Bb  </p><p style="white-space: pre-wrap">Bb </p>
            """, noto);

        double space = new PdfDocument().EmbedFont(File.ReadAllBytes(file)).GetWidth(' ') * 12 / 1000;
        double[] starts = [.. pages[0].GetLetters().Where(l => l.Text == "B").OrderByDescending(l => l.Y).Select(l => l.X)];
        Assert.Equal([starts[0], starts[0] - (2 * space), starts[0] - space], starts, (a, b) => Math.Abs(a - b) < 0.01);
    }

    [Fact]
    public void Counters_and_generated_content_number_sections()
    {
        var (pages, _, _) = Render("""
            <style>
              body { counter-reset: chapter }
              h2 { counter-increment: chapter; counter-reset: section }
              h2::before { content: counter(chapter) ". " }
              h3 { counter-increment: section }
              h3::before { content: counter(chapter) "." counter(section, upper-alpha) " " }
              q::before { content: open-quote } q::after { content: close-quote }
              a[href]::after { content: " (" attr(href) ")" }
            </style>
            <h2>Intro</h2><h3>Why</h3><h3>How</h3><h2>End</h2><h3>Last</h3>
            <p><q>said <q>so</q></q> <a href="https://example.org/">here</a></p>
            """);

        Assert.Equal(["1. Intro", "1.A Why", "1.B How", "2. End", "2.A Last", "“said ‘so’” here (https://example.org/)"], Text(pages[0]));
    }

    [Fact]
    public void Tables_put_cells_side_by_side_with_their_borders()
    {
        var (pages, _, fo) = Render("""
            <style>table { border-collapse: collapse } td, th { border: 1px solid black; padding: 2px }</style>
            <table>
              <thead><tr><th>Name</th><th>Qty</th></tr></thead>
              <tr><td>apple</td><td>3</td></tr>
              <tr><td colspan="2">total</td></tr>
            </table>
            """);

        Assert.Equal(["NameQty", "apple3", "total"], Text(pages[0]));
        FoElement table = Descendants(fo.Root).First(e => e.Name == "table");
        Assert.Equal(["table-header", "table-body"], table.Elements.Select(e => e.Name));
        Assert.Equal("collapse", table.Get("border-collapse"));
        FoElement spanning = Descendants(table).Last(e => e.Name == "table-cell");
        Assert.Equal("2", spanning.Get("number-columns-spanned"));
    }

    // Kerning (CSS Fonts 4, 6.4 and 7.2): on by default, off with font-kerning: none, and font-feature-settings' "kern"
    // deciding over font-kerning; an invalid feature tag drops the declaration. Noto Sans kerns A·V and V·A through GPOS.
    [Fact]
    public void Font_kerning_and_the_kern_feature_turn_kerning_on_and_off()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf");
        var noto = new PdfOmnibus.Fonts.FontRegistry().AddFile("T", PdfOmnibus.Fonts.FontStyle.Regular, file);
        var (pages, _, fo, _) = RenderWithContent("""
            <style>@page { size: 400pt 400pt; margin: 0 } body { margin: 0; font: 12pt T } p { margin: 0 }</style>
            <p>AVAVAV</p>
            <p style="font-kerning: none">AVAVAV</p>
            <p style="font-feature-settings: 'kern' off">AVAVAV</p>
            <p style="font-kerning: none; font-feature-settings: 'liga', 'kern'">AVAVAV</p>
            <div style="font-kerning: none"><p style="font-kerning: normal">AVAVAV</p></div>
            <p style="font-feature-settings: 'kerning' 0">AVAVAV</p>
            """, noto);

        PdfOmnibus.Fonts.PdfFont font = new PdfDocument().EmbedFont(File.ReadAllBytes(file));
        double kerning = ((3 * font.GetKerning('A', 'V')) + (2 * font.GetKerning('V', 'A'))) * 12 / 1000;
        double[] ends = [.. pages[0].GetLetters().GroupBy(l => Math.Round(l.Y, 1)).OrderByDescending(g => g.Key).Select(g => g.Max(l => l.X))];
        double unkerned = ends[1];

        Assert.True(kerning < 0);
        Assert.Equal([unkerned + kerning, unkerned, unkerned, unkerned + kerning, unkerned + kerning, unkerned + kerning], ends, (a, b) => Math.Abs(a - b) < 0.001);
        Assert.Contains("font-feature-settings: \"kerning\" 0", Assert.Single(fo.Warnings), StringComparison.Ordinal); // the invalid tag
    }

    // Where WeasyPrint 70.0 puts the same table's text, in Noto Sans: separate borders, each cell inside its border,
    // padding and the separation, the table's own border and padding around them; the columns from their content.
    [Fact]
    public void A_table_with_separate_borders_spaces_its_cells_and_sizes_its_columns_from_their_content()
    {
        var noto = new PdfOmnibus.Fonts.FontRegistry().AddFile("T", PdfOmnibus.Fonts.FontStyle.Regular, Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf"));
        var (pages, _, _, content) = RenderWithContent("""
            <style>@page { size: 400pt 400pt; margin: 0 } body { margin: 0; font: 12pt T }
            table { border: 2pt solid; border-spacing: 4pt 6pt; padding: 3pt; width: 200pt } td { border: 1pt solid; padding: 2pt }</style>
            <table><tr><td>a</td><td>b</td></tr><tr><td>c</td><td>d</td></tr></table><p>after</p>
            """, noto);

        var letters = pages[0].GetLetters();
        PdfOmnibus.Reading.Letter Letter(string text) => letters.First(l => l.Text == text);
        Assert.Equal(12, Letter("a").X, 2);
        Assert.Equal(400 - 26.828, Letter("a").Y, 2);
        Assert.Equal(107.667, Letter("b").X, 1); // the first column 91.667 points wide, as its content shares the width
        Assert.Equal(12, Letter("c").X, 2);
        Assert.Equal(400 - 55.172, Letter("c").Y, 2);
        Assert.Equal(400 - 72.688 - 12 - 12.828, Letter("f").Y, 2); // the table 72.688 high, then the paragraph's 1em margin
        Assert.Equal(5, BorderBoxes(content[0]));
    }

    // Where WeasyPrint 70.0 puts these tables' text, in Noto Sans, borders collapsed: columns between their content's
    // narrowest and widest when the table is narrower than they want, a percentage of the table's width, a cell spanning
    // columns sharing its width between them; half the outer borders inside the table.
    [Fact]
    public void Collapsed_tables_size_their_columns_from_content_percentages_and_spans()
    {
        var noto = new PdfOmnibus.Fonts.FontRegistry().AddFile("T", PdfOmnibus.Fonts.FontStyle.Regular, Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf"));
        var (pages, _, _, _) = RenderWithContent("""
            <style>@page { size: 400pt 400pt; margin: 0 } body { margin: 0; font: 12pt T }
            table { border-collapse: collapse; width: 200pt } td { border: 1pt solid; padding: 2pt }</style>
            <table><tr><td>short</td><td>a much longer cell with many words in it that must wrap</td></tr></table>
            <table><tr><td style="width: 30%">x</td><td>y</td><td>z</td></tr></table>
            <table style="width: auto"><tr><td colspan="2">wide spanning header</td></tr><tr><td>a</td><td>b</td></tr></table>
            """, noto);

        var letters = pages[0].GetLetters();
        double First(double baseline, double from = 0) => letters.Where(l => Math.Abs(l.Y - (400 - baseline)) < 0.01 && l.X >= from).Min(l => l.X);

        Assert.Equal(3, First(32.172), 2); // "short", centered in its row, as td's vertical-align is middle
        Assert.Equal(37.712, First(15.828), 0); // the long cell's first line; the column from the content, within kerning
        Assert.Equal(37.712, First(48.516), 0); // its third
        Assert.Equal(3, First(70.860), 2);
        Assert.Equal(63, First(70.860, 10), 2); // 30% of 200
        Assert.Equal(134.546, First(70.860, 70), 0);
        Assert.Equal(3, First(93.204), 2); // the spanning cell
        Assert.Equal(66.505, First(114.548, 10), 0); // "b": its column as the span shares it
    }

    // Rectangles stroked as four sides: the table's and each cell's borders.
    private static int BorderBoxes(string content) => System.Text.RegularExpressions.Regex.Matches(content, @" l\s+S").Count / 4;

    // SVG files as images, sized as CSS 2.1 does (10.3.2, 10.6.2) and WeasyPrint with it: their own size in pixels; from
    // a viewBox alone the width there is, and its shape; without either 300 by 150 pixels, as browsers have it.
    [Theory]
    [InlineData("width='80' height='40'", "", 60, 30)]
    [InlineData("width='80' height='40' viewBox='0 0 100 50'", "width: 40px", 30, 15)]
    [InlineData("viewBox='0 0 100 50'", "", 150, 75)]
    [InlineData("width='100%' height='100%' viewBox='0 0 100 50'", "", 150, 75)]
    [InlineData("viewBox='0 0 100 50'", "width: 40px", 30, 15)]
    [InlineData("height='40' viewBox='0 0 100 50'", "", 60, 30)]
    public void Svg_files_are_images_of_their_own_size_or_the_one_css_gives_them(string size, string style, double width, double height)
    {
        string svg = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"<svg xmlns='http://www.w3.org/2000/svg' {size}><rect width='100%' height='100%' fill='red'/></svg>"));
        var (pages, _, _, _) = RenderWithContent($"""<div style="width: 200px"><img src="data:image/svg+xml;base64,{svg}" style="{style}"></div>""");

        var recorder = new PathRecorder();
        pages[0].ReadContent(recorder);
        List<(double X, double Y)> red = [.. Assert.Single(recorder.Paths, p => p.Fill).Segments.SelectMany(s => s.Points)];
        Assert.Equal(width, red.Max(p => p.X) - red.Min(p => p.X), 0.02);
        Assert.Equal(height, red.Max(p => p.Y) - red.Min(p => p.Y), 0.02);
        Assert.Equal(778.44, red.Max(p => p.Y), 0.02); // the top of the first line, where any image is
    }

    private sealed class PathRecorder : PdfOmnibus.Reading.IContentListener
    {
        public List<PdfOmnibus.Reading.PathEvent> Paths { get; } = [];

        public void PaintPath(PdfOmnibus.Reading.PathEvent path) => Paths.Add(path);
    }

    [Fact]
    public void Images_from_data_urls_and_inline_svg_are_graphics_in_the_line()
    {
        const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==";
        var (pages, _, fo, content) = RenderWithContent($"""
            <p>a <img src="data:image/png;base64,{Png}" style="width: 20px; height: 10px"> b
            <svg width="10" height="10"><rect width="10" height="10" fill="red"/></svg></p>
            <div><img src="data:image/png;base64,{Png}" style="width: 40px"></div>
            """);

        Assert.Equal("a  b", Text(pages[0]).Single().TrimEnd()); // a space either side of the image
        List<FoElement> images = [.. Descendants(fo.Root).Where(e => e.Name == "external-graphic")];
        Assert.Equal(["15pt", "30pt"], images.Select(i => i.Get("content-width")));
        Assert.Contains("30 0 0 30 ", content[0], StringComparison.Ordinal); // the image alone in its block, drawn 30pt square
        Assert.Contains("15 0 0 7.5 ", content[0], StringComparison.Ordinal); // the one in the line, 20 by 10 pixels
        Assert.Contains("1 0 0 rg", content[0], StringComparison.Ordinal); // the SVG's red square
        Assert.Single(Descendants(fo.Root), e => e.Name == "instream-foreign-object");
        Assert.Contains(pages[0].GetLetters(), l => l.Text == "b");
    }

    [Fact]
    public void Text_in_inline_svg_goes_on_in_the_font_around_it()
    {
        var (pages, _, _) = Render("""
            <div style="font: bold 20px Helvetica"><svg width="100" height="50"><text y="30">a<tspan font-weight="normal" font-size="50%">b</tspan></text></svg>
            <svg width="100" height="50" font-size="8"><text y="30" style="font-style: italic">c</text></svg></div>
            """);

        var letters = pages[0].GetLetters().Where(l => l.Text != " ");
        Assert.Equal([("a", "Helvetica-Bold", 15.0), ("b", "Helvetica", 7.5), ("c", "Helvetica-BoldOblique", 6.0)], letters.Select(l => (l.Text, l.FontName!, Math.Round(l.FontSize, 3))));
    }

    [Theory]
    [InlineData("text { font-size: 20px }", "<text y='30' font-size='8'>a</text>", "Helvetica", 15)] // a rule wins over the attribute
    [InlineData("text { font-size: 20px }", "<text y='30' style='font-size: 8px'>a</text>", "Helvetica", 6)] // and the style attribute over the rule
    [InlineData("text { font-size: 20px !important }", "<text y='30' style='font-size: 8px'>a</text>", "Helvetica", 15)]
    [InlineData("svg { font-size: 20px }", "<text y='30'>a</text>", "Helvetica", 15)]
    [InlineData("text { font-size: 1.5em }", "<g font-size='10'><text y='30'>a</text></g>", "Helvetica", 11.25)] // of the size around it, an attribute's too
    [InlineData("text { font: bold 1rem Courier }", "<text y='30'>a</text>", "Courier-Bold", 12)]
    [InlineData("g { font-style: italic; font-weight: 700 }", "<g><text y='30'><tspan>a</tspan></text></g>", "Helvetica-BoldOblique", 9)]
    [InlineData("", "<g style='fill: red; font: italic 16px Courier'><text y='30'>a</text></g>", "Courier-Oblique", 12)]
    [InlineData(":root { --size: 20px }", "<text y='30' style='font-size: var(--size)'>a</text>", "Helvetica", 15)]
    public void The_pages_style_sheet_reaches_into_inline_svg(string rule, string text, string font, double size)
    {
        var (pages, _, _) = Render($"<style>body {{ font-family: Helvetica; font-size: 12px }} {rule}</style><svg width='100' height='50'>{text}</svg>");

        Assert.Equal(("a", font, size), pages[0].GetLetters().Where(l => l.Text != " ").Select(l => (l.Text, l.FontName!, Math.Round(l.FontSize, 3))).Single());
    }

    [Fact]
    public void Inline_svg_is_spaced_shown_and_colored_as_the_page_says()
    {
        var (pages, _, _) = Render("""
            <style>body { font: 20px Helvetica; color: #00ff00; letter-spacing: 2px } .no { display: none } .hidden { visibility: hidden } .blue { color: blue }</style>
            <svg width="200" height="50"><text y="30" fill="currentColor">ab<tspan class="blue">c</tspan><tspan class="hidden">d</tspan></text><text class="no">e</text></svg>
            """);

        var letters = pages[0].GetLetters().Where(l => l.Text != " ").ToList();
        Assert.Equal(["a", "b", "c"], letters.Select(l => l.Text));
        Assert.Equal((((PdfOmnibus.Fonts.Font)PdfOmnibus.Fonts.StandardFont.Helvetica).MeasureText("a", 20) + 2) * 0.75, letters[1].X - letters[0].X, 2);
        Assert.Equal([[0.0, 1, 0], [0.0, 1, 0], [0.0, 0, 1]], letters.Select(l => l.Color.Components.ToArray()));
    }

    [Theory]
    [InlineData("", "<svg width='100' height='50' visibility='hidden'>", "b")]
    [InlineData("svg { visibility: visible }", "<svg width='100' height='50' visibility='hidden'>", "ab")] // a rule wins over the attribute
    [InlineData("div { visibility: hidden }", "<svg width='100' height='50' visibility='visible'>", "ab")] // and the attribute over what is around
    [InlineData("div { visibility: hidden }", "<svg width='100' height='50'>", "b")]
    public void An_inline_svg_may_be_hidden_by_its_attribute(string rule, string svg, string shown)
    {
        var (pages, _, _) = Render($"<style>{rule}</style><div>{svg}<text y='30'>a<tspan visibility='visible'>b</tspan></text></svg></div>");

        Assert.Equal(shown, string.Concat(pages[0].GetLetters().Select(l => l.Text)).Trim());
    }

    [Theory]
    [InlineData("", "display='none'", "ab")]
    [InlineData("", "style='display: none'", "ab")]
    [InlineData(".sprites { display: none }", "class='sprites'", "ab")]
    [InlineData("svg { display: inline }", "display='none'", "ahib")] // a rule wins over the attribute
    public void An_inline_svg_that_isnt_displayed_takes_no_room(string rule, string attribute, string shown)
    {
        var (pages, _, _) = Render($"<style>{rule}</style><p>a</p><svg width='100' height='50' {attribute}><text y='30'>hi</text></svg><p>b</p>");
        var (without, _, _) = Render("<p>a</p><p>b</p>");

        var letters = pages[0].GetLetters().Where(l => l.Text != " ").ToList();
        Assert.Equal(shown, string.Concat(letters.Select(l => l.Text)));
        Assert.Equal(shown == "ab", Math.Abs(letters[^1].Y - without[0].GetLetters()[^1].Y) < 0.01);
    }

    [Fact]
    public void Sup_and_sub_shift_their_text_by_half_their_font_size()
    {
        var (pages, _, _) = Render("<p>x<sup>2</sup>y<sub>3</sub></p>");

        // smaller: the next size down from 12 points, small (8/9 of 16px, 10.667 points), shifted by half of it.
        var letters = pages[0].GetLetters();
        double baseline = letters.First(l => l.Text == "x").Y, small = 12.0 * 8 / 9;
        Assert.Equal(small, letters.First(l => l.Text == "2").FontSize, 3);
        Assert.Equal(baseline + (small / 2), letters.First(l => l.Text == "2").Y, Hundredth);
        Assert.Equal(baseline - (small / 2), letters.First(l => l.Text == "3").Y, Hundredth);
    }

    // Where WeasyPrint 70.0 puts the same document's text, in Noto Sans (12pt normal lines are 16.344 points): an
    // inline-block as wide as its text, padding and border, its last line's baseline on the line's; one with a width
    // wraps inside it.
    [Fact]
    public void An_inline_block_sits_in_the_line_on_its_last_lines_baseline_as_wide_as_its_content()
    {
        var noto = new PdfOmnibus.Fonts.FontRegistry().AddFile("T", PdfOmnibus.Fonts.FontStyle.Regular, Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf"));
        var (pages, _, _, _) = RenderWithContent("""
            <style>@page { size: 400pt 400pt; margin: 0 } body { margin: 0; font: 12pt T } p { margin: 0 }</style>
            <p>Label <span style="display: inline-block; padding: 2pt 4pt; border: 1pt solid; background: #eee">Box text</span> after</p>
            <p>Before <span style="display: inline-block; width: 60pt">two words wrapped inside</span> end</p>
            """, noto);

        var letters = pages[0].GetLetters();
        PdfOmnibus.Reading.Letter At(string text, double baseline) => letters.First(l => l.Text == text && Math.Abs(l.Y - (400 - baseline)) < 0.01);
        // x after text within half a point: WeasyPrint kerns Noto's GPOS pairs, which PdfOmnibus's text doesn't read.
        Assert.Equal(0, At("L", 15.828).X, 2);
        Assert.InRange(At("B", 15.828).X, 38.384 - 0.5, 38.384 + 0.5);
        double box = At("t", 35.172).X; // "two", the inline-block's first line
        Assert.InRange(box, 40.561 - 0.5, 40.561 + 0.5);
        Assert.Equal(box, At("w", 51.516).X, 3);
        Assert.Equal(box, At("i", 67.860).X, 3); // its last line, on the paragraph's line
        Assert.Equal(0, At("B", 67.860).X, 2);

        // " end" right after the 60-point box: its space first.
        Assert.Equal(box + 60, letters.Where(l => Math.Abs(l.Y - (400 - 67.860)) < 0.01 && l.X > box + 50).Min(l => l.X), 2);
    }

    // Where WeasyPrint 70.0 puts a document's margin boxes, in Noto Sans: a named string in the top middle (none on the
    // first page, as :first says), the page and the pages' count at the bottom right, both centered in the margin.
    [Fact]
    public void Margin_boxes_show_named_strings_and_page_numbers_where_weasyprint_puts_them()
    {
        var noto = new PdfOmnibus.Fonts.FontRegistry().AddFile("T", PdfOmnibus.Fonts.FontStyle.Regular, Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf"));
        var (pages, _, _, _) = RenderWithContent("""
            <style>@page { size: 300pt 200pt; margin: 40pt 30pt; @top-center { content: string(chapter) } @bottom-right { content: "Page " counter(page) " of " counter(pages) } }
            @page :first { @top-center { content: none } }
            html { font: 10pt T } body { margin: 0 } h1 { string-set: chapter content(text); font-size: 12pt; font-weight: normal; margin: 0 } h1.b { break-before: page } p { margin: 0 }</style>
            <h1>One</h1><p>text</p><h1 class=b>Two</h1><p>more</p>
            """, noto);

        Assert.Equal(2, pages.Count);
        List<(string Text, double Baseline, double Left)> first = Lines(pages[0]), second = Lines(pages[1]);
        Assert.Equal(["One", "text", "Page 1 of 2"], first.Select(l => l.Text));
        Assert.Equal(["Two", "Two", "more", "Page 2 of 2"], second.Select(l => l.Text));
        Assert.Equal(200 - 52.828, first[0].Baseline, 2);
        Assert.Equal(200 - 183.880, first[2].Baseline, 2);
        Assert.InRange(first[2].Left, 217.820 - 0.5, 217.820 + 0.5); // right-aligned at the page area's edge, within kerning
        Assert.Equal(200 - 23.880, second[0].Baseline, 2); // the chapter's name, centered over the page
        Assert.InRange(second[0].Left, 140.365 - 0.5, 140.365 + 0.5);
    }

    // Where WeasyPrint 70.0 puts margin boxes sized from their content (Paged Media 3, 5.3.2), in Noto Sans: a title
    // wider than half the page on one line beside the page's number, a centred box with a background as wide as its
    // text and padding, and two boxes down the left side, each half its height.
    [Fact]
    public void Margin_boxes_are_as_wide_as_their_content_where_weasyprint_puts_them()
    {
        var noto = new PdfOmnibus.Fonts.FontRegistry().AddFile("T", PdfOmnibus.Fonts.FontStyle.Regular, Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf"));
        var (pages, _, _, content) = RenderWithContent("""
            <style>@page { size: 300pt 200pt; margin: 40pt 30pt;
              @top-left { content: "A title that is longer than half the page" } @top-right { content: counter(page) }
              @bottom-left { content: "Left" } @bottom-center { content: "Centred"; background: #ccc; padding: 0 5pt }
              @left-top { content: "L" } @left-bottom { content: "B" } }
            html { font: 10pt T } body { margin: 0 } p { margin: 0 }</style><p>text</p>
            """, noto);

        // The title on one line at the page area's left, the page's number at its right (at 264.280 and 13.190 down for
        // the text's top, its baseline 23.880 down, in WeasyPrint).
        List<(string Text, double Baseline, double Left)> lines = Lines(Assert.Single(pages));
        Assert.Equal(["A title that is longer than half the page1", "Ltext", "B", "LeftCentred"], lines.Select(l => l.Text));
        Assert.Equal(200 - 23.880, lines[0].Baseline, 2);
        Assert.Equal(30, lines[0].Left, 2);
        Assert.Contains("264.28 176.12 Td", content[0], StringComparison.Ordinal);

        // The centred box: its background from 126.265, 47.470 wide (its text 37.470 and 5pt of padding either side).
        Assert.Contains("126.27 0 47.47 40 re", content[0], StringComparison.Ordinal);
        Assert.Contains("131.27 16.12 Td", content[0], StringComparison.Ordinal);

        // Down the left side: "L" at the top of the upper half, "B" at the bottom of the lower half, centred across.
        Assert.Contains("12.38 149.31 Td", content[0], StringComparison.Ordinal);
        Assert.Contains("11.75 42.93 Td", content[0], StringComparison.Ordinal);
    }

    [Fact]
    public void A_margin_box_takes_the_width_it_is_given()
    {
        // 50pt and 2pt of padding either side at the page area's left; @top-right no wider than its text, at the right
        // (from 263.5, 6.5 wide, in WeasyPrint 70.0 with Noto Sans).
        var noto = new PdfOmnibus.Fonts.FontRegistry().AddFile("T", PdfOmnibus.Fonts.FontStyle.Regular, Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf"));
        var (_, _, _, content) = RenderWithContent("""
            <style>@page { size: 300pt 200pt; margin: 40pt 30pt;
              @top-left { content: "A"; width: 50pt; padding: 0 2pt; background: #ccc } @top-right { content: "B"; background: #eee } }
            html { font: 10pt T } body { margin: 0 }</style><p>text</p>
            """, noto);

        Assert.Contains("30 160 54 40 re", content[0], StringComparison.Ordinal);
        Assert.Contains("263.5 160 6.5 40 re", content[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Running_elements_named_pages_and_bookmarks_take_their_places()
    {
        var (pages, _, fo, _) = RenderWithContent("""
            <style>@page { size: 300pt 200pt; margin: 40pt 30pt; @top-left { content: element(header) } }
            @page wide { size: 400pt 200pt }
            header { position: running(header) } section.wide { page: wide } body { margin: 0 } h1, h2 { margin: 0 }</style>
            <header>The report</header><h1>Intro</h1><section class=wide><h2>Wide part</h2></section><h1>End</h1>
            """);

        Assert.Equal(3, pages.Count); // the named page between two of the default ones
        Assert.Equal([300, 400, 300], pages.Select(p => Math.Round(p.Width)));
        Assert.All(pages, page => Assert.Contains(Lines(page), l => l.Text == "The report")); // the running header on every page
        Assert.DoesNotContain(Lines(pages[0]).Where(l => l.Baseline < 160), l => l.Text == "The report"); // not in the flow
        FoElement tree = fo.Root.Elements.Single(e => e.Name == "bookmark-tree");
        static string Title(FoElement bookmark) => ((FoText)bookmark.ElementsNamed("bookmark-title").Single().Children.Single()).Text;
        Assert.Equal(["Intro", "End"], tree.Elements.Select(Title));
        Assert.Equal("Wide part", Title(tree.Elements.First().ElementsNamed("bookmark").Single())); // h2 under h1
    }

    [Fact]
    public void Left_and_right_pages_take_their_own_margin_boxes()
    {
        var (pages, _, _, _) = RenderWithContent("""
            <style>@page { size: 300pt 200pt; margin: 40pt 30pt }
            @page :right { @bottom-right { content: "R" counter(page) } } @page :left { @bottom-left { content: "L" counter(page) } }
            body { margin: 0 } p { break-after: page; margin: 0 }</style>
            <p>one</p><p>two</p><p>three</p>
            """);

        Assert.Equal(3, pages.Count);
        string Footer(PdfPage page) => Lines(page).Single(l => l.Baseline < 40).Text;
        Assert.Equal(["R1", "L2", "R3"], pages.Select(Footer)); // the first page is a right one
        Assert.True(Lines(pages[1]).Single(l => l.Baseline < 40).Left < 60); // the left box at the left
        Assert.True(Lines(pages[0]).Single(l => l.Baseline < 40).Left > 200);
    }

    // Where WeasyPrint 70.0 draws fixed boxes, in Noto Sans: on every page, placed against the page area, into its
    // margin with a negative offset; the flow under them as if they weren't there.
    [Fact]
    public void Fixed_boxes_are_drawn_on_every_page_where_their_offsets_put_them()
    {
        var noto = new PdfOmnibus.Fonts.FontRegistry().AddFile("T", PdfOmnibus.Fonts.FontStyle.Regular, Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf"));
        var (pages, _, _, _) = RenderWithContent("""
            <style>@page { size: 300pt 200pt; margin: 40pt 30pt }
            html { font: 10pt T } body { margin: 0 } p { margin: 0; break-after: page }
            .f { position: fixed; top: 0; left: 0 } .g { position: fixed; bottom: -30pt; right: 0; width: 100pt; text-align: right }
            .h { position: fixed; top: 10pt; left: 20%; padding: 5pt; border: 1pt solid }</style>
            <div class=f>Fixed A</div><div class=g>Fixed B</div><div class=h>Fixed C</div><p>one</p><p>two</p>
            """, noto);

        Assert.Equal(2, pages.Count);
        foreach (PdfPage page in pages)
        {
            // Each box's F, by its baseline: A's and the flow's first line share one.
            var letters = page.GetLetters();
            double F(double baseline) => letters.Single(l => l.Text == "F" && Math.Abs(200 - l.Y - baseline) < 0.01).X;
            Assert.Equal(30, F(50.69), 2);
            Assert.Equal(84, F(66.69), 2);
            Assert.InRange(F(187.07), 236.251 - 0.5, 236.251 + 0.5); // right-aligned in its 100 points, within kerning
            Assert.Equal(30, letters.First(l => l.Text is "o" or "t" && Math.Abs(200 - l.Y - 50.69) < 0.01).X, 2); // the flow at the page area's top
        }
    }

    private static readonly string NotoFolder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto");

    [Fact]
    public void Font_face_rules_give_their_fonts_from_files_and_data_urls_by_weight()
    {
        string regular = new Uri(Path.Combine(NotoFolder, "NotoSans-Regular.ttf")).AbsoluteUri, bold = new Uri(Path.Combine(NotoFolder, "NotoSans-Bold.ttf")).AbsoluteUri;
        string data = "data:font/ttf;base64," + Convert.ToBase64String(File.ReadAllBytes(Path.Combine(NotoFolder, "NotoSans-Regular.ttf")));
        var (pages, formatter, _, _) = RenderWithContent($$"""
            <style>@font-face { font-family: Body; src: url('{{regular}}') }
            @font-face { font-family: Body; font-weight: 700; src: url(missing.woff2), url('{{bold}}') format('truetype') }
            @font-face { font-family: Inline; src: url({{data}}) }
            body { font-family: Body, serif } .semi { font-weight: 600 } .light { font-weight: 300 } .inline { font-family: Inline }</style>
            <p>r<b>b</b><span class=semi>s</span><span class=light>l</span><span class=inline>i</span></p>
            """);

        var letters = pages[0].GetLetters();
        string Font(string text) => letters.First(l => l.Text == text).FontName ?? "";
        Assert.Contains("NotoSans-Regular", Font("r"), StringComparison.Ordinal);
        Assert.Contains("NotoSans-Bold", Font("b"), StringComparison.Ordinal);
        Assert.Contains("NotoSans-Bold", Font("s"), StringComparison.Ordinal); // 600: the heavier face first
        Assert.Contains("NotoSans-Regular", Font("l"), StringComparison.Ordinal); // 300: none lighter, so the nearest heavier
        Assert.Contains("NotoSans-Regular", Font("i"), StringComparison.Ordinal);
        Assert.Contains(formatter.Warnings, w => w.Contains("missing.woff2", StringComparison.Ordinal) || w.Contains("doesn't exist", StringComparison.Ordinal));
    }

    [Fact]
    public void A_woff_font_is_refused_with_a_warning_and_the_next_family_stands_in()
    {
        string woff = Path.Combine(Path.GetTempPath(), $"pdfomnibus-{Guid.NewGuid():N}.woff");
        File.WriteAllBytes(woff, [.. "wOFF"u8, 0, 1, 0, 0]);
        try
        {
            var (pages, formatter, _, _) = RenderWithContent($$"""
                <style>@font-face { font-family: Web; src: url('{{new Uri(woff).AbsoluteUri}}') } body { font-family: Web, sans-serif }</style><p>x</p>
                """);

            Assert.Equal("Helvetica", pages[0].GetLetters()[0].FontName);
            Assert.Contains(formatter.Warnings, w => w.Contains("WOFF", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(woff);
        }
    }

    [Fact]
    public void Links_are_basic_links_to_their_target()
    {
        var (_, _, fo) = Render("""<p id="top"><a href="#end">down</a> <a href="https://example.org/a">out</a></p><p id="end">end</p>""");

        List<FoElement> links = [.. Descendants(fo.Root).Where(e => e.Name == "basic-link")];
        Assert.Equal("end", links[0].Get("internal-destination"));
        Assert.Equal("url('https://example.org/a')", links[1].Get("external-destination"));
        Assert.Contains(Descendants(fo.Root), e => e.IsSpecified("id") && e.Get("id") == "end");
    }

    [Fact]
    public void Breaks_and_the_page_size_follow_the_stylesheet()
    {
        var (pages, _, _) = Render("""
            <style>@page { size: A5 landscape; margin: 1cm } h2 { break-before: page } body { margin: 0 }</style>
            <p>one</p><h2>two</h2><p>three</p>
            """);

        Assert.Equal(2, pages.Count);
        Assert.Equal(595.28, pages[0].Width, 1);
        Assert.Equal(419.53, pages[0].Height, 1);
        Assert.Equal(["one"], Text(pages[0]));
        Assert.Equal(["two", "three"], Text(pages[1]));
        Assert.Equal(28.35, Lines(pages[0])[0].Left, 2);
    }

    // Times-Roman at 10pt in 12pt lines: 9 points of ascent and descent, so the baseline is 1.5 + 6.83 below a line's top.
    private const double TimesBaseline = 1.5 + 6.83;

    [Theory]
    [InlineData("", "")]
    [InlineData("<div>", "</div>")] // nested blocks' margins at the break too
    public void Margins_are_kept_at_the_flows_start_and_after_a_forced_break_and_truncated_at_an_unforced_one(string open, string close)
    {
        string paragraphs = string.Concat(Enumerable.Range(1, 5).Select(i => $"<p>p{i}</p>"));
        var (pages, _, _) = Render($$"""
            <style>@page { size: 200pt 100pt; margin: 0 } body { margin: 0 } p, h2 { margin: 30pt 0; font: 10pt/12pt serif }
            h2 { break-before: page }</style>
            {{open}}{{paragraphs}}{{close}}<h2>forced</h2>
            """);

        Assert.Equal(3, pages.Count);
        double[] Baselines(PdfPage page) => [.. Lines(page).Select(l => Math.Round(100 - l.Baseline, 2))];

        // The flow's start keeps the first margin; the third paragraph doesn't fit, and the unforced break drops its margin.
        Assert.Equal([30 + TimesBaseline, 72 + TimesBaseline], Baselines(pages[0]));
        Assert.Equal([TimesBaseline, 42 + TimesBaseline, 84 + TimesBaseline], Baselines(pages[1]));
        Assert.Equal([30 + TimesBaseline], Baselines(pages[2])); // after the forced break, kept
    }

    [Theory]
    [InlineData("20pt", "-5pt", 15)] // the largest positive plus the most negative
    [InlineData("-5pt", "-10pt", -10)]
    [InlineData("20pt", "30pt", 30)]
    public void Adjoining_margins_collapse_as_css_collapses_them(string after, string before, double gap)
    {
        var (pages, _, _) = Render($$"""
            <style>body { margin: 0 } p { margin: 0; font: 10pt/12pt serif }</style>
            <p style="margin-bottom: {{after}}">a</p><p style="margin-top: {{before}}">b</p>
            """);

        var lines = Lines(pages[0]);
        Assert.Equal(12 + gap, lines[0].Baseline - lines[1].Baseline, 2);
    }

    [Fact]
    public void Sized_and_centered_blocks_sit_where_the_box_model_puts_them()
    {
        var (pages, _, _) = Render("""
            <style>body { margin: 0 } div { width: 200pt; margin: 0 auto; padding: 0 10pt; border-left: 5pt solid; box-sizing: border-box }</style>
            <div>centered</div>
            """);

        // A 200pt border box centered in the 482.78pt page area; its content 15pt in.
        double left = 56.25 + ((595.28 - 112.5 - 200) / 2);
        Assert.Equal(left + 15, Lines(pages[0])[0].Left, 2);
    }

    [Theory]
    [InlineData("display: flex", "display: flex")]
    [InlineData("display: grid", "display: grid")]
    [InlineData("float: left", "float: left")]
    [InlineData("position: absolute", "position: absolute")]
    public void Layout_modes_pdfomnibus_does_not_do_are_refused_by_name(string style, string named)
    {
        var e = Assert.Throws<HtmlException>(() => Render($"<div style=\"{style}\">x</div>"));

        Assert.StartsWith(named, e.Message, StringComparison.Ordinal);
        Assert.Contains("/html/body/div", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_image_on_the_web_is_refused_with_its_address()
    {
        var e = Assert.Throws<HtmlException>(() => Render("<img src=\"https://example.org/a.png\">"));

        Assert.Contains("https://example.org/a.png", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_title_and_meta_elements_are_the_document_information()
    {
        var (_, _, fo) = Render("<title>Report</title><meta name=author content=Someone><p>x</p>");

        Assert.Equal("Report", fo.DocumentInfo["title"]);
        Assert.Equal("Someone", fo.DocumentInfo["author"]);
    }

    public static TheoryData<string> TreeFiles() => HtmlParserTests.TreeFiles();

    // Every document of html5lib's tree tests, broken markup included, lays out and formats, or is refused by name.
    [Theory]
    [MemberData(nameof(TreeFiles))]
    public void Every_html5lib_document_lays_out_or_is_refused_by_name(string file)
    {
        string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "html5lib", "tree-construction", file)).Replace("\r\n", "\n", StringComparison.Ordinal);
        var failures = new List<string>();
        foreach (string block in System.Text.RegularExpressions.Regex.Split("\n" + text, @"\n(?=#data\n)").Where(b => b.StartsWith("#data\n", StringComparison.Ordinal) && !b.Contains("\n#document-fragment\n", StringComparison.Ordinal)))
        {
            string data = block[6..block.IndexOf("\n#errors\n", StringComparison.Ordinal)];
            try
            {
                Render(data);
            }
            catch (Exception e) when (e is HtmlException or FoException)
            {
                // refused by name
            }
            catch (Exception e)
            {
                failures.Add($"{data}\n  {e.GetType().Name}: {e.Message}\n  {e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}");
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(5)) + $"\n({failures.Count} failed)");
    }

    private static IEnumerable<FoElement> Descendants(FoElement element) =>
        element.Elements.SelectMany(child => (IEnumerable<FoElement>)[child, .. Descendants(child)]);
}
