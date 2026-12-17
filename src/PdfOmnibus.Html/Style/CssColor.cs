using System.Globalization;
using PdfOmnibus.Html.Css;

namespace PdfOmnibus.Html.Style;

/// <summary>An sRGB color with its opacity, each 0 to 1 (CSS Color 4).</summary>
internal readonly record struct CssColor(double R, double G, double B, double A = 1)
{
    public static CssColor Transparent => new(0, 0, 0, 0);

    public static CssColor Black => new(0, 0, 0);

    /// <summary>As CSSOM serializes it: rgb(r, g, b), or rgba(r, g, b, a) when it isn't opaque.</summary>
    public override string ToString()
    {
        string rgb = FormattableString.Invariant($"{Channel(R)}, {Channel(G)}, {Channel(B)}");
        return A >= 1 ? $"rgb({rgb})" : FormattableString.Invariant($"rgba({rgb}, {Alpha(A)})");
    }

    private static int Channel(double value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 255, MidpointRounding.AwayFromZero);

    // The alpha as browsers serialize it: the shortest of two or three decimals that rounds back to the same byte.
    private static string Alpha(double value)
    {
        double clamped = Math.Clamp(value, 0, 1);
        int b = (int)Math.Round(clamped * 255, MidpointRounding.AwayFromZero);
        double two = Math.Round(b / 255.0, 2, MidpointRounding.AwayFromZero);
        return ((int)Math.Round(two * 255, MidpointRounding.AwayFromZero) == b ? two : Math.Round(b / 255.0, 3, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// Colors as CSS writes them (CSS Color 4): the named colors, transparent, hex in all its lengths, rgb() and rgba(),
/// hsl() and hsla(), hwb(), with the legacy comma syntax and the modern one; currentcolor is the caller's.
/// </summary>
internal static class CssColorParser
{
    /// <summary>A color, or null when the value isn't one. currentcolor gives null with <paramref name="current"/> set.</summary>
    public static CssColor? Parse(CssComponent value, out bool current)
    {
        current = false;
        switch (value)
        {
            case CssToken { Kind: CssTokenKind.Ident } ident:
                string name = ident.Value.ToLowerInvariant();
                if (name == "currentcolor")
                {
                    current = true;
                    return null;
                }

                return name == "transparent" ? CssColor.Transparent : Named.TryGetValue(name, out uint rgb) ? FromRgb(rgb) : null;
            case CssToken { Kind: CssTokenKind.Hash } hash:
                return Hex(hash.Value);
            case CssFunction function:
                return function.Name.ToLowerInvariant() switch
                {
                    "rgb" or "rgba" => Rgb(function.Arguments),
                    "hsl" or "hsla" => Hsl(function.Arguments),
                    "hwb" => Hwb(function.Arguments),
                    _ => null,
                };
            default:
                return null;
        }
    }

    public static CssColor? Parse(string text)
    {
        List<CssComponent> values = [.. CssParser.ComponentValues(text).Where(v => !v.IsWhitespace)];
        return values.Count == 1 ? Parse(values[0], out _) : null;
    }

    private static CssColor FromRgb(uint rgb) => new(((rgb >> 16) & 0xFF) / 255.0, ((rgb >> 8) & 0xFF) / 255.0, (rgb & 0xFF) / 255.0);

    // #rgb, #rgba, #rrggbb, #rrggbbaa.
    private static CssColor? Hex(string digits)
    {
        if (!digits.All(char.IsAsciiHexDigit) || digits.Length is not (3 or 4 or 6 or 8))
        {
            return null;
        }

        int Byte(int index, int width) => width == 1
            ? Convert.ToInt32(new string(digits[index], 2), 16)
            : Convert.ToInt32(digits.Substring(index * 2, 2), 16);
        int width = digits.Length <= 4 ? 1 : 2;
        int alpha = digits.Length is 4 or 8 ? Byte(3, width) : 255;
        return new CssColor(Byte(0, width) / 255.0, Byte(1, width) / 255.0, Byte(2, width) / 255.0, alpha / 255.0);
    }

    // The arguments of a color function: three channels and an optional alpha, with commas between all of them
    // (legacy) or spaces and a slash before the alpha (modern). Null when they are neither.
    private static List<CssToken>? Arguments(List<CssComponent> arguments, out bool legacy)
    {
        List<CssComponent> values = [.. arguments.Where(v => !v.IsWhitespace)];
        legacy = values.Exists(v => v is CssToken { Kind: CssTokenKind.Comma });
        var result = new List<CssToken>();
        if (legacy)
        {
            for (int i = 0; i < values.Count; i++)
            {
                if (i % 2 == 1)
                {
                    if (values[i] is not CssToken { Kind: CssTokenKind.Comma })
                    {
                        return null;
                    }

                    continue;
                }

                if (values[i] is not CssToken token)
                {
                    return null;
                }

                result.Add(token);
            }

            return values.Count % 2 == 1 && result.Count is 3 or 4 ? result : null;
        }

        int slash = values.FindIndex(v => v is CssToken t && t.IsDelim('/'));
        if (values.Exists(v => v is not CssToken) || (slash >= 0 && slash != 3) || values.Count != (slash >= 0 ? 5 : 3))
        {
            return null;
        }

        result.AddRange(values.Where((_, i) => i != slash).Cast<CssToken>());
        return result;
    }

    private static double? AlphaOf(CssToken? token) => token switch
    {
        null => 1,
        { Kind: CssTokenKind.Number } n => Math.Clamp(n.Number, 0, 1),
        { Kind: CssTokenKind.Percentage } p => Math.Clamp(p.Number / 100, 0, 1),
        { Kind: CssTokenKind.Ident } none when none.Value.Equals("none", StringComparison.OrdinalIgnoreCase) => 0,
        _ => null,
    };

    // rgb(): numbers 0-255 or percentages; the legacy syntax wants all three of one kind.
    private static CssColor? Rgb(List<CssComponent> arguments)
    {
        if (Arguments(arguments, out bool legacy) is not { } values)
        {
            return null;
        }

        var channels = new double[3];
        for (int i = 0; i < 3; i++)
        {
            CssToken token = values[i];
            if (legacy && token.Kind != values[0].Kind)
            {
                return null;
            }

            double? channel = token.Kind switch
            {
                CssTokenKind.Number => token.Number / 255,
                CssTokenKind.Percentage => token.Number / 100,
                CssTokenKind.Ident when !legacy && token.Value.Equals("none", StringComparison.OrdinalIgnoreCase) => 0,
                _ => null,
            };
            if (channel is null)
            {
                return null;
            }

            channels[i] = Math.Clamp(channel.Value, 0, 1);
        }

        return AlphaOf(values.Count > 3 ? values[3] : null) is { } alpha ? new CssColor(channels[0], channels[1], channels[2], alpha) : null;
    }

    // hsl(): a hue in degrees (or an angle), saturation and lightness in percentages (CSS Color 4, 7).
    private static CssColor? Hsl(List<CssComponent> arguments)
    {
        if (Arguments(arguments, out bool legacy) is not { } values || Hue(values[0], legacy) is not { } hue)
        {
            return null;
        }

        double? Fraction(CssToken token) => token.Kind switch
        {
            CssTokenKind.Percentage => Math.Clamp(token.Number / 100, 0, 1),
            CssTokenKind.Number when !legacy => Math.Clamp(token.Number / 100, 0, 1),
            CssTokenKind.Ident when !legacy && token.Value.Equals("none", StringComparison.OrdinalIgnoreCase) => 0,
            _ => null,
        };
        if (Fraction(values[1]) is not { } saturation || Fraction(values[2]) is not { } lightness || AlphaOf(values.Count > 3 ? values[3] : null) is not { } alpha)
        {
            return null;
        }

        double Channel(int n)
        {
            double k = (n + (hue / 30)) % 12;
            double a = saturation * Math.Min(lightness, 1 - lightness);
            return lightness - (a * Math.Max(-1, Math.Min(k - 3, Math.Min(9 - k, 1))));
        }

        return new CssColor(Channel(0), Channel(8), Channel(4), alpha);
    }

    // hwb(): a hue, whiteness and blackness (CSS Color 4, 8); modern syntax only.
    private static CssColor? Hwb(List<CssComponent> arguments)
    {
        if (Arguments(arguments, out bool legacy) is not { } values || legacy || Hue(values[0], legacy: false) is not { } hue)
        {
            return null;
        }

        double? Fraction(CssToken token) => token.Kind switch
        {
            CssTokenKind.Percentage => Math.Clamp(token.Number / 100, 0, 1),
            CssTokenKind.Number => Math.Clamp(token.Number / 100, 0, 1),
            CssTokenKind.Ident when token.Value.Equals("none", StringComparison.OrdinalIgnoreCase) => 0,
            _ => null,
        };
        if (Fraction(values[1]) is not { } white || Fraction(values[2]) is not { } black || AlphaOf(values.Count > 3 ? values[3] : null) is not { } alpha)
        {
            return null;
        }

        if (white + black >= 1)
        {
            double gray = white / (white + black);
            return new CssColor(gray, gray, gray, alpha);
        }

        CssColor pure = Hsl([new CssToken(CssTokenKind.Number) { Number = hue }, new CssToken(CssTokenKind.Whitespace), new CssToken(CssTokenKind.Percentage) { Number = 100 }, new CssToken(CssTokenKind.Whitespace), new CssToken(CssTokenKind.Percentage) { Number = 50 }])!.Value;
        double Mix(double channel) => (channel * (1 - white - black)) + white;
        return new CssColor(Mix(pure.R), Mix(pure.G), Mix(pure.B), alpha);
    }

    // A hue: a number of degrees, or an angle; none is 0 in the modern syntax.
    private static double? Hue(CssToken token, bool legacy)
    {
        double? degrees = token.Kind switch
        {
            CssTokenKind.Number => token.Number,
            CssTokenKind.Dimension => token.Unit.ToLowerInvariant() switch
            {
                "deg" => token.Number,
                "rad" => token.Number * 180 / Math.PI,
                "grad" => token.Number * 0.9,
                "turn" => token.Number * 360,
                _ => null,
            },
            CssTokenKind.Ident when !legacy && token.Value.Equals("none", StringComparison.OrdinalIgnoreCase) => 0,
            _ => null,
        };
        return degrees is { } d ? ((d % 360) + 360) % 360 : null;
    }

    // The named colors of CSS Color 4 (6.1).
    private static readonly Dictionary<string, uint> Named = new()
    {
        ["aliceblue"] = 0xF0F8FF,
        ["antiquewhite"] = 0xFAEBD7,
        ["aqua"] = 0x00FFFF,
        ["aquamarine"] = 0x7FFFD4,
        ["azure"] = 0xF0FFFF,
        ["beige"] = 0xF5F5DC,
        ["bisque"] = 0xFFE4C4,
        ["black"] = 0x000000,
        ["blanchedalmond"] = 0xFFEBCD,
        ["blue"] = 0x0000FF,
        ["blueviolet"] = 0x8A2BE2,
        ["brown"] = 0xA52A2A,
        ["burlywood"] = 0xDEB887,
        ["cadetblue"] = 0x5F9EA0,
        ["chartreuse"] = 0x7FFF00,
        ["chocolate"] = 0xD2691E,
        ["coral"] = 0xFF7F50,
        ["cornflowerblue"] = 0x6495ED,
        ["cornsilk"] = 0xFFF8DC,
        ["crimson"] = 0xDC143C,
        ["cyan"] = 0x00FFFF,
        ["darkblue"] = 0x00008B,
        ["darkcyan"] = 0x008B8B,
        ["darkgoldenrod"] = 0xB8860B,
        ["darkgray"] = 0xA9A9A9,
        ["darkgreen"] = 0x006400,
        ["darkgrey"] = 0xA9A9A9,
        ["darkkhaki"] = 0xBDB76B,
        ["darkmagenta"] = 0x8B008B,
        ["darkolivegreen"] = 0x556B2F,
        ["darkorange"] = 0xFF8C00,
        ["darkorchid"] = 0x9932CC,
        ["darkred"] = 0x8B0000,
        ["darksalmon"] = 0xE9967A,
        ["darkseagreen"] = 0x8FBC8F,
        ["darkslateblue"] = 0x483D8B,
        ["darkslategray"] = 0x2F4F4F,
        ["darkslategrey"] = 0x2F4F4F,
        ["darkturquoise"] = 0x00CED1,
        ["darkviolet"] = 0x9400D3,
        ["deeppink"] = 0xFF1493,
        ["deepskyblue"] = 0x00BFFF,
        ["dimgray"] = 0x696969,
        ["dimgrey"] = 0x696969,
        ["dodgerblue"] = 0x1E90FF,
        ["firebrick"] = 0xB22222,
        ["floralwhite"] = 0xFFFAF0,
        ["forestgreen"] = 0x228B22,
        ["fuchsia"] = 0xFF00FF,
        ["gainsboro"] = 0xDCDCDC,
        ["ghostwhite"] = 0xF8F8FF,
        ["gold"] = 0xFFD700,
        ["goldenrod"] = 0xDAA520,
        ["gray"] = 0x808080,
        ["green"] = 0x008000,
        ["greenyellow"] = 0xADFF2F,
        ["grey"] = 0x808080,
        ["honeydew"] = 0xF0FFF0,
        ["hotpink"] = 0xFF69B4,
        ["indianred"] = 0xCD5C5C,
        ["indigo"] = 0x4B0082,
        ["ivory"] = 0xFFFFF0,
        ["khaki"] = 0xF0E68C,
        ["lavender"] = 0xE6E6FA,
        ["lavenderblush"] = 0xFFF0F5,
        ["lawngreen"] = 0x7CFC00,
        ["lemonchiffon"] = 0xFFFACD,
        ["lightblue"] = 0xADD8E6,
        ["lightcoral"] = 0xF08080,
        ["lightcyan"] = 0xE0FFFF,
        ["lightgoldenrodyellow"] = 0xFAFAD2,
        ["lightgray"] = 0xD3D3D3,
        ["lightgreen"] = 0x90EE90,
        ["lightgrey"] = 0xD3D3D3,
        ["lightpink"] = 0xFFB6C1,
        ["lightsalmon"] = 0xFFA07A,
        ["lightseagreen"] = 0x20B2AA,
        ["lightskyblue"] = 0x87CEFA,
        ["lightslategray"] = 0x778899,
        ["lightslategrey"] = 0x778899,
        ["lightsteelblue"] = 0xB0C4DE,
        ["lightyellow"] = 0xFFFFE0,
        ["lime"] = 0x00FF00,
        ["limegreen"] = 0x32CD32,
        ["linen"] = 0xFAF0E6,
        ["magenta"] = 0xFF00FF,
        ["maroon"] = 0x800000,
        ["mediumaquamarine"] = 0x66CDAA,
        ["mediumblue"] = 0x0000CD,
        ["mediumorchid"] = 0xBA55D3,
        ["mediumpurple"] = 0x9370DB,
        ["mediumseagreen"] = 0x3CB371,
        ["mediumslateblue"] = 0x7B68EE,
        ["mediumspringgreen"] = 0x00FA9A,
        ["mediumturquoise"] = 0x48D1CC,
        ["mediumvioletred"] = 0xC71585,
        ["midnightblue"] = 0x191970,
        ["mintcream"] = 0xF5FFFA,
        ["mistyrose"] = 0xFFE4E1,
        ["moccasin"] = 0xFFE4B5,
        ["navajowhite"] = 0xFFDEAD,
        ["navy"] = 0x000080,
        ["oldlace"] = 0xFDF5E6,
        ["olive"] = 0x808000,
        ["olivedrab"] = 0x6B8E23,
        ["orange"] = 0xFFA500,
        ["orangered"] = 0xFF4500,
        ["orchid"] = 0xDA70D6,
        ["palegoldenrod"] = 0xEEE8AA,
        ["palegreen"] = 0x98FB98,
        ["paleturquoise"] = 0xAFEEEE,
        ["palevioletred"] = 0xDB7093,
        ["papayawhip"] = 0xFFEFD5,
        ["peachpuff"] = 0xFFDAB9,
        ["peru"] = 0xCD853F,
        ["pink"] = 0xFFC0CB,
        ["plum"] = 0xDDA0DD,
        ["powderblue"] = 0xB0E0E6,
        ["purple"] = 0x800080,
        ["rebeccapurple"] = 0x663399,
        ["red"] = 0xFF0000,
        ["rosybrown"] = 0xBC8F8F,
        ["royalblue"] = 0x4169E1,
        ["saddlebrown"] = 0x8B4513,
        ["salmon"] = 0xFA8072,
        ["sandybrown"] = 0xF4A460,
        ["seagreen"] = 0x2E8B57,
        ["seashell"] = 0xFFF5EE,
        ["sienna"] = 0xA0522D,
        ["silver"] = 0xC0C0C0,
        ["skyblue"] = 0x87CEEB,
        ["slateblue"] = 0x6A5ACD,
        ["slategray"] = 0x708090,
        ["slategrey"] = 0x708090,
        ["snow"] = 0xFFFAFA,
        ["springgreen"] = 0x00FF7F,
        ["steelblue"] = 0x4682B4,
        ["tan"] = 0xD2B48C,
        ["teal"] = 0x008080,
        ["thistle"] = 0xD8BFD8,
        ["tomato"] = 0xFF6347,
        ["turquoise"] = 0x40E0D0,
        ["violet"] = 0xEE82EE,
        ["wheat"] = 0xF5DEB3,
        ["white"] = 0xFFFFFF,
        ["whitesmoke"] = 0xF5F5F5,
        ["yellow"] = 0xFFFF00,
        ["yellowgreen"] = 0x9ACD32,
    };
}
