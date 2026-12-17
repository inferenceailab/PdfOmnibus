using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// <see cref="PdfPage.Underlay"/>: drawing under what a page shows (ISO 32000-1, 7.8.2, 8.4.2). On a page of an opened
/// file or an imported one, /Contents becomes [underlay, q, own streams, Q, stamp], the underlay in a q/Q pair of its
/// own; on a page PdfOmnibus makes, the underlay comes first in its one stream.
/// </summary>
public class UnderlayTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private static byte[] Saved(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    private static PdfDocument SaveAndOpen(PdfDocument document) => PdfDocument.Open(Saved(document), new PdfOpenOptions { Strict = true });

    private static string Text(PdfStream stream) => Encoding.Latin1.GetString(stream.GetDecodedData());

    private static List<string> Contents(PdfPage page, PdfDocument document) =>
        [.. ((PdfArray)page.Dictionary["Contents"]!).Select(item => Text((PdfStream)document.Objects.Resolve((PdfReference)item)))];

    // A 300 x 300 page whose own content shows "x" at (10, 10) with its font /F1 (Courier).
    private static PdfDocument OnePage(string content = "BT /F1 12 Tf 10 10 Td (x) Tj ET") => PdfDocument.Open(OpenTests.Pdf(
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>",
        $"<< /Length {content.Length} >>\nstream\n{content}\nendstream"));

    private static void PageNumber(ContentBuilder content, string text = "Page 1") =>
        content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(200, 280).ShowText(text).EndText();

    [Fact]
    public void The_underlay_goes_before_the_pages_own_content_in_a_q_and_Q_of_its_own()
    {
        PdfDocument chromium = PdfDocument.Open(Path.Combine(Fixtures, "producers", "chromium.pdf"));
        string own = Text((PdfStream)chromium.Objects.Resolve((PdfReference)chromium.Pages[0].Dictionary["Contents"]!));
        PageNumber(chromium.Pages[0].Underlay);

        PdfDocument reopened = SaveAndOpen(chromium);
        List<string> contents = Contents(reopened.Pages[0], reopened);

        Assert.Equal(4, contents.Count); // nothing drawn on top: no stamp stream
        Assert.StartsWith("q\n", contents[0], StringComparison.Ordinal);
        Assert.Contains("(Page 1) Tj", contents[0], StringComparison.Ordinal);
        Assert.EndsWith("\nQ\n", contents[0], StringComparison.Ordinal);
        Assert.Equal(["q\n", own, "\nQ\n"], contents.Skip(1));
        Assert.IsType<PdfReference>(reopened.Pages[1].Dictionary["Contents"]); // the other page is as it was
    }

    [Fact]
    public void Underlay_and_stamp_surround_the_pages_own_content()
    {
        PdfDocument document = OnePage();
        PageNumber(document.Pages[0].Underlay, "under");
        PageNumber(document.Pages[0].Content, "over");

        PdfDocument reopened = SaveAndOpen(document);
        List<string> contents = Contents(reopened.Pages[0], reopened);

        Assert.Equal(5, contents.Count);
        Assert.Contains("(under) Tj", contents[0], StringComparison.Ordinal);
        Assert.Equal(["q\n", "BT /F1 12 Tf 10 10 Td (x) Tj ET", "\nQ\n"], contents.Skip(1).Take(3));
        Assert.Contains("(over) Tj", contents[4], StringComparison.Ordinal);
        Assert.Equal("underxover", string.Concat(reopened.Pages[0].GetLetters().Select(l => l.Text))); // drawing order
    }

    [Fact]
    public void Drawing_under_after_a_save_keeps_the_page_wrapped_once()
    {
        PdfDocument document = OnePage();
        PageNumber(document.Pages[0].Content, "over");
        Saved(document);
        PageNumber(document.Pages[0].Underlay, "under");

        PdfDocument reopened = SaveAndOpen(document);
        List<string> contents = Contents(reopened.Pages[0], reopened);

        Assert.Equal(5, contents.Count);
        Assert.Contains("(under) Tj", contents[0], StringComparison.Ordinal);
        Assert.Equal("q\n", contents[1]);
        Assert.Contains("(over) Tj", contents[4], StringComparison.Ordinal);
    }

    [Fact]
    public void What_the_underlay_leaves_set_reaches_neither_the_pages_own_content_nor_the_stamp()
    {
        // No SaveState: the transformation, color and font would carry on if the underlay weren't wrapped.
        PdfDocument document = OnePage();
        document.Pages[0].Underlay.Translate(100, 100).SetFillColor(Color.Rgb(1, 0, 0))
            .BeginText().SetFont(StandardFont.Helvetica, 30).MoveTextPosition(0, 0).ShowText("u").EndText();
        document.Pages[0].Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(50, 50).ShowText("s").EndText();

        IReadOnlyList<Reading.Letter> letters = SaveAndOpen(document).Pages[0].GetLetters();

        Assert.Equal(["u", "x", "s"], letters.Select(l => l.Text));
        Assert.Equal((100, 100, 30), (letters[0].X, letters[0].Y, letters[0].FontSize));
        Assert.Equal((10, 10, 12), (letters[1].X, letters[1].Y, letters[1].FontSize));
        Assert.Equal((50, 50, 12), (letters[2].X, letters[2].Y, letters[2].FontSize));
    }

    [Fact]
    public void Content_that_changes_the_state_and_leaves_it_changed_doesnt_move_the_underlay()
    {
        // The page's own content scales everything by 2 and never restores: the underlay, drawn before it, is unaffected.
        PdfDocument document = OnePage("2 0 0 2 0 0 cm BT /F1 12 Tf 10 10 Td (x) Tj ET");
        PageNumber(document.Pages[0].Underlay, "u");

        IReadOnlyList<Reading.Letter> letters = SaveAndOpen(document).Pages[0].GetLetters();

        Assert.Equal((200, 280, 12), (letters[0].X, letters[0].Y, letters[0].FontSize));
        Assert.Equal((20, 20), (letters[1].X, letters[1].Y));
    }

    [Fact]
    public void The_underlay_shares_resource_names_with_the_content_and_takes_none_of_the_pages()
    {
        PdfDocument document = OnePage();
        PageNumber(document.Pages[0].Underlay, "under");
        PageNumber(document.Pages[0].Content, "over");

        PdfDocument reopened = SaveAndOpen(document);
        var fonts = (PdfDictionary)((PdfDictionary)reopened.Pages[0].Dictionary["Resources"]!)["Font"]!;
        List<string> contents = Contents(reopened.Pages[0], reopened);

        Assert.Equal(["F1", "F2"], fonts.Select(entry => entry.Key.Value).Order());
        Assert.Equal("Courier", ((PdfName)reopened.Objects.Resolve<PdfDictionary>(fonts["F1"])!["BaseFont"]!).Value);
        Assert.Contains("/F2 12 Tf", contents[0], StringComparison.Ordinal);
        Assert.Contains("/F2 12 Tf", contents[4], StringComparison.Ordinal);
    }

    [Fact]
    public void Imported_pages_take_an_underlay_too()
    {
        PdfDocument source = PdfDocument.Open(Path.Combine(Fixtures, "producers", "chromium.pdf"));
        var merged = new PdfDocument();
        PdfPage page = merged.ImportPage(source.Pages[0]);
        PageNumber(page.Underlay);

        PdfDocument reopened = SaveAndOpen(merged);
        List<string> contents = Contents(reopened.Pages[0], reopened);

        Assert.Contains("(Page 1) Tj", contents[0], StringComparison.Ordinal);
        Assert.Equal("q\n", contents[1]);
        Assert.Equal("\nQ\n", contents[^1]);
    }

    [Fact]
    public void On_a_new_page_the_underlay_comes_first_in_its_one_stream()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);
        page.Content.SetFillColor(Color.Gray(0.5)).Rectangle(0, 0, 100, 100).Fill();
        page.Underlay.SetFillColor(Color.Gray(0.9)).Rectangle(0, 0, 595, 842).Fill();

        PdfDocument reopened = SaveAndOpen(document);
        string content = Text((PdfStream)reopened.Objects.Resolve((PdfReference)reopened.Pages[0].Dictionary["Contents"]!));

        Assert.Equal("q\n0.9 g\n0 0 595 842 re\nf\n\nQ\n0.5 g\n0 0 100 100 re\nf\n", content);
    }

    [Fact]
    public void A_new_page_without_underlay_is_written_as_before()
    {
        var document = new PdfDocument();
        document.AddPage(PageSize.A4).Content.Rectangle(0, 0, 100, 100).Fill();

        PdfDocument reopened = SaveAndOpen(document);

        Assert.Equal("0 0 100 100 re\nf\n", Text((PdfStream)reopened.Objects.Resolve((PdfReference)reopened.Pages[0].Dictionary["Contents"]!)));
    }

    [Fact]
    public void Text_of_a_new_page_comes_underlay_first_before_saving()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);
        page.Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("content").EndText();
        page.Underlay.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 600).ShowText("underlay").EndText();

        Assert.Equal("underlaycontent", string.Concat(page.GetLetters().Select(l => l.Text)));
    }

    [Fact]
    public void An_incremental_update_appends_the_page_and_the_new_streams_only()
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Fixtures, "producers", "chromium.pdf"));
        PdfDocument document = PdfDocument.Open(original);
        PageNumber(document.Pages[0].Underlay);

        using var stream = new MemoryStream();
        document.SaveIncremental(stream);
        byte[] updated = stream.ToArray();
        PdfDocument reopened = PdfDocument.Open(updated, new PdfOpenOptions { Strict = true });
        string appended = Encoding.Latin1.GetString(updated, original.Length, updated.Length - original.Length);

        Assert.Equal(original, updated.Take(original.Length));
        Assert.Equal(5, System.Text.RegularExpressions.Regex.Count(appended, @"(?m)^\d+ \d+ obj\b")); // page, underlay, q, Q, Helvetica
        Assert.Contains("(Page 1) Tj", Contents(reopened.Pages[0], reopened)[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Redaction_takes_out_what_the_underlay_draws_in_the_area()
    {
        PdfDocument document = OnePage();
        PdfPage page = document.Pages[0];
        PageNumber(page.Underlay, "secret");
        page.AddRedaction(190, 270, 100, 25);

        page.ApplyRedactions();
        PdfDocument reopened = SaveAndOpen(document);

        List<string> contents = Contents(reopened.Pages[0], reopened);
        Assert.Equal("x", reopened.Pages[0].ExtractText().Trim());
        Assert.DoesNotContain("(", contents[0], StringComparison.Ordinal); // the underlay shows no text any more
        Assert.Equal("BT /F1 12 Tf 10 10 Td (x) Tj ET", contents[2]);
    }

    [Fact]
    public void On_a_tagged_page_of_an_opened_file_the_underlay_is_an_artifact()
    {
        PdfDocument document = PdfDocument.Open(Path.Combine(Fixtures, "producers", "qpdf-objstm.pdf"));
        PdfPage page = document.Pages[0];
        page.Underlay.BeginArtifact();
        PageNumber(page.Underlay);
        page.Underlay.EndTag();

        PdfDocument reopened = SaveAndOpen(document);
        string underlay = Contents(reopened.Pages[0], reopened)[0];

        IReadOnlyList<Reading.Letter> letters = reopened.Pages[0].GetLetters();

        Assert.StartsWith("q\n/Artifact BMC\n", underlay, StringComparison.Ordinal);
        Assert.Equal(("P", null), (letters[0].Text, letters[0].Mcid)); // the underlay's text belongs to no structure element
        Assert.Contains(letters, l => l.Mcid is not null); // the page's own text keeps its MCIDs
        Assert.Throws<InvalidOperationException>(() => page.Underlay.BeginTag(document.Structure.Root.Add("P")));
    }

    [Fact]
    public void On_a_new_page_underlay_and_content_take_marked_content_ids_from_one_count()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);
        page.Content.BeginTag(document.Structure.Root.Add("P")).BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("content").EndText().EndTag();
        page.Underlay.BeginTag(document.Structure.Root.Add("P")).BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 600).ShowText("underlay").EndText().EndTag();

        IReadOnlyList<Reading.Letter> letters = SaveAndOpen(document).Pages[0].GetLetters();

        Assert.Equal(1, letters[0].Mcid); // the underlay is drawn first but was tagged second
        Assert.Equal(0, letters[^1].Mcid);
    }
}
