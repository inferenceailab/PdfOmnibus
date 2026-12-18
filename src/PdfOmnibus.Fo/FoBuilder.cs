using System.Xml.Linq;

namespace PdfOmnibus.Fo;

/// <summary>
/// Builds an FO tree in code: what <see cref="FoDocument.Load(XDocument, FoOptions?)"/> builds from XML, with the
/// same checks, for the HTML package, which lays styled boxes out as formatting objects (ADR 0005). Properties are
/// given as XSL-FO writes them, shorthands expanded as they are for XML.
/// </summary>
internal sealed class FoBuilder
{
    private readonly List<string> _warnings = [];
    private readonly HashSet<string> _seen = [];
    private readonly FoStyles _styles;
    private readonly Dictionary<FoElement, Dictionary<string, int>> _counts = new(ReferenceEqualityComparer.Instance);

    public FoBuilder(FoOptions? options = null)
    {
        _styles = new FoStyles(options ?? new FoOptions());
        Root = new FoElement(null, _styles.Of(null, "root", new Dictionary<string, string>(), Warn), 1);
    }

    /// <summary>The fo:root.</summary>
    public FoElement Root { get; }

    public void Warn(string message)
    {
        if (_seen.Add(message))
        {
            _warnings.Add(message);
        }
    }

    /// <summary>A formatting object with its properties, as the last child of <paramref name="parent"/>.</summary>
    /// <exception cref="FoException">A formatting object PdfOmnibus doesn't format.</exception>
    public FoElement Add(FoElement parent, string name, IReadOnlyDictionary<string, string>? properties = null)
    {
        int number = Number(parent, name);
        if (!FoDocument.Supported.Contains(name))
        {
            throw new FoException($"fo:{name} isn't supported (at {FoElement.ChildPath(parent, name, number)}).");
        }

        var specified = (properties ?? new Dictionary<string, string>()).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var element = new FoElement(parent, _styles.Of(parent.Style, name, specified, message => Warn($"{FoElement.ChildPath(parent, name, number)}: {message}")), number);
        parent.Add(element);
        return element;
    }

    /// <summary>Text, inside a formatting object that holds text.</summary>
    public void Text(FoElement parent, string text)
    {
        if (text.Length > 0)
        {
            parent.Add(new FoText(parent, text));
        }
    }

    /// <summary>An fo:instream-foreign-object drawing an SVG element.</summary>
    public FoElement Svg(FoElement parent, XElement svg, IReadOnlyDictionary<string, string>? properties = null)
    {
        FoElement element = Add(parent, "instream-foreign-object", properties);
        element.Drawing = FoSvg.Read(svg, element.Path);
        return element;
    }

    /// <summary>The document: its tree, the warnings met building it, and its information.</summary>
    public FoDocument Build(IReadOnlyDictionary<string, string>? info = null) =>
        new(Root, _warnings, (info ?? new Dictionary<string, string>()).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal));

    // Which of the parent's children of this name the next one is, from 1.
    private int Number(FoElement parent, string name)
    {
        if (!_counts.TryGetValue(parent, out Dictionary<string, int>? counts))
        {
            _counts[parent] = counts = new Dictionary<string, int>(StringComparer.Ordinal);
        }

        return counts[name] = counts.GetValueOrDefault(name) + 1;
    }
}
