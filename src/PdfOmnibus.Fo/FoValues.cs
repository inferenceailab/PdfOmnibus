using System.Globalization;
using PdfOmnibus.Content;

namespace PdfOmnibus.Fo;

/// <summary>A length (XSL 1.1, 5.9.13): points, or a percentage of something the layout knows later.</summary>
/// <param name="Value">Points, or a percentage when <paramref name="IsPercent"/>.</param>
/// <param name="IsPercent">Whether the value is a percentage.</param>
public readonly record struct FoLength(double Value, bool IsPercent = false)
{
    /// <summary>Zero points.</summary>
    public static FoLength Zero { get; } = new(0);

    /// <summary>The length in points, a percentage taken of <paramref name="whole"/>.</summary>
    public double Resolve(double whole) => IsPercent ? whole * Value / 100 : Value;
}

/// <summary>Reading the values of properties: lengths in their units, colors, numbers.</summary>
public static class FoValues
{
    // Points per unit (5.9.13). A pixel is 1/96 inch, as Antenna House and CSS take it.
    private static readonly Dictionary<string, double> Units = new(StringComparer.Ordinal)
    {
        ["pt"] = 1,
        ["pc"] = 12,
        ["in"] = 72,
        ["cm"] = 72 / 2.54,
        ["mm"] = 72 / 25.4,
        ["px"] = 0.75,
    };

