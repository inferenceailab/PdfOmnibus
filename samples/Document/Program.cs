using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Security;
using PdfOmnibus.Text;

// Document features: a contents page whose entries are links to the chapters, a link to a web page,
// a link back to the contents on every chapter page, bookmarks for every chapter and section, page
// labels (i for the contents, then 1, 2, 3), and how the document opens (bookmarks shown, title in
// the title bar). An appendix is a file of its own, appendix.pdf, next to this one: a link opens it at
// a name it defines, a bookmark at its first page (remote go-to actions, ISO 32000-1, 12.6.4.3).
//
// The chapters are named destinations ("chapter-1" ...): the contents links go to the names, and the
// names say where the chapters are, so a chapter could move without touching any link.
//
// The sample also writes document.expected-text.txt; CI checks that every line can be extracted, that
// every link and bookmark leads to a page of the document, a defined name, a web address or a page or
// name of appendix.pdf, and that the bookmark tree is well linked.

var document = new PdfDocument { CompressContent = false };
document.Info.Title = "PdfOmnibus document features";
document.Info.Author = "PdfOmnibus sample";
document.Info.Subject = "Links, bookmarks and metadata";
document.Info.Keywords = "PDF, links, bookmarks, XMP";
document.Info.Creator = "PdfOmnibus Document sample";

const double Margin = 72;
var title = new TextStyle(StandardFont.HelveticaBold, 22);
var heading = new TextStyle(StandardFont.HelveticaBold, 16);
var subheading = new TextStyle(StandardFont.HelveticaBold, 13);
var body = new TextStyle(StandardFont.TimesRoman, 12) { Alignment = TextAlignment.Justify, LineSpacing = 1.15, ParagraphSpacing = 6 };
var link = new TextStyle(StandardFont.Helvetica, 12);
var drawn = new List<string>();
Color blue = Color.Rgb(0.1, 0.3, 0.75);

(string Title, (string Title, string Text)[] Sections)[] chapters =
[
    ("1  The file structure",
    [
        ("1.1  Header and body",
            "The header names the PDF version. The body holds the numbered objects: numbers, strings, names, arrays, "
            + "dictionaries and streams, each written once and referred to by its number."),
        ("1.2  Cross-reference table and trailer",
            "The cross-reference table lists where each object starts. The trailer points to the document catalog, and "
            + "the last lines of the file say where the table is, so a reader starts at the end and works its way in."),
    ]),
    ("2  Pages and content streams",
    [
        ("2.1  The page tree",
            "Pages hang from a tree of page nodes, so a reader can find page 500 without reading the 499 before it."),
        ("2.2  Content streams",
            "A content stream is a list of operators: move here, draw a line, set a font, show some text. Fonts and "
            + "images are named in the page's resources and drawn by name."),
    ]),
    ("3  Links and bookmarks",
    [
        ("3.1  Annotations and destinations",
            "A link is an annotation: a rectangle on the page with an action or a destination. A destination names a "
            + "page and how to show it. Named destinations let links point to a name, so the target can move."),
        ("3.2  The outline",
            "Bookmarks form the document outline: a tree whose items link to their parent, their neighbors and their "
            + "children, and count how many items are visible below them. This chapter's bookmark starts closed."),
    ]),
];

PdfPage contents = document.AddPage();
PdfPage[] chapterPages = [.. chapters.Select(_ => document.AddPage())];
for (int i = 0; i < chapters.Length; i++)
{
    // Each chapter's name points to the top of its page.
    document.SetNamedDestination($"chapter-{i + 1}", Destination.At(chapterPages[i], left: 0, top: chapterPages[i].Height));
}

// Draws a block and returns the y below it.
double Draw(PdfPage page, TextBlock block, double top, double gap = 12)
{
    page.Content.DrawText(block, Margin, top);
    drawn.AddRange(block.Lines.Select(line => line.Text).Where(text => text.Length > 0));
    return top - block.Height - gap;
}

