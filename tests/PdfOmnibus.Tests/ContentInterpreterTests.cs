using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Images;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// <see cref="PdfPage.ReadContent"/>: the content stream interpreter's events against content PdfOmnibus drew, whose
/// positions, widths and matrices are known (ISO 32000-1, 8.4, 9.4, 8.10).
/// </summary>
public class ContentInterpreterTests
{
    private const double Tolerance = 1e-6;

    private sealed class Recorder : IContentListener
    {
        public List<TextEvent> Text { get; } = [];

        public List<PathEvent> Paths { get; } = [];

        public List<ImageEvent> Images { get; } = [];

        public void ShowText(TextEvent text) => Text.Add(text);

        public void PaintPath(PathEvent path) => Paths.Add(path);

        public void DrawImage(ImageEvent image) => Images.Add(image);
    }

    private static Recorder Read(PdfPage page)
    {
        var recorder = new Recorder();
        page.ReadContent(recorder);
        return recorder;
    }

    private static (double X, double Y) Origin(Glyph glyph) => glyph.RenderingMatrix.Transform(0, 0);

    private static double Afm(StandardFont font, char c) => StandardFontMetrics.For(font).Afm.Widths[WinAnsiName(c)] / 1000;

    private static string WinAnsiName(char c) => c switch
    {
        ' ' => "space",
        'H' => "H",
        'e' => "e",
        'l' => "l",
        'o' => "o",
        'W' => "W",
        _ => throw new ArgumentOutOfRangeException(nameof(c)),
    };

    [Fact]
    public void Glyphs_advance_by_their_widths_and_the_text_state()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        page.Content.BeginText().SetFont(StandardFont.Helvetica, 12).SetCharacterSpacing(1).SetWordSpacing(5).SetHorizontalScaling(150)
            .MoveTextPosition(72, 700).ShowText("He lo").EndText();

        TextEvent text = Assert.Single(Read(page).Text);

