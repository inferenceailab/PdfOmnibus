using System.Xml.Linq;

namespace PdfOmnibus.Fo;

/// <summary>
/// An SVG file an fo:external-graphic names. One that gives its width and height is as large as that. One that doesn't
/// depends on the area it is in, so it is read for each size of it.
/// </summary>
/// <remarks>
/// Its width and height are then all of the area, as SVG 1.1 says (5.1.2) and Antenna House draws it: a viewBox is fitted
/// into the area, and without one the drawing is as large as its units make it, cut where the area ends. They may also be
/// percentages of the area. With only one of them and a viewBox, the other follows. <see cref="FoOptions.CssPositions"/>
/// sizes it as CSS does an image instead.
/// </remarks>
internal sealed class FoSvgFile(XElement root, string where, FoState state)
{
    private readonly Dictionary<(double Width, double Height), FoSvg> _drawings = [];

    /// <summary>The drawing in an area of this width and height, in points.</summary>
    public FoSvg In(double width, double height)
    {
        if (!_drawings.TryGetValue((width, height), out FoSvg? drawing))
        {
            _drawings[(width, height)] = drawing = FoSvg.Read(root, where, (width, height), state.Options.CssPositions);
            drawing.Prepare(state);
        }

        return drawing;
    }
}
