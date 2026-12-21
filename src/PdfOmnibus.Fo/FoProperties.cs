namespace PdfOmnibus.Fo;

/// <summary>
/// The properties PdfOmnibus knows (XSL 1.1, chapter 7): whether each is inherited and its initial value, and how
/// shorthands expand and corresponding properties resolve (5.2, 5.3.1).
/// </summary>
internal static class FoProperties
{
    private const bool Inherited = true, NotInherited = false;

    // Name, inherited, initial value. Lengths stay text: em and percentages depend on where they are used.
    private static readonly Dictionary<string, (bool Inherited, string Initial)> Known = new(StringComparer.Ordinal)
    {
        // Fonts and text
        ["font-family"] = (Inherited, ""), // the formatter's default family (FoOptions)
        ["font-size"] = (Inherited, "medium"),
        ["font-weight"] = (Inherited, "normal"),
        ["font-style"] = (Inherited, "normal"),
        ["color"] = (Inherited, "black"),
        ["line-height"] = (Inherited, "normal"),
        ["line-stacking-strategy"] = (Inherited, "max-height"),
        ["baseline-shift"] = (NotInherited, "baseline"),
        ["text-align"] = (Inherited, "start"),
        ["text-align-last"] = (Inherited, "relative"),
        ["text-indent"] = (Inherited, "0pt"),
        ["text-transform"] = (Inherited, "none"),
        ["linefeed-treatment"] = (Inherited, "treat-as-space"),
        ["white-space-treatment"] = (Inherited, "ignore-if-surrounding-linefeed"),
        ["white-space-collapse"] = (Inherited, "true"),
        ["wrap-option"] = (Inherited, "wrap"),
        ["hyphenate"] = (Inherited, "false"),
        ["language"] = (Inherited, "none"),
        ["country"] = (Inherited, "none"),
        ["visibility"] = (Inherited, "visible"),
        ["writing-mode"] = (Inherited, "lr-tb"),
        ["reference-orientation"] = (Inherited, "0"),
        ["display-align"] = (Inherited, "auto"),
        ["orphans"] = (Inherited, "2"),
        ["widows"] = (Inherited, "2"),
        ["keep-together"] = (Inherited, "auto"),
        ["start-indent"] = (Inherited, "0pt"),
        ["end-indent"] = (Inherited, "0pt"),
        ["internal-destination"] = (NotInherited, ""),
        ["external-destination"] = (NotInherited, ""),
        ["show-destination"] = (NotInherited, "replace"),
        ["indicate-destination"] = (NotInherited, "false"),
        ["destination-placement-offset"] = (NotInherited, "0pt"),
        ["target-presentation-context"] = (NotInherited, "use-target-processing-context"),
        ["target-processing-context"] = (NotInherited, "document-root"),
        ["target-stylesheet"] = (NotInherited, "use-normal-stylesheet"),
        ["starting-state"] = (NotInherited, "show"),
        ["marker-class-name"] = (NotInherited, ""),
        ["retrieve-class-name"] = (NotInherited, ""),
        ["retrieve-position"] = (NotInherited, "first-starting-within-page"),
        ["retrieve-boundary"] = (NotInherited, "page-sequence"),
        ["provisional-distance-between-starts"] = (Inherited, "24pt"),
        ["provisional-label-separation"] = (Inherited, "6pt"),
        ["text-decoration"] = (NotInherited, "none"),

        // Antenna House's extensions (axf:), read from their namespace
        ["axf:kerning-mode"] = (Inherited, "auto"), // none, pair, or auto: FoOptions.Kerning
        ["axf:overflow-condense"] = (Inherited, "auto"), // how overflow="condense" does it: font-stretch, or auto, which leaves the text as it is

        // Leaders
        ["leader-pattern"] = (Inherited, "space"),
        ["leader-length"] = (Inherited, "100%"),
        ["rule-thickness"] = (Inherited, "1pt"),
        ["rule-style"] = (Inherited, "solid"),

        // Spacing, borders, padding, backgrounds
        ["margin-top"] = (NotInherited, "0pt"),
        ["margin-bottom"] = (NotInherited, "0pt"),
        ["margin-left"] = (NotInherited, "0pt"),
        ["margin-right"] = (NotInherited, "0pt"),
        ["space-before"] = (NotInherited, "0pt"),
        ["space-after"] = (NotInherited, "0pt"),
        ["background-color"] = (NotInherited, "transparent"),
        ["keep-with-next"] = (NotInherited, "auto"),
        ["keep-with-previous"] = (NotInherited, "auto"),
        ["break-before"] = (NotInherited, "auto"),
        ["break-after"] = (NotInherited, "auto"),

        // Areas and positioning
        ["width"] = (NotInherited, "auto"),
        ["height"] = (NotInherited, "auto"),
        ["content-width"] = (NotInherited, "auto"),
        ["content-height"] = (NotInherited, "auto"),
        ["scaling"] = (NotInherited, "uniform"),
        ["overflow"] = (NotInherited, "auto"),
        ["absolute-position"] = (NotInherited, "auto"),
        ["top"] = (NotInherited, "auto"),
        ["bottom"] = (NotInherited, "auto"),
        ["left"] = (NotInherited, "auto"),
        ["right"] = (NotInherited, "auto"),
        ["src"] = (NotInherited, ""),
        ["id"] = (NotInherited, ""),
        ["ref-id"] = (NotInherited, ""),

        // Tables
        ["table-layout"] = (NotInherited, "auto"),
        ["column-width"] = (NotInherited, "auto"),
        ["column-number"] = (NotInherited, ""),
        ["number-columns-spanned"] = (NotInherited, "1"),
        ["number-rows-spanned"] = (NotInherited, "1"),
        ["number-columns-repeated"] = (NotInherited, "1"),
        ["table-omit-header-at-break"] = (NotInherited, "false"),
        ["table-omit-footer-at-break"] = (NotInherited, "false"),
        ["border-collapse"] = (Inherited, "collapse"),
        ["border-separation"] = (Inherited, "0pt"),

        // Pages
        ["master-name"] = (NotInherited, ""),
        ["master-reference"] = (NotInherited, ""),
        ["page-width"] = (NotInherited, "auto"),
        ["page-height"] = (NotInherited, "auto"),
        ["region-name"] = (NotInherited, ""),
        ["flow-name"] = (NotInherited, ""),
        ["extent"] = (NotInherited, "0pt"),
        ["precedence"] = (NotInherited, "false"),
        ["column-count"] = (NotInherited, "1"),
        ["column-gap"] = (NotInherited, "12pt"),
        ["odd-or-even"] = (NotInherited, "any"),
        ["page-position"] = (NotInherited, "any"),
        ["blank-or-not-blank"] = (NotInherited, "any"),
        ["maximum-repeats"] = (NotInherited, "no-limit"),
        ["initial-page-number"] = (NotInherited, "auto"),
        ["force-page-count"] = (NotInherited, "auto"),
        ["span"] = (NotInherited, "none"),
    };

