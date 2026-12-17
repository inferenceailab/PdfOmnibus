namespace PdfOmnibus.Layout;

/// <summary>
/// Flows a layout onto pages: each page offers its content area to the element, which draws what fits; what is
/// left goes on the next page, until all of it is drawn. A <see cref="PageTemplate"/> adds a header and a footer.
/// </summary>
/// <remarks>
/// Layout that shows the page count (<see cref="LayoutContext.PageCount"/>) needs the count before drawing: passes
/// that draw nothing count the pages, each given the count of the one before (0 at first), until the count stays
/// the same; then the elements are reset and drawn for real. A layout whose count never settles (more of it shows
/// with more pages) is drawn with the count of the last pass.
/// </remarks>
public static class LayoutRenderer
{
    // A layout that keeps answering "a part fits" without drawing anything would never end.
    private const int MaxPages = 100_000;

    // How many passes count the pages, at most, before the layout is drawn.
    private const int MaxCountingPasses = 4;

    /// <summary>Adds pages to the document and draws the element on them, in the area inside the margins.</summary>
    /// <returns>The pages added.</returns>
    /// <exception cref="InvalidOperationException">Something doesn't fit on an empty page.</exception>
    public static IReadOnlyList<PdfPage> Render(PdfDocument document, LayoutElement content, PageSize size, double margin) =>
        Render(document, content, new PageTemplate(size, margin));

    /// <inheritdoc cref="Render(PdfDocument, LayoutElement, PageSize, double)"/>
    public static IReadOnlyList<PdfPage> Render(PdfDocument document, LayoutElement content, PageSize size, double left, double top, double right, double bottom) =>
        Render(document, content, new PageTemplate(size) { MarginLeft = left, MarginTop = top, MarginRight = right, MarginBottom = bottom });

    /// <summary>Adds pages to the document as the template says, with its header and footer, and draws the element on them.</summary>
    /// <returns>The pages added.</returns>
    /// <exception cref="InvalidOperationException">Something doesn't fit on an empty page, or the header or footer doesn't fit on a page whole.</exception>
    public static IReadOnlyList<PdfPage> Render(PdfDocument document, LayoutElement content, PageTemplate template)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(template);
        if (template.Size.Width - template.MarginLeft - template.MarginRight <= 0 || template.Size.Height - template.MarginTop - template.MarginBottom <= 0)
        {
            throw new ArgumentException("The margins leave no room on the page.", nameof(template));
        }

        int count = 0;
        for (int pass = 0; pass < MaxCountingPasses; pass++)
        {
            content.Reset();
            int counted = Flow(template, content, count, null);
            if (counted == count)
            {
                break;
            }

            count = counted;
        }

        content.Reset();
        var pages = new List<PdfPage>();
        Flow(template, content, count, () =>
        {
            PdfPage page = document.AddPage(template.Size);
            pages.Add(page);
            return page;
        });
        return pages;
    }

    // Lays out page after page, on pages it adds (or none, counting), and returns the number of pages.
    private static int Flow(PageTemplate template, LayoutElement content, int count, Func<PdfPage>? addPage)
    {
        double left = template.MarginLeft, top = template.Size.Height - template.MarginTop;
        var area = new Size(template.Size.Width - template.MarginLeft - template.MarginRight, template.Size.Height - template.MarginTop - template.MarginBottom);
        for (int number = 1; number <= MaxPages; number++)
        {
            var context = new LayoutContext(number, count);
            SpacePlan header = Begin(template.Header, context, area, "header");
            double above = header.Draws ? header.Height + template.HeaderSpacing : 0;
            SpacePlan footer = Begin(template.Footer, context, area with { Height = Math.Max(0, area.Height - above) }, "footer");
            double below = footer.Draws ? footer.Height + template.FooterSpacing : 0;
            var body = new Size(area.Width, area.Height - above - below);
            if (body.Height <= 0)
            {
                throw new InvalidOperationException($"The header and footer leave no room for content on page {number}.");
            }

            content.BeginPage(context);
            SpacePlan plan = content.Measure(body);
            if (plan.Kind == SpacePlanKind.Wrap)
            {
                throw new InvalidOperationException($"The layout has content that doesn't fit on an empty page ({body.Width:0.#} by {body.Height:0.#} points).");
            }

            if (plan.Kind == SpacePlanKind.Empty && number > 1)
            {
                return number - 1; // a page break at the end leaves nothing for another page
            }

            PdfPage? page = addPage?.Invoke();
            if (header.Draws)
            {
                template.Header!.Draw(new LayoutCanvas(page, left, top, context), area);
            }

            if (footer.Draws)
            {
                template.Footer!.Draw(new LayoutCanvas(page, left, template.MarginBottom + footer.Height, context), area with { Height = footer.Height });
            }

            if (plan.Draws)
            {
                content.Draw(new LayoutCanvas(page, left, top - above, context), body);
            }

            if (plan.Kind != SpacePlanKind.PartialRender)
            {
                return number;
            }
        }

        throw new InvalidOperationException($"The layout takes more than {MaxPages} pages: an element keeps saying a part fits without finishing.");
    }

    // A header or footer, laid out anew for the page: what it takes, if it fits whole.
    private static SpacePlan Begin(LayoutElement? element, LayoutContext context, Size area, string name)
    {
        if (element is null)
        {
            return SpacePlan.Empty;
        }

        element.Reset();
        element.BeginPage(context);
        SpacePlan plan = element.Measure(area);
        return plan.Kind is SpacePlanKind.FullRender or SpacePlanKind.Empty
            ? plan
            : throw new InvalidOperationException($"The {name} doesn't fit on page {context.PageNumber} whole.");
    }
}
