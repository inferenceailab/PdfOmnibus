using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Shaping.HarfBuzz;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// The optional HarfBuzz shaper (PdfOmnibus.Shaping.HarfBuzz) with Noto Sans, Noto Sans Arabic and Noto Sans
/// Devanagari: ligatures, kerning from GPOS, Arabic joining right to left, Devanagari reordering and
/// conjuncts, and text that still copies correctly (ISO 32000-1, 9.10, 14.9.4).
/// </summary>
public sealed class HarfBuzzShaperTests : IDisposable
{
    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");

    private readonly HarfBuzzShaper _shaper = new();
    private readonly PdfDocument _document = new() { CompressContent = false };

    public void Dispose() => _shaper.Dispose();

    private PdfFont Latin => Font("noto/NotoSans-Regular.ttf");

    private PdfFont Arabic => Font("shaping/NotoSansArabic-Regular.ttf");

    private PdfFont Devanagari => Font("shaping/NotoSansDevanagari-Regular.ttf");

    private PdfFont Font(string file) => _document.EmbedFont(File.ReadAllBytes(Path.Combine(Fonts, file)));

    private IReadOnlyList<ShapedGlyph> Shape(Fonts.Font font, string text, bool kerning = false) =>
        _shaper.Shape(font, text, 0, text.Length, new ShapingOptions(kerning));

    private static IReadOnlyList<ShapedGlyph> Plain(Fonts.Font font, string text) =>
        DefaultTextShaper.Instance.Shape(font, text, 0, text.Length, default);

    // ---------------------------------------------------------------- Latin

    [Fact]
    public void Ligatures_replace_letters_with_one_glyph()
    {
        IReadOnlyList<ShapedGlyph> office = Shape(Latin, "office");

        Assert.Equal([0, 1, 4, 5], office.Select(g => g.Cluster)); // o, the "ffi" ligature, c, e
        Assert.DoesNotContain(office[1].Glyph, Plain(Latin, "office").Select(g => g.Glyph));
    }

    [Fact]
    public void Kerning_comes_from_gpos_when_asked_for()
    {
        Assert.Equal(639, Shape(Latin, "AV")[0].Advance, precision: 6);
        Assert.Equal(599, Shape(Latin, "AV", kerning: true)[0].Advance, precision: 6); // Noto Sans kerns A·V by −40
    }

    [Fact]
    public void A_letter_and_its_combining_mark_become_one_glyph() =>
        Assert.Single(Shape(Latin, "e\x0301")); // the font has é, so HarfBuzz composes it

    // ---------------------------------------------------------------- Arabic

    [Fact]
    public void Arabic_joins_and_comes_back_right_to_left()
    {
        const string Salam = "\x0633\x0644\x0627\x0645"; // سلام: seen, lam, alef, meem
        IReadOnlyList<ShapedGlyph> glyphs = Shape(Arabic, Salam);

        Assert.Equal([3, 2, 1, 0], glyphs.Select(g => g.Cluster)); // drawn left to right: meem first
        Assert.NotEqual(Plain(Arabic, "\x0633")[0].Glyph, glyphs[^1].Glyph); // seen in its initial form, not alone
    }

    // ---------------------------------------------------------------- Devanagari

    [Fact]
    public void A_vowel_sign_is_drawn_before_its_consonant()
    {
        IReadOnlyList<ShapedGlyph> ki = Shape(Devanagari, "\x0915\x093F"); // कि: ka, then the vowel sign i

        Assert.Equal([0, 0], ki.Select(g => g.Cluster)); // one cluster
        Assert.NotEqual(Plain(Devanagari, "\x0915")[0].Glyph, ki[0].Glyph); // the vowel sign comes first
        Assert.Equal(Plain(Devanagari, "\x0915")[0].Glyph, ki[1].Glyph);
    }

    [Fact]
    public void A_conjunct_is_one_glyph() =>
        Assert.Single(Shape(Devanagari, "\x0915\x094D\x0937")); // क्ष: ka, virama, ssa

    // ---------------------------------------------------------------- the rest of the contract

    [Fact]
    public void Missing_characters_are_named_with_their_index()
    {
        var error = Assert.Throws<ArgumentException>(() => _shaper.Shape(Devanagari, "\x0915Z", 0, 2, default));
        Assert.StartsWith("Font NotoSansDevanagari-Regular has no glyph for 'Z' (U+005A) at index 1.", error.Message);
    }

