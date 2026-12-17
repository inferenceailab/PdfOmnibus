namespace PdfOmnibus;

/// <summary>Page size in points (1 point = 1/72 inch).</summary>
public readonly record struct PageSize(double Width, double Height)
{
    private const double PointsPerMillimeter = 72 / 25.4;

    /// <summary>ISO 216 A3: 297 by 420 millimetres.</summary>
    public static PageSize A3 => FromMillimeters(297, 420);

    /// <summary>ISO 216 A4: 210 by 297 millimetres.</summary>
    public static PageSize A4 => FromMillimeters(210, 297);

    /// <summary>ISO 216 A5: 148 by 210 millimetres.</summary>
    public static PageSize A5 => FromMillimeters(148, 210);

    /// <summary>US Letter: 8.5 by 11 inches.</summary>
    public static PageSize Letter => new(612, 792);

    /// <summary>US Legal: 8.5 by 14 inches.</summary>
    public static PageSize Legal => new(612, 1008);

    /// <summary>The same size with width and height swapped, if needed, so width is the longer side.</summary>
    public PageSize Landscape => Width >= Height ? this : new(Height, Width);

    /// <summary>A size given in millimetres, in points (72 to the inch).</summary>
    public static PageSize FromMillimeters(double width, double height) =>
        new(width * PointsPerMillimeter, height * PointsPerMillimeter);
}
