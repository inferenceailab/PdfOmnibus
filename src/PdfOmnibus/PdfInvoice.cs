using System.Xml;
using System.Xml.Linq;

namespace PdfOmnibus;

/// <summary>
/// The profiles of a ZUGFeRD 2 / Factur-X 1 invoice (Factur-X 1.07, 7.3.1): how much of the invoice its XML holds. The
/// XML names its profile itself (BT-24, the guideline ID); PdfOmnibus reads it from there.
/// </summary>
public enum InvoiceProfile
{
    /// <summary>MINIMUM: the totals and the parties only; the PDF is the invoice, the XML data about it.</summary>
    Minimum,

    /// <summary>BASIC WL: MINIMUM with the document-level allowances and charges, no lines.</summary>
    BasicWL,

    /// <summary>BASIC: an invoice with its lines, a subset of EN 16931.</summary>
    Basic,

    /// <summary>EN 16931: the European standard's core invoice (formerly COMFORT).</summary>
    EN16931,

    /// <summary>EXTENDED: EN 16931 and more, for complex invoices.</summary>
    Extended,

    /// <summary>XRECHNUNG: Germany's CIUS of EN 16931 for public buyers, attached as xrechnung.xml.</summary>
    XRechnung,
}

/// <summary>
/// A hybrid e-invoice's XML attached to its PDF, as ZUGFeRD 2 and Factur-X 1 (the same format) say: see
/// <see cref="PdfDocument.AttachInvoice"/> and <see cref="PdfDocument.Invoice"/>.
/// </summary>
public sealed class PdfInvoice
{
    internal PdfInvoice(PdfAttachment attachment, InvoiceProfile? profile, string? guideline)
    {
        Attachment = attachment;
        Profile = profile;
        Guideline = guideline;
    }

    /// <summary>The attachment that holds the XML: factur-x.xml, xrechnung.xml, or an older ZUGFeRD name.</summary>
    public PdfAttachment Attachment { get; }

    /// <summary>The profile the XML names; null for one PdfOmnibus doesn't know, such as a ZUGFeRD 1 invoice's.</summary>
    public InvoiceProfile? Profile { get; }

    /// <summary>The guideline ID the XML gives (BT-24), such as <c>urn:cen.eu:en16931:2017</c>; null when it gives none.</summary>
    public string? Guideline { get; }

    /// <summary>The invoice's XML.</summary>
    public byte[] GetXml() => Attachment.GetData();
}

/// <summary>What PdfOmnibus reads from an invoice's XML, and what ZUGFeRD and Factur-X derive from it for the PDF.</summary>
internal static class InvoiceXml
{
    // CII: UN/CEFACT Cross Industry Invoice, the syntax of ZUGFeRD 2 and Factur-X (Factur-X 1.07, 7.2.2).
    private static readonly XNamespace Rsm = "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";
    private static readonly XNamespace Ram = "urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100";

    // ZUGFeRD 1's root and its context, for reading older invoices.
    private static readonly XNamespace Zf1 = "urn:ferd:CrossIndustryDocument:invoice:1p0";
    private static readonly XNamespace Zf1Ram = "urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:12";

    private const string XRechnungPrefix = "urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_";

    /// <summary>The file names a hybrid invoice's XML has had: Factur-X and ZUGFeRD 2.1 on, XRECHNUNG, ZUGFeRD 2.0 and 1.0.</summary>
    public static readonly string[] FileNames = ["factur-x.xml", "xrechnung.xml", "zugferd-invoice.xml", "ZUGFeRD-invoice.xml"];

    /// <summary>The XMP namespace of the Factur-X properties (Factur-X 1.07, 6.3.1): with the colon parts and the closing #.</summary>
    public const string Namespace = "urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#";

    /// <summary>The guideline ID (BT-24) of a CII invoice, or of a ZUGFeRD 1 one; null when there is none.</summary>
    /// <exception cref="ArgumentException">Not XML, or not an invoice in CII (or ZUGFeRD 1).</exception>
    public static string? Guideline(byte[] xml)
    {
        XElement root;
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            root = XElement.Load(reader);
        }
        catch (XmlException e)
        {
            throw new ArgumentException($"The invoice isn't well-formed XML: {e.Message}", nameof(xml), e);
        }

