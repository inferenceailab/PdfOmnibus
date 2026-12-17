namespace PdfOmnibus.Fo;

/// <summary>
/// One of the three margin boxes along a side of a page (CSS Paged Media 3, 5.3.1): whether it is generated (its
/// content isn't none), the size its width or height gives its content (null for auto), its borders and padding along
/// the side, and its content's min- and max-content sizes.
/// </summary>
internal readonly record struct FoMarginBox(bool Generated, double? Size, double Insets, double Min, double Max);

/// <summary>
/// A row of margin boxes, which the HTML package lays out as a table of seven columns: a corner, A, the room between A
/// and B, B, the room between B and C, C, and the other corner. The formatter sizes the five between the corners on
/// each page from what A, B and C hold there (<see cref="FoMarginBoxes"/>).
/// </summary>
/// <param name="Generated">Whether A, B and C are generated.</param>
/// <param name="Sizes">The widths A, B and C give their content; null for auto.</param>
internal sealed record FoMarginRow(bool[] Generated, double?[] Sizes);

/// <summary>
/// The sizes of the three margin boxes along a side of a page, A, B and C (@top-left, @top-center and @top-right, or
/// the three down a side), as CSS Paged Media 3 resolves them (5.3.2) and WeasyPrint 70 lays them out.
/// </summary>
/// <remarks>
/// <para><b>Auto sizes (5.3.2.2):</b> without B, A and C share the side as their content asks: each its max-content
/// size and what is left in proportion to it; where that doesn't fit, its min-content size and what is left in
/// proportion to how much more it would take; and where even that doesn't fit, in proportion to its min-content size.
/// With B, B shares the side so with an imaginary box twice the wider of A and C, and A and C take half of what B
/// leaves each, so B stays centred. A box not generated is 0 wide.</para>
/// <para><b>As WeasyPrint has them:</b> a box's content size stays between its min- and max-content sizes, so a box is
/// no wider than its content even where what is left goes to it (layout/page.py, OrientedBox.outer). The side boxes'
/// heights aren't measured: their content counts as 0 to 10^6 points high.</para>
/// <para><b>Placing (5.3.2.4):</b> A at the side's start, B centred, C at its end. What overflows the side is taken
/// from the boxes, rather than drawing them over each other as WeasyPrint does.</para>
/// </remarks>
internal static class FoMarginBoxes
{
    /// <summary>The content size WeasyPrint gives a side box's height: its height isn't measured.</summary>
    public const double UnmeasuredHeight = 1e6;

    /// <summary>The boxes' outer sizes (borders and padding included; 0 for one not generated), along a side this long.</summary>
    public static (double A, double B, double C) Sizes(double available, FoMarginBox a, FoMarginBox b, FoMarginBox c)
    {
        Side boxA = new(a), boxB = new(b), boxC = new(c);
        if (!b.Generated)
        {
            if (boxA.Inner is null && boxC.Inner is null)
            {
                if (available > boxA.OuterMax + boxC.OuterMax)
                {
                    double space = available - boxA.OuterMax - boxC.OuterMax, factors = boxA.OuterMax + boxC.OuterMax;
                    boxA.Outer = boxA.Max + Share(space, boxA.OuterMax, factors);
                    boxC.Outer = boxC.Max + Share(space, boxC.OuterMax, factors);
                }
                else if (available > boxA.OuterMin + boxC.OuterMin)
                {
                    double space = available - boxA.OuterMin - boxC.OuterMin, factors = boxA.Max - boxA.Min + boxC.Max - boxC.Min;
                    boxA.Outer = boxA.Min + Share(space, boxA.Max - boxA.Min, factors);
                    boxC.Outer = boxC.Min + Share(space, boxC.Max - boxC.Min, factors);
                }
                else
                {
                    double space = available - boxA.OuterMin - boxC.OuterMin, factors = boxA.Min + boxC.Min;
                    boxA.Outer = boxA.Min + Share(space, boxA.Min, factors);
                    boxC.Outer = boxC.Min + Share(space, boxC.Min, factors);
                }
            }
            else if (boxA.Inner is null)
            {
                boxA.Outer = available - boxC.Outer;
            }
            else if (boxC.Inner is null)
            {
                boxC.Outer = available - boxA.Outer;
            }
        }
        else
        {
            if (boxB.Inner is null)
            {
                // B and an imaginary box AC, twice the wider of A and C (5.3.2.2, "If B is generated").
                double acMax = 2 * Math.Max(boxA.OuterMax, boxC.OuterMax);
                double acMin = 2 * Math.Max(boxA.OuterMin, boxC.OuterMin);
                if (available > boxB.OuterMax + acMax)
                {
                    boxB.Outer = boxB.Max + Share(available - boxB.OuterMax - acMax, boxB.OuterMax, boxB.OuterMax + acMax);
                }
                else if (available > boxB.OuterMin + acMin)
                {
                    double factor = boxB.Max - boxB.Min;
                    boxB.Outer = boxB.Min + Share(available - boxB.OuterMin - acMin, factor, factor + acMax - acMin);
                }
                else
                {
                    boxB.Outer = boxB.Min + Share(available - boxB.OuterMin - acMin, boxB.Min, boxB.Min + acMin);
                }
            }

            if (boxA.Inner is null)
            {
                boxA.Outer = (available - boxB.Outer) / 2;
            }

            if (boxC.Inner is null)
            {
                boxC.Outer = (available - boxB.Outer) / 2;
            }
        }

        return (boxA.Outer, boxB.Outer, boxC.Outer);
    }

    /// <summary>
    /// The side in five parts: A, the room between A and B, B, the room between B and C, and C; each box its outer size
    /// where it is placed (5.3.2.4).
    /// </summary>
    public static double[] Slots(double available, FoMarginBox a, FoMarginBox b, FoMarginBox c)
    {
        var (sizeA, sizeB, sizeC) = Sizes(available, a, b, c);
        if (!b.Generated)
        {
            double between = available - sizeA - sizeC;
            if (between < 0)
            {
                double scale = available / (sizeA + sizeC);
                return [sizeA * scale, 0, 0, 0, sizeC * scale];
            }

            return [sizeA, between, 0, 0, sizeC];
        }

        sizeB = Math.Min(sizeB, available);
        double start = (available - sizeB) / 2; // B centred
        sizeA = Math.Min(sizeA, start);
        sizeC = Math.Min(sizeC, start);
        return [sizeA, start - sizeA, sizeB, start - sizeC, sizeC];
    }

    // What of the space a box's factor takes; factors summing to 0 share nothing, as WeasyPrint has it.
    private static double Share(double space, double factor, double factors) => space * factor / (factors == 0 ? 1 : factors);

    // A box as WeasyPrint's OrientedBox: its content size (null for auto), set from an outer size within the content's
    // min- and max-content sizes. A box not generated has no size, borders or padding.
    private sealed class Side(FoMarginBox box)
    {
        public double? Inner { get; private set; } = box.Generated ? box.Size : 0;

        public double Insets { get; } = box.Generated ? box.Insets : 0;

        public double Min { get; } = box.Generated ? box.Min : 0;

        public double Max { get; } = box.Generated ? Math.Max(box.Min, box.Max) : 0;

        public double Outer
        {
            get => Insets + (Inner ?? 0);
            set => Inner = Math.Min(Math.Max(Min, value - Insets), Max);
        }

        public double OuterMin => Insets + (Inner ?? Min);

        public double OuterMax => Insets + (Inner ?? Max);
    }
}
