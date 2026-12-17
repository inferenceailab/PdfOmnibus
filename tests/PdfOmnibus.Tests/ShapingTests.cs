using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// Pluggable shaping: the default shaper, ShowGlyphs (Tj, TJ and Ts from glyph positions, ToUnicode from
/// clusters) and layout through ITextShaper. The test font's glyphs: 1 space, 2 A (600), 3 B (550),
/// 4 a (500), 5 acute (300), 7 smile (800); kerning A·a −40.
/// </summary>
public class ShapingTests
{
    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");

    private static string Smile => char.ConvertFromUtf32(0x1F600);

    private static PdfFont Embed(PdfDocument document) =>
        document.EmbedFont(File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTest-Regular.ttf")));

    private static string Text(ContentBuilder content) => Encoding.Latin1.GetString(content.ToArray());

    // ---------------------------------------------------------------- the default shaper

    [Fact]
    public void Default_shaper_gives_one_glyph_per_character()
    {
        PdfFont font = Embed(new PdfDocument());
        string text = "AB" + Smile + "a";

        Assert.Equal(
            [new(2, 0, 600), new(3, 1, 550), new(7, 2, 800), new(4, 4, 500)], // the smile takes two UTF-16 units
            DefaultTextShaper.Instance.Shape(font, text, 0, text.Length, default));
    }

    [Fact]
    public void Kerning_goes_into_the_advance_of_the_glyph_before()
    {
        Assert.Equal([new(2, 0, 560), new(4, 1, 500)], // A·a −40
            DefaultTextShaper.Instance.Shape(Embed(new PdfDocument()), "Aa", 0, 2, new ShapingOptions(Kerning: true)));
        Assert.Equal([new('A', 0, 597), new('V', 1, 667)], // Helvetica: codes, not glyph IDs; A·V −70
            DefaultTextShaper.Instance.Shape(StandardFont.Helvetica, "AV", 0, 2, new ShapingOptions(Kerning: true)));
    }

    [Fact]
    public void Clusters_index_into_the_whole_text() =>
        Assert.Equal([2, 3], DefaultTextShaper.Instance.Shape(Embed(new PdfDocument()), "xxAByy", 2, 2, default).Select(g => g.Cluster));

    [Fact]
    public void Missing_characters_are_named_with_their_index_in_the_whole_text()
    {
        var error = Assert.Throws<ArgumentException>(() => DefaultTextShaper.Instance.Shape(Embed(new PdfDocument()), "xxAZ", 2, 2, default));
        Assert.StartsWith("Font PdfLibTest-Regular has no glyph for 'Z' (U+005A) at index 3.", error.Message);
    }

    // ---------------------------------------------------------------- ShowGlyphs

    [Fact]
    public void Glyphs_at_their_own_widths_are_shown_with_tj()
    {
        var document = new PdfDocument();
        PdfFont font = Embed(document);
        string content = Text(document.AddPage().Content.BeginText().SetFont(font, 10)
            .ShowGlyphs("AB", DefaultTextShaper.Instance.Shape(font, "AB", 0, 2, default)).EndText());

        Assert.Contains("<00020003> Tj", content);
    }

    [Fact]
    public void Other_advances_become_tj_numbers()
    {
        string content = Text(new PdfDocument().AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 10)
            .ShowGlyphs("AVA", [new('A', 0, 597), new('V', 1, 667 + 100), new('A', 2, 667 - 20)]).EndText());

        Assert.Contains("[(A) 70 (V) -100 (A) 20] TJ", content); // the last number moves whatever comes next
    }

    [Fact]
    public void Offsets_move_a_glyph_without_moving_the_pen()
    {
        // An acute placed over the A: drawn 450 units back and 200 up, advancing nothing.
        var document = new PdfDocument();
        PdfFont font = Embed(document);
        string content = Text(document.AddPage().Content.BeginText().SetFont(font, 10).SetTextRise(3)
            .ShowGlyphs("A\x0301", [new(2, 0, 600), new(5, 0, 0, OffsetX: -450, OffsetY: 200)])
            .ShowText("B").EndText());

        // The A; 2 points higher, the acute 450 units back (at 150; the viewer moves on by its width
        // 300, to 450), then 150 on to the pen at 600; back to the rise the page set. The acute stands
        // for no text of its own, so the pair is marked with the text it shows (A, combining acute).
        Assert.Contains(
            "/Span << /ActualText <FEFF00410301> >> BDC\n[<0002>] TJ\n5 Ts\n[450 <0005> -150] TJ\n3 Ts\nEMC\n<0003> Tj",
            content);
    }

    [Fact]
    public void Glyphs_out_of_logical_order_are_marked_with_their_text()
    {
        // Right-to-left: drawn left to right, the last character comes first.
        var document = new PdfDocument();
        PdfFont font = Embed(document);
        string content = Text(document.AddPage().Content.BeginText().SetFont(font, 10)
            .ShowGlyphs("AB", [new(3, 1, 550), new(2, 0, 600)]).EndText());

        Assert.Contains("/Span << /ActualText (AB) >> BDC\n<00030002> Tj\nEMC\n", content);
    }

    [Fact]
    public void A_glyph_mapped_to_other_text_is_marked_with_its_text()
    {
        var document = new PdfDocument();
        PdfFont font = Embed(document);
        string content = Text(document.AddPage().Content.BeginText().SetFont(font, 10)
            .ShowGlyphs("A", [new(2, 0, 600)])
            .ShowGlyphs("B", [new(2, 0, 600)]) // the A glyph standing for "B": the map already says "A"
            .EndText());

        Assert.Contains("<0002> Tj\n/Span << /ActualText (B) >> BDC\n<0002> Tj\nEMC\n", content);
    }

