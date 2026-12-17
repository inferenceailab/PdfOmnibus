namespace PdfOmnibus.Content;

/// <summary>
/// Which areas of a path count as "inside" when filling or clipping (ISO 32000-1, 8.5.3.3).
/// The rules only differ for paths that overlap themselves, like a star or a ring.
/// </summary>
public enum FillRule
{
    /// <summary>
    /// Nonzero winding number: a point is inside if the path winds around it at least once.
    /// A ring drawn as two circles in the same direction is filled solid.
    /// </summary>
    NonZero,

    /// <summary>
    /// Even-odd: a point is inside if a ray from it crosses the path an odd number of times.
    /// A ring drawn as two circles has a hole, whatever their direction.
    /// </summary>
    EvenOdd,
}
