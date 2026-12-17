using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

namespace Snippets;

/// <summary>The examples of docs/site/guide/editing.md, on files the getting-started examples wrote.</summary>
internal static class Editing
{
    public static void Run()
    {
        #region editing
        PdfDocument document = PdfDocument.Open("report.pdf");
        document.Info.Title = "The report, edited";
        document.MovePage(document.Pages.Count - 1, 0);   // the last page first
        document.RemovePage(1);
        document.Outline.Add("Start", Destination.Fit(document.Pages[0]));
        document.Save("report-edited.pdf");
        #endregion

        #region merging
        PdfDocument merged = new PdfDocument();
        merged.ImportPages(PdfDocument.Open("hello.pdf").Pages);
        merged.ImportPages(PdfDocument.Open("report.pdf").Pages);  // fonts, images and links come along
        merged.Save("merged.pdf");
        #endregion

        #region links-to-files
        // A chapter kept as a file of its own, and a contents file whose link and bookmark open it.
        PdfDocument chapter = new PdfDocument();
        chapter.ImportPages(PdfDocument.Open("report.pdf").Pages);
        chapter.SetNamedDestination("summary", Destination.Fit(chapter.Pages[0]));
        chapter.Save("chapter-1.pdf");

        PdfDocument contents = new PdfDocument();
        PdfPage entry = contents.AddPage();
        entry.Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("1  Summary").EndText();
        entry.AddLink(72, 696, 100, 16, FileDestination.Named("chapter-1.pdf", "summary"));  // next to contents.pdf
        contents.Outline.Add("Chapter 1", FileDestination.Fit("chapter-1.pdf", 0));         // its first page
        contents.Save("contents.pdf");
        #endregion

        #region stamping
        // Drawn on top of what each page already shows.
        PdfDocument stamped = PdfDocument.Open("report.pdf");
        foreach (PdfPage page in stamped.Pages)
        {
            page.Content.SaveState()
                .Translate(page.Left + (page.Width / 2), page.Bottom + (page.Height / 2)).Rotate(45)
                .SetFillColor(Color.Rgb(0.8, 0.1, 0.1)).SetFillOpacity(0.25)
                .BeginText().SetFont(StandardFont.HelveticaBold, 72).MoveTextPosition(-130, -25).ShowText("DRAFT").EndText()
                .RestoreState();
        }

        stamped.Save("report-draft.pdf");
        #endregion

        #region underlay
        // Drawn under what each page already shows: the page's own text covers it.
        PdfDocument numbered = PdfDocument.Open("report.pdf");
        for (int i = 0; i < numbered.Pages.Count; i++)
        {
            PdfPage page = numbered.Pages[i];
            page.Underlay.SetFillColor(Color.Gray(0.6))
                .BeginText().SetFont(StandardFont.Helvetica, 10)
                .MoveTextPosition(page.Left + page.Width - 72, page.Bottom + 24).ShowText($"Page {i + 1}").EndText();
        }

        numbered.Save("report-numbered.pdf");
        #endregion

        #region incremental
        // The original bytes stay as they were; the changes are appended. Signed files need this.
        PdfDocument updated = PdfDocument.Open("hello.pdf");
        updated.Info.Subject = "Updated in place";
        updated.SaveIncremental("hello-updated.pdf");
        #endregion
    }
}
