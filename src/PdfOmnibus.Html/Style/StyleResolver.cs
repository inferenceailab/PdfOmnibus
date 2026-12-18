using System.Reflection;
using System.Text;
using PdfOmnibus.Html.Css;

namespace PdfOmnibus.Html.Style;

/// <summary>The computed styles of an element and of its pseudo-elements (before, after, marker, footnote-call, ...).</summary>
internal sealed record ElementStyles(ComputedStyle Element, IReadOnlyDictionary<string, ComputedStyle> PseudoElements);

/// <summary>
/// The cascade (CSS Cascade 4): every element's declarations from the user-agent stylesheet, HTML's presentational
/// hints, the author's stylesheets and style attributes, sorted by origin and importance, then specificity, then
/// order; var() substituted; each property computed from what won, inherited, or initial.
/// </summary>
internal sealed class StyleResolver
{
    // Origins and importance, lowest first (CSS Cascade 4, 6.2); hints are author-level with no specificity (HTML, 15.3.1).
    private enum Tier
    {
        UserAgent,
        Hints,
        Author,
        StyleAttribute,
        AuthorImportant,
        StyleAttributeImportant,
        UserAgentImportant,
    }

    private static readonly Lazy<CssStyleSheet> UserAgentSheet = new(() => CssStyleSheet.Parse(ReadUserAgent()));

    // Computed first: the others' lengths and colors depend on them.
    private static readonly string[] Order = ["font-size", "font-weight", "color"];

    private readonly List<CompiledRule> _rules = [];
    private readonly Dictionary<HtmlElement, ElementStyles> _styles = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> _warned = [];
    private readonly (double Width, double Height) _page;
    private int _order;
    private double _rootFontSize = 12;

    /// <param name="sheets">The author's stylesheets, in document order.</param>
    /// <param name="page">The page area in points, for vw and vh.</param>
    public StyleResolver(IEnumerable<CssStyleSheet> sheets, (double Width, double Height)? page = null)
    {
        _page = page ?? (595.28 - 112.5, 841.89 - 112.5);
        Compile(UserAgentSheet.Value, userAgent: true);
        foreach (CssStyleSheet sheet in sheets)
        {
            Compile(sheet, userAgent: false);
            foreach (string warning in sheet.Warnings)
            {
                Warn(warning);
            }
        }
    }

    public List<string> Warnings { get; } = [];

    /// <summary>The user-agent stylesheet's page rules and counter styles, before the author's.</summary>
    public static CssStyleSheet UserAgent => UserAgentSheet.Value;

    private sealed record Declaration(string Name, List<CssComponent> Value, bool Important, bool Pending);

    private sealed record CompiledRule(CssSelector Selector, bool UserAgent, Specificity Specificity, int Order, List<Declaration> Declarations);

    private void Compile(CssStyleSheet sheet, bool userAgent)
    {
        foreach (CssStyleRule rule in sheet.Rules)
        {
            List<Declaration> declarations = Expand(rule.Declarations, warn: !userAgent);
            int order = _order++;
            foreach (CssSelector selector in rule.Selectors)
            {
                _rules.Add(new CompiledRule(selector, userAgent, selector.Specificity, order, declarations));
            }
        }
    }

