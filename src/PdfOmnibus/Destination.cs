using PdfOmnibus.Objects;

namespace PdfOmnibus;

/// <summary>
/// A place in the document a link or bookmark goes to (ISO 32000-1, 12.3.2): a page and how the
/// viewer shows it, or the name of a destination the document defines.
/// <code>
/// Destination.Fit(page)                    // the whole page
/// Destination.At(page, left: 0, top: 500)  // scrolled to that point, zoom unchanged
/// Destination.Named("chapter-2")           // see PdfDocument.SetNamedDestination
/// </code>
/// </summary>
/// <remarks>
/// An explicit destination is an array, <c>[page /XYZ left top zoom]</c> (12.3.2.2, Table 151); a named
/// one is a string the document's name tree maps to such an array (12.3.2.3), so the target can move
/// without changing the links. The wrapper holds the PDF object, which is the only copy.
/// </remarks>
public sealed class Destination
{
    private Destination(PdfObject value, PdfDocument? document)
    {
        Value = value;
        Document = document;
    }

    /// <summary>The PDF object: an array for an explicit destination, a string for a named one.</summary>
    public PdfObject Value { get; }

    /// <summary>The document the page belongs to; null for a named destination.</summary>
    internal PdfDocument? Document { get; }

    /// <summary><c>[page /Fit]</c>: the whole page, as large as fits the window.</summary>
    public static Destination Fit(PdfPage page) => Explicit(page, "Fit");

    /// <summary>
    /// <c>[page /XYZ left top zoom]</c>: the point (<paramref name="left"/>, <paramref name="top"/>) at the
    /// window's top-left corner, at <paramref name="zoom"/> (1 = 100%). A null value keeps what the viewer
    /// shows now; <c>At(page)</c> goes to the page without scrolling sideways or zooming.
    /// </summary>
    public static Destination At(PdfPage page, double? left = null, double? top = null, double? zoom = null) =>
        Explicit(page, "XYZ", left, top, zoom);

    /// <summary><c>[page /FitH top]</c>: the page's width fills the window, with <paramref name="top"/> at the top.</summary>
    public static Destination FitWidth(PdfPage page, double? top = null) => Explicit(page, "FitH", top);

    /// <summary><c>[page /FitR left bottom right top]</c>: the rectangle fills the window.</summary>
    public static Destination FitRectangle(PdfPage page, double left, double bottom, double right, double top) =>
        Explicit(page, "FitR", left, bottom, right, top);

    /// <summary>Wraps a destination object read back from the document: an array or a name string.</summary>
    internal static Destination FromValue(PdfObject value, PdfDocument? document) => new(value, value is PdfArray ? document : null);

    /// <summary>A destination the document names with <see cref="PdfDocument.SetNamedDestination"/>.</summary>
    public static Destination Named(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return new Destination(PdfString.FromText(name), null);
    }

    private static Destination Explicit(PdfPage page, string fit, params double?[] values)
    {
        ArgumentNullException.ThrowIfNull(page);
        return new Destination(Array(page.Reference, fit, values), page.Document);
    }

    /// <summary>
    /// <c>[page /fit values...]</c>, a null value written as null. The page is a reference here, a page index in a
    /// destination in another file (12.3.2.2).
    /// </summary>
    internal static PdfArray Array(PdfObject page, string fit, params double?[] values)
    {
        if (fit == "XYZ" && values[2] is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(values), values[2], "Zoom must be positive; 1 is 100%.");
        }

        var array = new PdfArray(page, new PdfName(fit));
        foreach (double? value in values)
        {
            array.Add(value is { } number ? new PdfReal(number) : PdfNull.Instance);
        }

        return array;
    }
}
