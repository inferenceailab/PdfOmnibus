using System.Globalization;
using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Images;
using PdfOmnibus.Reading;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>Shorter content: <see cref="ContentBuilder.Compact"/> and <see cref="ContentBuilder.SaveStateAndClip"/>.</summary>
public class ContentCompactTests
{
    private static ContentBuilder NewContent(bool compact = true)
    {
        ContentBuilder content = new PdfDocument().AddPage().Content;
        content.Compact = compact;
        return content;
    }

    private static string Text(ContentBuilder content) => Encoding.Latin1.GetString(content.ToArray());

    // Everything a page shows, in its own coordinates: letters, the points of paths (clips too), the corners of images.
    private sealed class Drawn : IContentListener
    {
        public List<(string What, double X, double Y)> Places { get; } = [];

        public void ShowText(TextEvent text) => Places.AddRange(text.Glyphs.Select(glyph => ("glyph", glyph.RenderingMatrix.E, glyph.RenderingMatrix.F)));

        public void PaintPath(PathEvent path) => Places.AddRange(path.Segments.SelectMany(s => s.Points).Select(p => (path.Clip ? "clip" : "path", p.X, p.Y)));

        public void DrawImage(ImageEvent image) => Places.AddRange([("image", image.Ctm.E, image.Ctm.F), ("image", image.Ctm.A + image.Ctm.E, image.Ctm.D + image.Ctm.F)]);

        public static List<(string What, double X, double Y)> By(Action<ContentBuilder, PdfFont> draw, bool compact)
        {
            var document = new PdfDocument();
            PdfFont font = document.EmbedFont(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf")));
            PdfPage page = document.AddPage();
            page.Content.Compact = compact;
            draw(page.Content, font);
            using var stream = new MemoryStream();
            document.Save(stream);
            var drawn = new Drawn();
            PdfDocument.Open(stream.ToArray()).Pages[0].ReadContent(drawn);
            return drawn.Places;
        }
    }

    [Fact]
    public void Coordinates_take_two_decimals_and_text_moves_from_the_text_before_it()
    {
        ContentBuilder content = NewContent().MoveTo(1.23456, 2.005).LineTo(100.0 / 3, 0.001).Stroke()
            .BeginText().SetFont(StandardFont.Helvetica, 7.12345).SetTextMatrix(1, 0, 0, 1, 72.126, 700.555).ShowText("A")
            .SetTextMatrix(1, 0, 0, 1, 90.5, 700.555).ShowText("B").SetTextMatrix(1, 0, 0, 1, 72.126, 688).ShowText("C").EndText();

        Assert.Equal("1.23 2.01 m\n33.33 0 l\nS\nBT\n/F1 7.12345 Tf\n72.13 700.56 Td\n(A) Tj\n18.37 0 Td\n(B) Tj\n-18.37 -12.56 Td\n(C) Tj\nET\n", Text(content));
    }

    [Fact]
    public void Without_it_every_operator_is_written_as_it_was_called()
    {
        ContentBuilder content = NewContent(compact: false).SaveStateAndClip(10.123456, 20, 30, 40)
            .BeginText().SetFont(StandardFont.Helvetica, 7).SetTextMatrix(1, 0, 0, 1, 12.5, 30).ShowText("A").EndText().RestoreState();

        Assert.Equal("q\n10.12346 20 30 40 re\nW\nn\nBT\n/F1 7 Tf\n1 0 0 1 12.5 30 Tm\n(A) Tj\nET\nQ\n", Text(content));
    }

