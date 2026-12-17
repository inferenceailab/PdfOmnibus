using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace PdfOmnibus;

/// <summary>
/// The XMP metadata packet (ISO 32000-1, 14.3.2; XMP, ISO 16684-1): the document information as
/// RDF/XML, which PDF/A requires and PDF 2.0 prefers to the information dictionary.
/// </summary>
/// <remarks>
/// <para>PdfOmnibus writes it from <see cref="DocumentInfo"/> every time the document is saved, so both always
/// hold the same values, mapped as PDF/A (ISO 19005-1, 6.7.3) does:</para>
/// <code>
/// Title    dc:title (x-default)        Creator       xmp:CreatorTool
/// Author   dc:creator (one entry)      Producer      pdf:Producer
/// Subject  dc:description (x-default)  CreationDate  xmp:CreateDate
/// Keywords pdf:Keywords                ModDate       xmp:ModifyDate
/// </code>
/// </remarks>
internal static class XmpMetadata
{
    private static readonly XNamespace X = "adobe:ns:meta/";
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Xmp = "http://ns.adobe.com/xap/1.0/";
    private static readonly XNamespace Pdf = "http://ns.adobe.com/pdf/1.3/";
    private static readonly XNamespace XmpMM = "http://ns.adobe.com/xap/1.0/mm/";
    private static readonly XNamespace PdfAId = "http://www.aiim.org/pdfa/ns/id/";
    private static readonly XNamespace PdfUAId = "http://www.aiim.org/pdfua/ns/id/";
    private static readonly XNamespace PdfAExtension = "http://www.aiim.org/pdfa/ns/extension/";
    private static readonly XNamespace PdfASchema = "http://www.aiim.org/pdfa/ns/schema#";
    private static readonly XNamespace PdfAProperty = "http://www.aiim.org/pdfa/ns/property#";