    // The four sides, absolute and as they correspond to relative ones in lr-tb, the one writing mode supported.
    internal static readonly (string Absolute, string Relative)[] Sides =
        [("top", "before"), ("bottom", "after"), ("left", "start"), ("right", "end")];

    // Properties with a value per side and corresponding absolute and relative names (5.3.1).
    private static readonly string[] SidedKinds = ["padding-{0}", "border-{0}-width", "border-{0}-style", "border-{0}-color"];

    static FoProperties()
    {
        foreach (string kind in SidedKinds)
        {
            string initial = kind switch { "padding-{0}" => "0pt", "border-{0}-width" => "medium", "border-{0}-style" => "none", _ => "" };
            foreach (var (absolute, relative) in Sides)
            {
                Known[string.Format(System.Globalization.CultureInfo.InvariantCulture, kind, absolute)] = (NotInherited, initial);
                Known[string.Format(System.Globalization.CultureInfo.InvariantCulture, kind, relative)] = (NotInherited, initial);
            }
        }
    }

    /// <summary>Whether PdfOmnibus knows the property (or the shorthand); an Antenna House extension's name starts with <c>axf:</c>.</summary>
    public static bool IsKnown(string name) => Known.ContainsKey(name) || Shorthands.Contains(name);

    /// <summary>Whether the property is inherited.</summary>
    public static bool IsInherited(string name) => Known.TryGetValue(name, out var entry) && entry.Inherited;

