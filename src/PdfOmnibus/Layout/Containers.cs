using PdfOmnibus.Content;

namespace PdfOmnibus.Layout;

/// <summary>
/// Elements one under the other, with <see cref="Spacing"/> between them, taking the full width. What doesn't fit
/// goes on the next page: a child that fits in part ends the page there; one that doesn't fit at all starts the next.
/// </summary>
public sealed class Column(IEnumerable<LayoutElement> children, double spacing = 0) : LayoutElement
{
    private readonly List<LayoutElement> _children = [.. children];
    private int _next; // the first child not yet drawn in full
    private LayoutContext? _page; // the page being laid out, which each child gets as the column reaches it
    private int _given = -1; // the last child given that page

    /// <summary>The space between two elements on the same page, in points.</summary>
    public double Spacing { get; } = spacing >= 0 ? spacing : throw new ArgumentOutOfRangeException(nameof(spacing));

    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => _children;

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) => Plan(available, null);

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available) => Plan(available, canvas);

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        _next = 0;
        _given = -1;
    }

    /// <summary>
    /// A page starts. Only the children from where the column goes on can be drawn on it, and each gets the page as the
    /// column reaches it, before it is measured: telling every child on every page made a long document's work per
    /// page grow with the document.
    /// </summary>
    public override void BeginPage(LayoutContext context)
    {
        _page = context;
        _given = _next - 1;
    }

    // Child i, given the page first if it hasn't it yet, and so every child before it from where the column goes on.
    private LayoutElement Reached(int i)
    {
        if (_page is { } page)
        {
            for (; _given < i; _given++)
            {
                _children[_given + 1].BeginPage(page);
            }
        }

        return _children[i];
    }

    // Measures the children in turn as they fit; with a canvas, draws them too and moves on.
    private SpacePlan Plan(Size available, LayoutCanvas? canvas)
    {
        double used = 0;
        bool placed = false;
        for (int i = _next; i < _children.Count; i++)
        {
            double gap = placed ? Spacing : 0;
            var space = new Size(available.Width, Math.Max(0, available.Height - used - gap));
            SpacePlan plan = Reached(i).Measure(space);
            switch (plan.Kind)
            {
                case SpacePlanKind.Empty:
                    if (canvas is not null && i == _next)
                    {
                        _next++;
                    }

                    continue;
                case SpacePlanKind.Wrap:
                    return placed ? SpacePlan.Partial(available.Width, used) : SpacePlan.Wrap;
            }

            if (canvas is not null)
            {
                Reached(i).Draw(canvas.Offset(0, used + gap), space);
            }

            used += gap + plan.Height;
            placed = true;
            if (plan.Kind == SpacePlanKind.PartialRender)
            {
                return SpacePlan.Partial(available.Width, used);
            }

            if (canvas is not null)
            {
                _next = i + 1;
            }
        }

        return placed ? SpacePlan.Full(available.Width, used) : SpacePlan.Empty;
    }
}

/// <summary>How wide an item of a <see cref="Row"/> is.</summary>
public abstract record RowWidth
{
    /// <summary>A fixed width in points.</summary>
    public static RowWidth Constant(double points) => new ConstantWidth(points >= 0 ? points : throw new ArgumentOutOfRangeException(nameof(points)));

    /// <summary>A share of what the constant and automatic items leave, in proportion to the other relative items' weights.</summary>
    public static RowWidth Relative(double weight = 1) => new RelativeWidth(weight > 0 ? weight : throw new ArgumentOutOfRangeException(nameof(weight)));

    /// <summary>
    /// As wide as the item needs, measured in all the width there is. Items that take all the width they are given
    /// (text aligned other than to the start, <see cref="Align"/>) take it all: give those a constant width.
    /// </summary>
    public static RowWidth Auto { get; } = new AutoWidth();

    internal sealed record ConstantWidth(double Points) : RowWidth;

    internal sealed record RelativeWidth(double Weight) : RowWidth;

    internal sealed record AutoWidth : RowWidth;
}

/// <summary>
/// Elements side by side, with <see cref="Spacing"/> between them, as tall as the tallest. The row breaks across
/// pages as its items do: it is drawn in part when any item is, and wraps whole when any item doesn't fit at all.
/// </summary>
public sealed class Row(IEnumerable<(RowWidth Width, LayoutElement Element)> items, double spacing = 0) : LayoutElement
{
    private readonly List<(RowWidth Width, LayoutElement Element)> _items = [.. items];

    /// <summary>The space between two items, in points.</summary>
    public double Spacing { get; } = spacing >= 0 ? spacing : throw new ArgumentOutOfRangeException(nameof(spacing));

    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => _items.Select(item => item.Element);

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available)
    {
        double[] widths = Widths(available);
        double height = 0;
        bool partial = false, drawing = false;
        for (int i = 0; i < _items.Count; i++)
        {
            SpacePlan plan = _items[i].Element.Measure(new Size(widths[i], available.Height));
            if (plan.Kind == SpacePlanKind.Wrap)
            {
                return SpacePlan.Wrap;
            }

            drawing |= plan.Draws;
            partial |= plan.Kind == SpacePlanKind.PartialRender;
            height = Math.Max(height, plan.Height);
        }

        return !drawing ? SpacePlan.Empty : partial ? SpacePlan.Partial(available.Width, height) : SpacePlan.Full(available.Width, height);
    }

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        double[] widths = Widths(available);
        double x = 0;
        for (int i = 0; i < _items.Count; i++)
        {
            var space = new Size(widths[i], available.Height);
            if (_items[i].Element.Measure(space).Draws)
            {
                _items[i].Element.Draw(canvas.Offset(x, 0), space);
            }

            x += widths[i] + Spacing;
        }
    }

    // Constant items get their width, automatic ones what they measure, relative ones share the rest.
    private double[] Widths(Size available)
    {
        var widths = new double[_items.Count];
        double free = available.Width - (Spacing * Math.Max(0, _items.Count - 1));
        for (int i = 0; i < _items.Count; i++)
        {
            widths[i] = _items[i].Width switch
            {
                RowWidth.ConstantWidth constant => constant.Points,
                RowWidth.AutoWidth => _items[i].Element.Measure(new Size(Math.Max(0, free), available.Height)).Width,
                _ => 0,
            };
        }

        double rest = Math.Max(0, free - widths.Sum());
        double weights = _items.Select(item => item.Width).OfType<RowWidth.RelativeWidth>().Sum(relative => relative.Weight);
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].Width is RowWidth.RelativeWidth relative)
            {
                widths[i] = rest * relative.Weight / weights;
            }
        }

        return widths;
    }
}

