using PdfOmnibus.Images;

namespace PdfOmnibus.Content;

/// <summary>
/// Image placement (ISO 32000-1, 8.8 and 8.9.4). An image is always painted into the unit square
/// from (0, 0) to (1, 1) of the current coordinate system, so <c>cm</c> stretches that square
/// to the size and position wanted, and <c>q</c>/<c>Q</c> undo the stretch afterwards:
/// <code>
/// q                     save
/// 200 0 0 100 50 600 cm unit square → 200 x 100 points at (50, 600)
/// /Im1 Do               paint the image XObject named /Im1 in the page's resources
/// Q                     restore
/// </code>
/// </summary>
public sealed partial class ContentBuilder
{
    /// <summary>
    /// Draws an image stretched over the rectangle at (x, y) with the given size in points.
    /// A negative width or height mirrors the image. Any transform already in effect (rotation,
    /// scaling) applies to the image too.
    /// </summary>
    public ContentBuilder DrawImage(PdfImage image, double x, double y, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (width == 0 || height == 0)
        {
            throw new ArgumentOutOfRangeException(
                width == 0 ? nameof(width) : nameof(height), "An image needs a non-zero width and height.");
        }

        // Do is only allowed at page level (8.2, Figure 9), and SaveState below checks the same.
        Require(nameof(DrawImage), Level.Page);
        SaveState();
        WriteOperator("cm", width, 0, 0, height, x, y);
        _resources.Image(image).WriteTo(_output);
        _output.Write(" Do\n");
        return RestoreState();
    }
}
