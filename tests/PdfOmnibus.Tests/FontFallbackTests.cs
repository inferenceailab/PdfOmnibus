using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// Font fallback: characters the style's font lacks come from its fallback fonts, in runs of one font,
/// drawn with a font switch inside the line. The test font has A, B, a, space and a few others; Helvetica
/// has all of Latin-1 but no Cyrillic; Noto Sans has no Hebrew.
/// </summary>
public class FontFallbackTests
{
    private const string Shalom = "\x05E9\x05DC\x05D5\x05DD"; // שלום

    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");

    private static readonly Font Helvetica = StandardFont.Helvetica;

    private static PdfFont Embed(PdfDocument document, string file) =>
        document.EmbedFont(File.ReadAllBytes(Path.Combine(Fonts, file)));

    private static (Font Font, int Start, int Length)[] Runs(TextLine line) =>
        [.. line.Runs.Select(run => (run.Font, run.Start, run.Length))];

    private static string Text(ContentBuilder content) => Encoding.Latin1.GetString(content.ToArray());

    [Fact]
    public void Characters_the_font_lacks_come_from_a_fallback()
    {
        PdfFont test = Embed(new PdfDocument(), "PdfLibTest-Regular.ttf");
        TextLine line = TextBlock.Create("AZ", new TextStyle(test, 10) { Fallbacks = [Helvetica] }, 100).Lines[0];

        Assert.Equal([(test, 0, 1), (Helvetica, 1, 1)], Runs(line));
        Assert.Equal(6 + 6.11, line.Width, precision: 10); // A 600 in the test font, Z 611 in Helvetica
    }

    [Fact]
    public void Spaces_and_punctuation_stay_with_the_text_before_them()
    {
        PdfFont test = Embed(new PdfDocument(), "PdfLibTest-Regular.ttf");
        var style = new TextStyle(test, 10) { Fallbacks = [Helvetica] };

        Assert.Equal([(test, 0, 2), (Helvetica, 2, 1)], Runs(TextBlock.Create("A Z", style, 100).Lines[0]));
        Assert.Equal([(Helvetica, 0, 2), (test, 2, 1)], Runs(TextBlock.Create("Z A", style, 100).Lines[0])); // letters go back to the main font
    }

    [Fact]
    public void A_letter_and_its_combining_mark_take_one_font()
    {
        var document = new PdfDocument();
        PdfFont test = Embed(document, "PdfLibTest-Regular.ttf");  // has a, but no combining acute
        PdfFont noto = Embed(document, "noto/NotoSans-Regular.ttf"); // has both
        TextLine line = TextBlock.Create("Ba\x0301", new TextStyle(test, 10) { Fallbacks = [noto] }, 100).Lines[0];

        Assert.Equal([(test, 0, 1), (noto, 1, 2)], Runs(line));
    }

    [Fact]
    public void Without_a_font_for_it_a_character_is_reported()
    {
        PdfFont test = Embed(new PdfDocument(), "PdfLibTest-Regular.ttf");
        var error = Assert.Throws<ArgumentException>(() =>
            TextBlock.Create("A\x0414", new TextStyle(test, 10) { Fallbacks = [Helvetica] }, 100));
        Assert.Contains("(U+0414) at index 1", error.Message);
    }

    [Fact]
    public void A_line_switches_fonts_between_its_runs()
    {
        var document = new PdfDocument();
        PdfFont test = Embed(document, "PdfLibTest-Regular.ttf");
        TextBlock block = TextBlock.Create("AZ\nZ", new TextStyle(test, 10) { Fallbacks = [Helvetica] }, 100);
        string content = Text(document.AddPage().Content.DrawText(block, 0, 100));

        // Baselines 8 and 18 points below the top (ascender 800, line height 1 em); F2 stays for the next line.
        Assert.Contains("/F1 10 Tf\n1 0 0 1 0 92 Tm\n<0002> Tj\n/F2 10 Tf\n(Z) Tj\n1 0 0 1 0 82 Tm\n(Z) Tj\n", content);
    }

    [Fact]
    public void A_word_in_another_script_is_set_in_its_font_and_direction()
    {
        var document = new PdfDocument { CompressContent = false };
        PdfFont latin = Embed(document, "noto/NotoSans-Regular.ttf");
        PdfFont hebrew = Embed(document, "shaping/NotoSansHebrew-Regular.ttf");
        string text = $"The word {Shalom} means peace.";
        TextLine line = TextBlock.Create(text, new TextStyle(latin, 12) { Fallbacks = [hebrew] }, 400).Lines[0];

        Assert.Equal([(latin, 0, 9), (hebrew, 9, 4), (latin, 13, 13)], Runs(line));
        Assert.Equal([12, 11, 10, 9], line.Runs[1].Glyphs.Select(g => g.Cluster)); // the Hebrew word, right to left

        document.AddPage().Content.DrawText(TextBlock.Create(text, new TextStyle(latin, 12) { Fallbacks = [hebrew] }, 400), 72, 720);
        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Contains("/Span << /ActualText <FEFF0054006800650020", pdf); // the whole line, in reading order
    }
}
