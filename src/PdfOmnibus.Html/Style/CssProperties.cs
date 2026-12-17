using PdfOmnibus.Html.Css;
using static PdfOmnibus.Html.Style.CssValueReader;

namespace PdfOmnibus.Html.Style;

/// <summary>A longhand property: whether it inherits, its initial value, and its grammar, which computes a value or rejects it.</summary>
internal sealed record CssProperty(string Name, bool Inherited, string Initial, Func<List<CssComponent>, ComputeContext, CssValue?> Compute)
{
    // Parse once during type initialization. Render threads only read the shared initial tokens.
    public List<CssComponent> InitialTokens { get; } = CssParser.ComponentValues(Initial);
}

/// <summary>
/// The properties PdfOmnibus's HTML layout reads (CSS 2.1, Paged Media 3, GCPM 3, Fonts 4, Text 3, Lists 3, Fragmentation
/// 3), their shorthands, and those it accepts and leaves out of layout (decoration print doesn't need, or browsers'
/// interaction). A value a property's grammar rejects makes its declaration invalid, dropped as CSS says.
/// </summary>
internal static class CssProperties
{
    public static readonly Dictionary<string, CssProperty> Longhands = new(StringComparer.Ordinal);

    /// <summary>Accepted, and left out of layout: the HTML package warns where it matters.</summary>
    public static readonly HashSet<string> Ignored =
    [
        "filter", "mix-blend-mode", "backdrop-filter", "outline", "outline-width",
        "outline-style", "outline-color", "outline-offset", "cursor", "pointer-events", "user-select", "resize", "z-index",
        "will-change", "transition", "transition-property", "transition-duration", "transition-timing-function", "transition-delay",
        "animation", "animation-name", "animation-duration", "color-scheme", "accent-color", "caret-color", "appearance",
        "background-repeat", "background-position", "background-size", "background-attachment", "background-origin", "background-clip",
        "font-variant-ligatures", "font-variant-numeric", "font-variant-east-asian",
        "font-variant-position", "font-optical-sizing", "font-synthesis", "text-rendering", "text-size-adjust", "image-rendering",
        "image-resolution", "image-orientation", "object-position", "marks", "bleed", "scroll-behavior", "touch-action",
        "content-visibility", "contain", "isolation", "speak", "line-break", "text-underline-offset", "text-decoration-thickness",
        "text-underline-position", "text-emphasis", "hanging-punctuation", "-webkit-print-color-adjust", "print-color-adjust",
        "color-adjust", "forced-color-adjust", "anchor-name",
    ];

    /// <summary>Accepted, and refused by the HTML package if they ask for a layout it doesn't do.</summary>
    public static readonly HashSet<string> LayoutModes =
    [
        "transform-origin", "column-gap", "column-rule", "column-span",
        "flex", "flex-direction", "flex-wrap", "flex-flow", "flex-grow", "flex-shrink", "flex-basis", "order", "justify-content",
        "align-items", "align-self", "align-content", "gap", "row-gap", "grid", "grid-template", "grid-template-columns",
        "grid-template-rows", "grid-template-areas", "grid-area", "grid-column", "grid-row", "grid-auto-flow", "grid-auto-columns",
        "grid-auto-rows", "place-items", "place-content", "place-self", "justify-items", "justify-self",
    ];

    private static readonly string[] Sides = ["top", "right", "bottom", "left"];