    [Fact]
    public void Text_the_map_gives_back_needs_no_marking()
    {
        var document = new PdfDocument();
        PdfFont font = Embed(document);
        string content = Text(document.AddPage().Content.BeginText().SetFont(font, 10)
            .ShowGlyphs("ABa", [new(7, 0, 800), new(4, 2, 500)]) // a ligature: one glyph, two letters, in order
            .EndText());

        Assert.DoesNotContain("ActualText", content);
    }

    [Fact]
    public void A_ligature_copies_as_the_letters_it_joins()
    {
        var document = new PdfDocument { CompressContent = false };
        PdfFont font = Embed(document);
        document.AddPage().Content.BeginText().SetFont(font, 10)
            .ShowGlyphs("ABa", [new(7, 0, 800), new(4, 2, 500)]) // glyph 7 stands for "AB"
            .EndText();

        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Contains("<0007> <00410042>", pdf);
        Assert.Contains("<0004> <0061>", pdf);
    }

    [Fact]
    public void Second_glyphs_of_a_cluster_copy_as_nothing()
    {
        var document = new PdfDocument { CompressContent = false };
        PdfFont font = Embed(document);
        document.AddPage().Content.BeginText().SetFont(font, 10)
            .ShowGlyphs("A\x0301", [new(2, 0, 600), new(5, 0, 0, OffsetX: -450, OffsetY: 200)])
            .EndText();

        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Contains("<0002> <00410301>", pdf); // the letter takes the whole cluster
        Assert.DoesNotContain("<0005> <", pdf);     // the accent glyph is in the subset but copies as nothing
    }

    [Theory]
    [InlineData(2)]  // cluster past the end of "AB"
    [InlineData(-1)]
    public void Clusters_outside_the_text_are_refused(int cluster)
    {
        ContentBuilder content = new PdfDocument().AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 10);
        Assert.Throws<ArgumentException>(() => content.ShowGlyphs("AB", [new('A', cluster, 667)]));
        Assert.Equal("BT\n/F1 10 Tf\nET\n", Text(content.EndText()));
    }

    [Fact]
    public void Glyphs_the_font_lacks_are_refused()
    {
        var document = new PdfDocument();
        ContentBuilder content = document.AddPage().Content.BeginText().SetFont(Embed(document), 10);
        Assert.Throws<ArgumentOutOfRangeException>(() => content.ShowGlyphs("A", [new(8, 0, 600)])); // the font has 8 glyphs
        Assert.Throws<ArgumentOutOfRangeException>(() => content.SetFont(StandardFont.Helvetica, 10).ShowGlyphs("A", [new(1, 0, 600)])); // code 1 is unused
    }

    // ---------------------------------------------------------------- layout through the interface

    /// <summary>Doubles every advance: lines must wrap earlier and be drawn with the wider positions.</summary>
    private sealed class WideShaper : ITextShaper
    {
        public IReadOnlyList<ShapedGlyph> Shape(Font font, string text, int start, int length, ShapingOptions options) =>
            [.. DefaultTextShaper.Instance.Shape(font, text, start, length, options).Select(g => g with { Advance = g.Advance * 2 })];
    }

    [Fact]
    public void Layout_measures_and_draws_with_the_styles_shaper()
    {
        var style = new TextStyle(StandardFont.Courier, 10) { Shaper = new WideShaper() };
        TextBlock block = TextBlock.Create("aaa bbb", style, width: 60); // 42 points normally, 84 doubled

        Assert.Equal(["aaa", "bbb"], block.Lines.Select(line => line.Text));
        Assert.Equal([36.0, 36.0], block.Lines.Select(line => line.Width));
        Assert.Equal([0, 1, 2], block.Lines[1].Glyphs.Select(g => g.Cluster)); // clusters index into the line

        string content = Text(new PdfDocument().AddPage().Content.DrawText(block, 0, 100));
        Assert.Contains("[(a) -600 (a) -600 (a) -600] TJ", content);
    }

    /// <summary>Turns "AB" into the smile glyph: a stand-in for a real ligature.</summary>
    private sealed class LigatureShaper : ITextShaper
    {
        public IReadOnlyList<ShapedGlyph> Shape(Font font, string text, int start, int length, ShapingOptions options)
        {
            var glyphs = new List<ShapedGlyph>();
            for (int i = start; i < start + length; i++)
            {
                glyphs.Add(text.AsSpan(i).StartsWith("AB") && i + 1 < start + length
                    ? new ShapedGlyph(7, i++, 800)
                    : DefaultTextShaper.Instance.Shape(font, text, i, 1, options)[0]);
            }

            return glyphs;
        }
    }

    [Fact]
    public void A_laid_out_ligature_is_drawn_and_copies_correctly()
    {
        var document = new PdfDocument { CompressContent = false };
        var style = new TextStyle(Embed(document), 10) { Shaper = new LigatureShaper() };
        TextBlock block = TextBlock.Create("AB a", style, width: 100);
        document.AddPage().Content.DrawText(block, 0, 100);

        Assert.Equal(15.5, block.Lines[0].Width, precision: 10); // 800 + 250 + 500
        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Contains("<000700010004> Tj", pdf);
        Assert.Contains("<0007> <00410042>", pdf);
    }
}
