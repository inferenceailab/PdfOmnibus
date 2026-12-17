using PdfOmnibus;
using PdfOmnibus.Fonts;

// Editing a PDF another program wrote: a two-page document Chromium printed. PdfOmnibus opens it, changes what
// the code below changes, and saves it in full, keeping everything else exactly as Chromium wrote it: its
// pages, fonts, images and link, and the first half of its file identifier.
//
// CI checks edited.pdf like every sample PDF (qpdf, pypdf in strict mode, links, bookmarks, labels, XMP
// against Info), and that the added page's text can be extracted.

string source = Path.Combine(AppContext.BaseDirectory, "assets", "chromium.pdf");
PdfDocument document = PdfDocument.Open(source);
Console.WriteLine($"Opened {Path.GetFileName(source)}: {document.Pages.Count} pages, \"{document.Info.Title}\", made by {document.Info.Producer}");

// New metadata. The file had no XMP; saving writes it from Info, because Info changed.
document.Info.Title = "Edited with PdfOmnibus";
document.Info.Author = "PdfOmnibus sample";
document.Info.ModificationDate = DateTimeOffset.Now;

// A page of our own at the end, then bookmarks and page labels for all three.
PdfPage notes = document.AddPage(PageSize.A4);
string[] lines = ["Notes added by PdfOmnibus", "The two pages before this one are Chromium's, unchanged."];
var content = notes.Content.BeginText().SetFont(StandardFont.Helvetica, 14).SetLeading(20).MoveTextPosition(72, 770);
foreach (string line in lines)
{
    content.ShowText(line).NextLine();
}

content.EndText();

document.Outline.Add("Reading real files", Destination.Fit(document.Pages[0]));
document.Outline.Add("Second page", Destination.Fit(document.Pages[1]));
document.Outline.Add("Notes", Destination.Fit(notes));
document.SetPageLabel(0, PageNumberStyle.Decimal);
document.SetPageLabel(2, PageNumberStyle.None, prefix: "Notes");
document.PageMode = PageMode.UseOutlines;

string path = Path.GetFullPath("edited.pdf");
document.Save(path);
File.WriteAllLines(Path.GetFullPath("edited.expected-text.txt"), lines);
Console.WriteLine($"Wrote {path}: {document.Pages.Count} pages, labels {string.Join(", ", Enumerable.Range(0, document.Pages.Count).Select(document.GetPageLabel))}");

// The same edits as an incremental update (7.5.6): Chromium's file byte for byte, then only what changed, a
// cross-reference section for it and a trailer pointing back. This is how signed documents stay signed.
string incremental = Path.GetFullPath("edited-incremental.pdf");
document.SaveIncremental(incremental);
File.WriteAllLines(Path.GetFullPath("edited-incremental.expected-text.txt"), lines);
Console.WriteLine($"Wrote {incremental}: {new FileInfo(source).Length} bytes of the original, then {new FileInfo(incremental).Length - new FileInfo(source).Length} of changes");