    static CssProperties()
    {
        Add("display", false, "inline", Display);
        Add("position", false, "static", Position);
        // Preserve unsupported layout requests through the cascade so layout can name the winning value.
        Add("transform", false, "none", Transform);
        Add("column-count", false, "auto", ColumnCount);
        Add("column-width", false, "auto", (values, context) => LengthOr(negative: false, percentages: false, "auto")(values, context) is { } width
            ? width is LengthValue ? Request(values) : width
            : null);
        foreach (string side in Sides)
        {
            Add(side, false, "auto", LengthOr(negative: true, "auto"));
            Add($"margin-{side}", false, "0", LengthOr(negative: true, "auto"));
            Add($"padding-{side}", false, "0", LengthOr(negative: false));
            Add($"border-{side}-width", false, "medium", BorderWidth);
            Add($"border-{side}-style", false, "none", Keywords("none", "hidden", "dotted", "dashed", "solid", "double", "groove", "ridge", "inset", "outset"));
            Add($"border-{side}-color", false, "currentcolor", Color);
        }

        Add("float", false, "none", Keywords("none", "left", "right", "footnote", "inline-start", "inline-end"));
        Add("clear", false, "none", Keywords("none", "left", "right", "both", "inline-start", "inline-end"));
        Add("width", false, "auto", LengthOr(negative: false, "auto", "min-content", "max-content", "fit-content"));
        Add("height", false, "auto", LengthOr(negative: false, "auto", "min-content", "max-content", "fit-content"));
        Add("min-width", false, "auto", LengthOr(negative: false, "auto"));
        Add("min-height", false, "auto", LengthOr(negative: false, "auto"));
        Add("max-width", false, "none", LengthOr(negative: false, "none"));
        Add("max-height", false, "none", LengthOr(negative: false, "none"));
        Add("box-sizing", false, "content-box", Keywords("content-box", "border-box"));
        Add("overflow", false, "visible", Keywords("visible", "hidden", "clip", "scroll", "auto"));
        Add("visibility", true, "visible", Keywords("visible", "hidden", "collapse"));
        Add("vertical-align", false, "baseline", LengthOr(negative: true, "baseline", "sub", "super", "text-top", "text-bottom", "middle", "top", "bottom"));
        Add("table-layout", false, "auto", Keywords("auto", "fixed"));
        Add("border-collapse", true, "separate", Keywords("separate", "collapse"));
        Add("border-spacing", true, "0", BorderSpacing);
        Add("caption-side", true, "top", Keywords("top", "bottom"));
        Add("empty-cells", true, "show", Keywords("show", "hide"));
        Add("direction", true, "ltr", Keywords("ltr", "rtl"));
        Add("unicode-bidi", false, "normal", Keywords("normal", "embed", "isolate", "bidi-override", "isolate-override", "plaintext"));
        Add("writing-mode", true, "horizontal-tb", Keywords("horizontal-tb", "vertical-rl", "vertical-lr", "sideways-rl", "sideways-lr"));
        Add("object-fit", false, "fill", Keywords("fill", "contain", "cover", "none", "scale-down"));

        Add("color", true, "black", Color);
        Add("background-color", false, "transparent", Color);
        Add("background-image", false, "none", Image);
        Add("font-family", true, "serif", FontFamily);
        Add("font-size", true, "medium", FontSize);
        Add("font-weight", true, "normal", FontWeight);
        Add("font-style", true, "normal", FontStyle);
        Add("font-variant-caps", true, "normal", Keywords("normal", "small-caps", "all-small-caps", "petite-caps", "all-petite-caps", "unicase", "titling-caps"));
        Add("font-kerning", true, "auto", Keywords("auto", "normal", "none"));
        Add("font-feature-settings", true, "normal", FeatureSettings);
        Add("font-stretch", true, "normal", FontStretch);
        Add("line-height", true, "normal", LineHeight);
        Add("text-align", true, "start", Keywords("start", "end", "left", "right", "center", "justify", "match-parent", "justify-all"));
        Add("text-align-last", true, "auto", Keywords("auto", "start", "end", "left", "right", "center", "justify"));
        Add("text-indent", true, "0", LengthOr(negative: true));
        Add("text-decoration-line", false, "none", DecorationLine);
        Add("text-decoration-color", false, "currentcolor", Color);
        Add("text-decoration-style", false, "solid", Keywords("solid", "double", "dotted", "dashed", "wavy"));
        Add("text-transform", true, "none", Keywords("none", "capitalize", "uppercase", "lowercase", "full-width"));
        Add("letter-spacing", true, "normal", LengthOr(negative: true, percentages: false, "normal"));
        Add("word-spacing", true, "normal", LengthOr(negative: true, "normal"));
        Add("white-space", true, "normal", Keywords("normal", "pre", "nowrap", "pre-wrap", "pre-line", "break-spaces"));
        Add("hyphens", true, "manual", Keywords("none", "manual", "auto"));
        Add("overflow-wrap", true, "normal", Keywords("normal", "break-word", "anywhere"));
        Add("word-break", true, "normal", Keywords("normal", "break-all", "keep-all", "break-word"));
        Add("tab-size", true, "8", TabSize);
        Add("quotes", true, "auto", Quotes);

        Add("list-style-type", true, "disc", ListStyleType);
        Add("list-style-position", true, "outside", Keywords("inside", "outside"));
        Add("list-style-image", true, "none", Image);
        Add("content", false, "normal", Content);
        Add("counter-reset", false, "none", Counters(0));
        Add("counter-increment", false, "none", Counters(1));
        Add("counter-set", false, "none", Counters(0));

        Add("break-before", false, "auto", Keywords("auto", "avoid", "always", "all", "avoid-page", "page", "left", "right", "recto", "verso", "avoid-column", "column", "avoid-region", "region"));
        Add("break-after", false, "auto", Keywords("auto", "avoid", "always", "all", "avoid-page", "page", "left", "right", "recto", "verso", "avoid-column", "column", "avoid-region", "region"));
        Add("break-inside", false, "auto", Keywords("auto", "avoid", "avoid-page", "avoid-column", "avoid-region"));
        Add("orphans", true, "2", PositiveInteger);
        Add("widows", true, "2", PositiveInteger);
        Add("page", false, "auto", PageName);
        Add("string-set", false, "none", StringSet);
        Add("bookmark-level", false, "none", BookmarkLevel);
        Add("bookmark-label", false, "content(text)", ContentList);
        Add("bookmark-state", false, "open", Keywords("open", "closed"));
        Add("footnote-display", false, "block", Keywords("block", "inline", "compact"));
        Add("footnote-policy", false, "auto", Keywords("auto", "line", "block"));
        Add("size", false, "auto", PageSize);
    }