/// <summary>Space around an element, inside whatever is around the padding (its background and border).</summary>
public sealed class Padding(LayoutElement child, double left, double top, double right, double bottom) : LayoutElement
{
    /// <summary>The same space on every side.</summary>
    public Padding(LayoutElement child, double all)
        : this(child, all, all, all, all)
    {
    }

    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => [child];

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available)
    {
        Size inner = Inner(available);
        if (inner.Width < 0 || inner.Height < 0)
        {
            return child.Measure(new Size(0, 0)).Kind == SpacePlanKind.Empty ? SpacePlan.Empty : SpacePlan.Wrap;
        }

        SpacePlan plan = child.Measure(inner);
        return plan.Draws ? plan with { Width = plan.Width + left + right, Height = plan.Height + top + bottom } : plan;
    }

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available) => child.Draw(canvas.Offset(left, top), Inner(available));

    private Size Inner(Size available) => new(available.Width - left - right, available.Height - top - bottom);
}

/// <summary>A color behind an element, filling the space it takes on each page.</summary>
public sealed class Background(LayoutElement child, Color color) : LayoutElement
{
    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => [child];

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) => child.Measure(available);

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        SpacePlan plan = child.Measure(available);
        canvas.Content?.SaveState().SetFillColor(color).Rectangle(canvas.Left, canvas.Top - plan.Height, plan.Width, plan.Height).Fill().RestoreState();
        child.Draw(canvas, available);
    }
}

/// <summary>A line around the space an element takes on each page, drawn on its edge: pad the element to keep it off the line.</summary>
public sealed class Border(LayoutElement child, double width, Color color) : LayoutElement
{
    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => [child];

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) => child.Measure(available);

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        SpacePlan plan = child.Measure(available);
        child.Draw(canvas, available);
        canvas.Content?.SaveState().SetStrokeColor(color).SetLineWidth(width)
            .Rectangle(canvas.Left + (width / 2), canvas.Top - plan.Height + (width / 2), plan.Width - width, plan.Height - width).Stroke().RestoreState();
    }
}

/// <summary>Where an element sits across the width it is given.</summary>
public enum HorizontalAlignment
{
    /// <summary>At the left edge.</summary>
    Left,
    /// <summary>In the middle of the width.</summary>
    Center,
    /// <summary>At the right edge.</summary>
    Right,
}

/// <summary>Where an element sits in the height it is given.</summary>
public enum VerticalAlignment
{
    /// <summary>At the top.</summary>
    Top,
    /// <summary>In the middle of the height.</summary>
    Middle,
    /// <summary>At the bottom.</summary>
    Bottom,
}

/// <summary>
/// Places an element in the space it is given. It takes the full width; aligned to the middle or bottom, the full
/// height too, so it suits a space of a set height (a page footer, a table cell).
/// </summary>
public sealed class Align(LayoutElement child, HorizontalAlignment horizontal, VerticalAlignment vertical = VerticalAlignment.Top) : LayoutElement
{
    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => [child];

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available)
    {
        SpacePlan plan = child.Measure(available);
        return plan.Draws ? plan with { Width = available.Width, Height = vertical == VerticalAlignment.Top ? plan.Height : available.Height } : plan;
    }

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        SpacePlan plan = child.Measure(available);
        double x = horizontal switch
        {
            HorizontalAlignment.Center => (available.Width - plan.Width) / 2,
            HorizontalAlignment.Right => available.Width - plan.Width,
            _ => 0,
        };
        double y = vertical switch
        {
            VerticalAlignment.Middle => (available.Height - plan.Height) / 2,
            VerticalAlignment.Bottom => available.Height - plan.Height,
            _ => 0,
        };
        child.Draw(canvas.Offset(x, y), new Size(plan.Width + 0.001, plan.Height)); // a hair wider, so text wraps as it was measured
    }
}

/// <summary>
/// Gives an element a fixed width, height or both: it is measured in that space, and takes it. When the space offered
/// is smaller, it wraps.
/// </summary>
public sealed class Constrain(LayoutElement child, double? width = null, double? height = null) : LayoutElement
{
    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => [child];

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available)
    {
        if ((width ?? 0) > available.Width + Tolerance || (height ?? 0) > available.Height + Tolerance)
        {
            return child.Measure(new Size(0, 0)).Kind == SpacePlanKind.Empty ? SpacePlan.Empty : SpacePlan.Wrap;
        }

        SpacePlan plan = child.Measure(Inner(available));
        return plan.Draws ? plan with { Width = width ?? plan.Width, Height = height ?? plan.Height } : plan;
    }

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available) => child.Draw(canvas, Inner(available));

    private Size Inner(Size available) => new(width ?? available.Width, height ?? available.Height);
}
