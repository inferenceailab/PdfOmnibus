using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// Drawing on pages of opened files and imported pages: the stamp goes on top, the page's own content is
/// wrapped in q/Q, and resource names never collide with the page's (ISO 32000-1, 8.4, 7.8). CI also stamps
/// every page of the pdf.js corpus before saving it (tools/corpus).
/// </summary>
public class StampTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private static PdfDocument SaveAndOpen(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
    }

    private static string Text(PdfStream stream) => Encoding.Latin1.GetString(stream.GetDecodedData());

    private static List<PdfStream> Contents(PdfPage page, PdfDocument document) =>
        [.. ((PdfArray)page.Dictionary["Contents"]!).Select(item => (PdfStream)document.Objects.Resolve((PdfReference)item))];

    private static void Watermark(PdfPage page) => page.Content.SaveState()
        .Translate(page.Left + (page.Width / 2), page.Bottom + (page.Height / 2)).Rotate(45)
        .SetFillColor(Color.Rgb(0.8, 0, 0)).SetFillOpacity(0.3)
        .BeginText().SetFont(StandardFont.HelveticaBold, 60).MoveTextPosition(-100, 0).ShowText("DRAFT").EndText()
        .RestoreState();

    [Fact]
    public void The_stamp_goes_on_top_of_the_pages_own_content_wrapped_in_q_and_Q()
    {
        PdfDocument chromium = PdfDocument.Open(Path.Combine(Fixtures, "producers", "chromium.pdf"));
        string own = Text((PdfStream)chromium.Objects.Resolve((PdfReference)chromium.Pages[0].Dictionary["Contents"]!));
        Watermark(chromium.Pages[0]);

        PdfDocument reopened = SaveAndOpen(chromium);
        List<PdfStream> contents = Contents(reopened.Pages[0], reopened);

        Assert.Equal(["q\n", own, "\nQ\n"], contents.Take(3).Select(Text));
        Assert.Contains("(DRAFT) Tj", Text(contents[3]), StringComparison.Ordinal);
        Assert.IsType<PdfReference>(reopened.Pages[1].Dictionary["Contents"]); // the other page is as it was
    }

    [Fact]
    public void Saving_twice_wraps_once()
    {
        PdfDocument document = PdfDocument.Open(Path.Combine(Fixtures, "producers", "chromium.pdf"));
        Watermark(document.Pages[0]);
        SaveAndOpen(document);
        document.Pages[0].Content.BeginText().SetFont(StandardFont.Helvetica, 10).ShowText("more").EndText();

        PdfDocument reopened = SaveAndOpen(document);
        List<PdfStream> contents = Contents(reopened.Pages[0], reopened);

        Assert.Equal(4, contents.Count);
        Assert.Contains("(more) Tj", Text(contents[3]), StringComparison.Ordinal);
    }

    // Two pages sharing /Resources through a reference, with a font named /F1; a third inheriting /Resources.
    private static PdfDocument Shared() => PdfDocument.Open(OpenTests.Pdf(
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R 4 0 R 8 0 R] /Count 3 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [100 200 400 600] /Resources 5 0 R /Contents 7 0 R >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Resources 5 0 R /Contents 7 0 R >>",
        "<< /Font << /F1 6 0 R >> >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>",
        "<< /Length 31 >>\nstream\nBT /F1 12 Tf 10 10 Td (x) Tj ET\nendstream",
        "<< /Type /Pages /Parent 2 0 R /Kids [9 0 R] /Count 1 /Resources << /Font << /F1 6 0 R >> >> /MediaBox [0 0 200 200] >>",
        "<< /Type /Page /Parent 8 0 R /Contents 7 0 R >>"));

    [Fact]
    public void New_resource_names_never_collide_and_other_pages_keep_theirs()
    {
        PdfDocument document = Shared();
        document.Pages[0].Content.BeginText().SetFont(StandardFont.Helvetica, 12).ShowText("stamp").EndText();
        document.Pages[2].Content.BeginText().SetFont(StandardFont.Helvetica, 12).ShowText("stamp").EndText();

        PdfDocument reopened = SaveAndOpen(document);
        PdfDictionary Fonts(int page) => reopened.Objects.Resolve<PdfDictionary>(reopened.Objects.Resolve<PdfDictionary>(
            reopened.Pages[page].Dictionary["Resources"] ?? reopened.Pages[page].InheritedEntry("Resources"))!["Font"])!;

        Assert.Equal(["F1", "F2"], Fonts(0).Select(e => e.Key.Value));      // its own copy: Courier kept, Helvetica beside it
        Assert.Contains("/F2 12 Tf", Text(Contents(reopened.Pages[0], reopened)[3]), StringComparison.Ordinal);
        Assert.Equal(["F1"], Fonts(1).Select(e => e.Key.Value));            // the page it shared them with: unchanged
        Assert.IsType<PdfReference>(reopened.Pages[1].Dictionary["Resources"]);
        Assert.Equal(["F1", "F2"], Fonts(2).Select(e => e.Key.Value));      // inherited ones copied onto the page first
    }

    [Fact]
    public void Left_and_bottom_are_where_the_media_box_starts()
    {
        PdfDocument document = Shared();

        Assert.Equal((100.0, 200.0, 300.0, 400.0), (document.Pages[0].Left, document.Pages[0].Bottom, document.Pages[0].Width, document.Pages[0].Height));
        Assert.Equal((0.0, 0.0), (new PdfDocument().AddPage().Left, new PdfDocument().AddPage().Bottom));
    }

    [Fact]
    public void Imported_pages_can_be_stamped_too()
    {
        PdfDocument word = PdfDocument.Open(Path.Combine(Fixtures, "producers", "word.pdf"));
        var merged = new PdfDocument();
        foreach (PdfPage page in merged.ImportPages(word.Pages))
        {
            Watermark(page);
        }

        PdfDocument reopened = SaveAndOpen(merged);

        Assert.All(reopened.Pages, page => Assert.Contains("(DRAFT) Tj", Text(Contents(page, reopened)[^1]), StringComparison.Ordinal));
    }

    [Fact]
    public void Links_go_into_an_opened_pages_own_annotations()
    {
        PdfDocument document = PdfDocument.Open(Path.Combine(Fixtures, "producers", "chromium.pdf"));
        int before = document.Objects.Resolve<PdfArray>(document.Pages[0].Dictionary["Annots"])!.Count;

        document.Pages[0].AddLink(10, 10, 50, 20, "https://example.org/");
        PdfDocument reopened = SaveAndOpen(document);

        Assert.Equal(before + 1, reopened.Objects.Resolve<PdfArray>(reopened.Pages[0].Dictionary["Annots"])!.Count);
    }
}