    private static void Add(string name, bool inherited, string initial, Func<List<CssComponent>, ComputeContext, CssValue?> compute) =>
        Longhands[name] = new CssProperty(name, inherited, initial, compute);

    // --- Grammars ---

    // A layout PdfOmnibus doesn't do, as it was written, for the error that names it.
    private static StringValue Request(List<CssComponent> values) => new(CssStyleSheet.Text(values).Trim());

    private static CssValue? ColumnCount(List<CssComponent> values, ComputeContext context) => Tokens(values) is not [var only] ? null
        : Keyword(only) == "auto" ? new KeywordValue("auto")
        : Integer(only) switch
        {
            1 => new NumberValue(1), // one column is how blocks are laid out anyway
            > 1 => Request(values),
            _ => null,
        };

    // A list of transform functions (CSS Transforms 1, 11, and 2, 13). One that leaves the box as it is, such as the
    // translateZ(0) pages use to speed up browsers, counts as none.
    private static CssValue? Transform(List<CssComponent> values, ComputeContext context)
    {
        List<CssComponent> tokens = Tokens(values);
        if (tokens is [var only] && Keyword(only) == "none")
        {
            return new KeywordValue("none");
        }

        bool moves = false;
        foreach (CssComponent token in tokens)
        {
            if (token is not CssFunction function)
            {
                return null;
            }

            // Nothing moves when a distance or an angle is 0 and a scale is 1. calc() may be anything.
            List<CssComponent> arguments = [.. Tokens(function.Arguments).Where(a => a is not CssToken { Kind: CssTokenKind.Comma })];
            if (!arguments.All(a => a is CssFunction or CssToken { Kind: CssTokenKind.Number or CssTokenKind.Dimension or CssTokenKind.Percentage }))
            {
                return null;
            }

            double[] numbers = [.. arguments.Select(a => a switch
            {
                CssToken { Kind: CssTokenKind.Percentage } percentage => percentage.Number / 100,
                CssToken number => number.Number,
                _ => double.NaN,
            })];
            bool? still = (function.Name.ToLowerInvariant(), numbers.Length) switch
            {
                ("translate", 1 or 2) or ("translatex" or "translatey" or "translatez", 1) or ("translate3d", 3) => numbers.All(n => n == 0),
                ("rotate" or "rotatex" or "rotatey" or "rotatez" or "skewx" or "skewy", 1) or ("skew", 1 or 2) => numbers.All(n => n == 0),
                ("rotate3d", 4) => numbers[3] == 0,
                ("scale", 1 or 2) or ("scalex" or "scaley" or "scalez", 1) or ("scale3d", 3) => numbers.All(n => n == 1),
                ("matrix", 6) => numbers.SequenceEqual([1, 0, 0, 1, 0, 0]),
                ("matrix3d", 16) => numbers.Select((n, i) => n == (i % 5 == 0 ? 1 : 0)).All(same => same),
                ("perspective", 1) => false,
                _ => null,
            };
            if (still is null)
            {
                return null;
            }

            moves |= still == false;
        }

        return tokens.Count == 0 ? null : moves ? Request(values) : new KeywordValue("none");
    }

