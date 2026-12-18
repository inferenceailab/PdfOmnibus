using System.Xml;
using System.Xml.Linq;
using System.Xml.Xsl;

namespace PdfOmnibus.Fo;

/// <summary>
/// An XSL-FO document as a tree of formatting objects: loaded from FO, or produced from XML by an XSLT stylesheet,
/// as Antenna House Formatter and Apache FOP take their input.
/// </summary>
/// <remarks>
/// <para><b>XSLT 1.0</b>, through .NET's <see cref="XslCompiledTransform"/>; a stylesheet that declares a later
/// version runs in forward-compatible mode, as the XSLT 1.0 specification says. Scripts and the
/// <c>document()</c> function are off.</para>
/// <para><b>The supported part of XSL-FO</b> is what real documents have needed so far. An element outside it is
/// refused with an <see cref="FoException"/> that names it; a property outside it is left out with a warning in
/// <see cref="Warnings"/>.</para>
/// </remarks>
public sealed class FoDocument
{
    /// <summary>The XSL-FO namespace.</summary>
    public const string Namespace = "http://www.w3.org/1999/XSL/Format";

    /// <summary>Antenna House's extensions' namespace (axf:).</summary>
    public const string AntennaHouseNamespace = "http://www.antennahouse.com/names/XSL/Extensions";

    // What axf:document-info may set, as Antenna House names it.
    private static readonly HashSet<string> DocumentInfoNames = ["title", "subject", "author", "keywords", "creator", "producer"];

    // The formatting objects PdfOmnibus formats (XSL 1.1, chapter 6).
    internal static readonly HashSet<string> Supported =
    [
        "root", "layout-master-set", "simple-page-master",
        "region-body", "region-before", "region-after", "region-start", "region-end",
        "page-sequence-master", "single-page-master-reference", "repeatable-page-master-reference",
        "repeatable-page-master-alternatives", "conditional-page-master-reference",
        "page-sequence", "flow", "static-content",
        "block", "block-container", "inline", "inline-container", "page-number", "page-number-citation", "leader", "external-graphic",
        "instream-foreign-object", "declarations",
        "table", "table-column", "table-header", "table-body", "table-footer", "table-row", "table-cell",
        "list-block", "list-item", "list-item-label", "list-item-body",
        "basic-link", "bookmark-tree", "bookmark", "bookmark-title", "marker", "retrieve-marker",
        "footnote", "footnote-body",
    ];

    // Formatting objects whose text is content; elsewhere text between elements is formatting white space.
    private static readonly HashSet<string> TextHolders = ["block", "inline", "basic-link", "leader", "table-cell", "block-container", "flow", "static-content", "bookmark-title", "marker"];

    private readonly List<string> _warnings;

    internal FoDocument(FoElement root, List<string> warnings, Dictionary<string, string> info)
    {
        Root = root;
        _warnings = warnings;
        DocumentInfo = info;
    }

    /// <summary>
    /// The document information Antenna House's <c>axf:document-info</c> elements give, by name: title, subject,
    /// author, keywords, creator, producer. The formatter writes it to the document.
    /// </summary>
    public IReadOnlyDictionary<string, string> DocumentInfo { get; }

    /// <summary>The <c>fo:root</c> element.</summary>
    public FoElement Root { get; }

    /// <summary>What was left out because PdfOmnibus doesn't support it, each once.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>Runs an XSLT stylesheet over XML and reads the result as XSL-FO.</summary>
    /// <param name="xml">The source document.</param>
    /// <param name="stylesheetPath">The stylesheet; <c>xsl:import</c> and <c>xsl:include</c> resolve against its folder.</param>
    /// <param name="arguments">Stylesheet parameters, if any.</param>
    /// <param name="options">The formatter's defaults; null for Antenna House's.</param>
    /// <exception cref="XsltException">The stylesheet doesn't compile or fails.</exception>
    /// <exception cref="FoException">The result isn't XSL-FO PdfOmnibus can format.</exception>
    public static FoDocument Transform(Stream xml, string stylesheetPath, XsltArgumentList? arguments = null, FoOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(stylesheetPath);
        var transform = new XslCompiledTransform();
        transform.Load(Path.GetFullPath(stylesheetPath), XsltSettings.Default, new XmlUrlResolver());
        return Transform(xml, transform, arguments, options);
    }

