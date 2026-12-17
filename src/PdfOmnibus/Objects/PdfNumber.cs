namespace PdfOmnibus.Objects;

/// <summary>
/// Base class of the two numeric types, <see cref="PdfInteger"/> and <see cref="PdfReal"/> (ISO 32000-1, 7.3.3).
/// Where the spec says "number", either type may appear, so wrappers read numbers through this class.
/// </summary>
public abstract class PdfNumber : PdfObject
{
    /// <summary>The number's value as a double, whether it is an integer or a real.</summary>
    public abstract double ToDouble();
}
