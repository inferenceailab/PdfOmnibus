using PdfOmnibus.Layout;

namespace PdfOmnibus.Fo;

/// <summary>
/// Content whose formatting objects have ids (7.30.8): when it is first drawn, it records the page for each id, which
/// page-number-citation shows. An id given twice keeps its first page.
/// </summary>
internal sealed class FoAnchor(LayoutElement content, List<string> ids, FoState state) : LayoutElement, IFoIntrinsic
{
    private bool _recorded;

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
        if (!_recorded)
        {
            _recorded = true;
            foreach (string id in ids)
            {
                if (canvas.Page is { } page)
                {
                    state.Places.TryAdd(id, (page, canvas.Left, canvas.Top)); // where a link to it leads
                }

                if (!state.Pages.TryAdd(id, state.Folio) && state.Pages[id] != state.Folio)
                {
                    state.Warn($"The id \"{id}\" is given more than once; citations show the page of the first.");
                }
            }
        }

        content.Draw(canvas, available);
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        _recorded = false;
    }
}
