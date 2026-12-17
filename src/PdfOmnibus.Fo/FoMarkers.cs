using PdfOmnibus.Layout;

namespace PdfOmnibus.Fo;

/// <summary>
/// An fo:marker recorded as its element is drawn (XSL 1.1, 6.13.5): the page it is on, its order there, and whether
/// its element's area starts or ends on that page, which is what fo:retrieve-marker chooses by.
/// </summary>
internal readonly record struct FoMark(int Sheet, FoElement Sequence, int Order, string Class, FoElement Marker, bool Starts, bool Ends);

/// <summary>
/// A block-level element with fo:marker children: drawn as it is, its markers recorded on each page it is drawn on, so
/// the static content drawn after the page's flow can retrieve them.
/// </summary>
internal sealed class FoMarks(LayoutElement content, IReadOnlyList<FoElement> markers, FoState state) : LayoutElement, IFoIntrinsic
{
    private bool _started;

    /// <inheritdoc/>
    public double? MaxContentWidth() => FoIntrinsic.Of(content);

    /// <inheritdoc/>
    public double? MinContentWidth() => FoIntrinsic.MinOf(content);

    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => [content];

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) => content.Measure(available);

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        SpacePlan plan = content.Measure(available);
        if (plan.Draws && !state.Simulating)
        {
            state.Mark(markers, starts: !_started, ends: plan.Kind == SpacePlanKind.FullRender);
        }

        _started |= plan.Draws;
        content.Draw(canvas, available);
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        _started = false;
    }
}

/// <summary>
/// An fo:retrieve-marker among static content's blocks (6.13.6): the content of the marker it retrieves for the page,
/// made anew for each page, inheriting from where the retrieve-marker stands. Nothing when no marker qualifies.
/// </summary>
internal sealed class FoRetrieved(FoElement retrieve, FoState state) : LayoutElement, IFoIntrinsic
{
    private LayoutElement? _content;
    private int _sheet = -1;

    /// <inheritdoc/>
    public double? MaxContentWidth() => Content() is { } content ? FoIntrinsic.Of(content) : 0;

    /// <inheritdoc/>
    public double? MinContentWidth() => Content() is { } content ? FoIntrinsic.MinOf(content) : 0;

    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => _content is null ? [] : [_content];

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) => Content()?.Measure(available) ?? SpacePlan.Empty;

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available) => Content()?.Draw(canvas, available);

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        _content = null;
        _sheet = -1;
    }

    private LayoutElement? Content()
    {
        if (_sheet != state.Sheet)
        {
            _sheet = state.Sheet;
            _content = state.Retrieve(retrieve) is { } marker ? FoContent.Cell(marker.CopyUnder(retrieve), state) : null;
        }

        return _content;
    }
}