// Draws one line of blue, underlined text that is a link, and returns the y below it.
double DrawLink(PdfPage page, string text, double top, Action<double, double, double, double> addLink)
{
    TextBlock block = TextBlock.Create(text, link, page.Width - (2 * Margin));
    TextLine line = block.Lines[0];
    double baseline = top - line.Baseline;
    page.Content.SaveState().SetFillColor(blue).SetStrokeColor(blue);
    page.Content.DrawText(block, Margin, top);
    page.Content.SetLineWidth(0.6).MoveTo(Margin, baseline - 2).LineTo(Margin + line.Width, baseline - 2).Stroke().RestoreState();
    addLink(Margin, baseline - 4, line.Width, block.Height); // the rectangle covers the text and its underline
    drawn.Add(line.Text);
    return top - block.Height - 8;
}

// ---------------------------------------------------------------- the appendix, a file of its own

// Two pages; the second defines the name "glossary", which the contents page's link opens. Links name the file by
// its path relative to this one, so the two files can move together.
var appendix = new PdfDocument { CompressContent = false };
appendix.Info.Title = "PdfOmnibus document features: appendix";
var appendixText = new List<string>();
(string Heading, string Text)[] appendixPages =
[
    ("Appendix", "This file is linked from document.pdf, next to it: its contents page opens the glossary on the next "
        + "page, and its bookmarks open this page."),
    ("Glossary", "Destination: a page and how a viewer shows it. Named destination: a name a file maps to a "
        + "destination. Remote go-to action: what a link does that opens another file at a page or a name."),
];
foreach (var (appendixHeading, text) in appendixPages)
{
    PdfPage page = appendix.AddPage();
    double top = page.Height - Margin;
    foreach (TextBlock block in new[] { TextBlock.Create(appendixHeading, heading, page.Width - (2 * Margin)), TextBlock.Create(text, body, page.Width - (2 * Margin)) })
    {
        page.Content.DrawText(block, Margin, top);
        appendixText.AddRange(block.Lines.Select(line => line.Text).Where(line => line.Length > 0));
        top -= block.Height + 12;
    }
}

appendix.SetNamedDestination("glossary", Destination.At(appendix.Pages[1], left: 0, top: appendix.Pages[1].Height));
appendix.Save(Path.GetFullPath("appendix.pdf"));
File.WriteAllLines(Path.GetFullPath("appendix.expected-text.txt"), appendixText);
Console.WriteLine($"Wrote {Path.GetFullPath("appendix.pdf")}");

// ---------------------------------------------------------------- the contents page

double width = contents.Width - (2 * Margin);
double y = contents.Height - Margin;
y = Draw(contents, TextBlock.Create("PdfOmnibus document features", title, width), y, gap: 18);
y = Draw(contents, TextBlock.Create("Contents", heading, width), y);
for (int i = 0; i < chapters.Length; i++)
{
    string name = $"chapter-{i + 1}";
    y = DrawLink(contents, chapters[i].Title, y, (x, linkY, w, h) => contents.AddLink(x, linkY, w, h, Destination.Named(name)));
}

y = Draw(contents, TextBlock.Create(
    "Each entry above is a link to a named destination, and the viewer's bookmarks list every chapter and section. "
    + "The link below opens a web page: the ISO 32000-1 standard these features come from.", body, width), y - 12);
y = DrawLink(contents, "ISO 32000-1:2008 on iso.org", y,
    (x, linkY, w, h) => contents.AddLink(x, linkY, w, h, "https://www.iso.org/standard/51502.html"));
y = Draw(contents, TextBlock.Create(
    "The glossary is in another file, appendix.pdf, next to this one. The link below opens it at the glossary.", body, width), y - 12);
DrawLink(contents, "Appendix: glossary (appendix.pdf)", y,
    (x, linkY, w, h) => contents.AddLink(x, linkY, w, h, FileDestination.Named("appendix.pdf", "glossary")));

document.Outline.Add("Contents", Destination.Fit(contents)).IsBold = true;

// ---------------------------------------------------------------- the chapters, with a bookmark for each chapter and section

for (int i = 0; i < chapters.Length; i++)
{
    PdfPage page = chapterPages[i];
    double top = page.Height - Margin;
    OutlineItem chapter = document.Outline.Add(chapters[i].Title, Destination.Named($"chapter-{i + 1}"));
    top = Draw(page, TextBlock.Create(chapters[i].Title, heading, width), top, gap: 16);
    foreach (var (sectionTitle, text) in chapters[i].Sections)
    {
        chapter.Add(sectionTitle, Destination.At(page, left: 0, top: top + 6)); // just above the heading
        top = Draw(page, TextBlock.Create(sectionTitle, subheading, width), top, gap: 6);
        top = Draw(page, TextBlock.Create(text, body, width), top, gap: 18);
    }

    DrawLink(page, "Back to the contents", top - 6,
        (x, linkY, w, h) => page.AddLink(x, linkY, w, h, Destination.At(contents, left: 0, top: contents.Height)));
}

