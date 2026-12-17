using System.Text;
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;
using PdfOmnibus.Html;
using PdfOmnibus.Images;
using PdfOmnibus.Objects;
using PdfOmnibus.Shaping.HarfBuzz;
using PdfOmnibus.Text;

namespace PdfOmnibus.NetStandard.Tests;

/// <summary>Documents written and read back by the netstandard2.0 build: text, fonts, images, FO and HTML.</summary>
public class DocumentTests
{
    private static readonly IFontResolver Liberation = new SystemFontResolver([Files.Path("fonts")]);

    [Fact]
    public void Text_in_a_standard_and_an_embedded_font_reads_back()
    {
        var document = new PdfDocument();
        PdfFont sans = document.EmbedFont(Files.Bytes("fonts", "LiberationSans-Regular.ttf"));
        var content = document.AddPage().Content;
        content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("Agreement of 6 December").EndText();
        content.BeginText().SetFont(sans, 12).MoveTextPosition(72, 680).ShowText("Café Lumière, Genève: 1 234,50 €").EndText();

        string text = Files.Reopened(document).Pages[0].ExtractText();

        Assert.Contains("Agreement of 6 December", text);
        Assert.Contains("Café Lumière, Genève: 1 234,50 €", text);
    }

    [Fact]
    public void A_text_block_wraps_and_justifies_in_an_embedded_font()
    {
        var document = new PdfDocument();
        PdfFont serif = document.EmbedFont(Files.Bytes("fonts", "LiberationSerif-Regular.ttf"));
        string words = string.Join(" ", Enumerable.Repeat("Größe, Maße und Fußnoten", 12));
        TextBlock block = TextBlock.Create(words, new TextStyle(serif, 11), 200);
        document.AddPage().Content.DrawText(block, 72, 720);

        string text = Files.Reopened(document).Pages[0].ExtractText();

        Assert.True(block.Lines.Count > 3);
        Assert.Contains("Größe, Maße und Fußnoten", text);
    }

    // The images' decoded samples, the same on every runtime: PNG's zlib and filters, and the JPEG passed through.
    [Theory]
    [InlineData("basn2c08.png")]
    [InlineData("basn6a08.png")]
    [InlineData("basn3p04.png")]
    [InlineData("basi0g16.png")]
    [InlineData("rgb.jpg")]
    [InlineData("gray.jpg")]
    public void An_image_is_embedded_and_reads_back(string file)
    {
        byte[] data = Files.Bytes("images", file);
        PdfImage image = file.EndsWith(".png", StringComparison.Ordinal) ? PdfImage.FromPng(data) : PdfImage.FromJpeg(data);
        var document = new PdfDocument();
        document.AddPage().Content.DrawImage(image, 72, 500, 200, 200);

        PdfDocument opened = Files.Reopened(document);
        PdfStream[] images = [.. Files.Streams(opened).OrderBy(s => s.Key).Select(s => s.Value).Where(s => s.Dictionary["Subtype"] is PdfName { Value: "Image" })];

        Assert.NotEmpty(images);
        Assert.All(images, s => Assert.NotEmpty(s.GetDecodedData()));
        Assert.Equal(ImageHashes(file), string.Join(" ", images.Select(s => Files.Sha256(s.GetDecodedData()))));
    }

    // From the .NET 10 build, which PdfOmnibus.Tests checks: the netstandard2.0 build must decode the same samples.
    private static string ImageHashes(string file) => file switch
    {
        "basn2c08.png" => "3ff78c7d0ac9033c81fbcc389478d7a594ef5508979e1b6a63cfd5b7f1949beb",
        "basn6a08.png" => "f3740d13874fe6ba8c8e243296a8d88d0fcd67efb49540e37bd93823063cbeff e7fbdc036bb0b56540a9c0024c6b2d598a4ba456defb00785119e158da6dc07a", // colour, then the alpha mask
        "basn3p04.png" => "3d959587e025c4462461e49ffc7b592daf8d180bfe0e3cbe12913b41993c23b5",
        "basi0g16.png" => "dfb77c6d5bad90395fb848e8fe3e1d85584fbe8bde5c206bfa0f3779a8d0d3ac",
        "rgb.jpg" => "08118983aa55ffff134dcba7e2e3f48b4d4eba32005d886970189f7dacbfc47f",
        "gray.jpg" => "8f206f55d13ab12a5aedf6c26ce0d9995edaee3d9fbb09e232cbf940eae79c01",
        _ => throw new ArgumentException(file),
    };

