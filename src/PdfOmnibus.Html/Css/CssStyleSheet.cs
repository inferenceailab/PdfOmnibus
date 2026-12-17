namespace PdfOmnibus.Html.Css;

/// <summary>A style rule: its selectors and declarations, and where it stands among the rules of its origin.</summary>
internal sealed record CssStyleRule(List<CssSelector> Selectors, List<CssDeclaration> Declarations, int Order);

/// <summary>@page's selectors (CSS Paged Media 3, 4.1): a page name and :first, :left, :right, :blank.</summary>
internal sealed record CssPageSelector(string? Name, List<string> PseudoClasses)
{
    /// <summary>The specificity Paged Media gives: a name, then :first and :blank, then :left and :right.</summary>
    public Specificity Specificity => new(Name is null ? 0 : 1, PseudoClasses.Count(p => p is "first" or "blank"), PseudoClasses.Count(p => p is "left" or "right"));
}

/// <summary>An @page rule: its selectors, its declarations, and its margin boxes' (@top-center and the others).</summary>
internal sealed record CssPageRule(List<CssPageSelector> Selectors, List<CssDeclaration> Declarations, List<(string Box, List<CssDeclaration> Declarations)> MarginBoxes, int Order);

/// <summary>An @font-face rule: its descriptors, and the location its src URLs are relative to.</summary>
internal sealed record CssFontFaceRule(List<CssDeclaration> Descriptors, Uri? Location);

/// <summary>
/// A stylesheet as the cascade needs it (CSS Cascade 4): its style rules in order, @media resolved for the medium,
/// @import followed, CSS nesting flattened, and @page and @font-face rules apart. What it can't use is warned about
/// and skipped, as browsers skip it.
/// </summary>
internal sealed class CssStyleSheet
{
    private const int MaxImportDepth = 16;

    private static readonly HashSet<string> MarginBoxes =
    [
        "top-left-corner", "top-left", "top-center", "top-right", "top-right-corner",
        "bottom-left-corner", "bottom-left", "bottom-center", "bottom-right", "bottom-right-corner",
        "left-top", "left-middle", "left-bottom", "right-top", "right-middle", "right-bottom",
    ];

    private readonly CssMedia _media;
    private readonly Func<Uri, string?>? _load;
    private readonly HashSet<Uri> _imported = [];

    private CssStyleSheet(CssMedia media, Func<Uri, string?>? load)
    {
        _media = media;
        _load = load;
    }

    public List<CssStyleRule> Rules { get; } = [];

    public List<CssPageRule> PageRules { get; } = [];

    public List<CssFontFaceRule> FontFaces { get; } = [];

