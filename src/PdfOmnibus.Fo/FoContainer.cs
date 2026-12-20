using PdfOmnibus.Content;
using PdfOmnibus.Layout;

namespace PdfOmnibus.Fo;

/// <summary>
/// A block-container in the flow (XSL 1.1, 6.5.3): a reference area of its own width. With a height it is that high
/// whatever its content, which overflows it or, with overflow hidden, is clipped to its padding box; display-align
/// places the content in it. Without one it breaks across pages as a block does. Turned by reference-orientation (see
/// <see cref="FoRotation"/>), it needs a height, and at 90 or 270 a width too: its width is then its height on the page.
/// </summary>
internal sealed class FoContainer : LayoutElement
{
    private const double Tolerance = 1e-6;
    private readonly FoElement _element;
    private readonly LayoutElement _content;
    private readonly FoState _state;
    private readonly FoBox _box;
    private readonly FoLength? _width, _height;
    private readonly FoBlockBox? _flowing;
    private readonly int _rotation;
    private bool _drawn;

    public FoContainer(FoElement element, LayoutElement content, FoState state)
    {
        _element = element;
        _state = state;
        _box = FoBox.Of(element);
        _width = element.Length("width");
        _height = element.Length("height");
        _content = content;
        _rotation = FoRotation.Of(element);
        if (_rotation != 0 && (_height is null || (FoRotation.Turns(_rotation) && _width is null)))
        {
            throw new FoException($"A block-container turned by reference-orientation in the flow needs a height{(FoRotation.Turns(_rotation) ? " and a width" : "")} (at {element.Path}).");
        }

        if (_height is null)
        {
            _flowing = new FoBlockBox(new FoReference(content, state), _box, state);
        }
    }

    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => [_flowing ?? _content];

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available)
    {
        if (_flowing is not null)
        {
            return _flowing.Measure(Outer(available));
        }

        double height = Outer(available).Height;
        return _drawn ? SpacePlan.Empty : height <= available.Height + Tolerance ? SpacePlan.Full(available.Width, height) : SpacePlan.Wrap;
    }

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        if (_flowing is not null)
        {
            _flowing.Draw(canvas, Outer(available));
            return;
        }

        double left = _box.MarginLeft.Resolve(available.Width);
        FoRotation.Draw(canvas.Offset(left, 0), _rotation, _box, _content, ContentWidth(available), _height!.Value.Resolve(0), _element.Get("display-align"), _state);
        _drawn = true;
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        _drawn = false;
    }

    // The width the content gets: the container's width, or what the margins, borders and padding leave.
    private double ContentWidth(Size available)
    {
        double horizontal = _box.Left.Width + _box.PaddingLeft + _box.PaddingRight + _box.Right.Width;
        double margins = _box.MarginLeft.Resolve(available.Width) + _box.MarginRight.Resolve(available.Width);
        return Math.Max(0, _width?.Resolve(available.Width) ?? (available.Width - margins - horizontal));
    }

    // The space the box takes: its width with its margins, and with a height, that height with its borders and padding;
    // turned a quarter, its height across and its width down.
    private Size Outer(Size available)
    {
        double horizontal = _box.Left.Width + _box.PaddingLeft + _box.PaddingRight + _box.Right.Width;
        double margins = _box.MarginLeft.Resolve(available.Width) + _box.MarginRight.Resolve(available.Width);
        double vertical = _box.Top.Width + _box.PaddingTop + _box.PaddingBottom + _box.Bottom.Width;
        if (FoRotation.Turns(_rotation))
        {
            return new Size(_height!.Value.Resolve(0) + horizontal + margins, ContentWidth(available) + vertical);
        }

        double width = _width is null ? available.Width : ContentWidth(available) + horizontal + margins;
        return new Size(width, _height is { } height ? height.Resolve(0) + vertical : available.Height);
    }

    /// <summary>
    /// Draws a box of a known content size with its top-left border corner at the canvas's: the background, the content
    /// (all of it, placed by display-align even when it overflows, clipped with overflow hidden, squeezed with condense), then the borders.
    /// The content rectangle is the reference area for absolutely positioned containers inside.
    /// </summary>
    internal static void DrawBox(LayoutCanvas canvas, FoBox box, LayoutElement content, double width, double height, string displayAlign, FoState state)
    {
        double outerWidth = box.Left.Width + box.PaddingLeft + width + box.PaddingRight + box.Right.Width;
        double outerHeight = box.Top.Width + box.PaddingTop + height + box.PaddingBottom + box.Bottom.Width;
        double padX = canvas.Left + box.Left.Width, padTop = canvas.Top - box.Top.Width;
        double padWidth = outerWidth - box.Left.Width - box.Right.Width, padHeight = outerHeight - box.Top.Width - box.Bottom.Width;
        ContentBuilder? output = canvas.Content;
        if (output is not null && box.Background is { } background)
        {
            output.SaveState().SetFillColor(background).Rectangle(padX, padTop - padHeight, padWidth, padHeight).Fill().RestoreState();
        }

        // The content box is the reference area of what's inside, measured as well as drawn there: a percentage of its
        // height (an image's height="100%") is of it.
        var space = new Size(width, Unbounded);
        LayoutCanvas inside = canvas.Offset(box.Left.Width + box.PaddingLeft, box.Top.Width + box.PaddingTop);
        FoCondenser? around = state.Condenser;
        state.Condenser = box.Condense ? new FoCondenser() : null;
        state.References.Push(new FoArea(inside.Left, inside.Top, width, height));
        SpacePlan plan = state.Condenser?.Fit(content, space, height) ?? content.Measure(space);
        state.References.Pop();
        // Content taller than the box is aligned too, going over its top: Antenna House centers it, or ends it at the bottom.
        double free = height - (plan.Draws ? plan.Height : 0);
        double align = displayAlign switch { "center" => free / 2, "after" => free, _ => 0 };
        if (output is not null && box.Clip)
        {
            output.SaveStateAndClip(padX, padTop - padHeight, padWidth, padHeight);
        }

        if (plan.Draws)
        {
            state.References.Push(new FoArea(inside.Left, inside.Top, width, height));
            content.Draw(inside.Offset(0, align), space);
            state.References.Pop();
        }

        state.Condenser = around;
        if (output is not null && box.Clip)
        {
            output.RestoreState();
        }

        if (output is not null)
        {
            FoBorders.Draw(output, canvas.Left, canvas.Top, outerWidth, outerHeight, box, true, true);
        }
    }

    /// <summary>A height content never runs out of: a box of fixed height draws all of its content.</summary>
    internal const double Unbounded = 1e6;
}