    /// <summary>The initial value; empty when there is none, or it depends on other properties.</summary>
    public static string Initial(string name) => Known.TryGetValue(name, out var entry) ? entry.Initial : "";

    private static readonly HashSet<string> Shorthands =
    [
        "margin", "padding", "border", "border-width", "border-style", "border-color", "background", "position",
        "border-top", "border-bottom", "border-left", "border-right", "border-before", "border-after", "border-start", "border-end",
    ];

    /// <summary>
    /// The specified properties of an element, shorthands expanded and corresponding properties resolved: shorthands
    /// in increasing precision, then individual properties, which always win (5.2); then, per side, an explicit
    /// absolute property over an explicit relative one, which in turn wins over an absolute one set only by a
    /// shorthand (5.3.1).
    /// </summary>
    public static Dictionary<string, string> Resolve(IReadOnlyDictionary<string, string> specified, Action<string> warn)
    {
        var fromShorthands = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string shorthand in new[] { "border", "border-width", "border-style", "border-color", "margin", "padding", "background", "position" })
        {
            if (specified.TryGetValue(shorthand, out string? value))
            {
                Expand(shorthand, value, fromShorthands, warn);
            }
        }

        foreach (var (absolute, relative) in Sides)
        {
            foreach (string side in new[] { absolute, relative })
            {
                if (specified.TryGetValue("border-" + side, out string? value))
                {
                    Border(value, [side], fromShorthands, warn);
                }
            }
        }