    [Fact]
    public void An_FO_document_formats_with_its_fonts()
    {
        const string fo = """
            <?xml version="1.0" encoding="UTF-8"?>
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <fo:layout-master-set>
                <fo:simple-page-master master-name="A4" page-width="210mm" page-height="297mm" margin="20mm">
                  <fo:region-body/>
                </fo:simple-page-master>
              </fo:layout-master-set>
              <fo:page-sequence master-reference="A4">
                <fo:flow flow-name="xsl-region-body" font-family="Liberation Sans" font-size="11pt">
                  <fo:block font-size="16pt" font-weight="bold">Lieferschein für Zürich</fo:block>
                  <fo:table width="100%">
                    <fo:table-column column-width="70%"/>
                    <fo:table-column column-width="30%"/>
                    <fo:table-body>
                      <fo:table-row><fo:table-cell><fo:block>Kaffee, gemahlen</fo:block></fo:table-cell><fo:table-cell><fo:block text-align="end">12,50 €</fo:block></fo:table-cell></fo:table-row>
                      <fo:table-row><fo:table-cell><fo:block>Tee</fo:block></fo:table-cell><fo:table-cell><fo:block text-align="end">7,00 €</fo:block></fo:table-cell></fo:table-row>
                    </fo:table-body>
                  </fo:table>
                  <fo:block break-before="page">Seite zwei</fo:block>
                </fo:flow>
              </fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument();

        new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo))), Liberation).Format(document);
        PdfDocument opened = Files.Reopened(document);

        Assert.Equal(2, opened.Pages.Count);
        string first = opened.Pages[0].ExtractText();
        Assert.Contains("Lieferschein für Zürich", first);
        Assert.Contains("12,50 €", first);
        Assert.Contains("Seite zwei", opened.Pages[1].ExtractText());
    }

    [Fact]
    public void An_HTML_document_renders_with_its_fonts()
    {
        const string html = """
            <html><head><style>body { font-family: 'Liberation Serif'; } td { padding: 2pt; }</style></head>
            <body><h1>Rechnung Nr. 42</h1><p>Für Hélène Dupré, Genève.</p>
            <table><tr><td>Beratung</td><td>1 200,00 €</td></tr></table></body></html>
            """;

        PdfDocument opened = PdfDocument.Open(HtmlRenderer.Render(html, new HtmlRenderOptions { Fonts = [Liberation] }), new PdfOpenOptions { Strict = true });

        string text = opened.Pages[0].ExtractText();
        Assert.Contains("Rechnung Nr. 42", text);
        Assert.Contains("Für Hélène Dupré, Genève.", text);
        Assert.Contains("1 200,00 €", text);
    }

    private static string Letters(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)).OrderBy(c => c));

    [Fact]
    public void HarfBuzz_joins_Arabic_and_the_text_still_reads()
    {
        using var shaper = new HarfBuzzShaper();
        var document = new PdfDocument();
        PdfFont arabic = document.EmbedFont(Files.Bytes("fonts", "NotoSansArabic-Regular.ttf"));
        const string text = "مرحبا بالعالم";

        IReadOnlyList<ShapedGlyph> glyphs = shaper.Shape(arabic, text, 0, text.Length, default);
        document.AddPage().Content.DrawText(TextBlock.Create(text, new TextStyle(arabic, 14) { Shaper = shaper }, 300), 72, 720);

        Assert.NotEqual(DefaultTextShaper.Instance.Shape(arabic, text, 0, text.Length, default).Select(g => g.Glyph), glyphs.Select(g => g.Glyph));
        // Extracted in the order drawn, right to left: the same letters.
        Assert.Equal(Letters(text), Letters(Files.Reopened(document).Pages[0].ExtractText()));
    }
}
