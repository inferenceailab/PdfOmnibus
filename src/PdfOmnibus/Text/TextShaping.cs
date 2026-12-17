using System.Text;
using PdfOmnibus.Fonts;

namespace PdfOmnibus.Text;

/// <summary>A glyph placed by an <see cref="ITextShaper"/>.</summary>
/// <param name="Glyph">
/// Which glyph: its ID in an embedded font's file, or its one-byte code in a standard font (standard
/// fonts are addressed by code, not by glyph ID).
/// </param>
/// <param name="Cluster">
/// The UTF-16 index of the first character the glyph stands for. Glyphs from the same characters share
/// it: a ligature "fi" has the index of the "f"; an accent placed on a letter has the letter's index.
/// </param>
/// <param name="Advance">How far the pen moves after this glyph, in glyph space units (1000 per em), kerning included.</param>
/// <param name="OffsetX">How far the glyph is drawn right of the pen, in glyph space units, without moving the pen.</param>
/// <param name="OffsetY">How far the glyph is drawn above the baseline, in glyph space units, for example a mark on a letter.</param>
public readonly record struct ShapedGlyph(int Glyph, int Cluster, double Advance, double OffsetX = 0, double OffsetY = 0);

/// <summary>
/// Turns text into positioned glyphs for a font: shaping. Simple scripts need one glyph per character
/// (<see cref="DefaultTextShaper"/>); others need ligatures, marks placed on letters and letters that
/// change shape with their neighbors, which a shaping engine like HarfBuzz finds in the font's tables.
/// </summary>
/// <remarks>
/// Layout (<see cref="TextBlock"/>) measures and draws through this interface, set in
/// <see cref="TextStyle.Shaper"/>, so the core library needs no native shaping engine.
/// </remarks>
public interface ITextShaper
{
    /// <summary>
    /// The glyphs for <c>text[start..(start + length)]</c>, in the order they are drawn, left to right
    /// (so right-to-left text comes back last character first); clusters are indexes into
    /// <paramref name="text"/>. The text around that range may be used as context.
    /// </summary>
    /// <exception cref="ArgumentException">The font has no glyph for a character.</exception>
    IReadOnlyList<ShapedGlyph> Shape(Font font, string text, int start, int length, ShapingOptions options);
}

/// <summary>How to shape a run of text.</summary>
/// <param name="Kerning">Apply the font's kerning.</param>
/// <param name="Direction">
/// The run's direction. Layout passes the one the bidirectional algorithm resolved; <see cref="TextDirection.Auto"/>
/// leaves it to the shaper (HarfBuzz guesses it from the script, the default shaper from the first letter).
/// </param>
public readonly record struct ShapingOptions(bool Kerning = false, TextDirection Direction = TextDirection.Auto);

/// <summary>
/// One glyph per character, from the font's character map (embedded fonts) or encoding (standard
/// fonts), with the font's own kerning pairs added to the advances. Enough for Latin, Greek, Cyrillic,
/// Hebrew and other scripts whose letters don't change shape.
/// </summary>
/// <remarks>
/// Right-to-left runs come back reversed, last character first, and a character with a mirror image
/// like "(" is drawn with the glyph of its mirror, ")", when the font has it (UAX #9, rule L4).
/// </remarks>
public sealed class DefaultTextShaper : ITextShaper
{
    /// <summary>The one shaper there needs to be: it keeps no state.</summary>
    public static DefaultTextShaper Instance { get; } = new();

    /// <inheritdoc/>
    public IReadOnlyList<ShapedGlyph> Shape(Font font, string text, int start, int length, ShapingOptions options)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start + length, text.Length, nameof(length));

        bool rightToLeft = options.Direction == TextDirection.RightToLeft
            || (options.Direction == TextDirection.Auto && BidiParagraph.FirstStrongIsRightToLeft(text, start, length));
        var glyphs = new List<ShapedGlyph>(length);
        int index = start, end = start + length;
        while (index < end)
        {
            Rune.DecodeFromUtf16(text.AsSpan(index, end - index), out Rune rune, out int consumed);
            if (!font.TryGetGlyph(rune, out int glyph))
            {
                if (IsInvisibleControl(rune.Value))
                {
                    index += consumed; // nothing to draw: the font needn't have a glyph for it
                    continue;
                }

                throw font.MissingCharacter(rune, index, nameof(text));
            }

            if (rightToLeft && BidiData.GetMirror(rune.Value) is int mirror && mirror != rune.Value
                && font.TryGetGlyph(new Rune(mirror), out int mirrored))
            {
                glyph = mirrored;
            }

            glyphs.Add(new ShapedGlyph(glyph, index, font.GlyphWidth(glyph)));
            index += consumed;
        }

        if (rightToLeft)
        {
            glyphs.Reverse(); // drawn from the right: the last character is leftmost
        }

        // Kerning pairs are glyphs side by side, left then right. Kerning moves the right one, so it is
        // part of the left one's advance. In right-to-left text GPOS lists a pair right glyph first, in
        // reading order, and gives the right glyph's placement and advance; moving the left one's
        // advance instead puts both glyphs where HarfBuzz does.
        if (options.Kerning)
        {
            for (int i = 0; i + 1 < glyphs.Count; i++)
            {
                glyphs[i] = glyphs[i] with { Advance = glyphs[i].Advance + font.GlyphKerning(glyphs[i].Glyph, glyphs[i + 1].Glyph, rightToLeft) };
            }
        }

        return glyphs;
    }

    // Direction controls (embeddings, overrides, isolates, the marks LRM, RLM and ALM) and boundary
    // neutrals like the zero width joiner and the soft hyphen: they shape and order text but show nothing.
    internal static bool IsInvisibleControl(int codePoint) =>
        codePoint is 0x200E or 0x200F or 0x061C
        || BidiData.GetClass(codePoint) is BidiClass.BN or BidiClass.LRE or BidiClass.LRO or BidiClass.RLE or BidiClass.RLO
            or BidiClass.PDF or BidiClass.LRI or BidiClass.RLI or BidiClass.FSI or BidiClass.PDI;
}