        if (root.Name == Rsm + "CrossIndustryInvoice")
        {
            return root.Element(Rsm + "ExchangedDocumentContext")?.Element(Ram + "GuidelineSpecifiedDocumentContextParameter")?.Element(Ram + "ID")?.Value.Trim();
        }

        if (root.Name == Zf1 + "CrossIndustryDocument")
        {
            return root.Element(Zf1 + "SpecifiedExchangedDocumentContext")?.Element(Zf1Ram + "GuidelineSpecifiedDocumentContextParameter")?.Element(Zf1Ram + "ID")?.Value.Trim();
        }

        throw new ArgumentException(
            $"The XML is a {root.Name.LocalName} in {root.Name.NamespaceName}, not a ZUGFeRD or Factur-X invoice: an rsm:CrossIndustryInvoice in {Rsm.NamespaceName}.",
            nameof(xml));
    }

    /// <summary>The profile a guideline ID names (Factur-X 1.07, 7.3.1; KoSIT for XRechnung); null for one PdfOmnibus doesn't know.</summary>
    public static InvoiceProfile? Profile(string? guideline) => guideline switch
    {
        "urn:factur-x.eu:1p0:minimum" => InvoiceProfile.Minimum,
        "urn:factur-x.eu:1p0:basicwl" => InvoiceProfile.BasicWL,
        "urn:cen.eu:en16931:2017#compliant#urn:factur-x.eu:1p0:basic" => InvoiceProfile.Basic,
        "urn:cen.eu:en16931:2017" => InvoiceProfile.EN16931,
        "urn:cen.eu:en16931:2017#conformant#urn:factur-x.eu:1p0:extended" => InvoiceProfile.Extended,
        { } id when id.StartsWith(XRechnungPrefix, StringComparison.Ordinal) => InvoiceProfile.XRechnung,
        _ => null,
    };

    /// <summary>The XRechnung version a guideline ID names: <c>3.0</c> of <c>...xrechnung_3.0</c>.</summary>
    public static string XRechnungVersion(string guideline)
    {
        string rest = guideline[XRechnungPrefix.Length..];
        int end = rest.IndexOf('#', StringComparison.Ordinal);
        return end < 0 ? rest : rest[..end];
    }

    /// <summary>fx:ConformanceLevel: the profile's name as Factur-X writes it, with its spaces.</summary>
    public static string ConformanceLevel(InvoiceProfile profile) => profile switch
    {
        InvoiceProfile.Minimum => "MINIMUM",
        InvoiceProfile.BasicWL => "BASIC WL",
        InvoiceProfile.Basic => "BASIC",
        InvoiceProfile.EN16931 => "EN 16931",
        InvoiceProfile.Extended => "EXTENDED",
        _ => "XRECHNUNG",
    };

    /// <summary>
    /// The relationship Factur-X 1.07 (6.2.2) gives the XML: Data where the PDF says more than the XML (MINIMUM, BASIC
    /// WL), Alternative where both are the invoice, which is all Germany allows for those profiles.
    /// </summary>
    public static PdfAttachmentRelationship Relationship(InvoiceProfile profile) =>
        profile is InvoiceProfile.Minimum or InvoiceProfile.BasicWL ? PdfAttachmentRelationship.Data : PdfAttachmentRelationship.Alternative;

    /// <summary>The Factur-X XMP properties and the extension schema that describes them (Factur-X 1.07, 6.3.1 and its sample XMP).</summary>
    public static XmpSchema Schema(string fileName, string version, InvoiceProfile profile) =>
        new("Factur-X PDFA Extension Schema", Namespace, "fx",
        [
            new XmpProperty("DocumentFileName", "Text", "external", "name of the embedded XML invoice file", fileName),
            new XmpProperty("DocumentType", "Text", "external", "INVOICE", "INVOICE"),
            new XmpProperty("Version", "Text", "external", "The actual version of the Factur-X XML schema", version),
            new XmpProperty("ConformanceLevel", "Text", "external", "The conformance level of the embedded Factur-X data", ConformanceLevel(profile)),
        ]);
}
