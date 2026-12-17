using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Shaping.HarfBuzz;
using PdfOmnibus.Text;

namespace Snippets;

/// <summary>The examples of docs/site/guide/text-and-fonts.md.</summary>
internal static class TextAndFonts
{
    public static void Run()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);

        #region measuring
        // The standard fonts carry Adobe's metrics, so text can be measured exactly: here, centered on the page.
        StandardFontMetrics helvetica = StandardFontMetrics.For(StandardFont.Helvetica);
        const string Title = "Centered";
        double width = helvetica.MeasureText(Title, 24);
        page.Content
            .BeginText()
            .SetFont(StandardFont.Helvetica, 24)
            .MoveTextPosition((page.Width - width) / 2, page.Height - 72)
            .ShowText(Title)
            .EndText();
        #endregion

        #region embedding
        // A font file, embedded and subset; the registry looks fonts up by family and style.
        PdfFont sans = document.EmbedFont(File.ReadAllBytes("LiberationSans-Regular.ttf"));
        var registry = new FontRegistry().AddFile("Liberation Sans", FontStyle.Regular, "LiberationSans-Regular.ttf");
        PdfFont same = document.EmbedFont(registry, "Liberation Sans");
        #endregion

        #region paragraphs
        var body = new TextStyle(sans, 11)
        {
            Alignment = TextAlignment.Justify,
            LineSpacing = 1.25,      // times the font's line height
            ParagraphSpacing = 6,    // points after each paragraph
            Kerning = true,          // the font's kerning pairs
        };
        TextBlock block = TextBlock.Create("First paragraph, broken into lines that fit.\nA line feed starts the second.", body, width: 300);
        page.Content.DrawText(block, x: 72, top: page.Height - 120);
        double below = page.Height - 120 - block.Height;
        #endregion

        #region rich-text
        var regular = new TextStyle(StandardFont.TimesRoman, 12);
        var bold = new TextStyle(StandardFont.TimesBold, 12);
        RichTextBlock rich = RichTextBlock.Create(
        [
            new TextSpan("Words in ", regular),
            new TextSpan("bold", bold),
            new TextSpan(", in ", regular),
            new TextSpan("color", regular) { Color = Color.Rgb(0.7, 0.1, 0.1) },
            new TextSpan(" and ", regular),
            new TextSpan("underlined", regular) { Underline = true },
            new TextSpan(", on one baseline.", regular),
        ], width: 300);
        page.Content.DrawText(rich, x: 72, top: below - 24);
        #endregion

        #region shaping
        // Arabic letters join and run right to left: the HarfBuzz package shapes them (PdfOmnibus.Shaping.HarfBuzz).
        using var harfBuzz = new HarfBuzzShaper();
        PdfFont arabic = document.EmbedFont(File.ReadAllBytes("NotoSansArabic-Regular.ttf"));
        var arabicStyle = new TextStyle(arabic, 16) { Shaper = harfBuzz };
        page.Content.DrawText(TextBlock.Create("مرحبا بالعالم", arabicStyle, width: 300), x: 72, top: below - 90);
        #endregion

        _ = same;
        document.Save("text-and-fonts.pdf");
    }
}