    // The color keywords of CSS 2.1, which XSL takes over (5.9.10), in sRGB.
    private static readonly Dictionary<string, (byte R, byte G, byte B)> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["black"] = (0, 0, 0),
        ["silver"] = (192, 192, 192),
        ["gray"] = (128, 128, 128),
        ["grey"] = (128, 128, 128),
        ["white"] = (255, 255, 255),
        ["maroon"] = (128, 0, 0),
        ["red"] = (255, 0, 0),
        ["purple"] = (128, 0, 128),
        ["fuchsia"] = (255, 0, 255),
        ["green"] = (0, 128, 0),
        ["lime"] = (0, 255, 0),
        ["olive"] = (128, 128, 0),
        ["yellow"] = (255, 255, 0),
        ["navy"] = (0, 0, 128),
        ["blue"] = (0, 0, 255),
        ["teal"] = (0, 128, 128),
        ["aqua"] = (0, 255, 255),
        ["orange"] = (255, 165, 0),
    };

    /// <summary>
    /// A length: a number and a unit (<c>12pt</c>, <c>-3.5mm</c>, <c>1.2em</c>), a percentage, or 0 without a unit.
    /// <c>em</c> is taken of <paramref name="fontSize"/>.
    /// </summary>
    public static bool TryLength(string? text, double fontSize, out FoLength length)
    {
        length = FoLength.Zero;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string value = text.Trim();
        if (value.EndsWith('%'))
        {
            if (Number(value[..^1]) is double percent)
            {
                length = new FoLength(percent, IsPercent: true);
                return true;
            }

            return false;
        }

        int unit = value.Length;
        while (unit > 0 && char.IsAsciiLetter(value[unit - 1]))
        {
            unit--;
        }

        if (Number(value[..unit]) is not double number)
        {
            return false;
        }

        string suffix = value[unit..].ToLowerInvariant();
        if (suffix.Length == 0)
        {
            length = new FoLength(number);
            return number == 0; // a bare number is a length only when it is zero
        }

        if (suffix == "em")
        {
            length = new FoLength(number * fontSize);
            return true;
        }

        if (Units.TryGetValue(suffix, out double factor))
        {
            length = new FoLength(number * factor);
            return true;
        }

        return false;
    }

    /// <summary>A length, or an error naming the property and value.</summary>
    /// <exception cref="FoException">Not a length.</exception>
    public static FoLength Length(string property, string text, double fontSize) =>
        TryLength(text, fontSize, out FoLength length) ? length : throw new FoException($"{property}=\"{text}\" is not a length.");

    /// <summary>
    /// A color (5.9.10): <c>#rgb</c>, <c>#rrggbb</c>, <c>rgb(r, g, b)</c> in numbers or percentages, or a keyword; or
    /// Antenna House's <c>cmyk(c, m, y, k)</c> (also <c>device-cmyk</c>), from 0 to 1 or in percentages, a DeviceCMYK
    /// color. Null for <c>transparent</c>.
    /// </summary>
    /// <exception cref="FoException">Not a color PdfOmnibus knows.</exception>
    public static Color? Color(string property, string text) =>
        TryColor(text, out Color? color) ? color : throw new FoException($"{property}=\"{text}\" is not a color PdfOmnibus knows.");

    /// <summary>A color as <see cref="Color"/> reads it, null for <c>transparent</c>; false when it isn't one PdfOmnibus knows.</summary>
    internal static bool TryColor(string text, out Color? color)
    {
        string value = text.Trim();
        bool transparent = value.Equals("transparent", StringComparison.OrdinalIgnoreCase);
        color = transparent ? null : Opaque(value);
        return transparent || color is not null;
    }

    private static Color? Opaque(string value)
    {
        if (Named.TryGetValue(value, out var named))
        {
            return Rgb(named.R, named.G, named.B);
        }

        if (value.StartsWith('#') && value.Length is 4 or 7 && int.TryParse(value.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int hex))
        {
            return value.Length == 4
                ? Rgb((byte)(((hex >> 8) & 0xF) * 17), (byte)(((hex >> 4) & 0xF) * 17), (byte)((hex & 0xF) * 17))
                : Rgb((byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);
        }

        if (value.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) && value.EndsWith(')'))
        {
            string[] parts = value[4..^1].Split(',', StringSplitOptions.TrimEntries);
            double?[] channels = [.. parts.Select(part => part.EndsWith('%') ? Number(part[..^1]) * 2.55 : Number(part))];
            if (channels is [double r, double g, double b])
            {
                return Rgb((byte)Math.Clamp(Math.Round(r), 0, 255), (byte)Math.Clamp(Math.Round(g), 0, 255), (byte)Math.Clamp(Math.Round(b), 0, 255));
            }
        }

        foreach (string function in (string[])["cmyk(", "device-cmyk("])
        {
            if (value.StartsWith(function, StringComparison.OrdinalIgnoreCase) && value.EndsWith(')'))
            {
                string[] parts = value[function.Length..^1].Split(',', StringSplitOptions.TrimEntries);
                double?[] inks = [.. parts.Select(part => part.EndsWith('%') ? Number(part[..^1]) / 100 : Number(part))];
                if (inks is [double c, double m, double y, double k])
                {
                    return PdfOmnibus.Content.Color.Cmyk(Math.Clamp(c, 0, 1), Math.Clamp(m, 0, 1), Math.Clamp(y, 0, 1), Math.Clamp(k, 0, 1));
                }
            }
        }

        // rgb-icc(r, g, b, profile, values...) (5.10.2), or without the fallback as Antenna House also reads it,
        // rgb-icc(#CMYK, values...): the profile's values, from 0 to 1 or in percentages, when they are four, which its
        // #CMYK and CMYK profiles take as CMYK, or one of its #Grayscale; otherwise the sRGB fallback.
        if (value.StartsWith("rgb-icc(", StringComparison.OrdinalIgnoreCase) && value.EndsWith(')'))
        {
            string[] parts = value[8..^1].Split(',', StringSplitOptions.TrimEntries);
            int profile = parts[0].Trim('\'', '"').StartsWith('#') ? 0 : 3;
            double?[] rgb = parts.Length >= 3 ? [.. parts.Take(3).Select(part => part.EndsWith('%') ? Number(part[..^1]) * 2.55 : Number(part))] : [];
            double?[] values = [.. parts.Skip(profile + 1).Select(part => part.EndsWith('%') ? Number(part[..^1]) / 100 : Number(part))];
            if (values is [double c, double m, double y, double k])
            {
                return PdfOmnibus.Content.Color.Cmyk(Math.Clamp(c, 0, 1), Math.Clamp(m, 0, 1), Math.Clamp(y, 0, 1), Math.Clamp(k, 0, 1));
            }

            if (values is [double gray] && parts[profile].Trim('\'', '"').Equals("#Grayscale", StringComparison.OrdinalIgnoreCase))
            {
                return PdfOmnibus.Content.Color.Gray(Math.Clamp(gray, 0, 1));
            }

            if (rgb is [double r, double g, double b])
            {
                return Rgb((byte)Math.Clamp(Math.Round(r), 0, 255), (byte)Math.Clamp(Math.Round(g), 0, 255), (byte)Math.Clamp(Math.Round(b), 0, 255));
            }
        }

        return null;
    }

    /// <summary>A number, or null.</summary>
    public static double? Number(string text) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : null;

    private static Color Rgb(byte r, byte g, byte b) => PdfOmnibus.Content.Color.Rgb(r / 255.0, g / 255.0, b / 255.0);
}
