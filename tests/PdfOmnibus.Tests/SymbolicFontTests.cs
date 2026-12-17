using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>Symbol and ZapfDingbats with their built-in encodings (ISO 32000-1, 9.6.2.2, Annex D.5, D.6).</summary>
public class SymbolicFontTests
{
    private static ContentBuilder NewContent() => new PdfDocument().AddPage().Content;

    private static string Text(ContentBuilder content) => Encoding.Latin1.GetString(content.ToArray());

    // Codes and widths below are the AFM files' "C" and "WX" values.
    [Theory]
    [InlineData(StandardFont.Symbol, "\x03B1\x03B2\x03B3", new byte[] { 97, 98, 103 })]      // alpha beta gamma
    [InlineData(StandardFont.Symbol, "\x03A9\x2126", new byte[] { 87, 87 })]                 // Greek Omega and the Ohm sign: one glyph
    [InlineData(StandardFont.Symbol, "\x2200\x221E\x2211 1", new byte[] { 34, 165, 229, 32, 49 })] // universal, infinity, summation, space, one
    [InlineData(StandardFont.ZapfDingbats, "\x2701\x2713\x2714\x2708\x260E\x2764", new byte[] { 33, 51, 52, 40, 37, 164 })]
    public void Characters_map_to_the_built_in_codes(StandardFont font, string text, byte[] codes) =>
        Assert.Equal(codes, StandardFontEncoding.Encode(font, text));

    [Theory]
    [InlineData(StandardFont.Symbol, "A")]      // a Latin A is not in Symbol; Greek Alpha (U+0391) is
    [InlineData(StandardFont.ZapfDingbats, "x")]
    public void Characters_the_font_lacks_throw(StandardFont font, string text)
    {
        var error = Assert.Throws<ArgumentException>(() => StandardFontEncoding.Encode(font, text));
        Assert.Contains($"is not in the {font} font", error.Message);
    }

    [Fact]
    public void Every_glyph_in_both_fonts_is_reachable_from_unicode()
    {
        foreach (StandardFont font in new[] { StandardFont.Symbol, StandardFont.ZapfDingbats })
        {
            var reachable = Enumerable.Range(0, 0x10000).Select(c => (char)c)
                .Where(c => StandardFontEncoding.TryEncode(font, c, out _))
                .Select(c => StandardFontEncoding.Encode(font, c.ToString())[0])
                .ToHashSet();
            Assert.Equal(StandardFontMetrics.For(font).Afm.Codes.Count, reachable.Count);
        }
    }

    [Fact]
    public void Font_dictionaries_have_no_encoding_entry()
    {
        Assert.Null(StandardFonts.CreateDictionary(StandardFont.Symbol)["Encoding"]);
        Assert.Null(StandardFonts.CreateDictionary(StandardFont.ZapfDingbats)["Encoding"]);
        Assert.Equal(new PdfName("WinAnsiEncoding"), StandardFonts.CreateDictionary(StandardFont.Helvetica)["Encoding"]);
        Assert.Equal(new PdfName("Symbol"), StandardFonts.CreateDictionary(StandardFont.Symbol)["BaseFont"]);
    }

    [Fact]
    public void Widths_come_from_the_afm_files()
    {
        StandardFontMetrics symbol = StandardFontMetrics.For(StandardFont.Symbol);
        StandardFontMetrics dingbats = StandardFontMetrics.For(StandardFont.ZapfDingbats);

        Assert.Equal(631, symbol.GetWidth('\x03B1'));
        Assert.Equal(768, symbol.GetWidth('\x2126'));
        Assert.Equal(755, dingbats.GetWidth('\x2713'));
        Assert.Equal((631 + 549) * 10 / 1000.0, symbol.MeasureText("\x03B1\x03B2", 10), precision: 10);
        Assert.Throws<ArgumentException>(() => symbol.GetWidth('A'));
    }

    [Fact]
    public void Show_text_writes_the_built_in_codes()
    {
        string content = Text(NewContent()
            .BeginText().SetFont(StandardFont.Symbol, 12).ShowText("\x03B1\x03B2\x03B3")
            .SetFont(StandardFont.ZapfDingbats, 12).ShowText("\x2713").EndText());

        Assert.Contains("(abg) Tj", content);
        Assert.Contains("(3) Tj", content);
    }

    [Fact]
    public void Restoring_the_state_brings_back_the_latin_encoding()
    {
        string content = Text(NewContent()
            .SetFont(StandardFont.Helvetica, 12)
            .SaveState().SetFont(StandardFont.Symbol, 12).RestoreState()
            .BeginText().ShowText("\xE9").EndText());

        Assert.Contains("(\\351) Tj", content); // é in WinAnsiEncoding, not an error from Symbol
    }

    [Fact]
    public void Symbolic_fonts_save_as_a_valid_file()
    {
        var document = new PdfDocument { CompressContent = false };
        document.AddPage().Content
            .BeginText().SetFont(StandardFont.Symbol, 14).MoveTextPosition(72, 700).ShowText("\x03A3 \x03B1 \x2264 \x221E")
            .SetFont(StandardFont.ZapfDingbats, 14).MoveTextPosition(0, -20).ShowText("\x2713 \x2708").EndText();

        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Contains("<< /Type /Font /Subtype /Type1 /BaseFont /Symbol >>", pdf);
        Assert.Contains("<< /Type /Font /Subtype /Type1 /BaseFont /ZapfDingbats >>", pdf);
    }
}
