using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Shaping.HarfBuzz;
using PdfOmnibus.Text;

// Shaping: turning text into the right glyphs in the right places. PdfOmnibus's default shaper draws one
// glyph per character, which is all Latin, Greek and Cyrillic need. Other scripts need more: Arabic
// letters join and change shape, and run right to left; Devanagari vowel signs move before their
// consonant and consonants merge into conjuncts. The optional package PdfOmnibus.Shaping.HarfBuzz plugs the
// HarfBuzz engine into the layout; PdfOmnibus itself stays free of native libraries.
//
// Each script is shown twice: a few words without shaping, then the whole text with HarfBuzz. The
// sample also writes shaping.expected-text.txt, the text of every shaped line: CI checks that it
// copies out of the PDF in reading order (glyphs drawn out of that order carry it as /ActualText).

string assets = Path.Combine(AppContext.BaseDirectory, "assets");
var document = new PdfDocument { CompressContent = false };
document.Info.Title = "PdfOmnibus shaping";
document.Info.Author = "PdfOmnibus sample";
PdfFont Embed(string file) => document.EmbedFont(File.ReadAllBytes(Path.Combine(assets, file)));
PdfFont latin = Embed("NotoSans-Regular.ttf");
PdfFont arabic = Embed("NotoSansArabic-Regular.ttf");
PdfFont devanagari = Embed("NotoSansDevanagari-Regular.ttf");
PdfFont hebrew = Embed("NotoSansHebrew-Regular.ttf");

using var harfBuzz = new HarfBuzzShaper();
PdfPage page = document.AddPage();
ContentBuilder content = page.Content;
const double Margin = 56;
double width = page.Width - (2 * Margin);
double y = page.Height - Margin;
var copied = new List<string>();

double Draw(TextBlock block, double top, double gap = 6, bool expect = false)
{
    content.DrawText(block, Margin, top);
    if (expect)
    {
        copied.AddRange(block.Lines.Select(line => line.Text).Where(line => line.Length > 0));
    }

    return top - block.Height - gap;
}

var heading = new TextStyle(StandardFont.HelveticaBold, 11);
var label = new TextStyle(StandardFont.Helvetica, 9);
y = Draw(TextBlock.Create("PdfOmnibus shaping with HarfBuzz", new TextStyle(StandardFont.HelveticaBold, 20), width), y, gap: 8);
y = Draw(TextBlock.Create(
    "Each script is set twice: a few words with PdfOmnibus's default shaper, one glyph per character; then the "
    + "whole text with HarfBuzzShaper from the PdfOmnibus.Shaping.HarfBuzz package.", new TextStyle(StandardFont.Helvetica, 10), width), y, gap: 18);

// Draws one script: a heading, a few words without shaping, then the whole text with HarfBuzz.
void Compare(string title, string excerpt, string text, PdfFont font, double size, TextAlignment alignment, bool kerning = false)
{
    y = Draw(TextBlock.Create(title, heading, width), y);
    var style = new TextStyle(font, size) { Alignment = alignment, Kerning = kerning, LineSpacing = 1.1 };
    y = Draw(TextBlock.Create("Without shaping", label, width), y, gap: 2);
    y = Draw(TextBlock.Create(excerpt, style, width), y, gap: 8);
    y = Draw(TextBlock.Create("With HarfBuzz", label, width), y, gap: 2);
    y = Draw(TextBlock.Create(text, style with { Shaper = harfBuzz }, width), y, gap: 18, expect: true);
}

Compare("Latin: ligatures (fi, ffi, fl) and kerning from the font's GPOS table",
    "office, fly, fjord, AVATAR, Wave",
    "The official office staff fly a flag over the fjord. AVATAR, Wave, Tokyo, Yoga.",
    latin, 16, TextAlignment.Left, kerning: true);

Compare("Arabic: letters join to their neighbors, and the line runs right to left",
    "\x0627\x0644\x0646\x0635 \x0627\x0644\x0639\x0631\x0628\x064A",
    "\x0627\x0644\x0646\x0635 \x0627\x0644\x0639\x0631\x0628\x064A \x064A\x0643\x062A\x0628 \x0645\x0646 "
    + "\x0627\x0644\x064A\x0645\x064A\x0646 \x0625\x0644\x0649 \x0627\x0644\x064A\x0633\x0627\x0631\x060C "
    + "\x0648\x062A\x062A\x0635\x0644 \x0627\x0644\x062D\x0631\x0648\x0641 \x0628\x0628\x0639\x0636\x0647\x0627 "
    + "\x062D\x0633\x0628 \x0645\x0648\x0642\x0639\x0647\x0627 \x0641\x064A \x0627\x0644\x0643\x0644\x0645\x0629",
    arabic, 16, TextAlignment.Right);

