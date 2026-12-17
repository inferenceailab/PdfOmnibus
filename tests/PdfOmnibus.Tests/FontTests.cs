using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

namespace PdfOmnibus.Tests;

/// <summary>
/// One measuring API for standard and embedded fonts: widths, line metrics, kerning (ISO 32000-1,
/// 9.2.4; OpenType "hhea" and "kern"). Values come from the AFM files and from the test fonts made by
/// tools/fixtures/make_fonts.py: A 600, B 550, a 500, smile 800 units wide; ascender 800, descender
/// −200, no line gap; kerning A·a −40, B·A −30, A·smile +25.
/// </summary>
public class FontTests
{
    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");

    private static readonly string Smile = char.ConvertFromUtf32(0x1F600);

    // A standard font by name, or a test font by file name, both as the common type.
    private static Font Get(string name) => name.EndsWith(".ttf", StringComparison.Ordinal)
        ? new PdfDocument().EmbedFont(File.ReadAllBytes(Path.Combine(Fonts, name)))
        : Enum.Parse<StandardFont>(name);

    private static string Text(ContentBuilder content) => Encoding.Latin1.GetString(content.ToArray());

    // ---------------------------------------------------------------- the same API for both kinds

    [Theory]
    [InlineData("Helvetica", 13.34, 11.56)]                          // A and B 667; 718 + 207 + line gap 231
    [InlineData("PdfLibTest-Regular.ttf", 11.5, 10)]                 // 600 + 550; 800 + 200 + 0
    [InlineData("PdfLibTest-Em2048.ttf", 1150 / 204.8, 1000 / 204.8)] // the same font units, 2048 per em
    public void Width_and_line_height_work_the_same_for_both_kinds(string font, double width, double lineHeight)
    {
        Font metrics = Get(font);
        Assert.Equal(width, metrics.MeasureText("AB", 10), precision: 10);
        Assert.Equal(lineHeight, metrics.GetLineHeight(10), precision: 10);
    }

    [Theory]
    [InlineData("Helvetica", 718, -207, 231, 718, 523)]
    [InlineData("PdfLibTest-Regular.ttf", 800, -200, 0, 700, 500)]
    [InlineData("PdfLibTest-Em2048.ttf", 800 / 2.048, -200 / 2.048, 0, 700 / 2.048, 500 / 2.048)]
    public void Line_metrics_are_in_glyph_space(string font, double ascender, double descender, double lineGap,
        double capHeight, double xHeight)
    {
        Font metrics = Get(font);
        Assert.Equal(ascender, metrics.Ascender, precision: 10);
        Assert.Equal(descender, metrics.Descender, precision: 10);
        Assert.Equal(lineGap, metrics.LineGap, precision: 10);
        Assert.Equal(capHeight, metrics.CapHeight, precision: 10);
        Assert.Equal(xHeight, metrics.XHeight, precision: 10);
    }

    // AFM files have no line gap: it fills the bounding box. Symbol and ZapfDingbats give no
    // ascender or descender, which then come from the box, leaving no gap.
    [Theory]
    [InlineData(StandardFont.Helvetica, 231)]    // box -225..931 = 1156; 718 + 207 = 925
    [InlineData(StandardFont.Courier, 269)]      // box -250..805 = 1055; 629 + 157 = 786
    [InlineData(StandardFont.TimesRoman, 216)]   // box -218..898 = 1116; 683 + 217 = 900
    [InlineData(StandardFont.Symbol, 0)]         // box -293..1010
    [InlineData(StandardFont.ZapfDingbats, 0)]   // box -143..820
    public void Standard_line_gap_fills_the_bounding_box(StandardFont font, double lineGap) =>
        Assert.Equal(lineGap, StandardFontMetrics.For(font).LineGap);

    [Fact]
    public void Names_are_the_postscript_names()
    {
        Assert.Equal("Helvetica-Bold", Get("HelveticaBold").FontName);
        Assert.Equal("PdfLibTest-Regular", Get("PdfLibTest-Regular.ttf").FontName);
    }

    [Fact]
    public void A_standard_font_converts_to_its_shared_metrics()
    {
        Font courier = StandardFont.Courier;
        Assert.Same(StandardFontMetrics.For(StandardFont.Courier), courier);
        Assert.Same(courier, Font.FromStandardFont(StandardFont.Courier));
    }

    // ---------------------------------------------------------------- kerning

