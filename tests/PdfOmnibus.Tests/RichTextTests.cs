using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Layout;
using PdfOmnibus.Objects;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// Text in mixed styles: spans broken into lines at Unicode break opportunities, sharing each line's
/// baseline, aligned and justified, drawn in their fonts and colors, and a layout element that breaks them across pages.
/// </summary>
public class RichTextTests
{
    private static readonly TextStyle Body = new(StandardFont.Helvetica, 10);
    private static readonly TextStyle Bold = new(StandardFont.HelveticaBold, 10);
    private static readonly TextStyle Large = new(StandardFont.TimesRoman, 20);

    private static string Joined(RichTextBlock block) => string.Concat(block.Lines.SelectMany(line => line.Pieces).Select(piece => piece.Text));

    [Fact]
    public void Spans_break_into_lines_that_fit_and_keep_every_character()
    {
        TextSpan[] spans = [new("The quick brown ", Body), new("fox", Bold), new(" jumps over the lazy dog, again and again.", Body)];

        RichTextBlock block = RichTextBlock.Create(spans, 80);

        Assert.True(block.Lines.Count > 2);
        Assert.All(block.Lines, line => Assert.InRange(line.Width, 0, 80));
        Assert.Equal(string.Concat(spans.Select(s => s.Text)), Joined(block)); // spaces kept, at line ends too
        Assert.Contains(block.Lines.SelectMany(l => l.Pieces), piece => piece.Text == "fox" && piece.Span == 1);
    }

    [Fact]
    public void Spans_of_different_sizes_share_the_line_and_its_baseline()
    {
        RichTextBlock block = RichTextBlock.Create([new("small ", Body), new("Large", Large)], 300);

        RichTextLine line = Assert.Single(block.Lines);
        Assert.Equal(StandardFontMetrics.For(StandardFont.TimesRoman).GetLineHeight(20), line.Height, 6);
        Assert.Equal(2, line.Pieces.Count);
        Assert.Equal(Body.Font.MeasureText("small ", 10), line.Pieces[1].X, 6); // the large text right after the small
    }

    [Theory]
    [InlineData(TextAlignment.Start, 0)]
    [InlineData(TextAlignment.Center, 0.5)]
    [InlineData(TextAlignment.Right, 1)]
    public void Lines_are_aligned_between_the_edges(TextAlignment alignment, double share)
    {
        RichTextBlock block = RichTextBlock.Create([new("Short", Body)], 200, alignment);
        RichTextLine line = Assert.Single(block.Lines);

        Assert.Equal((200 - line.Width) * share, line.Pieces[0].X, 6);
    }

    // An aligned line leaves out the spaces it ends with, but a no-break space keeps its width, as XSL's
    // suppress-at-line-break="auto" says (7.17.3) and Antenna House and WeasyPrint lay it out.
    [Theory]
    [InlineData("Short ", "Short")]
    [InlineData("Short  ", "Short")]
    [InlineData("Short ", "Short ")]
    [InlineData("Short  ", "Short ")]
    public void Aligned_lines_leave_out_the_spaces_they_end_with_but_not_no_break_ones(string text, string counted)
    {
        RichTextBlock block = RichTextBlock.Create([new(text, Body)], 200, TextAlignment.Right);
        RichTextLine line = Assert.Single(block.Lines);

        Assert.Equal(200 - Body.Font.MeasureText(counted, 10), line.Pieces[0].X, 6);
    }

    // Preserved spaces count when a line ending with them is aligned, at a wrap as at the paragraph's end, as Antenna
    // House and WeasyPrint align preserved white space; they still don't decide whether a word fits.
    [Fact]
    public void Preserved_spaces_at_a_lines_end_count_when_it_is_aligned()
    {
        double space = Body.Font.MeasureText(" ", 10);
        double word = Body.Font.MeasureText("word", 10);
        RichTextBlock block = RichTextBlock.Create([new("word word ", Body) { PreserveSpaces = true }], word + 1, TextAlignment.Right);

        Assert.Equal(2, block.Lines.Count); // "word " fits though its space doesn't
        Assert.All(block.Lines, line => Assert.Equal(word + 1 - word - space, line.Pieces[0].X, 6));
    }

    [Fact]
    public void Justified_lines_reach_both_edges_except_a_paragraphs_last()
    {
        RichTextBlock block = RichTextBlock.Create([new("one two three four five six seven eight nine ten", Body)], 90, TextAlignment.Justify);

        foreach (RichTextLine line in block.Lines.Take(block.Lines.Count - 1))
        {
            RichTextPiece last = line.Pieces[^1];
            Assert.Equal(90, last.X + last.Width, 6);
        }

        RichTextPiece end = block.Lines[^1].Pieces[^1];
        Assert.True(end.X + end.Width < 90);
    }

