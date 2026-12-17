using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Text;

// Paragraphs: TextBlock breaks text into lines where Unicode's line breaking rules (UAX #14) allow,
// then places each line: left, centered, right or justified. Justified lines get extra space after
// each space character: word spacing (Tw) with standard fonts, TJ adjustments with embedded fonts.
//
// The sample also writes textlayout.expected-text.txt, every line it drew. CI's validator checks that
// pypdf extracts each of them from textlayout.pdf.

string assets = Path.Combine(AppContext.BaseDirectory, "assets");
var document = new PdfDocument { CompressContent = false };
document.Info.Title = "PdfOmnibus text layout";
document.Info.Author = "PdfOmnibus sample";
PdfFont noto = document.EmbedFont(File.ReadAllBytes(Path.Combine(assets, "NotoSans-Regular.ttf")));

PdfPage page = document.AddPage();
ContentBuilder content = page.Content;
const double Margin = 56;
double width = page.Width - (2 * Margin);
double y = page.Height - Margin;
var drawn = new List<TextBlock>();

// Draws a block at (x, y) and returns the y below it, after a gap.
double Draw(TextBlock block, double x, double top, double gap = 10)
{
    content.DrawText(block, x, top);
    drawn.Add(block);
    return top - block.Height - gap;
}

var heading = new TextStyle(StandardFont.HelveticaBold, 10);
var body = new TextStyle(StandardFont.Helvetica, 10);

y = Draw(TextBlock.Create("PdfOmnibus text layout", new TextStyle(StandardFont.HelveticaBold, 20), width), Margin, y, gap: 8);
y = Draw(TextBlock.Create(
    "TextBlock breaks text into lines where Unicode's line breaking rules allow, then places each line. "
    + "The gray lines mark the edges each paragraph was fitted to.", body, width), Margin, y, gap: 16);

// ---------------------------------------------------------------- the four alignments, Times 10.5

const string Paragraph =
    "Lines break where a reader expects them: after spaces and hyphens, between ideographs, but never "
    + "inside a number like $(12.35) or before a closing parenthesis. Each line takes as many words as "
    + "fit, and the spaces at its end take no room.";
const double Gap = 23;
double column = (width - Gap) / 2;
(string Label, TextAlignment Alignment)[] alignments =
[
    ("Left", TextAlignment.Left), ("Right", TextAlignment.Right),
    ("Center", TextAlignment.Center), ("Justify: word spacing (Tw) for a standard font", TextAlignment.Justify),
];

for (int row = 0; row < 2; row++)
{
    double rowBottom = y;
    for (int col = 0; col < 2; col++)
    {
        var (label, alignment) = alignments[(row * 2) + col];
        double x = Margin + (col * (column + Gap));
        double top = Draw(TextBlock.Create(label, heading, column), x, y, gap: 4);
        TextBlock block = TextBlock.Create(Paragraph, new TextStyle(StandardFont.TimesRoman, 10.5) { Alignment = alignment }, column);
        Guides(x, column, top, block.Height);
        rowBottom = Math.Min(rowBottom, Draw(block, x, top, gap: 16));
    }

    y = rowBottom;
}

// ---------------------------------------------------------------- an embedded font, justified with TJ

y = Draw(TextBlock.Create(
    "Justify: TJ adjustments for an embedded font (Noto Sans), line spacing 1.2, 6 points after each paragraph",
    heading, width), Margin, y, gap: 4);
var justified = new TextStyle(noto, 10) { Alignment = TextAlignment.Justify, LineSpacing = 1.2, ParagraphSpacing = 6 };
TextBlock embedded = TextBlock.Create(
    "An embedded font shows each character as a two-byte glyph code. Word spacing (Tw) only applies to the "
    + "one-byte code 32, so it does nothing here; instead, every space is followed by a TJ adjustment that "
    + "moves the next word to the right. Copying the text still gives ordinary spaces.\n"
    + "Текст на русском языке переносится по тем же правилам. Пробелы растягиваются так, чтобы обе границы "
    + "строки были ровными, а последняя строка абзаца остаётся выровненной по левому краю.",
    justified, width);
Guides(Margin, width, y, embedded.Height);
y = Draw(embedded, Margin, y, gap: 18);

// ---------------------------------------------------------------- kerning, and a word wider than its column

double half = (width - Gap) / 2;
double kerningTop = Draw(TextBlock.Create("Kerning: the font's pairs, drawn with TJ", heading, half), Margin, y, gap: 4);
var large = new TextStyle(StandardFont.Helvetica, 26);
kerningTop = Draw(TextBlock.Create("AVATAR Wave To", large, half), Margin, kerningTop, gap: 2);
Draw(TextBlock.Create("AVATAR Wave To", large with { Kerning = true }, half), Margin, kerningTop);

double x2 = Margin + half + Gap;
double longTop = Draw(TextBlock.Create("A word wider than its column breaks between letters", heading, half), x2, y, gap: 4);
TextBlock longWord = TextBlock.Create("Donaudampfschifffahrtsgesellschaftskapitän", body, 90);
Guides(x2, 90, longTop, longWord.Height);
Draw(longWord, x2, longTop);

string path = Path.GetFullPath("textlayout.pdf");
document.Save(path);
File.WriteAllLines(Path.GetFullPath("textlayout.expected-text.txt"),
    drawn.SelectMany(block => block.Lines).Select(line => line.Text).Where(line => line.Length > 0));
Console.WriteLine($"Wrote {path}");

// Thin gray lines at the left and right edges a paragraph was fitted to.
void Guides(double x, double w, double top, double height)
{
    content.SaveState().SetStrokeColor(Color.Gray(0.75)).SetLineWidth(0.5)
        .MoveTo(x, top + 2).LineTo(x, top - height - 2)
        .MoveTo(x + w, top + 2).LineTo(x + w, top - height - 2)
        .Stroke().RestoreState();
}
