using System.Globalization;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

namespace PdfOmnibus.Fo;

/// <summary>A node of an XSL-FO tree: a formatting object, or the text inside one.</summary>
public abstract class FoNode
{
    private protected FoNode(FoElement? parent) => Parent = parent;

    /// <summary>The formatting object this node is in; null for the root.</summary>
    public FoElement? Parent { get; }
}

/// <summary>Text inside a formatting object, as the FO document has it: white space is handled at layout.</summary>
public sealed class FoText : FoNode
{
    internal FoText(FoElement parent, string text)
        : base(parent) => Text = text;

    /// <summary>The characters.</summary>
    public string Text { get; }
}

/// <summary>
/// A formatting object (<c>fo:block</c>, <c>fo:table</c> ...) with its properties: those specified on it, with
/// shorthands expanded, and computed ones (XSL 1.1, 5.1): a property not specified here is inherited from the parent
/// when the specification says so, and is otherwise its initial value.
/// </summary>
public sealed class FoElement : FoNode
{
    private readonly List<FoNode> _children = [];
    private readonly FoElement? _original; // the element this one is a copy of, whose path it has
    private readonly int _number; // which of its parent's children of its name it is, from 1

    /// <param name="parent">The element it is in; null for the root.</param>
    /// <param name="style">Its name and properties, shared with the elements that have the same (<see cref="FoStyles"/>).</param>
    /// <param name="number">Which of the parent's children of its name it is, from 1.</param>
    internal FoElement(FoElement? parent, FoStyle style, int number)
        : base(parent)
    {
        Style = style;
        _number = number;
    }

    private FoElement(FoElement parent, FoElement original)
        : this(parent, new FoStyle(parent.Style, original.Name, original.Style.Specified, original.Options), original._number)
    {
        _original = original;
        Drawing = original.Drawing;
        MarginRow = original.MarginRow;
    }

    /// <summary>The element's name, properties and what is computed from them.</summary>
    internal FoStyle Style { get; }

    /// <summary>The element's local name: <c>block</c> for <c>fo:block</c>.</summary>
    public string Name => Style.Name;

    /// <summary>Where the element is: <c>/root/page-sequence[1]/flow[1]/block[3]</c>, for messages.</summary>
    /// <remarks>Put together when asked for: kept for each element, the paths were a large document's largest part.</remarks>
    public string Path => _original is not null ? _original.Path : Parent is null ? $"/{Name}" : ChildPath(Parent, Name, _number);

    /// <summary>The path of a parent's child: its name and which of the children of that name it is, from 1.</summary>
    internal static string ChildPath(FoElement parent, string name, int number) => $"{parent.Path}/{name}[{number}]";

    /// <summary>The children, elements and text, in document order.</summary>
    public IReadOnlyList<FoNode> Children => _children;

    /// <summary>The child elements.</summary>
    public IEnumerable<FoElement> Elements => _children.OfType<FoElement>();

    /// <summary>The formatter's defaults: font, font size, border widths.</summary>
    public FoOptions Options => Style.Options;

    /// <summary>An fo:instream-foreign-object's drawing: SVG or a barcode.</summary>
    internal IFoDrawing? Drawing { get; set; }

    /// <summary>An fo:table that is a row of CSS margin boxes, which the HTML package lays out: its columns sized on each page.</summary>
    internal FoMarginRow? MarginRow { get; set; }

    /// <summary>The child elements of this name.</summary>
    public IEnumerable<FoElement> ElementsNamed(string name) => Elements.Where(e => e.Name == name);

    /// <summary>
    /// A copy of this element and everything in it under another parent, which it inherits from: a marker's content
    /// where fo:retrieve-marker takes it (XSL 1.1, 6.13.6).
    /// </summary>
    internal FoElement CopyUnder(FoElement parent)
    {
        var copy = new FoElement(parent, this);
        foreach (FoNode child in _children)
        {
            copy.Add(child is FoElement element ? element.CopyUnder(copy) : new FoText(copy, ((FoText)child).Text));
        }

        return copy;
    }

    internal void Add(FoNode child) => _children.Add(child);

    /// <summary>All children are added: the list keeps no room for more.</summary>
    internal void Complete() => _children.TrimExcess();

    /// <summary>Whether the property is specified on this element (or set by a shorthand on it).</summary>
    public bool IsSpecified(string property) => Style.Specified.ContainsKey(property);

    /// <summary>
    /// The property's value as text: specified here, else inherited (for an inherited property), else initial.
    /// Empty when it has no value.
    /// </summary>
    public string Get(string property)
    {
        if (Style.Values is not { } known)
        {
            return Compute(property);
        }

        return known.TryGetValue(property, out string? value) ? value : known[property] = Compute(property);
    }

    private string Compute(string property)
    {
        if (Style.Specified.TryGetValue(property, out string? value))
        {
            return value.Trim();
        }

        if (FoProperties.IsInherited(property) && Parent is not null)
        {
            return Parent.Get(property);
        }

        return property switch
        {
            "font-family" => Options.FontFamily,
            _ when property.StartsWith("border-", StringComparison.Ordinal) && property.EndsWith("-color", StringComparison.Ordinal) => Get("color"),
            _ => FoProperties.Initial(property),
        };
    }

    /// <summary>The computed font size in points (7.9.4): keywords, lengths, ems and percentages of the parent's.</summary>
    public double FontSize => double.IsNaN(Style.FontSize) ? Style.FontSize = ComputeFontSize() : Style.FontSize;