    private static Func<List<CssComponent>, ComputeContext, CssValue?> Keywords(params string[] keywords) =>
        (values, _) => Tokens(values) is [var only] && Keyword(only) is { } word && keywords.Contains(word) ? new KeywordValue(word) : null;

    private static Func<List<CssComponent>, ComputeContext, CssValue?> LengthOr(bool negative, params string[] keywords) =>
        LengthOr(negative, percentages: true, keywords);

    private static Func<List<CssComponent>, ComputeContext, CssValue?> LengthOr(bool negative, bool percentages, params string[] keywords) =>
        (values, context) => Tokens(values) is [var only]
            ? Keyword(only) is { } word ? keywords.Contains(word) ? new KeywordValue(word) : null : Length(only, context, percentages, negative)
            : null;

    private static CssValue? BorderWidth(List<CssComponent> values, ComputeContext context) => Tokens(values) is [var only]
        ? Keyword(only) switch
        {
            "thin" => new LengthValue(0.75),
            "medium" => new LengthValue(2.25),
            "thick" => new LengthValue(3.75),
            null => Length(only, context, percentages: false, negative: false),
            _ => null,
        }
        : null;

    internal static CssValue? Color(List<CssComponent> values, ComputeContext context)
    {
        if (Tokens(values) is not [var only])
        {
            return null;
        }

        CssColor? color = CssColorParser.Parse(only, out bool current);
        return current ? new ColorValue(context.Color) : color is { } c ? new ColorValue(c) : null;
    }

    private static CssValue? Image(List<CssComponent> values, ComputeContext context) => Tokens(values) switch
    {
        [var only] when Keyword(only) == "none" => new KeywordValue("none"),
        [CssToken { Kind: CssTokenKind.Url } url] => new UrlValue(url.Value),
        [CssFunction { Name: var name } f] when name.Equals("url", StringComparison.OrdinalIgnoreCase) && Tokens(f.Arguments) is [CssToken { Kind: CssTokenKind.String } s] => new UrlValue(s.Value),
        [CssFunction { Name: var name }] when name.EndsWith("gradient", StringComparison.OrdinalIgnoreCase) => new FunctionValue(name.ToLowerInvariant(), []),
        _ => null,
    };

    private static CssValue? Display(List<CssComponent> values, ComputeContext context)
    {
        string text = string.Join(" ", Tokens(values).Select(v => Keyword(v) ?? "?"));
        string? display = text switch
        {
            "none" or "block" or "inline" or "inline-block" or "list-item" or "table" or "inline-table" or "table-row-group" or "table-header-group"
                or "table-footer-group" or "table-row" or "table-column-group" or "table-column" or "table-cell" or "table-caption" or "flex"
                or "inline-flex" or "grid" or "inline-grid" or "flow-root" or "contents" or "run-in" => text,
            "block flow" => "block",
            "inline flow" => "inline",
            "inline flow-root" => "inline-block",
            "block flow-root" => "flow-root",
            "block table" => "table",
            "inline table" => "inline-table",
            "block flex" => "flex",
            "inline flex" => "inline-flex",
            "block grid" => "grid",
            "inline grid" => "inline-grid",
            "list-item block" or "block list-item" or "list-item block flow" or "block flow list-item" => "list-item",
            "inline list-item" or "list-item inline" => "inline list-item",
            _ => null,
        };
        return display is null ? null : new KeywordValue(display);
    }

    private static CssValue? Position(List<CssComponent> values, ComputeContext context) => Tokens(values) switch
    {
        [var only] when Keyword(only) is "static" or "relative" or "absolute" or "fixed" or "sticky" => new KeywordValue(Keyword(only)!),
        [CssFunction { Name: var name } f] when name.Equals("running", StringComparison.OrdinalIgnoreCase) && Tokens(f.Arguments) is [var id] && Keyword(id) is { } running
            => new FunctionValue("running", [new StringValue(((CssToken)id).Value)]),
        _ => null,
    };

    private static CssValue? BorderSpacing(List<CssComponent> values, ComputeContext context)
    {
        List<CssComponent> tokens = Tokens(values);
        if (tokens.Count is not (1 or 2))
        {
            return null;
        }

        List<LengthValue?> lengths = [.. tokens.Select(t => Length(t, context, percentages: false, negative: false))];
        return lengths.Contains(null) ? null : new ListValue([lengths[0]!, lengths[^1]!]);
    }

