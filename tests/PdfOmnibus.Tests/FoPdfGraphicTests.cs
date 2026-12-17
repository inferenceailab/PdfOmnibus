using System.Text;
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// external-graphic with a PDF source: url(file.pdf#page=2) shows that page, drawn as a form XObject at the
/// page's size, then content-width, content-height and scaling; its text still extractable. The PDF here has two pages
/// of 100 by 50 points, "One" and "Two" at (10, 30) on them.
/// </summary>
public sealed class FoPdfGraphicTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("pdfomnibus-fo-pdf").FullName;

    public FoPdfGraphicTests()
    {
        var pdf = new PdfDocument();
        foreach (string text in (string[])["One", "Two"])
        {
            pdf.AddPage(new PageSize(100, 50)).Content.BeginText().SetFont(StandardFont.Helvetica, 10).MoveTextPosition(10, 30).ShowText(text).EndText();
        }

        pdf.Save(Path.Combine(_folder, "pages.pdf"));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private PdfPage Format(string flow)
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
        new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo)), new FoOptions { BaseDirectory = _folder })).Format(document);
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray()).Pages[0];
    }

    private static Letter First(PdfPage page) => page.GetLetters()[0];

    [Fact]
    public void A_pdf_page_is_shown_at_its_size_with_its_text()
    {
        PdfPage page = Format("<fo:block font-size='0pt'><fo:external-graphic src='url(pages.pdf)'/></fo:block>");

        Assert.Equal("One", page.ExtractText().Trim());
        Assert.Equal((10, 200 - 50 + 30), (Math.Round(First(page).X, 3), Math.Round(First(page).Y, 3)));
    }

    [Fact]
    public void The_page_a_fragment_names_is_shown()
    {
        Assert.Equal("Two", Format("<fo:block font-size='0pt'><fo:external-graphic src='url(\"pages.pdf#page=2\")'/></fo:block>").ExtractText().Trim());
    }

    [Fact]
    public void A_plain_absolute_path_with_a_fragment_is_read_too()
    {
        string path = Path.Combine(_folder, "pages.pdf");
        Assert.Equal("Two", Format($"<fo:block font-size='0pt'><fo:external-graphic src='{path}#page=2'/></fo:block>").ExtractText().Trim());
    }

    [Fact]
    public void A_height_in_percent_is_of_the_container_and_the_page_scales_to_fit_it()
    {
        // A 40-point high container, the page 100% high, scaled uniformly to fit: 80 by 40.
        PdfPage page = Format(
            "<fo:block-container absolute-position='absolute' top='0pt' left='0pt' width='150pt' height='40pt'><fo:block font-size='0pt'>" +
            "<fo:external-graphic src='url(pages.pdf#page=1)' height='100%' scaling='uniform' content-width='scale-to-fit' content-height='scale-to-fit'/>" +
            "</fo:block></fo:block-container>");
        Letter o = First(page);

        Assert.Equal(8, o.FontSize, 3);                    // 10pt at 40 / 50
        Assert.Equal(10 * 0.8, o.X, 3);
        Assert.Equal(200 - 40 + (30 * 0.8), o.Y, 3);
    }

    [Fact]
    public void A_page_the_pdf_doesnt_have_is_refused_by_number()
    {
        var error = Assert.Throws<FoException>(() => Format("<fo:block><fo:external-graphic src='url(pages.pdf#page=3)'/></fo:block>"));
        Assert.Contains("has 2 pages; there is no page 3", error.Message, StringComparison.Ordinal);
    }
}
