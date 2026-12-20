using System.Xml;
using System.Xml.Linq;
using PdfOmnibus.Content;

namespace PdfOmnibus.Fo;

/// <summary>
/// An SVG file to draw on a page, without XSL-FO around it:
/// <code>
/// SvgDrawing chart = SvgDrawing.Load("chart.svg");
/// PdfPage page = pdf.AddPage(new PageSize(chart.Width, chart.Height));
/// chart.Draw(page.Content, new FoFontSelector(pdf, new SystemFontResolver()), 0, 0);
/// </code>
/// </summary>
/// <remarks>
/// <para>It draws the part of SVG 1.1 that fo:instream-foreign-object draws: shapes, text, embedded images, nested svg
/// elements, use and symbol, clip paths and fill patterns. Anything else is refused by name, so a drawing never comes
/// out with a part silently missing.</para>
/// <para>A drawing can be drawn any number of times, on any document. Use one <see cref="FoFontSelector"/> per document:
/// it embeds each font once.</para>
/// </remarks>
public sealed class SvgDrawing
{
    private readonly FoSvg _svg;

    private SvgDrawing(FoSvg svg) => _svg = svg;

    /// <summary>The drawing's width in points, from the svg element's width or its viewBox.</summary>
    public double Width => _svg.Width;

    /// <summary>The drawing's height in points.</summary>
    public double Height => _svg.Height;

    /// <summary>Reads an SVG file.</summary>
    /// <exception cref="FoException">Not SVG PdfOmnibus can draw.</exception>
    public static SvgDrawing Load(string path)
    {
        using FileStream file = File.OpenRead(path);
        return Load(file);
    }

    /// <summary>Reads SVG from a stream. A document type is skipped, and nothing outside the file is read.</summary>
    /// <exception cref="FoException">Not SVG PdfOmnibus can draw.</exception>
    public static SvgDrawing Load(Stream svg)
    {
        ArgumentNullException.ThrowIfNull(svg);
        return Load(Parse(svg));
    }

    /// <summary>The root element of an SVG file. A document type is skipped, and nothing outside the file is read.</summary>
    internal static XElement Parse(Stream svg)
    {
        using var reader = XmlReader.Create(svg, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        return XDocument.Load(reader).Root!;
    }

    /// <summary>
    /// Reads an svg element already in memory. Load it with its white space (<see cref="LoadOptions.PreserveWhitespace"/>):
    /// a space between two tspan elements is part of the text.
    /// </summary>
    /// <exception cref="FoException">Not SVG PdfOmnibus can draw.</exception>
    public static SvgDrawing Load(XElement svg)
    {
        ArgumentNullException.ThrowIfNull(svg);
        return FoSvg.IsSvg(svg) ? new SvgDrawing(FoSvg.Read(svg, "")) : throw new FoException($"The document is {svg.Name}, not svg.");
    }

    /// <summary>Draws at its own size, its bottom-left corner at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public void Draw(ContentBuilder output, FoFontSelector fonts, double x, double y) => Draw(output, fonts, x, y, Width, Height);

    /// <summary>
    /// Draws scaled into a box whose bottom-left corner is (<paramref name="x"/>, <paramref name="y"/>), as the svg's
    /// preserveAspectRatio says: whole and centered unless it says otherwise. Without a viewBox it is stretched over the box.
    /// </summary>
    /// <param name="output">A page's content.</param>
    /// <param name="fonts">The fonts for its text, embedded in the page's document.</param>
    /// <param name="x">The box's left edge, in points.</param>
    /// <param name="y">The box's bottom edge.</param>
    /// <param name="width">The box's width.</param>
    /// <param name="height">The box's height.</param>
    public void Draw(ContentBuilder output, FoFontSelector fonts, double x, double y, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(fonts);
        _svg.Draw(output, x, y, width, height, fonts);
    }
}