    [Theory]
    [InlineData("PdfLibTest-Regular.ttf", "A", "a", -40)]
    [InlineData("PdfLibTest-Regular.ttf", "B", "A", -30)]
    [InlineData("PdfLibTest-Regular.ttf", "A", "\U0001F600", 25)]     // a character beyond the BMP
    [InlineData("PdfLibTest-Regular.ttf", "a", "A", 0)]               // pairs have an order
    [InlineData("PdfLibTest-Regular.ttf", "A", "B", 0)]               // only in a cross-stream subtable, which moves glyphs up or down
    [InlineData("PdfLibTest-Em2048.ttf", "A", "a", -82 / 2.048)]      // Apple's kern header; -82 of 2048 units per em
    [InlineData("PdfLibTest-Bold.ttf", "A", "a", 0)]                  // no kern table
    [InlineData("Helvetica", "A", "V", -70)]                          // KPX A V -70
    [InlineData("Courier", "A", "V", 0)]                              // Courier has no pairs
    public void Kerning_comes_from_the_font(string font, string left, string right, double kerning) =>
        Assert.Equal(kerning, Get(font).GetKerning(Rune.GetRuneAt(left, 0), Rune.GetRuneAt(right, 0)), precision: 10);

    [Fact]
    public void Measuring_with_kerning_applies_the_pairs()
    {
        Font font = Get("PdfLibTest-Regular.ttf");
        Assert.Equal(11, font.MeasureText("Aa", 10), precision: 10);                       // 600 + 500
        Assert.Equal(10.6, font.MeasureText("Aa", 10, kerning: true), precision: 10);      // - 40
        Assert.Equal(14.25, font.MeasureText("A" + Smile, 10, kerning: true), precision: 10); // 600 + 800 + 25
        Assert.Equal(15.8, font.MeasureText("BAa", 10, kerning: true), precision: 10);     // 550 + 600 + 500 - 30 - 40
    }

    [Fact]
    public void Char_overloads_match_the_rune_ones()
    {
        Font helvetica = StandardFont.Helvetica;
        Assert.Equal(667, helvetica.GetWidth('A'));
        Assert.Equal(667, helvetica.GetWidth(new Rune('A')));
        Assert.Equal(-70, helvetica.GetKerning('A', 'V'));
    }

    // ---------------------------------------------------------------- characters the font lacks

    [Fact]
    public void Can_show_checks_every_character()
    {
        Font helvetica = StandardFont.Helvetica;
        Font test = Get("PdfLibTest-Regular.ttf");

        Assert.True(helvetica.CanShow("A\xE9\x20AC"));   // é and € are in WinAnsiEncoding
        Assert.False(helvetica.CanShow("A\x0414"));      // Cyrillic De is not
        Assert.True(helvetica.CanShow(""));
        Assert.True(test.CanShow("AB" + Smile));
        Assert.False(test.CanShow("AZ"));
    }

    [Fact]
    public void Missing_characters_are_named_with_their_index()
    {
        var standard = Assert.Throws<ArgumentException>(() => Get("Helvetica").MeasureText("A\x0414", 10));
        Assert.StartsWith("Font Helvetica has no glyph for '\x0414' (U+0414) at index 1.", standard.Message);
        Assert.Contains("EmbedFont", standard.Message); // standard fonts advise embedding a font

        // The index counts UTF-16 code units, as string indexes do: the smile takes two.
        var embedded = Assert.Throws<ArgumentException>(() => Get("PdfLibTest-Regular.ttf").MeasureText(Smile + "Z", 10));
        Assert.StartsWith("Font PdfLibTest-Regular has no glyph for 'Z' (U+005A) at index 2.", embedded.Message);
        Assert.Equal("text", embedded.ParamName);
    }

    [Fact]
    public void Widths_and_kerning_of_missing_characters_throw()
    {
        Font helvetica = StandardFont.Helvetica;
        Assert.Throws<ArgumentException>(() => helvetica.GetWidth('\x0414'));
        Assert.Throws<ArgumentException>(() => helvetica.GetKerning('A', '\x0414'));
        Assert.Throws<ArgumentException>(() => Get("PdfLibTest-Regular.ttf").GetKerning('Z', 'A'));
    }

    [Fact]
    public void Half_a_surrogate_pair_is_refused()
    {
        var error = Assert.Throws<ArgumentException>(() => Get("PdfLibTest-Regular.ttf").GetWidth(Smile[0]));
        Assert.Contains("surrogate pair", error.Message);
    }

    // ---------------------------------------------------------------- drawing with the common type

    [Fact]
    public void Set_font_accepts_either_kind()
    {
        var document = new PdfDocument();
        Font standard = StandardFont.Helvetica;
        Font embedded = document.EmbedFont(File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTest-Regular.ttf")));

        string content = Text(document.AddPage().Content
            .BeginText().SetFont(standard, 12).ShowText("\xE9")
            .SetFont(embedded, 12).ShowText("AB").EndText());

        Assert.Contains("/F1 12 Tf\n(\\351) Tj", content); // é in WinAnsiEncoding
        Assert.Contains("/F2 12 Tf\n<00020003> Tj", content); // glyph IDs 2 and 3
    }

    [Fact]
    public void Set_font_refuses_null() =>
        Assert.Throws<ArgumentNullException>(() => new PdfDocument().AddPage().Content.SetFont((Font)null!, 12));
}
