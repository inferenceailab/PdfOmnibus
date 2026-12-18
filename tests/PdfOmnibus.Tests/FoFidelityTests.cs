using System.Text;
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;
using PdfOmnibus.Fonts.TrueType;
using static PdfOmnibus.Tests.FoBlockTests;

namespace PdfOmnibus.Tests;

/// <summary>
/// Where XSL-FO leaves the formatter a choice, PdfOmnibus does what Antenna House does, as tools/fo-compare measured it:
/// baselines by the font's OS/2 metrics, kerning, leaders after text, borders at a table's break, rows
/// that move whole, a table's header with no body. Pages are 200 points wide; text is Helvetica 10pt unless said.
/// </summary>
public class FoFidelityTests
{
    private static readonly string Noto = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf");

    [Fact]
    public void A_fonts_os2_metrics_are_read_with_its_other_metrics()
    {
        TrueTypeFont font = TrueTypeFont.Parse(File.ReadAllBytes(Noto));

        Assert.True(font.HasOs2Metrics);
        Assert.Equal((1069, -293, 395), (font.TypoAscender, font.TypoDescender, font.WinDescent));
        Font standard = StandardFont.Helvetica;
        Assert.Equal((standard.Ascender, standard.Descender, -standard.Descender), (standard.TypoAscender, standard.TypoDescender, standard.WinDescent));
    }