        var explicitly = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in specified)
        {
            if (Shorthands.Contains(name))
            {
                continue;
            }

            // A keep's components (7.20): PdfOmnibus keeps within a page, and a column ends where a page does or earlier.
            if (name.StartsWith("keep-", StringComparison.Ordinal) && name.Split('.') is [var keep, "within-page" or "within-column"] && Known.ContainsKey(keep))
            {
                explicitly[keep] = value;
                continue;
            }

            if (!Known.ContainsKey(name))
            {
                warn($"The property {name} isn't supported; it was left out.");
                continue;
            }

            explicitly[name] = value;
        }

        var result = new Dictionary<string, string>(fromShorthands, StringComparer.Ordinal);
        foreach (var (name, value) in explicitly)
        {
            result[name] = value;
        }

        foreach (string kind in SidedKinds)
        {
            foreach (var (absolute, relative) in Sides)
            {
                string a = string.Format(System.Globalization.CultureInfo.InvariantCulture, kind, absolute);
                string r = string.Format(System.Globalization.CultureInfo.InvariantCulture, kind, relative);
                string? value = explicitly.GetValueOrDefault(a) ?? explicitly.GetValueOrDefault(r) ?? fromShorthands.GetValueOrDefault(a) ?? fromShorthands.GetValueOrDefault(r);
                if (value is not null)
                {
                    result[a] = result[r] = value;
                }
            }
        }

        // A space given explicitly wins over the margin that only the margin shorthand sets on its side, as Antenna
        // House takes it: margin="0pt" space-after="20pt" leaves 20 points after.
        foreach (var (margin, space) in new[] { ("margin-top", "space-before"), ("margin-bottom", "space-after") })
        {
            if (explicitly.ContainsKey(space) && !explicitly.ContainsKey(margin) && fromShorthands.ContainsKey(margin))
            {
                result.Remove(margin);
            }
        }

        return result;
    }

    private static void Expand(string shorthand, string value, Dictionary<string, string> into, Action<string> warn)
    {
        string[] parts = Split(value);
        switch (shorthand)
        {
            case "border":
                Border(value, [.. Sides.Select(s => s.Absolute)], into, warn);
                break;
            case "margin":
                FourSides(parts, "margin-{0}", into);
                break;
            case "padding":
                FourSides(parts, "padding-{0}", into);
                break;
            case "border-width":
                FourSides(parts, "border-{0}-width", into);
                break;
            case "border-style":
                FourSides(parts, "border-{0}-style", into);
                break;
            case "border-color":
                FourSides(parts, "border-{0}-color", into);
                break;
            case "position":
                // XSL 1.0's position (7.30.? in 1.0, 7.31.11 in 1.1): absolute and fixed are absolute-position's.
                switch (value.Trim())
                {
                    case "absolute" or "fixed":
                        into["absolute-position"] = value.Trim();
                        break;
                    case "static" or "inherit":
                        break;
                    default:
                        warn($"position=\"{value}\" isn't supported; only absolute, fixed and static are.");
                        break;
                }

                break;
            case "background":
                // Only a color is supported of what background sets (images, repeat, position).
                string? color = parts.FirstOrDefault(IsColor);
                if (color is not null)
                {
                    into["background-color"] = color;
                }

                if (parts.Any(p => !IsColor(p)))
                {
                    warn($"background=\"{value}\": only its color is supported.");
                }

                break;
        }
    }

    // One to four values: all sides; top and bottom, left and right; top, left and right, bottom; top, right,
    // bottom, left (7.31.14 and its kin, as in CSS).
    private static void FourSides(string[] parts, string pattern, Dictionary<string, string> into)
    {
        if (parts.Length is < 1 or > 4)
        {
            throw new FoException($"{string.Format(System.Globalization.CultureInfo.InvariantCulture, pattern, "*")}: one to four values, not \"{string.Join(' ', parts)}\".");
        }

        string top = parts[0], right = parts.Length > 1 ? parts[1] : top, bottom = parts.Length > 2 ? parts[2] : top, left = parts.Length > 3 ? parts[3] : right;
        foreach (var (side, value) in new[] { ("top", top), ("right", right), ("bottom", bottom), ("left", left) })
        {
            into[string.Format(System.Globalization.CultureInfo.InvariantCulture, pattern, side)] = value;
        }
    }

    // border and border-{side}: a width, a style and a color, in any order, each optional (7.31.3).
    private static void Border(string value, string[] sides, Dictionary<string, string> into, Action<string> warn)
    {
        string? width = null, style = null, color = null;
        foreach (string part in Split(value))
        {
            if (IsBorderStyle(part))
            {
                style = part;
            }
            else if (part is "thin" or "medium" or "thick" || FoValues.TryLength(part, 12, out _))
            {
                width = part;
            }
            else if (IsColor(part))
            {
                color = part;
            }
            else
            {
                warn($"\"{part}\" in \"{value}\" is not a border width, style or color; it was left out.");
            }
        }

        foreach (string side in sides)
        {
            // A border shorthand sets all three, to their initial values where not given.
            into[$"border-{side}-width"] = width ?? "medium";
            into[$"border-{side}-style"] = style ?? "none";
            if (color is not null)
            {
                into[$"border-{side}-color"] = color;
            }
            else
            {
                into.Remove($"border-{side}-color");
            }
        }
    }

    private static bool IsBorderStyle(string part) =>
        part is "none" or "hidden" or "dotted" or "dashed" or "solid" or "double" or "groove" or "ridge" or "inset" or "outset";

    private static bool IsColor(string part)
    {
        try
        {
            FoValues.Color("color", part);
            return true;
        }
        catch (FoException)
        {
            return false;
        }
    }

    // Values separated by spaces, keeping rgb(...) whole.
    private static string[] Split(string value)
    {
        var parts = new List<string>();
        int depth = 0, start = -1;
        for (int i = 0; i <= value.Length; i++)
        {
            char c = i < value.Length ? value[i] : ' ';
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }

            if (char.IsWhiteSpace(c) && depth == 0)
            {
                if (start >= 0)
                {
                    parts.Add(value[start..i]);
                    start = -1;
                }
            }
            else if (start < 0)
            {
                start = i;
            }
        }

        return [.. parts];
    }
}