document.Outline.Items[^1].IsOpen = false; // the last chapter's sections start folded away
document.Outline.Add("Appendix (appendix.pdf)", FileDestination.Fit("appendix.pdf", 0));

// Page labels: the viewer calls the contents page "i" and the chapters 1, 2, 3.
document.SetPageLabel(0, PageNumberStyle.LowerRoman);
document.SetPageLabel(1, PageNumberStyle.Decimal);

// How the document opens: bookmarks shown, one continuous column, the contents page, the title in the title bar.
document.PageMode = PageMode.UseOutlines;
document.PageLayout = PageLayout.OneColumn;
document.OpenAction = Destination.Fit(contents);
document.ViewerPreferences.DisplayDocTitle = true;

string path = Path.GetFullPath("document.pdf");
document.Save(path);
File.WriteAllLines(Path.GetFullPath("document.expected-text.txt"), drawn);
Console.WriteLine($"Wrote {path}");

// The same document as a file to send: content compressed, and the file structure too (object streams and a
// cross-reference stream, PDF 1.5). Its bookmarks, links and labels are many small objects, which pack well.
document.CompressContent = true;
document.CompressStructure = true;
string compact = Path.GetFullPath("document-compact.pdf");
document.Save(compact);
Console.WriteLine($"Wrote {compact}: {new FileInfo(compact).Length} bytes instead of {new FileInfo(path).Length}");

// Encrypted copies. The first (AES-256) needs the password "open" and may only be printed; the owner password
// lifts that. The second (AES-128, for older readers) opens without a password but can't be changed or copied
// from: its encryption only carries the permissions. The .password.txt and .expected-text.txt files are for tools/validate/validate.py.
document.Encryption = new PdfEncryption("open", "owner secret", PdfPermissions.Print | PdfPermissions.PrintHighQuality);
string encrypted = Path.GetFullPath("document-encrypted.pdf");
document.Save(encrypted);
File.WriteAllText(Path.GetFullPath("document-encrypted.password.txt"), "open");
File.WriteAllLines(Path.GetFullPath("document-encrypted.expected-text.txt"), drawn);
Console.WriteLine($"Wrote {encrypted}: password \"open\", printing only");

document.Encryption = new PdfEncryption("", "owner secret", PdfPermissions.Print | PdfPermissions.PrintHighQuality | PdfPermissions.ExtractForAccessibility, EncryptionMethod.Aes128);
string restricted = Path.GetFullPath("document-restricted.pdf");
document.Save(restricted);
File.WriteAllLines(Path.GetFullPath("document-restricted.expected-text.txt"), drawn);
Console.WriteLine($"Wrote {restricted}: AES-128, no password, printing and accessibility only");

// A PDF/A-2u copy, for archiving: every font embedded with each character's Unicode (Liberation fonts stand in
// for Helvetica and Times, with the same widths, so the text stays where it was laid out), an sRGB output intent,
// the level in the XMP metadata, and no encryption. CI has veraPDF check it.
document.Encryption = null;
document.PdfA = PdfAConformance.PdfA2u;
string liberation = Path.Combine(AppContext.BaseDirectory, "assets", "liberation");
document.FontResolver = new FontRegistry()
    .AddFile("Helvetica", FontStyle.Regular, Path.Combine(liberation, "LiberationSans-Regular.ttf"))
    .AddFile("Helvetica", FontStyle.Bold, Path.Combine(liberation, "LiberationSans-Bold.ttf"))
    .AddFile("Times", FontStyle.Regular, Path.Combine(liberation, "LiberationSerif-Regular.ttf"));
string archive = Path.GetFullPath("document-pdfa-2u.pdf");
document.Save(archive);
File.WriteAllLines(Path.GetFullPath("document-pdfa-2u.expected-text.txt"), drawn);
Console.WriteLine($"Wrote {archive}: PDF/A-2u");
