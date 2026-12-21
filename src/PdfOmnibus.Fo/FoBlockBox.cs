using PdfOmnibus.Content;
using PdfOmnibus.Layout;

namespace PdfOmnibus.Fo;

/// <summary>One side's border: its width (0 when its style is none or hidden), style and color.</summary>
internal readonly record struct FoBorderSide(double Width, string Style, Color Color);

/// <summary>An element's four borders as it says them, before neighbors are looked at.</summary>
internal sealed record FoSides(FoBorderSide Top, FoBorderSide Right, FoBorderSide Bottom, FoBorderSide Left)
{
    public static FoSides Of(FoElement element) => element.Style.Sides(element);

    internal static FoSides Compute(FoElement element) => new(Side(element, "top"), Side(element, "right"), Side(element, "bottom"), Side(element, "left"));

    private static FoBorderSide Side(FoElement element, string side) =>
        new(element.BorderWidth(side), element.Get($"border-{side}-style"), element.Color($"border-{side}-color") ?? Color.Black);
}

/// <summary>A block's box (XSL 1.1, 4.2.2): margins left and right, borders, padding, background, clipping, keeps.</summary>
internal sealed record FoBox(
    FoLength MarginLeft, FoLength MarginRight,
    double PaddingTop, double PaddingRight, double PaddingBottom, double PaddingLeft,
    FoBorderSide Top, FoBorderSide Right, FoBorderSide Bottom, FoBorderSide Left,
    Color? Background, bool Clip, bool Condense, bool KeepTogether)
{
    // A side's margin (5.3.2): set by a specified start-indent or end-indent, measured from the parent's content; else the
    // margin given; else, for a block or list block, the one that keeps its content where its parent's is, its border
    // and padding outside, as Antenna House places them.
    public static FoBox Of(FoElement element) => element.Style.Box(element);

    internal static FoBox Compute(FoElement element)
    {
        FoSides sides = FoSides.Of(element);
        return new FoBox(
            Margin(element, "start", "left"), Margin(element, "end", "right"),
            element.Points("padding-top"), element.Points("padding-right"), element.Points("padding-bottom"), element.Points("padding-left"),
            sides.Top, sides.Right, sides.Bottom, sides.Left,
            element.Color("background-color"), element.Get("overflow") is "hidden" or "scroll" or "error-if-overflow",
            element.Get("overflow") == "condense" && element.Get("axf:overflow-condense") == "font-stretch",
            FoContent.Keeps(element, "keep-together"));
    }

    private static FoLength Margin(FoElement element, string indent, string side) =>
        FoIndent.Margin(element, indent, side) is { } fromIndent ? new FoLength(fromIndent)
        : element.IsSpecified($"margin-{side}") || !FoIndent.Outward(element) ? element.Length($"margin-{side}") ?? FoLength.Zero
        : new FoLength(-(element.BorderWidth(side) + element.Points($"padding-{side}")));
}

/// <summary>
/// A block's box around its content: margins left and right, then borders, padding and background. Across a page break
/// the border and padding at the break are left out (their conditionality discard): the top ones only on the first
/// part, the bottom ones only on the last. With overflow hidden, the content is clipped to the padding box.
/// </summary>
internal sealed class FoBlockBox(LayoutElement content, FoBox box, FoState state) : LayoutElement, IFoIntrinsic
{
    private const double Tolerance = 1e-6;
    private bool _started, _done;

    /// <inheritdoc/>
    public double? MaxContentWidth() => FoIntrinsic.Of(content) is { } inner ? inner + Insets : null;

    /// <inheritdoc/>
    public double? MinContentWidth() => FoIntrinsic.MinOf(content) is { } inner ? inner + Insets : null;

