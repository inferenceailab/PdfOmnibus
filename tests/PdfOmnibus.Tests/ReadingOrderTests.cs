using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// <see cref="PdfPage.ExtractText"/> and <see cref="PdfPage.GetWords"/>: words, lines and a reading order that
/// doesn't depend on the order content draws text in.
/// </summary>
public class ReadingOrderTests
{
    private static string Fixture(string file, int page) =>
        PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", "producers", file)).Pages[page].ExtractText();

    [Theory]
    [InlineData("chromium.pdf", "Reading real ﬁles\nA small document for testing how PdfLib reads PDF ﬁles from other producers: a heading,\n"
        + "a paragraph with a link, a table, an image and a second page.\nProducer Text\nCafé Ωμεγα\n")]
    [InlineData("word.pdf", "Reading real files\nA small document for testing how PdfLib reads PDF files from other producers: a heading, a\n"
        + "paragraph with a link, a table, an image and a second page.\nProducer Text\nCafé Ωμεγα\n")]
    [InlineData("libreoffice.pdf", "Reading real files\nA small document for testing how PdfLib reads PDF files from other producers: a\n"
        + "heading, a paragraph with a link, a table, an image and a second page.\nProducer Text\nCafé Ωμεγα\n")]
    public void Documents_of_other_producers_read_in_order(string file, string text)
    {
        Assert.Equal(text, Fixture(file, 0));
        Assert.Equal("Second page.\n", Fixture(file, 1));
    }

    private static string Column(int number) => string.Join(' ', Enumerable.Range(1, 40).Select(word => $"c{number}w{word}"));

    [Fact]
    public void Columns_read_one_after_the_other_whatever_order_they_were_drawn_in()
    {
        var style = new TextStyle(StandardFontMetrics.For(StandardFont.Helvetica), 10);
        TextBlock left = TextBlock.Create(Column(1), style, 200), right = TextBlock.Create(Column(2), style, 200);
        var document = new PdfDocument();
        // The footer first, then the right column, the title, and the left column last.
        document.AddPage().Content
            .BeginText().SetFont(StandardFont.Helvetica, 10).MoveTextPosition(72, 60).ShowText("Footer across the page").EndText()
            .DrawText(right, 330, 700)
            .BeginText().SetFont(StandardFont.HelveticaBold, 16).MoveTextPosition(72, 730).ShowText("A title over both columns").EndText()
            .DrawText(left, 72, 700);

        string[] lines = document.Pages[0].ExtractText().TrimEnd('\n').Split('\n');

        Assert.Equal("A title over both columns", lines[0]);
        Assert.Equal(left.Lines.Select(l => l.Text.TrimEnd()), lines.Skip(1).Take(left.Lines.Count));
        Assert.Equal(right.Lines.Select(l => l.Text.TrimEnd()), lines.Skip(1 + left.Lines.Count).Take(right.Lines.Count));
        Assert.Equal("Footer across the page", lines[^1]);
    }

    [Fact]
    public void A_table_drawn_column_by_column_reads_row_by_row()
    {
        var document = new PdfDocument();
        ContentBuilder content = document.AddPage().Content;
        string[,] cells = { { "Name", "Size", "Kind" }, { "a.pdf", "12 KB", "PDF" } };
        for (int column = 0; column < 3; column++)
        {
            for (int row = 0; row < 2; row++)
            {
                content.BeginText().SetFont(StandardFont.Helvetica, 10).MoveTextPosition(72 + (100 * column), 700 - (12 * row)).ShowText(cells[row, column]).EndText();
            }
        }

        Assert.Equal("Name Size Kind\na.pdf 12 KB PDF\n", document.Pages[0].ExtractText());
    }

    [Fact]
    public void Lines_drawn_bottom_up_read_top_down()
    {
        var document = new PdfDocument();
        ContentBuilder content = document.AddPage().Content;
        foreach (var (line, y) in new[] { ("third", 676.0), ("second", 688.0), ("first", 700.0) })
        {
            content.BeginText().SetFont(StandardFont.TimesRoman, 10).MoveTextPosition(72, y).ShowText(line).EndText();
        }

        Assert.Equal("first\nsecond\nthird\n", document.Pages[0].ExtractText());
    }

    [Fact]
    public void Gaps_make_words_and_kerning_doesnt()
    {
        var document = new PdfDocument();
        // No space characters: a 400-thousandths gap separates the words; -30 of kerning inside "AVA" doesn't.
        document.AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 20).MoveTextPosition(72, 700)
            .ShowTextWithAdjustments("AVAword", [new TextAdjustment(1, -30), new TextAdjustment(2, -30), new TextAdjustment(3, 400)]).EndText();

        var words = document.Pages[0].GetWords();

        Assert.Equal(["AVA", "word"], words.Select(w => w.Text));
        Assert.Equal(72, words[0].Left, 6);
        Assert.True(words[1].Left - words[0].Right > 0.4 * 20 * 0.9); // the gap is there
        Assert.Equal(3, words[0].Letters.Count);
    }

    [Fact]
    public void Text_running_up_the_page_reads_along_its_baseline()
    {
        var document = new PdfDocument();
        document.AddPage().Content
            .BeginText().SetFont(StandardFont.Helvetica, 12).SetTextMatrix(0, 1, -1, 0, 300, 100).ShowText("going up the page").EndText()
            .BeginText().SetFont(StandardFont.Helvetica, 12).SetTextMatrix(0, 1, -1, 0, 316, 100).ShowText("and a second line").EndText();

        Assert.Equal("going up the page\nand a second line\n", document.Pages[0].ExtractText());
    }
}
