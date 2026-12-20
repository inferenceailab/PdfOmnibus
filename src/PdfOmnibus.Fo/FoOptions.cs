namespace PdfOmnibus.Fo;

/// <summary>
/// What XSL-FO leaves to the formatter: the default font and size, the line height <c>normal</c> stands for, and the
/// widths of <c>thin</c>, <c>medium</c> and <c>thick</c> borders. The defaults are Antenna House Formatter's, so
/// documents written for it come out the same.
/// </summary>
public sealed record FoOptions
{
    /// <summary>The font family where a document names none. Default <c>serif</c>.</summary>
    public string FontFamily { get; init; } = "serif";

    /// <summary>The initial font size, which the keyword <c>medium</c> stands for, in points. Default 10.</summary>
    public double FontSize { get; init; } = 10;

    /// <summary>The line height <c>normal</c> stands for, the initial one, times the font size. Default 1.2.</summary>
    public double NormalLineHeight { get; init; } = 1.2;

    /// <summary>
    /// The pixels per inch of an image that doesn't give its own resolution, which sets its size. Default 96, Antenna
    /// House's <c>pxpi</c>.
    /// </summary>
    public double ImageResolution { get; init; } = 96;

    /// <summary>
    /// The folder relative image paths resolve against: <c>url(images/logo.png)</c>. Null, the default, for the
    /// current directory when the document is formatted, as Antenna House resolves them.
    /// </summary>
    public string? BaseDirectory { get; init; }

    /// <summary>
    /// Reads an image or PDF that an <c>external-graphic</c> names, given its absolute URL (a relative path resolved
    /// against <see cref="BaseDirectory"/> first), or returns null when there is none, which stops formatting. Null,
    /// the default, reads local files and refuses other URLs. Set it to read from elsewhere, or to <c>_ =&gt; null</c>
    /// to read no file at all when formatting documents you don't trust. data: URIs don't go through it.
    /// </summary>
    public Func<Uri, byte[]?>? LoadResource { get; init; }

    /// <summary>
    /// Whether colors are written as gray: 0.3 red + 0.59 green + 0.11 blue, as Antenna House's "all RGB to DeviceGray"
    /// (PdfRGBConversion 3) writes them; images too (<see cref="PdfOmnibus.Images.PdfImage.ToGrayscale"/>). Default false.
    /// CMYK becomes RGB first, each component (1 − ink) × (1 − black), as there too. Pages of other PDFs stay as they are.
    /// </summary>
    public bool Grayscale { get; init; }

    /// <summary>
    /// Whether text is kerned by the font's pairs, from its GPOS or kern table. Default true, as Antenna House's
    /// <c>pair-kerning</c>; <c>axf:kerning-mode="none"</c> or <c>"pair"</c> on a formatting object decides for its text.
    /// </summary>
    public bool Kerning { get; init; } = true;

    /// <summary>A <c>thin</c> border, in points. Default 1.</summary>
    public double ThinBorder { get; init; } = 1;

    /// <summary>A <c>medium</c> border, the initial width, in points. Default 3.</summary>
    public double MediumBorder { get; init; } = 3;

    /// <summary>A <c>thick</c> border, in points. Default 5.</summary>
    public double ThickBorder { get; init; } = 5;

    /// <summary>
    /// Whether block margins and spaces meet page and column breaks as CSS says (CSS Fragmentation 3, 5.2): kept at the
    /// flow's start and after a forced break, truncated at an unforced one, nested blocks' included; and adjoining ones
    /// collapse as CSS 2.1 collapses margins (8.3.1), the largest positive plus the most negative. Default false: as
    /// Antenna House places them, a margin kept at the top of a page, a space dropped, and the larger of two kept.
    /// </summary>
    public bool CssMargins { get; init; }

    /// <summary>
    /// Whether a table with collapsing borders holds half of its outer borders inside its box, as CSS 2.1 says
    /// (17.6.2): its grid starts half its widest outer border in from each edge. Default false: the grid's outer lines
    /// are the table's edges, its outer borders half outside, as Antenna House draws them.
    /// </summary>
    public bool CssTables { get; init; }

    /// <summary>
    /// Whether an absolutely positioned or fixed block-container without a width or height takes its content's (CSS 2.1,
    /// 10.3.7 and 10.6.4): as wide as its content wants, within the room it has, and as high as its content. Also whether
    /// an SVG file without a width and height is as wide as the room and as high as its viewBox then makes it (10.3.2 and
    /// 10.6.2). Default false: both reach the reference area's edges, as Antenna House makes them.
    /// </summary>
    public bool CssPositions { get; init; }

    /// <summary>
    /// What the generic font families are when a font resolver has them: serif, sans-serif, monospace, and others,
    /// each a family name. Null, the default: Times New Roman, Arial and Courier New, as Antenna House picks them on
    /// Windows. Without one in the resolvers, a generic family is a standard font.
    /// </summary>
    public IReadOnlyDictionary<string, string>? GenericFamilies { get; init; }
}