    // Generic families stay keywords; a family's name is a string, or identifiers joined by single spaces (CSS Fonts 4, 2.1).
    private static CssValue? FontFamily(List<CssComponent> values, ComputeContext context)
    {
        var families = new List<CssValue>();
        foreach (List<CssComponent> part in Split(values))
        {
            List<CssComponent> tokens = Tokens(part);
            if (tokens is [CssToken { Kind: CssTokenKind.String } quoted])
            {
                families.Add(new StringValue(quoted.Value));
            }
            else if (tokens.Count > 0 && tokens.TrueForAll(t => t is CssToken { Kind: CssTokenKind.Ident }))
            {
                string name = string.Join(" ", tokens.Cast<CssToken>().Select(t => t.Value));
                string lower = name.ToLowerInvariant();
                families.Add(tokens.Count == 1 && lower is "serif" or "sans-serif" or "monospace" or "cursive" or "fantasy" or "system-ui" or "ui-serif"
                    or "ui-sans-serif" or "ui-monospace" or "math" or "emoji"
                    ? new KeywordValue(lower)
                    : new StringValue(name));
            }
            else
            {
                return null;
            }
        }

        return families.Count > 0 ? new ListValue(families) : null;
    }

    internal static IEnumerable<List<CssComponent>> Split(List<CssComponent> values, CssTokenKind separator = CssTokenKind.Comma)
    {
        var part = new List<CssComponent>();
        foreach (CssComponent value in values)
        {
            if (value is CssToken token && token.Kind == separator)
            {
                yield return part;
                part = [];
            }
            else
            {
                part.Add(value);
            }
        }

        yield return part;
    }

    // The absolute sizes in points, as ratios of medium's 16px (CSS Fonts 4, 2.5), as WeasyPrint has them.
    private static readonly double[] FontSizeKeywords = [16 * 0.75 * 3 / 5, 16 * 0.75 * 3 / 4, 16 * 0.75 * 8 / 9, 16 * 0.75, 16 * 0.75 * 6 / 5, 16 * 0.75 * 3 / 2, 16 * 0.75 * 2];

    // Absolute sizes from medium, 16px (CSS Fonts 4, 2.5); larger and smaller the next absolute size up or down from the
    // parent's, or 1.2 times it beyond them, as WeasyPrint steps; em and % of the parent's.
    private static CssValue? FontSize(List<CssComponent> values, ComputeContext context)
    {
        if (Tokens(values) is not [var only])
        {
            return null;
        }

        double parent = context.Parent?.FontSize ?? 12;
        double? points = Keyword(only) switch
        {
            "xx-small" => FontSizeKeywords[0],
            "x-small" => FontSizeKeywords[1],
            "small" => FontSizeKeywords[2],
            "medium" => FontSizeKeywords[3],
            "large" => FontSizeKeywords[4],
            "x-large" => FontSizeKeywords[5],
            "xx-large" => FontSizeKeywords[6],
            "xxx-large" => 16 * 0.75 * 3,
            "larger" => FontSizeKeywords.FirstOrDefault(size => size > parent + 1e-9) is > 0 and var larger ? larger : parent * 1.2,
            "smaller" => FontSizeKeywords.LastOrDefault(size => size < parent - 1e-9) is > 0 and var smaller ? smaller : parent * 0.8,
            null => null,
            _ => -1,
        };
        if (points is { } keyword)
        {
            return keyword < 0 ? null : new LengthValue(keyword);
        }

        var relative = new ComputeContext { FontSize = parent, RootFontSize = context.RootFontSize, Page = context.Page };
        return Length(only, relative, negative: false) is { } length ? new LengthValue(length.Resolve(parent)) : null;
    }

    private static CssValue? FontWeight(List<CssComponent> values, ComputeContext context)
    {
        if (Tokens(values) is not [var only])
        {
            return null;
        }

        double parent = (context.Parent?["font-weight"] as NumberValue)?.Number ?? 400;
        double? weight = Keyword(only) switch
        {
            "normal" => 400,
            "bold" => 700,
            "bolder" => parent < 350 ? 400 : parent < 550 ? 700 : 900, // CSS Fonts 4, 2.2.1
            "lighter" => parent < 550 ? 100 : parent < 750 ? 400 : 700,
            null => Number(only) is { } n && n is >= 1 and <= 1000 ? n : null,
            _ => null,
        };
        return weight is { } w ? new NumberValue(w) : null;
    }

