using PdfOmnibus.Layout;

namespace PdfOmnibus.Fo;

/// <summary>
/// <c>overflow="condense"</c> with Antenna House's <c>axf:overflow-condense="font-stretch"</c> on a block-container with
/// a height: when its content is higher than it, the letters are squeezed until it fits. All of its text by the same
/// factor, and nothing else: not the images, nor the boxes of a height of their own.
/// </summary>
/// <remarks>
/// <para><b>How far,</b> as Antenna House does it: to one line, exactly as far as it takes. To more, from the width the
/// lines have for the width the text needs, then down by 1.05 until it fits with its words whole. Text that doesn't fit
/// even so, for lines higher than the box, is squeezed until each of its paragraphs is on one line.</para>
/// <para>Text that isn't wrapped is squeezed to the box's width, whatever its height.</para>
/// </remarks>
internal sealed class FoCondenser
{
    private const double Tolerance = 1e-6, Step = 1.05;
    private readonly Dictionary<FoParagraph, (double Height, Line[] Lines)> _paragraphs = new(ReferenceEqualityComparer.Instance);

    /// <summary>How wide letters are now, of their own width: 1 until something doesn't fit.</summary>
    public double Scale { get; private set; } = 1;

    /// <summary>Text between two line feeds: how wide it is, how wide the objects in it are, how high a line of it is, and the width there is.</summary>
    internal readonly record struct Line(double Text, double Objects, double Height, double Available, bool Wraps)
    {
        /// <summary>The scale at which it would fill this many lines, if words could be broken anywhere; at most 1.</summary>
        public double ScaleFor(int lines) => Text > 0 && (lines * Available) > Objects ? Math.Min(1, ((lines * Available) - Objects) / Text) : 1;

        /// <summary>How high it would then be.</summary>
        public double HeightAt(double scale) => Height * (Wraps && Available > 0 ? Math.Max(1, Math.Ceiling((((Text * scale) + Objects) / Available) - Tolerance)) : 1);
    }

    /// <summary>Says once what Antenna House can also condense and PdfOmnibus doesn't: <c>font-size</c>, <c>line-height</c> and others.</summary>
    public static void Check(FoElement container, FoState state)
    {
        if (container.Get("overflow") == "condense" && container.Get("axf:overflow-condense") is not ("font-stretch" or "auto" or "none" or "") and var how)
        {
            state.Warn($"axf:overflow-condense=\"{how}\" isn't applied, only font-stretch is: the text is drawn as it is.");
        }
    }

    /// <summary>A paragraph tells how high it is and what it needs, each time it is laid out at its own width.</summary>
    public void Note(FoParagraph paragraph, double height, Line[] lines) => _paragraphs[paragraph] = (height, lines);

    /// <summary>Measures the content, squeezed as far as it takes to fit the height.</summary>
    public SpacePlan Fit(LayoutElement content, Size space, double height)
    {
        SpacePlan plan = content.Measure(space);
        Line[] lines = [.. _paragraphs.Values.SelectMany(p => p.Lines)];
        double whole = lines.Select(line => line.ScaleFor(1)).Append(1).Min(); // each paragraph on one line
        double least = lines.Where(line => !line.Wraps).Select(line => line.ScaleFor(1)).Append(1).Min();
        if (whole >= 1 || (Height(plan) <= height + Tolerance && least >= 1))
        {
            return plan;
        }

        // What isn't text keeps its height. The text takes the widest letters that could do.
        double others = Height(plan) - _paragraphs.Values.Sum(p => p.Height);
        double scale = lines.SelectMany(line => Enumerable.Range(1, Most(line, height)).Select(line.ScaleFor)).Append(1)
            .Where(s => s <= least && others + lines.Sum(line => line.HeightAt(s)) <= height + Tolerance).Append(whole).Max();
        while (true)
        {
            Scale = Math.Max(scale, whole);
            plan = content.Measure(space);
            if (Scale <= whole || Height(plan) <= height + Tolerance)
            {
                return plan;
            }

            scale /= Step;
        }
    }

    // How many of these lines the height has room for, and one more.
    private static int Most(Line line, double height) => line.Height > 0 ? (int)Math.Min(height / line.Height, 10_000) + 1 : 1;

    private static double Height(SpacePlan plan) => plan.Draws ? plan.Height : 0;
}
