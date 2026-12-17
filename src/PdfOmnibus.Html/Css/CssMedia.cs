namespace PdfOmnibus.Html.Css;

/// <summary>
/// The medium a document is laid out for (Media Queries 4): print, on a page of a size in CSS pixels. Media queries
/// in @media, @import and &lt;link media&gt; are evaluated against it; a query this doesn't understand matches nothing,
/// as the standard says.
/// </summary>
internal sealed class CssMedia
{
    /// <summary>A media type: print, for PdfOmnibus.</summary>
    public string Type { get; init; } = "print";

    /// <summary>The page area's width in CSS pixels (96 a inch): A4's 794 by default.</summary>
    public double Width { get; init; } = 210 / 25.4 * 96;

    /// <summary>The page area's height in CSS pixels: A4's 1123 by default.</summary>
    public double Height { get; init; } = 297 / 25.4 * 96;

    /// <summary>The resolution in dots per inch, as print resolution features ask for it.</summary>
    public double Resolution { get; init; } = 300;

    /// <summary>Whether a media query list matches (4.1): an empty one does; one of them matching is enough.</summary>
    public bool Matches(List<CssComponent> list)
    {
        List<List<CssComponent>> queries = Split(list);
        return queries.Count == 0 || queries.Exists(Query);
    }

    public bool Matches(string list) => Matches(CssParser.ComponentValues(list));

    private static List<List<CssComponent>> Split(List<CssComponent> list)
    {
        var queries = new List<List<CssComponent>>();
        var query = new List<CssComponent>();
        foreach (CssComponent value in list)
        {
            if (value is CssToken { Kind: CssTokenKind.Comma })
            {
                queries.Add(query);
                query = [];
            }
            else if (!value.IsWhitespace)
            {
                query.Add(value);
            }
        }

        if (query.Count > 0 || queries.Count > 0)
        {
            queries.Add(query);
        }

        return queries;
    }

