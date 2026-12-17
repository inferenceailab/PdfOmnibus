using System.Text;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// Hybrid e-invoices, ZUGFeRD 2 / Factur-X 1: the CII XML attached as factur-x.xml or xrechnung.xml,
/// related as its profile says, the Factur-X XMP with its extension schema, PDF/A-3 required, and the invoice read back.
/// The rules come from Factur-X 1.07.2 (docs/research/factur-x-zugferd.md).
/// </summary>
public class InvoiceTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private static byte[] En16931 => File.ReadAllBytes(Path.Combine(Fixtures, "invoices", "en16931.xml"));

    // The smallest CII document with a guideline ID: what PdfOmnibus reads; the rest of the invoice is the caller's.
    private static byte[] Cii(string guideline) => Encoding.UTF8.GetBytes(
        "<rsm:CrossIndustryInvoice xmlns:rsm=\"urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100\" " +
        "xmlns:ram=\"urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100\">" +
        $"<rsm:ExchangedDocumentContext><ram:GuidelineSpecifiedDocumentContextParameter><ram:ID>{guideline}</ram:ID>" +
        "</ram:GuidelineSpecifiedDocumentContextParameter></rsm:ExchangedDocumentContext></rsm:CrossIndustryInvoice>");

    private static PdfDocument Document(PdfAConformance level = PdfAConformance.PdfA3b)
    {
        var fonts = new FontRegistry().AddFile("Helvetica", FontStyle.Regular, Path.Combine(Fixtures, "fonts", "liberation", "LiberationSans-Regular.ttf"));
        var document = new PdfDocument { PdfA = level, FontResolver = fonts };
        document.Info.Title = "Invoice";
        document.AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 760).ShowText("Invoice INV-2026-0001").EndText();
        return document;
    }

    private static PdfDocument Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray());
    }

    private static string Xmp(PdfDocument document) =>
        Encoding.UTF8.GetString(document.Objects.Resolve<PdfStream>(document.Catalog["Metadata"])!.GetDecodedData());

    [Fact]
    public void An_en_16931_invoice_is_attached_as_factur_x_says()
    {
        PdfDocument document = Document();
        PdfInvoice invoice = document.AttachInvoice(En16931);
        PdfDocument opened = Reopened(document);
        PdfAttachment attachment = Assert.Single(opened.Attachments);

        Assert.Equal((InvoiceProfile.EN16931, "urn:cen.eu:en16931:2017"), (invoice.Profile, invoice.Guideline));
        Assert.Equal(("factur-x.xml", "factur-x.xml", "text/xml"), (attachment.Name, attachment.FileName, attachment.MimeType));
        Assert.Equal(PdfAttachmentRelationship.Alternative, attachment.Relationship);
        Assert.NotNull(attachment.Modified);
        Assert.Equal(attachment.Value, Assert.Single(opened.Objects.Resolve<PdfArray>(opened.Catalog["AF"])!));
        Assert.Equal(En16931, attachment.GetData());
    }

    [Fact]
    public void The_xmp_has_the_factur_x_properties_and_their_extension_schema()
    {
        PdfDocument document = Document();
        document.AttachInvoice(En16931);
        string xmp = Xmp(Reopened(document));

        Assert.Contains("xmlns:fx=\"urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#\"", xmp);
        Assert.Contains("<fx:DocumentFileName>factur-x.xml</fx:DocumentFileName>", xmp);
        Assert.Contains("<fx:DocumentType>INVOICE</fx:DocumentType>", xmp);
        Assert.Contains("<fx:Version>1.0</fx:Version>", xmp);
        Assert.Contains("<fx:ConformanceLevel>EN 16931</fx:ConformanceLevel>", xmp);
        Assert.Contains("<pdfaSchema:schema>Factur-X PDFA Extension Schema</pdfaSchema:schema>", xmp);
        Assert.Contains("<pdfaSchema:namespaceURI>urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#</pdfaSchema:namespaceURI>", xmp);
        Assert.Contains("<pdfaSchema:prefix>fx</pdfaSchema:prefix>", xmp);
    }

    [Fact]
    public void Pdf_ua_and_factur_x_schemas_share_one_bag()
    {
        // PDF/A allows one pdfaExtension:schemas property: both schemas go in its bag.
        var info = new PdfDocument().Info;
        string xmp = Encoding.UTF8.GetString(XmpMetadata.Build(info, Guid.Empty, PdfAConformance.PdfA3a, PdfUAConformance.PdfUA1,
            [InvoiceXml.Schema("factur-x.xml", "1.0", InvoiceProfile.EN16931)]));

        Assert.Equal(1, CountOf(xmp, "<pdfaExtension:schemas>"));
        Assert.Equal(["pdfuaid", "fx"], System.Text.RegularExpressions.Regex.Matches(xmp, "<pdfaSchema:prefix>([a-z]+)</pdfaSchema:prefix>").Select(m => m.Groups[1].Value));
        Assert.Contains("<pdfuaid:part>1</pdfuaid:part>", xmp);
        Assert.Contains("<fx:ConformanceLevel>EN 16931</fx:ConformanceLevel>", xmp);
    }

    private static int CountOf(string text, string part) => (text.Length - text.Replace(part, "", StringComparison.Ordinal).Length) / part.Length;

    [Theory]
    [InlineData("urn:factur-x.eu:1p0:minimum", InvoiceProfile.Minimum, "MINIMUM", PdfAttachmentRelationship.Data)]
    [InlineData("urn:factur-x.eu:1p0:basicwl", InvoiceProfile.BasicWL, "BASIC WL", PdfAttachmentRelationship.Data)]
    [InlineData("urn:cen.eu:en16931:2017#compliant#urn:factur-x.eu:1p0:basic", InvoiceProfile.Basic, "BASIC", PdfAttachmentRelationship.Alternative)]
    [InlineData("urn:cen.eu:en16931:2017#conformant#urn:factur-x.eu:1p0:extended", InvoiceProfile.Extended, "EXTENDED", PdfAttachmentRelationship.Alternative)]
    public void Each_profile_has_its_conformance_level_and_relationship(string guideline, InvoiceProfile profile, string level, PdfAttachmentRelationship relationship)
    {
        PdfDocument document = Document();
        Assert.Equal(profile, document.AttachInvoice(Cii(guideline)).Profile);
        PdfDocument opened = Reopened(document);

        Assert.Equal(relationship, opened.Attachments["factur-x.xml"]!.Relationship);
        Assert.Contains($"<fx:ConformanceLevel>{level}</fx:ConformanceLevel>", Xmp(opened));
    }

    [Fact]
    public void An_xrechnung_is_attached_as_xrechnung_xml_with_its_version()
    {
        PdfDocument document = Document();
        document.AttachInvoice(Cii("urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0"));
        PdfDocument opened = Reopened(document);
        string xmp = Xmp(opened);

        Assert.Equal("xrechnung.xml", Assert.Single(opened.Attachments).Name);
        Assert.Contains("<fx:DocumentFileName>xrechnung.xml</fx:DocumentFileName>", xmp);
        Assert.Contains("<fx:Version>3.0</fx:Version>", xmp);
        Assert.Contains("<fx:ConformanceLevel>XRECHNUNG</fx:ConformanceLevel>", xmp);
        Assert.Equal(InvoiceProfile.XRechnung, opened.Invoice!.Profile);
    }

    [Fact]
    public void A_french_invoice_may_say_source_or_data()
    {
        PdfDocument document = Document();
        document.AttachInvoice(En16931, PdfAttachmentRelationship.Source);
        Assert.Equal(PdfAttachmentRelationship.Source, Reopened(document).Attachments["factur-x.xml"]!.Relationship);
    }

    [Fact]
    public void The_invoice_reads_back_from_the_pdf()
    {
        PdfDocument document = Document();
        document.AttachInvoice(En16931);
        PdfInvoice invoice = Reopened(document).Invoice!;

        Assert.Equal(("factur-x.xml", InvoiceProfile.EN16931, "urn:cen.eu:en16931:2017"), (invoice.Attachment.Name, invoice.Profile, invoice.Guideline));
        Assert.Equal(En16931, invoice.GetXml());
        Assert.Null(Reopened(Document()).Invoice);
    }

    [Fact]
    public void An_older_zugferd_invoice_is_found_by_its_name()
    {
        // ZUGFeRD 1.0's name and root; its profile isn't one of ZUGFeRD 2's, so it reads back without one.
        byte[] zugferd1 = Encoding.UTF8.GetBytes(
            "<rsm:CrossIndustryDocument xmlns:rsm=\"urn:ferd:CrossIndustryDocument:invoice:1p0\" " +
            "xmlns:ram=\"urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:12\">" +
            "<rsm:SpecifiedExchangedDocumentContext><ram:GuidelineSpecifiedDocumentContextParameter>" +
            "<ram:ID>urn:ferd:CrossIndustryDocument:invoice:1p0:comfort</ram:ID></ram:GuidelineSpecifiedDocumentContextParameter>" +
            "</rsm:SpecifiedExchangedDocumentContext></rsm:CrossIndustryDocument>");
        PdfDocument document = Document();
        document.Attachments.Add("ZUGFeRD-invoice.xml", zugferd1, "text/xml", relationship: PdfAttachmentRelationship.Alternative);

        PdfInvoice invoice = Reopened(document).Invoice!;
        Assert.Equal(("ZUGFeRD-invoice.xml", "urn:ferd:CrossIndustryDocument:invoice:1p0:comfort"), (invoice.Attachment.Name, invoice.Guideline));
        Assert.Null(invoice.Profile);
    }

    [Theory]
    [InlineData("<invoice/>", "not a ZUGFeRD or Factur-X invoice")]
    [InlineData("<rsm:CrossIndustryInvoice", "well-formed")]
    public void Xml_that_isnt_a_cii_invoice_is_refused(string xml, string message)
    {
        var error = Assert.Throws<ArgumentException>(() => Document().AttachInvoice(Encoding.UTF8.GetBytes(xml)));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_profile_pdfomnibus_doesnt_know_is_refused_by_its_id()
    {
        var error = Assert.Throws<ArgumentException>(() => Document().AttachInvoice(Cii("urn:example:custom")));
        Assert.Contains("urn:example:custom", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pdf_carries_one_invoice()
    {
        PdfDocument document = Document();
        document.AttachInvoice(En16931);
        Assert.Throws<ArgumentException>(() => document.AttachInvoice(En16931));
    }

    [Theory]
    [InlineData(PdfAConformance.None)]
    [InlineData(PdfAConformance.PdfA2b)]
    public void An_invoice_needs_pdf_a_3(PdfAConformance level)
    {
        PdfDocument document = Document(level);
        document.AttachInvoice(En16931);
        var error = Assert.Throws<InvalidOperationException>(() => document.Save(new MemoryStream()));
        Assert.Contains("PDF/A-3", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Removing_the_invoice_takes_its_xmp_with_it()
    {
        PdfDocument document = Document();
        document.AttachInvoice(En16931);
        document.Attachments.Remove("factur-x.xml");

        Assert.DoesNotContain("fx:", Xmp(Reopened(document)), StringComparison.Ordinal);
    }

    /// <summary>Writes a Factur-X invoice next to the test binaries, for veraPDF and a ZUGFeRD validator.</summary>
    [Fact]
    public void An_invoice_is_written_for_external_checks()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "InvoiceOutput");
        System.IO.Directory.CreateDirectory(folder);
        PdfDocument document = Document();
        document.AttachInvoice(En16931);
        document.Save(Path.Combine(folder, "factur-x-en16931.pdf"));

        Assert.True(File.Exists(Path.Combine(folder, "factur-x-en16931.pdf")));
    }
}
