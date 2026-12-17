using System.Globalization;
using System.Text;

namespace PdfOmnibus.Reading;

/// <summary>
/// Glyph names to Unicode (ISO 32000-1, 9.10.2), as the Adobe Glyph List Specification says: the names the Adobe
/// Glyph List holds (<c>Aacute</c>, <c>fi</c>), and Zapf Dingbats' list (<c>a12</c>) for a Dingbats font, the
/// algorithmic <c>uniXXXX</c> (one or more UTF-16 code units) and <c>uXXXX</c> to <c>uXXXXXX</c> (one code point), a
/// suffix after a period (<c>a.sc</c>) for a variant of the same character, and components joined by underscores
/// (<c>f_f_i</c>).
/// </summary>
/// <remarks>
/// Zapf Dingbats' names are an "a" and a number. Other fonts use the same form for their own glyphs: TeX's bitmap
/// Type3 fonts name each glyph "a" and its code. Read as dingbats, their text would be arrows and stars.
/// </remarks>
internal static class GlyphList
{
    private static readonly Lazy<(Dictionary<string, string> Names, Dictionary<string, string> Dingbats)> Lists = new(Load);

    /// <summary>The text a glyph name stands for, or null when the name isn't known.</summary>
    /// <param name="name">The glyph name.</param>
    /// <param name="dingbats">Whether the font is Zapf Dingbats (or a font like it), whose glyph names are its own.</param>
    public static string? ToUnicode(string name, bool dingbats = false)
    {
        int period = name.IndexOf('.', StringComparison.Ordinal);
        string baseName = period > 0 ? name[..period] : name;
        if (Lists.Value.Names.TryGetValue(baseName, out string? known) || (dingbats && Lists.Value.Dingbats.TryGetValue(baseName, out known)))
        {
            return known;
        }

        if (baseName.Contains('_', StringComparison.Ordinal))
        {
            var parts = baseName.Split('_').Select(part => ToUnicode(part, dingbats)).ToList();
            return parts.All(p => p is not null) ? string.Concat(parts) : null;
        }

        return Algorithmic(baseName);
    }

    // "name;XXXX" or "name;XXXX YYYY", generated from the AGL by tools/generate/make_glyph_list.py; the names of the
    // Zapf Dingbats list ("a" and a number, which the AGL has none of) apart.
    private static (Dictionary<string, string>, Dictionary<string, string>) Load()
    {
        using Stream stream = typeof(GlyphList).Assembly.GetManifestResourceStream("PdfOmnibus.Reading.GlyphList.txt")
            ?? throw new InvalidOperationException("The embedded glyph list is missing.");
        using var reader = new StreamReader(stream);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var dingbats = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#' || line.Split(';') is not [var name, var values])
            {
                continue;
            }

            bool dingbat = name.Length > 1 && name[0] == 'a' && name[1..].All(char.IsAsciiDigit);
            (dingbat ? dingbats : names)[name] = string.Concat(values.Split(' ').Select(v => char.ConvertFromUtf32(int.Parse(v, NumberStyles.HexNumber, CultureInfo.InvariantCulture))));
        }

        return (names, dingbats);
    }

    private static string? Algorithmic(string name)
    {
        if (name.StartsWith("uni", StringComparison.Ordinal) && name.Length >= 7 && (name.Length - 3) % 4 == 0)
        {
            var text = new StringBuilder();
            for (int i = 3; i < name.Length; i += 4)
            {
                if (!int.TryParse(name.AsSpan(i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int unit) || unit is >= 0xD800 and <= 0xDFFF)
                {
                    return null;
                }

                text.Append((char)unit);
            }

            return text.ToString();
        }

        if (name.Length is >= 5 and <= 7 && name[0] == 'u'
            && int.TryParse(name.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int codePoint)
            && Rune.IsValid(codePoint))
        {
            return char.ConvertFromUtf32(codePoint);
        }

        return null;
    }
}