Compare("Devanagari: vowel signs move before their consonant, consonants form conjuncts",
    "\x0932\x093F\x092A\x093F \x0915\x094D\x0937 \x0939\x093F\x0928\x094D\x0926\x0940",
    "\x092F\x0939 \x092A\x093E\x0920 \x0926\x0947\x0935\x0928\x093E\x0917\x0930\x0940 \x0932\x093F\x092A\x093F "
    + "\x092E\x0947\x0902 \x0932\x093F\x0916\x093E \x0917\x092F\x093E \x0939\x0948\x0964 "
    + "\x0915\x094D\x0937 \x0924\x094D\x0930 \x091C\x094D\x091E \x0939\x093F\x0928\x094D\x0926\x0940",
    devanagari, 16, TextAlignment.Left);

// Mixed directions: PdfOmnibus's bidirectional algorithm (UAX #9) finds the runs of each direction and
// orders every line; it is part of PdfOmnibus itself, so it works with the default shaper too.
y = Draw(TextBlock.Create("Directions: the bidirectional algorithm orders each line, with or without HarfBuzz", heading, width), y);
y = Draw(TextBlock.Create("Arabic with numbers, shaped with HarfBuzz: the numbers read left to right inside the right-to-left line",
    label, width), y, gap: 2);
// يحتوي الكتاب على 250 صفحة و 12 فصلا.  "The book has 250 pages and 12 chapters."
y = Draw(TextBlock.Create(
    "\x064A\x062D\x062A\x0648\x064A \x0627\x0644\x0643\x062A\x0627\x0628 \x0639\x0644\x0649 250 "
    + "\x0635\x0641\x062D\x0629 \x0648 12 \x0641\x0635\x0644\x0627.",
    new TextStyle(arabic, 16) { Shaper = harfBuzz, LineSpacing = 1.1 }, width), y, gap: 8, expect: true);
y = Draw(TextBlock.Create("Hebrew with the default shaper: no HarfBuzz needed; the paragraph runs right to left and aligns right by itself",
    label, width), y, gap: 2);
// שלום עולם זהו טקסט בעברית שנכתב מימין לשמאל  "Hello world, this is Hebrew text written from right to left"
y = Draw(TextBlock.Create(
    "\x05E9\x05DC\x05D5\x05DD \x05E2\x05D5\x05DC\x05DD \x05D6\x05D4\x05D5 \x05D8\x05E7\x05E1\x05D8 "
    + "\x05D1\x05E2\x05D1\x05E8\x05D9\x05EA \x05E9\x05E0\x05DB\x05EA\x05D1 \x05DE\x05D9\x05DE\x05D9\x05DF "
    + "\x05DC\x05E9\x05DE\x05D0\x05DC",
    new TextStyle(hebrew, 16) { LineSpacing = 1.1 }, width), y, gap: 18, expect: true);

// Font fallback: no single font has Latin, Hebrew and Arabic. A style lists fallback fonts; each word
// is set in the first font that has it, in its own direction, and the line switches fonts as it goes.
y = Draw(TextBlock.Create("Font fallback: one style, Noto Sans first, then Noto Sans Hebrew and Arabic for the words it lacks", heading, width), y);
y = Draw(TextBlock.Create("A left-to-right paragraph with a Hebrew and an Arabic word", label, width), y, gap: 2);
var mixed = new TextStyle(latin, 16) { Shaper = harfBuzz, Fallbacks = [hebrew, arabic], LineSpacing = 1.2 };
// ... שלום (shalom) ... سلام (salam) ...
y = Draw(TextBlock.Create(
    "The Hebrew word \x05E9\x05DC\x05D5\x05DD (shalom) and the Arabic word \x0633\x0644\x0627\x0645 (salam) both mean peace.",
    mixed, width), y, gap: 8, expect: true);
y = Draw(TextBlock.Create("A right-to-left paragraph with a number and a Latin name: Hebrew is the main font here", label, width), y, gap: 2);
// בשנת 2026 כתבנו PdfOmnibus.  "In 2026 we wrote PdfOmnibus."
Draw(TextBlock.Create(
    "\x05D1\x05E9\x05E0\x05EA 2026 \x05DB\x05EA\x05D1\x05E0\x05D5 PdfOmnibus.",
    mixed with { Font = hebrew, Fallbacks = [latin] }, width), y, gap: 8, expect: true);

string path = Path.GetFullPath("shaping.pdf");
document.Save(path);
File.WriteAllLines(Path.GetFullPath("shaping.expected-text.txt"), copied);
Console.WriteLine($"Wrote {path}");