    // Declarations as longhands, checked against their grammars; those with var() kept for later, custom ones as they are.
    private List<Declaration> Expand(IEnumerable<CssDeclaration> declarations, bool warn)
    {
        var result = new List<Declaration>();
        foreach (CssDeclaration declaration in declarations)
        {
            if (declaration.Name.StartsWith("--", StringComparison.Ordinal))
            {
                result.Add(new Declaration(declaration.Name, declaration.Value, declaration.Important, Pending: false));
                continue;
            }

            // Decorations left out of print still need a warning, including values supplied by var().
            if (declaration.Name is "opacity" or "box-shadow" or "text-shadow" or "border-radius"
                or "border-top-left-radius" or "border-top-right-radius" or "border-bottom-left-radius" or "border-bottom-right-radius")
            {
                if (warn && !DecoratesNothing(declaration))
                {
                    Warn($"The property {declaration.Name} isn't supported: it is ignored.");
                }

                continue;
            }

            // Keep the shorthand's original spelling for the layout error if either longhand wins.
            if (HasVar(declaration.Value) || (declaration.Name == "columns" && CssShorthands.Expand(declaration.Name, declaration.Value) is not null))
            {
                result.Add(new Declaration(declaration.Name, declaration.Value, declaration.Important, Pending: true));
                continue;
            }

            if (CssProperties.Ignored.Contains(declaration.Name) || declaration.Name.StartsWith('-'))
            {
                continue;
            }

            List<(string Name, List<CssComponent> Value)>? longhands = CssShorthands.Expand(declaration.Name, declaration.Value);
            if (longhands is null)
            {
                if (warn && !CssProperties.LayoutModes.Contains(declaration.Name))
                {
                    Warn(CssShorthands.Longhands(declaration.Name) is null && !CssProperties.Longhands.ContainsKey(declaration.Name)
                        ? $"The property {declaration.Name} isn't supported: it is ignored."
                        : $"\"{declaration.Name}: {CssStyleSheet.Text(declaration.Value).Trim()}\" isn't valid: it is ignored.");
                }

                continue;
            }

            foreach (var (name, value) in longhands)
            {
                if (IsWideKeyword(value) || CssProperties.Longhands[name].Compute(value, ComputeContext.Validation) is not null)
                {
                    result.Add(new Declaration(name, value, declaration.Important, Pending: false));
                }
                else if (warn)
                {
                    Warn($"\"{declaration.Name}: {CssStyleSheet.Text(declaration.Value).Trim()}\" isn't valid: it is ignored.");
                }
            }
        }

        return result;
    }

    // Values that ask for no decoration, as style sheets write to undo one: opacity 1, no shadow, square corners.
    private static bool DecoratesNothing(CssDeclaration declaration)
    {
        List<CssComponent> tokens = CssValueReader.Tokens(declaration.Value);
        return IsWideKeyword(declaration.Value) || (declaration.Name == "opacity"
            ? tokens is [CssToken { Kind: CssTokenKind.Number, Number: >= 1 } or CssToken { Kind: CssTokenKind.Percentage, Number: >= 100 }]
            : tokens is [var only] && CssValueReader.Keyword(only) == "none"
                || (declaration.Name.EndsWith("radius", StringComparison.Ordinal) && tokens.All(t => t is CssToken { Number: 0, Kind: CssTokenKind.Number or CssTokenKind.Dimension or CssTokenKind.Percentage })));
    }

    private void Warn(string warning)
    {
        if (_warned.Add(warning) && Warnings.Count < 200)
        {
            Warnings.Add(warning);
        }
    }

    private static bool HasVar(List<CssComponent> values) => values.Exists(v => v switch
    {
        CssFunction f => f.Name.Equals("var", StringComparison.OrdinalIgnoreCase) || HasVar(f.Arguments),
        CssBlock b => HasVar(b.Content),
        _ => false,
    });

    private static bool IsWideKeyword(List<CssComponent> value) =>
        CssValueReader.Tokens(value) is [var only] && CssValueReader.Keyword(only) is "inherit" or "initial" or "unset" or "revert" or "revert-layer";

    /// <summary>The styles of every element of the document, computed from the root down.</summary>
    public void Resolve(HtmlDocument document)
    {
        if (document.DocumentElement is { } root)
        {
            Resolve(root, null);
        }
    }

    public ElementStyles Styles(HtmlElement element) => _styles[element];

    /// <summary>
    /// A page context's or margin box's style (CSS Paged Media 3, 4.4 and 5.4): the declarations of the rules given,
    /// each the user agent's or the author's, with its specificity and order, through the cascade; inheriting from
    /// <paramref name="parent"/>, the root element's style for a page, the page's for a margin box.
    /// </summary>
    public ComputedStyle Context(IEnumerable<(List<CssDeclaration> Declarations, bool UserAgent, Specificity Specificity, int Order)> rules, ComputedStyle parent)
    {
        var declarations = new List<(Tier Tier, Specificity Specificity, int Order, Declaration Declaration)>();
        foreach (var (list, userAgent, specificity, order) in rules)
        {
            foreach (Declaration declaration in Expand(list, warn: true))
            {
                Tier tier = (userAgent, declaration.Important) switch
                {
                    (true, false) => Tier.UserAgent,
                    (true, true) => Tier.UserAgentImportant,
                    (false, false) => Tier.Author,
                    _ => Tier.AuthorImportant,
                };
                declarations.Add((tier, specificity, order, declaration));
            }
        }

        return Compute(declarations, parent);
    }