    /// <summary>@counter-style rules (CSS Counter Styles 3): each name's descriptors, the last rule of a name winning.</summary>
    public Dictionary<string, List<CssDeclaration>> CounterStyles { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Warnings { get; } = [];

    /// <summary>
    /// Reads a stylesheet for a medium; <paramref name="load"/> gives the text of the stylesheets it imports, by
    /// their address resolved against <paramref name="location"/> (null: imports are skipped, with a warning).
    /// </summary>
    public static CssStyleSheet Parse(string css, CssMedia? media = null, Uri? location = null, Func<Uri, string?>? load = null)
    {
        var sheet = new CssStyleSheet(media ?? new CssMedia(), load);
        if (location is not null)
        {
            sheet._imported.Add(location);
        }

        sheet.Add(CssParser.ParseStylesheet(css), location, depth: 0);
        return sheet;
    }

    private void Add(List<CssRule> rules, Uri? location, int depth)
    {
        bool importsAllowed = true;
        foreach (CssRule rule in rules)
        {
            switch (rule)
            {
                case CssAtRule { Name: var name } at when name.Equals("import", StringComparison.OrdinalIgnoreCase):
                    if (!importsAllowed)
                    {
                        Warnings.Add("An @import after other rules is ignored, as CSS says.");
                        break;
                    }

                    Import(at, location, depth);
                    break;
                case CssAtRule at:
                    if (!at.Name.Equals("charset", StringComparison.OrdinalIgnoreCase) && !at.Name.Equals("layer", StringComparison.OrdinalIgnoreCase))
                    {
                        importsAllowed = false;
                    }

                    AtRule(at, location, depth);
                    break;
                case CssQualifiedRule qualified:
                    importsAllowed = false;
                    StyleRule(qualified.Prelude, qualified.Block, null);
                    break;
            }
        }
    }

    // @import url [media]: the stylesheet it names, when its media match (CSS Cascade 4, 2.1).
    private void Import(CssAtRule rule, Uri? location, int depth)
    {
        List<CssComponent> prelude = [.. rule.Prelude.Where(v => !v.IsWhitespace)];
        string? address = prelude.FirstOrDefault() switch
        {
            CssToken { Kind: CssTokenKind.String or CssTokenKind.Url } token => token.Value,
            CssFunction { Name: var f } function when f.Equals("url", StringComparison.OrdinalIgnoreCase)
                => function.Arguments.OfType<CssToken>().FirstOrDefault(t => t.Kind == CssTokenKind.String)?.Value,
            _ => null,
        };
        if (address is null)
        {
            Warnings.Add("An @import without an address is ignored.");
            return;
        }

        if (!_media.Matches([.. rule.Prelude.SkipWhile(v => v.IsWhitespace).Skip(1)]))
        {
            return;
        }

        if (_load is null || !Uri.TryCreate(location, address, out Uri? target) && !Uri.TryCreate(address, UriKind.Absolute, out target))
        {
            Warnings.Add($"@import \"{address}\" is skipped: nothing loads stylesheets here.");
            return;
        }

        if (depth >= MaxImportDepth || !_imported.Add(target))
        {
            Warnings.Add($"@import \"{address}\" is skipped: it imports itself, or is imported too deep.");
            return;
        }

        string? css = _load(target);
        if (css is null)
        {
            Warnings.Add($"@import \"{address}\" is skipped: it can't be read.");
            return;
        }

        Add(CssParser.ParseStylesheet(css), target, depth + 1);
    }

    private void AtRule(CssAtRule rule, Uri? location, int depth)
    {
        string name = rule.Name.ToLowerInvariant();
        switch (name)
        {
            case "media":
                if (rule.Block is not null && _media.Matches(rule.Prelude))
                {
                    Add(CssParser.ParseRuleList(rule.Block), location, depth);
                }

                break;
            case "supports":
                // What PdfOmnibus can't do isn't asked for here: a condition is taken as met unless it is a negation.
                bool negated = rule.Prelude.FirstOrDefault(v => !v.IsWhitespace) is CssToken { Kind: CssTokenKind.Ident } first
                    && first.Value.Equals("not", StringComparison.OrdinalIgnoreCase);
                if (rule.Block is not null && !negated)
                {
                    Add(CssParser.ParseRuleList(rule.Block), location, depth);
                }

                break;
            case "layer":
                if (rule.Block is not null)
                {
                    Add(CssParser.ParseRuleList(rule.Block), location, depth); // layers' order isn't kept: their rules count as unlayered
                }

                break;
            case "page":
                Page(rule);
                break;
            case "font-face":
                FontFaces.Add(new CssFontFaceRule([.. CssParser.ParseDeclarationList(rule.Block ?? []).OfType<CssDeclaration>()], location));
                break;
            case "counter-style":
                if (rule.Prelude.FirstOrDefault(v => !v.IsWhitespace) is CssToken { Kind: CssTokenKind.Ident } counter
                    && counter.Value.ToLowerInvariant() is not ("none" or "inherit" or "initial" or "unset" or "default"))
                {
                    CounterStyles[counter.Value] = [.. CssParser.ParseDeclarationList(rule.Block ?? []).OfType<CssDeclaration>()];
                }

                break;
            case "charset" or "namespace":
                break;
            default:
                Warnings.Add($"@{name} isn't supported: its rules are ignored.");
                break;
        }
    }

    // A style rule, and the rules nested in it (CSS Nesting 1): & stands for the parent, or a descendant of it is meant.
    private void StyleRule(List<CssComponent> prelude, List<CssComponent> block, List<CssComponent>? parent)
    {
        List<CssComponent> selectorText = parent is null ? prelude : Nest(prelude, parent);
        List<CssSelector>? selectors = CssSelectorParser.Parse(selectorText);
        if (selectors is null)
        {
            Warnings.Add($"A rule whose selector isn't valid, or isn't supported, is ignored: {Text(prelude).Trim()}");
            return;
        }

        var declarations = new List<CssDeclaration>();
        var nested = new List<object>();
        foreach (object item in CssParser.ParseBlockContents(block))
        {
            if (item is CssDeclaration declaration)
            {
                declarations.Add(declaration);
            }
            else
            {
                nested.Add(item);
            }
        }

        Rules.Add(new CssStyleRule(selectors, declarations, Rules.Count));
        foreach (object item in nested)
        {
            switch (item)
            {
                case CssQualifiedRule child:
                    StyleRule(child.Prelude, child.Block, selectorText);
                    break;
                case CssAtRule { Name: var name, Block: { } inner } at when name.Equals("media", StringComparison.OrdinalIgnoreCase):
                    if (_media.Matches(at.Prelude))
                    {
                        StyleRule(selectorText, inner, null);
                    }

                    break;
            }
        }
    }

    // A nested rule's selector: & replaced by :is(parent), or the parent and a descendant combinator put in front.
    private static List<CssComponent> Nest(List<CssComponent> prelude, List<CssComponent> parent)
    {
        var result = new List<CssComponent>();
        var part = new List<CssComponent>();
        void Flush()
        {
            bool explicitParent = part.Exists(v => v is CssToken t && t.IsDelim('&'));
            if (!explicitParent)
            {
                result.AddRange([new CssToken(CssTokenKind.Colon), new CssFunction("is", parent), new CssToken(CssTokenKind.Whitespace)]);
            }

            foreach (CssComponent value in part)
            {
                result.AddRange(value is CssToken t && t.IsDelim('&') ? [new CssToken(CssTokenKind.Colon), new CssFunction("is", parent)] : [value]);
            }
        }

        foreach (CssComponent value in prelude)
        {
            if (value is CssToken { Kind: CssTokenKind.Comma })
            {
                Flush();
                result.Add(value);
                part = [];
            }
            else
            {
                part.Add(value);
            }
        }

        Flush();
        return result;
    }

    // @page [name][:first|:left|:right|:blank]* { declarations; @top-center { ... } ... }
    private void Page(CssAtRule rule)
    {
        var selectors = new List<CssPageSelector>();
        var current = new List<CssComponent>();
        foreach (CssComponent value in rule.Prelude.Append(new CssToken(CssTokenKind.Comma)))
        {
            if (value is not CssToken { Kind: CssTokenKind.Comma })
            {
                if (!value.IsWhitespace)
                {
                    current.Add(value);
                }

                continue;
            }

            if (PageSelector(current) is not { } selector)
            {
                Warnings.Add($"An @page rule whose selector isn't valid is ignored: {Text(rule.Prelude).Trim()}");
                return;
            }

            if (current.Count > 0 || selectors.Count == 0)
            {
                selectors.Add(selector);
            }

            current = [];
        }

        var declarations = new List<CssDeclaration>();
        var boxes = new List<(string, List<CssDeclaration>)>();
        foreach (object item in CssParser.ParseDeclarationList(rule.Block ?? []))
        {
            if (item is CssDeclaration declaration)
            {
                declarations.Add(declaration);
            }
            else if (item is CssAtRule box && MarginBoxes.Contains(box.Name.ToLowerInvariant()))
            {
                boxes.Add((box.Name.ToLowerInvariant(), [.. CssParser.ParseDeclarationList(box.Block ?? []).OfType<CssDeclaration>()]));
            }
        }

        PageRules.Add(new CssPageRule(selectors, declarations, boxes, PageRules.Count));
    }

    private static CssPageSelector? PageSelector(List<CssComponent> values)
    {
        int i = 0;
        string? name = null;
        if (i < values.Count && values[i] is CssToken { Kind: CssTokenKind.Ident } ident)
        {
            name = ident.Value;
            i++;
        }

        var pseudo = new List<string>();
        while (i + 1 < values.Count && values[i] is CssToken { Kind: CssTokenKind.Colon } && values[i + 1] is CssToken { Kind: CssTokenKind.Ident } p
            && p.Value.ToLowerInvariant() is "first" or "left" or "right" or "blank")
        {
            pseudo.Add(p.Value.ToLowerInvariant());
            i += 2;
        }

        return i == values.Count ? new CssPageSelector(name, pseudo) : null;
    }

    internal static string Text(IEnumerable<CssComponent> values) => string.Concat(values.Select(v => v switch
    {
        CssFunction f => $"{f.Name}({Text(f.Arguments)})",
        CssBlock b => b.Open switch { '(' => $"({Text(b.Content)})", '[' => $"[{Text(b.Content)}]", _ => $"{{{Text(b.Content)}}}" },
        CssToken { Kind: CssTokenKind.Colon } => ":",
        CssToken { Kind: CssTokenKind.Comma } => ",",
        _ => v.ToString(),
    }));
}
