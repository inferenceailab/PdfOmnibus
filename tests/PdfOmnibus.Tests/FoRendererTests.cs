using System.Text;
using System.Xml.Xsl;
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// The drop-in rendering call: XML and a stylesheet path in, PDF bytes out, with the settings of the
/// Antenna House service it replaces; and the PDF version a document declares.
/// </summary>
public sealed class FoRendererTests : IDisposable
{
    private const string Fo = "http://www.w3.org/1999/XSL/Format";
    private readonly string _folder = Directory.CreateTempSubdirectory("pdfomnibus-render").FullName;
    private static readonly IReadOnlyList<IFontResolver> NoFonts = [];

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Stylesheet(string body, string name = "page.xsl")
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, $"""
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:fo="{Fo}">
              <xsl:param name="title" select="'Untitled'"/>
              <xsl:template match="/">
                <fo:root font-family="Helvetica">
                  <fo:layout-master-set><fo:simple-page-master master-name="m" page-width="200pt" page-height="200pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
                  <fo:page-sequence master-reference="m"><fo:flow flow-name="xsl-region-body">{body}</fo:flow></fo:page-sequence>
                </fo:root>
              </xsl:template>
            </xsl:stylesheet>
            """);
        return path;
    }

    private static byte[] Xml(string xml) => Encoding.UTF8.GetBytes(xml);

    private static string Text(byte[] pdf) => PdfDocument.Open(pdf).Pages[0].ExtractText().Trim();

    private static string Content(byte[] pdf)
    {
        PdfDocument document = PdfDocument.Open(pdf);
        var stream = (PdfStream)document.Objects.Resolve((PdfReference)document.Pages[0].Dictionary["Contents"]!);
        return Encoding.Latin1.GetString(stream.GetDecodedData());
    }

    [Fact]
    public void Xml_and_a_stylesheet_become_the_bytes_of_a_pdf()
    {
        string xsl = Stylesheet("<fo:block><xsl:value-of select='/order/@number'/></fo:block>");

        byte[] pdf = FoRenderer.Render(Xml("<order number='2026-0042'/>"), xsl, new FoRenderOptions { Fonts = NoFonts });

        Assert.Equal("2026-0042", Text(pdf));
        Assert.StartsWith("%PDF-1.7", Encoding.ASCII.GetString(pdf, 0, 8), StringComparison.Ordinal);
    }

    [Fact]
    public void The_antenna_house_service_settings_give_pdf_14_and_gray()
    {
        string xsl = Stylesheet("<fo:block color='#ff0000' background-color='#0000ff'>Gray</fo:block>");
        FoRenderOptions options = FoRenderOptions.AntennaHouseService with { Fonts = NoFonts, CompressContent = false };

        byte[] pdf = FoRenderer.Render(Xml("<x/>"), xsl, options);

        Assert.StartsWith("%PDF-1.4", Encoding.ASCII.GetString(pdf, 0, 8), StringComparison.Ordinal);
        string content = Content(pdf);
        Assert.DoesNotContain(" rg", content, StringComparison.Ordinal); // no RGB fills: 0.3 red + 0.59 green + 0.11 blue
        Assert.Contains("0.3 g", content, StringComparison.Ordinal); // the red text
        Assert.Contains("0.11 g", content, StringComparison.Ordinal); // the blue background
    }

    [Fact]
    public void Parameters_reach_the_stylesheet_and_warnings_the_caller()
    {
        string xsl = Stylesheet("<fo:block font-variant='small-caps'><xsl:value-of select='$title'/></fo:block>");
        var parameters = new XsltArgumentList();
        parameters.AddParam("title", "", "Quarterly report");
        var warnings = new List<string>();

        byte[] pdf = FoRenderer.Render(Xml("<x/>"), xsl, new FoRenderOptions { Fonts = NoFonts, Parameters = parameters, Warning = warnings.Add });

        Assert.Equal("Quarterly report", Text(pdf));
        Assert.Contains(warnings, w => w.Contains("font-variant", StringComparison.Ordinal));
    }

    [Fact]
    public void A_stylesheet_changed_on_disk_is_compiled_again()
    {
        string xsl = Stylesheet("<fo:block>First</fo:block>");
        var options = new FoRenderOptions { Fonts = NoFonts };
        Assert.Equal("First", Text(FoRenderer.Render(Xml("<x/>"), xsl, options)));

        Stylesheet("<fo:block>Second</fo:block>");
        File.SetLastWriteTimeUtc(xsl, DateTime.UtcNow.AddMinutes(1));

        Assert.Equal("Second", Text(FoRenderer.Render(Xml("<x/>"), xsl, options)));
    }

    [Fact]
    public void A_missing_stylesheet_is_named()
    {
        var error = Assert.Throws<FileNotFoundException>(() => FoRenderer.Render(Xml("<x/>"), Path.Combine(_folder, "missing.xsl")));

        Assert.Contains("missing.xsl", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Relative_images_resolve_against_the_base_folder()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "bmp", "24bit-top-down.bmp"), Path.Combine(_folder, "mark.bmp"));
        string xsl = Stylesheet("<fo:block font-size='0pt'><fo:external-graphic src='url(mark.bmp)'/></fo:block>");

        byte[] pdf = FoRenderer.Render(Xml("<x/>"), xsl, new FoRenderOptions { Fonts = NoFonts, Formatting = new FoOptions { BaseDirectory = _folder } });

        Assert.Contains("/Image", Encoding.Latin1.GetString(pdf), StringComparison.Ordinal);
    }

    [Fact]
    public void A_generic_family_is_the_installed_font_for_it_when_a_resolver_has_one()
    {
        string noto = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf");
        var registry = new FontRegistry().AddFile("Times New Roman", FontStyle.Regular, noto);
        var selector = new FoFontSelector(new PdfDocument(), registry);

        Assert.IsType<PdfFont>(selector.Select("serif", FontStyle.Regular)); // embedded, as Antenna House embeds it
        Assert.Equal("Helvetica", selector.Select("sans-serif", FontStyle.Regular).FontName); // no Arial: the standard font
    }

    [Theory]
    [InlineData("1.4")]
    [InlineData("2.0")]
    public void A_document_declares_the_version_it_is_set_to(string version)
    {
        var document = new PdfDocument { Version = version };
        document.AddPage();
        using var stream = new MemoryStream();
        document.Save(stream);

        Assert.StartsWith($"%PDF-{version}\n", Encoding.ASCII.GetString(stream.ToArray(), 0, 9), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => document.Version = "1.9");
    }

    [Fact]
    public void Object_streams_need_pdf_15()
    {
        var document = new PdfDocument { Version = "1.4", CompressStructure = true };
        document.AddPage();

        Assert.Throws<InvalidOperationException>(() => document.Save(new MemoryStream()));
    }

    [Theory]
    [InlineData("include")]
    [InlineData("import")]
    public void Editing_a_nested_stylesheet_refreshes_the_transform(string directive)
    {
        string main = Path.Combine(_folder, "main.xsl");
        string middle = Path.Combine(_folder, "middle.xsl");
        string Link(string file) => $"""
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:{directive} href="{file}"/>
            </xsl:stylesheet>
            """;
        File.WriteAllText(main, Link("middle.xsl"));
        File.WriteAllText(middle, Link("page.xsl"));
        string child = Stylesheet("<fo:block>First</fo:block>");
        string Render() => Text(FoRenderer.Render(Xml("<x/>"), main, new FoRenderOptions { Fonts = NoFonts }));
        Assert.Equal("First", Render());

        Stylesheet("<fo:block>Second</fo:block>");
        File.SetLastWriteTimeUtc(child, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal("Second", Render());
    }
}