    private void Resolve(HtmlElement element, ComputedStyle? parent)
    {
        // Every matching rule's declarations, by the pseudo-element they are for ("" for the element itself).
        var matched = new Dictionary<string, List<(Tier Tier, Specificity Specificity, int Order, Declaration Declaration)>>();
        void Match(string pseudo, Tier tier, Specificity specificity, int order, Declaration declaration)
        {
            if (!matched.TryGetValue(pseudo, out var list))
            {
                matched[pseudo] = list = [];
            }

            list.Add((tier, specificity, order, declaration));
        }

        foreach (CompiledRule rule in _rules)
        {
            if (!rule.Selector.Matches(element))
            {
                continue;
            }

            foreach (Declaration declaration in rule.Declarations)
            {
                Tier tier = (rule.UserAgent, declaration.Important) switch
                {
                    (true, false) => Tier.UserAgent,
                    (true, true) => Tier.UserAgentImportant,
                    (false, false) => Tier.Author,
                    _ => Tier.AuthorImportant,
                };
                Match(rule.Selector.PseudoElement ?? "", tier, rule.Specificity, rule.Order, declaration);
            }
        }

        foreach (Declaration hint in Expand(PresentationalHints.Of(element), warn: false))
        {
            Match("", Tier.Hints, default, 0, hint);
        }

        if (element.GetAttribute("style") is { } style)
        {
            foreach (Declaration declaration in Expand(CssParser.ParseDeclarationList(style).OfType<CssDeclaration>(), warn: true))
            {
                Match("", declaration.Important ? Tier.StyleAttributeImportant : Tier.StyleAttribute, default, int.MaxValue, declaration);
            }
        }

        var declared = matched.GetValueOrDefault("") ?? [];
        ComputedStyle own = Compute(declared, parent);
        if (element.Namespace == HtmlNamespace.Svg)
        {
            own.Given = [.. declared.Where(d => d.Tier is Tier.Author or Tier.StyleAttribute or Tier.AuthorImportant or Tier.StyleAttributeImportant).SelectMany(d => Longhands(d.Declaration)).Distinct()];
        }

        if (parent is null)
        {
            _rootFontSize = own.FontSize;
        }

        var pseudos = new Dictionary<string, ComputedStyle>(StringComparer.Ordinal);
        foreach (var (pseudo, list) in matched)
        {
            if (pseudo.Length > 0 && (pseudo != "marker" || own.Display.Contains("list-item", StringComparison.Ordinal)))
            {
                pseudos[pseudo] = Compute(list, own);
            }
        }

        if (own.Display.Contains("list-item", StringComparison.Ordinal) && !pseudos.ContainsKey("marker"))
        {
            pseudos["marker"] = Compute([], own);
        }

        _styles[element] = new ElementStyles(own, pseudos);
        foreach (HtmlElement child in element.Children.OfType<HtmlElement>())
        {
            Resolve(child, own);
        }
    }

