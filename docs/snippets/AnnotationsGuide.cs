using PdfOmnibus;
using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

namespace Snippets;

/// <summary>The examples of docs/site/guide/annotations.md.</summary>
internal static class AnnotationsGuide
{
    public static void Run()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);
        page.Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 700)
            .ShowText("Sales rose by twelve percent in the third quarter.").EndText();

        #region markup
        var reviewer = new MarkupOptions { Author = "Reviewer", Subject = "Review" };

        // Mark text where the page shows it: one annotation per place, one quadrilateral per line.
        page.MarkText(PdfTextMarkupType.Highlight, "twelve percent", reviewer);

        // A note, and a reply to it; free text written on the page.
        PdfAnnotation note = page.AddNote(500, 700, "Which months does the quarter cover?", reviewer);
        page.AddReply(note, "July to September.", reviewer with { Author = "Author" });
        page.AddFreeText(72, 600, 200, 40, "Add the target for comparison.", reviewer with { Color = Color.Rgb(0.7, 0, 0) });
        #endregion

        #region shapes
        page.AddSquare(72, 400, 200, 120, reviewer, borderWidth: 1.5, dash: [5, 3]);
        page.AddLine(400, 560, 280, 470, reviewer, end: PdfLineEnding.ClosedArrow, interior: Color.Black);
        page.AddInk([[(320, 420), (330, 440), (340, 418), (350, 444)]], reviewer);
        page.AddStamp(400, 300, 140, 44, PdfStampName.Approved, reviewer);
        document.Save("reviewed.pdf");
        #endregion

        #region read
        foreach (PdfAnnotation annotation in PdfDocument.Open("reviewed.pdf").Pages[0].Annotations)
        {
            Console.WriteLine($"{annotation.Subtype} by {annotation.Author}: {annotation.Contents} ({annotation.Replies.Count} replies)");
        }
        #endregion

        #region flatten
        // Every form field but signatures, and every annotation but links, drawn into the pages and removed.
        PdfDocument copy = PdfDocument.Open("reviewed.pdf");
        int drawn = copy.Flatten();
        copy.Save("reviewed-flat.pdf");
        Console.WriteLine($"{drawn} drawn into the pages");
        #endregion
    }
}
