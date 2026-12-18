using PdfOmnibus;
using PdfOmnibus.Annotations;
using PdfOmnibus.Fonts;

namespace Snippets;

/// <summary>The examples of docs/site/guide/redaction.md.</summary>
internal static class RedactionGuide
{
    public static void Run()
    {
        var document = new PdfDocument { Info = { Title = "Letter to Ada Lovelace" } };
        PdfPage page = document.AddPage(PageSize.A4);
        page.Content.BeginText().SetFont(StandardFont.Helvetica, 11).SetLeading(16).MoveTextPosition(72, 700)
            .ShowText("Dear Ada Lovelace,")
            .NextLineAndShowText("we have closed your account NL91 ABNA 0417 1643 00.").EndText();
        document.Save("letter.pdf");

        #region mark
        // Mark what is to go: text wherever the page shows it, or an area. Nothing is removed yet.
        PdfDocument letter = PdfDocument.Open("letter.pdf");
        PdfPage first = letter.Pages[0];
        first.MarkForRedaction("Ada Lovelace");
        first.MarkForRedaction("NL91 ABNA 0417 1643 00", new RedactionOptions { OverlayText = "Withheld" });
        first.AddRedaction(72, 600, 150, 50); // an area: whatever is drawn there
        letter.Save("letter-marked.pdf"); // for review: each mark shows as a red outline
        #endregion

        #region apply
        // Apply the marks: their content leaves the file, the areas are filled, the marks go.
        PdfDocument marked = PdfDocument.Open("letter-marked.pdf");
        RedactionReport report = marked.ApplyRedactions(new RedactionCleanup { RemoveMetadata = true });
        marked.Save("letter-redacted.pdf"); // a whole file: never SaveIncremental

        Console.WriteLine($"{report.GlyphsRemoved} glyphs, {report.ImagesRemoved + report.ImagesCleared} images");
        foreach (string warning in report.Warnings)
        {
            Console.WriteLine(warning); // where removed text still is, and what else may give it away
        }
        #endregion

        #region sanitize
        // Metadata, attachments and scripts out, nothing redacted: for a document you share as it is.
        PdfDocument shared = PdfDocument.Open("letter.pdf");
        shared.Sanitize(new RedactionCleanup { RemoveMetadata = true, RemoveAttachments = true, RemoveJavaScript = true });
        shared.Save("letter-shared.pdf");
        #endregion

        #region lines
        // A redacted word keeps its width, which can tell one name from another: redact its whole line.
        first.MarkForRedaction("Lovelace", new RedactionOptions { WholeLines = true });
        #endregion
    }
}