    // The cascade's winners, then every property computed (CSS Cascade 4, 4).
    private ComputedStyle Compute(List<(Tier Tier, Specificity Specificity, int Order, Declaration Declaration)> declarations, ComputedStyle? parent)
    {
        var winners = new Dictionary<string, Declaration>(StringComparer.Ordinal);
        foreach (var (_, _, _, declaration) in declarations.OrderBy(d => d.Tier).ThenBy(d => d.Specificity).ThenBy(d => d.Order))
        {
            foreach (string name in Longhands(declaration))
            {
                winners[name] = declaration;
            }
        }

        var style = new ComputedStyle(parent);
        foreach (var (name, value) in parent?.Custom ?? [])
        {
            style.Custom[name] = value;
        }

        foreach (var (name, declaration) in winners.Where(w => w.Key.StartsWith("--", StringComparison.Ordinal)))
        {
            if (Substitute(declaration.Value, style.Custom, 0) is { } value)
            {
                style.Custom[name] = value;
            }
            else
            {
                style.Custom.Remove(name);
            }
        }

        var context = new ComputeContext { Parent = parent, FontSize = parent?.FontSize ?? 12, RootFontSize = _rootFontSize, Page = _page, Color = parent?.Color("color") ?? CssColor.Black };
        foreach (string name in Order.Concat(CssProperties.Longhands.Keys.Except(Order)))
        {
            CssProperty property = CssProperties.Longhands[name];
            List<CssComponent>? value = winners.TryGetValue(name, out Declaration? winner) ? Value(winner, name, style.Custom) : null;
            style[name] = Resolve(property, value, context, parent);
            if (name == "font-size")
            {
                context.FontSize = style.FontSize;
            }
            else if (name == "color")
            {
                context.Color = style.Color("color");
            }
        }

        // The transform or columns asked for, as they were written. A count of 1 is one column whatever its width (CSS Multicol 1, 3.4).
        string? Requested(string name) => style[name] is not StringValue request ? null
            : winners.GetValueOrDefault(name) is { Name: "columns" } shorthand && Substitute(shorthand.Value, style.Custom, 0) is { } columns
                ? $"columns: {CssStyleSheet.Text(columns).Trim()}"
                : $"{name}: {request.Text}";
        style.UnsupportedLayout = Requested("transform") ?? (style["column-count"] is NumberValue ? null : Requested("column-count") ?? Requested("column-width"));

        // A border without a style has no width (CSS 2.1, 8.5.1); floated, positioned and root boxes are blocks (9.7).
        foreach (string side in new[] { "top", "right", "bottom", "left" })
        {
            if (style.Keyword($"border-{side}-style") is "none" or "hidden")
            {
                style[$"border-{side}-width"] = LengthValue.Zero;
            }
        }

        if (parent is null || style.Keyword("float") is "left" or "right" || style.Keyword("position") is "absolute" or "fixed")
        {
            style["display"] = new KeywordValue(style.Display switch
            {
                "inline" or "inline-block" or "run-in" or "table-row-group" or "table-column" or "table-column-group" or "table-header-group"
                    or "table-footer-group" or "table-row" or "table-cell" or "table-caption" => "block",
                "inline-table" => "table",
                "inline-flex" => "flex",
                "inline-grid" => "grid",
                "inline list-item" => "list-item",
                var other => other,
            });
        }

        return style;
    }

    // What a declaration sets: a shorthand waiting for var() stands for each of its longhands.
    private static IEnumerable<string> Longhands(Declaration declaration) =>
        declaration.Pending && CssShorthands.Longhands(declaration.Name) is { } longhands ? longhands : [declaration.Name];

    // A declaration's value for one longhand: var() substituted, and a shorthand split; null when that fails.
    private static List<CssComponent>? Value(Declaration declaration, string longhand, Dictionary<string, List<CssComponent>> custom)
    {
        if (!declaration.Pending)
        {
            return declaration.Value;
        }

        if (Substitute(declaration.Value, custom, 0) is not { } substituted)
        {
            return null;
        }

        return CssShorthands.Expand(declaration.Name, substituted)?.FirstOrDefault(l => l.Name == longhand).Value;
    }

