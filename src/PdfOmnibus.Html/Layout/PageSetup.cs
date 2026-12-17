using PdfOmnibus.Html.Css;
using PdfOmnibus.Html.Style;

namespace PdfOmnibus.Html.Layout;

/// <summary>
/// A page's size and margins (CSS Paged Media 3, 7 and 8), from the @page rules that apply to it, in cascade order:
/// the user agent's before the author's, then by their selectors' specificity, then by order. The user agent's page is
/// A4 with 75px margins, as WeasyPrint has it.
/// </summary>
internal sealed record PageSetup(double Width, double Height, (double Top, double Right, double Bottom, double Left) Margins)
{
    /// <summary>A4 in points.</summary>
    public static readonly (double Width, double Height) A4 = (595.28, 841.89);

    /// <summary>The page area: the page less its margins.</summary>
    public (double Width, double Height) Area => (Width - Margins.Left - Margins.Right, Height - Margins.Top - Margins.Bottom);

    /// <summary>The setup of pages with no name, selector or side: what the document's styles are computed against.</summary>
    public static PageSetup Of(IEnumerable<CssStyleSheet> sheets) => Of(new PageRules(sheets).For(null, first: false, left: false).Select(r => r.Rule.Declarations));

    /// <summary>The setup the declarations give, the later winning.</summary>
    public static PageSetup Of(IEnumerable<List<CssDeclaration>> declarations)
    {
        var (width, height) = A4;
        double top = 0, right = 0, bottom = 0, left = 0;
        var context = new ComputeContext { FontSize = 12, RootFontSize = 12, Page = A4 };
        foreach (CssDeclaration declaration in declarations.SelectMany(list => list))
        {
            foreach (var (name, value) in CssShorthands.Expand(declaration.Name, declaration.Value) ?? [(declaration.Name, declaration.Value)])
            {
                List<CssComponent> tokens = CssValueReader.Tokens(value);
                switch (name)
                {
                    case "size":
                        if (Size(tokens, context) is { } size)
                        {
                            (width, height) = size;
                        }

                        break;
                    case "margin-top" or "margin-right" or "margin-bottom" or "margin-left" when tokens is [var single]:
                        // A percentage is of the page's width (left and right) or height (top and bottom).
                        if (CssValueReader.Length(single, context) is { } margin)
                        {
                            double against = name is "margin-top" or "margin-bottom" ? height : width;
                            double points = margin.Resolve(against);
                            _ = name switch
                            {
                                "margin-top" => top = points,
                                "margin-right" => right = points,
                                "margin-bottom" => bottom = points,
                                _ => left = points,
                            };
                        }

                        break;
                }
            }
        }

        return new PageSetup(width, height, (top, right, bottom, left));
    }

    // size: auto | <length>{1,2} | <page-size> || [portrait | landscape] (CSS Paged Media 3, 7.1).
    private static (double, double)? Size(List<CssComponent> tokens, ComputeContext context)
    {
        if (tokens.Count is 0 or > 2)
        {
            return null;
        }

        List<double> lengths = [.. tokens.Select(t => CssValueReader.Length(t, context, percentages: false, negative: false)).OfType<LengthValue>().Select(l => l.Points)];
        if (lengths.Count == tokens.Count)
        {
            return lengths.Count == 1 ? (lengths[0], lengths[0]) : (lengths[0], lengths[1]);
        }

        (double Width, double Height)? size = null;
        bool? landscape = null;
        foreach (CssComponent token in tokens)
        {
            string? keyword = CssValueReader.Keyword(token);
            switch (keyword)
            {
                case "auto" when tokens.Count == 1:
                    return A4;
                case "portrait":
                    landscape = false;
                    break;
                case "landscape":
                    landscape = true;
                    break;
                default:
                    if (keyword is null || Named(keyword) is not { } named)
                    {
                        return null;
                    }

                    size = named;
                    break;
            }
        }

        var (w, h) = size ?? A4;
        return landscape == true ? (Math.Max(w, h), Math.Min(w, h)) : (Math.Min(w, h), Math.Max(w, h));
    }

    // A page size's name, in points (millimetres × 72 / 25.4).
    private static (double, double)? Named(string name) =>
        CssProperties.PageSizes.TryGetValue(name, out var size) ? (size.Width * 72 / 25.4, size.Height * 72 / 25.4) : null;
}

/// <summary>The @page rules of the user agent's stylesheet and the author's, and which apply to a page.</summary>
internal sealed class PageRules
{
    private readonly List<(CssPageRule Rule, int Sheet)> _rules = [];

    /// <param name="sheets">The stylesheets, the user agent's first.</param>
    public PageRules(IEnumerable<CssStyleSheet> sheets)
    {
        int index = 0;
        foreach (CssStyleSheet sheet in sheets)
        {
            _rules.AddRange(sheet.PageRules.Select(rule => (rule, index)));
            index++;
        }
    }

    /// <summary>
    /// The rules that apply to a page (Paged Media 3, 4.2): a selector's name, if any, is the page's; :first is the
    /// document's first page; :left and :right its sides. In cascade order: the user agent's rules (sheet 0) first, then
    /// by specificity, then by order.
    /// </summary>
    public IEnumerable<(CssPageRule Rule, bool UserAgent, Specificity Specificity)> For(string? name, bool first, bool left)
    {
        var matched = new List<(CssPageRule Rule, int Sheet, Specificity Specificity)>();
        foreach (var (rule, sheet) in _rules)
        {
            if (rule.Selectors.Count == 0)
            {
                matched.Add((rule, sheet, default));
                continue;
            }

            Specificity? best = null;
            foreach (CssPageSelector selector in rule.Selectors)
            {
                bool matches = (selector.Name is null || selector.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    && selector.PseudoClasses.All(pseudo => pseudo switch { "first" => first, "left" => left, "right" => !left, _ => false });
                if (matches && (best is null || selector.Specificity.CompareTo(best.Value) > 0))
                {
                    best = selector.Specificity;
                }
            }

            if (best is { } specificity)
            {
                matched.Add((rule, sheet, specificity));
            }
        }

        return matched.OrderBy(m => m.Sheet == 0 ? 0 : 1).ThenBy(m => m.Specificity).ThenBy(m => m.Sheet).ThenBy(m => m.Rule.Order)
            .Select(m => (m.Rule, m.Sheet == 0, m.Specificity));
    }
}
