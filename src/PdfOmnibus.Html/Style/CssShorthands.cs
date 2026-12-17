using PdfOmnibus.Html.Css;
using static PdfOmnibus.Html.Style.CssValueReader;

namespace PdfOmnibus.Html.Style;

/// <summary>
/// Shorthands into their longhands (CSS 2.1 and the modules that define them): margin, padding, border and its parts,
/// font, background, list-style, text-decoration, the legacy page-break properties, and logical properties taken
/// left to right and top to bottom. A value the shorthand can't be split as makes the whole declaration invalid.
/// </summary>
internal static class CssShorthands
{
    private static readonly string[] Sides = ["top", "right", "bottom", "left"];

    /// <summary>
    /// The longhands a declaration sets, each with its value; the declaration itself when it is a longhand; null when
    /// it is invalid, unknown, or one PdfOmnibus leaves out.
    /// </summary>
    public static List<(string Name, List<CssComponent> Value)>? Expand(string name, List<CssComponent> value)
    {
        name = Logical(name);
        List<CssComponent> tokens = Tokens(value);
        if (tokens is [var only] && Keyword(only) is "inherit" or "initial" or "unset" or "revert" or "revert-layer")
        {
            // A CSS-wide keyword sets every longhand of a shorthand to itself.
            return Longhands(name) is { } all ? [.. all.Select(longhand => (longhand, tokens))] : CssProperties.Longhands.ContainsKey(name) ? [(name, tokens)] : null;
        }

        if (CssProperties.Longhands.ContainsKey(name))
        {
            return [(name, value)];
        }

        return name switch
        {
            "columns" => Columns(tokens),
            "margin" or "padding" => Box(tokens, side => $"{name}-{side}"),
            "inset" => Box(tokens, side => side),
            "border-width" or "border-style" or "border-color" => Box(tokens, side => $"border-{side}-{name[7..]}"),
            "border-top" or "border-right" or "border-bottom" or "border-left" => Border(tokens, [name[7..]]),
            "border" => Border(tokens, Sides),
            "font" => Font(tokens),
            "background" => Background(tokens),
            "list-style" => ListStyle(tokens),
            "text-decoration" => TextDecoration(tokens),
            "page-break-before" or "page-break-after" => PageBreak(tokens, name[11..]),
            "page-break-inside" => tokens is [var w] && Keyword(w) is "avoid" or "auto" ? [("break-inside", tokens)] : null,
            "font-variant" => tokens is [var v] && Keyword(v) is { } variant ? [("font-variant-caps", variant is "small-caps" or "all-small-caps" ? tokens : [new CssToken(CssTokenKind.Ident, "normal")])] : null,
            "word-wrap" => [("overflow-wrap", value)],
            "overflow-x" or "overflow-y" => null,
            _ => null,
        };
    }

    /// <summary>The longhands a shorthand sets; null for a longhand or an unknown name.</summary>
    public static string[]? Longhands(string name) => name switch
    {
        "columns" => ["column-width", "column-count"],
        "margin" or "padding" => [.. Sides.Select(side => $"{name}-{side}")],
        "inset" => Sides,
        "border-width" or "border-style" or "border-color" => [.. Sides.Select(side => $"border-{side}-{name[7..]}")],
        "border-top" or "border-right" or "border-bottom" or "border-left" => [$"{name}-width", $"{name}-style", $"{name}-color"],
        "border" => [.. Sides.SelectMany(side => new[] { $"border-{side}-width", $"border-{side}-style", $"border-{side}-color" })],
        "font" => ["font-style", "font-variant-caps", "font-weight", "font-stretch", "font-size", "line-height", "font-family"],
        "background" => ["background-color", "background-image"],
        "list-style" => ["list-style-type", "list-style-position", "list-style-image"],
        "text-decoration" => ["text-decoration-line", "text-decoration-style", "text-decoration-color"],
        _ => null,
    };

    // A columns declaration resets both longhands even when it gives only one (CSS Multicol 1, 3.3).
    private static List<(string, List<CssComponent>)>? Columns(List<CssComponent> tokens)
    {
        if (tokens.Count is < 1 or > 2)
        {
            return null;
        }

        CssComponent? width = null, count = null;
        foreach (CssComponent token in tokens)
        {
            if (Keyword(token) == "auto")
            {
                continue;
            }

            if (count is null && Number(token) is > 0)
            {
                count = token;
            }
            else if (width is null && Length(token, ComputeContext.Validation, percentages: false) is { Points: > 0 })
            {
                width = token;
            }
            else
            {
                return null;
            }
        }

        var auto = new CssToken(CssTokenKind.Ident, "auto");
        return [("column-width", [width ?? auto]), ("column-count", [count ?? auto])];
    }

