namespace PdfOmnibus.Fonts;

/// <summary>
/// The one-byte character codes standard fonts use (ISO 32000-1, Annex D.2, the "WIN" column).
/// WinAnsiEncoding is Windows code page 1252: codes 0x20–0x7E and 0xA0–0xFF match Unicode,
/// codes 0x80–0x9F hold the extra characters in the table below. Each code also has a glyph
/// name, which is how its width is found in the font's AFM metrics.
/// </summary>
internal static class WinAnsiEncoding
{
    // Unicode characters at codes 0x80–0x9F, with their glyph names.
    private static readonly (char Character, byte Code, string GlyphName)[] Extras =
    [
        ('\x20AC', 0x80, "Euro"), ('\x201A', 0x82, "quotesinglbase"), ('\x0192', 0x83, "florin"),
        ('\x201E', 0x84, "quotedblbase"), ('\x2026', 0x85, "ellipsis"), ('\x2020', 0x86, "dagger"),
        ('\x2021', 0x87, "daggerdbl"), ('\x02C6', 0x88, "circumflex"), ('\x2030', 0x89, "perthousand"),
        ('\x0160', 0x8A, "Scaron"), ('\x2039', 0x8B, "guilsinglleft"), ('\x0152', 0x8C, "OE"),
        ('\x017D', 0x8E, "Zcaron"), ('\x2018', 0x91, "quoteleft"), ('\x2019', 0x92, "quoteright"),
        ('\x201C', 0x93, "quotedblleft"), ('\x201D', 0x94, "quotedblright"), ('\x2022', 0x95, "bullet"),
        ('\x2013', 0x96, "endash"), ('\x2014', 0x97, "emdash"), ('\x02DC', 0x98, "tilde"),
        ('\x2122', 0x99, "trademark"), ('\x0161', 0x9A, "scaron"), ('\x203A', 0x9B, "guilsinglright"),
        ('\x0153', 0x9C, "oe"), ('\x017E', 0x9E, "zcaron"), ('\x0178', 0x9F, "Ydieresis"),
    ];

    private static readonly Dictionary<char, byte> ExtraCodes = Extras.ToDictionary(e => e.Character, e => e.Code);

    private static readonly string?[] GlyphNames = CreateGlyphNames();

    /// <summary>Encodes text as WinAnsi codes, one byte per character.</summary>
    /// <exception cref="ArgumentException">A character is not in WinAnsiEncoding.</exception>
    public static byte[] Encode(string text)
    {
        var bytes = new byte[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            if (!TryEncode(text[i], out bytes[i]))
            {
                throw new ArgumentException(
                    $"Character '{text[i]}' (U+{(int)text[i]:X4}) at index {i} is not in WinAnsiEncoding. " +
                    "Standard fonts only cover Western European text; other scripts need an embedded TrueType font.",
                    nameof(text));
            }
        }

        return bytes;
    }

    public static bool TryEncode(char c, out byte code)
    {
        if (c is >= ' ' and <= '~' or >= '\xA0' and <= '\xFF')
        {
            code = (byte)c;
            return true;
        }

        return ExtraCodes.TryGetValue(c, out code);
    }

    /// <summary>The glyph name for a WinAnsi code, for example 0x41 → "A", 0xE9 → "eacute"; null if undefined.</summary>
    public static string? GlyphName(byte code) => GlyphNames[code];

    /// <summary>The character a code stands for, or null for a code WinAnsiEncoding leaves unused.</summary>
    public static char? Character(byte code) => code switch
    {
        >= 0x20 and <= 0x7E or >= 0xA0 => (char)code,
        >= 0x80 and <= 0x9F => Extras.FirstOrDefault(e => e.Code == code) is { GlyphName: not null } extra ? extra.Character : null,
        _ => null,
    };

    private static string?[] CreateGlyphNames()
    {
        var names = new string?[256];

        void Put(int first, params string[] glyphs)
        {
            for (int i = 0; i < glyphs.Length; i++)
            {
                names[first + i] = glyphs[i];
            }
        }

        Put(0x20, "space", "exclam", "quotedbl", "numbersign", "dollar", "percent", "ampersand", "quotesingle",
            "parenleft", "parenright", "asterisk", "plus", "comma", "hyphen", "period", "slash",
            "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine",
            "colon", "semicolon", "less", "equal", "greater", "question", "at");
        for (char c = 'A'; c <= 'Z'; c++)
        {
            names[c] = c.ToString();
            names[c + 32] = char.ToLowerInvariant(c).ToString();
        }

        Put(0x5B, "bracketleft", "backslash", "bracketright", "asciicircum", "underscore", "grave");
        Put(0x7B, "braceleft", "bar", "braceright", "asciitilde");

        foreach (var (_, code, glyph) in Extras)
        {
            names[code] = glyph;
        }

        Put(0xA0, "space", "exclamdown", "cent", "sterling", "currency", "yen", "brokenbar", "section",
            "dieresis", "copyright", "ordfeminine", "guillemotleft", "logicalnot", "hyphen", "registered", "macron",
            "degree", "plusminus", "twosuperior", "threesuperior", "acute", "mu", "paragraph", "periodcentered",
            "cedilla", "onesuperior", "ordmasculine", "guillemotright", "onequarter", "onehalf", "threequarters", "questiondown",
            "Agrave", "Aacute", "Acircumflex", "Atilde", "Adieresis", "Aring", "AE", "Ccedilla",
            "Egrave", "Eacute", "Ecircumflex", "Edieresis", "Igrave", "Iacute", "Icircumflex", "Idieresis",
            "Eth", "Ntilde", "Ograve", "Oacute", "Ocircumflex", "Otilde", "Odieresis", "multiply",
            "Oslash", "Ugrave", "Uacute", "Ucircumflex", "Udieresis", "Yacute", "Thorn", "germandbls",
            "agrave", "aacute", "acircumflex", "atilde", "adieresis", "aring", "ae", "ccedilla",
            "egrave", "eacute", "ecircumflex", "edieresis", "igrave", "iacute", "icircumflex", "idieresis",
            "eth", "ntilde", "ograve", "oacute", "ocircumflex", "otilde", "odieresis", "divide",
            "oslash", "ugrave", "uacute", "ucircumflex", "udieresis", "yacute", "thorn", "ydieresis");
        return names;
    }
}
