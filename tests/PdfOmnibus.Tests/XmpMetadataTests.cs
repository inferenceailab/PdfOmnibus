using System.Text;
using System.Xml.Linq;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>XMP metadata written from the information dictionary (ISO 32000-1, 14.3.2).</summary>
public class XmpMetadataTests
{
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Xmp = "http://ns.adobe.com/xap/1.0/";
    private static readonly XNamespace Pdf = "http://ns.adobe.com/pdf/1.3/";

    private static PdfDocument Document()
    {
        var document = new PdfDocument();
        document.AddPage();
        document.Info.Title = "Annual report <2026> & more";
        document.Info.Author = "Jane Doe";
        document.Info.Subject = "Numbers";
        document.Info.Keywords = "report, numbers";
        document.Info.Creator = "Report Builder";
        document.Info.CreationDate = new DateTimeOffset(2026, 11, 30, 9, 15, 0, TimeSpan.FromHours(1));
        document.Info.ModificationDate = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        return document;
    }

    private static XElement Description(byte[] packet) =>
        XDocument.Parse(Encoding.UTF8.GetString(packet)).Descendants(Rdf + "Description").Single();

    private static PdfStream Metadata(PdfDocument document) =>
        (PdfStream)document.Objects.Resolve((PdfReference)document.Catalog["Metadata"]!);

    [Fact]
    public void The_packet_holds_the_information_dictionarys_values()
    {
        XElement description = Description(XmpMetadata.Build(Document().Info, Guid.Empty));

        Assert.Equal("Annual report <2026> & more", description.Element(Dc + "title")!.Descendants(Rdf + "li").Single().Value);
        Assert.Equal("x-default", (string?)description.Element(Dc + "title")!.Descendants(Rdf + "li").Single().Attribute(XNamespace.Xml + "lang"));
        Assert.Equal("Jane Doe", description.Element(Dc + "creator")!.Element(Rdf + "Seq")!.Element(Rdf + "li")!.Value);
        Assert.Equal("Numbers", description.Element(Dc + "description")!.Descendants(Rdf + "li").Single().Value);
        Assert.Equal("report, numbers", description.Element(Pdf + "Keywords")!.Value);
        Assert.Equal("Report Builder", description.Element(Xmp + "CreatorTool")!.Value);
        Assert.Equal("PdfOmnibus", description.Element(Pdf + "Producer")!.Value);
        Assert.Equal("2026-11-30T09:15:00+01:00", description.Element(Xmp + "CreateDate")!.Value);
        Assert.Equal("2026-12-01T10:00:00+00:00", description.Element(Xmp + "ModifyDate")!.Value);
        Assert.Equal("application/pdf", description.Element(Dc + "format")!.Value);
    }

    [Fact]
    public void Missing_values_are_left_out()
    {
        var document = new PdfDocument();
        document.Info.CreationDate = null;
        XElement description = Description(XmpMetadata.Build(document.Info, Guid.Empty));

        Assert.Null(description.Element(Dc + "title"));
        Assert.Null(description.Element(Xmp + "CreateDate"));
        Assert.Equal("PdfOmnibus", description.Element(Pdf + "Producer")!.Value);
    }

    [Fact]
    public void The_packet_is_wrapped_in_xpacket_instructions_with_room_to_grow()
    {
        string packet = Encoding.UTF8.GetString(XmpMetadata.Build(Document().Info, Guid.Empty));

        Assert.StartsWith("<?xpacket begin=\"\xFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>", packet);
        Assert.EndsWith("<?xpacket end=\"w\"?>", packet);
        Assert.Contains(new string(' ', 99), packet);
    }

    [Fact]
    public void The_catalog_points_to_an_uncompressed_metadata_stream()
    {
        PdfDocument document = Document(); // content compression is on
        PdfAssert.SaveAndCheck(document);

        PdfStream metadata = Metadata(document);
        Assert.Equal(new PdfName("Metadata"), metadata.Dictionary["Type"]);
        Assert.Equal(new PdfName("XML"), metadata.Dictionary["Subtype"]);
        Assert.Null(metadata.Dictionary["Filter"]);
    }

    [Fact]
    public void Saving_again_writes_the_new_values()
    {
        PdfDocument document = Document();
        PdfAssert.SaveAndCheck(document);
        document.Info.Title = "Second edition";
        string pdf = PdfAssert.SaveAndCheck(document);

        Assert.Contains("<rdf:li xml:lang=\"x-default\">Second edition</rdf:li>", pdf);
        Assert.DoesNotContain("Annual report", pdf); // gone from the XMP as from the information dictionary
    }

    [Fact]
    public void Xmp_can_be_left_out()
    {
        PdfDocument document = Document();
        document.IncludeXmpMetadata = false;
        string pdf = PdfAssert.SaveAndCheck(document);

        Assert.Null(document.Catalog["Metadata"]);
        Assert.DoesNotContain("xpacket", pdf);
    }
}
