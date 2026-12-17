namespace PdfOmnibus.Html.Css;

/// <summary>
/// Reads selectors from a rule's prelude (Selectors 4): a list of complex selectors, invalid as a whole when one of
/// them is, as the standard has it, but inside :is() and :where(), which forgive.
/// </summary>
internal static class CssSelectorParser
{
    // Those of CSS Pseudo-Elements 4, and GCPM's footnote-call and footnote-marker; WeasyPrint's note-* ones too, so
    // that its user-agent stylesheet reads whole.
    private static readonly HashSet<string> PseudoElements =
    [
        "before", "after", "marker", "first-line", "first-letter", "placeholder", "selection", "backdrop", "file-selector-button",
        "footnote-call", "footnote-marker", "note-call", "note-marker", "note-callback",
    ];

    /// <summary>A selector list; null when it is invalid.</summary>
    public static List<CssSelector>? Parse(List<CssComponent> values) => ParseList(values, forgiving: false, relations: null);

    public static List<CssSelector>? Parse(string css) => Parse(CssParser.ComponentValues(css));

    private static List<CssSelector>? ParseList(List<CssComponent> values, bool forgiving, List<char>? relations)
    {
        var selectors = new List<CssSelector>();
        foreach (List<CssComponent> part in Split(values))
        {
            CssSelector? selector = ParseComplex(part, relations is not null, out char relation);
            if (selector is null)
            {
                if (forgiving)
                {
                    continue;
                }

                return null;
            }

            selectors.Add(selector);
            relations?.Add(relation);
        }

        return selectors.Count > 0 || forgiving ? selectors : null;
    }

    // The comma-separated parts of a list, white space around them dropped.
    private static IEnumerable<List<CssComponent>> Split(List<CssComponent> values)
    {
        var part = new List<CssComponent>();
        foreach (CssComponent value in values)
        {
            if (value is CssToken { Kind: CssTokenKind.Comma })
            {
                yield return Trim(part);
                part = [];
            }
            else
            {
                part.Add(value);
            }
        }

        yield return Trim(part);
    }

    private static List<CssComponent> Trim(List<CssComponent> values)
    {
        int start = values.FindIndex(v => !v.IsWhitespace), end = values.FindLastIndex(v => !v.IsWhitespace);
        return start < 0 ? [] : values[start..(end + 1)];
    }

    private static CssSelector? ParseComplex(List<CssComponent> values, bool relative, out char relation)
    {
        relation = ' ';
        int i = 0;
        if (values.Count == 0)
        {
            return null;
        }

        if (relative && values[0] is CssToken token && (token.IsDelim('>') || token.IsDelim('+') || token.IsDelim('~')))
        {
            relation = token.Value[0];
            i++;
            SkipWhitespace(values, ref i);
        }

        var compounds = new List<CssCompound>();
        var combinators = new List<char>();
        string? pseudoElement = null;
        while (true)
        {
            if (pseudoElement is not null || ParseCompound(values, ref i, out pseudoElement) is not { } compound)
            {
                return null; // a pseudo-element ends the selector; an empty or invalid compound makes it invalid
            }

            compounds.Add(compound);
            bool space = SkipWhitespace(values, ref i);
            if (i >= values.Count)
            {
                return new CssSelector(compounds, combinators, pseudoElement);
            }

            if (values[i] is CssToken c && (c.IsDelim('>') || c.IsDelim('+') || c.IsDelim('~')))
            {
                combinators.Add(c.Value[0]);
                i++;
                SkipWhitespace(values, ref i);
            }
            else if (space)
            {
                combinators.Add(' ');
            }
            else
            {
                return null;
            }

            if (pseudoElement is not null)
            {
                return null;
            }
        }
    }

    private static bool SkipWhitespace(List<CssComponent> values, ref int i)
    {
        int start = i;
        while (i < values.Count && values[i].IsWhitespace)
        {
            i++;
        }

        return i > start;
    }