        Assert.Equal("He lo", Encoding.ASCII.GetString([.. text.Glyphs.SelectMany(g => g.Bytes)]));
        Assert.Equal((12.0, 1.0, 5.0, 1.5), (text.FontSize, text.CharacterSpacing, text.WordSpacing, text.HorizontalScaling));
        Assert.Equal("Helvetica", text.BaseFont);
        double x = 72;
        foreach (Glyph glyph in text.Glyphs)
        {
            char c = (char)glyph.Code;
            Assert.Equal(Afm(StandardFont.Helvetica, c), glyph.Width, Tolerance);
            double expected = ((glyph.Width * 12) + 1 + (c == ' ' ? 5 : 0)) * 1.5; // width at size, Tc, Tw for the space, Th
            Assert.Equal(expected, glyph.Advance, Tolerance);
            Assert.Equal((x, 700.0), Origin(glyph));
            Assert.Equal(12 * 1.5, glyph.RenderingMatrix.A, Tolerance); // the font size, scaled horizontally
            Assert.Equal(12, glyph.RenderingMatrix.D, Tolerance);
            x += expected;
        }
    }

    [Fact]
    public void A_string_shown_after_another_starts_where_it_ended()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        page.Content.BeginText().SetFont(StandardFont.TimesRoman, 10).MoveTextPosition(100, 500).ShowText("Hello").ShowText("World").EndText();

        var events = Read(page).Text;

        double hello = "Hello".Sum(c => Afm(StandardFont.TimesRoman, c)) * 10;
        Assert.Equal((100 + hello, 500.0), Origin(events[1].Glyphs[0]));
    }

    [Fact]
    public void Adjustments_in_TJ_move_the_next_glyph_back()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        page.Content.BeginText().SetFont(StandardFont.Courier, 20).MoveTextPosition(0, 0)
            .ShowTextWithAdjustments("Hello", [new TextAdjustment(2, 250)]).EndText();

        var glyphs = Read(page).Text.SelectMany(t => t.Glyphs).ToList();

        // Courier: every glyph is 600 units wide. An adjustment of 250 pushes the third glyph 250 thousandths of
        // 20 points away (TJ holds -250, which moves the next glyph right).
        Assert.Equal([0, 12, 24 + 5, 36 + 5, 48 + 5], glyphs.Select(g => Math.Round(Origin(g).X, 6)));
    }

    [Fact]
    public void Rise_and_the_text_matrix_move_the_rendering_matrix()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        page.Content.Transform(1, 0, 0, 1, 10, 20).BeginText().SetFont(StandardFont.Helvetica, 8).SetTextRise(3)
            .SetTextMatrix(0, 1, -1, 0, 300, 400).ShowText("H").EndText(); // rotated a quarter turn

        Glyph glyph = Assert.Single(Read(page).Text).Glyphs[0];

        Assert.Equal(new Matrix(0, 8, -8, 0, 300 - 3 + 10, 400 + 20), glyph.RenderingMatrix with { E = Math.Round(glyph.RenderingMatrix.E, 6), F = Math.Round(glyph.RenderingMatrix.F, 6) });
    }

    [Fact]
    public void Paths_come_in_user_space_with_how_they_were_painted()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        page.Content.SaveState().Transform(2, 0, 0, 2, 100, 100)
            .SetLineWidth(3).Rectangle(0, 0, 10, 5).Stroke()
            .MoveTo(0, 0).CurveTo(1, 1, 2, 1, 3, 0).Fill(FillRule.EvenOdd)
            .Rectangle(0, 0, 50, 50).Clip().EndPath()
            .RestoreState()
            .MoveTo(1, 1).LineTo(2, 2).Stroke();

        var paths = Read(page).Paths;

        Assert.Equal(4, paths.Count);
        Assert.Equal([(100.0, 100.0), (120.0, 100.0), (120.0, 110.0), (100.0, 110.0)], paths[0].Segments.Where(s => s.Points.Count > 0).Select(s => s.Points[0]));
        Assert.Equal(PathSegmentKind.Close, paths[0].Segments[^1].Kind);
        Assert.Equal((true, false, 3.0), (paths[0].Stroke, paths[0].Fill, paths[0].LineWidth));
        Assert.Equal([(102.0, 102.0), (104.0, 102.0), (106.0, 100.0)], paths[1].Segments[1].Points);
        Assert.Equal((false, true, true), (paths[1].Stroke, paths[1].Fill, paths[1].EvenOdd));
        Assert.Equal((false, false, true), (paths[2].Stroke, paths[2].Fill, paths[2].Clip));
        Assert.Equal([(1.0, 1.0), (2.0, 2.0)], paths[3].Segments.Select(s => s.Points[0])); // Q restored the CTM
        Assert.Equal(1, paths[3].LineWidth);
    }

    [Fact]
    public void Images_report_where_the_unit_square_goes()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        PdfImage image = PdfImage.FromPixels(2, 2, DeviceColorSpace.DeviceGray, [0, 255, 255, 0]);
        page.Content.DrawImage(image, 50, 60, 200, 100);

        ImageEvent drawn = Assert.Single(Read(page).Images);

        Assert.Equal(new Matrix(200, 0, 0, 100, 50, 60), drawn.Ctm);
        Assert.Equal(2, ((PdfInteger)drawn.XObject!.Dictionary["Width"]!).Value);
    }

    [Fact]
    public void Colors_and_the_text_state_follow_q_and_Q()
    {
        // The font belongs to the graphics state (9.3.1): Q takes back the Tf inside q, as well as the color.
        PdfPage page = Handmade("1 0 0 rg q 0 0 0 1 k BT /F1 30 Tf (H) Tj ET Q BT (e) Tj ET",
            Form(""), Form(""), "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");

        var events = Read(page).Text;

        Assert.Equal(("DeviceCMYK", 30.0), (events[0].FillColor.Space, events[0].FontSize));
        Assert.Equal([0, 0, 0, 1], events[0].FillColor.Components);
        Assert.Equal(("DeviceRGB", 0.0, (PdfDictionary?)null), (events[1].FillColor.Space, events[1].FontSize, events[1].Font));
    }

    [Fact]
    public void An_embedded_fonts_two_byte_codes_have_its_widths()
    {
        byte[] noto = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf"));
        var document = new PdfDocument();
        PdfFont font = document.EmbedFont(noto);
        document.AddPage().Content.BeginText().SetFont(font, 14).MoveTextPosition(72, 600).ShowText("Ωμέγα text").EndText();
        using var stream = new MemoryStream();
        document.Save(stream);

        PdfPage page = PdfDocument.Open(stream.ToArray()).Pages[0];
        var glyphs = Read(page).Text.SelectMany(t => t.Glyphs).ToList();

        Assert.Equal(10, glyphs.Count);
        Assert.All(glyphs, g => Assert.Equal(2, g.Bytes.Length)); // Identity-H: the glyph ID in two bytes
        Assert.All(glyphs, g => Assert.Equal(font.GlyphWidth(g.Code) / 1000, g.Width, 0.0006)); // /W rounds to whole units
        for (int i = 1; i < glyphs.Count; i++)
        {
            Assert.Equal(Origin(glyphs[i - 1]).X + glyphs[i - 1].Advance, Origin(glyphs[i]).X, Tolerance);
        }
    }

    // A page whose content and form XObjects are written by hand.
    private static PdfPage Handmade(string content, params string[] more) => PdfDocument.Open(OpenTests.Pdf(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 500 500] /Contents 4 0 R /Resources << /XObject << /Fm1 5 0 R /Loop 6 0 R >> /Font << /F1 7 0 R >> /Properties << /MC0 << /MCID 9 >> >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            .. more,
        ])).Pages[0];

    private static string Form(string content, string matrix = "[1 0 0 1 0 0]") =>
        $"<< /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Matrix {matrix} /Length {content.Length} >>\nstream\n{content}\nendstream";

    [Fact]
    public void Forms_run_in_place_with_their_matrix()
    {
        PdfPage page = Handmade(
            "q 2 0 0 2 10 10 cm /Fm1 Do Q 0 0 1 1 re f /Loop Do",
            Form("0 0 10 10 re f", "[1 0 0 1 5 5]"),
            Form("1 1 1 1 re f /Loop Do"), // draws itself: once is enough
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");

        var paths = Read(page).Paths;

        Assert.Equal(3, paths.Count);
        Assert.Equal((20.0, 20.0), paths[0].Segments[0].Points[0]);     // (0, 0) through the form's matrix, then the page's cm
        Assert.Equal((40.0, 40.0), paths[0].Segments[2].Points[0]);     // (10, 10)
        Assert.Equal((0.0, 0.0), paths[1].Segments[0].Points[0]);       // after Q and the form
        Assert.Equal((1.0, 1.0), paths[2].Segments[0].Points[0]);
    }

    [Fact]
    public void Inline_images_bring_their_dictionary_and_data()
    {
        PdfPage page = Handmade("q 20 0 0 10 50 50 cm BI /W 2 /H 1 /CS /G /BPC 8 ID \u0000ÿ EI Q 0 0 5 5 re f",
            Form(""), Form(""), "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");

        Recorder recorder = Read(page);
        ImageEvent image = Assert.Single(recorder.Images);

        Assert.Equal(new Matrix(20, 0, 0, 10, 50, 50), image.Ctm);
        Assert.Equal([0, 255], image.InlineData);
        Assert.Equal(2, ((PdfInteger)image.InlineDictionary!["W"]!).Value);
        Assert.Single(recorder.Paths); // the content after EI is read on
    }

    [Fact]
    public void Text_knows_the_marked_content_it_is_in()
    {
        PdfPage page = Handmade("/Span BMC /P /MC0 BDC BT /F1 10 Tf (H) Tj ET EMC BT /F1 10 Tf (e) Tj ET EMC BT /F1 10 Tf (l) Tj ET",
            Form(""), Form(""), "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");

        var events = Read(page).Text;

        Assert.Equal([("Span", null), ("P", 9)], events[0].MarkedContent.Select(m => (m.Tag, m.Mcid)));
        Assert.Equal(["Span"], events[1].MarkedContent.Select(m => m.Tag));
        Assert.Empty(events[2].MarkedContent);
    }

    [Fact]
    public void Broken_content_is_read_as_far_as_it_goes()
    {
        // Too few operands, an unknown operator, a stray parenthesis, then a string that never ends.
        PdfPage page = Handmade("1 0 0 cm foo ) 0 0 2 2 re f BT /F1 10 Tf (never ends",
            Form(""), Form(""), "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");

        Recorder recorder = Read(page);

        Assert.Single(recorder.Paths);
    }
}
