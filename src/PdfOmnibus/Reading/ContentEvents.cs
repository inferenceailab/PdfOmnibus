using PdfOmnibus.Objects;

namespace PdfOmnibus.Reading;

/// <summary>
/// What <see cref="PdfPage.ReadContent"/> reports as it runs a page's content stream (ISO 32000-1, 8 and 9): the
/// text shown, the paths painted, the images drawn, form XObjects included. Implement the ones you need; the
/// others do nothing.
/// </summary>
/// <remarks>Coordinates are in the page's default user space, which <c>/MediaBox</c> may not start at 0,0; /Rotate isn't applied.</remarks>
public interface IContentListener
{
    // .NET Framework can't run default interface members: in the netstandard2.0 build a listener implements all three.
#if NET
    /// <summary>A string shown by Tj, ', " or one element of TJ, glyph by glyph.</summary>
    void ShowText(TextEvent text)
    {
    }

    /// <summary>A path stroked, filled or used to clip.</summary>
    void PaintPath(PathEvent path)
    {
    }

    /// <summary>An image drawn, as an XObject (Do) or inline (BI ... EI).</summary>
    void DrawImage(ImageEvent image)
    {
    }
#else
    /// <summary>A string shown by Tj, ', " or one element of TJ, glyph by glyph.</summary>
    void ShowText(TextEvent text);

    /// <summary>A path stroked, filled or used to clip.</summary>
    void PaintPath(PathEvent path);

    /// <summary>An image drawn, as an XObject (Do) or inline (BI ... EI).</summary>
    void DrawImage(ImageEvent image);
#endif
}

/// <summary>One glyph of a string: its character code and text, how far it advances, and where it is drawn.</summary>
/// <param name="Code">The character code, one or more bytes as the font defines them.</param>
/// <param name="Bytes">The code's bytes in the string.</param>
/// <param name="Text">
/// What the glyph stands for (9.10): from the font's ToUnicode map, or its encoding's glyph names. Usually one
/// character; a ligature such as "ffi" is several; empty when the font doesn't say.
/// </param>
/// <param name="Width">The glyph's width in text space for a font size of 1 (its /Widths entry / 1000).</param>
/// <param name="Advance">
/// How far the text position moves (9.4.4): along the baseline, the width at the font size with character and word
/// spacing and horizontal scaling; in vertical writing, down the line (negative), the vertical width with the spacing.
/// </param>
/// <param name="RenderingMatrix">
/// Text space at this glyph to user space (9.4.2): its origin is <c>RenderingMatrix.Transform(0, 0)</c>, the
/// baseline runs along (1, 0), and 1 unit is the font size.
/// </param>
public readonly record struct Glyph(int Code, byte[] Bytes, string Text, double Width, double Advance, Matrix RenderingMatrix);

/// <summary>A color as the content set it: its color space's name and components (8.6).</summary>
public readonly record struct PaintColor(string Space, IReadOnlyList<double> Components)
{
    /// <summary>Black in DeviceGray, the color a page starts with.</summary>
    public static PaintColor Black { get; } = new("DeviceGray", [0]);
}

/// <summary>A marked-content sequence the event is inside (14.6): its tag, and its MCID when it has one, which tagged files tie to their structure.</summary>
public sealed record MarkedContent(string Tag, int? Mcid, PdfDictionary? Properties);

/// <summary>A string shown, with the text state it was shown in.</summary>
public sealed record TextEvent(
    IReadOnlyList<Glyph> Glyphs,
    string FontResource,
    PdfDictionary? Font,
    double FontSize,
    double CharacterSpacing,
    double WordSpacing,
    double HorizontalScaling,
    double Rise,
    int RenderingMode,
    Matrix TextMatrix,
    Matrix Ctm,
    PaintColor FillColor,
    IReadOnlyList<MarkedContent> MarkedContent)
{
    /// <summary>The font's /BaseFont, such as Helvetica or ABCDEF+NotoSans-Regular.</summary>
    public string? BaseFont => (Font?["BaseFont"] as PdfName)?.Value;

    /// <summary>The string's text: its glyphs' text, in the order they were shown.</summary>
    public string Text => string.Concat(Glyphs.Select(glyph => glyph.Text));

    /// <summary>How far the font's glyphs rise above the baseline, in text space for a font size of 1.</summary>
    public double Ascent { get; init; } = 0.8;

    /// <summary>How far they reach below it, negative, in text space for a font size of 1.</summary>
    public double Descent { get; init; } = -0.2;

    /// <summary>Whether the font writes top to bottom (9.7.4.3): each glyph's <see cref="Glyph.Advance"/> is then down the line.</summary>
    public bool Vertical { get; init; }
}

/// <summary>How a path segment goes on: to a point, along a curve, or back to where the subpath started.</summary>
public enum PathSegmentKind
{
    /// <summary>Starts a subpath (<c>m</c>).</summary>
    MoveTo,
    /// <summary>A straight line (<c>l</c>).</summary>
    LineTo,
    /// <summary>A cubic Bézier curve (<c>c</c>, <c>v</c>, <c>y</c>).</summary>
    CurveTo,
    /// <summary>Closes the subpath (<c>h</c>).</summary>
    Close,
}

/// <summary>One segment of a path, its points in user space: one for MoveTo and LineTo, three for CurveTo (two control points, then the end), none for Close.</summary>
public sealed record PathSegment(PathSegmentKind Kind, IReadOnlyList<(double X, double Y)> Points);

/// <summary>A path painted (8.5.3): stroked, filled (with the nonzero or even-odd rule), and/or used to clip what follows.</summary>
public sealed record PathEvent(
    IReadOnlyList<PathSegment> Segments,
    bool Stroke,
    bool Fill,
    bool EvenOdd,
    bool Clip,
    double LineWidth,
    Matrix Ctm,
    PaintColor FillColor,
    PaintColor StrokeColor,
    IReadOnlyList<MarkedContent> MarkedContent);

/// <summary>
/// An image drawn (8.9): <see cref="Ctm"/> maps the unit square onto the page, so its corners are where the image
/// goes. An XObject image has <see cref="XObject"/>; an inline one <see cref="InlineDictionary"/> and <see cref="InlineData"/>.
/// </summary>
public sealed record ImageEvent(
    Matrix Ctm,
    string? Name,
    PdfStream? XObject,
    PdfDictionary? InlineDictionary,
    byte[]? InlineData,
    IReadOnlyList<MarkedContent> MarkedContent);