    private static CssValue? FontStyle(List<CssComponent> values, ComputeContext context) => Tokens(values) switch
    {
        [var only] when Keyword(only) is "normal" or "italic" or "oblique" => new KeywordValue(Keyword(only)!),
        [var oblique, CssToken { Kind: CssTokenKind.Dimension }] when Keyword(oblique) == "oblique" => new KeywordValue("oblique"),
        _ => null,
    };

    private static CssValue? FontStretch(List<CssComponent> values, ComputeContext context) => Tokens(values) switch
    {
        [CssToken { Kind: CssTokenKind.Percentage } p] when p.Number >= 0 => new NumberValue(p.Number),
        [var only] => Keyword(only) switch
        {
            "ultra-condensed" => new NumberValue(50),
            "extra-condensed" => new NumberValue(62.5),
            "condensed" => new NumberValue(75),
            "semi-condensed" => new NumberValue(87.5),
            "normal" => new NumberValue(100),
            "semi-expanded" => new NumberValue(112.5),
            "expanded" => new NumberValue(125),
            "extra-expanded" => new NumberValue(150),
            "ultra-expanded" => new NumberValue(200),
            _ => null,
        },
        _ => null,
    };

    // normal; a number, inherited as a number; a length, or a percentage of the font size, inherited as a length.
    private static CssValue? LineHeight(List<CssComponent> values, ComputeContext context)
    {
        if (Tokens(values) is not [var only])
        {
            return null;
        }

        if (Keyword(only) == "normal")
        {
            return new KeywordValue("normal");
        }

        if (Number(only) is { } n)
        {
            return n >= 0 ? new NumberValue(n) : null;
        }

        return Length(only, context, negative: false) is { } length ? new LengthValue(length.Resolve(context.FontSize)) : null;
    }

    private static CssValue? DecorationLine(List<CssComponent> values, ComputeContext context)
    {
        List<string?> words = [.. Tokens(values).Select(Keyword)];
        if (words is ["none"])
        {
            return new KeywordValue("none");
        }

        return words.Count > 0 && words.TrueForAll(w => w is "underline" or "overline" or "line-through" or "blink") && words.Distinct().Count() == words.Count
            ? new ListValue([.. words.Select(w => new KeywordValue(w!))])
            : null;
    }

    private static CssValue? TabSize(List<CssComponent> values, ComputeContext context) => Tokens(values) is [var only]
        ? Number(only) is { } n && n >= 0 ? new NumberValue(n) : Length(only, context, percentages: false, negative: false)
        : null;

    private static CssValue? Quotes(List<CssComponent> values, ComputeContext context)
    {
        List<CssComponent> tokens = Tokens(values);
        if (tokens is [var only] && Keyword(only) is "none" or "auto")
        {
            return new KeywordValue(Keyword(only)!);
        }

        return tokens.Count > 0 && tokens.Count % 2 == 0 && tokens.TrueForAll(t => t is CssToken { Kind: CssTokenKind.String })
            ? new ListValue([.. tokens.Cast<CssToken>().Select(t => new StringValue(t.Value))])
            : null;
    }

    // font-feature-settings (CSS Fonts 4, 6.12): normal, or OpenType feature tags, each a string of four printable ASCII
    // characters, with a value (an integer from 0, on or off; 1 without one). Each as a function: tag(value).
    private static CssValue? FeatureSettings(List<CssComponent> values, ComputeContext context)
    {
        if (Tokens(values) is [var only] && Keyword(only) == "normal")
        {
            return new KeywordValue("normal");
        }

        var features = new List<CssValue>();
        foreach (List<CssComponent> feature in Split(values))
        {
            List<CssComponent> tokens = Tokens(feature);
            if (tokens is not [CssToken { Kind: CssTokenKind.String } tag, ..] || tag.Value.Length != 4 || !tag.Value.All(c => c is >= ' ' and <= '~'))
            {
                return null;
            }

            int? value = tokens switch
            {
                [_] => 1,
                [_, var setting] when Keyword(setting) == "on" => 1,
                [_, var setting] when Keyword(setting) == "off" => 0,
                [_, var setting] when Integer(setting) is >= 0 and var number => number,
                _ => null,
            };
            if (value is null)
            {
                return null;
            }

            features.Add(new FunctionValue(tag.Value, [new NumberValue(value.Value)]));
        }

        return features.Count == 0 ? null : new ListValue(features);
    }

