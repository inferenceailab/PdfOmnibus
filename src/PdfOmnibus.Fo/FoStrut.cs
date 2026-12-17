using PdfOmnibus.Fonts;

namespace PdfOmnibus.Fo;

/// <summary>
/// Where the baseline goes in a line, as Antenna House Formatter places it: a box one em high centered in the line's
/// height, and the baseline in that box at whichever is lower of two positions, the typographic ascender and
/// descender centered in the box, or the Windows descent above its bottom.
/// </summary>
/// <remarks>
/// XSL 1.1 leaves the font's ascent and descent to the formatter (7.29.4, text-altitude and text-depth). This is what
/// Antenna House 7 does with its default baseline-mode, measured against it for Arial, Times New Roman, Courier New,
/// Verdana, Georgia, Tahoma, Segoe UI, Calibri and Consolas: the same to a thousandth of a point at 100 points.
/// </remarks>
internal static class FoStrut
{
    /// <summary>The baseline's distance below the top of a line <paramref name="lineHeight"/> high, in points.</summary>
    public static double Baseline(Font font, double size, double lineHeight)
    {
        double ascender = font.TypoAscender / 1000, descender = -font.TypoDescender / 1000, descent = font.WinDescent / 1000;
        double inBox = Math.Max((1 + ascender - descender) / 2, 1 - descent);
        return ((lineHeight - size) / 2) + (size * inBox);
    }
}
