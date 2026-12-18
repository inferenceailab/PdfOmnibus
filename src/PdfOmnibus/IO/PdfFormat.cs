using System.Globalization;

namespace PdfOmnibus.IO;

/// <summary>Formatting rules for values that PDF writes as text.</summary>
internal static class PdfFormat
{
    /// <summary>The most decimals a real number is written with.</summary>
    public const int Decimals = 5;

    private static readonly string[] Formats = ["0", "0.#", "0.##", "0.###", "0.####", "0.#####"];

    /// <summary>
    /// Formats a real number. PDF has no exponent notation (ISO 32000-1, 7.3.3),
    /// so 1E-05 must be written as 0.00001. Five decimals is far below what anyone can see:
    /// one point is 1/72 inch, so 0.00001 pt is about 0.0000035 mm.
    /// </summary>
    public static string Real(double value) => Real(value, Decimals);

    /// <summary>Formats a real number with at most <paramref name="decimals"/> decimals, 0 to 5.</summary>
    public static string Real(double value, int decimals)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "PDF numbers must be finite.");
        }

        string text = value.ToString(Formats[decimals], CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }

    public static string Integer(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Formats a date as a PDF date string (ISO 32000-1, 7.9.4), for example D:20261126143000+01'00'.
    /// </summary>
    public static string Date(DateTimeOffset value)
    {
        TimeSpan offset = value.Offset;
        char sign = offset < TimeSpan.Zero ? '-' : '+';
        offset = offset.Duration();
        return string.Create(
            CultureInfo.InvariantCulture,
            $"D:{value:yyyyMMddHHmmss}{sign}{offset.Hours:00}'{offset.Minutes:00}'");
    }

    /// <summary>
    /// Parses a PDF date string (ISO 32000-1, 7.9.4). Everything after the year is optional,
    /// so "D:2026" is valid. Missing parts default to January 1, 00:00:00, UTC.
    /// Returns null if the text isn't a valid date.
    /// </summary>
    public static DateTimeOffset? ParseDate(string text)
    {
        ReadOnlySpan<char> rest = text.AsSpan();
        if (rest.StartsWith("D:"))
        {
            rest = rest[2..];
        }

        if (!TryTakeDigits(ref rest, 4, out int year))
        {
            return null;
        }

        int month = TakeTwoDigitsOr(ref rest, 1);
        int day = TakeTwoDigitsOr(ref rest, 1);
        int hour = TakeTwoDigitsOr(ref rest, 0);
        int minute = TakeTwoDigitsOr(ref rest, 0);
        int second = TakeTwoDigitsOr(ref rest, 0);

        TimeSpan offset = TimeSpan.Zero;
        if (!rest.IsEmpty)
        {
            char sign = rest[0];
            rest = rest[1..];
            if (sign is '+' or '-')
            {
                int offsetHours = TakeTwoDigitsOr(ref rest, 0);
                if (rest.StartsWith("'"))
                {
                    rest = rest[1..];
                }

                int offsetMinutes = TakeTwoDigitsOr(ref rest, 0);
                offset = new TimeSpan(offsetHours, offsetMinutes, 0);
                if (sign == '-')
                {
                    offset = -offset;
                }
            }
            else if (sign != 'Z')
            {
                return null;
            }
        }

        try
        {
            return new DateTimeOffset(year, month, day, hour, minute, second, offset);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static int TakeTwoDigitsOr(ref ReadOnlySpan<char> rest, int fallback) =>
        TryTakeDigits(ref rest, 2, out int value) ? value : fallback;

    private static bool TryTakeDigits(ref ReadOnlySpan<char> rest, int count, out int value)
    {
        value = 0;
        if (rest.Length < count)
        {
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            if (!char.IsAsciiDigit(rest[i]))
            {
                value = 0;
                return false;
            }

            value = value * 10 + (rest[i] - '0');
        }

        rest = rest[count..];
        return true;
    }
}
