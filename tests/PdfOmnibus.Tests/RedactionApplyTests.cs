using System.Text;
using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;
using PdfOmnibus.Redaction;

namespace PdfOmnibus.Tests;

/// <summary>
/// Applying redactions (ISO 32000-1, 12.5.6.23): what lies in the areas leaves the page's content (glyphs,
/// the parts of paths, image pixels, what forms draw) while the rest stays where it was, and each area shows its
/// overlay. Pages are written by hand, 300 by 300 points, text in Helvetica 10pt; the checks read the saved file.
/// </summary>
public class RedactionApplyTests
{
    // A page of an opened file: its content, and objects 6 on (a gray 4x2 image is 5, the first of `more` is 6).
    private static PdfDocument Opened(string content, params string[] more) => PdfDocument.Open(OpenTests.Pdf(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents 4 0 R /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> /XObject << /Im1 5 0 R /Fm1 6 0 R >> >> >>",
            Stream(content),
            Image("\x00\x40\x80\xC0\xFF\xC0\x80\x40"),
            .. more,
        ]));

    private static string Stream(string content, string keys = "") => $"<< {keys} /Length {content.Length} >>\nstream\n{content}\nendstream";

    private static string Image(string samples, string keys = "/ColorSpace /DeviceGray /BitsPerComponent 8") =>
        Stream(samples, $"/Type /XObject /Subtype /Image /Width 4 /Height 2 {keys}");

    private static string Form(string content) => Stream(content, "/Type /XObject /Subtype /Form /BBox [0 0 300 300] /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >>");

    private static PdfDocument Saved(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
    }

    private static byte[] File(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    // An entry of a dictionary of the document, resolved.
    private static T Get<T>(PdfDocument document, PdfDictionary dictionary, string key)
        where T : PdfObject => document.Objects.Resolve<T>(dictionary[key])!;

    // The page's content streams, one after the other.
    private static string ContentOf(PdfDocument document, PdfPage page) => document.Objects.Resolve<PdfObject>(page.Dictionary["Contents"]) switch
    {
        PdfArray parts => string.Join("\n", parts.Select(part => Encoding.Latin1.GetString(document.Objects.Resolve<PdfStream>(part)!.GetDecodedData()))),
        PdfStream stream => Encoding.Latin1.GetString(stream.GetDecodedData()),
        _ => "",
    };

    private static Dictionary<string, double> Positions(PdfPage page) =>
        page.GetLetters().GroupBy(l => l.Text).ToDictionary(g => g.Key, g => g.First().X);

    private sealed class Recorder : IContentListener
    {
        public List<string> Texts { get; } = [];

        public List<PathEvent> Paths { get; } = [];

        public List<ImageEvent> Images { get; } = [];

        public void ShowText(TextEvent text) => Texts.Add(text.Text);

        public void PaintPath(PathEvent path) => Paths.Add(path);

        public void DrawImage(ImageEvent image) => Images.Add(image);
    }

    private static Recorder Read(PdfPage page)
    {
        var recorder = new Recorder();
        page.ReadContent(recorder);
        return recorder;
    }

    [Fact]
    public void Text_in_an_area_leaves_the_page_and_the_rest_stays_where_it_was()
    {
        PdfDocument document = Opened("BT /F1 10 Tf 20 200 Td (Dear Ada Lovelace, hello) Tj ET");
        PdfPage page = document.Pages[0];
        Dictionary<string, double> before = Positions(page);

        page.MarkForRedaction("Ada Lovelace");
        RedactionReport report = page.ApplyRedactions();

        PdfPage read = Saved(document).Pages[0];
        Assert.Equal((1, 12), (report.Applied, report.GlyphsRemoved)); // the letters and the space between the names
        Assert.Equal("Dear , hello", read.ExtractText().TrimEnd());
        Assert.Equal(before["h"], Positions(read)["h"], 6);
        Assert.Equal(before[","], Positions(read)[","], 6);
        Assert.Empty(read.Annotations);
    }

    [Fact]
    public void A_font_only_removed_text_used_leaves_the_page_and_so_do_resources_nothing_draws()
    {
        // A subset font keeps the shapes of the characters it was made for: it goes with the last of them.
        // F1 still sets the size its gap is measured in: a stub without a program or ToUnicode takes its place.
        PdfDocument document = Opened("BT /F1 10 Tf 20 200 Td (Ada Lovelace) Tj /F2 10 Tf 0 -20 Td (kept) Tj ET");
        PdfDictionary fonts = Get<PdfDictionary>(document, Get<PdfDictionary>(document, document.Pages[0].Dictionary, "Resources"), "Font");
        fonts["F1"] = new PdfDictionary
        {
            ["Type"] = new PdfName("Font"),
            ["Subtype"] = new PdfName("Type1"),
            ["BaseFont"] = new PdfName("ABCDEF+Helvetica"),
        };
        fonts["F2"] = new PdfDictionary
        {
            ["Type"] = new PdfName("Font"),
            ["Subtype"] = new PdfName("Type1"),
            ["BaseFont"] = new PdfName("Courier"),
        };
        PdfPage page = document.Pages[0];

        page.MarkForRedaction("Ada Lovelace", new RedactionOptions { Fill = null });
        page.ApplyRedactions();

        PdfDocument saved = Saved(document);
        PdfDictionary after = Get<PdfDictionary>(saved, saved.Pages[0].Dictionary, "Resources");
        PdfDictionary kept = Get<PdfDictionary>(saved, after, "Font");
        Assert.Equal("Helvetica", Get<PdfName>(saved, Get<PdfDictionary>(saved, kept, "F1"), "BaseFont").Value);
        Assert.Equal("Courier", Get<PdfName>(saved, Get<PdfDictionary>(saved, kept, "F2"), "BaseFont").Value);
        Assert.Equal("kept", saved.Pages[0].ExtractText().Trim());
        Assert.Empty(saved.Objects.Resolve<PdfDictionary>(after["XObject"]) ?? []); // the image and form nothing draws
    }

    [Fact]
    public void Between_the_glyphs_that_stay_one_number_holds_all_that_moved()
    {
        // Kerning inside the name would tell its letters apart: what stays is the sum.
        PdfDocument document = Opened("BT /F1 10 Tf 20 200 Td [(Ada) -120 (Love) 35 (lace) -40 (, hi)] TJ ET");
        PdfPage page = document.Pages[0];
        double comma = Positions(page)[","];

        page.MarkForRedaction("AdaLovelace");
        page.ApplyRedactions();

        PdfDocument saved = Saved(document);
        PdfPage read = saved.Pages[0];
        Assert.Equal(comma, Positions(read)[","], 6);
        string content = ContentOf(saved, read);
        // The 11 glyphs' widths (5781 thousandths) and the three numbers (-120 + 35 - 40) in one, then ", hi".
        Assert.Contains("[-5906 <2C206869>] TJ", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Quote_operators_keep_their_line_and_spacing()
    {
        PdfDocument document = Opened("BT /F1 10 Tf 12 TL 20 200 Td (first line) Tj (Ada here) ' 2 1 (Ada there) \" ET");
        PdfPage page = document.Pages[0];
        List<Letter> before = [.. page.GetLetters()];

        page.MarkForRedaction("Ada"); // both of them
        page.ApplyRedactions();

        PdfPage read = Saved(document).Pages[0];
        Assert.Equal("first line\nhere\nthere", read.ExtractText().TrimEnd());
        foreach (Letter letter in read.GetLetters())
        {
            // On its line, where it was: " moved down a line and set word and character spacing for the rest of it.
            Assert.Contains(before, b => b.Text == letter.Text && Math.Abs(b.X - letter.X) < 1e-6 && Math.Abs(b.Y - letter.Y) < 1e-6);
        }
    }

    [Fact]
    public void Vertical_text_loses_the_glyphs_down_the_line_in_the_area_and_the_rest_stay()
    {
        // Identity-V (9.7.4.3): each glyph 1 em wide and tall at 10pt, standing on its position vector (5, 8.8) and
        // moving the text position down 10 points: A from y 199.2 to 189.2 (its box from the descent), B, C and D below.
        PdfDocument document = Opened(
            "BT /F2 10 Tf 100 200 Td <0041004200430044> Tj ET",
            Form(""),
            "<< /Type /Font /Subtype /Type0 /BaseFont /Test /Encoding /Identity-V /ToUnicode /Identity-V /DescendantFonts [8 0 R] >>",
            "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Test /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /DW 1000 >>");
        Get<PdfDictionary>(document, Get<PdfDictionary>(document, document.Pages[0].Dictionary, "Resources"), "Font")["F2"] = new PdfReference(7, 0);
        PdfPage page = document.Pages[0];
        List<Letter> before = [.. page.GetLetters()];
        Assert.Equal([200 - 8.8, 190 - 8.8, 180 - 8.8, 170 - 8.8], before.Select(l => Math.Round(l.Y, 6))); // origins going down
        Assert.All(before, l => Assert.Equal(95, l.X, 6));

        page.AddRedaction(90, 170, 20, 20, new RedactionOptions { Fill = null }); // all of B, 92% of C, 8% of A
        page.ApplyRedactions();

        List<Letter> after = [.. Saved(document).Pages[0].GetLetters()];
        Assert.Equal(["A", "D"], after.Select(l => l.Text));
        Assert.Equal(before[3].Y, after[1].Y, 6);
    }

    [Fact]
    public void Invisible_text_goes_too()
    {
        PdfDocument document = Opened("BT 3 Tr /F1 10 Tf 20 200 Td (Secret scan text) Tj ET");
        PdfPage page = document.Pages[0];

        page.AddRedaction(15, 195, 33, 15, new RedactionOptions { Fill = null }); // "Secret" ends at 48.9
        page.ApplyRedactions();

        Assert.Equal("scan text", Saved(document).Pages[0].ExtractText().Trim());
    }

    [Theory]
    [InlineData(26.8, "H")] // only the first H's outer tenth, which ends at 26.498: it stays
    [InlineData(26.4, "")] // into its inner 80%: it goes too
    public void A_glyph_goes_when_an_area_reaches_its_inner_80_percent_not_when_it_grazes_its_edge(double left, string kept)
    {
        // "H" is 7.22 points wide at 10pt: the first from x 20 to 27.22, the second on to 34.44, which the area covers.
        PdfDocument document = Opened("BT /F1 10 Tf 20 200 Td (HH) Tj ET");
        PdfPage page = document.Pages[0];

        page.AddRedaction(left, 190, 10, 20);
        page.ApplyRedactions();

        Assert.Equal(kept, Saved(document).Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void The_line_above_keeps_its_glyphs_where_their_boxes_dip_into_the_area()
    {
        // Lines 9 points apart in 10pt Helvetica, whose boxes are 9.25 tall: each dips 0.25 into the next one's.
        PdfDocument document = Opened("BT /F1 10 Tf 9 TL 20 200 Td (Above the name) Tj T* (Ada Lovelace) Tj ET");
        PdfPage page = document.Pages[0];

        page.MarkForRedaction("Ada Lovelace");
        page.ApplyRedactions();

        Assert.Equal("Above the name", Saved(document).Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void Text_that_clipped_and_lost_all_its_glyphs_leaves_an_empty_clip()
    {
        // The blue square shows only through "Ada"'s shapes (Tr 7: add to the clip only).
        PdfDocument document = Opened("q BT 7 Tr /F1 10 Tf 20 200 Td (Ada) Tj ET 0 0 1 rg 0 0 300 300 re f Q");
        PdfPage page = document.Pages[0];

        page.MarkForRedaction("Ada", new RedactionOptions { Fill = null });
        page.ApplyRedactions();

        PdfDocument saved = Saved(document);
        Assert.Contains("ET\n0 0 0 0 re W n", ContentOf(saved, saved.Pages[0]), StringComparison.Ordinal);
    }

    [Fact]
    public void A_line_through_an_area_loses_the_stretch_inside_and_keeps_both_ends()
    {
        PdfDocument document = Opened("0.5 w 10 100 m 290 100 l S 0 0 1 rg 100 50 100 100 re f");
        PdfPage page = document.Pages[0];

        page.AddRedaction(120, 80, 60, 40, new RedactionOptions { Fill = null });
        RedactionReport report = page.ApplyRedactions();

        Recorder read = Read(Saved(document).Pages[0]);
        Assert.Equal(2, report.PathsCut);
        PathEvent line = Assert.Single(read.Paths, p => p.Stroke);
        Assert.Equal([10, 119.75, 180.25, 290], line.Segments.Select(s => Math.Round(s.Points[0].X, 3)).Order()); // half the width off
        PathEvent box = Assert.Single(read.Paths, p => p.Fill);
        double filled = Subpaths(box).Sum(RedactedArea.Size);
        Assert.Equal((100 * 100) - (60 * 40), filled, 6); // the square less the area
    }

    private static List<List<(double X, double Y)>> Subpaths(PathEvent path)
    {
        var subpaths = new List<List<(double X, double Y)>>();
        foreach (PathSegment segment in path.Segments)
        {
            if (segment.Kind == PathSegmentKind.MoveTo)
            {
                subpaths.Add([]);
            }

            subpaths[^1].AddRange(segment.Points);
        }

        return subpaths;
    }

    [Fact]
    public void A_thick_line_beside_an_area_that_would_paint_into_it_is_cut_by_half_its_width()
    {
        // A 12-point line 5 points above the area's top paints 1 point into it: it is cut 6 points out from its sides.
        PdfDocument document = Opened("12 w 10 125 m 290 125 l S");
        PdfPage page = document.Pages[0];

        page.AddRedaction(120, 80, 60, 40, new RedactionOptions { Fill = null });
        page.ApplyRedactions();

        PathEvent line = Assert.Single(Read(Saved(document).Pages[0]).Paths);
        Assert.Equal([10, 114, 186, 290], line.Segments.Select(s => Math.Round(s.Points[0].X, 3)).Order());
    }

    [Fact]
    public void A_path_inside_an_area_goes_and_a_clipping_path_stays()
    {
        PdfDocument document = Opened("q 0 0 300 300 re W n 130 90 10 10 re f Q 40 40 m 50 50 l S");
        PdfPage page = document.Pages[0];

        page.AddRedaction(120, 80, 60, 40, new RedactionOptions { Fill = null });
        page.ApplyRedactions();

        Recorder read = Read(Saved(document).Pages[0]);
        Assert.Equal(2, read.Paths.Count); // the clip, and the line away from the area
        Assert.True(read.Paths[0].Clip);
        Assert.True(read.Paths[1].Stroke);
    }

    [Fact]
    public void An_image_loses_the_pixels_an_area_reaches_and_keeps_the_others()
    {
        // The 4x2 image drawn 40 by 20 at (100, 100): each pixel 10 points square; the area takes the left column.
        PdfDocument document = Opened("q 40 0 0 20 100 100 cm /Im1 Do Q");
        PdfPage page = document.Pages[0];

        page.AddRedaction(95, 95, 12, 30, new RedactionOptions { Fill = null });
        RedactionReport report = page.ApplyRedactions();

        ImageEvent image = Assert.Single(Read(Saved(document).Pages[0]).Images);
        Assert.Equal(1, report.ImagesCleared);
        Assert.Equal([0xFF, 0x40, 0x80, 0xC0, 0xFF, 0xC0, 0x80, 0x40], image.XObject!.GetDecodedData()); // the first column white: the paper
    }

    [Theory]
    [InlineData("/DeviceRGB", "\x10\x20\x30", new byte[] { 0xFF, 0xFF, 0xFF })]
    [InlineData("/DeviceCMYK", "\x10\x20\x30\x40", new byte[] { 0, 0, 0, 0 })] // no ink
    [InlineData("/DeviceGray /Decode [1 0]", "\x10", new byte[] { 0 })] // 0 reads as white
    [InlineData("[/Indexed /DeviceRGB 2 <000000 FFFFFF 808080>]", "\x00", new byte[] { 1 })] // the white entry
    public void A_cleared_pixel_shows_the_paper_in_any_color_space(string space, string pixel, byte[] paper)
    {
        // A 1x1 image drawn 20 points square, which the area covers only partly: its one pixel is cleared, not removed.
        PdfDocument document = Opened(
            "q 20 0 0 20 100 100 cm /Im2 Do Q",
            Form(""),
            Stream(pixel, $"/Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 /ColorSpace {space}"));
        Get<PdfDictionary>(document, Get<PdfDictionary>(document, document.Pages[0].Dictionary, "Resources"), "XObject")["Im2"] = new PdfReference(7, 0);
        PdfPage page = document.Pages[0];

        page.AddRedaction(95, 95, 10, 10, new RedactionOptions { Fill = null });
        page.ApplyRedactions();

        Assert.Equal(paper, Assert.Single(Read(Saved(document).Pages[0]).Images).XObject!.GetDecodedData());
    }

    [Fact]
    public void An_image_an_area_covers_goes_whole_and_its_object_leaves_the_file()
    {
        PdfDocument document = Opened("q 40 0 0 20 100 100 cm /Im1 Do Q");
        PdfPage page = document.Pages[0];

        page.AddRedaction(90, 90, 60, 40);
        RedactionReport report = page.ApplyRedactions();

        byte[] file = File(document);
        Assert.Equal(1, report.ImagesRemoved);
        Assert.Empty(Read(PdfDocument.Open(file).Pages[0]).Images);
        Assert.DoesNotContain("/Image", Encoding.Latin1.GetString(file), StringComparison.Ordinal); // a stream's dictionary is never compressed
    }

    [Fact]
    public void A_jpeg_partly_in_an_area_goes_whole_with_a_warning()
    {
        PdfDocument document = Opened(
            "q 40 0 0 20 100 100 cm /Im2 Do Q",
            Form(""),
            Stream("not really a jpeg", "/Type /XObject /Subtype /Image /Width 4 /Height 2 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /DCTDecode"));
        Get<PdfDictionary>(document, Get<PdfDictionary>(document, document.Pages[0].Dictionary, "Resources"), "XObject")["Im2"] = new PdfReference(7, 0);
        PdfPage page = document.Pages[0];

        page.AddRedaction(95, 95, 12, 30);
        RedactionReport report = page.ApplyRedactions();

        Assert.Equal(1, report.ImagesRemoved);
        Assert.Contains(report.Warnings, w => w.Contains("JPEG", StringComparison.Ordinal));
        Assert.Empty(Read(Saved(document).Pages[0]).Images);
    }

    [Fact]
    public void A_cleared_image_keeps_no_alternate_version()
    {
        // /Alternates (8.9.5.4): a version for printing, say, which would show what was cleared.
        PdfDocument document = Opened(
            "q 40 0 0 20 100 100 cm /Im2 Do Q",
            Form(""),
            Image("\x10\x20\x30\x40\x50\x60\x70\x80", "/ColorSpace /DeviceGray /BitsPerComponent 8 /Alternates [<< /Image 5 0 R >>]"));
        Get<PdfDictionary>(document, Get<PdfDictionary>(document, document.Pages[0].Dictionary, "Resources"), "XObject")["Im2"] = new PdfReference(7, 0);
        PdfPage page = document.Pages[0];

        page.AddRedaction(95, 95, 12, 30);
        page.ApplyRedactions();

        ImageEvent image = Assert.Single(Read(Saved(document).Pages[0]).Images);
        Assert.False(image.XObject!.Dictionary.ContainsKey("Alternates"));
    }

    [Fact]
    public void A_soft_mask_and_a_stencil_lose_the_same_pixels()
    {
        PdfDocument document = Opened(
            "q 40 0 0 20 100 100 cm /Im2 Do Q q 40 0 0 20 100 200 cm /Im3 Do Q",
            Form(""),
            Image("\x10\x20\x30\x40\x50\x60\x70\x80", "/ColorSpace /DeviceGray /BitsPerComponent 8 /SMask 8 0 R"),
            Image("\xFF\xFF\xFF\xFF\xFF\xFF\xFF\xFF", "/ColorSpace /DeviceGray /BitsPerComponent 8"),
            Stream("\x00", "/Type /XObject /Subtype /Image /Width 4 /Height 2 /ImageMask true /BitsPerComponent 1"));
        PdfDictionary xobjects = Get<PdfDictionary>(document, Get<PdfDictionary>(document, document.Pages[0].Dictionary, "Resources"), "XObject");
        xobjects["Im2"] = new PdfReference(7, 0);
        xobjects["Im3"] = new PdfReference(9, 0);
        PdfPage page = document.Pages[0];

        page.AddRedaction(95, 95, 12, 30, new RedactionOptions { Fill = null });
        page.AddRedaction(95, 195, 12, 30, new RedactionOptions { Fill = null });
        page.ApplyRedactions();

        PdfDocument saved = Saved(document);
        List<ImageEvent> images = Read(saved.Pages[0]).Images;
        PdfStream softMask = Get<PdfStream>(saved, images[0].XObject!.Dictionary, "SMask");
        Assert.Equal([0x00, 0xFF, 0xFF, 0xFF, 0x00, 0xFF, 0xFF, 0xFF], softMask.GetDecodedData()); // transparent where it was cleared
        Assert.Equal([0x80, 0x80], images[1].XObject!.GetDecodedData()[..2].Select(b => (byte)(b & 0x80)));  // a stencil's 1: not painted
    }

    [Fact]
    public void An_inline_image_partly_in_an_area_becomes_an_xobject_without_those_pixels()
    {
        PdfDocument document = Opened("q 40 0 0 20 100 100 cm BI /W 4 /H 2 /CS /G /BPC 8 ID \x11\x22\x33\x44\x55\x66\x77\x88 EI Q");
        PdfPage page = document.Pages[0];

        page.AddRedaction(95, 95, 12, 30, new RedactionOptions { Fill = null });
        page.ApplyRedactions();

        ImageEvent image = Assert.Single(Read(Saved(document).Pages[0]).Images);
        Assert.NotNull(image.XObject);
        Assert.Equal([0xFF, 0x22, 0x33, 0x44, 0xFF, 0x66, 0x77, 0x88], image.XObject.GetDecodedData());
    }

    [Fact]
    public void A_form_another_page_draws_too_is_redacted_in_a_copy()
    {
        byte[] file = OpenTests.Pdf(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents 5 0 R /Resources << /XObject << /Fm1 6 0 R >> >> >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents 5 0 R /Resources << /XObject << /Fm1 6 0 R >> >> >>",
            Stream("/Fm1 Do"),
            Form("BT /F1 10 Tf 20 200 Td (Ada Lovelace was here) Tj ET"));
        PdfDocument document = PdfDocument.Open(file);

        document.Pages[0].MarkForRedaction("Ada Lovelace");
        RedactionReport report = document.ApplyRedactions();

        PdfDocument read = Saved(document);
        Assert.Equal(1, report.FormsRewritten);
        Assert.Equal("was here", read.Pages[0].ExtractText().TrimEnd());
        Assert.Equal("Ada Lovelace was here", read.Pages[1].ExtractText().TrimEnd());
    }

    [Fact]
    public void Marked_content_that_lost_text_no_longer_says_what_it_was()
    {
        PdfDocument document = Opened("/Span << /ActualText (Ada Lovelace) /Lang (en) >> BDC BT /F1 10 Tf 20 200 Td (Ada Lovelace) Tj ET EMC BT /F1 10 Tf 20 100 Td (kept) Tj ET");
        PdfPage page = document.Pages[0];

        page.MarkForRedaction("Ada Lovelace");
        page.ApplyRedactions();

        PdfDocument saved = Saved(document);
        string text = ContentOf(saved, saved.Pages[0]);
        Assert.DoesNotContain("ActualText", text, StringComparison.Ordinal);
        Assert.Contains("/Lang", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_areas_show_their_fill_and_overlay_text_and_the_marks_go()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);
        page.Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("Dear Ada Lovelace,").EndText();

        page.MarkForRedaction("Ada Lovelace", new RedactionOptions { OverlayText = "Withheld", Fill = Color.Gray(0.2), FontSize = 8 });
        page.ApplyRedactions();

        PdfPage read = Saved(document).Pages[0];
        Assert.Empty(read.Annotations);
        Assert.Contains("Withheld", read.ExtractText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Lovelace", read.ExtractText(), StringComparison.Ordinal);
        Assert.Contains(Read(read).Paths, p => p.Fill && p.FillColor.Components.SequenceEqual([0.2]));
    }

    [Fact]
    public void Content_drawn_on_an_opened_page_is_redacted_too_and_the_old_content_leaves_the_file()
    {
        PdfDocument document = Opened("BT /F1 10 Tf 20 200 Td (Ada Lovelace) Tj ET");
        PdfPage page = document.Pages[0];
        page.Content.BeginText().SetFont(StandardFont.Helvetica, 10).MoveTextPosition(20, 180).ShowText("Ada Lovelace again").EndText();

        // Text drawn here isn't in the file yet, so it isn't found: an area marks both names.
        page.AddRedaction(18, 175, 63, 40);
        page.ApplyRedactions();

        byte[] file = File(document);
        PdfDocument read = PdfDocument.Open(file);
        Assert.Equal("again", read.Pages[0].ExtractText().Trim());
        Assert.DoesNotContain("Lovelace", Encoding.Latin1.GetString(file), StringComparison.Ordinal);
    }

    [Fact]
    public void A_page_without_marks_is_left_alone()
    {
        PdfDocument document = Opened("BT /F1 10 Tf 20 200 Td (Nothing to hide) Tj ET");

        RedactionReport report = document.ApplyRedactions();

        Assert.Equal(0, report.Applied);
        Assert.Equal("BT /F1 10 Tf 20 200 Td (Nothing to hide) Tj ET", ContentOf(document, document.Pages[0]));
    }
}
