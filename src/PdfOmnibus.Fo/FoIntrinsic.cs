using PdfOmnibus.Layout;

namespace PdfOmnibus.Fo;

/// <summary>
/// Content that can say how wide it is when nothing wraps it: its widest line, CSS's max-content width. An inline
/// container without a width shrinks to it (CSS 2.1, 10.3.9), up to the line's width.
/// </summary>
internal interface IFoIntrinsic
{
    /// <summary>The width in points, or null when the content can't say (a table, a list).</summary>
    double? MaxContentWidth();

    /// <summary>How narrow it can be: its widest word or graphic, CSS's min-content width; null when it can't say.</summary>
    double? MinContentWidth();
}

internal static class FoIntrinsic
{
    /// <summary>An element's max-content width; null when it can't say.</summary>
    public static double? Of(LayoutElement element) => element is IFoIntrinsic intrinsic ? intrinsic.MaxContentWidth() : null;

    /// <summary>An element's min-content width; null when it can't say.</summary>
    public static double? MinOf(LayoutElement element) => element is IFoIntrinsic intrinsic ? intrinsic.MinContentWidth() : null;

    /// <summary>The widest of some elements' max-content (or min-content) widths; null when one of them can't say.</summary>
    public static double? Widest(IEnumerable<LayoutElement> elements, bool min = false)
    {
        double widest = 0;
        foreach (LayoutElement element in elements)
        {
            if ((min ? MinOf(element) : Of(element)) is not { } width)
            {
                return null;
            }

            widest = Math.Max(widest, width);
        }

        return widest;
    }
}
