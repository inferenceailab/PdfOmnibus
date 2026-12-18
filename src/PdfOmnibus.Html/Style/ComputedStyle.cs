using PdfOmnibus.Html.Css;

namespace PdfOmnibus.Html.Style;

/// <summary>An element's computed style (CSS Cascade 4, 4.4): every property PdfOmnibus reads, with its computed value.</summary>
internal sealed class ComputedStyle
{
    private readonly Dictionary<string, CssValue> _values = new(StringComparer.Ordinal);

    internal ComputedStyle(ComputedStyle? parent) => Parent = parent;

    public ComputedStyle? Parent { get; }

    /// <summary>Custom properties (--name), inherited, as their component values.</summary>
    public Dictionary<string, List<CssComponent>> Custom { get; } = new(StringComparer.Ordinal);

    public CssValue this[string property]
    {
        get => _values[property];
        internal set => _values[property] = value;
    }

    public bool Has(string property) => _values.ContainsKey(property);

    /// <summary>
    /// The properties a style sheet of the page's or a style attribute gives an SVG element, over its presentation
    /// attributes: what its drawing has to take from here. Empty for other elements.
    /// </summary>
    public IReadOnlyCollection<string> Given { get; internal set; } = [];

    /// <summary>The font size in points.</summary>
    public double FontSize => ((LengthValue)_values["font-size"]).Points;

    public string Display => Keyword("display") ?? "inline";

    /// <summary>A transform or column layout still requested after the cascade, for the layout diagnostic.</summary>
    public string? UnsupportedLayout { get; internal set; }

    /// <summary>A keyword property's keyword; null when its value isn't one.</summary>
    public string? Keyword(string property) => (_values.GetValueOrDefault(property) as KeywordValue)?.Name;

    public LengthValue? Length(string property) => _values.GetValueOrDefault(property) as LengthValue;

    public CssColor Color(string property) => (_values.GetValueOrDefault(property) as ColorValue)?.Color ?? CssColor.Black;

    public IEnumerable<KeyValuePair<string, CssValue>> Values => _values;

    public override string ToString() => string.Join("; ", _values.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => $"{v.Key}: {v.Value}"));
}
