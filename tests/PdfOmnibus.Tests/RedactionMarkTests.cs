using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// Marking content for redaction (ISO 32000-1, 12.5.6.23): redaction annotations over rectangles,
/// quadrilaterals or found text, outlined until applied, with what they show once applied. Marking removes nothing.
/// </summary>
public class RedactionMarkTests
{
    private static (PdfDocument Document, PdfPage Page) Letter()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);
        page.Content.BeginText().SetFont(StandardFont.Helvetica, 12).SetLeading(16).MoveTextPosition(72, 700)
            .ShowText("Dear Ada Lovelace,").NextLineAndShowText("your account NL91 ABNA 0417 1643 00 is closed.").EndText();
        return (document, page);
    }

    private static PdfDocument Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
    }

    private static double[] Numbers(PdfObject? array) => [.. ((PdfArray)array!).Select(n => ((PdfNumber)n).ToDouble())];

    [Fact]
    public void A_rectangle_is_marked_with_a_redaction_annotation_outlined_until_applied()
    {
        var (document, page) = Letter();
        page.AddRedaction(72, 690, 100, 20, new RedactionOptions { Subject = "Personal data", Author = "Clerk" });

        PdfAnnotation mark = Assert.Single(Reopened(document).Pages[0].Annotations);
        Assert.Equal("Redact", mark.Subtype);
        Assert.Equal((72, 690, 172, 710), mark.Rectangle);
        Assert.Equal([72, 710, 172, 710, 72, 690, 172, 690], Numbers(mark.Dictionary["QuadPoints"]));
        Assert.Equal([0], Numbers(mark.Dictionary["IC"])); // filled black once applied
        Assert.Equal(("Clerk", "Personal data"), (mark.Author, mark.Subject));
        Assert.Equal(PdfAnnotationFlags.Print, mark.Flags);
        Assert.False(mark.Dictionary.ContainsKey("OverlayText"));
        Assert.True(mark.Dictionary.ContainsKey("AP"));
    }

    [Fact]
    public void The_overlay_text_its_alignment_and_repetition_are_kept_for_when_it_is_applied()
    {
        var (document, page) = Letter();
        page.AddRedaction(72, 690, 100, 20, new RedactionOptions
        {
            OverlayText = "Withheld",
            RepeatOverlay = true,
            Alignment = TextAlignment.Center,
            Fill = Color.Gray(0.2),
            FontSize = 9,
        });

        PdfAnnotation mark = Assert.Single(Reopened(document).Pages[0].Annotations);
        Assert.Equal("Withheld", ((PdfString)mark.Dictionary["OverlayText"]!).ToText());
        Assert.Equal(PdfBoolean.True, mark.Dictionary["Repeat"]);
        Assert.Equal(1, ((PdfNumber)mark.Dictionary["Q"]!).ToDouble());
        Assert.Equal("/Helv 9 Tf 1 g", ((PdfString)mark.Dictionary["DA"]!).ToText());
        Assert.Equal([0.2], Numbers(mark.Dictionary["IC"]));
    }

    [Fact]
    public void Found_text_is_marked_line_by_line_and_marking_removes_nothing()
    {
        var (document, page) = Letter();

        IReadOnlyList<PdfAnnotation> names = page.MarkForRedaction("Ada Lovelace");
        IReadOnlyList<PdfAnnotation> accounts = page.MarkForRedaction("NL91 ABNA 0417 1643 00");

        Assert.Single(names);
        Assert.Single(Assert.Single(accounts).QuadPoints);
        Assert.Empty(page.MarkForRedaction("Grace Hopper"));
        PdfPage read = Reopened(document).Pages[0];
        Assert.Equal(2, read.Annotations.Count(a => a.Subtype == "Redact"));
        Assert.Contains("Ada Lovelace", read.ExtractText(), StringComparison.Ordinal); // only marked, still there
    }

    [Fact]
    public void Flattening_leaves_redaction_marks_to_be_applied()
    {
        var (_, page) = Letter();
        page.MarkForRedaction("Ada Lovelace");
        page.AddNote(400, 700, "Check");

        Assert.Equal(1, page.FlattenAnnotations());
        Assert.Equal(["Redact"], page.Annotations.Select(a => a.Subtype));
        Assert.Throws<ArgumentException>(() => page.AddRedaction([]));
    }
}
