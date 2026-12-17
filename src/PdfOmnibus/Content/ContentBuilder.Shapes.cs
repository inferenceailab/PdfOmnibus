namespace PdfOmnibus.Content;

/// <summary>
/// Shape helpers built from the path operators (ISO 32000-1, 8.5.2). Like <see cref="Rectangle"/>,
/// each one only adds a subpath, so you choose how to paint it:
/// <code>
/// content.Circle(100, 100, 50).Fill();
/// content.RoundedRectangle(50, 50, 200, 80, 12).FillAndStroke();
/// content.Ellipse(300, 200, 80, 40).Clip().EndPath();
/// </code>
/// Every shape is drawn counterclockwise, like <c>re</c>. That matters for the fill rule:
/// two circles in the same direction fill solid with <see cref="FillRule.NonZero"/>,
/// but leave a hole with <see cref="FillRule.EvenOdd"/>.
/// </summary>
public sealed partial class ContentBuilder
{
    /// <summary>
    /// How far along the tangents a cubic Bézier's control points sit to approximate a quarter circle:
    /// 4/3 · (√2 − 1). With it, the curve's midpoint lies exactly on the circle and the largest
    /// error anywhere is about 0.027% of the radius.
    /// </summary>
    public const double Kappa = 0.5522847498307936;

    /// <summary>A straight line from (x1, y1) to (x2, y2), as its own subpath: <c>m l</c>.</summary>
    public ContentBuilder Line(double x1, double y1, double x2, double y2)
    {
        Construct(nameof(Line), Level.Page | Level.Path, "m", x1, y1);
        return Construct(nameof(Line), Level.Path, "l", x2, y2);
    }

    /// <summary>A circle around (cx, cy), as four Bézier curves.</summary>
    public ContentBuilder Circle(double cx, double cy, double radius) =>
        AddEllipse(nameof(Circle), cx, cy, radius, radius);

    /// <summary>An ellipse around (cx, cy) with horizontal radius rx and vertical radius ry, as four Bézier curves.</summary>
    public ContentBuilder Ellipse(double cx, double cy, double rx, double ry) =>
        AddEllipse(nameof(Ellipse), cx, cy, rx, ry);

    /// <summary>
    /// A rectangle with quarter-circle corners of the given radius. Like <see cref="Rectangle"/>,
    /// (x, y) is a corner and negative sizes extend left or down. The radius is capped at half
    /// the shorter side; a radius of 0 gives a plain <c>re</c>.
    /// </summary>
    public ContentBuilder RoundedRectangle(double x, double y, double width, double height, double radius)
    {
        if (radius < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(radius), radius, "The corner radius can't be negative.");
        }

        // Normalize to the bottom-left corner and positive sizes, so the path always runs counterclockwise.
        double left = Math.Min(x, x + width);
        double bottom = Math.Min(y, y + height);
        double w = Math.Abs(width);
        double h = Math.Abs(height);
        double r = Math.Min(radius, Math.Min(w, h) / 2);
        if (r == 0)
        {
            return Construct(nameof(RoundedRectangle), Level.Page | Level.Path, "re", left, bottom, w, h);
        }

        double right = left + w;
        double top = bottom + h;
        double k = Kappa * r;
        const string Name = nameof(RoundedRectangle);

        Construct(Name, Level.Page | Level.Path, "m", left + r, bottom);
        Construct(Name, Level.Path, "l", right - r, bottom);
        Construct(Name, Level.Path, "c", right - r + k, bottom, right, bottom + r - k, right, bottom + r);
        Construct(Name, Level.Path, "l", right, top - r);
        Construct(Name, Level.Path, "c", right, top - r + k, right - r + k, top, right - r, top);
        Construct(Name, Level.Path, "l", left + r, top);
        Construct(Name, Level.Path, "c", left + r - k, top, left, top - r + k, left, top - r);
        Construct(Name, Level.Path, "l", left, bottom + r);
        Construct(Name, Level.Path, "c", left, bottom + r - k, left + r - k, bottom, left + r, bottom);
        return Construct(Name, Level.Path, "h");
    }

    // Starts at the rightmost point and runs counterclockwise: right, top, left, bottom, right.
    private ContentBuilder AddEllipse(string operation, double cx, double cy, double rx, double ry)
    {
        if (rx < 0 || ry < 0)
        {
            throw new ArgumentOutOfRangeException(rx < 0 ? nameof(rx) : nameof(ry), "Radii can't be negative.");
        }

        double kx = Kappa * rx;
        double ky = Kappa * ry;

        Construct(operation, Level.Page | Level.Path, "m", cx + rx, cy);
        Construct(operation, Level.Path, "c", cx + rx, cy + ky, cx + kx, cy + ry, cx, cy + ry);
        Construct(operation, Level.Path, "c", cx - kx, cy + ry, cx - rx, cy + ky, cx - rx, cy);
        Construct(operation, Level.Path, "c", cx - rx, cy - ky, cx - kx, cy - ry, cx, cy - ry);
        Construct(operation, Level.Path, "c", cx + kx, cy - ry, cx + rx, cy - ky, cx + rx, cy);
        return Construct(operation, Level.Path, "h");
    }
}
