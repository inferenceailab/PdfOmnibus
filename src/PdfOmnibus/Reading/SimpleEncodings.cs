using PdfOmnibus.Fonts;

namespace PdfOmnibus.Reading;

/// <summary>
/// The encodings of simple fonts (ISO 32000-1, 9.6.6, Annex D): code to glyph name, for StandardEncoding (the
/// standard Latin fonts' own), WinAnsiEncoding and MacRomanEncoding, and a font's /Differences on top of one.
/// </summary>
internal static class SimpleEncodings
{
    private static readonly Lazy<string?[]> StandardTable = new(() => BuiltIn(StandardFont.Helvetica));
    private static readonly Lazy<string?[]> WinAnsiTable = new(() => [.. Enumerable.Range(0, 256).Select(code => WinAnsiEncoding.GlyphName((byte)code))]);
    private static readonly Lazy<string?[]> MacRomanTable = new(CreateMacRoman);

    public static string?[] Standard => StandardTable.Value;

    public static string?[] WinAnsi => WinAnsiTable.Value;

    public static string?[] MacRoman => MacRomanTable.Value;

    /// <summary>A named base encoding, or null for one PdfOmnibus doesn't have (MacExpertEncoding).</summary>
    public static string?[]? Named(string? name) => name switch
    {
        "StandardEncoding" => Standard,
        "WinAnsiEncoding" => WinAnsi,
        "MacRomanEncoding" => MacRoman,
        _ => null,
    };

    /// <summary>A standard font's built-in encoding, as its AFM file lists it (StandardEncoding for the Latin fonts).</summary>
    public static string?[] BuiltIn(StandardFont font)
    {
        var names = new string?[256];
        foreach (var (name, code) in StandardFontMetrics.For(font).Afm.Codes)
        {
            names[code] = name;
        }

        return names;
    }

    // Annex D.2: MacRomanEncoding is StandardEncoding's ASCII, with quotesingle and grave where StandardEncoding
    // has its curly quotes, plus the Mac OS Roman letters above 127 (without the Mac's mathematical symbols).
    private static string?[] CreateMacRoman()
    {
        string?[] names = [.. Standard[..128]];
        names[0x27] = "quotesingle";
        names[0x60] = "grave";
        string[] high =
        [
            "Adieresis", "Aring", "Ccedilla", "Eacute", "Ntilde", "Odieresis", "Udieresis", "aacute", "agrave", "acircumflex", "adieresis", "atilde", "aring", "ccedilla", "eacute", "egrave",
            "ecircumflex", "edieresis", "iacute", "igrave", "icircumflex", "idieresis", "ntilde", "oacute", "ograve", "ocircumflex", "odieresis", "otilde", "uacute", "ugrave", "ucircumflex", "udieresis",
            "dagger", "degree", "cent", "sterling", "section", "bullet", "paragraph", "germandbls", "registered", "copyright", "trademark", "acute", "dieresis", "", "AE", "Oslash",
            "", "plusminus", "", "", "yen", "mu", "", "", "", "", "", "ordfeminine", "ordmasculine", "", "ae", "oslash",
            "questiondown", "exclamdown", "logicalnot", "", "florin", "", "", "guillemotleft", "guillemotright", "ellipsis", "space", "Agrave", "Atilde", "Otilde", "OE", "oe",
            "endash", "emdash", "quotedblleft", "quotedblright", "quoteleft", "quoteright", "divide", "", "ydieresis", "Ydieresis", "fraction", "currency", "guilsinglleft", "guilsinglright", "fi", "fl",
            "daggerdbl", "periodcentered", "quotesinglbase", "quotedblbase", "perthousand", "Acircumflex", "Ecircumflex", "Aacute", "Edieresis", "Egrave", "Iacute", "Icircumflex", "Idieresis", "Igrave", "Oacute", "Ocircumflex",
            "", "Ograve", "Uacute", "Ucircumflex", "Ugrave", "dotlessi", "circumflex", "tilde", "macron", "breve", "dotaccent", "ring", "cedilla", "hungarumlaut", "ogonek", "caron",
        ];
        return [.. names, .. high.Select(name => name.Length == 0 ? null : name)];
    }
}
