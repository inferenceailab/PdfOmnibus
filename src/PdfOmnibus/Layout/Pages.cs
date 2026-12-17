namespace PdfOmnibus.Layout;

/// <summary>
/// How the pages of a layout look: their size and margins, and a header and footer drawn on every page, inside the
/// margins. The content takes the space between them.
/// </summary>
/// <example><code>
/// var template = new PageTemplate(PageSize.A4, margin: 56)
/// {
///     Header = new TextElement("Annual report", headingStyle),
///     Footer = new PerPage(page => new Align(new TextElement($"Page {page.PageNumber} of {page.PageCount}", small), HorizontalAlignment.Center)),
/// };
/// LayoutRenderer.Render(document, content, template);
/// </code></example>
public sealed record PageTemplate
{
    /// <summary>A page of <paramref name="size"/> with the same margin on every side.</summary>
    public PageTemplate(PageSize size, double margin = 72)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(margin);
        Size = size;
        MarginLeft = MarginTop = MarginRight = MarginBottom = margin;
    }

    /// <summary>The pages' size.</summary>
    public PageSize Size { get; init; }

    /// <summary>The left margin, in points.</summary>
    public double MarginLeft { get; init; }

    /// <summary>The top margin, in points: the header starts below it.</summary>
    public double MarginTop { get; init; }

    /// <summary>The right margin, in points.</summary>
    public double MarginRight { get; init; }

    /// <summary>The bottom margin, in points: the footer ends above it.</summary>
    public double MarginBottom { get; init; }

    /// <summary>
    /// What is drawn at the top of every page, laid out anew for each (<see cref="LayoutElement.Reset"/>). It must fit
    /// on a page whole. A <see cref="PerPage"/> header can change from page to page, or be left out on some.
    /// </summary>
    public LayoutElement? Header { get; init; }

    /// <summary>What is drawn at the bottom of every page, as <see cref="Header"/> is at the top.</summary>
    public LayoutElement? Footer { get; init; }

    /// <summary>The space between the header and the content, in points. Default 12.</summary>
    public double HeaderSpacing { get; init; } = 12;

    /// <summary>The space between the content and the footer, in points. Default 12.</summary>
    public double FooterSpacing { get; init; } = 12;
}

/// <summary>
/// An element built for each page from its number and the page count: "Page 3 of 12", a header left out on the first
/// page. The element must fit on one page; where it doesn't, it moves to the next.
/// </summary>
/// <example><code>
/// new PerPage(page => new TextElement($"Page {page.PageNumber} of {page.PageCount}", style))
/// </code></example>
/// <remarks>
/// The page count is known after a pass that counts the pages, which draws nothing. During that pass,
/// <see cref="LayoutContext.PageCount"/> is the count of the pass before, 0 at first.
/// </remarks>
public sealed class PerPage(Func<LayoutContext, LayoutElement> build) : LayoutElement
{
    private LayoutContext _context = new(1, 0);
    private LayoutElement? _element;
    private bool _drawn;

    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => _element is null ? [] : [_element];

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available)
    {
        if (_drawn)
        {
            return SpacePlan.Empty;
        }

        SpacePlan plan = Element.Measure(available);
        return plan.Kind == SpacePlanKind.PartialRender ? SpacePlan.Wrap : plan;
    }

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        Element.Draw(canvas, available);
        _drawn = true;
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        _drawn = false;
        _element = null;
    }

    /// <inheritdoc/>
    public override void BeginPage(LayoutContext context)
    {
        if (!_drawn && context != _context)
        {
            _context = context;
            _element = null;
        }
    }

    private LayoutElement Element => _element ??= build(_context) ?? throw new InvalidOperationException("The function built no element.");
}

/// <summary>Ends the page: what follows starts on the next one.</summary>
public sealed class PageBreak : LayoutElement
{
    private bool _done;

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) => _done ? SpacePlan.Empty : SpacePlan.Partial(0, 0);

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available) => _done = true;

    /// <inheritdoc/>
    public override void Reset() => _done = false;
}