    private double Insets => box.Left.Width + box.Right.Width + box.PaddingLeft + box.PaddingRight + box.MarginLeft.Resolve(0) + box.MarginRight.Resolve(0);

    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => [content];

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available)
    {
        bool atTop = state.AtAreaTop;
        try
        {
            return Plan(available).Plan;
        }
        finally
        {
            state.AtAreaTop = atTop;
        }
    }

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        bool atTop = state.AtAreaTop;
        try
        {
            DrawPart(canvas, available);
        }
        finally
        {
            state.AtAreaTop = atTop;
        }
    }

    private void DrawPart(LayoutCanvas canvas, Size available)
    {
        var (plan, inner, last) = Plan(available);
        if (!plan.Draws)
        {
            return;
        }

        bool first = !_started;
        double left = box.MarginLeft.Resolve(available.Width), right = box.MarginRight.Resolve(available.Width);
        double width = available.Width - left - right, x = canvas.Left + left;
        double top = first ? box.Top.Width : 0, bottom = last ? box.Bottom.Width : 0;

        // The padding box: inside the borders drawn on this part.
        double padX = x + box.Left.Width, padWidth = width - box.Left.Width - box.Right.Width;
        double padTop = canvas.Top - top, padHeight = plan.Height - top - bottom;
        ContentBuilder? output = canvas.Content;
        if (output is not null && box.Background is { } background)
        {
            output.SaveState().SetFillColor(background).Rectangle(padX, padTop - padHeight, padWidth, padHeight).Fill().RestoreState();
        }

        if (output is not null && box.Clip)
        {
            output.SaveStateAndClip(padX, padTop - padHeight, padWidth, padHeight);
        }

        content.Draw(canvas.Offset(left + box.Left.Width + box.PaddingLeft, top + (first ? box.PaddingTop : 0)), inner);
        if (output is not null && box.Clip)
        {
            output.RestoreState();
        }

        if (output is not null)
        {
            FoBorders.Draw(output, x, canvas.Top, width, plan.Height, box, first, last);
        }

        _started = true;
        _done = last;
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        _started = _done = false;
    }

    // What fits, the space the content gets, and whether this part is the last.
    private (SpacePlan Plan, Size Inner, bool Last) Plan(Size available)
    {
        if (_done)
        {
            return (SpacePlan.Empty, default, true);
        }

        double left = box.MarginLeft.Resolve(available.Width), right = box.MarginRight.Resolve(available.Width);
        double innerWidth = Math.Max(0, available.Width - left - right - box.Left.Width - box.Right.Width - box.PaddingLeft - box.PaddingRight);
        double top = _started ? 0 : box.Top.Width + box.PaddingTop, bottom = box.Bottom.Width + box.PaddingBottom;
        double height = available.Height;
        if (top > 0)
        {
            state.AtAreaTop = false; // the border or padding stands between the content's margins and a break above
        }

        // All the rest, with the border and padding after it.
        if (height - top - bottom >= -Tolerance)
        {
            var whole = new Size(innerWidth, Math.Max(0, height - top - bottom));
            SpacePlan plan = content.Measure(whole);
            if (plan.Kind is SpacePlanKind.FullRender or SpacePlanKind.Empty)
            {
                return (SpacePlan.Full(available.Width, top + plan.Height + bottom), whole, true);
            }

            if (box.KeepTogether && !state.Relaxed && !_started)
            {
                return (SpacePlan.Wrap, default, false);
            }

            // A part, with no border or padding at the break.
            var part = new Size(innerWidth, Math.Max(0, height - top));
            SpacePlan partial = content.Measure(part);
            if (partial.Kind == SpacePlanKind.PartialRender)
            {
                return (SpacePlan.Partial(available.Width, top + partial.Height), part, false);
            }

            // The rest fits only without the border and padding after it: break earlier, as the smaller space says.
            if (partial.Kind == SpacePlanKind.FullRender && plan.Kind == SpacePlanKind.PartialRender)
            {
                return (SpacePlan.Partial(available.Width, top + plan.Height), whole, false);
            }
        }

        return (SpacePlan.Wrap, default, false);
    }
}

/// <summary>Borders and rules in their styles: solid, dashed, dotted and double; the others as solid.</summary>
internal static class FoBorders
{
    /// <summary>The borders of a box whose border edge has its top-left corner at (x, top): the top and bottom ones only if asked.</summary>
    public static void Draw(ContentBuilder output, double x, double top, double width, double height, FoBox box, bool drawTop, bool drawBottom)
    {
        double bottom = top - height;
        if (drawTop && box.Top.Width > 0)
        {
            Segment(output, x, top - (box.Top.Width / 2), x + width, top - (box.Top.Width / 2), box.Top);
        }

        if (drawBottom && box.Bottom.Width > 0)
        {
            Segment(output, x, bottom + (box.Bottom.Width / 2), x + width, bottom + (box.Bottom.Width / 2), box.Bottom);
        }

        if (box.Left.Width > 0)
        {
            Segment(output, x + (box.Left.Width / 2), top, x + (box.Left.Width / 2), bottom, box.Left);
        }

        if (box.Right.Width > 0)
        {
            Segment(output, x + width - (box.Right.Width / 2), top, x + width - (box.Right.Width / 2), bottom, box.Right);
        }
    }

    /// <summary>A horizontal rule from (x, y) to the right, its bottom edge on y.</summary>
    public static void Line(ContentBuilder output, double x, double y, double length, double thickness, string style, Color color)
    {
        if (length > 0 && thickness > 0 && style is not ("none" or "hidden"))
        {
            Segment(output, x, y + (thickness / 2), x + length, y + (thickness / 2), new FoBorderSide(thickness, style, color));
        }
    }

    /// <summary>A border along its center line, horizontal or vertical.</summary>
    public static void Segment(ContentBuilder output, double x1, double y1, double x2, double y2, FoBorderSide side)
    {
        double w = side.Width;
        output.SaveState().SetStrokeColor(side.Color);
        switch (side.Style)
        {
            case "double":
                // Two lines a third of the width each, with a third between them.
                bool horizontal = y1 == y2;
                double dx = horizontal ? 0 : w / 3, dy = horizontal ? w / 3 : 0;
                output.SetLineWidth(w / 3)
                    .MoveTo(x1 - dx, y1 - dy).LineTo(x2 - dx, y2 - dy)
                    .MoveTo(x1 + dx, y1 + dy).LineTo(x2 + dx, y2 + dy).Stroke();
                break;
            case "dotted":
                output.SetLineWidth(w).SetLineCap(LineCap.Round).SetLineDash([0, 2 * w], w / 2).MoveTo(x1, y1).LineTo(x2, y2).Stroke();
                break;
            case "dashed":
                output.SetLineWidth(w).SetLineDash([3 * w, 3 * w]).MoveTo(x1, y1).LineTo(x2, y2).Stroke();
                break;
            default:
                output.SetLineWidth(w).MoveTo(x1, y1).LineTo(x2, y2).Stroke();
                break;
        }

        output.RestoreState();
    }
}