    // Logical properties for horizontal, left-to-right text (CSS Logical 1): inline-start is left, block-start top.
    private static string Logical(string name) => name
        .Replace("-inline-start", "-left", StringComparison.Ordinal)
        .Replace("-inline-end", "-right", StringComparison.Ordinal)
        .Replace("-block-start", "-top", StringComparison.Ordinal)
        .Replace("-block-end", "-bottom", StringComparison.Ordinal)
        .Replace("inline-size", "width", StringComparison.Ordinal)
        .Replace("block-size", "height", StringComparison.Ordinal);

    // One to four values for top, right, bottom and left (CSS 2.1, 8.3).
    private static List<(string, List<CssComponent>)>? Box(List<CssComponent> tokens, Func<string, string> longhand)
    {
        if (tokens.Count is < 1 or > 4)
        {
            return null;
        }

        CssComponent[] values = tokens.Count switch
        {
            1 => [tokens[0], tokens[0], tokens[0], tokens[0]],
            2 => [tokens[0], tokens[1], tokens[0], tokens[1]],
            3 => [tokens[0], tokens[1], tokens[2], tokens[1]],
            _ => [.. tokens],
        };
        return [.. Sides.Select((side, i) => (longhand(side), new List<CssComponent> { values[i] }))];
    }

    // width || style || color, for one side or all four; what is left out is reset to its initial value.
    private static List<(string, List<CssComponent>)>? Border(List<CssComponent> tokens, string[] sides)
    {
        CssComponent? width = null, style = null, color = null;
        foreach (CssComponent token in tokens)
        {
            if (style is null && Keyword(token) is "none" or "hidden" or "dotted" or "dashed" or "solid" or "double" or "groove" or "ridge" or "inset" or "outset")
            {
                style = token;
            }
            else if (width is null && (Keyword(token) is "thin" or "medium" or "thick" || Length(token, ComputeContext.Validation, percentages: false, negative: false) is not null))
            {
                width = token;
            }
            else if (color is null && (CssColorParser.Parse(token, out bool current) is not null || current))
            {
                color = token;
            }
            else
            {
                return null;
            }
        }

        if (tokens.Count == 0)
        {
            return null;
        }

        var result = new List<(string, List<CssComponent>)>();
        foreach (string side in sides)
        {
            result.Add(($"border-{side}-width", [width ?? Ident("medium")]));
            result.Add(($"border-{side}-style", [style ?? Ident("none")]));
            result.Add(($"border-{side}-color", [color ?? Ident("currentcolor")]));
        }

        return result;
    }

    private static CssToken Ident(string name) => new(CssTokenKind.Ident, name);

    // font (CSS Fonts 4, 2.8): [style || variant || weight || stretch]? size [/ line-height]? family.
    private static List<(string, List<CssComponent>)>? Font(List<CssComponent> tokens)
    {
        CssComponent? style = null, variant = null, weight = null, stretch = null;
        int i = 0;
        for (; i < tokens.Count && i < 4; i++)
        {
            string? word = Keyword(tokens[i]);
            if (word == "normal")
            {
                continue;
            }

            if (style is null && word is "italic" or "oblique")
            {
                style = tokens[i];
            }
            else if (variant is null && word == "small-caps")
            {
                variant = tokens[i];
            }
            else if (weight is null && (word is "bold" or "bolder" or "lighter" || (tokens[i] is CssToken { Kind: CssTokenKind.Number } n && n.Number is >= 1 and <= 1000)))
            {
                weight = tokens[i];
            }
            else if (stretch is null && word is "ultra-condensed" or "extra-condensed" or "condensed" or "semi-condensed" or "semi-expanded" or "expanded" or "extra-expanded" or "ultra-expanded")
            {
                stretch = tokens[i];
            }
            else
            {
                break;
            }
        }

        if (i >= tokens.Count)
        {
            return null;
        }

        CssComponent size = tokens[i++];
        List<CssComponent>? lineHeight = null;
        if (i < tokens.Count && tokens[i] is CssToken slash && slash.IsDelim('/'))
        {
            if (i + 1 >= tokens.Count)
            {
                return null;
            }

            lineHeight = [tokens[i + 1]];
            i += 2;
        }

        List<CssComponent> family = InterleaveSpaces(tokens[i..]);
        if (family.Count == 0)
        {
            return null;
        }

        return
        [
            ("font-style", [style ?? Ident("normal")]),
            ("font-variant-caps", [variant ?? Ident("normal")]),
            ("font-weight", [weight ?? Ident("normal")]),
            ("font-stretch", [stretch ?? Ident("normal")]),
            ("font-size", [size]),
            ("line-height", lineHeight ?? [Ident("normal")]),
            ("font-family", family),
        ];
    }

