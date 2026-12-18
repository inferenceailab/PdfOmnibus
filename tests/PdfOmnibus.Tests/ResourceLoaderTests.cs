using System.Text;
using PdfOmnibus.Fo;
using PdfOmnibus.Html;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// The resource loader (<see cref="FoOptions.LoadResource"/>, <see cref="HtmlRenderOptions.LoadResource"/>): every
/// image, font and stylesheet a document names by URL is read through it, so a server rendering documents it doesn't
/// trust can read no file at all, and a caller can serve resources from anywhere.
/// </summary>
public class ResourceLoaderTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private static byte[] Png() => File.ReadAllBytes(Path.Combine(Fixtures, "pngsuite", "PngSuite.png"));

    private static byte[] Font() => File.ReadAllBytes(Path.Combine(Fixtures, "fonts", "noto", "NotoSans-Regular.ttf"));

    private static PdfPage FormatFo(string flow, FoOptions options)
    {
        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format" font-family="Helvetica" font-size="10pt">
              <fo:layout-master-set>
                <fo:simple-page-master master-name="m" page-width="200pt" page-height="200pt"><fo:region-body/></fo:simple-page-master>
              </fo:layout-master-set>
              <fo:page-sequence master-reference="m"><fo:flow flow-name="xsl-region-body">{flow}</fo:flow></fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument();
        new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo)), options)).Format(document);
        return Reopened(document).Pages[0];
    }

    private static PdfDocument Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray());
    }

    private static int ImageCount(PdfPage page)
    {
        var images = new Images();
        page.ReadContent(images);
        return images.Found.Count;
    }

    private sealed class Images : IContentListener
    {
        public List<ImageEvent> Found { get; } = [];

        public void DrawImage(ImageEvent image) => Found.Add(image);
    }

    [Fact]
    public void An_xsl_fo_image_is_read_through_the_loader_by_its_absolute_url()
    {
        var asked = new List<Uri>();

        PdfPage page = FormatFo("<fo:block><fo:external-graphic src=\"url('https://example.org/logo.png')\"/></fo:block>",
            new FoOptions { LoadResource = uri => { asked.Add(uri); return Png(); } });

        Assert.Equal([new Uri("https://example.org/logo.png")], asked);
        Assert.Equal(1, ImageCount(page));
    }

    [Fact]
    public void A_relative_xsl_fo_image_reaches_the_loader_resolved_against_the_base_directory()
    {
        string folder = Path.Combine(Path.GetTempPath(), "pdfomnibus-assets");
        var asked = new List<Uri>();

        FormatFo("<fo:block><fo:external-graphic src='url(images/logo.png)'/></fo:block>",
            new FoOptions { BaseDirectory = folder, LoadResource = uri => { asked.Add(uri); return Png(); } });

        Assert.Equal(Path.Combine(folder, "images", "logo.png"), Assert.Single(asked).LocalPath);
    }

    [Fact]
    public void An_image_the_loader_does_not_give_stops_the_render_with_its_name()
    {
        var e = Assert.Throws<FoException>(() => FormatFo("<fo:block><fo:external-graphic src='url(logo.png)'/></fo:block>",
            new FoOptions { LoadResource = _ => null }));

        Assert.Contains("logo.png", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_reads_no_file_when_the_loader_gives_none()
    {
        string folder = Directory.CreateTempSubdirectory("pdfomnibus-html-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "style.css"), "p { font-size: 20pt }");
            File.WriteAllBytes(Path.Combine(folder, "font.ttf"), Font());
            File.WriteAllText(Path.Combine(folder, "page.html"),
                "<link rel=stylesheet href=style.css><style>@font-face { font-family: F; src: url(font.ttf) } p { font-family: F, sans-serif }</style><p>x</p>");
            var asked = new List<Uri>();
            var warnings = new List<string>();

            PdfDocument pdf = PdfDocument.Open(HtmlRenderer.RenderFile(Path.Combine(folder, "page.html"),
                new HtmlRenderOptions { Fonts = [], LoadResource = uri => { asked.Add(uri); return null; }, Warning = warnings.Add }));

            Letter letter = pdf.Pages[0].GetLetters()[0];
            Assert.Equal(12, letter.FontSize, 3); // the stylesheet's 20pt never came
            Assert.Equal("Helvetica", letter.FontName); // nor the font
            Assert.Contains(asked, uri => uri.LocalPath == Path.Combine(folder, "style.css"));
            Assert.Contains(asked, uri => uri.LocalPath == Path.Combine(folder, "font.ttf"));
            Assert.Contains(warnings, warning => warning.Contains("font.ttf", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void An_html_image_the_loader_does_not_give_stops_the_render()
    {
        var asked = new List<Uri>();

        var e = Assert.Throws<FoException>(() => HtmlRenderer.Render("<img src=logo.png>",
            new HtmlRenderOptions { Fonts = [], BaseUri = new Uri("file:///srv/site/"), LoadResource = uri => { asked.Add(uri); return null; } }));

        Assert.Contains("logo.png", e.Message, StringComparison.Ordinal);
        Assert.Equal([new Uri("file:///srv/site/logo.png")], asked);
    }

    [Fact]
    public void Html_stylesheets_fonts_and_images_come_through_the_loader_from_anywhere()
    {
        var resources = new Dictionary<string, byte[]>
        {
            ["https://example.org/site.css"] = Encoding.UTF8.GetBytes("@font-face { font-family: Web; src: url(font.ttf) } p { font-family: Web; font-size: 20pt }"),
            ["https://example.org/font.ttf"] = Font(),
            ["https://example.org/logo.png"] = Png(),
        };

        PdfDocument pdf = PdfDocument.Open(HtmlRenderer.Render("<link rel=stylesheet href=site.css><p>x</p><img src=logo.png>",
            new HtmlRenderOptions { Fonts = [], BaseUri = new Uri("https://example.org/"), LoadResource = uri => resources.GetValueOrDefault(uri.AbsoluteUri) }));

        Letter letter = pdf.Pages[0].GetLetters()[0];
        Assert.Equal(20, letter.FontSize, 3);
        Assert.Contains("NotoSans-Regular", letter.FontName, StringComparison.Ordinal);
        Assert.Equal(1, ImageCount(pdf.Pages[0]));
    }

    [Fact]
    public void Load_style_sheet_still_reads_stylesheets_when_both_are_set()
    {
        PdfDocument pdf = PdfDocument.Open(HtmlRenderer.Render("<link rel=stylesheet href=site.css><p>x</p>",
            new HtmlRenderOptions { Fonts = [], BaseUri = new Uri("https://example.org/"), LoadStyleSheet = _ => "p { font-size: 20pt }", LoadResource = _ => null }));

        Assert.Equal(20, pdf.Pages[0].GetLetters()[0].FontSize, 3);
    }
}
