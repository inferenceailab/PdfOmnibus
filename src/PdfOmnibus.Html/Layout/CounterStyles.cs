using System.Text;
using PdfOmnibus.Html.Css;
using PdfOmnibus.Html.Style;

namespace PdfOmnibus.Html.Layout;

/// <summary>
/// Counter styles (CSS Counter Styles 3): how a counter's value is written, from @counter-style rules, the user-agent
/// stylesheet's predefined ones (decimal, disc, lower-roman, ...) and the author's. A value outside a style's range,
/// or a style that doesn't exist, is written in decimal, as the specification falls back.
/// </summary>
internal sealed class CounterStyles
{
    private sealed record Style(string System, int First, List<string> Symbols, List<(int Weight, string Symbol)> Additive,
        string NegativeBefore, string NegativeAfter, string Prefix, string Suffix, (long Low, long High)? Range, (int Length, string Symbol)? Pad, string Fallback);

    private readonly Dictionary<string, List<CssDeclaration>> _rules = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Style?> _styles = new(StringComparer.OrdinalIgnoreCase);

    public CounterStyles(IEnumerable<CssStyleSheet> sheets)
    {
        foreach (CssStyleSheet sheet in sheets)
        {
            foreach (var (name, descriptors) in sheet.CounterStyles)
            {
                _rules[name] = descriptors;
            }
        }
    }

    /// <summary>A counter's value written in a style, without its prefix and suffix (as counter() writes it).</summary>
    public string Representation(int value, string style) => Write(value, style, 0).Text;

    /// <summary>A list item's marker: its prefix, the value, its suffix ("1. ", "• ").</summary>
    public string Marker(int value, string style)
    {
        var (text, resolved) = Write(value, style, 0);
        return resolved is null ? text : resolved.Prefix + text + resolved.Suffix;
    }

    private (string Text, Style? Style) Write(int value, string name, int depth)
    {
        Style? style = depth > 8 ? null : Find(name);
        if (style is null)
        {
            return (value.ToString(System.Globalization.CultureInfo.InvariantCulture), Find("decimal"));
        }

        if (!InRange(style, value) || Generate(style, Math.Abs(value)) is not { } text)
        {
            var (fallback, _) = Write(value, style.Fallback.Equals(name, StringComparison.OrdinalIgnoreCase) ? "decimal" : style.Fallback, depth + 1);
            return (fallback, style);
        }

        if (style.Pad is { } pad && text.Length < pad.Length)
        {
            text = string.Concat(Enumerable.Repeat(pad.Symbol, pad.Length - text.Length)) + text;
        }

        bool negative = value < 0 && style.System is "symbolic" or "alphabetic" or "numeric" or "additive";
        return (negative ? style.NegativeBefore + text + style.NegativeAfter : text, style);
    }

    private static bool InRange(Style style, long value)
    {
        if (style.Range is { } range)
        {
            return value >= range.Low && value <= range.High;
        }

        return style.System switch
        {
            "alphabetic" or "symbolic" => value >= 1,
            "additive" => value >= 0,
            _ => true,
        };
    }

    // The representation of a non-negative value in a style's system (Counter Styles 3, 3.1).
    private static string? Generate(Style style, int value)
    {
        List<string> symbols = style.Symbols;
        int n = symbols.Count;
        switch (style.System)
        {
            case "cyclic" when n > 0:
                return symbols[((value - 1) % n + n) % n];
            case "fixed" when n > 0:
                int index = value - style.First;
                return index >= 0 && index < n ? symbols[index] : null;
            case "symbolic" when n > 0 && value >= 1:
                return string.Concat(Enumerable.Repeat(symbols[(value - 1) % n], ((value - 1) / n) + 1));
            case "alphabetic" when n > 1 && value >= 1:
                var letters = new StringBuilder();
                for (int v = value; v > 0; v = (v - 1) / n)
                {
                    letters.Insert(0, symbols[(v - 1) % n]);
                }

                return letters.ToString();
            case "numeric" when n > 1:
                if (value == 0)
                {
                    return symbols[0];
                }

                var digits = new StringBuilder();
                for (int v = value; v > 0; v /= n)
                {
                    digits.Insert(0, symbols[v % n]);
                }

                return digits.ToString();
            case "additive" when style.Additive.Count > 0:
                if (value == 0)
                {
                    return style.Additive.FirstOrDefault(a => a.Weight == 0).Symbol;
                }

                var sum = new StringBuilder();
                int rest = value;
                foreach (var (weight, symbol) in style.Additive.Where(a => a.Weight > 0))
                {
                    for (; rest >= weight; rest -= weight)
                    {
                        sum.Append(symbol);
                    }
                }

                return rest == 0 ? sum.ToString() : null;
            default:
                return null;
        }
    }