    [Fact]
    public void A_line_feed_starts_a_paragraph_with_spacing_after_the_one_before()
    {
        RichTextBlock block = RichTextBlock.Create([new("First\nSecond", Body)], 200, paragraphSpacing: 6);

        Assert.Equal(2, block.Lines.Count);
        Assert.True(block.Lines[0].EndsParagraph);
        Assert.Equal(block.Lines[0].Height + 6, block.Lines[1].Top, 6);
        Assert.Equal("First", block.Lines[0].Pieces.Single().Text);
    }

    [Fact]
    public void A_word_longer_than_a_line_is_broken_between_characters()
    {
        RichTextBlock block = RichTextBlock.Create([new("Supercalifragilisticexpialidocious", Body)], 40);

        Assert.True(block.Lines.Count > 3);
        Assert.All(block.Lines, line => Assert.InRange(line.Width, 0, 40));
        Assert.Equal("Supercalifragilisticexpialidocious", Joined(block));
    }

    [Fact]
    public void A_character_the_font_lacks_is_refused()
    {
        Assert.Throws<ArgumentException>(() => RichTextBlock.Create([new("Ωμέγα", Body)], 100));
    }

    [Fact]
    public void Drawn_text_switches_fonts_and_colors_and_reads_back_in_order()
    {
        var document = new PdfDocument { CompressContent = false };
        PdfPage page = document.AddPage();
        RichTextBlock block = RichTextBlock.Create(
            [new("Plain, ", Body), new("bold and green, ", Bold) { Color = Color.Rgb(0, 0.5, 0) }, new("underlined.", Body) { Underline = true }], 400);
        page.Content.DrawText(block, 72, 700);
        using var stream = new MemoryStream();
        document.Save(stream);
        string content = Encoding.Latin1.GetString(((PdfStream)document.Objects.Resolve((PdfReference)page.Dictionary["Contents"]!)).Data);

        Assert.Equal(2, content.Split(" Tf").Length - 2); // Helvetica, Helvetica-Bold, Helvetica again
        Assert.Contains("0 0.5 0 rg", content, StringComparison.Ordinal);
        Assert.Contains(" l\nS", content, StringComparison.Ordinal); // the underline
        Assert.Equal("Plain, bold and green, underlined.", PdfDocument.Open(stream.ToArray()).Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void Some_of_a_blocks_lines_are_drawn_from_where_they_are_put()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        RichTextBlock block = RichTextBlock.Create([new("One\nTwo\nThree", Body)], 200);

        page.Content.DrawText(block, 1, 2, 72, 700); // Two, then Three a line under it
        using var stream = new MemoryStream();
        document.Save(stream);

        PdfPage opened = PdfDocument.Open(stream.ToArray()).Pages[0];
        Assert.Equal("Two\nThree", opened.ExtractText().Trim().ReplaceLineEndings("\n"));
        double baseline = opened.GetWords()[0].Letters[0].Y;
        Assert.Equal(700 - (block.Lines[1].Baseline - block.Lines[1].Top), baseline, 3);
        Assert.Throws<ArgumentOutOfRangeException>(() => page.Content.DrawText(block, 2, 2, 72, 700));
    }

    [Fact]
    public void Kerned_spans_move_the_letter_pairs_the_font_kerns_and_draw_them_with_TJ()
    {
        TextStyle style = new(StandardFont.Helvetica, 10);
        Font font = style.Font;
        RichTextBlock plain = RichTextBlock.Create([new("AVA Tea", style)], 300);
        RichTextBlock kerned = RichTextBlock.Create([new("AVA Tea", style) { Kerning = true }], 300);

        // The letters' pairs; not space and T, which Helvetica kerns too, as Antenna House leaves pairs with a space.
        double pairs = font.GetKerning('A', 'V') + font.GetKerning('V', 'A') + font.GetKerning('T', 'e');
        Assert.True(pairs < 0 && font.GetKerning(' ', 'T') < 0);
        Assert.Equal(plain.Lines[0].Width + (pairs * 10 / 1000), kerned.Lines[0].Width, 6);
        RichTextPiece tea = kerned.Lines[0].Pieces[1];
        Assert.Equal(font.MeasureText("AVA ", 10, kerning: true), tea.X, 6);

        var document = new PdfDocument { CompressContent = false };
        PdfPage page = document.AddPage();
        page.Content.DrawText(kerned, 72, 700);
        using var stream = new MemoryStream();
        document.Save(stream);
        string content = Encoding.Latin1.GetString(((PdfStream)document.Objects.Resolve((PdfReference)page.Dictionary["Contents"]!)).Data);
        Assert.Contains("TJ", content, StringComparison.Ordinal);
        Assert.Equal("AVA Tea", PdfDocument.Open(stream.ToArray()).Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void An_empty_paragraph_keeps_its_line()
    {
        RichTextBlock block = RichTextBlock.Create([new("First\n\nThird", Body)], 200);

        Assert.Equal(3, block.Lines.Count);
        Assert.Empty(block.Lines[1].Pieces);
        Assert.Equal(Body.Font.GetLineHeight(10), block.Lines[1].Height, 6);
    }

    [Fact]
    public void An_embedded_font_span_is_drawn_and_reads_back()
    {
        var document = new PdfDocument();
        PdfFont embedded = document.EmbedFont(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf")));
        PdfPage page = document.AddPage();
        page.Content.DrawText(RichTextBlock.Create([new("Standard, ", Body), new("embedded", new TextStyle(embedded, 12))], 400), 72, 700);
        using var stream = new MemoryStream();
        document.Save(stream);

        Assert.Equal("Standard, embedded", PdfDocument.Open(stream.ToArray()).Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void The_spans_after_a_position_are_what_is_left()
    {
        IReadOnlyList<TextSpan> rest = RichTextBlock.From([new("abc", Body), new("def", Bold)], 4);

        Assert.Equal([("ef", Bold)], rest.Select(s => (s.Text, s.Style)));
    }

    [Fact]
    public void A_text_element_breaks_across_pages_by_lines_and_its_text_reads_back_whole()
    {
        string text = string.Join(' ', Enumerable.Range(1, 120).Select(i => $"word{i}"));
        var element = new TextElement(text, new TextStyle(StandardFont.Helvetica, 12));
        var document = new PdfDocument();

        IReadOnlyList<PdfPage> pages = LayoutRenderer.Render(document, element, new PageSize(200, 200), 20);

        Assert.True(pages.Count > 2);
        using var stream = new MemoryStream();
        document.Save(stream);
        PdfDocument opened = PdfDocument.Open(stream.ToArray());
        string read = string.Join(' ', opened.Pages.Select(p => p.ExtractText().Replace('\n', ' ').Trim()));
        Assert.Equal(text, read);
    }

    [Fact]
    public void A_text_element_takes_its_longest_lines_width_or_the_full_width_when_aligned()
    {
        var start = new TextElement("Hi", Body);
        var centered = new TextElement([new TextSpan("Hi", Body)], TextAlignment.Center);

        Assert.Equal(Body.Font.MeasureText("Hi", 10), start.Measure(new Size(300, 100)).Width, 6);
        Assert.Equal(300, centered.Measure(new Size(300, 100)).Width);
        Assert.Equal(SpacePlan.Wrap, start.Measure(new Size(300, 1)));
    }

    private static readonly string Object = ((char)0xFFFC).ToString();

    [Fact]
    public void An_object_takes_its_width_in_the_line_and_its_height_above_the_baseline()
    {
        TextSpan[] spans = [new("a ", Body), new(Object, Body) { Object = new InlineObject(30, 25, 5) }, new(" b", Body)];

        RichTextLine line = Assert.Single(RichTextBlock.Create(spans, 300).Lines);
        Assert.Equal(Body.Font.MeasureText("a ", 10), line.Pieces[1].X, 6);
        Assert.Equal(30, line.Pieces[1].Width, 6);
        Assert.Equal(line.Pieces[1].X + 30, line.Pieces[2].X, 6);
        Assert.Equal(25, line.Baseline, 6); // the object reaches higher than Helvetica's ascent
        Assert.Equal(30, line.Height, 6);
    }

    [Fact]
    public void A_line_breaks_before_an_object_that_doesnt_fit()
    {
        TextSpan[] spans = [new("word", Body), new(Object, Body) { Object = new InlineObject(50, 10, 0) }];

        RichTextBlock block = RichTextBlock.Create(spans, 60);
        Assert.Equal(2, block.Lines.Count);
        Assert.Equal(0, block.Lines[1].Pieces[0].X);
    }

    [Fact]
    public void Stretching_objects_share_the_room_the_line_leaves()
    {
        TextSpan[] spans = [new("a", Body), new(Object + Object, Body) { Object = new InlineObject(2, 0, 0) { Stretches = true } }, new("b", Body)];

        RichTextLine line = Assert.Single(RichTextBlock.Create(spans, 100, TextAlignment.Center).Lines);
        double text = Body.Font.MeasureText("ab", 10);
        Assert.Equal(0, line.Pieces[0].X, 6); // not centered: no room is left
        Assert.Equal((100 - text) / 2, line.Pieces[1].Width, 6); // each object half
        Assert.Equal((100 - text) / 2, line.Pieces[2].Width, 6);
        Assert.Equal(100 - Body.Font.MeasureText("b", 10), line.Pieces[3].X, 6);
    }

    [Fact]
    public void Scaled_spans_are_measured_broken_and_drawn_at_their_width()
    {
        const string Text = "To AV and WAVE again"; // pairs that are kerned, within words and across them
        var plain = new TextSpan(Text, Body) { Kerning = true };
        TextSpan narrow = plain with { HorizontalScaling = 80 };
        double width = RichTextBlock.Create([plain], 500).Lines[0].Width;

        RichTextBlock block = RichTextBlock.Create([narrow, new TextSpan(" end", Body)], 500);

        Assert.Equal((0.8 * width) + Body.Font.MeasureText(" end", 10), block.Lines[0].Width, 6);
        Assert.Single(RichTextBlock.Create([narrow], (0.8 * width) + 0.001).Lines);
        Assert.Equal(2, RichTextBlock.Create([narrow], (0.8 * width) - 0.001).Lines.Count);

        var document = new PdfDocument { CompressContent = false };
        PdfPage page = document.AddPage(new PageSize(500, 100));
        page.Content.DrawText(block, 10, 50);
        List<PdfOmnibus.Reading.Letter> letters = [.. page.GetLetters()];
        Assert.Equal(10 + (0.8 * width), letters[Text.Length].X, 0.02); // the span after it begins where it ends, at its own width
        Assert.Equal(Body.Font.MeasureText("d", 10), letters[^1].Width, 6);
        Assert.Equal(0.8 * Body.Font.MeasureText("n", 10), letters[Text.Length - 1].Width, 6);
    }

    [Theory]
    [InlineData(TextAlignment.Start)]
    [InlineData(TextAlignment.Right)]
    public void Scaled_spans_kern_by_their_scale_across_a_place_to_break(TextAlignment alignment)
    {
        // Noto Sans kerns the hyphen and T, between which a line may be broken.
        Font noto = new PdfDocument().EmbedFont(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf")));
        Assert.NotEqual(0, noto.GetKerning('-', 'T'));
        var span = new TextSpan("x-Tx", new TextStyle(noto, 10)) { Kerning = true, HorizontalScaling = 50 };

        RichTextLine line = Assert.Single(RichTextBlock.Create([span], 100, alignment).Lines);
        double width = noto.MeasureText("x-Tx", 10, kerning: true) / 2;

        Assert.Equal(width, line.Width, 6);
        Assert.Equal((alignment == TextAlignment.Right ? 100 - width : 0) + (noto.MeasureText("x-T", 10, kerning: true) / 2) - (noto.MeasureText("T", 10) / 2), line.Pieces[^1].X, 6);
    }

    [Fact]
    public void Scaled_lines_are_justified_to_the_edge()
    {
        RichTextBlock block = RichTextBlock.Create([new TextSpan("one two three four five six seven eight", Body) { HorizontalScaling = 70 }], 40, TextAlignment.Justify);
        PdfPage page = new PdfDocument { CompressContent = false }.AddPage(new PageSize(100, 100));
        page.Content.DrawText(block, 10, 80);

        Assert.True(block.Lines.Count > 2);
        Assert.All(page.GetLetters().Where(l => l.Text != " ").GroupBy(l => Math.Round(l.Y, 2)).OrderByDescending(line => line.Key).SkipLast(1),
            line => Assert.Equal(50, line.Max(l => l.X + l.Width), 0.02));
    }

    [Fact]
    public void Risen_text_is_drawn_above_the_baseline_and_the_line_makes_room()
    {
        TextSpan[] spans = [new("x", Body), new("2", Body) { Rise = 4 }];

        RichTextLine line = Assert.Single(RichTextBlock.Create(spans, 100).Lines);
        Assert.Equal((Body.Font.Ascender * 10 / 1000) + 4, line.Baseline, 6);
        Assert.Throws<ArgumentException>(() => RichTextBlock.Create([new("x", Body) { Object = new InlineObject(1, 1, 0) }], 100));
    }
}
