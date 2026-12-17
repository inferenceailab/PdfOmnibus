// Layout with mixed-style text: paragraphs whose words change font, size and color, laid out with containers
// (a column, a row, padding, a background and a border) and flowed onto the page by the layout engine.
//
//     dotnet run --project samples/Layout
//
// Writes layout.pdf.
using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Layout;
using PdfOmnibus.Text;

var body = new TextStyle(StandardFont.TimesRoman, 11);
var bold = new TextStyle(StandardFont.TimesBold, 11);
var italic = new TextStyle(StandardFont.TimesItalic, 11);
var heading = new TextStyle(StandardFont.HelveticaBold, 20);
var label = new TextStyle(StandardFont.HelveticaBold, 9);
var accent = Color.Rgb(0.75, 0.2, 0.1);

LayoutElement Paragraph(params TextSpan[] spans) => new TextElement(spans, TextAlignment.Justify, lineSpacing: 1.2);

var content = new Column(
[
    new TextElement("Mixed styles in one paragraph", heading),
    Paragraph(
        new TextSpan("A paragraph can change its style ", body),
        new TextSpan("word by word", bold),
        new TextSpan(": ", body),
        new TextSpan("italic for a title, ", italic),
        new TextSpan("color for emphasis, ", body) { Color = accent },
        new TextSpan("a larger size", new TextStyle(StandardFont.TimesBold, 16)),
        new TextSpan(" that keeps the same baseline as the words around it, and ", body),
        new TextSpan("underlined text", body) { Underline = true, Color = Color.Rgb(0.1, 0.3, 0.8) },
        new TextSpan(". Lines break where Unicode allows, and justified lines reach both edges but for the last one of each paragraph.", body)),
    Paragraph(
        new TextSpan("Each piece of text keeps its spaces, so ", body),
        new TextSpan("copying, searching and screen readers", bold),
        new TextSpan(" read the words apart, whichever line they fall on.", body)),

    // A note in a box: padding inside a background, a border around it.
    new Border(new Background(new Padding(Paragraph(
        new TextSpan("Note. ", label) { Color = accent },
        new TextSpan("Containers wrap any element: this paragraph sits in padding, on a background, inside a border.", body)), 10),
        Color.Rgb(0.98, 0.95, 0.88)), 0.75, Color.Rgb(0.85, 0.7, 0.5)),

    // Two columns side by side.
    new Row(
    [
        (RowWidth.Relative(), (LayoutElement)new Column(
        [
            new TextElement("Left column", new TextStyle(StandardFont.HelveticaBold, 12)),
            Paragraph(new TextSpan("A row shares its width among its items: constant widths first, then the rest by weight. ", body),
                new TextSpan("This one has two equal halves.", italic)),
        ], spacing: 4)),
        (RowWidth.Relative(), new Column(
        [
            new TextElement("Right column", new TextStyle(StandardFont.HelveticaBold, 12)),
            Paragraph(new TextSpan("Each item is measured in its own width, and the row is as tall as its tallest item.", body)),
        ], spacing: 4)),
    ], spacing: 18),
], spacing: 12);

var document = new PdfDocument();
document.Info.Title = "Mixed styles";
LayoutRenderer.Render(document, content, PageSize.A4, 72);
string output = Path.GetFullPath("layout.pdf");
document.Save(output);
Console.WriteLine($"Wrote {output}");
