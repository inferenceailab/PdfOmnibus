using PdfOmnibus.Content;
using PdfOmnibus.Layout;

namespace PdfOmnibus.Fo;

/// <summary>
/// reference-orientation (XSL 1.1, 7.21.4) on block-containers: the container's content turned 0, 90, 180 or 270 degrees
/// counterclockwise against its parent's, as Antenna House turns it (measured with synthetic documents,
/// docs/research/xsl-fo-antenna-house.md).
/// </summary>
/// <remarks>
/// <para>The container is laid out as if upright, at its own width and height, then turned onto the page:</para>
/// <code>
/// 90    text runs up the page, its first line at the box's left; the box is its height wide and its width high
/// 180   text runs upside down, right to left, its first line at the box's bottom
/// 270   text runs down the page, its first line at the box's right (-90 is the same)
/// </code>
/// <para>Only block-containers turn: on a page master or a region it is refused by name.</para>
/// </remarks>
internal static class FoRotation
{
    /// <summary>
    /// The turn a block-container gives its content against its parent's, from its own reference-orientation: 0, 90,
    /// 180 or 270. The property is inherited, but only where it is given does it turn anything.
    /// </summary>
    /// <exception cref="FoException">Not a multiple of 90.</exception>
    public static int Of(FoElement element)
    {
        if (!element.IsSpecified("reference-orientation"))
        {
            return 0;
        }

        string value = element.Get("reference-orientation").Trim();
        return int.TryParse(value.EndsWith("deg", StringComparison.Ordinal) ? value[..^3] : value, out int degrees) && degrees % 90 == 0 && Math.Abs(degrees) <= 270
            ? ((degrees % 360) + 360) % 360
            : throw new FoException($"reference-orientation=\"{value}\" isn't 0, 90, 180 or 270, or one of them negative (at {element.Path}).");
    }

    /// <summary>Whether the turn is a quarter one way or the other, which swaps width and height on the page.</summary>
    public static bool Turns(int rotation) => rotation is 90 or 270;

    /// <summary>Refuses reference-orientation where PdfOmnibus doesn't turn content: page masters and regions.</summary>
    public static void Refuse(FoElement element)
    {
        if (Of(element) != 0)
        {
            throw new FoException($"reference-orientation on fo:{element.Name} is not formatted yet; only block-containers turn (at {element.Path}).");
        }
    }

    // Only the content turns, not the border and padding (XSL 1.1, 7.21.3): the left border is on the page's left. These
    // are the sides of the upright box that, turned, are on the page's sides.
    private static FoBox Upright(FoBox box, int rotation) => rotation switch
    {
        90 => box with
        {
            Top = box.Left,
            Right = box.Top,
            Bottom = box.Right,
            Left = box.Bottom,
            PaddingTop = box.PaddingLeft,
            PaddingRight = box.PaddingTop,
            PaddingBottom = box.PaddingRight,
            PaddingLeft = box.PaddingBottom,
        },
        180 => box with
        {
            Top = box.Bottom,
            Right = box.Left,
            Bottom = box.Top,
            Left = box.Right,
            PaddingTop = box.PaddingBottom,
            PaddingRight = box.PaddingLeft,
            PaddingBottom = box.PaddingTop,
            PaddingLeft = box.PaddingRight,
        },
        _ => box with
        {
            Top = box.Right,
            Right = box.Bottom,
            Bottom = box.Left,
            Left = box.Top,
            PaddingTop = box.PaddingRight,
            PaddingRight = box.PaddingBottom,
            PaddingBottom = box.PaddingLeft,
            PaddingLeft = box.PaddingTop,
        },
    };

    /// <summary>
    /// Draws a box as <see cref="FoContainer.DrawBox"/> does, turned: <paramref name="width"/> and
    /// <paramref name="height"/> are its content's, upright; the box it takes on the page has its top-left corner at
    /// the canvas's.
    /// </summary>
    public static void Draw(LayoutCanvas canvas, int rotation, FoBox box, LayoutElement content, double width, double height, string displayAlign, FoState state)
    {
        if (rotation == 0)
        {
            FoContainer.DrawBox(canvas, box, content, width, height, displayAlign, state);
            return;
        }

        box = Upright(box, rotation);

        // The upright box (its border box), and the box it takes on the page, whose bottom-left corner is (x0, y0).
        double frameWidth = box.Left.Width + box.PaddingLeft + width + box.PaddingRight + box.Right.Width;
        double frameHeight = box.Top.Width + box.PaddingTop + height + box.PaddingBottom + box.Bottom.Width;
        double pageHeight = Turns(rotation) ? frameWidth : frameHeight;
        double x0 = canvas.Left, y0 = canvas.Top - pageHeight;

        // The upright box is drawn with its top-left corner at (0, frameHeight); this maps it onto the page.
        (double a, double b, double c, double d, double e, double f) = rotation switch
        {
            90 => (0, 1, -1, 0, x0 + frameHeight, y0),
            180 => (-1, 0, 0, -1, x0 + frameWidth, y0 + frameHeight),
            _ => (0, -1, 1, 0, x0, y0 + frameWidth),
        };
        ContentBuilder? output = canvas.Content;
        output?.SaveState().Transform(a, b, c, d, e, f);
        FoContainer.DrawBox(LayoutCanvas.For(canvas.Page, 0, frameHeight, canvas.Context), box, content, width, height, displayAlign, state);
        output?.RestoreState();
    }
}
