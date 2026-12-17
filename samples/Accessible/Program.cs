// An accessible document, PDF/UA-1: its logical structure (headings, paragraphs, a list, a table, a figure with a
// description, a described link) in a structure tree, each part of the page content tied to its element, and what
// isn't content (rules, the page number) marked as artifacts; a title, a language, and every font embedded.
// Screen readers read it in that order; text reflows by it.
//
//     dotnet run --project samples/Accessible
//
// Writes accessible.pdf, and accessible.expected-structure.txt and accessible.expected-text.txt for
// tools/validate/validate.py: poppler must read the same structure tree, and every line of text. veraPDF checks
// PDF/UA-1 in CI.
using PdfOmnibus;
using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;
using PdfOmnibus.Structure;
using PdfOmnibus.Text;

const double Margin = 72;
string liberation = Path.Combine(AppContext.BaseDirectory, "assets", "liberation");
var document = new PdfDocument
{
    PdfUA = PdfUAConformance.PdfUA1,
    PdfA = PdfAConformance.PdfA2a, // and archivable: PDF/A-2a, the accessible level of PDF/A
    Language = "en",
    FontResolver = new FontRegistry()
        .AddFile("Helvetica", FontStyle.Regular, Path.Combine(liberation, "LiberationSans-Regular.ttf"))
        .AddFile("Helvetica", FontStyle.Bold, Path.Combine(liberation, "LiberationSans-Bold.ttf")),
};
document.Info.Title = "Reading order";
document.Info.Author = "PdfOmnibus sample";
PdfStructureElement root = document.Structure.Root;
PdfPage page = document.AddPage(PageSize.A4);
double width = page.Width - (2 * Margin);
var drawn = new List<string>();
var structure = new List<string> { "Document" };

var title = new TextStyle(StandardFont.HelveticaBold, 20);
var heading = new TextStyle(StandardFont.HelveticaBold, 14);
var body = new TextStyle(StandardFont.Helvetica, 11) { LineSpacing = 1.2 };

// Draws text as the content of a new element of the given type, under parent, and returns the y below it.
double Tagged(PdfStructureElement parent, string type, string text, TextStyle style, double x, double top, double blockWidth, int depth = 1,
    Action<PdfStructureElement>? describe = null)
{
    PdfStructureElement element = parent.Add(type);
    describe?.Invoke(element);
    structure.Add(new string(' ', 2 * depth) + type);
    TextBlock block = TextBlock.Create(text, style, blockWidth);
    page.Content.BeginTag(element).DrawText(block, x, top).EndTag();
    drawn.AddRange(block.Lines.Select(line => line.Text).Where(t => t.Length > 0));
    return top - block.Height;
}

double y = page.Height - Margin;
y = Tagged(root, "H1", "Reading order", title, Margin, y, width) - 12;
y = Tagged(root, "P", "A page shows text where it is placed; a screen reader needs to know what it is and in which order " +
    "it is read. The structure tree says so: this paragraph, the list and the table below are elements of the document, " +
    "and the rule under the heading is an artifact, which readers skip.", body, Margin, y, width) - 14;

// The rule under the heading: decoration, an artifact.
page.Content.BeginArtifact().SetLineWidth(0.5).MoveTo(Margin, page.Height - Margin - 28).LineTo(page.Width - Margin, page.Height - Margin - 28).Stroke().EndTag();

y = Tagged(root, "H2", "A list", heading, Margin, y, width) - 6;
PdfStructureElement list = root.Add("L");
structure.Add("  L");
foreach (string item in new[] { "Headings say where a part begins.", "Lists keep their items together.", "Tables name their headers." })
{
    PdfStructureElement entry = list.Add("LI");
    structure.Add("    LI");
    PdfStructureElement label = entry.Add("Lbl");
    structure.Add("      Lbl");
    page.Content.BeginTag(label).BeginText().SetFont(StandardFont.Helvetica, 11).MoveTextPosition(Margin + 6, y - 11).ShowText("•").EndText().EndTag();
    y = Tagged(entry, "LBody", item, body, Margin + 20, y, width - 20, depth: 3) - 4;
}

