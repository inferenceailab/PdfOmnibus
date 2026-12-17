using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

// Embedded TrueType fonts: text in any script the font file covers, here Latin, Greek and Cyrillic
// with Noto Sans (SIL Open Font License, see assets/OFL.txt). Only the glyphs used are embedded,
// and a ToUnicode map makes every line copyable and searchable.
//
// Then the same with an .otf font, whose glyphs are CFF outlines: PdfLib Sample Sans, Noto Sans redrawn that
// way by tools/fixtures/make_otf_sample.py. It is saved as PDF/A-2u, which veraPDF checks in CI.
//
// The sample also writes fonts.expected-text.txt and fonts-otf.expected-text.txt, the lines it drew. CI's
// validator checks that pypdf extracts each of them exactly from fonts.pdf and fonts-otf.pdf.

string assets = Path.Combine(AppContext.BaseDirectory, "assets");
var fonts = new FontRegistry()
    .AddFile("Noto Sans", FontStyle.Regular, Path.Combine(assets, "NotoSans-Regular.ttf"))
    .AddFile("Noto Sans", FontStyle.Bold, Path.Combine(assets, "NotoSans-Bold.ttf"));

// Content stays uncompressed so the 2-byte glyph codes and the ToUnicode map are readable in a
// text editor; the font programs themselves are always compressed.
var document = new PdfDocument { CompressContent = false };
document.Info.Title = "PdfOmnibus fonts";
document.Info.Author = "PdfOmnibus sample";

PdfFont regular = document.EmbedFont(fonts, "Noto Sans");
PdfFont bold = document.EmbedFont(fonts, "Noto Sans", FontStyle.Bold);

const string Title = "PdfOmnibus fonts: embedded TrueType";
string[] pangrams =
[
    "English: The quick brown fox jumps over the lazy dog.",
    "Deutsch: Zwölf Boxkämpfer jagen Viktor quer über den großen Sylter Deich.",
    "Français: Portez ce vieux whisky au juge blond qui fume.",
    "Ελληνικά: Ξεσκεπάζω την ψυχοφθόρα βδελυγμία.",
    "Русский: Съешь же ещё этих мягких французских булок, да выпей же чаю.",
    "Українська: Чуєш їх, доцю, га? Кумедна ж ти, прощайся без ґольфів!",
    "Symbols: € £ ¥ © ® ™ ± × ÷ π Ω µ ½ ¾",
];
const string BoldLine = "Noto Sans Bold is a second font, with its own subset.";
const string Centered = "Centered with PdfFont.MeasureText";
const string CopyHint = "Select and copy any line: the ToUnicode map turns glyphs back into text.";
string missingNote = $"Noto Sans has no math symbols: CanShow(\"\\u221E\") is {regular.CanShow("\u221E")}.";

PdfPage page = document.AddPage(PageSize.A4);
ContentBuilder content = page.Content;

content
    .BeginText()
    .SetFont(bold, 20)
    .SetTextMatrix(1, 0, 0, 1, 50, page.Height - 70)
    .ShowText(Title)
    .SetFont(regular, 12)
    .SetLeading(20)
    .NextLine();
foreach (string line in pangrams)
{
    content.NextLineAndShowText(line);
}

content
    .NextLine()
    .SetFont(bold, 12)
    .NextLineAndShowText(BoldLine)
    .SetFont(regular, 12)
    .NextLineAndShowText(CopyHint)
    .NextLineAndShowText(missingNote)
    .EndText();

// Measure first, then place: the line's middle lands on the page's middle.
content
    .BeginText()
    .SetFont(regular, 14)
    .SetTextMatrix(1, 0, 0, 1, (page.Width - regular.MeasureText(Centered, 14)) / 2, page.Height - 370)
    .ShowText(Centered)
    .EndText();

string path = Path.GetFullPath("fonts.pdf");
document.Save(path);
File.WriteAllLines(Path.GetFullPath("fonts.expected-text.txt"), [Title, .. pangrams, BoldLine, CopyHint, missingNote, Centered]);
Console.WriteLine($"Wrote {path}");

// An .otf font is embedded the same way: EmbedFont reads TrueType and CFF outlines alike.
var otfDocument = new PdfDocument { PdfA = PdfAConformance.PdfA2u };
otfDocument.Info.Title = "PdfOmnibus fonts: embedded OpenType with CFF outlines";
otfDocument.Info.Author = "PdfOmnibus sample";
PdfFont sans = otfDocument.EmbedFont(File.ReadAllBytes(Path.Combine(assets, "PdfLibSampleSans-Regular.otf")));

const string OtfTitle = "PdfOmnibus fonts: embedded OpenType with CFF outlines";
const string OtfNote = "PdfLib Sample Sans is an .otf font: CFF outlines, embedded as a CIDFontType0 subset.";
ContentBuilder otf = otfDocument.AddPage(PageSize.A4).Content;
otf.BeginText().SetFont(sans, 16).SetTextMatrix(1, 0, 0, 1, 50, PageSize.A4.Height - 70).ShowText(OtfTitle)
    .SetFont(sans, 12).SetLeading(20).NextLine().NextLineAndShowText(OtfNote).NextLine();
foreach (string line in pangrams)
{
    otf.NextLineAndShowText(line);
}

otf.EndText();
string otfPath = Path.GetFullPath("fonts-otf.pdf");
otfDocument.Save(otfPath);
File.WriteAllLines(Path.GetFullPath("fonts-otf.expected-text.txt"), [OtfTitle, OtfNote, .. pangrams]);
Console.WriteLine($"Wrote {otfPath}");
