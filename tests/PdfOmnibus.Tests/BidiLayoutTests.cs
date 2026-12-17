using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Shaping.HarfBuzz;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// Mixed directions in practice: BidiParagraph's runs, right-to-left shaping with mirrored brackets,
/// and layout that reorders each line after wrapping (UAX #9, L1–L4).
/// </summary>
public sealed class BidiLayoutTests : IDisposable
{
    private const string Hebrew = "\x05E2\x05D1\x05E8\x05D9\x05EA"; // עברית
    private const string Shalom = "\x05E9\x05DC\x05D5\x05DD";       // שלום

    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");

    private readonly HarfBuzzShaper _harfBuzz = new();

    public void Dispose() => _harfBuzz.Dispose();

    private static IReadOnlyList<BidiRun> Runs(string text, TextDirection direction = TextDirection.Auto) =>
        BidiParagraph.Create(text, direction).GetVisualRuns(0, text.Length);

    private static string Text(ContentBuilder content) => Encoding.Latin1.GetString(content.ToArray());

    // ---------------------------------------------------------------- BidiParagraph

    [Fact]
    public void Right_to_left_words_in_left_to_right_text_form_their_own_run() =>
        Assert.Equal([new(0, 13, 0), new(13, 5, 1), new(18, 6, 0)], Runs($"The title is {Hebrew} today"));

    [Fact]
    public void A_paragraph_starting_right_to_left_runs_right_to_left()
    {
        var paragraph = BidiParagraph.Create($"{Shalom} world");

        Assert.Equal((1, TextDirection.RightToLeft), (paragraph.BaseLevel, paragraph.Direction));
        Assert.Equal([new(5, 5, 2), new(0, 5, 1)], paragraph.GetVisualRuns(0, 10)); // "world" is drawn first, at the left
    }

    [Fact]
    public void The_direction_can_be_set() =>
        Assert.Equal([new(0, 3, 2)], Runs("abc", TextDirection.RightToLeft)); // left-to-right letters, one level up

    [Fact]
    public void Numbers_run_left_to_right_inside_right_to_left_text() =>
        Assert.Equal([new(4, 4, 2), new(0, 4, 1)], Runs("\x0639\x0627\x0645 2026")); // عام 2026

    [Fact]
    public void Spaces_at_the_end_of_a_line_take_the_paragraph_direction() => // L1
        Assert.Equal([new(0, 4, 0), new(4, 3, 1), new(7, 2, 0)], Runs("abc \x05D0\x05D1\x05D2  "));

    [Fact]
    public void Both_halves_of_a_surrogate_pair_stay_in_one_run() =>
        Assert.Equal([new(0, 4, 1)], Runs("\x05D0" + char.ConvertFromUtf32(0x1F600) + "\x05D1"));

    [Fact]
    public void A_line_is_reordered_on_its_own() // L1 and L2 apply per line, after wrapping
    {
        var paragraph = BidiParagraph.Create($"{Shalom} abc {Hebrew}");
        Assert.Equal([new(5, 3, 2), new(0, 5, 1)], paragraph.GetVisualRuns(0, 8)); // just "שלום abc"
    }

    // ---------------------------------------------------------------- shaping right to left

    [Fact]
    public void Right_to_left_runs_come_back_reversed_with_mirrored_brackets()
    {
        IReadOnlyList<ShapedGlyph> glyphs = DefaultTextShaper.Instance.Shape(StandardFont.Helvetica, "(AB)", 0, 4,
            new ShapingOptions(Direction: TextDirection.RightToLeft));

        Assert.Equal([3, 2, 1, 0], glyphs.Select(g => g.Cluster));
        Assert.Equal([(int)'(', 'B', 'A', ')'], glyphs.Select(g => g.Glyph)); // the ")" is drawn as "(" and the other way round
    }

    [Fact]
    public void Direction_controls_need_no_glyph()
    {
        PdfFont font = new PdfDocument().EmbedFont(File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTest-Regular.ttf")));
        Assert.Equal([0, 2], DefaultTextShaper.Instance.Shape(font, "A\x200EB", 0, 3, default).Select(g => g.Cluster)); // LRM
    }

    // ---------------------------------------------------------------- layout

    [Fact]
    public void A_left_to_right_paragraph_draws_its_parenthesized_words_in_the_right_order()
    {
        // "(AB)" with the paragraph forced right to left: the brackets take the paragraph's direction,
        // the letters stay left to right inside them; each bracket is drawn with its mirror image.
        var style = new TextStyle(StandardFont.Helvetica, 10) { Direction = TextDirection.RightToLeft };
        TextLine line = TextBlock.Create("(AB)", style, 200).Lines[0];

        Assert.Equal([3, 1, 2, 0], line.Glyphs.Select(g => g.Cluster));
        Assert.Equal([(int)'(', 'A', 'B', ')'], line.Glyphs.Select(g => g.Glyph));
    }

    [Theory]
    [InlineData(TextAlignment.Start, 200 - 13.34)]  // right-to-left: start is the right edge
    [InlineData(TextAlignment.End, 0)]
    [InlineData(TextAlignment.Left, 0)]
    [InlineData(TextAlignment.Justify, 200 - 13.34)] // the last line aligns to the start
    public void Start_and_end_follow_the_paragraph_direction(TextAlignment alignment, double x)
    {
        var style = new TextStyle(StandardFont.Helvetica, 10) { Direction = TextDirection.RightToLeft, Alignment = alignment };
        Assert.Equal(x, TextBlock.Create("AB", style, 200).Lines[0].X, precision: 10);
    }

    [Fact]
    public void Each_paragraph_finds_its_own_direction()
    {
        var document = new PdfDocument();
        PdfFont hebrew = document.EmbedFont(File.ReadAllBytes(Path.Combine(Fonts, "shaping", "NotoSansHebrew-Regular.ttf")));
        TextBlock block = TextBlock.Create($"{Shalom}\n{Hebrew} {Shalom}", new TextStyle(hebrew, 12), 300);

        Assert.All(block.Lines, line => Assert.True(line.X > 0)); // right-aligned: both paragraphs start with Hebrew
        Assert.Equal([3, 2, 1, 0], block.Lines[0].Glyphs.Select(g => g.Cluster));
    }

    [Fact]
    public void Arabic_with_numbers_is_shaped_run_by_run_and_copies_in_reading_order()
    {
        var document = new PdfDocument { CompressContent = false };
        PdfFont arabic = document.EmbedFont(File.ReadAllBytes(Path.Combine(Fonts, "shaping", "NotoSansArabic-Regular.ttf")));
        const string Text = "\x0639\x0627\x0645 2026"; // عام 2026: "year 2026"
        TextBlock block = TextBlock.Create(Text, new TextStyle(arabic, 14) { Shaper = _harfBuzz }, 300);

        // The number first, left to right, then the Arabic word right to left: the line reads from the right.
        Assert.Equal([4, 5, 6, 7, 3, 2, 1, 0], block.Lines[0].Glyphs.Select(g => g.Cluster));

        document.AddPage().Content.DrawText(block, 72, 720);
        Assert.Contains("/Span << /ActualText <FEFF06390627064500200032003000320036> >> BDC", PdfAssert.SaveAndCheck(document));
    }
}
