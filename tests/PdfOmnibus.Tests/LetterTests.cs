using PdfOmnibus.Fonts;
using PdfOmnibus.Reading;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// <see cref="PdfPage.GetLetters"/>: each character with its origin, box, size and angle (ISO 32000-1, 9.4.4),
/// checked against layouts PdfOmnibus computed itself.
/// </summary>
public class LetterTests
{
    private const double Tolerance = 1e-6;

    private const string Paragraph = "Reading letters back: every glyph lands where the layout put it, line by line, "
        + "word by word, also when justified text stretches the spaces between them.";

    private static PdfPage Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray()).Pages[0];
    }

    public static TheoryData<TextAlignment, bool> Layouts() => new()
    {
        { TextAlignment.Left, false },
        { TextAlignment.Justify, false },
        { TextAlignment.Center, true },
        { TextAlignment.Justify, true },
    };

    [Theory]
    [MemberData(nameof(Layouts))]
    public void Letters_sit_where_the_layout_put_them(TextAlignment alignment, bool embedded)
    {
        var document = new PdfDocument();
        Font font = embedded
            ? document.EmbedFont(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf")))
            : StandardFontMetrics.For(StandardFont.Helvetica);
        var block = TextBlock.Create(Paragraph, new TextStyle(font, 11) { Alignment = alignment, Kerning = true }, 260);
        document.AddPage().Content.DrawText(block, 72, 700);

        var letters = Reopened(document).GetLetters();

        Assert.Equal(Paragraph.Replace(" ", "", StringComparison.Ordinal), string.Concat(letters.Select(l => l.Text)).Replace(" ", "", StringComparison.Ordinal));
        var lines = letters.Where(l => l.Text != " ").GroupBy(l => Math.Round(l.Y, 6)).ToList();
        Assert.Equal(block.Lines.Count, lines.Count);
        foreach (var (line, drawn) in block.Lines.Zip(lines))
        {
            Assert.Equal(700 - line.Baseline, drawn.Key, Tolerance);
            // Where the line starts, and where it ends: its natural width, plus the stretch justified lines give their spaces.
            int spaces = line.Text.TrimEnd().Count(c => c == ' ');
            Assert.Equal(72 + line.X, drawn.First().X, 1e-4);
            Assert.Equal(72 + line.X + line.Width + (spaces * line.WordSpacing), drawn.Last().X + drawn.Last().Width, 0.01);
        }
    }

    [Fact]
    public void Boxes_reach_from_the_descent_to_the_ascent()
    {
        var document = new PdfDocument();
        document.AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 10).MoveTextPosition(100, 200).ShowText("H").EndText();

        Letter letter = Assert.Single(document.Pages[0].GetLetters());

        // Helvetica's AFM: ascender 718, descender -207, H 722 wide.
        Assert.Equal((100.0, 200.0, 7.22, 10.0, 0.0), (letter.X, letter.Y, Math.Round(letter.Width, 9), letter.FontSize, letter.Angle));
        Assert.Equal((100.0, 200 - 2.07, 107.22, 200 + 7.18), (letter.Box.Left, Math.Round(letter.Box.Bottom, 9), Math.Round(letter.Box.Right, 9), Math.Round(letter.Box.Top, 9)));
    }

    [Fact]
    public void Turned_scaled_and_raised_text_turns_its_letters()
    {
        var document = new PdfDocument();
        document.AddPage().Content.Transform(2, 0, 0, 2, 0, 0).BeginText().SetFont(StandardFont.Courier, 10).SetTextRise(5)
            .SetTextMatrix(0, 1, -1, 0, 100, 100).ShowText("ab").EndText(); // running up the page

        var letters = document.Pages[0].GetLetters();

        // Courier is 600 units wide. Doubled: size 20, each glyph 12 long, the rise 10, along the turned baseline.
        Assert.Equal((90.0, 20.0, 12.0), (Math.Round(letters[0].Angle, 9), Math.Round(letters[0].FontSize, 9), Math.Round(letters[0].Width, 9)));
        Assert.Equal((200 - 10, 200.0), (Math.Round(letters[0].X, 9), Math.Round(letters[0].Y, 9)));
        Assert.Equal((200 - 10, 212.0), (Math.Round(letters[1].X, 9), Math.Round(letters[1].Y, 9)));
        Assert.Equal(12, letters[0].Box.Top - letters[0].Box.Bottom, 9);                 // the width, upright now
    }

    [Fact]
    public void Embedded_fonts_use_their_descriptors_metrics()
    {
        var document = new PdfDocument();
        PdfFont font = document.EmbedFont(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf")));
        document.AddPage().Content.BeginText().SetFont(font, 20).MoveTextPosition(50, 50).ShowText("x").EndText();

        Letter letter = Assert.Single(Reopened(document).GetLetters());

        Assert.Equal(50 + (font.Ascender * 20 / 1000), letter.Box.Top, 0.02);   // /Ascent is written in whole units
        Assert.Equal(50 + (font.Descender * 20 / 1000), letter.Box.Bottom, 0.02);
    }

    [Fact]
    public void Letters_of_other_producers_have_boxes_on_the_page()
    {
        PdfDocument word = PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", "producers", "word.pdf"));

        var letters = word.Pages.SelectMany(page => page.GetLetters()).Where(l => l.Text.Trim().Length > 0).ToList();

        Assert.True(letters.Count > 100);
        Assert.All(letters, l =>
        {
            Assert.InRange(l.Box.Left, 0, 595.3);
            Assert.InRange(l.Box.Top, 0, 841.9);
            Assert.True(l.Box.Top > l.Box.Bottom && l.Box.Right > l.Box.Left);
        });
        Assert.Equal("Reading", string.Concat(letters.Take(7).Select(l => l.Text)));
        Assert.True(letters.Take(7).Select(l => l.X).SequenceEqual(letters.Take(7).Select(l => l.X).Order())); // left to right
    }
}
