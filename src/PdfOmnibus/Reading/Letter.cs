namespace PdfOmnibus.Reading;

/// <summary>
/// Four corners in user space: a box that turns and slants with its text. <see cref="Left"/>, <see cref="Bottom"/>,
/// <see cref="Right"/> and <see cref="Top"/> are the upright rectangle around it.
/// </summary>
public readonly record struct Quad((double X, double Y) BottomLeft, (double X, double Y) BottomRight, (double X, double Y) TopRight, (double X, double Y) TopLeft)
{
    /// <summary>The smallest x of the four corners.</summary>
    public double Left => Math.Min(Math.Min(BottomLeft.X, BottomRight.X), Math.Min(TopRight.X, TopLeft.X));

    /// <summary>The largest x of the four corners.</summary>
    public double Right => Math.Max(Math.Max(BottomLeft.X, BottomRight.X), Math.Max(TopRight.X, TopLeft.X));

    /// <summary>The smallest y of the four corners.</summary>
    public double Bottom => Math.Min(Math.Min(BottomLeft.Y, BottomRight.Y), Math.Min(TopRight.Y, TopLeft.Y));

    /// <summary>The largest y of the four corners.</summary>
    public double Top => Math.Max(Math.Max(BottomLeft.Y, BottomRight.Y), Math.Max(TopRight.Y, TopLeft.Y));
}

/// <summary>
/// A character on a page and where it is (ISO 32000-1, 9.4.4): what <see cref="PdfPage.GetLetters"/> gives, in the
/// order the content draws them, in user space.
/// </summary>
/// <param name="Text">The character, from the font's mappings; a ligature glyph gives several, a glyph the font doesn't map none.</param>
/// <param name="X">Where the glyph starts on the baseline (its origin), after any text rise.</param>
/// <param name="Y">See <paramref name="X"/>.</param>
/// <param name="Width">The glyph's width along the baseline, without character or word spacing.</param>
/// <param name="FontSize">The font size as drawn: the height of one em after every transformation.</param>
/// <param name="Angle">The baseline's direction in degrees, counterclockwise from the x axis: 0 for upright text, 90 for text running up.</param>
/// <param name="Box">The glyph's box: its width along the baseline, from the font's descent to its ascent.</param>
/// <param name="FontName">The font's /BaseFont.</param>
/// <param name="Color">The fill color it was drawn with.</param>
/// <param name="Mcid">The marked-content ID it is inside, which ties it to the structure of a tagged file.</param>
public sealed record Letter(string Text, double X, double Y, double Width, double FontSize, double Angle, Quad Box, string? FontName, PaintColor Color, int? Mcid)
{
    /// <summary>The letters of one string: each glyph's box from its rendering matrix (9.4.4).</summary>
    internal static IEnumerable<Letter> From(TextEvent text)
    {
        int? mcid = text.MarkedContent.LastOrDefault(m => m.Mcid is not null)?.Mcid;
        foreach (Glyph glyph in text.Glyphs)
        {
            Matrix m = glyph.RenderingMatrix;
            var origin = m.Transform(0, 0);
            var end = m.Transform(glyph.Width, 0);
            var box = new Quad(m.Transform(0, text.Descent), m.Transform(glyph.Width, text.Descent), m.Transform(glyph.Width, text.Ascent), m.Transform(0, text.Ascent));
            yield return new Letter(glyph.Text, origin.X, origin.Y, Math.Sqrt(Square(end.X - origin.X) + Square(end.Y - origin.Y)),
                Math.Sqrt(Square(m.C) + Square(m.D)), Math.Atan2(m.B, m.A) * 180 / Math.PI, box, text.BaseFont, text.FillColor, mcid);
        }
    }

    private static double Square(double value) => value * value;
}