/// <summary>
/// A block-container with absolute-position absolute or fixed (7.5.1): taken out of the flow, where it takes no space,
/// and placed by left, top, right and bottom against the reference area it is in (the region, a block-container, a
/// table cell), or against the page for fixed. Without a height (or a bottom), it reaches the reference area's bottom,
/// as Antenna House makes it. Turned by reference-orientation (<see cref="FoRotation"/>), its width and height are
/// its own, across and down its turned content: at 90 or 270 its width runs down the page and its height across, and
/// left and top place the box it takes on the page. They place its content's box, with its padding and border outside it
/// (XSL 1.1, 4.4.2 and 5.3.2); with CSS positions, its border's.
/// </summary>
internal sealed class FoAbsolute(FoElement element, LayoutElement content, FoState state) : LayoutElement
{
    private readonly LayoutElement _content = content;
    private bool _drawn;

    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => [_content];

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) => _drawn ? SpacePlan.Empty : SpacePlan.Full(available.Width, 0);

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        _drawn = true;
        FoArea reference = element.Get("absolute-position") == "fixed" ? state.Page
            : state.References.Count > 0 ? state.References.Peek()
            : new FoArea(canvas.Left, canvas.Top, available.Width, available.Height);
        var box = FoBox.Of(element);
        int rotation = FoRotation.Of(element);
        bool turns = FoRotation.Turns(rotation);
        double horizontal = box.Left.Width + box.PaddingLeft + box.PaddingRight + box.Right.Width;
        double vertical = box.Top.Width + box.PaddingTop + box.PaddingBottom + box.Bottom.Width;

        // The padding and border outside the box that left, top, right and bottom place.
        bool outside = !state.Options.CssPositions;
        double outsideLeft = outside ? box.Left.Width + box.PaddingLeft : 0, outsideRight = outside ? box.PaddingRight + box.Right.Width : 0;
        double outsideTop = outside ? box.Top.Width + box.PaddingTop : 0, outsideBottom = outside ? box.PaddingBottom + box.Bottom.Width : 0;
        double? left = element.Length("left")?.Resolve(reference.Width), right = element.Length("right")?.Resolve(reference.Width);
        double? top = element.Length("top")?.Resolve(reference.Height), bottom = element.Length("bottom")?.Resolve(reference.Height);

        // The room across and down the page from where the box starts, to the reference area's right and bottom.
        double across = left is { } l ? reference.Width - l - (right ?? 0) : reference.Width - (right ?? 0);
        double down = top is { } t ? reference.Height - t - (bottom ?? 0) : canvas.Top - (reference.Top - reference.Height) - (bottom ?? 0);

        // Its width and height, its own: given, or the room it has along each (down the page for a width turned a quarter);
        // with CSS positions, unturned, its content's.
        bool css = state.Options.CssPositions && !turns;
        double room = Math.Max(0, (turns ? down : across) - (outside ? 0 : turns ? vertical : horizontal));
        double width = Math.Max(0, element.Length("width")?.Resolve(turns ? reference.Height : reference.Width)
            ?? (css ? Math.Min(FoIntrinsic.Of(_content) ?? room, room) : room));
        double height = Math.Max(0, element.Length("height")?.Resolve(turns ? reference.Width : reference.Height)
            ?? (css ? ContentHeight(width) : (turns ? across : down) - (outside ? 0 : turns ? horizontal : vertical)));
        double pageWidth = (turns ? height : width) + horizontal, pageHeight = (turns ? width : height) + vertical;

        double x = left is { } fromLeft ? reference.Left + fromLeft - outsideLeft
            : right is { } fromRight ? reference.Left + reference.Width - fromRight - pageWidth + outsideRight
            : canvas.Left;
        double y = top is { } fromTop ? reference.Top - fromTop + outsideTop
            : bottom is { } fromBottom ? reference.Top - reference.Height + fromBottom + pageHeight - outsideBottom
            : canvas.Top;
        FoRotation.Draw(LayoutCanvas.For(canvas.Page, x, y, canvas.Context), rotation, box, _content, width, height, element.Get("display-align"), state);
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        _drawn = false;
    }

    // How high the content is at a width: what CSS gives a box whose height is auto.
    private double ContentHeight(double width)
    {
        SpacePlan plan = _content.Measure(new Size(width, FoContainer.Unbounded));
        return plan.Draws ? plan.Height : 0;
    }
}

/// <summary>Content drawn as a reference area: absolutely positioned containers inside it place themselves against it.</summary>
internal sealed class FoReference(LayoutElement content, FoState state) : LayoutElement
{
    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => [content];

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) => content.Measure(available);

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        state.References.Push(new FoArea(canvas.Left, canvas.Top, available.Width, available.Height));
        content.Draw(canvas, available);
        state.References.Pop();
    }
}
