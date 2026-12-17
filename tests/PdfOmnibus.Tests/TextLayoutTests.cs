using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// Paragraph layout: wrapping, alignment, line and paragraph spacing, justification with Tw and TJ
/// (ISO 32000-1, 9.3.3, 9.4.3). Courier at 10 points makes every character 6 points wide (600 units),
/// so line widths are easy to check.
/// </summary>
public class TextLayoutTests
{
    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");

    private static readonly TextStyle Courier = new(StandardFont.Courier, 10);

    private static string Smile => char.ConvertFromUtf32(0x1F600);

    private static string[] Lines(TextBlock block) => [.. block.Lines.Select(line => line.Text)];

    private static string Text(ContentBuilder content) => Encoding.Latin1.GetString(content.ToArray());

    // ---------------------------------------------------------------- wrapping

    [Fact]
    public void Lines_take_as_many_words_as_fit()
    {
        TextBlock block = TextBlock.Create("aaa bbb ccc dd", Courier, width: 60);

        Assert.Equal(["aaa bbb", "ccc dd"], Lines(block)); // "aaa bbb ccc" would be 66 points
        Assert.Equal([42.0, 36.0], block.Lines.Select(line => line.Width));
        Assert.Equal([0, 8], block.Lines.Select(line => line.Start));
        Assert.Equal([false, true], block.Lines.Select(line => line.EndsParagraph));
    }

    [Fact]
    public void Spaces_at_the_end_of_a_line_take_no_room() =>
        Assert.Equal(["aaa bbb", "ccc"], Lines(TextBlock.Create("aaa bbb   ccc", Courier, width: 42)));

    [Fact]
    public void Line_separators_end_paragraphs()
    {
        TextBlock block = TextBlock.Create("one\ntwo\r\n\nthree\x2029four", Courier, width: 500);

        Assert.Equal(["one", "two", "", "three", "four"], Lines(block)); // the empty paragraph is an empty line
        Assert.All(block.Lines, line => Assert.True(line.EndsParagraph));
    }

    [Fact]
    public void A_word_wider_than_the_line_is_broken_between_characters() =>
        Assert.Equal(["abcdef", "ghijk", "next"], Lines(TextBlock.Create("abcdefghijk next", Courier, width: 36))); // 6 characters a line

    [Fact]
    public void A_broken_word_keeps_surrogate_pairs_whole()
    {
        var style = new TextStyle(EmbedTestFont(new PdfDocument()), 10); // the smile is 8 points wide
        Assert.Equal([Smile + Smile, Smile], Lines(TextBlock.Create(Smile + Smile + Smile, style, width: 17)));
    }

    [Fact]
    public void A_character_wider_than_the_line_still_gets_one() =>
        Assert.Equal(["a", "b"], Lines(TextBlock.Create("ab", Courier, width: 1)));

    [Fact]
    public void Lines_break_where_uax_14_allows() =>
        Assert.Equal(["a (b)", "cccc-", "dd"], Lines(TextBlock.Create("a (b) cccc-dd", Courier, width: 30))); // after a hyphen, never between "(" and "b"

    [Fact]
    public void Empty_text_has_no_lines() =>
        Assert.Equal((0, 0.0), (TextBlock.Create("", Courier, 100).Lines.Count, TextBlock.Create("", Courier, 100).Height));

    [Fact]
    public void Characters_the_font_lacks_throw_with_their_index()
    {
        var error = Assert.Throws<ArgumentException>(() => TextBlock.Create("abc \x0414", Courier, 100));
        Assert.StartsWith("Font Courier has no glyph for '\x0414' (U+0414) at index 4.", error.Message);
    }

    // ---------------------------------------------------------------- alignment

    [Theory]
    [InlineData(TextAlignment.Left, 0, 0, 0)]
    [InlineData(TextAlignment.Right, 18, 24, 0)]   // 60 - 42, 60 - 36
    [InlineData(TextAlignment.Center, 9, 12, 0)]
    [InlineData(TextAlignment.Justify, 0, 0, 18)]  // one space takes the 18 points left; the last line stays left-aligned
    public void Alignment_places_each_line(TextAlignment alignment, double first, double second, double wordSpacing)
    {
        TextBlock block = TextBlock.Create("aaa bbb ccc dd", Courier with { Alignment = alignment }, width: 60);

        Assert.Equal([first, second], block.Lines.Select(line => line.X));
        Assert.Equal([wordSpacing, 0], block.Lines.Select(line => line.WordSpacing));
    }

    [Fact]
    public void Justify_shares_the_room_between_all_spaces_of_a_line()
    {
        TextBlock block = TextBlock.Create("a b c dddddd", Courier with { Alignment = TextAlignment.Justify }, width: 40);

        Assert.Equal(["a b c", "dddddd"], Lines(block));
        Assert.Equal(5, block.Lines[0].WordSpacing, precision: 10); // (40 - 30) / 2 spaces
    }

    // ---------------------------------------------------------------- vertical spacing

    [Fact]
    public void Baselines_follow_the_line_height()
    {
        // Helvetica: ascender 718, descender -207, line height 1.156 em.
        TextBlock block = TextBlock.Create("a\nb\nc", new TextStyle(StandardFont.Helvetica, 10), 100);

        Assert.Equal([7.18, 18.74, 30.3], block.Lines.Select(line => Math.Round(line.Baseline, 10)));
        Assert.Equal(7.18 + 23.12 + 2.07, block.Height, precision: 10);
    }

