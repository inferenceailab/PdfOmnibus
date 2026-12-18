using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;
using static PdfOmnibus.Tests.FoBlockTests;

namespace PdfOmnibus.Tests;

/// <summary>
/// Block-containers and images: containers placed absolutely against their reference area, even into the
/// page's margins; containers of a fixed height that clip; BMP, PNG and JPEG images at their own resolution, scaled to
/// fit; a cover page whose body has no room. Pages are 200 by 200 points; the body has 20-point margins.
/// </summary>
public partial class FoContainerTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "Fixtures", "bmp");

    private static Formatted Format(string flow, string staticContent = "")
    {
        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" font-family="Helvetica" font-size="10pt">
              <fo:layout-master-set>
                <fo:simple-page-master master-name="m" page-width="200pt" page-height="200pt" margin="20pt">
                  <fo:region-body margin-top="20pt"/><fo:region-before extent="20pt"/>
                </fo:simple-page-master>
              </fo:layout-master-set>
              <fo:page-sequence master-reference="m">
                <fo:static-content flow-name="xsl-region-before">{staticContent}</fo:static-content>
                <fo:flow flow-name="xsl-region-body">{flow}</fo:flow>
              </fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument { CompressContent = false };
        var formatter = new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo)), new FoOptions { BaseDirectory = Images }));
        IReadOnlyList<PdfPage> pages = formatter.Format(document);
        using var stream = new MemoryStream();
        document.Save(stream);
        List<string> content = [.. pages.Select(page => Encoding.Latin1.GetString(((PdfStream)document.Objects.Resolve((PdfReference)page.Dictionary["Contents"]!)).Data))];
        return new Formatted([.. PdfDocument.Open(stream.ToArray()).Pages], content, formatter);
    }

    // Each image drawn: its rectangle from the cm before Do, as (x, y, width, height).
    private static List<double[]> Placed(string content) =>
        [.. ImagePattern().Matches(content).Select(m => new[] { D(m, 5), D(m, 6), D(m, 1), D(m, 4) })];

    private static double D(Match match, int group) => double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"(-?[\d.]+) (-?[\d.]+) (-?[\d.]+) (-?[\d.]+) (-?[\d.]+) (-?[\d.]+) cm\s+/Im\d+ Do")]
    private static partial Regex ImagePattern();

    [Fact]
    public void An_absolute_container_is_placed_against_its_region_and_takes_no_room_in_the_flow()
    {
        Formatted formatted = Format("<fo:block>Body</fo:block>",
            """
            <fo:block-container absolute-position="absolute" top="5pt" left="-15pt" width="30pt" height="10pt">
              <fo:block>Mark</fo:block>
            </fo:block-container>
            <fo:block>Head</fo:block>
            """);

        var lines = Lines(formatted.Pages[0]).ToDictionary(l => l.Text);
        Assert.Equal(20 - 15, lines["Mark"].Left, 3); // into the page's left margin
        Assert.Equal(200 - 20 - 5 - FirstBaseline, lines["Mark"].Baseline, 3); // 5 under the region's top
        Assert.Equal(200 - 20 - FirstBaseline, lines["Head"].Baseline, 3); // the container took no room
        Assert.Equal(200 - 40 - FirstBaseline, lines["Body"].Baseline, 3);
    }

    [Fact]
    public void A_fixed_container_is_as_high_as_it_says_and_clips_what_overflows()
    {
        Formatted formatted = Format(
            """
            <fo:block-container height="15pt" overflow="hidden" display-align="center"><fo:block>Inside</fo:block></fo:block-container>
            <fo:block-container height="5pt" overflow="hidden"><fo:block wrap-option="no-wrap">Cut short</fo:block></fo:block-container>
            <fo:block>After</fo:block>
            """);

        var lines = Lines(formatted.Pages[0]).ToDictionary(l => l.Text.Replace(" ", "", StringComparison.Ordinal));
        double top = 200 - 40;
        Assert.Equal(top - 1.5 - FirstBaseline, lines["Inside"].Baseline, 3); // (15 - 12) / 2 down
        Assert.Equal(top - 20 - FirstBaseline, lines["After"].Baseline, 3); // 15, then 5
        List<double[]> clips = Clips(formatted.Pages[0]);
        Assert.Contains(clips, c => c.SequenceEqual([20, top - 15, 160, 15]));
        Assert.Contains(clips, c => c.SequenceEqual([20, top - 20, 160, 5]));
    }

    [Fact]
    public void A_clipped_cell_with_nothing_in_it_writes_nothing_and_cells_alike_read_alike()
    {
        static string Table(params string[] cells) =>
            $"<fo:table table-layout='fixed' width='160pt'><fo:table-body>{string.Concat(cells.Select(c => $"<fo:table-row><fo:table-cell><fo:block overflow='hidden'>{c}</fo:block></fo:table-cell></fo:table-row>"))}</fo:table-body></fo:table>";

        Formatted formatted = Format(Table("Same", "", "", "Same", ""));

        Assert.Equal(["Same", "Same"], Lines(formatted.Pages[0]).Select(l => l.Text));
        Assert.Equal(2, Clips(formatted.Pages[0]).Count);
        string[] parts = formatted.Content[0].Split(" cm\n");
        Assert.Equal(3, parts.Length); // each clip moves the origin to its corner
        Assert.StartsWith(parts[2].TrimEnd(), parts[1], StringComparison.Ordinal); // and what follows is the same
    }

    [Fact]
    public void A_bmp_is_drawn_at_its_own_resolution_on_a_line_as_high_as_it()
    {
        // 13 by 7 pixels at 3780 per meter (96.012 per inch): 9.75 by 5.25 points, nearly. In a 0pt font the line is
        // only the image.
        Formatted formatted = Format(
            """
            <fo:block font-size="0pt"><fo:external-graphic src="url(24bit-top-down.bmp)"/></fo:block>
            <fo:block font-size="0pt" text-align="end"><fo:external-graphic src="url('pillow-24bit.bmp')"/></fo:block>
            <fo:block>After</fo:block>
            """);

        List<double[]> images = Placed(formatted.Content[0]);
        double top = 200 - 40, dpi = 3780 * 0.0254;
        double firstWidth = 13 * 72 / dpi, firstHeight = 7 * 72 / dpi;
        Assert.Equal([20, top - firstHeight, firstWidth, firstHeight], images[0], new Tolerance(0.001));
        double width = 13 * 72 / 300.0, height = 7 * 72 / 300.0; // 300 per inch, at the end of the line
        Assert.Equal([180 - width, top - firstHeight - height, width, height], images[1], new Tolerance(0.01));
        Assert.Equal(top - firstHeight - height - FirstBaseline, Lines(formatted.Pages[0]).Single().Baseline, 2);
    }

    [Theory]
    [InlineData(false, 200 - FirstBaselineInContainer)] // reaching the page's top: the text at the top
    [InlineData(true, 30 + 12 - FirstBaselineInContainer)] // as high as its text, up from its bottom
    public void With_css_positions_a_box_placed_by_its_bottom_is_as_high_and_wide_as_its_content(bool css, double expectedBaseline)
    {
        string fo = """
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" font-family="Helvetica" font-size="10pt">
              <fo:layout-master-set><fo:simple-page-master master-name="m" page-width="200pt" page-height="200pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="m"><fo:flow flow-name="xsl-region-body">
                <fo:block-container absolute-position="fixed" bottom="30pt" right="0pt"><fo:block>Hi</fo:block></fo:block-container>
              </fo:flow></fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument();
        new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo)), new FoOptions { CssPositions = css })).Format(document);
        using var stream = new MemoryStream();
        document.Save(stream);
        var letters = PdfDocument.Open(stream.ToArray()).Pages[0].GetLetters();

        double width = ((Font)StandardFont.Helvetica).MeasureText("Hi", 10, kerning: true);
        Assert.Equal(css ? 200 - width : 0, letters[0].X, 2); // shrunk to its text against the right edge, or the page's width
        Assert.Equal(expectedBaseline, letters[0].Y, 2);
    }

    private const double FirstBaselineInContainer = 1 + 7.93; // Helvetica 10pt in a 12pt line: as FoBlockTests.FirstBaseline

    [Fact]
    public void A_graphic_within_text_sits_on_the_baseline_where_the_text_before_it_ends()
    {
        // 26 by 14 points; the line grows to hold it with the half-leading over it: 15 points above the baseline.
        Formatted formatted = Format("<fo:block>Ab <fo:external-graphic src='24bit-top-down.bmp' content-width='26pt'/> cd</fo:block>");

        double[] image = Placed(formatted.Content[0]).Single();
        var letters = formatted.Pages[0].GetLetters();
        double baseline = letters.First(l => l.Text == "A").Y;
        Assert.Equal(160 - 15, baseline, 3);
        Assert.Equal(20 + ((Font)StandardFont.Helvetica).MeasureText("Ab ", 10, kerning: true), image[0], 3);
        Assert.Equal(baseline, image[1], 3); // its bottom on the baseline
        Assert.Equal(26, image[2], 3);
        Assert.Equal(image[0] + 26 + ((Font)StandardFont.Helvetica).MeasureText(" ", 10), letters.First(l => l.Text == "c").X, 3);
        Assert.DoesNotContain(formatted.Formatter.Warnings, w => w.Contains("image", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_graphic_moves_to_the_next_line_when_it_doesnt_fit_after_the_text()
    {
        Formatted formatted = Format("<fo:block>Some words <fo:external-graphic src='24bit-top-down.bmp' content-width='120pt'/></fo:block>");

        double[] image = Placed(formatted.Content[0]).Single();
        Assert.Equal(20, image[0], 3); // the start of the second line
        Assert.True(image[1] < formatted.Pages[0].GetLetters()[0].Y - 10);
    }

    [Theory]
    [InlineData("content-width='26pt'", 26, 14)] // uniform: the height follows
    [InlineData("content-height='200%'", 19.5, 10.5)] // of the image's own size
    [InlineData("width='39pt' height='10pt' content-width='scale-to-fit' content-height='scale-to-fit'", 18.571, 10)] // the smaller scale
    [InlineData("width='39pt' height='10pt' content-width='scale-to-fit' content-height='scale-to-fit' scaling='non-uniform'", 39, 10)]
    [InlineData("width='5pt' content-width='scale-down-to-fit'", 5, 2.692)]
    public void An_images_size_follows_content_width_content_height_and_scaling(string attributes, double width, double height)
    {
        Formatted formatted = Format($"<fo:block font-size='0pt'><fo:external-graphic src='24bit-top-down.bmp' {attributes}/></fo:block>");

        double[] image = Placed(formatted.Content[0]).Single();
        Assert.Equal(width, image[2], 2);
        Assert.Equal(height, image[3], 2);
    }

    [Fact]
    public void An_image_that_isnt_there_is_refused_by_name()
    {
        var error = Assert.Throws<FoException>(() => Format("<fo:block><fo:external-graphic src='url(missing.bmp)'/></fo:block>"));

        Assert.Contains("missing.bmp", error.Message, StringComparison.Ordinal);
        Assert.Contains("external-graphic", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_page_whose_body_has_no_room_shows_its_static_content_and_the_flow_starts_on_the_next()
    {
        string fo = """
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" font-family="Helvetica" font-size="10pt">
              <fo:layout-master-set>
                <fo:simple-page-master master-name="cover" page-width="200pt" page-height="200pt">
                  <fo:region-body margin-top="250pt"/><fo:region-before region-name="cover" extent="200pt"/>
                </fo:simple-page-master>
                <fo:simple-page-master master-name="rest" page-width="200pt" page-height="200pt"><fo:region-body/></fo:simple-page-master>
                <fo:page-sequence-master master-name="book">
                  <fo:single-page-master-reference master-reference="cover"/>
                  <fo:repeatable-page-master-reference master-reference="rest"/>
                </fo:page-sequence-master>
              </fo:layout-master-set>
              <fo:page-sequence master-reference="book">
                <fo:static-content flow-name="cover"><fo:block>Cover</fo:block></fo:static-content>
                <fo:flow flow-name="xsl-region-body"><fo:block>Text</fo:block></fo:flow>
              </fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument();
        new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo)))).Format(document);
        using var stream = new MemoryStream();
        document.Save(stream);

        Assert.Equal(["Cover", "Text"], PdfDocument.Open(stream.ToArray()).Pages.Select(page => page.ExtractText().Trim()));
    }

    private sealed class Tolerance(double tolerance) : IEqualityComparer<double>
    {
        public bool Equals(double x, double y) => Math.Abs(x - y) <= tolerance;

        public int GetHashCode(double obj) => 0;
    }
}
