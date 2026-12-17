using System.Text;

namespace PdfOmnibus.Fonts;

/// <summary>
/// A font text can be set in: one of the 14 standard fonts (<see cref="StandardFontMetrics"/>) or an
/// embedded TrueType font (<see cref="PdfFont"/>). Both measure text the same way, so code that
/// wraps, aligns or spaces text works with either:
/// <code>
/// Font helvetica = StandardFont.Helvetica;             // a standard font converts to its metrics
/// Font noto = document.EmbedFont(fonts, "Noto Sans");  // an embedded font
/// foreach (Font font in new[] { helvetica, noto })
/// {
///     double width = font.MeasureText("Hello", 12);    // points
///     double leading = font.GetLineHeight(12);         // baseline to baseline, points
/// }
/// content.SetFont(noto, 12);                           // and draws with either
/// </code>
/// </summary>
/// <remarks>
/// <para>Metrics are in glyph space: 1000 units per em (ISO 32000-1, 9.2.4), whatever units the font
/// file uses. At font size <c>s</c>, a glyph 556 units wide advances the text <c>556 · s / 1000</c>
/// points. Methods that take a size return points.</para>
/// <code>
///            ┬ line gap: extra space the font asks for between lines
///            ┼ top of "d"
///            │ ascender (positive)
/// baseline ──┼──────────────────────
///            │ descender (negative)
///            ┴ bottom of "p"
/// line height (baseline to baseline) = ascender − descender + line gap
/// </code>
/// <para><see cref="MeasureText"/> without kerning matches what <see cref="Content.ContentBuilder.ShowText"/>
/// draws with the default text state: no character or word spacing, 100% horizontal scaling.
/// ShowText doesn't kern, so measure with <c>kerning: true</c> only for text you position yourself.</para>
/// <para>Only PdfOmnibus derives from this class: a content stream has to know how to encode text for
/// each kind of font.</para>
/// </remarks>
public abstract class Font
{
    private protected Font()
    {
    }

    /// <summary>The PostScript name, for example "Helvetica-Bold" or "NotoSans-Regular".</summary>
    public abstract string FontName { get; }

    /// <summary>Top of tall letters like "d" above the baseline, in glyph space units (positive).</summary>
    public abstract double Ascender { get; }

    /// <summary>Bottom of letters like "p", in glyph space units (negative: below the baseline).</summary>
    public abstract double Descender { get; }

    /// <summary>Extra space the font asks for between one line's descender and the next line's ascender, in glyph space units.</summary>
    public abstract double LineGap { get; }

    /// <summary>Height of capital letters like "H", in glyph space units.</summary>
    public abstract double CapHeight { get; }

    /// <summary>
    /// The typographic ascender a TrueType font's OS/2 table gives (sTypoAscender), in glyph space units; the ascender
    /// for fonts without one. Layout engines differ in which ascender they place lines by.
    /// </summary>
    public virtual double TypoAscender => Ascender;

    /// <summary>The typographic descender from the OS/2 table (sTypoDescender), negative; the descender without one.</summary>
    public virtual double TypoDescender => Descender;

    /// <summary>The Windows descent from the OS/2 table (usWinDescent), positive; minus the descender without one.</summary>
    public virtual double WinDescent => -Descender;

    /// <summary>
    /// Whether the font asks for its typographic ascender and descender to place lines by (USE_TYPO_METRICS, bit 7 of
    /// the OS/2 table's fsSelection), not the hhea table's <see cref="Ascender"/> and <see cref="Descender"/>.
    /// </summary>
    public virtual bool UseTypoMetrics => false;

    /// <summary>Height of lowercase letters like "x", in glyph space units.</summary>
    public abstract double XHeight { get; }

    /// <summary>A standard font as a <see cref="Font"/>: its metrics, loaded once and shared.</summary>
    public static implicit operator Font(StandardFont font) => StandardFontMetrics.For(font);

    /// <summary>Same as the implicit conversion: the metrics of a standard font.</summary>
    public static Font FromStandardFont(StandardFont font) => StandardFontMetrics.For(font);

    /// <summary>
    /// The distance from one baseline to the next for single-spaced text at <paramref name="size"/>
    /// points, in points: ascender − descender + line gap.
    /// </summary>
    public double GetLineHeight(double size) => (Ascender - Descender + LineGap) * size / 1000;

    /// <summary>True when the font has a glyph for every character of <paramref name="text"/>.</summary>
    public bool CanShow(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (Rune character in text.EnumerateRunes())
        {
            if (!TryGetWidth(character, out _))
            {
                return false;
            }
        }

        return true;
    }

#if NET
    /// <summary>The advance width of a character, in glyph space units.</summary>
    /// <exception cref="ArgumentException">The font has no glyph for the character.</exception>
    public double GetWidth(Rune character) => Width(character, nameof(character));
#endif

    /// <summary>The advance width of a character, given as its Unicode code point, in glyph space units.</summary>
    /// <remarks>Also in the netstandard2.0 build, which has no <c>Rune</c>.</remarks>
    /// <exception cref="ArgumentException">The font has no glyph for the character, or the code point isn't a Unicode scalar value.</exception>
    public double GetWidth(int codePoint) => Width(ToRune(codePoint, nameof(codePoint)), nameof(codePoint));

