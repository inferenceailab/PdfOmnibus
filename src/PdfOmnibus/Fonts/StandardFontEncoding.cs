namespace PdfOmnibus.Fonts;

/// <summary>
/// Turns text into the one-byte codes of a standard font (ISO 32000-1, 9.6.2.2, Annex D).
/// The Latin fonts are used with WinAnsiEncoding. Symbol and ZapfDingbats keep their own built-in
/// encodings (Annex D.5 and D.6): their font dictionaries have no /Encoding entry.
/// </summary>
/// <remarks>
/// For Symbol and ZapfDingbats, the code of each glyph comes from Adobe's AFM file, and which
/// Unicode character a glyph stands for comes from the Adobe Glyph List (SymbolicGlyphNames.txt):
/// "α" → glyph "alpha" → code 0x61 in Symbol; "✓" → glyph "a19" → code 0x33 in ZapfDingbats.
/// </remarks>
internal static class StandardFontEncoding
{
    private static readonly Lazy<SymbolicEncoding> Symbol = new(() => new SymbolicEncoding(StandardFont.Symbol));
    private static readonly Lazy<SymbolicEncoding> Dingbats = new(() => new SymbolicEncoding(StandardFont.ZapfDingbats));

    /// <summary>True for Symbol and ZapfDingbats, which use their built-in encoding instead of WinAnsiEncoding.</summary>
    public static bool HasBuiltInEncoding(StandardFont font) => font is StandardFont.Symbol or StandardFont.ZapfDingbats;

    public static bool TryEncode(StandardFont font, char c, out byte code) => font switch
    {
        StandardFont.Symbol => Symbol.Value.TryEncode(c, out code),
        StandardFont.ZapfDingbats => Dingbats.Value.TryEncode(c, out code),
        _ => WinAnsiEncoding.TryEncode(c, out code),
    };

    /// <summary>The glyph name for a code in this font, or null if the code is unused.</summary>
    public static string? GlyphName(StandardFont font, byte code) => font switch
    {
        StandardFont.Symbol => Symbol.Value.GlyphName(code),
        StandardFont.ZapfDingbats => Dingbats.Value.GlyphName(code),
        _ => WinAnsiEncoding.GlyphName(code),
    };

    /// <exception cref="ArgumentException">A character the font can't show.</exception>
    public static byte[] Encode(StandardFont font, string text)
    {
        if (!HasBuiltInEncoding(font))
        {
            return WinAnsiEncoding.Encode(text);
        }

        var codes = new byte[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            if (!TryEncode(font, text[i], out codes[i]))
            {
                throw new ArgumentException(
                    $"Character '{text[i]}' (U+{(int)text[i]:X4}) at index {i} is not in the {font} font.", nameof(text));
            }
        }

        return codes;
    }

    private sealed class SymbolicEncoding
    {
        private readonly Dictionary<char, byte> _codes = [];
        private readonly string?[] _names = new string?[256];

        public SymbolicEncoding(StandardFont font)
        {
            AfmFile afm = StandardFontMetrics.For(font).Afm;
            foreach (var (name, code) in afm.Codes)
            {
                _names[code] = name;
            }

            using Stream stream = typeof(StandardFontEncoding).Assembly.GetManifestResourceStream("PdfOmnibus.Fonts.SymbolicGlyphNames.txt")
                ?? throw new InvalidOperationException("The embedded glyph names for Symbol and ZapfDingbats are missing.");
            using var reader = new StreamReader(stream);
            string fontName = font.ToString();
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                // "Symbol 03B1 alpha": font, code point, glyph name
                string[] parts = line.Split(' ');
                if (parts.Length == 3 && parts[0] == fontName && afm.Codes.TryGetValue(parts[2], out byte code))
                {
                    _codes.TryAdd((char)Convert.ToInt32(parts[1], 16), code);
                }
            }
        }

        public bool TryEncode(char c, out byte code) => _codes.TryGetValue(c, out code);

        public string? GlyphName(byte code) => _names[code];
    }
}