    private static CssCompound? ParseCompound(List<CssComponent> values, ref int i, out string? pseudoElement)
    {
        pseudoElement = null;
        string? type = null;
        bool any = false;
        if (i < values.Count && values[i] is CssToken { Kind: CssTokenKind.Ident } name)
        {
            type = name.Value;
            any = true;
            i++;
        }
        else if (i < values.Count && values[i] is CssToken star && star.IsDelim('*'))
        {
            any = true;
            i++;
        }

        if (i < values.Count && values[i] is CssToken bar && bar.IsDelim('|'))
        {
            return null; // namespace prefixes: HTML documents don't need them
        }

        var conditions = new List<CssCondition>();
        while (i < values.Count)
        {
            CssComponent value = values[i];
            if (value.IsWhitespace || value is CssToken { Kind: CssTokenKind.Comma } || value is CssToken t && (t.IsDelim('>') || t.IsDelim('+') || t.IsDelim('~')))
            {
                break;
            }

            if (pseudoElement is not null)
            {
                return null; // nothing may follow a pseudo-element here
            }

            i++;
            switch (value)
            {
                case CssToken { Kind: CssTokenKind.Hash, IsId: true } hash:
                    conditions.Add(new IdCondition(hash.Value));
                    break;
                case CssToken dot when dot.IsDelim('.') && i < values.Count && values[i] is CssToken { Kind: CssTokenKind.Ident } className:
                    conditions.Add(new ClassCondition(className.Value));
                    i++;
                    break;
                case CssBlock { Open: '[' } block when ParseAttribute(block.Content) is { } attribute:
                    conditions.Add(attribute);
                    break;
                case CssToken { Kind: CssTokenKind.Colon }:
                    if (i < values.Count && values[i] is CssToken { Kind: CssTokenKind.Colon })
                    {
                        i++;
                        if (i < values.Count && values[i] is CssToken { Kind: CssTokenKind.Ident } element && PseudoElements.Contains(element.Value.ToLowerInvariant()))
                        {
                            pseudoElement = element.Value.ToLowerInvariant();
                            i++;
                            break;
                        }

                        return null;
                    }

                    if (i >= values.Count)
                    {
                        return null;
                    }

                    CssCondition? pseudoClass = ParsePseudoClass(values[i++], out string? legacy);
                    if (pseudoClass is not null)
                    {
                        conditions.Add(pseudoClass);
                    }
                    else if (legacy is not null)
                    {
                        pseudoElement = legacy; // :before, :after, :first-line, :first-letter, as CSS 2 wrote them
                    }
                    else
                    {
                        return null;
                    }

                    break;
                default:
                    return null;
            }

            any = true;
        }

        return any || pseudoElement is not null ? new CssCompound(type, conditions) : null;
    }

    // [name], [name op value], [name op value i|s] (Selectors 4, 6).
    private static AttributeCondition? ParseAttribute(List<CssComponent> content)
    {
        int i = 0;
        SkipWhitespace(content, ref i);
        if (i >= content.Count || content[i++] is not CssToken { Kind: CssTokenKind.Ident } name)
        {
            return null;
        }

        SkipWhitespace(content, ref i);
        if (i >= content.Count)
        {
            return new AttributeCondition(name.Value, null, "", null);
        }

        string? op = content[i++] switch
        {
            CssToken token when token.IsDelim('=') => "=",
            CssToken { Kind: CssTokenKind.IncludeMatch } => "~=",
            CssToken { Kind: CssTokenKind.DashMatch } => "|=",
            CssToken { Kind: CssTokenKind.PrefixMatch } => "^=",
            CssToken { Kind: CssTokenKind.SuffixMatch } => "$=",
            CssToken { Kind: CssTokenKind.SubstringMatch } => "*=",
            _ => null,
        };
        SkipWhitespace(content, ref i);
        if (op is null || i >= content.Count || content[i++] is not CssToken { Kind: CssTokenKind.Ident or CssTokenKind.String } value)
        {
            return null;
        }

        SkipWhitespace(content, ref i);
        bool? ignoreCase = null;
        if (i < content.Count && content[i] is CssToken { Kind: CssTokenKind.Ident } flag && flag.Value.ToLowerInvariant() is "i" or "s")
        {
            ignoreCase = flag.Value.Equals("i", StringComparison.OrdinalIgnoreCase);
            i++;
            SkipWhitespace(content, ref i);
        }

        return i == content.Count ? new AttributeCondition(name.Value, op, value.Value, ignoreCase) : null;
    }

    private static CssCondition? ParsePseudoClass(CssComponent value, out string? legacyElement)
    {
        legacyElement = null;
        if (value is CssToken { Kind: CssTokenKind.Ident } ident)
        {
            string name = ident.Value.ToLowerInvariant();
            if (name is "before" or "after" or "first-line" or "first-letter")
            {
                legacyElement = name;
                return null;
            }

            return PseudoClassCondition.Known.Contains(name) ? new PseudoClassCondition(name) : null;
        }

        if (value is not CssFunction function)
        {
            return null;
        }

        List<CssComponent> arguments = Trim(function.Arguments);
        switch (function.Name.ToLowerInvariant())
        {
            case "not":
                return ParseList(arguments, forgiving: false, relations: null) is { } not ? new LogicalCondition("not", not) : null;
            case "is" or "matches" or "-webkit-any":
                return new LogicalCondition("is", ParseList(arguments, forgiving: true, relations: null)!);
            case "where":
                return new LogicalCondition("where", ParseList(arguments, forgiving: true, relations: null)!);
            case "has":
                var relations = new List<char>();
                return ParseList(arguments, forgiving: false, relations) is { } has ? new LogicalCondition("has", has, relations) : null;
            case "nth-child" or "nth-last-child" or "nth-of-type" or "nth-last-of-type":
                bool ofType = function.Name.EndsWith("of-type", StringComparison.OrdinalIgnoreCase);
                int of = ofType ? -1 : arguments.FindIndex(v => v is CssToken { Kind: CssTokenKind.Ident } t && t.Value.Equals("of", StringComparison.OrdinalIgnoreCase));
                List<CssSelector>? selectors = null;
                if (of >= 0)
                {
                    selectors = ParseList(arguments[(of + 1)..], forgiving: false, relations: null);
                    if (selectors is null)
                    {
                        return null;
                    }
                }

                return CssAnB.Parse(of >= 0 ? arguments[..of] : arguments) is var (a, b)
                    ? new NthCondition(a, b, function.Name.Contains("last", StringComparison.OrdinalIgnoreCase), ofType, selectors)
                    : null;
            case "lang":
                List<string> ranges = [.. Split(arguments).Select(part => part is [CssToken { Kind: CssTokenKind.Ident or CssTokenKind.String } range] ? range.Value : "")];
                return ranges.TrueForAll(r => r.Length > 0) ? new LangCondition(ranges) : null;
            case "dir":
                return arguments is [CssToken { Kind: CssTokenKind.Ident } direction] && direction.Value.ToLowerInvariant() is "ltr" or "rtl"
                    ? new DirectionCondition(direction.Value.ToLowerInvariant())
                    : null;
            default:
                return null;
        }
    }
}

