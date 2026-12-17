using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

// The smallest useful PdfOmnibus program: two pages of text.
// For drawing (paths, shapes, colors, line styles, transforms, opacity) see samples/Shapes.
// Content is left uncompressed so you can open hello.pdf in a text editor and read every object.
var document = new PdfDocument { CompressContent = false };
document.Info.Title = "Hello World";
document.Info.Author = "PdfOmnibus sample";

// Page 1: A4 portrait. Origin (0, 0) is bottom-left, so "72 points from the top" is Height - 72.
PdfPage first = document.AddPage(PageSize.A4);
first.Content
    .BeginText()
    .SetFont(StandardFont.Helvetica, 24)
    .MoveTextPosition(72, first.Height - 72)
    .ShowText("Hello World")
    .SetFont(StandardFont.TimesItalic, 14)
    .MoveTextPosition(0, -30) // relative to the previous line: 30 points down
    .ShowText("Café, naïve, 12 € — WinAnsi covers Western European text.")
    .EndText();

// Measuring text: Adobe's metrics for the standard fonts give exact widths, so text can be
// centered, right-aligned or underlined precisely.
StandardFontMetrics helvetica = StandardFontMetrics.For(StandardFont.Helvetica);
const string Centered = "Centered on the page with MeasureText";
const string RightAligned = "Right-aligned to the 72-point margin";
first.Content
    .MoveTo(72, first.Height - 78)
    .LineTo(72 + helvetica.MeasureText("Hello World", 24), first.Height - 78) // exactly as wide as the title
    .Stroke()
    .BeginText()
    .SetFont(StandardFont.Helvetica, 12)
    .MoveTextPosition((first.Width - helvetica.MeasureText(Centered, 12)) / 2, first.Height - 150)
    .ShowText(Centered)
    .EndText()
    .BeginText()
    .SetFont(StandardFont.Helvetica, 12)
    .MoveTextPosition(first.Width - 72 - helvetica.MeasureText(RightAligned, 12), first.Height - 174)
    .ShowText(RightAligned)
    .EndText();

// The two symbolic standard fonts. They have their own built-in encodings, so the same ShowText
// call turns Greek letters, math signs and dingbats into the right codes.
first.Content
    .BeginText()
    .SetFont(StandardFont.Helvetica, 12)
    .MoveTextPosition(72, first.Height - 220)
    .ShowText("Symbol:  ")
    .SetFont(StandardFont.Symbol, 14)
    .ShowText("αβγδε ΣΩ ∀∃ ∑ ∞ ≤ ≥ ≠ √ π")
    .SetFont(StandardFont.Helvetica, 12)
    .MoveTextPosition(0, -24)
    .ShowText("ZapfDingbats:  ")
    .SetFont(StandardFont.ZapfDingbats, 14)
    .ShowText("✓ ✔ ✗ ✈ ☎ ❤ ★ ✂ ➔")
    .EndText();

// Page 2: Letter landscape, a second font. Both pages share one Helvetica font object.
PdfPage second = document.AddPage(PageSize.Letter.Landscape);
second.Content
    .BeginText()
    .SetFont(StandardFont.CourierBold, 18)
    .MoveTextPosition(72, second.Height - 72)
    .ShowText("Page 2: Letter landscape")
    .SetFont(StandardFont.Helvetica, 12)
    .MoveTextPosition(0, -24)
    .ShowText("This line reuses page 1's Helvetica font object. On this page it is called /F2.")
    .EndText();

// Text state: leading for line breaks, character and word spacing, horizontal scaling,
// rise for a superscript, and an outlined rendering mode. Each line names what it shows.
second.Content
    .BeginText()
    .SetFont(StandardFont.Helvetica, 11)
    .SetLeading(16)
    .SetTextMatrix(1, 0, 0, 1, 72, 480)
    .ShowText("Leading 16: NextLineAndShowText moves down 16 points per line.")
    .SetCharacterSpacing(2)
    .NextLineAndShowText("Character spacing 2")
    .SetCharacterSpacing(0)
    .NextLineAndShowText("Word spacing 8 via the \" operator", wordSpacing: 8, characterSpacing: 0)
    .SetWordSpacing(0) // the " operator leaves its spacing in effect
    .SetHorizontalScaling(60)
    .NextLineAndShowText("Horizontal scaling 60 percent")
    .SetHorizontalScaling(100)
    .NextLineAndShowText("Text rise: E = mc")
    .SetTextRise(5).SetFont(StandardFont.Helvetica, 7).ShowText("2")
    .SetTextRise(0).SetFont(StandardFont.Helvetica, 11)
    .SetTextRenderingMode(TextRenderingMode.Stroke)
    .SetFont(StandardFont.HelveticaBold, 18)
    .SetLeading(24) // more room for the larger line
    .NextLineAndShowText("Outlined: rendering mode Stroke")
    .SetTextRenderingMode(TextRenderingMode.Fill)
    .EndText();

string path = Path.GetFullPath("hello.pdf");
document.Save(path);
Console.WriteLine($"Wrote {path}");