    [Fact]
    public void Content_in_a_clip_is_written_from_its_corner_so_two_cells_read_the_same()
    {
        ContentBuilder content = NewContent();
        foreach (double x in (double[])[100.333, 200.777])
        {
            content.SaveStateAndClip(x, 500, 50, 12).BeginText().SetFont(StandardFont.Helvetica, 7)
                .SetTextMatrix(1, 0, 0, 1, x + 2.5, 503).ShowText("A").EndText().MoveTo(x, 500).LineTo(x + 50, 500).Stroke().RestoreState();
        }

        const string cell = "0 0 50 12 re\nW\nn\nBT\n/F1 7 Tf\n2.5 3 Td\n(A) Tj\nET\n0 0 m\n50 0 l\nS\nQ\n";
        Assert.Equal($"q\n1 0 0 1 100.33 500 cm\n{cell}q\n1 0 0 1 200.78 500 cm\n{cell}", Text(content));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_clip_nothing_is_drawn_in_isnt_written(bool compact)
    {
        ContentBuilder content = NewContent(compact).SaveStateAndClip(0, 0, 10, 0).RestoreState();
        Assert.Equal("", Text(content));

        // Nor are clips around it, while a clip with something in it stays, as does a state saved without one.
        content.SaveStateAndClip(1, 1, 10, 10).SaveStateAndClip(2, 2, 5, 5).RestoreState().RestoreState();
        Assert.Equal("", Text(content));
        content.SaveState().SaveStateAndClip(1, 1, 10, 10).RestoreState().RestoreState();
        Assert.Equal("q\nQ\n", Text(content));
        content.SaveStateAndClip(0, 0, 10, 10).SaveStateAndClip(0, 0, 5, 5).RestoreState().SetLineWidth(2).RestoreState();
        Assert.Equal("q\nQ\nq\n0 0 10 10 re\nW\nn\n2 w\nQ\n", Text(content));

        // And what is drawn next is where it would be without any of them.
        content.Rectangle(7, 8, 9, 10).Fill();
        Assert.EndsWith("Q\n7 8 9 10 re\nf\n", Text(content), StringComparison.Ordinal);
    }

    [Fact]
    public void Rectangles_that_touch_still_do_once_rounded()
    {
        // 10.004 + 5.004 = 15.008: rounded apart, the first would end at 15.00 and the second start at 15.01.
        ContentBuilder content = NewContent().Rectangle(10.004, 0, 5.004, 1).Rectangle(15.008, 0, 5, 1).Fill();

        Assert.Equal("10 0 5.01 1 re\n15.01 0 5 1 re\nf\n", Text(content));
    }

    [Theory]
    [InlineData(1, "1.23 4.57 m")]
    [InlineData(0.1, "1.23 4.57 m")]
    [InlineData(10, "1.235 4.568 m")]
    [InlineData(72, "1.2346 4.5679 m")]
    [InlineData(1e6, "1.23457 4.56789 m")]
    public void A_transform_that_enlarges_gives_coordinates_the_decimals_it_takes(double scale, string expected)
    {
        ContentBuilder content = NewContent().SaveState().Scale(scale, -scale).MoveTo(1.2345678, 4.5678912).LineTo(0, 0).Stroke()
            .RestoreState().MoveTo(1.2345678, 0).LineTo(0, 0).Stroke();

        Assert.Contains($"cm\n{expected}\n", Text(content), StringComparison.Ordinal);
        Assert.Contains("Q\n1.23 0 m\n", Text(content), StringComparison.Ordinal);
    }

    [Fact]
    public void Rounding_doesnt_add_up_over_lines_placed_from_one_another()
    {
        var letters = Drawn.By((content, font) =>
        {
            content.BeginText().SetFont(font, 4).MoveTextPosition(10, 830);
            for (int i = 0; i < 150; i++)
            {
                content.ShowText("A").MoveTextPosition(0.0049, -16.0 / 3);
            }

            content.ShowText("A").EndText();
        }, compact: true);

        Assert.Equal(151, letters.Count);
        Assert.Equal(830 - (150 * 16.0 / 3), letters[^1].Y, 0.0051);
        Assert.Equal(10 + (150 * 0.0049), letters[^1].X, 0.0051);
    }

    // Everything the builder can place, inside clips, transforms and each other: the same places within a hundredth.
    [Fact]
    public void Everything_is_drawn_where_it_is_without_it()
    {
        static void Draw(ContentBuilder content, PdfFont font)
        {
            var style = new TextStyle(font, 9.3) { Alignment = TextAlignment.Justify };
            var block = TextBlock.Create("Justified text that is long enough to be broken into several lines, with its spaces widened.", style, 123.4);
            var image = PdfImage.FromPixels(1, 1, DeviceColorSpace.DeviceGray, [128]);
            void Everything()
            {
                content.DrawText(block, 71.2345, 699.8765).DrawImage(image, 10.0049, 20.0051, 33.333, 44.444);
                content.Circle(50.123, 60.789, 12.345).CurveToV(1.111, 2.222, 3.333, 4.444).CurveToY(5.555, 6.666, 7.777, 8.888).Stroke();
                content.BeginText().SetFont(font, 11.5).ShowText("at the origin").EndText();
                content.BeginText().SetFont(font, 11.5).SetLeading(13.37).NextLine().ShowText("a line down").NextLineAndShowText("and another")
                    .MoveTextPosition(3.333, 4.444).ShowText("moved").SetTextMatrix(1, 0, 0, 1, 99.999, 88.888).ShowText("set").EndText();
                content.BeginText().SetFont(font, 1).SetTextMatrix(7.5, 1.25, -1.25, 7.5, 33.337, 44.449).ShowText("slanted").MoveTextPosition(1.2345, -1.5).ShowText("below").EndText();
                content.BeginText().SetFont(font, 11.5).MoveTextPosition(5.005, 6.006).ShowTextWithAdjustments("AVATAR", [new(1, -70.123), new(3, 0.04), new(6, 12)]).ShowText("x").EndText();
            }

            Everything();
            content.SaveStateAndClip(11.111, 22.222, 333.333, 444.444);
            Everything();
            content.SaveStateAndClip(44.449, 55.551, 222.222, 333.333);
            Everything();
            content.SaveState().Transform(1.5, 0.25, -0.25, 1.5, 12.3456, 23.4567);
            Everything();
            content.SaveStateAndClip(1.2345, 2.3456, 100.001, 99.999);
            Everything();
            content.RestoreState().Translate(3.3333, 4.4444).Rotate(30);
            Everything();
            content.RestoreState();
            Everything();
            content.RestoreState().RestoreState();
            Everything();
        }

        List<(string What, double X, double Y)> plain = Drawn.By(Draw, compact: false), compact = Drawn.By(Draw, compact: true);

        Assert.InRange(plain.Count, 1000, 10000);
        Assert.Equal(plain.Select(p => p.What), compact.Select(p => p.What));
        double worst = plain.Zip(compact).Max(pair => Math.Max(Math.Abs(pair.First.X - pair.Second.X), Math.Abs(pair.First.Y - pair.Second.Y)));
        Assert.True(worst < 0.03, worst.ToString(CultureInfo.InvariantCulture)); // a hundredth for each of the places nested in one another
        Assert.True(worst > 0); // they were rounded at all
    }
}