    private static CssValue? ListStyleType(List<CssComponent> values, ComputeContext context) => Tokens(values) switch
    {
        [CssToken { Kind: CssTokenKind.String } s] => new StringValue(s.Value),
        [CssToken { Kind: CssTokenKind.Ident } ident] => new KeywordValue(ident.Value.ToLowerInvariant()),
        [CssFunction { Name: var name } f] when name.Equals("symbols", StringComparison.OrdinalIgnoreCase) => new FunctionValue("symbols", [.. Tokens(f.Arguments).Select(Item).OfType<CssValue>()]),
        _ => null,
    };

    // content (CSS Generated Content 3, GCPM 3): normal, none, or a list of strings, counters, quotes, attr() and the
    // paged-media functions.
    private static CssValue? Content(List<CssComponent> values, ComputeContext context) =>
        Tokens(values) is [var only] && Keyword(only) is "normal" or "none" ? new KeywordValue(Keyword(only)!) : ContentList(values, context);

    private static CssValue? ContentList(List<CssComponent> values, ComputeContext context)
    {
        List<CssComponent> tokens = Tokens(values);
        if (tokens.Count == 0)
        {
            return null;
        }

        var items = new List<CssValue>();
        foreach (CssComponent token in tokens)
        {
            CssValue? item = token switch
            {
                CssToken { Kind: CssTokenKind.String } s => new StringValue(s.Value),
                CssToken { Kind: CssTokenKind.Url } u => new UrlValue(u.Value),
                CssToken { Kind: CssTokenKind.Ident } i when i.Value.ToLowerInvariant() is "open-quote" or "close-quote" or "no-open-quote" or "no-close-quote"
                    => new KeywordValue(i.Value.ToLowerInvariant()),
                CssFunction f when f.Name.ToLowerInvariant() is "counter" or "counters" or "attr" or "string" or "element" or "target-counter"
                    or "target-counters" or "target-text" or "leader" or "content" or "url"
                    => new FunctionValue(f.Name.ToLowerInvariant(), [.. Split(f.Arguments).Select(Tokens).Select(arg => arg.Count == 1 ? Item(arg[0]) : null).OfType<CssValue>()]),
                _ => null,
            };
            if (item is null)
            {
                return null;
            }

            items.Add(item);
        }

        return new ListValue(items);
    }

    // A function argument: an identifier, a string, a number, a URL.
    private static CssValue? Item(CssComponent value) => value switch
    {
        CssToken { Kind: CssTokenKind.Ident } i => new KeywordValue(i.Value),
        CssToken { Kind: CssTokenKind.String } s => new StringValue(s.Value),
        CssToken { Kind: CssTokenKind.Number } n => new NumberValue(n.Number),
        CssToken { Kind: CssTokenKind.Url } u => new UrlValue(u.Value),
        CssToken { Kind: CssTokenKind.Hash } h => new StringValue("#" + h.Value),
        CssFunction { Name: var name } f when name.Equals("attr", StringComparison.OrdinalIgnoreCase) || name.Equals("url", StringComparison.OrdinalIgnoreCase)
            => new FunctionValue(name.ToLowerInvariant(), [.. Tokens(f.Arguments).Select(Item).OfType<CssValue>()]),
        _ => null,
    };