    // A media query (3): [not|only]? type [and condition], or a condition.
    private bool Query(List<CssComponent> query)
    {
        if (query.Count == 0)
        {
            return false; // an empty query between commas is invalid: it matches nothing
        }

        int i = 0;
        bool not = false;
        if (query[0] is CssToken { Kind: CssTokenKind.Ident } first && first.Value.ToLowerInvariant() is "not" or "only" && query.Count > 1 && query[1] is CssToken { Kind: CssTokenKind.Ident })
        {
            not = first.Value.Equals("not", StringComparison.OrdinalIgnoreCase);
            i++;
        }

        if (query[i] is CssToken { Kind: CssTokenKind.Ident } type && !type.Value.Equals("not", StringComparison.OrdinalIgnoreCase))
        {
            string name = type.Value.ToLowerInvariant();
            bool matches = name == "all" || name == Type;
            if (name is "and" or "or" or "only" or "layer")
            {
                return false;
            }

            i++;
            if (i < query.Count)
            {
                if (query[i] is not CssToken { Kind: CssTokenKind.Ident } and || !and.Value.Equals("and", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                bool? condition = Condition(query[(i + 1)..], allowOr: false);
                if (condition is null)
                {
                    return false;
                }

                matches &= condition.Value;
            }

            return matches != not;
        }

        return not ? false : Condition(query[i..], allowOr: true) ?? false;
    }

    // A condition (3): not (..), or (..) joined by and, or by or. Null when invalid.
    private bool? Condition(List<CssComponent> parts, bool allowOr)
    {
        if (parts.Count == 2 && parts[0] is CssToken { Kind: CssTokenKind.Ident } not && not.Value.Equals("not", StringComparison.OrdinalIgnoreCase))
        {
            return !InParens(parts[1]);
        }

        if (parts.Count == 0 || parts.Count % 2 == 0)
        {
            return null;
        }

        bool? result = InParens(parts[0]);
        string? joiner = null;
        for (int i = 1; i < parts.Count; i += 2)
        {
            if (parts[i] is not CssToken { Kind: CssTokenKind.Ident } word || word.Value.ToLowerInvariant() is not ("and" or "or") || (joiner is not null && joiner != word.Value.ToLowerInvariant()))
            {
                return null;
            }

            joiner = word.Value.ToLowerInvariant();
            if (joiner == "or" && !allowOr)
            {
                return null;
            }

            bool? next = InParens(parts[i + 1]);
            result = result is null || next is null ? null : joiner == "and" ? result & next : result | next;
        }

        return result;
    }

    private bool? InParens(CssComponent part)
    {
        if (part is not CssBlock { Open: '(' } block)
        {
            return null;
        }

        List<CssComponent> inside = [.. block.Content.Where(v => !v.IsWhitespace)];
        if (inside.Count > 0 && (inside[0] is CssBlock || (inside[0] is CssToken { Kind: CssTokenKind.Ident } first && first.Value.Equals("not", StringComparison.OrdinalIgnoreCase))))
        {
            return Condition(inside, allowOr: true);
        }

        return Feature(block.Content);
    }

    // A media feature (4): name: value, a name alone, or a range.
    private bool? Feature(List<CssComponent> content)
    {
        List<CssComponent> parts = [.. content.Where(v => !v.IsWhitespace)];
        if (parts is [CssToken { Kind: CssTokenKind.Ident } boolean])
        {
            return Value(boolean.Value.ToLowerInvariant()) is { } value ? value != 0 : null;
        }

        if (parts is [CssToken { Kind: CssTokenKind.Ident } name, CssToken { Kind: CssTokenKind.Colon }, .. var rest])
        {
            string feature = name.Value.ToLowerInvariant();
            string prefix = feature.StartsWith("min-", StringComparison.Ordinal) ? "min" : feature.StartsWith("max-", StringComparison.Ordinal) ? "max" : "";
            string bare = prefix.Length > 0 ? feature[4..] : feature;
            if (Value(bare) is not { } actual)
            {
                return Keyword(bare, rest);
            }

            if (Number(bare, rest) is not { } wanted)
            {
                return null;
            }

            return prefix switch
            {
                "min" => actual >= wanted - 1e-9,
                "max" => actual <= wanted + 1e-9,
                _ => Math.Abs(actual - wanted) < 1e-9,
            };
        }

        return Range(parts);
    }

    // Level 4's ranges: (width >= 600px), (400px < width <= 800px).
    private bool? Range(List<CssComponent> parts)
    {
        int nameAt = parts.FindIndex(p => p is CssToken { Kind: CssTokenKind.Ident } t && Value(t.Value.ToLowerInvariant()) is not null);
        if (nameAt < 0)
        {
            return null;
        }

        string name = ((CssToken)parts[nameAt]).Value.ToLowerInvariant();
        double actual = Value(name)!.Value;
        bool? Compare(List<CssComponent> op, List<CssComponent> value, bool nameFirst)
        {
            string text = string.Concat(op.OfType<CssToken>().Select(t => t.Value));
            if (Number(name, value) is not { } wanted)
            {
                return null;
            }

            var (left, right) = nameFirst ? (actual, wanted) : (wanted, actual);
            return text switch
            {
                "<" => left < right,
                "<=" => left <= right + 1e-9,
                ">" => left > right,
                ">=" => left >= right - 1e-9,
                "=" => Math.Abs(left - right) < 1e-9,
                _ => null,
            };
        }

        List<CssComponent> before = parts[..nameAt], after = parts[(nameAt + 1)..];
        static (List<CssComponent> Op, List<CssComponent> Value) SplitOp(List<CssComponent> side, bool opFirst)
        {
            int count = side.Count(p => p is CssToken t && t.Kind == CssTokenKind.Delim && t.Value is "<" or ">" or "=");
            return opFirst ? (side[..count], side[count..]) : (side[(side.Count - count)..], side[..(side.Count - count)]);
        }

        bool? result = true;
        if (before.Count > 0)
        {
            var (op, value) = SplitOp(before, opFirst: false);
            result = Compare(op, value, nameFirst: false);
        }

        if (after.Count > 0 && result is not null)
        {
            var (op, value) = SplitOp(after, opFirst: true);
            bool? second = Compare(op, value, nameFirst: true);
            result = second is null ? null : result & second;
        }

        return before.Count == 0 && after.Count == 0 ? null : result;
    }

    // The numeric features of a printed page.
    private double? Value(string feature) => feature switch
    {
        "width" or "device-width" => Width,
        "height" or "device-height" => Height,
        "aspect-ratio" or "device-aspect-ratio" => Width / Height,
        "color" => 8,
        "color-index" or "monochrome" or "grid" => 0,
        "resolution" => Resolution,
        _ => null,
    };

    private bool? Keyword(string feature, List<CssComponent> value)
    {
        string? word = value is [CssToken { Kind: CssTokenKind.Ident } ident] ? ident.Value.ToLowerInvariant() : null;
        return feature switch
        {
            "orientation" => word is "portrait" or "landscape" ? (word == "portrait") == (Height >= Width) : null,
            "scan" => false,
            "hover" or "any-hover" or "pointer" or "any-pointer" => word == "none",
            "prefers-color-scheme" => word == "light",
            "prefers-reduced-motion" => word == "no-preference",
            "update" => word == "none",
            "overflow-block" => word == "paged",
            "overflow-inline" => word == "none",
            "color-gamut" => word == "srgb",
            _ => null,
        };
    }

    // A feature's value in its unit: lengths in CSS pixels, resolutions in dots per inch, ratios as a number.
    private static double? Number(string feature, List<CssComponent> value)
    {
        if (feature is "aspect-ratio" or "device-aspect-ratio")
        {
            return value switch
            {
                [CssToken { Kind: CssTokenKind.Number } w, CssToken slash, CssToken { Kind: CssTokenKind.Number } h] when slash.IsDelim('/') && h.Number != 0 => w.Number / h.Number,
                [CssToken { Kind: CssTokenKind.Number } r] => r.Number,
                _ => null,
            };
        }

        if (value is not [CssToken token])
        {
            return null;
        }

        if (token.Kind == CssTokenKind.Number)
        {
            return token.Number == 0 || feature is "color" or "color-index" or "monochrome" or "grid" ? token.Number : null;
        }

        if (token.Kind != CssTokenKind.Dimension)
        {
            return null;
        }

        return token.Unit.ToLowerInvariant() switch
        {
            "px" => token.Number,
            "em" or "rem" => token.Number * 16,
            "pt" => token.Number * 96 / 72,
            "pc" => token.Number * 16,
            "in" => token.Number * 96,
            "cm" => token.Number * 96 / 2.54,
            "mm" => token.Number * 96 / 25.4,
            "q" => token.Number * 96 / 101.6,
            "dpi" => token.Number,
            "dpcm" => token.Number * 2.54,
            "dppx" or "x" => token.Number * 96,
            _ => null,
        };
    }
}
