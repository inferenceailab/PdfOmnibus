using PdfOmnibus.Layout;

namespace PdfOmnibus.Fo;

/// <summary>
/// An fo:list-item (XSL 1.1, 6.8.3): its label and its body side by side, each where its indents put it, the item as
/// high as the taller. The usual stylesheet gives the label end-indent="label-end()" and the body
/// start-indent="body-start()": the label then ends provisional-label-separation before the body, which starts
/// provisional-distance-between-starts after the list's start (7.30.12, 7.30.13). Without them, both span the list,
/// as Antenna House overlaps them. Across a page break, the item goes on where label and body do: the body usually
/// longer, the label on the first part.
/// </summary>
internal sealed class FoListItem(FoElement list, FoElement item, LayoutElement label, LayoutElement body, FoState state) : LayoutElement
{
    private bool _started; // part of the item is drawn: keep-together no longer holds it back
    private readonly FoElement _label = item.ElementsNamed("list-item-label").First(), _body = item.ElementsNamed("list-item-body").First();

    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => [label, body];

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available)
    {
        var (_, labelWidth, _, bodyWidth) = Columns(available.Width);
        SpacePlan labelPlan = label.Measure(new Size(labelWidth, available.Height));
        SpacePlan bodyPlan = body.Measure(new Size(bodyWidth, available.Height));
        if (labelPlan.Kind == SpacePlanKind.Wrap || bodyPlan.Kind == SpacePlanKind.Wrap)
        {
            return SpacePlan.Wrap;
        }

        if (!labelPlan.Draws && !bodyPlan.Draws)
        {
            return SpacePlan.Empty;
        }

        double height = Math.Max(labelPlan.Height, bodyPlan.Height);
        bool partial = labelPlan.Kind == SpacePlanKind.PartialRender || bodyPlan.Kind == SpacePlanKind.PartialRender;
        if (partial && !_started && !state.Relaxed && FoContent.Keeps(item, "keep-together"))
        {
            return SpacePlan.Wrap; // kept together: the whole item to the next page
        }

        return partial ? SpacePlan.Partial(available.Width, height) : SpacePlan.Full(available.Width, height);
    }

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        var (labelX, labelWidth, bodyX, bodyWidth) = Columns(available.Width);
        var labelSpace = new Size(labelWidth, available.Height);
        var bodySpace = new Size(bodyWidth, available.Height);
        if (label.Measure(labelSpace).Draws)
        {
            label.Draw(canvas.Offset(labelX, 0), labelSpace);
        }

        if (body.Measure(bodySpace).Draws)
        {
            body.Draw(canvas.Offset(bodyX, 0), bodySpace);
        }

        _started = true;
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        _started = false;
    }

    // Where the label and the body go across the list's content, which is `width` wide and starts at the list's
    // start-indent: each side from its indents, measured from the reference area as the list's are.
    private (double LabelX, double LabelWidth, double BodyX, double BodyWidth) Columns(double width)
    {
        double listStart = FoIndent.Start(list), listEnd = FoIndent.End(list);
        double distance = list.Points("provisional-distance-between-starts"), separation = list.Points("provisional-label-separation");
        double Left(FoElement side) => side.IsSpecified("start-indent") ? FoIndent.Resolve(side, "start-indent") - listStart : 0;
        double Right(FoElement side) => !side.IsSpecified("end-indent") ? width
            : side.Get("end-indent").Trim() == "label-end()" ? distance - separation
            : width - (FoIndent.Resolve(side, "end-indent") - listEnd);
        double labelX = Left(_label), bodyX = Left(_body);
        return (labelX, Math.Max(0, Right(_label) - labelX), bodyX, Math.Max(0, Right(_body) - bodyX));
    }
}