    private double ComputeFontSize()
    {
        double parent = Parent?.FontSize ?? Options.FontSize;
        if (!Style.Specified.TryGetValue("font-size", out string? value))
        {
            return parent;
        }

        value = value.Trim();
        double? keyword = value switch
        {
            "xx-small" => -3,
            "x-small" => -2,
            "small" => -1,
            "medium" => 0,
            "large" => 1,
            "x-large" => 2,
            "xx-large" => 3,
            _ => null,
        };
        if (keyword is double step)
        {
            return Options.FontSize * Math.Pow(1.2, step);
        }

        if (value == "larger")
        {
            return parent * 1.2;
        }

        if (value == "smaller")
        {
            return parent / 1.2;
        }

        return LengthOf("font-size", value, parent).Resolve(parent);
    }

    /// <summary>
    /// The computed line height in points (7.16.4): <c>normal</c> as the options say, a number times the font size, a
    /// length or a percentage of the font size. Inherited, a number or <c>normal</c> applies to each element's own
    /// font size, a length as the parent computed it.
    /// </summary>
    public double LineHeight => double.IsNaN(Style.LineHeight) ? Style.LineHeight = ComputeLineHeight() : Style.LineHeight;

    private double ComputeLineHeight()
    {
        if (!Style.Specified.TryGetValue("line-height", out string? value))
        {
            if (Parent is null)
            {
                return Options.NormalLineHeight * FontSize;
            }

            value = Parent.Get("line-height");
            if (!Relative(value))
            {
                return Parent.LineHeight;
            }
        }

        value = value.Trim();
        return value == "normal" ? Options.NormalLineHeight * FontSize
            : double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double factor) ? factor * FontSize
            : LengthOf("line-height", value, FontSize).Resolve(FontSize);

        static bool Relative(string value) =>
            value.Trim() == "normal" || double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    }

    /// <summary>The computed font weight, 100 to 900 (7.9.9): bolder and lighter step from the parent's.</summary>
    public int FontWeight => Style.FontWeight == 0 ? Style.FontWeight = ComputeFontWeight() : Style.FontWeight;

    private int ComputeFontWeight()
    {
        int parent = Parent?.FontWeight ?? 400;
        if (!Style.Specified.TryGetValue("font-weight", out string? value))
        {
            return parent;
        }

        return value.Trim() switch
        {
            "normal" => 400,
            "bold" => 700,
            "bolder" => parent < 400 ? 400 : parent < 600 ? 700 : 900,
            "lighter" => parent > 700 ? 700 : parent > 500 ? 400 : 100,
            var number when int.TryParse(number, out int weight) && weight is >= 100 and <= 900 => weight,
            var other => throw new FoException($"{Path}: font-weight=\"{other}\" is not a weight."),
        };
    }

    /// <summary>The style of face the element's text asks for: bold from weight 600, italic for italic, oblique and backslant.</summary>
    public FontStyle FontStyle =>
        (FontWeight >= 600 ? FontStyle.Bold : FontStyle.Regular)
        | (Get("font-style") is "italic" or "oblique" or "backslant" ? FontStyle.Italic : FontStyle.Regular);

    /// <summary>A length property, in points or as a percentage, or null for <c>auto</c> (or no value).</summary>
    /// <exception cref="FoException">The value isn't a length.</exception>
    public FoLength? Length(string property)
    {
        string value = Get(property);
        return value is "" or "auto" ? null : LengthOf(property, value, FontSize);
    }

    // A property's value as a length; the element's path is put together only for the error.
    private FoLength LengthOf(string property, string value, double fontSize) =>
        FoValues.TryLength(value, fontSize, out FoLength length) ? length : FoValues.Length($"{Path}: {property}", value, fontSize);

    /// <summary>A length property in points: a percentage taken of <paramref name="whole"/>, <c>auto</c> as <paramref name="auto"/>.</summary>
    public double Points(string property, double whole = 0, double auto = 0) => Length(property)?.Resolve(whole) ?? auto;

    /// <summary>A color property; null for transparent.</summary>
    public Color? Color(string property)
    {
        string value = Get(property);
        Color? color = null;
        if (value.Length > 0 && !FoValues.TryColor(value, out color))
        {
            color = FoValues.Color($"{Path}: {property}", value); // the error, with the element's path
        }

        return color is { } c ? Output(c) : null;
    }

    /// <summary>A color as the options put it in the document: as gray when they ask for grayscale, as it is otherwise.</summary>
    internal Color Output(Color color)
    {
        return !Options.Grayscale ? color : color switch
        {
            { Space: DeviceColorSpace.DeviceRgb, Components: [var r, var g, var b] } => Gray(r, g, b),
            { Space: DeviceColorSpace.DeviceCmyk, Components: [var c, var m, var y, var k] } => Gray(Light(c, k), Light(m, k), Light(y, k)),
            _ => color,
        };

        static Color Gray(double r, double g, double b) => Content.Color.Gray(Math.Clamp((0.3 * r) + (0.59 * g) + (0.11 * b), 0, 1));

        // What an ink and black leave of its light, to 8 bits: Antenna House turns CMYK into RGB this way first.
        static double Light(double ink, double black) => Math.Round((1 - ink) * (1 - black) * 255, MidpointRounding.AwayFromZero) / 255;
    }

    /// <summary>A side's border width in points: 0 when its style is none or hidden, the keywords as the options say.</summary>
    /// <param name="side">top, bottom, left or right (or before, after, start, end).</param>
    public double BorderWidth(string side)
    {
        if (Get($"border-{side}-style") is "none" or "hidden")
        {
            return 0;
        }

        return Get($"border-{side}-width") switch
        {
            "thin" => Options.ThinBorder,
            "medium" => Options.MediumBorder,
            "thick" => Options.ThickBorder,
            var value => LengthOf($"border-{side}-width", value, FontSize).Value,
        };
    }

    /// <inheritdoc/>
    public override string ToString() => $"fo:{Name} ({Path})";
}