    /// <summary>The advance width of a character, in glyph space units.</summary>
    /// <exception cref="ArgumentException">The font has no glyph for the character, or it is half of a surrogate pair.</exception>
    public double GetWidth(char character) => Width(ToRune(character, nameof(character)), nameof(character));

    /// <summary>
    /// How much to move <paramref name="right"/> when it follows <paramref name="left"/>, in glyph space
    /// units: negative moves it closer. 0 when the font has no kerning pair for them. The characters are given as
    /// Unicode code points, which the netstandard2.0 build takes too; .NET 10 also takes a <c>Rune</c>.
    /// </summary>
    /// <remarks>
    /// Standard fonts kern by their AFM files' pairs. Embedded fonts kern as HarfBuzz kerns them: by the pair
    /// adjustments of the GPOS table's kern feature, or by the kern table when GPOS has no kern feature for Latin text.
    /// </remarks>
    /// <exception cref="ArgumentException">The font has no glyph for one of the characters.</exception>
    public double GetKerning(int left, int right) => CheckedKerning(ToRune(left, nameof(left)), ToRune(right, nameof(right)));

#if NET
    /// <inheritdoc cref="GetKerning(int, int)"/>
    public double GetKerning(Rune left, Rune right) => CheckedKerning(left, right);
#endif

    /// <inheritdoc cref="GetKerning(int, int)"/>
    public double GetKerning(char left, char right) => CheckedKerning(ToRune(left, nameof(left)), ToRune(right, nameof(right)));

    /// <summary>
    /// The width of <paramref name="text"/> at <paramref name="size"/> points, in points. With
    /// <paramref name="kerning"/> the font's kerning pairs are applied.
    /// </summary>
    /// <exception cref="ArgumentException">The font has no glyph for a character.</exception>
    public double MeasureText(string text, double size, bool kerning = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        double units = 0;
        int index = 0;
        Rune previous = default;
        foreach (Rune character in text.EnumerateRunes())
        {
            if (!TryGetWidth(character, out double width))
            {
                throw MissingCharacter(character, index, nameof(text));
            }

            units += width;
            if (kerning && index > 0)
            {
                units += Kerning(previous, character);
            }

            previous = character;
            index += character.Utf16SequenceLength;
        }

        return units * size / 1000;
    }

    /// <summary>
    /// The glyph for a character, or false when the font has none: the glyph ID in an embedded font's
    /// file, the one-byte code in a standard font (standard fonts are addressed by code).
    /// </summary>
    internal abstract bool TryGetGlyph(Rune character, out int glyph);

    /// <summary>A glyph's advance width in glyph space units: the width a PDF viewer moves by.</summary>
    internal abstract double GlyphWidth(int glyph);

    /// <summary>The kerning between two glyphs, in glyph space units; 0 for no pair.</summary>
    internal abstract double GlyphKerning(int left, int right);

    /// <summary>
    /// The kerning between two glyphs side by side, in glyph space units, the left one read second when
    /// <paramref name="rightToLeft"/>: a GPOS table lists such pairs in reading order.
    /// </summary>
    internal virtual double GlyphKerning(int left, int right, bool rightToLeft) => GlyphKerning(left, right);

    /// <summary>The advance width in glyph space units, or false when the font has no glyph for the character.</summary>
    internal bool TryGetWidth(Rune character, out double width)
    {
        bool found = TryGetGlyph(character, out int glyph);
        width = found ? GlyphWidth(glyph) : 0;
        return found;
    }

    /// <summary>The kerning in glyph space units between two characters the font has.</summary>
    internal double Kerning(Rune left, Rune right) =>
        TryGetGlyph(left, out int first) && TryGetGlyph(right, out int second) ? GlyphKerning(first, second) : 0;

    /// <summary>Advice appended to the "no glyph" message, starting with a space; empty for none.</summary>
    private protected virtual string MissingCharacterAdvice => "";

    internal ArgumentException MissingCharacter(Rune character, int? index, string parameter) => new(
        $"Font {FontName} has no glyph for '{character}' (U+{character.Value:X4}){(index is { } i ? $" at index {i}" : "")}.{MissingCharacterAdvice}",
        parameter);

    private double Width(Rune character, string parameter) =>
        TryGetWidth(character, out double width) ? width : throw MissingCharacter(character, null, parameter);

    private double CheckedKerning(Rune left, Rune right)
    {
        Width(left, nameof(left));
        Width(right, nameof(right));
        return Kerning(left, right);
    }

    private static Rune ToRune(int codePoint, string parameter) => Rune.TryCreate(codePoint, out Rune rune)
        ? rune
        : throw new ArgumentException($"U+{codePoint:X4} isn't a Unicode scalar value.", parameter);

    private static Rune ToRune(char character, string parameter) => Rune.TryCreate(character, out Rune rune)
        ? rune
        : throw new ArgumentException(
            $"U+{(int)character:X4} is half of a surrogate pair; pass the whole character as a Rune or in a string.", parameter);
}
