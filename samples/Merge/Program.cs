using PdfOmnibus;
using PdfOmnibus.Fonts;

// Merging: a cover page of our own, then the pages of two files other programs wrote: the same small document
// printed by Word and by Chromium. Each imported page brings what it uses (content, fonts, images, its link),
// copied once however many pages share it. Bookmarks and page labels mark the three parts.
//
// Then the two printouts side by side on one landscape page, each page drawn as a form XObject at half size
// (two-up.pdf): ImportPageAsForm copies a page once, to draw at any size, as often as wanted.
//
// CI checks merged.pdf and two-up.pdf like every sample PDF: qpdf, pypdf in strict mode, the embedded fonts in
// fontTools and OTS, links, bookmarks, labels, and XMP against Info.

string assets = Path.Combine(AppContext.BaseDirectory, "assets");
PdfDocument word = PdfDocument.Open(Path.Combine(assets, "word.pdf"));
PdfDocument chromium = PdfDocument.Open(Path.Combine(assets, "chromium.pdf"));

var merged = new PdfDocument();
merged.Info.Title = "PdfOmnibus merge";
merged.Info.Author = "PdfOmnibus sample";

PdfPage cover = merged.AddPage(PageSize.A4);
string[] lines = ["One document, printed twice", $"by {word.Info.Producer}", $"and by {chromium.Info.Producer}"];
var text = cover.Content.BeginText().SetFont(StandardFont.HelveticaBold, 20).SetLeading(28).MoveTextPosition(72, 760);
foreach (string line in lines)
{
    text.ShowText(line).NextLine();
}

text.EndText();

IReadOnlyList<PdfPage> fromWord = merged.ImportPages(word.Pages);
IReadOnlyList<PdfPage> fromChromium = merged.ImportPages(chromium.Pages);

merged.Outline.Add("Cover", Destination.Fit(cover));
merged.Outline.Add("Printed by Word", Destination.Fit(fromWord[0]));
merged.Outline.Add("Printed by Chromium", Destination.Fit(fromChromium[0]));
merged.SetPageLabel(0, PageNumberStyle.None, prefix: "Cover");
merged.SetPageLabel(1, PageNumberStyle.Decimal, prefix: "Word-");
merged.SetPageLabel(1 + fromWord.Count, PageNumberStyle.Decimal, prefix: "Chromium-");
merged.PageMode = PageMode.UseOutlines;

string path = Path.GetFullPath("merged.pdf");
merged.Save(path);
File.WriteAllLines(Path.GetFullPath("merged.expected-text.txt"), lines);
Console.WriteLine($"Wrote {path}: {merged.Pages.Count} pages, labels {string.Join(", ", Enumerable.Range(0, merged.Pages.Count).Select(merged.GetPageLabel))}");

var twoUp = new PdfDocument();
twoUp.Info.Title = "PdfOmnibus two-up";
twoUp.Info.Author = "PdfOmnibus sample";
PdfPageForm left = twoUp.ImportPageAsForm(word.Pages[0]), right = twoUp.ImportPageAsForm(chromium.Pages[0]);
PdfPage sheet = twoUp.AddPage(new PageSize(PageSize.A4.Height, PageSize.A4.Width));
double half = sheet.Width / 2;
foreach (var (form, x) in (ReadOnlySpan<(PdfPageForm, double)>)[(left, 0), (right, half)])
{
    double scale = Math.Min(half / form.Width, sheet.Height / form.Height);
    sheet.Content.DrawPage(form, x + ((half - (form.Width * scale)) / 2), (sheet.Height - (form.Height * scale)) / 2, form.Width * scale, form.Height * scale);
}

string twoUpPath = Path.GetFullPath("two-up.pdf");
twoUp.Save(twoUpPath);
Console.WriteLine($"Wrote {twoUpPath}");
