using System.Text;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// PDF/A-3 (issue #112; ISO 19005-3): PDF/A-2 with attachments of any kind, each with a media type and associated with
/// the document. veraPDF checks the files these tests write (tools/validate/verapdf.sh); PDF/A-2 keeps allowing only
/// attachments that are PDF/A themselves.
/// </summary>
public class PdfA3Tests
{
    private static readonly string Liberation = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "liberation");
    private static readonly byte[] Xml = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><data><value>42</value></data>");

    private static FontRegistry Fonts() => new FontRegistry()
        .AddFile("Helvetica", FontStyle.Regular, Path.Combine(Liberation, "LiberationSans-Regular.ttf"));

    /// <summary>A PDF/A document with an XML file attached as data, tagged when the level asks for it.</summary>
    internal static PdfDocument Document(PdfAConformance level, string? mimeType = "text/xml")
    {
        var document = new PdfDocument { PdfA = level, FontResolver = Fonts(), Language = "en" };
        document.Info.Title = "With its data";
        PdfPage page = document.AddPage();
        if (level is PdfAConformance.PdfA2a or PdfAConformance.PdfA3a)
        {
            page.Content.BeginTag(document.Structure.Root.Add("P")).BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("The data is attached.").EndText().EndTag();
        }
        else
        {
            page.Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("The data is attached.").EndText();
        }

        document.Attachments.Add("data.xml", Xml, mimeType, "The document's data", new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero), PdfAttachmentRelationship.Data);
        return document;
    }

    private static PdfDocument Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA3b, "B")]
    [InlineData(PdfAConformance.PdfA3u, "U")]
    [InlineData(PdfAConformance.PdfA3a, "A")]
    public void The_xmp_says_part_3_and_the_level(PdfAConformance level, string letter)
    {
        string pdf = PdfAssert.SaveAndCheck(Document(level));

        Assert.Contains("<pdfaid:part>3</pdfaid:part>", pdf);
        Assert.Contains($"<pdfaid:conformance>{letter}</pdfaid:conformance>", pdf);
    }

    [Fact]
    public void Attachments_are_associated_with_the_document()
    {
        PdfDocument opened = Reopened(Document(PdfAConformance.PdfA3b));
        PdfArray associated = opened.Objects.Resolve<PdfArray>(opened.Catalog["AF"])!;

        PdfAttachment attachment = Assert.Single(opened.Attachments);
        Assert.Equal(attachment.Value, Assert.Single(associated));
        Assert.Equal((PdfAttachmentRelationship.Data, "text/xml"), (attachment.Relationship, attachment.MimeType));
        Assert.NotNull(attachment.Modified);
    }

    [Fact]
    public void Pdf_a_3_needs_each_attachments_media_type()
    {
        var error = Assert.Throws<InvalidOperationException>(() => PdfAssert.SaveAndCheck(Document(PdfAConformance.PdfA3b, mimeType: null)));
        Assert.Contains("\"data.xml\"", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Pdf_a_3a_needs_tagged_content_as_2a_does()
    {
        var document = new PdfDocument { PdfA = PdfAConformance.PdfA3a, FontResolver = Fonts() };
        document.AddPage();
        var error = Assert.Throws<InvalidOperationException>(() => PdfAssert.SaveAndCheck(document));
        Assert.Contains("PDF/A-3a", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Pdf_a_2_refuses_an_attachment_that_isnt_pdf_a()
    {
        var error = Assert.Throws<InvalidOperationException>(() => PdfAssert.SaveAndCheck(Document(PdfAConformance.PdfA2b)));
        Assert.Contains("PDF/A-3", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Pdf_a_2_takes_an_attached_pdf_a_file()
    {
        using var archived = new MemoryStream();
        var inner = new PdfDocument { PdfA = PdfAConformance.PdfA2b, FontResolver = Fonts() };
        inner.AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("Inner").EndText();
        inner.Save(archived);

        var document = new PdfDocument { PdfA = PdfAConformance.PdfA2b, FontResolver = Fonts() };
        document.AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("Outer").EndText();
        document.Attachments.Add("inner.pdf", archived.ToArray(), "application/pdf");

        Assert.Equal("inner.pdf", Assert.Single(Reopened(document).Attachments).Name);
    }

    /// <summary>Writes PDF/A-3 files next to the test binaries, for veraPDF (as the samples are checked in CI).</summary>
    [Fact]
    public void Pdf_a_3_files_are_written_for_external_checks()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "PdfA3Output");
        System.IO.Directory.CreateDirectory(folder);
        foreach (PdfAConformance level in (PdfAConformance[])[PdfAConformance.PdfA3b, PdfAConformance.PdfA3u, PdfAConformance.PdfA3a])
        {
            Document(level).Save(Path.Combine(folder, $"pdfa-{level}.pdf"));
        }

        Assert.Equal(3, System.IO.Directory.GetFiles(folder, "pdfa-PdfA3*.pdf").Length);
    }
}
