using PdfOmnibus.Content;

namespace PdfOmnibus.Layout;

/// <summary>A width and height in points.</summary>
public readonly record struct Size(double Width, double Height);

/// <summary>What an element needs to draw in the space it is offered.</summary>
public enum SpacePlanKind
{
    /// <summary>Nothing to draw: the element is drawn already, or never draws anything. It takes no space.</summary>
    Empty,

    /// <summary>Not even a part fits: try again in more space, such as on the next page.</summary>
    Wrap,

    /// <summary>A part fits, the rest is left for more space.</summary>
    PartialRender,

    /// <summary>All the rest fits.</summary>
    FullRender,
}

/// <summary>An element's answer to <see cref="LayoutElement.Measure"/>: what it can draw, and the size it would take.</summary>
public readonly record struct SpacePlan(SpacePlanKind Kind, double Width, double Height)
{
    /// <summary>Nothing to draw.</summary>
    public static SpacePlan Empty => new(SpacePlanKind.Empty, 0, 0);

    /// <summary>Not even a part fits.</summary>
    public static SpacePlan Wrap => new(SpacePlanKind.Wrap, 0, 0);

    /// <summary>A part fits, taking this much space; the rest is left.</summary>
    public static SpacePlan Partial(double width, double height) => new(SpacePlanKind.PartialRender, width, height);

    /// <summary>All the rest fits, taking this much space.</summary>
    public static SpacePlan Full(double width, double height) => new(SpacePlanKind.FullRender, width, height);

    /// <summary>Whether something is drawn: a part or the rest.</summary>
    public bool Draws => Kind is SpacePlanKind.PartialRender or SpacePlanKind.FullRender;

    /// <summary>The space it takes.</summary>
    public Size Size => new(Width, Height);
}

/// <summary>
/// Where an element draws: a page's content, and the top-left corner of the element's area in page coordinates
/// (points, y up). In layout, sizes are measured from that corner, x right and y down.
/// </summary>
/// <remarks>
/// A canvas that doesn't draw (<see cref="Drawing"/> false) lets layout run without writing anything, as a first pass
/// that counts pages does: elements advance as if they drew.
/// </remarks>
public sealed class LayoutCanvas
{
    internal LayoutCanvas(PdfPage? page, double left, double top, LayoutContext context)
    {
        Page = page;
        Left = left;
        Top = top;
        Context = context;
    }

    /// <summary>
    /// A canvas for an area of a page whose top-left corner is at (<paramref name="left"/>, <paramref name="top"/>)
    /// in page coordinates: to draw an element into a box of an existing page, or for a renderer of your own.
    /// </summary>
    /// <param name="page">The page to draw on; null for a canvas that only advances, as a counting pass does.</param>
    /// <param name="left">The area's left edge, in points from the page's left.</param>
    /// <param name="top">The area's top edge, in points from the page's bottom.</param>
    /// <param name="context">The page's number and the page count, for elements that show them.</param>
    public static LayoutCanvas For(PdfPage? page, double left, double top, LayoutContext context) =>
        new(page, left, top, context ?? throw new ArgumentNullException(nameof(context)));

    /// <summary>The page drawn on; null when not drawing.</summary>
    public PdfPage? Page { get; }

    /// <summary>The page's content, to draw with; null when not drawing.</summary>
    public ContentBuilder? Content => Page?.Content;

    /// <summary>Whether drawing writes content. When not, elements only advance.</summary>
    public bool Drawing => Page is not null;

    /// <summary>The left edge of the element's area, in page coordinates.</summary>
    public double Left { get; }

    /// <summary>The top edge of the element's area, in page coordinates.</summary>
    public double Top { get; }

    /// <summary>The page number and count, for elements that show them.</summary>
    public LayoutContext Context { get; }

    /// <summary>A canvas for an area that starts <paramref name="x"/> right and <paramref name="y"/> down of this one's corner.</summary>
    public LayoutCanvas Offset(double x, double y) => x == 0 && y == 0 ? this : new LayoutCanvas(Page, Left + x, Top - y, Context);
}

/// <summary>What layout knows about the page being drawn: its number, and how many pages there are.</summary>
/// <param name="PageNumber">The page being drawn, counted from 1.</param>
/// <param name="PageCount">The number of pages the layout takes. In the passes that count them, the count of the pass before: 0 at first.</param>
public sealed record LayoutContext(int PageNumber, int PageCount);

/// <summary>
/// A piece of layout: text, an image, a container of other elements. Laid out in two steps:
/// <see cref="Measure"/> says what fits in the space offered, <see cref="Draw"/> draws it.
/// </summary>
/// <remarks>
/// <para><b>The contract:</b> <see cref="Measure"/> doesn't change the element; asked twice for the same space, it
/// answers the same. <see cref="Draw"/> is called with a space <see cref="Measure"/> said something fits in, draws
/// what the plan said (a part or the rest) and remembers how far it got, so the next <see cref="Measure"/> is about
/// what is left. Once all of it is drawn, <see cref="Measure"/> answers <see cref="SpacePlan.Empty"/>.</para>
/// <para><b>Pages:</b> content that doesn't fit one page answers <see cref="SpacePlanKind.PartialRender"/>; the rest
/// is drawn on the next. One that doesn't fit at all answers <see cref="SpacePlanKind.Wrap"/>, and goes to the next
/// page whole.</para>
/// <para><b>Twice over:</b> <see cref="Reset"/> takes the element back to its start, for a second pass after one
/// that counted pages.</para>
/// </remarks>
public abstract class LayoutElement
{
    /// <summary>What the element can draw in <paramref name="available"/>, and the size it would take.</summary>
    public abstract SpacePlan Measure(Size available);

    /// <summary>Draws what <see cref="Measure"/> planned for <paramref name="available"/>, from the canvas's corner, and moves on.</summary>
    public abstract void Draw(LayoutCanvas canvas, Size available);

    /// <summary>The elements inside this one, which <see cref="Reset"/> and <see cref="BeginPage"/> reach too.</summary>
    protected virtual IEnumerable<LayoutElement> Children => [];

    /// <summary>Back to the start: nothing drawn yet. Containers reset their children.</summary>
    public virtual void Reset()
    {
        foreach (LayoutElement child in Children)
        {
            child.Reset();
        }
    }

    /// <summary>
    /// A page starts: the renderer gives the page's number and the page count to the elements it may measure on it,
    /// before it measures them. Elements that show them (<see cref="PerPage"/>) keep them; containers pass them on to
    /// their children. <see cref="Column"/> and <see cref="Table"/> pass them on as they reach each child on the page,
    /// so the elements already drawn and those of later pages aren't told of every page.
    /// </summary>
    public virtual void BeginPage(LayoutContext context)
    {
        foreach (LayoutElement child in Children)
        {
            child.BeginPage(context);
        }
    }

    // Measuring and drawing round: a size within a hair of the space still fits.
    internal const double Tolerance = 1e-6;
}