    /// <summary>
    /// The packet in UTF-8: the XML between the xpacket instructions, then room to edit it in place. A PDF/A level
    /// is named with the PDF/A identification schema (ISO 19005-2, 6.6.4).
    /// </summary>
    /// <param name="info">The document information the packet says again.</param>
    /// <param name="documentId">The document's ID, for xmpMM:DocumentID and InstanceID.</param>
    /// <param name="pdfA">The PDF/A level to name, or none.</param>
    /// <param name="pdfUA">The PDF/UA level to name, or none.</param>
    /// <param name="extensions">Schemas of other properties to write, such as an invoice's; a PDF/A file describes them.</param>
    public static byte[] Build(DocumentInfo info, Guid documentId, PdfAConformance pdfA = PdfAConformance.None, PdfUAConformance pdfUA = PdfUAConformance.None,
        IEnumerable<XmpSchema>? extensions = null)
    {
        var description = new XElement(Rdf + "Description",
            new XAttribute(Rdf + "about", ""),
            new XAttribute(XNamespace.Xmlns + "dc", Dc),
            new XAttribute(XNamespace.Xmlns + "xmp", Xmp),
            new XAttribute(XNamespace.Xmlns + "pdf", Pdf),
            new XAttribute(XNamespace.Xmlns + "xmpMM", XmpMM),
            new XElement(Dc + "format", "application/pdf"));

        AddLanguageAlternative(description, Dc + "title", info.Title);
        if (info.Author is { } author)
        {
            description.Add(new XElement(Dc + "creator", new XElement(Rdf + "Seq", new XElement(Rdf + "li", author))));
        }

        AddLanguageAlternative(description, Dc + "description", info.Subject);
        AddText(description, Pdf + "Keywords", info.Keywords);
        AddText(description, Xmp + "CreatorTool", info.Creator);
        AddText(description, Pdf + "Producer", info.Producer);
        AddText(description, Xmp + "CreateDate", Date(info.CreationDate));
        AddText(description, Xmp + "ModifyDate", Date(info.ModificationDate));
        AddText(description, Xmp + "MetadataDate", Date(info.ModificationDate ?? info.CreationDate));
        AddText(description, XmpMM + "DocumentID", $"uuid:{documentId}");
        AddText(description, XmpMM + "InstanceID", $"uuid:{documentId}");
        if (pdfA != PdfAConformance.None)
        {
            description.Add(new XAttribute(XNamespace.Xmlns + "pdfaid", PdfAId));
            description.Add(new XElement(PdfAId + "part", pdfA.Part().ToString(System.Globalization.CultureInfo.InvariantCulture)));
            description.Add(new XElement(PdfAId + "conformance", pdfA.Letter()));
        }

        var schemas = new List<XmpSchema>();
        if (pdfUA != PdfUAConformance.None)
        {
            schemas.Add(new XmpSchema("PDF/UA Universal Accessibility Schema", PdfUAId.NamespaceName, "pdfuaid",
                [new XmpProperty("part", "Integer", "internal", "The part of ISO 14289 the file conforms to", "1")]));
        }

        schemas.AddRange(extensions ?? []);
        foreach (XmpSchema schema in schemas)
        {
            XNamespace ns = schema.NamespaceUri;
            description.Add(new XAttribute(XNamespace.Xmlns + schema.Prefix, ns));
            foreach (XmpProperty property in schema.Properties)
            {
                description.Add(new XElement(ns + property.Name, property.Value));
            }
        }

        // PDF/A allows only its predefined schemas, and those an extension schema describes (ISO 19005-2, 6.6.2.3):
        // pdfuaid and any other added here aren't predefined, so a PDF/A file describes them, all in one bag.
        if (pdfA != PdfAConformance.None && schemas.Count > 0)
        {
            description.Add(new XAttribute(XNamespace.Xmlns + "pdfaExtension", PdfAExtension));
            description.Add(new XAttribute(XNamespace.Xmlns + "pdfaSchema", PdfASchema));
            description.Add(new XAttribute(XNamespace.Xmlns + "pdfaProperty", PdfAProperty));
            description.Add(new XElement(PdfAExtension + "schemas", new XElement(Rdf + "Bag", schemas.Select(schema => new XElement(Rdf + "li",
                new XAttribute(Rdf + "parseType", "Resource"),
                new XElement(PdfASchema + "schema", schema.Name),
                new XElement(PdfASchema + "namespaceURI", schema.NamespaceUri),
                new XElement(PdfASchema + "prefix", schema.Prefix),
                new XElement(PdfASchema + "property", new XElement(Rdf + "Seq", schema.Properties.Select(property => new XElement(Rdf + "li",
                    new XAttribute(Rdf + "parseType", "Resource"),
                    new XElement(PdfAProperty + "name", property.Name),
                    new XElement(PdfAProperty + "valueType", property.ValueType),
                    new XElement(PdfAProperty + "category", property.Category),
                    new XElement(PdfAProperty + "description", property.Description))))))))));
        }

        var packet = new XElement(X + "xmpmeta",
            new XAttribute(XNamespace.Xmlns + "x", X),
            new XElement(Rdf + "RDF", new XAttribute(XNamespace.Xmlns + "rdf", Rdf), description));

        // begin="﻿" marks the packet's encoding (here UTF-8); end="w" says it may be rewritten in place,
        // which the padding before it leaves room for (XMP part 1, 7.3).
        var text = new StringBuilder();
        text.Append("<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n");
        text.Append(packet.ToString(SaveOptions.None)).Append('\n');
        for (int i = 0; i < 20; i++)
        {
            text.Append(' ', 99).Append('\n');
        }

        text.Append("<?xpacket end=\"w\"?>");
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text.ToString().Replace("\r\n", "\n"));
    }

    // XMP dates are ISO 8601 with the offset: 2026-11-30T09:15:00+01:00.
    private static string? Date(DateTimeOffset? date) =>
        date?.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    private static void AddText(XElement description, XName name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            description.Add(new XElement(name, value));
        }
    }

    // A "language alternative": <dc:title><rdf:Alt><rdf:li xml:lang="x-default">...</rdf:li></rdf:Alt></dc:title>
    private static void AddLanguageAlternative(XElement description, XName name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            description.Add(new XElement(name, new XElement(Rdf + "Alt",
                new XElement(Rdf + "li", new XAttribute(XNamespace.Xml + "lang", "x-default"), value))));
        }
    }
}

/// <summary>A property of an XMP schema PDF/A doesn't predefine: its name, type, category and description, and its value.</summary>
internal sealed record XmpProperty(string Name, string ValueType, string Category, string Description, string Value);

/// <summary>An XMP schema PDF/A doesn't predefine, with the properties to write: what a PDF/A extension schema describes.</summary>
internal sealed record XmpSchema(string Name, string NamespaceUri, string Prefix, IReadOnlyList<XmpProperty> Properties);