    /// <summary>Runs a compiled stylesheet over XML and reads the result as XSL-FO: compile once, transform many.</summary>
    /// <inheritdoc cref="Transform(Stream, string, XsltArgumentList?, FoOptions?)"/>
    public static FoDocument Transform(Stream xml, XslCompiledTransform stylesheet, XsltArgumentList? arguments = null, FoOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(stylesheet);
        var result = new XDocument();
        using (XmlReader reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null }))
        using (XmlWriter writer = result.CreateWriter())
        {
            stylesheet.Transform(reader, arguments, writer);
        }

        return Load(result, options);
    }

    /// <summary>Reads an XSL-FO document.</summary>
    /// <exception cref="FoException">Not XSL-FO PdfOmnibus can format.</exception>
    public static FoDocument Load(Stream fo, FoOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(fo);
        using XmlReader reader = XmlReader.Create(fo, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        return Load(XDocument.Load(reader), options);
    }

    /// <summary>Reads an XSL-FO document already in memory.</summary>
    /// <exception cref="FoException">Not XSL-FO PdfOmnibus can format.</exception>
    public static FoDocument Load(XDocument fo, FoOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(fo);
        XElement root = fo.Root ?? throw new FoException("The document is empty.");
        if (root.Name != XName.Get("root", Namespace))
        {
            throw new FoException($"The document's root is {root.Name}, not fo:root.");
        }

        var warnings = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Warn(string message)
        {
            if (seen.Add(message))
            {
                warnings.Add(message);
            }
        }

        var info = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XElement entry in root.Elements(XName.Get("document-info", AntennaHouseNamespace)))
        {
            string name = entry.Attribute("name")?.Value ?? "";
            if (DocumentInfoNames.Contains(name))
            {
                info[name] = entry.Attribute("value")?.Value ?? "";
            }
            else
            {
                Warn($"axf:document-info name=\"{name}\" isn't supported; it was left out (at /root).");
            }
        }

        FoElement tree = Element(root, null, 1, new FoStyles(options ?? new FoOptions()), Warn);
        return new FoDocument(tree, warnings, info);
    }

    // Text that is one XML element, parsed; null when it isn't. No DTDs, no external entities.
    private static XElement? Markup(string text)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XElement.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static FoElement Element(XElement source, FoElement? parent, int number, FoStyles styles, Action<string> warn)
    {
        var specified = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XAttribute attribute in source.Attributes())
        {
            if (attribute.IsNamespaceDeclaration)
            {
                continue;
            }

            if (attribute.Name.Namespace == AntennaHouseNamespace && FoProperties.IsKnown("axf:" + attribute.Name.LocalName))
            {
                specified["axf:" + attribute.Name.LocalName] = attribute.Value;
                continue;
            }

            if (attribute.Name.Namespace != XNamespace.None)
            {
                warn($"The attribute {attribute.Name.LocalName} in namespace {attribute.Name.NamespaceName} isn't supported; it was left out.");
                continue;
            }

            specified[attribute.Name.LocalName] = attribute.Value;
        }

        string Path() => parent is null ? $"/{source.Name.LocalName}" : FoElement.ChildPath(parent, source.Name.LocalName, number);
        if (source.Name.LocalName == "declarations")
        {
            // Color profiles (6.4.2, 6.4.3): rgb-icc() is drawn by its CMYK values or its fallback, so they are only read past.
            foreach (XElement declared in source.Elements().Where(e => e.Name != XName.Get("color-profile", Namespace)))
            {
                warn($"{declared.Name} in fo:declarations isn't supported; it was left out (at {Path()}).");
            }

            return new FoElement(parent, styles.Of(parent?.Style, "declarations", new Dictionary<string, string>(), warn), number);
        }

        var element = new FoElement(parent, styles.Of(parent?.Style, source.Name.LocalName, specified, message => warn($"{Path()}: {message}")), number);
        if (element.Name == "instream-foreign-object")
        {
            // Its content is another vocabulary's: SVG or Barcode4J's barcodes, read on their own terms. Empty, it draws nothing.
            XElement[] foreign = [.. source.Elements()];
            string text = string.Concat(source.Nodes().OfType<XText>().Select(t => t.Value)).Trim();
            if (foreign.Length == 0 && text.Length == 0)
            {
                warn($"fo:instream-foreign-object is empty; nothing was drawn (at {element.Path}).");
                return element;
            }

            // SVG given as text, as xsl:value-of copies markup kept in the data as text, is read as markup, as Antenna
            // House reads it.
            if (foreign.Length == 0 && text.StartsWith('<') && Markup(text) is { } parsed)
            {
                foreign = [parsed];
                text = "";
            }

            element.Drawing = foreign is [{ } svg] && FoSvg.IsSvg(svg) && text.Length == 0 ? FoSvg.Read(svg, element.Path)
                : foreign is [{ } barcode] && FoBarcode.IsBarcode(barcode) && text.Length == 0 ? FoBarcode.Read(barcode, element.Path, warn)
                : throw new FoException($"fo:instream-foreign-object holds {(foreign.Length == 0 ? "text" : string.Join(", ", foreign.Select(f => f.Name.ToString())))}; PdfOmnibus draws one svg element or one Barcode4J barcode (at {element.Path}).");
            return element;
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (XNode node in source.Nodes())
        {
            switch (node)
            {
                case XElement child when child.Name.Namespace == Namespace:
                    string name = child.Name.LocalName;
                    counts[name] = counts.GetValueOrDefault(name) + 1;
                    if (!Supported.Contains(name))
                    {
                        throw new FoException($"fo:{name} isn't supported (at {FoElement.ChildPath(element, name, counts[name])}).");
                    }

                    element.Add(Element(child, element, counts[name], styles, warn));
                    break;
                case XElement child when child.Name == XName.Get("document-info", AntennaHouseNamespace) && element.Name == "root":
                    break; // read above
                case XElement child:
                    throw new FoException($"The element {child.Name} isn't supported (at {element.Path}): only XSL-FO is.");
                case XText text when TextHolders.Contains(element.Name):
                    element.Add(new FoText(element, text.Value));
                    break;
                case XText text when !string.IsNullOrWhiteSpace(text.Value):
                    throw new FoException($"Text isn't allowed in fo:{element.Name} (at {element.Path}).");
            }
        }

        element.Complete();
        return element;
    }
}