    [Fact]
    public void Line_and_paragraph_spacing_add_room()
    {
        var style = new TextStyle(StandardFont.Helvetica, 10) { LineSpacing = 1.5, ParagraphSpacing = 6 };
        TextBlock block = TextBlock.Create("aaaa bbbb\ncccc", style, width: 30);

        Assert.Equal(["aaaa", "bbbb", "cccc"], Lines(block));
        Assert.Equal([7.18, 24.52, 47.86], block.Lines.Select(line => Math.Round(line.Baseline, 10))); // + 17.34, + 17.34 + 6
        Assert.Equal(47.86 + 2.07, block.Height, precision: 10);
    }

    [Fact]
    public void Kerning_makes_lines_narrower() // Helvetica: A and V are 667, the pair A V -70
    {
        var style = new TextStyle(StandardFont.Helvetica, 10);
        Assert.Equal(13.34, TextBlock.Create("AV", style, 100).Lines[0].Width, precision: 10);
        Assert.Equal(12.64, TextBlock.Create("AV", style with { Kerning = true }, 100).Lines[0].Width, precision: 10);
    }

    // ---------------------------------------------------------------- drawing

    [Fact]
    public void Standard_fonts_justify_with_word_spacing()
    {
        TextBlock block = TextBlock.Create("aaa bbb ccc dd", Courier with { Alignment = TextAlignment.Justify }, width: 60);
        string content = Text(new PdfDocument().AddPage().Content.DrawText(block, 72, 700));

        Assert.Equal(
            "q\nBT\n/F1 10 Tf\n1 0 0 1 72 693.71 Tm\n18 Tw\n(aaa bbb) Tj\n1 0 0 1 72 683.16 Tm\n0 Tw\n(ccc dd) Tj\nET\nQ\n",
            content); // Courier: ascender 629, line height 1.055 em
    }

    [Fact]
    public void Embedded_fonts_justify_with_tj_adjustments()
    {
        var document = new PdfDocument();
        var style = new TextStyle(EmbedTestFont(document), 10) { Alignment = TextAlignment.Justify };
        TextBlock block = TextBlock.Create("AB AB AB", style, width: 30); // AB = 11.5 points, space 2.5
        string content = Text(document.AddPage().Content.DrawText(block, 0, 100));

        Assert.Equal(["AB AB", "AB"], Lines(block));
        Assert.DoesNotContain("Tw", content);
        Assert.Contains("[<000200030001> -450 <00020003>] TJ", content); // 30 - 25.5 = 4.5 points = 450 thousandths of 10 points
        Assert.Contains("<00020003> Tj", content);
    }

    [Fact]
    public void Kerning_is_drawn_with_tj() =>
        Assert.Contains("[(A) 70 (V)] TJ", Text(new PdfDocument().AddPage().Content
            .DrawText(TextBlock.Create("AV", new TextStyle(StandardFont.Helvetica, 10) { Kerning = true }, 100), 0, 100)));

    [Fact]
    public void Drawing_restores_the_font_and_spacing()
    {
        ContentBuilder content = new PdfDocument().AddPage().Content;
        content.DrawText(TextBlock.Create("a", Courier, 100), 0, 100);
        Assert.Throws<InvalidOperationException>(() => content.BeginText().ShowText("b")); // no font selected outside the block
    }

    [Fact]
    public void A_layout_page_is_a_valid_file()
    {
        var document = new PdfDocument { CompressContent = false };
        var style = new TextStyle(EmbedTestFont(document), 12) { Alignment = TextAlignment.Justify, Kerning = true };
        document.AddPage().Content
            .DrawText(TextBlock.Create("Aa BA aB AB\nBa", style, 40), 72, 720)
            .DrawText(TextBlock.Create("Centered\ntext", new TextStyle(StandardFont.Helvetica, 12) { Alignment = TextAlignment.Center }, 200), 72, 600);

        PdfAssert.SaveAndCheck(document);
    }

    // ---------------------------------------------------------------- TJ

    [Fact]
    public void Adjustments_cut_the_text_and_add_up()
    {
        string content = Text(new PdfDocument().AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 10)
            .ShowTextWithAdjustments("AVATAR", [new(1, -70), new(3, -40), new(3, -30)])
            .ShowTextWithAdjustments("AB", [new(0, 50), new(2, -20)])
            .EndText());

        Assert.Contains("[(A) 70 (VA) 70 (TAR)] TJ", content);
        Assert.Contains("[-50 (AB) 20] TJ", content); // before the first character, and after the last
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(1)] // between the halves of the smile's surrogate pair
    public void Adjustments_must_fall_between_characters(int index)
    {
        ContentBuilder content = new PdfDocument().AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 10);
        Assert.Throws<ArgumentOutOfRangeException>(() => content.ShowTextWithAdjustments(Smile, [new(index, 10)]));
    }

    [Fact]
    public void A_missing_character_writes_nothing()
    {
        ContentBuilder content = new PdfDocument().AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 10);

        Assert.Throws<ArgumentException>(() => content.ShowTextWithAdjustments("ab\x0414", [new(1, -10)]));
        Assert.Equal("BT\n/F1 10 Tf\nET\n", Text(content.EndText()));
    }

    private static PdfFont EmbedTestFont(PdfDocument document) =>
        document.EmbedFont(File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTest-Regular.ttf")));
}
