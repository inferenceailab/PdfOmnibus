namespace PdfOmnibus.Html.Css;

/// <summary>
/// The CSS parser (CSS Syntax 3, 5): tokens into component values, blocks and functions nested, then rules and
/// declarations, each entry point as tinycss2 has it (the parser WeasyPrint uses, and the one css-parsing-tests
/// describe). Errors don't stop it: an invalid rule or declaration is skipped and parsing goes on.
/// </summary>
internal static class CssParser
{
    /// <summary>A whole stylesheet (5.3.3): rules; HTML comment markers at its top level ignored.</summary>
    public static List<CssRule> ParseStylesheet(string css) => ParseRules(ComponentValues(css), topLevel: true);

    /// <summary>A list of rules (5.3.4), such as an at-rule's block.</summary>
    public static List<CssRule> ParseRuleList(string css) => ParseRules(ComponentValues(css), topLevel: false);

    public static List<CssRule> ParseRuleList(List<CssComponent> values) => ParseRules(values, topLevel: false);

    /// <summary>One rule, and nothing else around it but white space.</summary>
    public static CssRule ParseOneRule(string css)
    {
        var values = new Cursor(ComponentValues(css));
        values.SkipWhitespace();
        if (values.AtEnd)
        {
            return new CssParseError("empty");
        }

        CssRule? rule = values.Current is CssToken { Kind: CssTokenKind.AtKeyword } ? ConsumeAtRule(values) : ConsumeQualifiedRule(values);
        values.SkipWhitespace();
        return rule is null ? new CssParseError("invalid") : values.AtEnd ? rule : new CssParseError("extra-input");
    }

    /// <summary>
    /// A declaration list (5.3.8), as a style attribute or @page's block has it: declarations and at-rules, nothing
    /// else; what is neither is an error, skipped to the next semicolon.
    /// </summary>
    public static List<object> ParseDeclarationList(List<CssComponent> values) => ParseContents(values, rules: false);

    public static List<object> ParseDeclarationList(string css) => ParseDeclarationList(ComponentValues(css));

    /// <summary>A block's contents (CSS Syntax 3, 2023): declarations, at-rules, and nested qualified rules.</summary>
    public static List<object> ParseBlockContents(List<CssComponent> values) => ParseContents(values, rules: true);

    public static List<object> ParseBlockContents(string css) => ParseBlockContents(ComponentValues(css));

    /// <summary>One declaration, and nothing else around it.</summary>
    public static object ParseOneDeclaration(string css)
    {
        var values = new Cursor(ComponentValues(css));
        values.SkipWhitespace();
        if (values.AtEnd)
        {
            return new CssParseError("empty");
        }

        return Declaration([.. values.Rest()]) ?? (object)new CssParseError("invalid");
    }

    /// <summary>The component values of a text (5.3.10).</summary>
    public static List<CssComponent> ComponentValues(string css)
    {
        List<CssToken> tokens = CssTokenizer.Tokenize(css);
        int position = 0;
        return Consume(tokens, ref position, null);
    }

    /// <summary>One component value, and nothing else around it but white space (5.3.9).</summary>
    public static object ParseOneComponentValue(string css)
    {
        var values = new Cursor(ComponentValues(css));
        values.SkipWhitespace();
        if (values.AtEnd)
        {
            return new CssParseError("empty");
        }

        CssComponent value = values.Next();
        values.SkipWhitespace();
        return values.AtEnd ? value : new CssParseError("extra-input");
    }

    // Component values up to the token that closes the block (null at the top level), blocks and functions nested;
    // a closing token that closes nothing is an error token in place.
    private static List<CssComponent> Consume(List<CssToken> tokens, ref int position, CssTokenKind? close)
    {
        var values = new List<CssComponent>();
        while (position < tokens.Count)
        {
            CssToken token = tokens[position++];
            if (token.Kind == close)
            {
                return values;
            }

            switch (token.Kind)
            {
                case CssTokenKind.LeftBrace:
                    values.Add(new CssBlock('{', Consume(tokens, ref position, CssTokenKind.RightBrace)));
                    break;
                case CssTokenKind.LeftBracket:
                    values.Add(new CssBlock('[', Consume(tokens, ref position, CssTokenKind.RightBracket)));
                    break;
                case CssTokenKind.LeftParenthesis:
                    values.Add(new CssBlock('(', Consume(tokens, ref position, CssTokenKind.RightParenthesis)));
                    break;
                case CssTokenKind.Function:
                    values.Add(new CssFunction(token.Value, Consume(tokens, ref position, CssTokenKind.RightParenthesis)));
                    break;
                case CssTokenKind.RightBrace:
                    values.Add(new CssToken(CssTokenKind.Error, "}"));
                    break;
                case CssTokenKind.RightBracket:
                    values.Add(new CssToken(CssTokenKind.Error, "]"));
                    break;
                case CssTokenKind.RightParenthesis:
                    values.Add(new CssToken(CssTokenKind.Error, ")"));
                    break;
                case CssTokenKind.BadString:
                    values.Add(new CssToken(CssTokenKind.Error, "bad-string"));
                    break;
                case CssTokenKind.BadUrl:
                    values.Add(new CssToken(CssTokenKind.Error, "bad-url"));
                    break;
                default:
                    values.Add(token);
                    break;
            }
        }

        return values;
    }