    [Fact]
    public void Clusters_index_into_the_whole_text() =>
        Assert.Equal([3, 4], _shaper.Shape(Latin, "abcAB", 3, 2, default).Select(g => g.Cluster));

    [Fact]
    public void Standard_fonts_go_to_the_default_shaper() =>
        Assert.Equal(Plain(StandardFontMetrics.For(StandardFont.Helvetica), "fi"), Shape(StandardFont.Helvetica, "fi"));

    // HarfBuzz must own its copy of the font file: a blob over a managed array moved by the garbage
    // collector made the next shaping call crash the process (found by the Shaping sample).
    [Fact]
    public void Shaping_still_works_after_a_garbage_collection()
    {
        Shape(Latin, "office");
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.Equal(4, Shape(Latin, "office").Count);
    }

    [Fact]
    public void A_disposed_shaper_refuses_work()
    {
        var shaper = new HarfBuzzShaper();
        shaper.Shape(Latin, "a", 0, 1, default);
        shaper.Dispose();
        Assert.Throws<ObjectDisposedException>(() => shaper.Shape(Latin, "a", 0, 1, default));
    }

    // ---------------------------------------------------------------- fonts with CFF outlines

    [Theory]
    [InlineData("PdfLibTestCff-Regular.otf")]
    [InlineData("PdfLibTestCid-Regular.otf")]
    public void Cff_fonts_shape_to_their_glyph_ids_and_widths(string file)
    {
        PdfFont font = Font(file);
        IReadOnlyList<ShapedGlyph> shaped = Shape(font, "AaB 😀", kerning: true);

        Assert.Equal([2, 4, 3, 1, 5], shaped.Select(g => g.Glyph));
        Assert.Equal(Plain(font, "AaB 😀").Select(g => g.Glyph), shaped.Select(g => g.Glyph));
        // The kern table moves a 40 units closer to A; HarfBuzz splits that between A's advance and a's offset.
        Assert.Equal(600 - 40, shaped[0].Advance + shaped[1].OffsetX, 3);
        Assert.Equal(600 + 500 - 40, shaped[0].Advance + shaped[1].Advance, 3);
    }

    [Fact]
    public void Shaped_cff_text_is_drawn_and_copies_correctly()
    {
        PdfFont font = Font("PdfLibTestCid-Regular.otf");
        _document.AddPage().Content.DrawText(TextBlock.Create("AB aBA 😀", new TextStyle(font, 12) { Shaper = _shaper }, 300), 72, 760);
        string pdf = PdfAssert.SaveAndCheck(_document);

        Assert.Contains("/CIDFontType0", pdf);
        Assert.Equal("AB aBA 😀", PdfDocument.Open(Encoding.Latin1.GetBytes(pdf)).Pages[0].ExtractText().Trim());
    }

    // ---------------------------------------------------------------- in a document

    [Fact]
    public void Shaped_text_is_drawn_and_copies_correctly()
    {
        ContentBuilder content = _document.AddPage().Content;
        content.DrawText(TextBlock.Create("office", new TextStyle(Latin, 12) { Shaper = _shaper }, 300), 72, 760);
        content.DrawText(TextBlock.Create("\x0633\x0644\x0627\x0645",
            new TextStyle(Arabic, 12) { Shaper = _shaper, Alignment = TextAlignment.Right }, 300), 72, 720);
        content.DrawText(TextBlock.Create("\x0915\x093F", new TextStyle(Devanagari, 12) { Shaper = _shaper }, 300), 72, 680);

        string pdf = PdfAssert.SaveAndCheck(_document);

        // The ligature's glyph copies as the three letters it joins, through ToUnicode alone.
        Assert.Contains("<0678> <006600660069>", pdf); // glyph 1656: "ffi"
        Assert.DoesNotContain("/ActualText (office)", pdf);

        // Right-to-left and reordered glyphs carry the text in reading order.
        Assert.Contains("/Span << /ActualText <FEFF0633064406270645> >> BDC", pdf);
        Assert.Contains("/Span << /ActualText <FEFF0915093F> >> BDC", pdf);
    }
}
