using PdfOmnibus.Fonts;

namespace PdfOmnibus.Tests;

public class PdfDocumentTests
{
    private static PdfDocument HelloWorld(bool compress)
    {
        var document = new PdfDocument { CompressContent = compress };
        var page = document.AddPage(PageSize.A4);
        page.Content
            .BeginText()
            .SetFont(StandardFont.Helvetica, 24)
            .MoveTextPosition(72, 770)
            .ShowText("Hello World")
            .EndText();
        return document;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Hello_world_has_a_valid_structure(bool compress)
    {
        string pdf = PdfAssert.SaveAndCheck(HelloWorld(compress));
        Assert.StartsWith("%PDF-1.7\n", pdf);
    }

    [Fact]
    public void Uncompressed_content_is_readable()
    {
        string pdf = PdfAssert.SaveAndCheck(HelloWorld(compress: false));
        Assert.Contains("BT\n/F1 24 Tf\n72 770 Td\n(Hello World) Tj\nET\n", pdf);
        Assert.Contains("/BaseFont /Helvetica", pdf);
    }

    [Fact]
    public void Compressed_content_uses_flate()
    {
        string pdf = PdfAssert.SaveAndCheck(HelloWorld(compress: true));
        Assert.Contains("/Filter /FlateDecode", pdf);
        Assert.DoesNotContain("(Hello World) Tj", pdf);
    }

    [Fact]
    public void Font_used_on_two_pages_is_written_once()
    {
        var document = new PdfDocument();
        for (int i = 0; i < 2; i++)
        {
            document.AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 12).ShowText("x").EndText();
        }

        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Single(pdf.Split("/BaseFont /Helvetica").Skip(1));
        Assert.Contains("/Count 2", pdf);
    }

    [Fact]
    public void Show_text_outside_text_object_throws() =>
        Assert.Throws<InvalidOperationException>(() => new PdfDocument().AddPage().Content.ShowText("x"));

    [Fact]
    public void Show_text_without_font_throws() =>
        Assert.Throws<InvalidOperationException>(() => new PdfDocument().AddPage().Content.BeginText().ShowText("x"));

    [Fact]
    public void Save_with_unclosed_text_object_throws()
    {
        var document = new PdfDocument();
        document.AddPage().Content.BeginText();
        Assert.Throws<InvalidOperationException>(() => PdfAssert.SaveAndCheck(document));
    }

    [Fact]
    public void Save_without_pages_throws() =>
        Assert.Throws<InvalidOperationException>(() => PdfAssert.SaveAndCheck(new PdfDocument()));

    [Fact]
    public void Page_size_outside_spec_limits_throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfDocument().AddPage(new PageSize(1, 1)));
}