    private static List<CssRule> ParseRules(List<CssComponent> list, bool topLevel)
    {
        var rules = new List<CssRule>();
        var values = new Cursor(list);
        while (true)
        {
            values.SkipWhitespace();
            if (values.AtEnd)
            {
                return rules;
            }

            if (topLevel && values.Current is CssToken { Kind: CssTokenKind.Cdo or CssTokenKind.Cdc })
            {
                values.Next();
                continue;
            }

            CssRule? rule = values.Current is CssToken { Kind: CssTokenKind.AtKeyword } ? ConsumeAtRule(values) : ConsumeQualifiedRule(values);
            rules.Add(rule ?? new CssParseError("invalid"));
        }
    }

    // 5.4.2: the at-keyword, the prelude up to ';' or a {} block, and the block.
    private static CssAtRule ConsumeAtRule(Cursor values)
    {
        string name = ((CssToken)values.Next()).Value;
        var prelude = new List<CssComponent>();
        while (!values.AtEnd)
        {
            CssComponent value = values.Next();
            if (value is CssToken { Kind: CssTokenKind.Semicolon })
            {
                return new CssAtRule(name, prelude, null);
            }

            if (value is CssBlock { Open: '{' } block)
            {
                return new CssAtRule(name, prelude, block.Content);
            }

            prelude.Add(value);
        }

        return new CssAtRule(name, prelude, null);
    }

    // 5.4.3: the prelude up to a {} block, and the block; null when the input ends first, or, nested in a block, a
    // semicolon comes first (left for the caller).
    private static CssQualifiedRule? ConsumeQualifiedRule(Cursor values, bool nested = false)
    {
        var prelude = new List<CssComponent>();
        while (!values.AtEnd)
        {
            if (nested && values.Current is CssToken { Kind: CssTokenKind.Semicolon })
            {
                return null;
            }

            CssComponent value = values.Next();
            if (value is CssBlock { Open: '{' } block)
            {
                return new CssQualifiedRule(prelude, block.Content);
            }

            prelude.Add(value);
        }

        return null;
    }

    // A declaration list or a block's contents: at-rules; declarations up to ';'; with rules, a qualified rule where
    // what comes isn't a declaration.
    private static List<object> ParseContents(List<CssComponent> list, bool rules)
    {
        var results = new List<object>();
        var values = new Cursor(list);
        while (true)
        {
            while (!values.AtEnd && values.Current is CssToken { Kind: CssTokenKind.Whitespace or CssTokenKind.Semicolon })
            {
                values.Next();
            }

            if (values.AtEnd)
            {
                return results;
            }

            if (values.Current is CssToken { Kind: CssTokenKind.AtKeyword })
            {
                results.Add(ConsumeAtRule(values));
                continue;
            }

            int start = values.Position;
            var item = new List<CssComponent>();
            while (!values.AtEnd && values.Current is not CssToken { Kind: CssTokenKind.Semicolon })
            {
                item.Add(values.Next());
            }

            if (Declaration(item) is { } declaration && !(rules && MixesBlock(declaration)))
            {
                results.Add(declaration);
                continue;
            }

            if (!rules)
            {
                results.Add(new CssParseError("invalid"));
                continue;
            }

            // Not a declaration: a nested rule, its prelude up to its {} block, ended by a semicolon before one.
            values.Position = start;
            results.Add((object?)ConsumeQualifiedRule(values, nested: true) ?? new CssParseError("invalid"));
        }
    }

    // In a block's contents, a value with a {} block and anything else is no declaration, but maybe a nested rule
    // (5.4.6); a custom property's value may be anything.
    private static bool MixesBlock(CssDeclaration declaration) =>
        !declaration.Name.StartsWith("--", StringComparison.Ordinal)
        && declaration.Value.Exists(v => v is CssBlock { Open: '{' })
        && declaration.Value.Exists(v => !v.IsWhitespace && v is not CssBlock { Open: '{' });

    // 5.4.6: an identifier, a colon, the value; !important at its end taken off it.
    private static CssDeclaration? Declaration(List<CssComponent> item)
    {
        var values = new Cursor(item);
        values.SkipWhitespace();
        if (values.AtEnd || values.Next() is not CssToken { Kind: CssTokenKind.Ident } name)
        {
            return null;
        }

        values.SkipWhitespace();
        if (values.AtEnd || values.Next() is not CssToken { Kind: CssTokenKind.Colon })
        {
            return null;
        }

        List<CssComponent> value = [.. values.Rest()];
        bool important = false;
        int last = value.FindLastIndex(v => !v.IsWhitespace);
        if (last >= 0 && value[last] is CssToken { Kind: CssTokenKind.Ident } word && word.Value.Equals("important", StringComparison.OrdinalIgnoreCase))
        {
            int bang = last > 0 ? value.FindLastIndex(last - 1, v => !v.IsWhitespace) : -1;
            if (bang >= 0 && value[bang] is CssToken bangToken && bangToken.IsDelim('!'))
            {
                important = true;
                value.RemoveRange(bang, value.Count - bang);
            }
        }

        string property = name.Value.StartsWith("--", StringComparison.Ordinal) ? name.Value : name.Value.ToLowerInvariant();
        return new CssDeclaration(property, value, important);
    }

    /// <summary>A position in a list of component values.</summary>
    internal sealed class Cursor(List<CssComponent> values)
    {
        public int Position { get; set; }

        public bool AtEnd => Position >= values.Count;

        public CssComponent Current => values[Position];

        public CssComponent Next() => values[Position++];

        public void SkipWhitespace()
        {
            while (!AtEnd && Current.IsWhitespace)
            {
                Position++;
            }
        }

        public IEnumerable<CssComponent> Rest()
        {
            while (!AtEnd)
            {
                yield return Next();
            }
        }
    }
}