y -= 10;
y = Tagged(root, "H2", "A table", heading, Margin, y, width) - 8;
PdfStructureElement table = root.Add("Table");
structure.Add("  Table");
string[][] rows = [["Element", "Reads as"], ["H1, H2", "Headings"], ["P", "Paragraph"], ["Figure", "Its description"]];
double cell = width / 2, rowHeight = 20, tableTop = y;
for (int r = 0; r < rows.Length; r++)
{
    PdfStructureElement row = table.Add("TR");
    structure.Add("    TR");
    for (int c = 0; c < 2; c++)
    {
        // A header cell says what it heads: the column below it.
        Tagged(row, r == 0 ? "TH" : "TD", rows[r][c], r == 0 ? new TextStyle(StandardFont.HelveticaBold, 11) : body, Margin + (c * cell) + 6, y - 4, cell - 12, depth: 3,
            describe: r == 0 ? header => header.SetAttribute("Table", "Scope", new PdfName("Column")) : null);
    }

    y -= rowHeight;
}

// The table's lines: artifacts too.
page.Content.BeginArtifact().SetLineWidth(0.5);
for (int r = 0; r <= rows.Length; r++)
{
    page.Content.MoveTo(Margin, tableTop - (r * rowHeight)).LineTo(Margin + width, tableTop - (r * rowHeight));
}

page.Content.MoveTo(Margin, tableTop).LineTo(Margin, y).MoveTo(Margin + cell, tableTop).LineTo(Margin + cell, y)
    .MoveTo(Margin + width, tableTop).LineTo(Margin + width, y).Stroke().EndTag();

// A figure: drawn shapes, read by their description.
y -= 24;
PdfStructureElement figure = root.Add("Figure");
figure.AlternateText = "Three squares, blue, green and red, in a row.";
structure.Add("  Figure");
page.Content.BeginTag(figure);
Color[] colors = [Color.Rgb(0.2, 0.4, 0.8), Color.Rgb(0.2, 0.7, 0.3), Color.Rgb(0.85, 0.25, 0.2)];
for (int i = 0; i < 3; i++)
{
    page.Content.SetFillColor(colors[i]).Rectangle(Margin + (i * 60), y - 50, 50, 50).Fill();
}

page.Content.EndTag();
y -= 66;
y = Tagged(root, "P", "The figure above is read by its description: it has no text of its own.", body, Margin, y, width) - 10;

// A link: its text in a Link element, which the link annotation is part of too, with a description.
PdfStructureElement paragraph = root.Add("P");
structure.Add("  P");
PdfStructureElement linkElement = paragraph.Add("Link");
structure.Add("    Link");
TextBlock linkText = TextBlock.Create("PDF/UA at the PDF Association", body, width);
page.Content.BeginTag(linkElement).SaveState().SetFillColor(Color.Rgb(0.1, 0.3, 0.8)).DrawText(linkText, Margin, y).RestoreState().EndTag();
drawn.Add(linkText.Lines[0].Text);
LinkAnnotation link = page.AddLink(Margin, y - linkText.Height, linkText.Lines[0].Width, linkText.Height, "https://pdfa.org/resource/pdfua-in-a-nutshell/");
link.Description = "Opens PDF/UA in a nutshell, on the PDF Association's website";
linkElement.AddAnnotation(link);

// The page number: an artifact.
page.Content.BeginArtifact().BeginText().SetFont(StandardFont.Helvetica, 9).MoveTextPosition(page.Width / 2, 40).ShowText("1").EndText().EndTag();

string output = Path.GetFullPath("accessible.pdf");
document.Save(output);
File.WriteAllLines(Path.GetFullPath("accessible.expected-structure.txt"), structure);
File.WriteAllLines(Path.GetFullPath("accessible.expected-text.txt"), drawn);
Console.WriteLine($"Wrote {output}: PDF/UA-1, {structure.Count} structure elements");
