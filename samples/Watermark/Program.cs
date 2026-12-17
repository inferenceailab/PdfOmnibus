using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

// Stamping pages another program wrote: a watermark across every page of a document Chromium printed (and
// qpdf packed into object streams), and a footer under it. What is drawn on a page of an opened file goes on
// top of its content, which PdfOmnibus wraps in q/Q so nothing it left behind (a transformation, a color) moves or
// tints the stamp. The page's own resources keep their names; the stamp's font gets a name of its own.
// Underlay draws under the page's content instead: a pale band across the top, with a line in it, that the
// page's own text and tables cover.
//
// CI checks watermarked.pdf like every sample PDF (qpdf, pypdf in strict mode, the embedded fonts in fontTools
// and OTS, the link, XMP against Info), and that every footer can be extracted. CI also stamps every page of
// the pdf.js corpus this way before saving it (tools/corpus).

PdfDocument document = PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "assets", "document.pdf"));
document.Info.Title = "Watermarked with PdfOmnibus";

var footers = new List<string>();
for (int i = 0; i < document.Pages.Count; i++)
{
    PdfPage page = document.Pages[i];
    double centerX = page.Left + (page.Width / 2), centerY = page.Bottom + (page.Height / 2);

    // DRAFT across the middle, at 45 degrees, a quarter opaque.
    page.Content.SaveState()
        .Translate(centerX, centerY).Rotate(45)
        .SetFillColor(Color.Rgb(0.8, 0.1, 0.1)).SetFillOpacity(0.25)
        .BeginText().SetFont(StandardFont.HelveticaBold, 96).MoveTextPosition(-170, -34).ShowText("DRAFT").EndText()
        .RestoreState();

    // Under the page's content: a pale band across the top, and a line in it, right-aligned.
    string sheet = $"Review copy, sheet {i + 1}";
    double top = page.Bottom + page.Height;
    page.Underlay.SetFillColor(Color.Rgb(1, 0.96, 0.75)).Rectangle(page.Left, top - 90, page.Width, 90).Fill()
        .SetFillColor(Color.Gray(0.45))
        .BeginText().SetFont(StandardFont.HelveticaOblique, 10)
        .MoveTextPosition(page.Left + page.Width - 28 - StandardFontMetrics.For(StandardFont.HelveticaOblique).MeasureText(sheet, 10), top - 18).ShowText(sheet).EndText();
    footers.Add(sheet);

    string footer = $"Stamped by PdfOmnibus, page {i + 1} of {document.Pages.Count}";
    page.Content.BeginText().SetFont(StandardFont.Helvetica, 9).MoveTextPosition(page.Left + 72, page.Bottom + 24).ShowText(footer).EndText();
    footers.Add(footer);
}

string path = Path.GetFullPath("watermarked.pdf");
document.Save(path);
File.WriteAllLines(Path.GetFullPath("watermarked.expected-text.txt"), footers);
Console.WriteLine($"Wrote {path}: {document.Pages.Count} pages stamped");
