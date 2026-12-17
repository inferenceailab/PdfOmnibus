using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Layout;
using PdfOmnibus.Text;

namespace Snippets;

/// <summary>The examples of docs/site/guide/getting-started.md, region by region.</summary>
internal static class GettingStarted
{
    public static void FirstDocument()
    {
        #region first-document
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);
        page.Content
            .BeginText()
            .SetFont(StandardFont.Helvetica, 24)
            .MoveTextPosition(72, page.Height - 72)
            .ShowText("Hello, PdfOmnibus")
            .EndText();
        document.Save("hello.pdf");
        #endregion
    }

    public static void PagesAndUnits()
    {
        var document = new PdfDocument();
        #region pages
        PdfPage a4 = document.AddPage(PageSize.A4);                         // 595 × 842 points
        PdfPage letter = document.AddPage(PageSize.Letter.Landscape);       // 792 × 612 points
        PdfPage custom = document.AddPage(PageSize.FromMillimeters(100, 150));
        Console.WriteLine($"{a4.Width:0} × {a4.Height:0}, {letter.Width:0} × {letter.Height:0}, {custom.Width:0.0} × {custom.Height:0.0}");
        #endregion
        document.Save("pages.pdf");
    }

    public static void Drawing()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);
        #region drawing
        page.Content
            .SaveState()
            .SetFillColor(Color.Rgb(0.13, 0.33, 0.47))
            .Rectangle(72, page.Height - 172, 200, 100) // x, y of the bottom-left corner, width, height
            .Fill()
            .SetStrokeColor(Color.Gray(0.5))
            .SetLineWidth(2)
            .MoveTo(72, page.Height - 200)
            .LineTo(272, page.Height - 200)
            .Stroke()
            .RestoreState();
        #endregion
        document.Save("drawing.pdf");
    }

    public static void Fonts()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);
        #region fonts
        // A font file of your own: embedded, subset to the glyphs the document uses, its text copyable.
        var fonts = new FontRegistry().AddFile("Liberation Sans", FontStyle.Regular, "LiberationSans-Regular.ttf");
        PdfFont sans = document.EmbedFont(fonts, "Liberation Sans");

        page.Content
            .BeginText()
            .SetFont(StandardFont.TimesRoman, 14) // one of the 14 standard fonts: nothing embedded
            .MoveTextPosition(72, page.Height - 72)
            .ShowText("Café, naïve, 12 €")
            .SetFont(sans, 14)
            .MoveTextPosition(0, -24)
            .ShowText("Ελληνικά, кириллица, and any script the font has")
            .EndText();
        #endregion
        document.Save("fonts.pdf");
    }

    public static void Paragraph()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);
        #region paragraph
        var style = new TextStyle(StandardFont.TimesRoman, 11) { Alignment = TextAlignment.Justify, LineSpacing = 1.2 };
        TextBlock block = TextBlock.Create(
            "A paragraph is broken into lines where Unicode allows, to fit the width you give it. "
            + "Justified lines reach both edges, but for the last one of each paragraph.",
            style,
            width: page.Width - 144);
        page.Content.DrawText(block, x: 72, top: page.Height - 72);
        #endregion
        document.Save("paragraph.pdf");
    }

    public static void Layout()
    {
        #region layout
        var document = new PdfDocument();
        document.Compose(PageSize.A4, page =>
        {
            page.Margin(56);
            page.Footer().Text(p => $"Page {p.PageNumber} of {p.PageCount}").AlignCenter();
            page.Content().Column(column =>
            {
                column.Spacing(12);
                column.Item().Text("A report").FontSize(24).Bold();
                for (int i = 1; i <= 40; i++)
                {
                    column.Item().Text($"Paragraph {i}: text flows on to the next page when this one is full.");
                }
            });
        });
        document.Save("layout.pdf");
        #endregion
    }

    public static void Opening()
    {
        #region opening
        PdfDocument document = PdfDocument.Open("hello.pdf");
        Console.WriteLine($"{document.Pages.Count} page(s); the first says: {document.Pages[0].ExtractText()}");

        document.Info.Title = "Hello";
        document.AddPage().Content
            .BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 770).ShowText("A page added later").EndText();
        document.Save("hello-edited.pdf");
        #endregion
    }
}
