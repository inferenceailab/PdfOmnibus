using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PdfOmnibus.Fo;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// XSL-FO's page model: simple page masters with their margins and regions, page-sequence-masters
/// choosing a master per page, static content in the regions around the body, page numbers.
/// </summary>
public class FoFormatterTests
{
    private const double Mm = 72 / 25.4;

    private static FoDocument Fo(string masters, string sequences) =>
        FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(
            $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" font-family="Helvetica" font-size="10pt">
              <fo:layout-master-set>{masters}</fo:layout-master-set>
              {sequences}
            </fo:root>
            """)));

    private static List<PdfPage> Format(FoDocument fo)
    {
        var document = new PdfDocument();
        var formatter = new FoFormatter(fo);
        formatter.Format(document);
        using var stream = new MemoryStream();
        document.Save(stream);
        return [.. PdfDocument.Open(stream.ToArray()).Pages];
    }

    private static string Lines(int count) => string.Concat(Enumerable.Range(1, count).Select(i => $"<fo:block>Line {i}</fo:block>"));

    private static Word Find(PdfPage page, string text) => page.GetWords().First(word => word.Text == text);

    // The words that follow this one on the page: the numbers after "Line" and "Page".
    private static IEnumerable<string> After(PdfPage page, string text)
    {
        IReadOnlyList<Word> words = page.GetWords();
        return words.Zip(words.Skip(1)).Where(pair => pair.First.Text == text).Select(pair => pair.Second.Text);
    }

    // A small page: 100 by 80 mm, 10 mm margins, a 10 mm header and footer.
    private const string Small =
        """
        <fo:simple-page-master master-name="small" page-width="100mm" page-height="80mm" margin="10mm">
          <fo:region-body margin-top="12mm" margin-bottom="12mm" margin-left="5mm"/>
          <fo:region-before extent="10mm"/>
          <fo:region-after extent="10mm"/>
        </fo:simple-page-master>
        """;

    private const string HeaderAndFooter =
        """
        <fo:static-content flow-name="xsl-region-before"><fo:block>Header</fo:block></fo:static-content>
        <fo:static-content flow-name="xsl-region-after"><fo:block>Page <fo:page-number/></fo:block></fo:static-content>
        """;

    [Fact]
    public void The_page_master_gives_the_page_its_size_and_the_body_its_place()
    {
        PdfPage page = Assert.Single(Format(Fo(Small, $"""<fo:page-sequence master-reference="small"><fo:flow flow-name="xsl-region-body">{Lines(1)}</fo:flow></fo:page-sequence>""")));

        Assert.Equal(100 * Mm, page.Width, 3);
        Assert.Equal(80 * Mm, page.Height, 3);
        Word line = Find(page, "Line");
        Assert.Equal(15 * Mm, line.Left, 1); // page margin 10 + body margin 5
        double bodyTop = page.Height - 22 * Mm; // page margin 10 + body margin 12
        Assert.InRange(line.Top, bodyTop - 10, bodyTop + 0.01);
    }

    [Fact]
    public void The_flow_fills_page_after_page_with_the_header_and_footer_on_each()
    {
        List<PdfPage> pages = Format(Fo(Small, $"""<fo:page-sequence master-reference="small">{HeaderAndFooter}<fo:flow flow-name="xsl-region-body">{Lines(30)}</fo:flow></fo:page-sequence>"""));

        Assert.True(pages.Count >= 3, $"{pages.Count} pages");
        var flowed = new List<string>();
        for (int i = 0; i < pages.Count; i++)
        {
            Word header = Find(pages[i], "Header"), footer = Find(pages[i], "Page");
            Assert.InRange(header.Top, pages[i].Height - 20 * Mm, pages[i].Height - 10 * Mm + 0.01); // in the 10 mm under the top margin
            Assert.InRange(footer.Bottom, 10 * Mm - 0.01, 20 * Mm); // in the 10 mm over the bottom margin
            Assert.Equal($"{i + 1}", After(pages[i], "Page").Single());
            flowed.AddRange(After(pages[i], "Line"));
        }

        Assert.Equal(Enumerable.Range(1, 30).Select(n => $"{n}"), flowed); // every line once, in order
    }

    [Fact]
    public void Alternatives_give_the_first_page_its_master_then_odd_and_even_pages_theirs()
    {
        string masters = string.Concat(new[] { ("first", 5), ("odd", 15), ("even", 25) }.Select(m =>
            $"""
            <fo:simple-page-master master-name="{m.Item1}" page-width="100mm" page-height="80mm" margin="10mm">
              <fo:region-body margin-top="12mm" margin-left="{m.Item2}mm"/>
              <fo:region-before region-name="{m.Item1}-head" extent="10mm"/>
            </fo:simple-page-master>
            """)) +
            """
            <fo:page-sequence-master master-name="book">
              <fo:repeatable-page-master-alternatives>
                <fo:conditional-page-master-reference page-position="first" master-reference="first"/>
                <fo:conditional-page-master-reference odd-or-even="odd" master-reference="odd"/>
                <fo:conditional-page-master-reference odd-or-even="even" master-reference="even"/>
              </fo:repeatable-page-master-alternatives>
            </fo:page-sequence-master>
            """;
        string heads = string.Concat(new[] { "first", "odd", "even" }.Select(name =>
            $"""<fo:static-content flow-name="{name}-head"><fo:block>{name}</fo:block></fo:static-content>"""));

        List<PdfPage> pages = Format(Fo(masters, $"""<fo:page-sequence master-reference="book">{heads}<fo:flow flow-name="xsl-region-body">{Lines(40)}</fo:flow></fo:page-sequence>"""));

        Assert.True(pages.Count >= 4, $"{pages.Count} pages");
        string[] expected = ["first", "even", "odd", "even"];
        double[] left = [15, 35, 25, 35];
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(expected[i], pages[i].GetWords()[0].Text);
            Assert.Equal(left[i] * Mm, Find(pages[i], "Line").Left, 1);
        }
    }

    [Fact]
    public void The_last_page_gets_the_master_for_the_last_page()
    {
        string masters = string.Concat(new[] { "first", "rest", "last" }.Select(name =>
            $"""
            <fo:simple-page-master master-name="{name}" page-width="100mm" page-height="80mm" margin="10mm">
              <fo:region-body margin-bottom="12mm"/>
              <fo:region-after region-name="{name}-foot" extent="10mm"/>
            </fo:simple-page-master>
            """)) +
            """
            <fo:page-sequence-master master-name="report">
              <fo:repeatable-page-master-alternatives>
                <fo:conditional-page-master-reference page-position="first" master-reference="first"/>
                <fo:conditional-page-master-reference page-position="last" master-reference="last"/>
                <fo:conditional-page-master-reference page-position="rest" master-reference="rest"/>
              </fo:repeatable-page-master-alternatives>
            </fo:page-sequence-master>
            """;
        string feet = string.Concat(new[] { "first", "rest", "last" }.Select(name =>
            $"""<fo:static-content flow-name="{name}-foot"><fo:block>{name}</fo:block></fo:static-content>"""));

        List<PdfPage> pages = Format(Fo(masters, $"""<fo:page-sequence master-reference="report">{feet}<fo:flow flow-name="xsl-region-body">{Lines(40)}</fo:flow></fo:page-sequence>"""));

        Assert.True(pages.Count >= 3, $"{pages.Count} pages");
        Assert.Equal(["first", .. Enumerable.Repeat("rest", pages.Count - 2), "last"], pages.Select(page => page.GetWords()[^1].Text));
    }

    [Fact]
    public void Sequences_follow_each_other_and_initial_page_number_restarts_the_count()
    {
        string Sequence(string attributes, int lines) =>
            $"""<fo:page-sequence master-reference="small" {attributes}>{HeaderAndFooter}<fo:flow flow-name="xsl-region-body">{Lines(lines)}</fo:flow></fo:page-sequence>""";

        List<PdfPage> pages = Format(Fo(Small, Sequence("", 20) + Sequence("", 1) + Sequence("initial-page-number=\"7\"", 1)));

        string[] numbers = [.. pages.Select(page => After(page, "Page").Single())];
        int first = numbers.Length - 2;
        Assert.True(first >= 2, $"{first} pages in the first sequence");
        Assert.Equal([.. Enumerable.Range(1, first + 1).Select(n => $"{n}"), "7"], numbers);
    }

    [Fact]
    public void Regions_with_precedence_take_the_corners()
    {
        FoPageMaster Master(string precedence) => FoPageMaster.Read(Fo(
            $"""
            <fo:simple-page-master master-name="m" page-width="200pt" page-height="300pt" margin="10pt">
              <fo:region-body margin="20pt"/>
              <fo:region-before extent="20pt" precedence="{precedence}"/>
              <fo:region-start extent="30pt"/>
              <fo:region-end region-name="right" extent="40pt"/>
            </fo:simple-page-master>
            """, "").Root.Elements.First().Elements.First());

        FoPageMaster taking = Master("true"), giving = Master("false");

        Assert.Equal(new FoRegion("xsl-region-body", "body", 30, 30, 140, 240, 1, 12), taking.Body); // column-gap 12pt, its initial value
        Assert.Equal(new FoRegion("xsl-region-before", "before", 10, 10, 180, 20), taking.Regions[0]); // the whole width
        Assert.Equal(new FoRegion("xsl-region-start", "start", 10, 30, 30, 260), taking.Regions[1]); // under it
        Assert.Equal(new FoRegion("right", "end", 150, 30, 40, 260), taking.Regions[2]);
        Assert.Equal(new FoRegion("xsl-region-before", "before", 40, 10, 110, 20), giving.Regions[0]); // between start and end
        Assert.Equal(new FoRegion("xsl-region-start", "start", 10, 10, 30, 280), giving.Regions[1]); // the whole height
    }

    [Theory]
    [InlineData("""<fo:simple-page-master master-name="m"><fo:region-body/></fo:simple-page-master>""", "master-reference=\"other\"", "no page master is named \"other\"")]
    [InlineData("""<fo:simple-page-master master-name="m" page-width="20mm" margin="10mm"><fo:region-body/></fo:simple-page-master>""", "master-reference=\"m\"", "the margins leave no room")]
    [InlineData("""<fo:simple-page-master master-name="m" page-height="30mm"><fo:region-body/></fo:simple-page-master>""", "master-reference=\"m\" font-size=\"200pt\"", "doesn't fit an empty page")]
    public void A_document_that_cant_be_paged_is_refused_with_the_reason(string master, string sequence, string message)
    {
        FoDocument fo = Fo(master, $"""<fo:page-sequence {sequence}><fo:flow flow-name="xsl-region-body"><fo:block>Big</fo:block></fo:flow></fo:page-sequence>""");

        var error = Assert.Throws<FoException>(() => Format(fo));

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("overflow='hidden'", true)]
    public void Static_content_longer_than_its_region_is_shown_unless_the_region_clips_it(string overflow, bool clipped)
    {
        // Three lines in a 5 mm region: two of them go past it, into the page's margin and the body's.
        FoDocument fo = Fo(
            $"""
            <fo:simple-page-master master-name="m" page-width="100mm" page-height="80mm" margin="10mm">
              <fo:region-body margin-top="12mm"/><fo:region-before extent="5mm" {overflow}/>
            </fo:simple-page-master>
            """,
            """
            <fo:page-sequence master-reference="m">
              <fo:static-content flow-name="xsl-region-before"><fo:block>One</fo:block><fo:block>Two</fo:block><fo:block>Three</fo:block></fo:static-content>
              <fo:flow flow-name="xsl-region-body"><fo:block>Body</fo:block></fo:flow>
            </fo:page-sequence>
            """);
        var document = new PdfDocument { CompressContent = false };
        PdfPage page = new FoFormatter(fo).Format(document)[0];
        using var stream = new MemoryStream();
        document.Save(stream);
        string content = Encoding.Latin1.GetString(((Objects.PdfStream)document.Objects.Resolve((Objects.PdfReference)page.Dictionary["Contents"]!)).Data);

        Assert.Contains("(Three) Tj", content, StringComparison.Ordinal); // laid out in full, not cut at the extent
        Match clip = Regex.Match(content, @"(-?[\d.]+) (-?[\d.]+) (-?[\d.]+) (-?[\d.]+) re\s+W\s+n");
        Assert.Equal(clipped, clip.Success);
        if (clipped)
        {
            double[] box = [.. Enumerable.Range(1, 4).Select(g => double.Parse(clip.Groups[g].Value, CultureInfo.InvariantCulture))];
            Assert.Equal([10 * Mm, 65 * Mm, 80 * Mm, 5 * Mm], box, (a, b) => Math.Abs(a - b) < 0.01); // the region, 10 mm in
        }
    }
}