    // counter-reset and its kin: none, or names each with an integer (CSS Lists 3, 4).
    private static Func<List<CssComponent>, ComputeContext, CssValue?> Counters(int implied) => (values, _) =>
    {
        List<CssComponent> tokens = Tokens(values);
        if (tokens is [var only] && Keyword(only) == "none")
        {
            return new KeywordValue("none");
        }

        var pairs = new List<CssValue>();
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] is not CssToken { Kind: CssTokenKind.Ident } name || Keyword(name) is "none" or "initial" or "inherit" or "unset" or "default")
            {
                return null;
            }

            int value = implied;
            if (i + 1 < tokens.Count && Integer(tokens[i + 1]) is { } n)
            {
                value = n;
                i++;
            }

            pairs.Add(new ListValue([new StringValue(name.Value), new NumberValue(value)]));
        }

        return pairs.Count > 0 ? new ListValue(pairs) : null;
    };

    private static CssValue? PositiveInteger(List<CssComponent> values, ComputeContext context) =>
        Tokens(values) is [var only] && Integer(only) is { } n && n >= 1 ? new NumberValue(n) : null;

    private static CssValue? PageName(List<CssComponent> values, ComputeContext context) =>
        Tokens(values) is [CssToken { Kind: CssTokenKind.Ident } name] ? name.Value.Equals("auto", StringComparison.OrdinalIgnoreCase) ? new KeywordValue("auto") : new StringValue(name.Value) : null;

    private static CssValue? StringSet(List<CssComponent> values, ComputeContext context)
    {
        if (Tokens(values) is [var only] && Keyword(only) == "none")
        {
            return new KeywordValue("none");
        }

        var sets = new List<CssValue>();
        foreach (List<CssComponent> part in Split(values))
        {
            List<CssComponent> tokens = Tokens(part);
            if (tokens.Count < 2 || tokens[0] is not CssToken { Kind: CssTokenKind.Ident } name || ContentList(tokens[1..], context) is not { } content)
            {
                return null;
            }

            sets.Add(new ListValue([new StringValue(name.Value), content]));
        }

        return new ListValue(sets);
    }

    private static CssValue? BookmarkLevel(List<CssComponent> values, ComputeContext context) => Tokens(values) is [var only]
        ? Keyword(only) == "none" ? new KeywordValue("none") : Integer(only) is { } n && n >= 1 ? new NumberValue(n) : null
        : null;

    // @page size (Paged Media 3, 7.1): auto, one or two lengths, a page size and an orientation.
    /// <summary>The page sizes by name, in millimetres: Paged Media 3's, and the A, B, C and JIS B series WeasyPrint knows.</summary>
    internal static readonly Dictionary<string, (double Width, double Height)> PageSizes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["a0"] = (841, 1189),
        ["a1"] = (594, 841),
        ["a2"] = (420, 594),
        ["a3"] = (297, 420),
        ["a4"] = (210, 297),
        ["a5"] = (148, 210),
        ["a6"] = (105, 148),
        ["a7"] = (74, 105),
        ["a8"] = (52, 74),
        ["a9"] = (37, 52),
        ["a10"] = (26, 37),
        ["b0"] = (1000, 1414),
        ["b1"] = (707, 1000),
        ["b2"] = (500, 707),
        ["b3"] = (353, 500),
        ["b4"] = (250, 353),
        ["b5"] = (176, 250),
        ["b6"] = (125, 176),
        ["b7"] = (88, 125),
        ["b8"] = (62, 88),
        ["b9"] = (44, 62),
        ["b10"] = (31, 44),
        ["c0"] = (917, 1297),
        ["c1"] = (648, 917),
        ["c2"] = (458, 648),
        ["c3"] = (324, 458),
        ["c4"] = (229, 324),
        ["c5"] = (162, 229),
        ["c6"] = (114, 162),
        ["c7"] = (81, 114),
        ["c8"] = (57, 81),
        ["c9"] = (40, 57),
        ["c10"] = (28, 40),
        ["jis-b0"] = (1030, 1456),
        ["jis-b1"] = (728, 1030),
        ["jis-b2"] = (515, 728),
        ["jis-b3"] = (364, 515),
        ["jis-b4"] = (257, 364),
        ["jis-b5"] = (182, 257),
        ["jis-b6"] = (128, 182),
        ["jis-b7"] = (91, 128),
        ["jis-b8"] = (64, 91),
        ["jis-b9"] = (45, 64),
        ["jis-b10"] = (32, 45),
        ["letter"] = (215.9, 279.4),
        ["legal"] = (215.9, 355.6),
        ["ledger"] = (279.4, 431.8),
    };

    private static CssValue? PageSize(List<CssComponent> values, ComputeContext context)
    {
        List<CssComponent> tokens = Tokens(values);
        if (tokens is [var auto] && Keyword(auto) is "auto" or "portrait" or "landscape")
        {
            return new KeywordValue(Keyword(auto)!);
        }

        double? width = null, height = null;
        string? orientation = null;
        foreach (CssComponent token in tokens)
        {
            string? word = Keyword(token);
            if (word is "portrait" or "landscape" && orientation is null)
            {
                orientation = word;
            }
            else if (word is not null && PageSizes.TryGetValue(word, out var size) && width is null)
            {
                (width, height) = (size.Width * 72 / 25.4, size.Height * 72 / 25.4);
            }
            else if (Length(token, context, percentages: false, negative: false) is { } length && height is null)
            {
                if (width is null)
                {
                    width = length.Points;
                }
                else
                {
                    height = length.Points;
                }
            }
            else
            {
                return null;
            }
        }

        if (width is null)
        {
            return null;
        }

        height ??= width;
        if (orientation is not null && (orientation == "landscape") != (width > height))
        {
            (width, height) = (height, width);
        }

        return new ListValue([new LengthValue(width.Value), new LengthValue(height.Value)]);
    }
}
