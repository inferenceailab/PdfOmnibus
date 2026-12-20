using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// XSL-FO blocks and inline text: line heights, white space, alignment, no-wrap lines and clipping, spaces
/// from margins, borders, padding and backgrounds, keeps, widows and orphans, leaders as rules. Every page is 200 points
/// wide with no margins, so the body is the page; text is Helvetica 10pt, whose lines are 12 points high.
/// </summary>
public partial class FoBlockTests
{
    internal static readonly Font Helvetica = StandardFont.Helvetica;

    // The first baseline under a line top, where Antenna House puts it: a 10-point em box centered in the 12-point line,
    // and the baseline in it at the lower of the ascender and descender centered, or the descent above its bottom.
    // Helvetica: max((1 + 0.718 - 0.207) / 2, 1 - 0.207) = 0.793 of the em.
    internal static readonly double FirstBaseline = 1 + (10 * Math.Max((1 + ((Helvetica.Ascender + Helvetica.Descender) / 1000)) / 2, 1 + (Helvetica.Descender / 1000)));

    internal sealed record Formatted(List<PdfPage> Pages, List<string> Content, FoFormatter Formatter);

    internal static Formatted Format(string body, double height = 200, FoOptions? options = null)
    {
        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" font-family="Helvetica" font-size="10pt">
              <fo:layout-master-set>
                <fo:simple-page-master master-name="m" page-width="200pt" page-height="{height}pt"><fo:region-body/></fo:simple-page-master>
              </fo:layout-master-set>
              <fo:page-sequence master-reference="m"><fo:flow flow-name="xsl-region-body">{body}</fo:flow></fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument { CompressContent = false };
        var formatter = new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo)), options));
        IReadOnlyList<PdfPage> pages = formatter.Format(document);
        using var stream = new MemoryStream();
        document.Save(stream); // which writes the pages' content into their streams
        List<string> content = [.. pages.Select(page => Encoding.Latin1.GetString(((PdfStream)document.Objects.Resolve((PdfReference)page.Dictionary["Contents"]!)).Data))];
        return new Formatted([.. PdfDocument.Open(stream.ToArray()).Pages], content, formatter);
    }

    // The page's lines of text, top to bottom: each with its baseline and the left edge of its first letter.
    internal static List<(string Text, double Baseline, double Left)> Lines(PdfPage page) =>
        [.. page.GetLetters().GroupBy(letter => Math.Round(letter.Y, 3)).OrderByDescending(line => line.Key)
            .Select(line => (string.Concat(line.OrderBy(l => l.X).Select(l => l.Text)), line.Key, line.Min(l => l.X)))];

    private static List<double[]> Operands(string content, string op) =>
        [.. Regex.Matches(content, $@"((?:-?[\d.]+ )+){op}\b").Select(m => m.Groups[1].Value.Trim().Split(' ').Select(n => double.Parse(n, CultureInfo.InvariantCulture)).ToArray())];

    // Horizontal and vertical strokes as (x1, y1, x2, y2, width).
    internal static List<(double X1, double Y1, double X2, double Y2, double Width)> Strokes(string content) =>
        [.. StrokePattern().Matches(content).Select(m => (D(m, 2), D(m, 3), D(m, 4), D(m, 5), D(m, 1)))];

    // How far a coordinate may be from the exact one: the formatter writes hundredths (ContentBuilder.Compact), rounding
    // once for the place and once for the corner of the clip it is in.
    internal const double Hundredth = 0.0101;

    /// <summary>The paths painted on a page, in its own coordinates, wherever the content moved its origin to.</summary>
    private sealed class PathRecorder : IContentListener
    {
        public List<PathEvent> Paths { get; } = [];

        public void PaintPath(PathEvent path) => Paths.Add(path);

        public static List<PathEvent> Read(PdfPage page)
        {
            var recorder = new PathRecorder();
            page.ReadContent(recorder);
            return recorder.Paths;
        }
    }

    // The rectangles the page's content is clipped to: left, bottom, width, height.
    internal static List<double[]> Clips(PdfPage page) =>
        [.. PathRecorder.Read(page).Where(p => p.Clip).Select(p => p.Segments.SelectMany(s => s.Points).ToList()).Select(points => new[]
        {
            points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X) - points.Min(p => p.X), points.Max(p => p.Y) - points.Min(p => p.Y),
        })];

    // The page's strokes of one line each, as Strokes has them, in the page's coordinates.
    internal static List<(double X1, double Y1, double X2, double Y2, double Width)> Rules(PdfPage page) =>
        [.. PathRecorder.Read(page).Where(p => p.Stroke).Select(p => (Points: p.Segments.SelectMany(s => s.Points).ToList(), p.LineWidth))
            .Select(rule => (rule.Points[0].X, rule.Points[0].Y, rule.Points[1].X, rule.Points[1].Y, rule.LineWidth))];

    private static double D(Match match, int group) => double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"(-?[\d.]+) w(?:[^\n]*\n)*?(-?[\d.]+) (-?[\d.]+) m\s+(-?[\d.]+) (-?[\d.]+) l\s+S")]
    private static partial Regex StrokePattern();

    [Theory]
    [InlineData("", 12)] // normal: 1.2 times the font size, Antenna House's
    [InlineData("line-height='15pt'", 15)]
    [InlineData("line-height='2'", 20)]
    [InlineData("line-height='150%'", 15)]
    public void Lines_are_as_high_as_line_height_says(string attribute, double pitch)
    {
        PdfPage page = Format($"<fo:block linefeed-treatment='preserve' {attribute}>one\ntwo\nthree</fo:block>").Pages[0];

        List<(string Text, double Baseline, double Left)> lines = Lines(page);
        Assert.Equal(["one", "two", "three"], lines.Select(l => l.Text));
        Assert.Equal(pitch, lines[0].Baseline - lines[1].Baseline, 3);
        Assert.Equal(pitch, lines[1].Baseline - lines[2].Baseline, 3);
        Assert.Equal(200 - ((pitch - 12) / 2) - FirstBaseline, lines[0].Baseline, 3); // half the leading above the text
    }

    [Fact]
    public void White_space_collapses_and_line_feeds_are_spaces_unless_preserved()
    {
        string text = "  Hello \n   brave  <fo:inline font-style='italic'> new </fo:inline> world  ";

        Assert.Equal(["Hello brave new world"], Lines(Format($"<fo:block>{text}</fo:block>").Pages[0]).Select(l => l.Text));
        Assert.Equal(["Hello", "brave new world"], Lines(Format($"<fo:block linefeed-treatment='preserve'>{text}</fo:block>").Pages[0]).Select(l => l.Text));
    }

    [Fact]
    public void Spaces_are_kept_where_white_space_collapse_is_false_and_white_space_treatment_preserve()
    {
        const string Preserve = "linefeed-treatment='preserve' white-space-collapse='false' white-space-treatment='preserve'";

        PdfPage page = Format($"<fo:block {Preserve}>a  b \n  c</fo:block>").Pages[0];

        Assert.Equal(["a  b ", "  c"], Lines(page).Select(l => l.Text));
        double space = Helvetica.MeasureText(" ", 10);
        Assert.Equal(2 * space, page.GetLetters().First(l => l.Text == "c").X, 3);

        // Collapsing alone kept, the space before the line feed still goes.
        Assert.Equal(["a b", "c"], Lines(Format($"<fo:block linefeed-treatment='preserve'>a  b \n  c</fo:block>").Pages[0]).Select(l => l.Text));
    }

    [Fact]
    public void A_leader_with_text_after_it_fills_the_line_between_them()
    {
        Formatted formatted = Format("<fo:block>Chapter 1<fo:leader leader-pattern='dots'/>15</fo:block><fo:block>A<fo:leader leader-pattern='rule' rule-thickness='1pt'/>B</fo:block>");

        var lines = Lines(formatted.Pages[0]);
        Assert.Equal(2, lines.Count);
        var letters = formatted.Pages[0].GetLetters();
        var five = letters.First(l => l.Text == "5");
        Assert.Equal(200, five.X + five.Width, 3); // the page number at the line's end
        int dots = letters.Count(l => l.Text == ".");
        double dot = Helvetica.MeasureText(".", 10);
        double gap = 200 - Helvetica.MeasureText("Chapter 1", 10, kerning: true) - Helvetica.MeasureText("15", 10, kerning: true);
        Assert.Equal((int)Math.Floor(gap / dot), dots);

        var b = letters.First(l => l.Text == "B");
        Assert.Equal(200, b.X + b.Width, 3);
        var rule = Assert.Single(Strokes(formatted.Content[0]));
        Assert.Equal(Helvetica.MeasureText("A", 10), rule.X1, 3);
        Assert.Equal(b.X, rule.X2, 3);
    }

    [Fact]
    public void A_leader_of_a_given_length_is_that_wide()
    {
        PdfPage page = Format("<fo:block>A<fo:leader leader-length='30pt'/>B</fo:block>").Pages[0];

        Assert.Equal(Helvetica.MeasureText("A", 10) + 30, page.GetLetters().First(l => l.Text == "B").X, 3);
    }

    [Fact]
    public void An_inline_with_padding_border_and_background_takes_their_room_and_draws_them_behind_its_text()
    {
        Formatted formatted = Format("<fo:block>x <fo:inline background-color='#ffff00' padding-left='5pt' padding-right='4pt' border='1pt solid black'>hi</fo:inline> y</fo:block>");

        var letters = formatted.Pages[0].GetLetters();
        double h = Helvetica.MeasureText("x ", 10) + 1 + 5;
        Assert.Equal(h, letters.First(l => l.Text == "h").X, 3);
        Assert.Equal(h + Helvetica.MeasureText("hi", 10) + 4 + 1 + Helvetica.MeasureText(" ", 10), letters.First(l => l.Text == "y").X, 3);
        string content = formatted.Content[0];
        Assert.Contains("1 1 0 rg", content, StringComparison.Ordinal);
        Assert.True(content.IndexOf("1 1 0 rg", StringComparison.Ordinal) < content.IndexOf("(hi)", StringComparison.Ordinal)); // behind the text
        Assert.Equal(4, Strokes(content).Count); // its four borders, the line holding all of it
    }

    [Theory]
    [InlineData(false)] // a box one em high, the baseline in it where a line's is
    [InlineData(true)] // as CSS draws it: from the font's ascent to its descent
    public void An_inlines_borders_go_above_and_below_its_box(bool css)
    {
        Formatted formatted = Format($"<fo:block line-stacking-strategy='{(css ? "line-height" : "max-height")}'>x <fo:inline border-top='1pt solid black' border-bottom='1pt solid black' padding-top='2pt'>hi</fo:inline></fo:block>");

        double baseline = formatted.Pages[0].GetLetters().First(l => l.Text == "x").Y;
        double above = css ? Helvetica.Ascender / 100 : FirstBaseline - 1, below = css ? -Helvetica.Descender / 100 : 10 - above;
        var strokes = Strokes(formatted.Content[0]);
        Assert.Equal(2, strokes.Count);
        Assert.Equal(baseline + above + 2 + 0.5, strokes.Max(s => s.Y1), Hundredth);
        Assert.Equal(baseline - below - 0.5, strokes.Min(s => s.Y1), Hundredth);
    }

    [Fact]
    public void Baseline_shift_raises_and_lowers_text_and_nested_shifts_add_up()
    {
        PdfPage page = Format("<fo:block>x<fo:inline baseline-shift='4pt'>2<fo:inline baseline-shift='-1pt'>3</fo:inline></fo:inline><fo:inline font-size='6pt' baseline-shift='sub'>4</fo:inline></fo:block>").Pages[0];

        var letters = page.GetLetters();
        double baseline = letters.First(l => l.Text == "x").Y;
        Assert.Equal(baseline + 4, letters.First(l => l.Text == "2").Y, 3);
        Assert.Equal(baseline + 3, letters.First(l => l.Text == "3").Y, 3);
        Assert.Equal(baseline - 2, letters.First(l => l.Text == "4").Y, 3); // a third of its 6pt
    }

    [Theory]
    [InlineData("text-indent='10pt'", "text-indent")]
    [InlineData("text-align='justify' text-align-last='justify'", "text-align-last")]
    [InlineData("visibility='hidden'", "visibility")]
    [InlineData("hyphenate='true'", "hyphenate")]
    public void Text_properties_not_applied_yet_are_warned_about(string attributes, string property)
    {
        Formatted formatted = Format($"<fo:block {attributes}>Text</fo:block><fo:block>More</fo:block>");

        Assert.Single(formatted.Formatter.Warnings, w => w.StartsWith(property, StringComparison.Ordinal));
        Assert.DoesNotContain(Format("<fo:block text-indent='0pt'>Text</fo:block>").Formatter.Warnings, w => w.StartsWith("text-indent", StringComparison.Ordinal));
    }

    [Fact]
    public void A_character_the_font_lacks_is_a_question_mark_with_a_warning_and_a_zero_width_one_goes()
    {
        Formatted formatted = Format("<fo:block>a∉b​c</fo:block>");

        Assert.Equal(["a?bc"], Lines(formatted.Pages[0]).Select(l => l.Text));
        Assert.Contains(formatted.Formatter.Warnings, w => w.Contains("U+2209", StringComparison.Ordinal));
        Assert.DoesNotContain(formatted.Formatter.Warnings, w => w.Contains("U+200B", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("start", 0)]
    [InlineData("center", 0.5)]
    [InlineData("end", 1)]
    [InlineData("right", 1)]
    public void Text_align_places_a_line_in_the_block(string align, double share)
    {
        PdfPage page = Format($"<fo:block text-align='{align}'>Word</fo:block>").Pages[0];

        double width = Helvetica.MeasureText("Word", 10, kerning: true); // kerned, as Antenna House kerns
        Assert.Equal((200 - width) * share, Lines(page)[0].Left, Hundredth);
    }

    [Fact]
    public void No_wrap_keeps_a_line_whole_and_overflow_hidden_clips_it_to_the_padding_box()
    {
        string words = string.Join(' ', Enumerable.Repeat("overflowing", 8));

        Formatted wrapped = Format($"<fo:block>{words}</fo:block>");
        Formatted whole = Format($"<fo:block wrap-option='no-wrap' padding='3pt' overflow='hidden'>{words}</fo:block>");

        Assert.True(Lines(wrapped.Pages[0]).Count > 1);
        Assert.Equal([words.Replace(" ", "", StringComparison.Ordinal)], Lines(whole.Pages[0]).Select(l => l.Text.Replace(" ", "", StringComparison.Ordinal)));
        Assert.True(whole.Pages[0].GetLetters().Max(letter => letter.X) > 200); // past the block's edge
        // 3 + 12 + 3 high; with no margin given, the padding goes outside the content, which stays at the page's edge,
        // as Antenna House places it (XSL 1.1, 5.3.2).
        Assert.Equal([-3, 200 - 18, 206, 18], Assert.Single(Clips(whole.Pages[0])), new ToleranceComparer(0.001));
    }

    [Fact]
    public void Borders_padding_and_background_surround_the_text()
    {
        Formatted formatted = Format("<fo:block border='1pt solid #ff0000' padding='2pt 4pt' background-color='#00ff00'>Boxed</fo:block>");

        // The box: 1 + 2 + 12 + 2 + 1 high, under the top border and padding. With no margins given, the text stays at
        // the page's edge and the left and right padding and borders go outside it, as Antenna House places them.
        (string _, double baseline, double left) = Lines(formatted.Pages[0])[0];
        Assert.Equal(0, left, 2);
        Assert.Equal(200 - 3 - FirstBaseline, baseline, 3);
        double[] background = Operands(formatted.Content[0], "re")[0];
        Assert.Equal([-4, 200 - 17, 208, 16], background, new ToleranceComparer(0.001)); // the padding box
        var strokes = Strokes(formatted.Content[0]);
        Assert.Equal(4, strokes.Count);
        Assert.Contains((-5, 199.5, 205, 199.5, 1), strokes); // top, on the border's center line
        Assert.Contains((-5, 182.5, 205, 182.5, 1), strokes); // bottom
        Assert.Contains((-4.5, 200, -4.5, 182, 1), strokes); // left
    }

    [Fact]
    public void At_a_page_break_the_border_on_the_breaks_side_is_left_out()
    {
        string lines = string.Join('\n', Enumerable.Range(1, 6).Select(i => $"line {i}"));

        Formatted formatted = Format($"<fo:block border='1pt solid black' linefeed-treatment='preserve'>{lines}</fo:block>", height: 50);

        // 49 points for lines under the top border: 4; the last two lines on the next page, over the bottom border.
        Assert.Equal(2, formatted.Pages.Count);
        Assert.Equal(["line 1", "line 2", "line 3", "line 4"], Lines(formatted.Pages[0]).Select(l => l.Text));
        Assert.Equal(["line 5", "line 6"], Lines(formatted.Pages[1]).Select(l => l.Text));
        var first = Strokes(formatted.Content[0]);
        var second = Strokes(formatted.Content[1]);
        Assert.Single(first, s => s.Y1 == s.Y2); // the top border only
        Assert.Equal(49.5, first.Single(s => s.Y1 == s.Y2).Y1, 3);
        Assert.Single(second, s => s.Y1 == s.Y2); // the bottom border only
        Assert.Equal(50 - 24 - 0.5, second.Single(s => s.Y1 == s.Y2).Y1, 3);
    }

    [Fact]
    public void Margins_between_blocks_resolve_to_the_larger_and_join_a_parents_without_a_border_or_padding()
    {
        PdfPage page = Format(
            """
            <fo:block margin-bottom="10pt">A</fo:block>
            <fo:block margin-top="4pt">B</fo:block>
            <fo:block margin-top="5pt"><fo:block margin-top="8pt">C</fo:block></fo:block>
            <fo:block margin-top="5pt" padding-top="1pt"><fo:block margin-top="8pt">D</fo:block></fo:block>
            """).Pages[0];

        double[] baselines = [.. Lines(page).Select(l => l.Baseline)];
        Assert.Equal(200 - FirstBaseline, baselines[0], 3); // no margin above A
        Assert.Equal(12 + 10, baselines[0] - baselines[1], 3); // max(10, 4)
        Assert.Equal(12 + 8, baselines[1] - baselines[2], 3); // max(5, 8): the child's margin joins its parent's
        Assert.Equal(12 + 5 + 1 + 8, baselines[2] - baselines[3], 3); // padding keeps them apart
    }

    [Fact]
    public void A_paragraph_leaves_at_least_two_lines_on_each_side_of_a_page_break()
    {
        string Paragraph(string name, int count) =>
            $"<fo:block linefeed-treatment='preserve'>{string.Join('\n', Enumerable.Range(1, count).Select(i => $"{name}{i}"))}</fo:block>";

        // Four lines fit a page. B's first page has room for one line: too few, so B starts on the next page; there
        // four of its five fit, but that would leave one: three go, and two follow.
        Formatted formatted = Format(Paragraph("a", 3) + Paragraph("b", 5), height: 50);

        Assert.Equal([["a1", "a2", "a3"], ["b1", "b2", "b3"], ["b4", "b5"]], formatted.Pages.Select(p => Lines(p).Select(l => l.Text).ToArray()));
    }

    [Fact]
    public void Keeps_move_blocks_to_the_next_page_together()
    {
        // Two lines of filler leave room for two lines: not for the heading and two lines of what it is kept with,
        // nor for a three-line block kept together.
        Formatted withNext = Format(
            """
            <fo:block linefeed-treatment="preserve">f1
            f2</fo:block>
            <fo:block keep-with-next="always">Heading</fo:block>
            <fo:block linefeed-treatment="preserve">t1
            t2</fo:block>
            """, height: 50);
        Formatted together = Format(
            """
            <fo:block linefeed-treatment="preserve">f1
            f2</fo:block>
            <fo:block keep-together.within-page="always" linefeed-treatment="preserve">k1
            k2
            k3</fo:block>
            """, height: 50);

        Assert.Equal([["f1", "f2"], ["Heading", "t1", "t2"]], withNext.Pages.Select(p => Lines(p).Select(l => l.Text).ToArray()));
        Assert.Equal([["f1", "f2"], ["k1", "k2", "k3"]], together.Pages.Select(p => Lines(p).Select(l => l.Text).ToArray()));
    }

    [Fact]
    public void A_block_kept_together_that_no_page_holds_breaks_anyway()
    {
        string lines = string.Join('\n', Enumerable.Range(1, 6).Select(i => $"k{i}"));

        Formatted formatted = Format($"<fo:block keep-together='always' linefeed-treatment='preserve'>{lines}</fo:block>", height: 50);

        Assert.Equal([["k1", "k2", "k3", "k4"], ["k5", "k6"]], formatted.Pages.Select(p => Lines(p).Select(l => l.Text).ToArray()));
    }

    [Fact]
    public void A_leader_alone_in_a_block_is_a_rule_on_the_baseline()
    {
        Formatted formatted = Format("<fo:block text-align='center'><fo:leader leader-pattern='rule' leader-length='50pt' rule-thickness='2pt'/></fo:block><fo:block>After</fo:block>");

        var rule = Assert.Single(Rules(formatted.Pages[0]));
        double baseline = 200 - FirstBaseline;
        Assert.Equal([75, baseline, 125, baseline, 2], [rule.X1, rule.Y1, rule.X2, rule.Y2, rule.Width], new ToleranceComparer(Hundredth)); // centered on the baseline
        Assert.Equal(200 - 12 - FirstBaseline, Lines(formatted.Pages[0])[0].Baseline, 3); // the rule's line is a line high
    }

    [Fact]
    public void Page_numbers_in_the_flow_show_the_page_they_are_on()
    {
        string blocks = string.Concat(Enumerable.Range(1, 6).Select(_ => "<fo:block>Page <fo:page-number/></fo:block>"));

        Formatted formatted = Format(blocks, height: 50);

        Assert.Equal([["Page1", "Page1", "Page1", "Page1"], ["Page2", "Page2"]], formatted.Pages.Select(p => Lines(p).Select(l => l.Text.Replace(" ", "", StringComparison.Ordinal)).ToArray()));
    }

    private sealed class ToleranceComparer(double tolerance) : IEqualityComparer<double>
    {
        public bool Equals(double x, double y) => Math.Abs(x - y) <= tolerance;

        public int GetHashCode(double obj) => 0;
    }
}