/// <summary>:dir() (Selectors 4, 7.1): the direction of the nearest dir attribute, left to right without one.</summary>
internal sealed class DirectionCondition(string direction) : CssCondition
{
    public override bool Matches(HtmlElement element)
    {
        for (HtmlNode? node = element; node is HtmlElement e; node = e.Parent)
        {
            string? dir = e.GetAttribute("dir")?.ToLowerInvariant();
            if (dir is "ltr" or "rtl")
            {
                return dir == direction;
            }
        }

        return direction == "ltr";
    }
}

/// <summary>The An+B microsyntax (CSS Syntax 3, 6): which positions :nth-child() and its kin pick.</summary>
internal static class CssAnB
{
    public static (int A, int B)? Parse(List<CssComponent> values)
    {
        List<CssComponent> tokens = [.. values.Where(v => !v.IsWhitespace)];
        bool spaced = false; // whether white space separates the first two tokens
        int firstSpace = values.FindIndex(v => !v.IsWhitespace);
        if (firstSpace >= 0 && firstSpace + 1 < values.Count && values[firstSpace + 1].IsWhitespace)
        {
            spaced = true;
        }

        if (tokens.Count == 0 || tokens.Exists(t => t is not CssToken))
        {
            return null;
        }

        var first = (CssToken)tokens[0];
        if (tokens.Count == 1 && first.Kind == CssTokenKind.Ident && first.Value.ToLowerInvariant() is "odd" or "even")
        {
            return first.Value.Equals("odd", StringComparison.OrdinalIgnoreCase) ? (2, 1) : (2, 0);
        }

        if (first.Kind == CssTokenKind.Number)
        {
            return tokens.Count == 1 && first.IsInteger ? (0, (int)first.Number) : null;
        }

        // The A part and what follows "n" in the same token.
        int a;
        string rest;
        int next = 1;
        if (first.Kind == CssTokenKind.Dimension && first.IsInteger)
        {
            a = (int)first.Number;
            rest = first.Unit.ToLowerInvariant();
        }
        else if (first.Kind == CssTokenKind.Ident)
        {
            string text = first.Value.ToLowerInvariant();
            a = text.StartsWith('-') ? -1 : 1;
            rest = text.StartsWith('-') ? text[1..] : text;
        }
        else if (first.IsDelim('+') && tokens.Count > 1 && !spaced && tokens[1] is CssToken { Kind: CssTokenKind.Ident } after && !after.Value.StartsWith('-'))
        {
            a = 1;
            rest = after.Value.ToLowerInvariant();
            next = 2;
        }
        else
        {
            return null;
        }

        if (!rest.StartsWith('n'))
        {
            return null;
        }

        rest = rest[1..];
        List<CssToken> remaining = [.. tokens.Skip(next).Cast<CssToken>()];
        if (rest.Length == 0)
        {
            return remaining switch
            {
                [] => (a, 0),
                [{ Kind: CssTokenKind.Number, IsInteger: true } b] when b.Representation[0] is '+' or '-' => (a, (int)b.Number),
                [var sign, { Kind: CssTokenKind.Number, IsInteger: true } b] when (sign.IsDelim('+') || sign.IsDelim('-')) && b.Representation[0] is not ('+' or '-')
                    => (a, sign.IsDelim('-') ? -(int)b.Number : (int)b.Number),
                _ => null,
            };
        }

        if (rest == "-")
        {
            return remaining is [{ Kind: CssTokenKind.Number, IsInteger: true } b] && b.Representation[0] is not ('+' or '-') ? (a, -(int)b.Number) : null;
        }

        return remaining.Count == 0 && rest.Length > 1 && rest[0] == '-' && rest[1..].All(char.IsAsciiDigit) ? (a, -int.Parse(rest[1..], System.Globalization.CultureInfo.InvariantCulture)) : null;
    }
}