    // var(--name, fallback) replaced by the custom property's value (CSS Variables 1, 3); null when one is missing
    // without a fallback, or they refer to each other in a loop.
    private static List<CssComponent>? Substitute(List<CssComponent> values, Dictionary<string, List<CssComponent>> custom, int depth)
    {
        if (depth > 16)
        {
            return null;
        }

        var result = new List<CssComponent>();
        foreach (CssComponent value in values)
        {
            switch (value)
            {
                case CssFunction f when f.Name.Equals("var", StringComparison.OrdinalIgnoreCase):
                    List<CssComponent> arguments = f.Arguments;
                    int comma = arguments.FindIndex(a => a is CssToken { Kind: CssTokenKind.Comma });
                    string? name = (comma < 0 ? arguments : arguments[..comma]).OfType<CssToken>().FirstOrDefault(t => t.Kind == CssTokenKind.Ident)?.Value;
                    List<CssComponent>? replacement = name is not null && custom.TryGetValue(name, out var found) ? found : comma >= 0 ? arguments[(comma + 1)..] : null;
                    if (replacement is null || Substitute(replacement, custom, depth + 1) is not { } resolved)
                    {
                        return null;
                    }

                    result.AddRange(resolved);
                    break;
                case CssFunction f:
                    if (Substitute(f.Arguments, custom, depth) is not { } args)
                    {
                        return null;
                    }

                    result.Add(new CssFunction(f.Name, args));
                    break;
                case CssBlock b:
                    if (Substitute(b.Content, custom, depth) is not { } content)
                    {
                        return null;
                    }

                    result.Add(new CssBlock(b.Open, content));
                    break;
                default:
                    result.Add(value);
                    break;
            }
        }

        return result;
    }

    // The specified value's computed value; the CSS-wide keywords; inheritance and initial values when none is given
    // or the given one turns out invalid once var() is substituted.
    private static CssValue Resolve(CssProperty property, List<CssComponent>? value, ComputeContext context, ComputedStyle? parent)
    {
        CssValue Initial() => property.Compute(property.InitialTokens, context) ?? new KeywordValue(property.Initial);

        CssValue Inherited() => parent is not null && parent.Has(property.Name) ? parent[property.Name] : Initial();

        if (value is null)
        {
            return property.Inherited ? Inherited() : Initial();
        }

        if (CssValueReader.Tokens(value) is [var only] && CssValueReader.Keyword(only) is { } keyword && keyword is "inherit" or "initial" or "unset" or "revert" or "revert-layer")
        {
            return keyword switch
            {
                "inherit" => Inherited(),
                "initial" => Initial(),
                _ => property.Inherited ? Inherited() : Initial(),
            };
        }

        return property.Compute(value, context) ?? (property.Inherited ? Inherited() : Initial());
    }

    private static string ReadUserAgent()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("PdfOmnibus.Html.Style.UserAgent.css")
            ?? throw new InvalidOperationException("The user-agent stylesheet is missing from the assembly.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// The author's stylesheets of a document, in its order (HTML, 4.2.6): &lt;style&gt; elements, and &lt;link
    /// rel=stylesheet&gt; ones through <paramref name="load"/>, those whose media don't match left out.
    /// </summary>
    public static List<CssStyleSheet> DocumentSheets(HtmlDocument document, CssMedia media, Uri? location, Func<Uri, string?>? load, List<string> warnings)
    {
        var sheets = new List<CssStyleSheet>();
        Uri? baseUri = document.Descendants().FirstOrDefault(e => e.Is("base") && e.GetAttribute("href") is not null) is { } baseElement
            && Uri.TryCreate(location, baseElement.GetAttribute("href"), out Uri? resolved) ? resolved : location;
        foreach (HtmlElement element in document.Descendants())
        {
            if (element.Is("style") && (element.GetAttribute("media") is not { } styleMedia || media.Matches(styleMedia)))
            {
                sheets.Add(CssStyleSheet.Parse(element.TextContent, media, baseUri, load));
            }
            else if (element.Is("link") && element.GetAttribute("rel") is { } rel
                && rel.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries).Any(r => r.Equals("stylesheet", StringComparison.OrdinalIgnoreCase))
                && !rel.Contains("alternate", StringComparison.OrdinalIgnoreCase)
                && element.GetAttribute("href") is { } href
                && (element.GetAttribute("media") is not { } linkMedia || media.Matches(linkMedia)))
            {
                if (load is null || !Uri.TryCreate(baseUri, href, out Uri? target) || load(target) is not { } css)
                {
                    warnings.Add($"The stylesheet \"{href}\" can't be read: it is left out.");
                    continue;
                }

                sheets.Add(CssStyleSheet.Parse(css, media, target, load));
            }
        }

        return sheets;
    }
}
