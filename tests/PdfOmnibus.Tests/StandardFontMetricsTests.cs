using PdfOmnibus.Fonts;

namespace PdfOmnibus.Tests;

/// <summary>Standard font metrics from Adobe's Core 14 AFM files (ISO 32000-1, 9.6.2.2).</summary>
public class StandardFontMetricsTests
{
    private static readonly StandardFontMetrics Helvetica = StandardFontMetrics.For(StandardFont.Helvetica);

    // Every character WinAnsiEncoding can encode.
    private static IEnumerable<char> WinAnsiCharacters() =>
        Enumerable.Range(0, 0x10000).Select(i => (char)i).Where(c => WinAnsiEncoding.TryEncode(c, out _));

    public static TheoryData<StandardFont> AllFonts() => [.. Enum.GetValues<StandardFont>()];

    // The 12 fonts used with WinAnsiEncoding; Symbol and ZapfDingbats have their own encodings.
    public static TheoryData<StandardFont> LatinFonts() =>
        [.. Enum.GetValues<StandardFont>().Where(font => font is not (StandardFont.Symbol or StandardFont.ZapfDingbats))];

    // ---------------------------------------------------------------- widths match the AFM files

    [Theory]
    [InlineData(StandardFont.Helvetica, 'H', 722)]
    [InlineData(StandardFont.Helvetica, ' ', 278)]
    [InlineData(StandardFont.Helvetica, 'A', 667)]
    [InlineData(StandardFont.Helvetica, 'W', 944)]
    [InlineData(StandardFont.Helvetica, '\xE9', 556)]    // eacute, not in the AFM's own encoding (C -1)
    [InlineData(StandardFont.Helvetica, '\x20AC', 556)]  // Euro, WinAnsi 0x80
    [InlineData(StandardFont.Helvetica, '\x2019', 222)]  // quoteright, WinAnsi 0x92
    [InlineData(StandardFont.Helvetica, '\xA0', 278)]    // no-break space: WinAnsi 0xA0 is the "space" glyph
    [InlineData(StandardFont.TimesRoman, 'A', 722)]
    [InlineData(StandardFont.Courier, 'A', 600)]
    public void Width_matches_the_afm_file(StandardFont font, char c, double width) =>
        Assert.Equal(width, StandardFontMetrics.For(font).GetWidth(c));

    [Theory]
    [MemberData(nameof(LatinFonts))]
    public void Every_winansi_character_has_a_width_in_every_latin_font(StandardFont font)
    {
        StandardFontMetrics metrics = StandardFontMetrics.For(font);
        Assert.All(WinAnsiCharacters(), c => Assert.InRange(metrics.GetWidth(c), 1, 1100));
    }

    [Theory]
    [InlineData(StandardFont.Courier)]
    [InlineData(StandardFont.CourierBold)]
    [InlineData(StandardFont.CourierOblique)]
    [InlineData(StandardFont.CourierBoldOblique)]
    public void Courier_is_monospaced(StandardFont font)
    {
        StandardFontMetrics metrics = StandardFontMetrics.For(font);
        Assert.All(WinAnsiCharacters(), c => Assert.Equal(600, metrics.GetWidth(c)));
    }

    [Fact]
    public void Font_heights_match_the_afm_file()
    {
        Assert.Equal("Helvetica", Helvetica.FontName);
        Assert.Equal(718, Helvetica.Ascender);
        Assert.Equal(-207, Helvetica.Descender);
        Assert.Equal(718, Helvetica.CapHeight);
        Assert.Equal(523, Helvetica.XHeight);
    }

    [Theory]
    [MemberData(nameof(AllFonts))]
    public void Font_name_matches_the_pdf_base_font_name(StandardFont font) =>
        Assert.Equal(StandardFonts.PostScriptName(font), StandardFontMetrics.For(font).FontName);

    // ---------------------------------------------------------------- kerning

    [Theory]
    [InlineData(StandardFont.Helvetica, 'A', 'V', -70)]
    [InlineData(StandardFont.Helvetica, 'V', 'A', -80)]
    [InlineData(StandardFont.Helvetica, 'T', 'e', -120)]
    [InlineData(StandardFont.TimesRoman, 'A', 'V', -135)]
    [InlineData(StandardFont.Helvetica, 'x', 'x', 0)]
    [InlineData(StandardFont.Courier, 'A', 'V', 0)]
    public void Kerning_matches_the_afm_file(StandardFont font, char left, char right, double kerning) =>
        Assert.Equal(kerning, StandardFontMetrics.For(font).GetKerning(left, right));

    // ---------------------------------------------------------------- measuring

    [Fact]
    public void Measure_adds_widths_and_scales_by_size() =>
        Assert.Equal((722 + 556 + 222 + 222 + 556) * 12 / 1000.0, Helvetica.MeasureText("Hello", 12), precision: 10);

    [Fact]
    public void Measure_with_kerning_applies_the_pairs() =>
        Assert.Equal((667 + 667 - 70) * 10 / 1000.0, Helvetica.MeasureText("AV", 10, kerning: true), precision: 10);

    [Fact]
    public void Measure_of_empty_text_is_zero() =>
        Assert.Equal(0, Helvetica.MeasureText("", 12));

    [Fact]
    public void Characters_outside_winansi_throw()
    {
        var error = Assert.Throws<ArgumentException>(() => Helvetica.MeasureText("\x0414", 12)); // Cyrillic De
        Assert.Contains("U+0414", error.Message);
    }

    [Fact]
    public void Metrics_are_loaded_once() =>
        Assert.Same(StandardFontMetrics.For(StandardFont.TimesBold), StandardFontMetrics.For(StandardFont.TimesBold));

    // ---------------------------------------------------------------- license

    [Fact]
    public void Adobes_notice_ships_with_the_afm_files()
    {
        string[] resources = typeof(StandardFontMetrics).Assembly.GetManifestResourceNames();
        Assert.Contains("PdfOmnibus.Fonts.Afm.MustRead.html", resources);
        Assert.Equal(14, resources.Count(name => name.EndsWith(".afm", StringComparison.Ordinal)));
    }
}
