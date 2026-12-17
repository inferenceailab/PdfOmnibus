using System.Text;

namespace PdfOmnibus.Fonts;

/// <summary>
/// Widths, heights and kerning of a standard font, from Adobe's Core 14 AFM files embedded in the
/// library (ISO 32000-1, 9.6.2.2). Use it to measure text before drawing it, for example to
/// right-align or center a line. Measuring works the same for embedded fonts: see <see cref="Font"/>.
/// </summary>
/// <remarks>
/// AFM files give no line gap. PdfOmnibus takes it from the font's bounding box: the gap that makes a
/// line as tall as the box, so the tallest and deepest glyphs of two lines never overlap.
/// Helvetica's box runs from −225 to 931, its ascender is 718 and its descender −207, so the line
/// gap is 1156 − 925 = 231 and a line of 10-point Helvetica is 11.56 points high.
/// </remarks>
/// <example><c>double width = StandardFontMetrics.For(StandardFont.Helvetica).MeasureText("Hello", 12); // 27.336</c></example>
public sealed class StandardFontMetrics : Font
{
    private static readonly Lazy<StandardFontMetrics>[] Cache =
        [.. Enum.GetValues<StandardFont>().Select(font => new Lazy<StandardFontMetrics>(() => Load(font)))];

    private readonly AfmFile _afm;

    private StandardFontMetrics(StandardFont font, AfmFile afm)
    {
        Font = font;
        _afm = afm;
    }

    /// <summary>The standard font these metrics belong to.</summary>
    public StandardFont Font { get; }

    /// <summary>The PostScript name, for example "Helvetica-Bold".</summary>
    public override string FontName => _afm.FontName;

    /// <inheritdoc/>
    public override double Ascender => _afm.Ascender;

    /// <inheritdoc/>
    public override double Descender => _afm.Descender;

    /// <summary>The bounding box's height minus ascender − descender, never negative.</summary>
    public override double LineGap => Math.Max(0, _afm.FontBBox.Top - _afm.FontBBox.Bottom - (_afm.Ascender - _afm.Descender));

    /// <inheritdoc/>
    public override double CapHeight => _afm.CapHeight;

    /// <inheritdoc/>
    public override double XHeight => _afm.XHeight;

    internal AfmFile Afm => _afm;

    private protected override string MissingCharacterAdvice => StandardFontEncoding.HasBuiltInEncoding(Font)
        ? ""
        : " Standard fonts show only the characters of WinAnsiEncoding; embed a TrueType font (PdfDocument.EmbedFont) for other scripts.";

    /// <summary>Metrics for a standard font. Loaded on first use, then shared.</summary>
    public static StandardFontMetrics For(StandardFont font)
    {
        int index = (int)font;
        if (index < 0 || index >= Cache.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(font), font, "Unknown standard font.");
        }

        return Cache[index].Value;
    }

    // A standard font's "glyph" is its one-byte code: character → code in the font's encoding.
    internal override bool TryGetGlyph(Rune character, out int glyph)
    {
        glyph = 0;
        if (!character.IsBmp || !StandardFontEncoding.TryEncode(Font, (char)character.Value, out byte code))
        {
            return false;
        }

        glyph = code;
        return true;
    }

    internal override double GlyphWidth(int glyph) => _afm.Widths[GlyphName(glyph)];

    internal override double GlyphKerning(int left, int right) =>
        _afm.Kerning.GetValueOrDefault((GlyphName(left), GlyphName(right)));

    // Code → glyph name, which keys the AFM's widths and kerning pairs.
    private string GlyphName(int code) => StandardFontEncoding.GlyphName(Font, (byte)code)
        ?? throw new ArgumentOutOfRangeException(nameof(code), code, $"Code {code} is not used in the {Font} font.");

    private static StandardFontMetrics Load(StandardFont font)
    {
        string resource = $"PdfOmnibus.Fonts.Afm.{StandardFonts.PostScriptName(font)}.afm";
        using Stream stream = typeof(StandardFontMetrics).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"The embedded font metrics {resource} are missing.");
        using var reader = new StreamReader(stream);
        return new StandardFontMetrics(font, AfmFile.Parse(reader));
    }
}