    // A family list from white-space-free tokens: identifiers next to each other belong to one name again.
    private static List<CssComponent> InterleaveSpaces(List<CssComponent> tokens)
    {
        var result = new List<CssComponent>();
        for (int i = 0; i < tokens.Count; i++)
        {
            if (i > 0 && tokens[i] is CssToken { Kind: CssTokenKind.Ident } && tokens[i - 1] is CssToken { Kind: CssTokenKind.Ident })
            {
                result.Add(new CssToken(CssTokenKind.Whitespace));
            }

            result.Add(tokens[i]);
        }

        return result;
    }

    // background: its last layer's color and image; positions, sizes and repetition aren't laid out.
    private static List<(string, List<CssComponent>)>? Background(List<CssComponent> tokens)
    {
        CssComponent? color = null, image = null;
        foreach (CssComponent token in tokens)
        {
            if (color is null && (CssColorParser.Parse(token, out bool current) is not null || current))
            {
                color = token;
            }
            else if (image is null && (Keyword(token) == "none" || token is CssToken { Kind: CssTokenKind.Url } || token is CssFunction { Name: var f } && (f.Equals("url", StringComparison.OrdinalIgnoreCase) || f.EndsWith("gradient", StringComparison.OrdinalIgnoreCase))))
            {
                image = token;
            }
        }

        return tokens.Count == 0 ? null : [("background-color", [color ?? Ident("transparent")]), ("background-image", [image ?? Ident("none")])];
    }

    private static List<(string, List<CssComponent>)>? ListStyle(List<CssComponent> tokens)
    {
        CssComponent? type = null, position = null, image = null;
        int nones = 0;
        foreach (CssComponent token in tokens)
        {
            string? word = Keyword(token);
            if (word == "none")
            {
                nones++;
            }
            else if (position is null && word is "inside" or "outside")
            {
                position = token;
            }
            else if (image is null && (token is CssToken { Kind: CssTokenKind.Url } || token is CssFunction { Name: var f } && f.Equals("url", StringComparison.OrdinalIgnoreCase)))
            {
                image = token;
            }
            else if (type is null && (word is not null || token is CssToken { Kind: CssTokenKind.String }))
            {
                type = token;
            }
            else
            {
                return null;
            }
        }

        if (tokens.Count == 0 || nones > 2 || (nones == 2 && (type is not null || image is not null)))
        {
            return null;
        }

        // none sets whichever of type and image isn't given otherwise.
        if (nones > 0)
        {
            type ??= Ident("none");
            image ??= Ident("none");
        }

        return [("list-style-type", [type ?? Ident("disc")]), ("list-style-position", [position ?? Ident("outside")]), ("list-style-image", [image ?? Ident("none")])];
    }

    private static List<(string, List<CssComponent>)>? TextDecoration(List<CssComponent> tokens)
    {
        var lines = new List<CssComponent>();
        CssComponent? style = null, color = null;
        foreach (CssComponent token in tokens)
        {
            string? word = Keyword(token);
            if (word is "none" or "underline" or "overline" or "line-through" or "blink")
            {
                lines.Add(token);
            }
            else if (style is null && word is "solid" or "double" or "dotted" or "dashed" or "wavy")
            {
                style = token;
            }
            else if (color is null && (CssColorParser.Parse(token, out bool current) is not null || current))
            {
                color = token;
            }
            else if (Length(token, ComputeContext.Validation) is null && word is not ("auto" or "from-font"))
            {
                return null; // a thickness is allowed, and not drawn
            }
        }

        return tokens.Count == 0 ? null :
        [
            ("text-decoration-line", lines.Count > 0 ? InterleaveSpaces(lines) : [Ident("none")]),
            ("text-decoration-style", [style ?? Ident("solid")]),
            ("text-decoration-color", [color ?? Ident("currentcolor")]),
        ];
    }

    // page-break-before/after (CSS Fragmentation 3, 3.4): always is page.
    private static List<(string, List<CssComponent>)>? PageBreak(List<CssComponent> tokens, string side) =>
        tokens is [var only] && Keyword(only) is { } word && word is "auto" or "always" or "avoid" or "left" or "right" or "recto" or "verso"
            ? [($"break-{side}", [Ident(word == "always" ? "page" : word)])]
            : null;
}
