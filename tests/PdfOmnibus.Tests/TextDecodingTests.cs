using System.Text;
using System.Text.Json;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// Character codes back to text (ISO 32000-1, 9.10, Annex D): ToUnicode CMaps, simple encodings with /Differences
/// and the Adobe Glyph List, the standard fonts' own encodings, composite fonts. Compared with pypdf on the
/// fixtures (tools/fixtures/make_text_fixtures.py), whitespace aside: pypdf adds spaces and line breaks by its own
/// rules, which reading order is about.
/// </summary>
public class TextDecodingTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private static JsonElement Expected => JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures, "text", "text.json"))).RootElement;

    private sealed class Collector : IContentListener
    {
        public StringBuilder Text { get; } = new();

        public void ShowText(TextEvent text) => Text.Append(text.Text);
    }

    // The page's text in the order the content shows it.
    private static string ContentText(PdfPage page)
    {
        var collector = new Collector();
        page.ReadContent(collector);
        return collector.Text.ToString();
    }

    private static string WithoutWhitespace(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

    // pypdf reads a bfrange whose target is an array of one string wrongly (it gives the code itself): page 6.
    private static readonly Dictionary<(string File, int Page), string> PypdfMisreads = new()
    {
        [("text/encodings.pdf", 5)] = "Heflllffie",
    };

    public static TheoryData<string> Files() => [.. Expected.EnumerateObject().Select(file => file.Name)];

    [Theory]
    [MemberData(nameof(Files))]
    public void Text_decodes_as_pypdf_decodes_it(string file)
    {
        string? password = file.StartsWith("encrypted/", StringComparison.Ordinal) ? "user" : null;
        PdfDocument document = PdfDocument.Open(Path.Combine(Fixtures, file), new PdfOpenOptions { Password = password });
        var pages = Expected.GetProperty(file).EnumerateArray().Select(page => page.GetString()!).ToList();

        Assert.Equal(pages.Count, document.Pages.Count);
        for (int i = 0; i < pages.Count; i++)
        {
            string expected = PypdfMisreads.GetValueOrDefault((file, i), pages[i]);
            Assert.Equal(WithoutWhitespace(expected), WithoutWhitespace(ContentText(document.Pages[i])));
        }
    }

    [Fact]
    public void Every_kind_of_mapping_gives_its_text()
    {
        PdfDocument document = PdfDocument.Open(Path.Combine(Fixtures, "text", "encodings.pdf"));

        Assert.Equal(
            [
                "Café – 5 € naïve",          // WinAnsiEncoding
                "Straße € oﬁce ﬂy Łod",       // /Differences: the ligature glyphs are their Unicode ligatures
                "Grün • “quoted”",            // MacRomanEncoding
                "αβγ π",                      // Symbol's own encoding
                "✓✔",                         // ZapfDingbats' own encoding
                "Heflllffie",                 // ToUnicode: bfchar, bfrange with a string and an array, a ligature
                "中文",                        // UniGB-UCS2-H: the codes are the text
                "ABC",                        // no encoding and no ToUnicode: the codes
            ],
            document.Pages.Select(ContentText));
    }

    [Fact]
    public void Text_PdfOmnibus_writes_reads_back()
    {
        byte[] noto = File.ReadAllBytes(Path.Combine(Fixtures, "fonts", "noto", "NotoSans-Regular.ttf"));
        var document = new PdfDocument();
        Fonts.PdfFont font = document.EmbedFont(noto);
        PdfPage page = document.AddPage();
        page.Content.BeginText().SetFont(Fonts.StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("Façade – 10 €").EndText()
            .BeginText().SetFont(Fonts.StandardFont.Symbol, 12).MoveTextPosition(72, 680).ShowText("αβγ").EndText()
            .BeginText().SetFont(font, 12).MoveTextPosition(72, 660).ShowText("Ωμέγα Привет").EndText();
        using var stream = new MemoryStream();
        document.Save(stream);

        Assert.Equal("Façade – 10 €αβγΩμέγα Привет", ContentText(PdfDocument.Open(stream.ToArray()).Pages[0]));
    }

    [Fact]
    public void Without_ToUnicode_an_embedded_TrueTypes_own_cmap_says_which_character_each_glyph_is()
    {
        byte[] noto = File.ReadAllBytes(Path.Combine(Fixtures, "fonts", "noto", "NotoSans-Regular.ttf"));
        var document = new PdfDocument();
        document.AddPage().Content.BeginText().SetFont(document.EmbedFont(noto), 12).MoveTextPosition(72, 700).ShowText("Ωμέγα Привет").EndText();
        using var stream = new MemoryStream();
        document.Save(stream);
        PdfDocument opened = PdfDocument.Open(stream.ToArray());
        var font = (Objects.PdfDictionary)opened.Objects.Resolve((Objects.PdfReference)((Objects.PdfDictionary)((Objects.PdfDictionary)opened.Pages[0].Dictionary["Resources"]!)["Font"]!).Single().Value);

        font["ToUnicode"] = null; // as files without it have: the codes are glyph numbers (Identity-H)

        Assert.Equal("Ωμέγα Привет", ContentText(opened.Pages[0]));
    }

    [Fact]
    public void A_ToUnicode_map_with_shorter_codes_than_the_font_is_read_by_value()
    {
        // Real files map a font's two-byte codes with one-byte ranges; viewers read them by value.
        CMap cmap = CMap.Parse(Encoding.ASCII.GetBytes("1 begincodespacerange <00> <ff> endcodespacerange 1 beginbfrange <42> <5f> <0061> endbfrange"));

        Assert.Equal("c", cmap.Text(0x0044, 2));
        Assert.Equal("c", cmap.Text(0x44, 1));
        Assert.Null(cmap.Text(0x0099, 2));
    }

    [Theory]
    [InlineData("A", "A")]
    [InlineData("Aacute", "Á")]
    [InlineData("fi", "ﬁ")]
    [InlineData("a20", null)]          // Zapf Dingbats' name, but not a Dingbats font
    [InlineData("uni20AC", "€")]
    [InlineData("uni00660069", "fi")]  // several code units
    [InlineData("u1F600", "😀")]
    [InlineData("a.sc", "a")]          // a variant
    [InlineData("f_f_i", "ffi")]       // a ligature of its parts
    [InlineData("g123", null)]         // a glyph number says nothing
    public void Glyph_names_follow_the_Adobe_Glyph_List(string name, string? text) =>
        Assert.Equal(text, GlyphList.ToUnicode(name));

    [Fact]
    public void Zapf_Dingbats_names_are_dingbats_only_in_a_Dingbats_font()
    {
        Assert.Equal("✔", GlyphList.ToUnicode("a20", dingbats: true));
        Assert.Equal("A", GlyphList.ToUnicode("A", dingbats: true));
        Assert.Null(GlyphList.ToUnicode("a192"));
    }
}