    private Style? Find(string name)
    {
        if (_styles.TryGetValue(name, out Style? cached))
        {
            return cached;
        }

        _styles[name] = null; // a style that extends itself ends here
        Style? style = _rules.TryGetValue(name, out List<CssDeclaration>? descriptors) ? Read(descriptors) : null;
        _styles[name] = style;
        return style;
    }

    private Style? Read(List<CssDeclaration> descriptors)
    {
        List<CssComponent> Value(string descriptor) => descriptors.LastOrDefault(d => d.Name == descriptor) is { } d ? CssValueReader.Tokens(d.Value) : [];
        List<CssComponent> system = Value("system");
        string kind = system.Count > 0 ? CssValueReader.Keyword(system[0]) ?? "symbolic" : "symbolic";
        Style? extended = null;
        if (kind == "extends" && system.Count > 1 && system[1] is CssToken { Kind: CssTokenKind.Ident } parent)
        {
            extended = Find(parent.Value);
            if (extended is null)
            {
                return null;
            }
        }

        List<string> symbols = [.. Value("symbols").Select(Symbol).OfType<string>()];
        var additive = new List<(int, string)>();
        foreach (List<CssComponent> pair in CssProperties.Split(Value("additive-symbols")))
        {
            List<CssComponent> tokens = CssValueReader.Tokens(pair);
            if (tokens.Count == 2 && CssValueReader.Integer(tokens[0]) is { } weight && Symbol(tokens[1]) is { } symbol)
            {
                additive.Add((weight, symbol));
            }
        }

        List<CssComponent> negative = Value("negative");
        List<CssComponent> range = Value("range");
        (long, long)? limits = null;
        if (range.Count == 2)
        {
            long Bound(CssComponent c, long infinite) => CssValueReader.Integer(c) is { } i ? i : infinite;
            limits = (Bound(range[0], long.MinValue), Bound(range[1], long.MaxValue));
        }

        List<CssComponent> pad = Value("pad");
        (int, string)? padding = pad.Count == 2 && CssValueReader.Integer(pad[0]) is { } length && Symbol(pad[1]) is { } padSymbol ? (length, padSymbol) : null;
        string? prefix = Value("prefix") is [var p] ? Symbol(p) : null, suffix = Value("suffix") is [var s] ? Symbol(s) : null;
        string? fallback = Value("fallback") is [var f] ? CssValueReader.Keyword(f) : null;

        if (extended is not null)
        {
            return extended with
            {
                NegativeBefore = negative.Count > 0 ? Symbol(negative[0]) ?? extended.NegativeBefore : extended.NegativeBefore,
                NegativeAfter = negative.Count > 1 ? Symbol(negative[1]) ?? "" : extended.NegativeAfter,
                Prefix = prefix ?? extended.Prefix,
                Suffix = suffix ?? extended.Suffix,
                Range = limits ?? extended.Range,
                Pad = padding ?? extended.Pad,
                Fallback = fallback ?? extended.Fallback,
            };
        }

        int first = kind == "fixed" && system.Count > 1 ? CssValueReader.Integer(system[1]) ?? 1 : 1;
        return new Style(kind, first, symbols, [.. additive.OrderByDescending(a => a.Item1)],
            negative.Count > 0 ? Symbol(negative[0]) ?? "-" : "-", negative.Count > 1 ? Symbol(negative[1]) ?? "" : "",
            prefix ?? "", suffix ?? ". ", limits, padding, fallback ?? "decimal");
    }

    private static string? Symbol(CssComponent value) => value switch
    {
        CssToken { Kind: CssTokenKind.String } s => s.Value,
        CssToken { Kind: CssTokenKind.Ident } i => i.Value,
        CssToken { Kind: CssTokenKind.Delim } d => d.Value,
        CssToken { Kind: CssTokenKind.Number } n => n.Representation,
        _ => null,
    };
}