    [Fact]
    public void The_baseline_is_where_the_typographic_metrics_centered_in_an_em_put_it_when_that_is_lower()
    {
        // Noto Sans: (1 + 1.069 - 0.293) / 2 = 0.888 of the em, below 1 - 0.395: in a 30-point line of 20-point text,
        // 5 points of the leading above the em, then 17.76.
        string fo = """
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <fo:layout-master-set><fo:simple-page-master master-name="m" page-width="200pt" page-height="100pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="m"><fo:flow flow-name="xsl-region-body">
                <fo:block font-family="Noto Sans" font-size="20pt" line-height="30pt">Hx</fo:block>
              </fo:flow></fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument();
        new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo))), new FontRegistry().AddFile("Noto Sans", FontStyle.Regular, Noto)).Format(document);
        using var stream = new MemoryStream();
        document.Save(stream);

        Assert.Equal(100 - 5 - 17.76, PdfDocument.Open(stream.ToArray()).Pages[0].GetLetters()[0].Y, 3);
    }

    // Baselines below the page's top, as WeasyPrint 70.0 lays the same text out in the same font: with
    // line-stacking-strategy="line-height", each inline box takes its own line-height, half the leading above and below
    // the font's ascent and descent, and the line box reaches from the highest of them to the lowest. Noto Sans: ascent
    // 1.069 and descent 0.293 of the em, so normal is 16.344 points at 12.
    [Theory]
    [InlineData("", "", new[] { 12.828, 29.172 })] // normal: the ascent and descent, no leading
    [InlineData("line-height='20pt'", "", new[] { 14.656, 34.656 })] // half of 3.656 points above
    [InlineData("line-height='14pt'", "", new[] { 16.312 })] // the 24-point span reaches above the strut
    [InlineData("line-height='1.5'", "", new[] { 27.312 })] // its own 36-point line height
    [InlineData("line-height='14pt'", "line-height='1'", new[] { 21.312 })]
    public void Lines_stack_as_css_stacks_them_with_the_line_height_strategy(string block, string span, double[] baselines)
    {
        string text = baselines.Length == 2 ? "Normal<fo:block/>two" : $"Small <fo:inline font-size='24pt' {span}>Big</fo:inline> end";
        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <fo:layout-master-set><fo:simple-page-master master-name="m" page-width="400pt" page-height="400pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="m"><fo:flow flow-name="xsl-region-body">
                <fo:block font-family="Noto Sans" font-size="12pt" line-stacking-strategy="line-height" {block}>{text}</fo:block>
              </fo:flow></fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument();
        new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo))), new FontRegistry().AddFile("Noto Sans", FontStyle.Regular, Noto)).Format(document);
        using var stream = new MemoryStream();
        document.Save(stream);

        List<double> drawn = [.. Lines(PdfDocument.Open(stream.ToArray()).Pages[0]).Select(l => l.Baseline)];
        Assert.Equal(baselines.Length, drawn.Count);
        for (int i = 0; i < drawn.Count; i++)
        {
            Assert.Equal(400 - baselines[i], drawn[i], Hundredth);
        }
    }

    [Fact]
    public void A_leader_after_text_shares_its_line_when_it_fits_after_the_space()
    {
        Formatted formatted = Format("<fo:block>Text <fo:leader leader-pattern='rule' leader-length='50pt'/></fo:block><fo:block>After</fo:block>");

        var rule = Assert.Single(Rules(formatted.Pages[0]));
        double baseline = 200 - FirstBaseline;
        double start = StandardFontMetricsWidth("Text ");
        Assert.Equal((start, baseline, start + 50, baseline, 1), rule, new RuleComparer());
        Assert.Equal(baseline - 12, Lines(formatted.Pages[0]).Single(l => l.Text == "After").Baseline, 3); // one line for both
    }

    [Fact]
    public void A_leader_that_doesnt_fit_after_text_takes_a_line_of_its_own_and_the_text_keeps_with_it()
    {
        // Three lines of filler leave 14 points: room for the text's line, not the rule's after it.
        Formatted formatted = Format(
            "<fo:block linefeed-treatment='preserve'>f1\nf2\nf3</fo:block><fo:block>Text <fo:leader leader-pattern='rule' leader-length='190pt'/></fo:block>",
            height: 50);

        Assert.Equal([["f1", "f2", "f3"], ["Text"]], formatted.Pages.Select(p => Lines(p).Select(l => l.Text).ToArray()));
        var rule = Assert.Single(Rules(formatted.Pages[1]));
        Assert.Equal(50 - 12 - FirstBaseline, rule.Y1, Hundredth); // on the line under the text
    }

    [Theory]
    [InlineData("border-bottom='2pt solid black'", 0)] // the border above came from the row on the page before
    [InlineData("border='2pt solid black'", 2)] // the row's own top border stays
    public void A_table_continued_after_a_break_starts_with_its_first_rows_own_top_border(string border, double top)
    {
        string rows = string.Concat(Enumerable.Range(1, 5).Select(i => $"<fo:table-row><fo:table-cell {border}><fo:block>r{i}</fo:block></fo:table-cell></fo:table-row>"));

        Formatted formatted = Format($"<fo:table table-layout='fixed'><fo:table-column column-width='100pt'/><fo:table-body>{rows}</fo:table-body></fo:table>", height: 50);

        Assert.True(formatted.Pages.Count > 1);
        Assert.Equal(50 - (top / 2) - FirstBaseline, Lines(formatted.Pages[1])[0].Baseline, 3); // under half of it
        Assert.Equal(top > 0, Strokes(formatted.Content[1]).Any(s => s.Y1 == s.Y2 && Math.Abs(s.Y1 - 50) < 0.01));
    }

    [Fact]
    public void A_row_moves_whole_when_one_of_its_cells_cant_start_on_the_page()
    {
        // 14 points left: the first cell's line fits, the second's needs 12 more for its padding.
        Formatted formatted = Format(
            """
            <fo:block linefeed-treatment="preserve">f1
            f2
            f3</fo:block>
            <fo:table table-layout="fixed"><fo:table-column column-width="100pt"/><fo:table-column column-width="100pt"/>
              <fo:table-body><fo:table-row>
                <fo:table-cell><fo:block>a</fo:block></fo:table-cell>
                <fo:table-cell padding-bottom="12pt"><fo:block>b</fo:block></fo:table-cell>
              </fo:table-row></fo:table-body>
            </fo:table>
            """, height: 50);

        Assert.Equal([["f1", "f2", "f3"], ["ab"]], formatted.Pages.Select(p => Lines(p).Select(l => l.Text).ToArray()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Elements_kept_each_with_the_next_move_together_as_a_chain(bool table)
    {
        // Two lines of filler leave room for two lines: r1 and r2 fit, but r2 is kept with r3, which doesn't. The
        // chain r1, r2, r3 moves whole, as Antenna House moves it.
        string Item(string name, bool kept) => table
            ? $"<fo:table-row{(kept ? " keep-with-next='always'" : "")}><fo:table-cell><fo:block>{name}</fo:block></fo:table-cell></fo:table-row>"
            : $"<fo:block{(kept ? " keep-with-next='always'" : "")}>{name}</fo:block>";
        string items = Item("r1", true) + Item("r2", true) + Item("r3", false);
        string content = table
            ? $"<fo:table table-layout='fixed'><fo:table-column column-width='100pt'/><fo:table-body>{items}</fo:table-body></fo:table>"
            : items;

        Formatted formatted = Format("<fo:block linefeed-treatment='preserve'>f1\nf2</fo:block>" + content, height: 50);

        Assert.Equal([["f1", "f2"], ["r1", "r2", "r3"]], formatted.Pages.Select(p => Lines(p).Select(l => l.Text).ToArray()));
    }

    [Fact]
    public void A_table_with_no_body_rows_shows_its_header()
    {
        Formatted formatted = Format(
            """
            <fo:table table-layout="fixed"><fo:table-column column-width="100pt"/>
              <fo:table-header><fo:table-row><fo:table-cell><fo:block>Heading</fo:block></fo:table-cell></fo:table-row></fo:table-header>
              <fo:table-body/>
            </fo:table>
            <fo:block>After</fo:block>
            """);

        Assert.Equal(["Heading", "After"], Lines(formatted.Pages[0]).Select(l => l.Text));
    }

    private static double StandardFontMetricsWidth(string text) => ((Font)StandardFont.Helvetica).MeasureText(text, 10, kerning: true);

    private sealed class RuleComparer : IEqualityComparer<(double, double, double, double, double)>
    {
        public bool Equals((double, double, double, double, double) x, (double, double, double, double, double) y) =>
            Math.Abs(x.Item1 - y.Item1) < 0.01 && Math.Abs(x.Item2 - y.Item2) < 0.01 && Math.Abs(x.Item3 - y.Item3) < 0.01
            && Math.Abs(x.Item4 - y.Item4) < 0.01 && Math.Abs(x.Item5 - y.Item5) < 0.01;

        public int GetHashCode((double, double, double, double, double) obj) => 0;
    }
}
