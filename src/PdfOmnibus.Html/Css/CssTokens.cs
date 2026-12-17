using System.Globalization;

namespace PdfOmnibus.Html.Css;

internal enum CssTokenKind
{
    Ident,
    Function,
    AtKeyword,
    Hash,
    String,
    BadString,
    Url,
    BadUrl,
    Delim,
    Number,
    Percentage,
    Dimension,
    UnicodeRange,
    IncludeMatch,
    DashMatch,
    PrefixMatch,
    SuffixMatch,
    SubstringMatch,
    Column,
    Whitespace,
    Cdo,
    Cdc,
    Colon,
    Semicolon,
    Comma,
    LeftBracket,
    RightBracket,
    LeftParenthesis,
    RightParenthesis,
    LeftBrace,
    RightBrace,

    /// <summary>A parse error the tokenizer or parser met where it is, kept so that what it was in can be judged invalid.</summary>
    Error,
}

/// <summary>A component value (CSS Syntax 3, 5.3): a token, a {} [] () block, or a function.</summary>
internal abstract class CssComponent
{
    public virtual bool IsWhitespace => false;
}

/// <summary>A token (CSS Syntax 3, 4).</summary>
internal sealed class CssToken(CssTokenKind kind, string value = "") : CssComponent
{
    public CssTokenKind Kind { get; } = kind;

    /// <summary>An identifier, keyword, function name, hash, string or URL's value; a delimiter's character; an error's name.</summary>
    public string Value { get; } = value;

    /// <summary>A number's value.</summary>
    public double Number { get; init; }

    /// <summary>A number as it was written: "+.5", "1e3".</summary>
    public string Representation { get; init; } = "";

    /// <summary>Whether a number was written as an integer.</summary>
    public bool IsInteger { get; init; }

    /// <summary>A dimension's unit, as written.</summary>
    public string Unit { get; init; } = "";

    /// <summary>Whether a hash would be an identifier, as an id selector needs.</summary>
    public bool IsId { get; init; }

    /// <summary>A unicode range's first and last code points.</summary>
    public (int Start, int End) Range { get; init; }

    public override bool IsWhitespace => Kind == CssTokenKind.Whitespace;

    public bool Is(CssTokenKind kind, string value) => Kind == kind && string.Equals(Value, value, StringComparison.OrdinalIgnoreCase);

    public bool IsDelim(char c) => Kind == CssTokenKind.Delim && Value.Length == 1 && Value[0] == c;

    public override string ToString() => Kind switch
    {
        CssTokenKind.Ident or CssTokenKind.Delim => Value,
        CssTokenKind.Number => Representation,
        CssTokenKind.Percentage => Representation + "%",
        CssTokenKind.Dimension => Representation + Unit,
        CssTokenKind.String => $"\"{Value}\"",
        CssTokenKind.Hash => "#" + Value,
        CssTokenKind.Whitespace => " ",
        _ => Kind.ToString(),
    };
}

/// <summary>A {}, [] or () block and what it holds.</summary>
internal sealed class CssBlock(char open, List<CssComponent> content) : CssComponent
{
    /// <summary>'{', '[' or '('.</summary>
    public char Open { get; } = open;

    public List<CssComponent> Content { get; } = content;
}

/// <summary>A function: its name and its arguments, commas and all.</summary>
internal sealed class CssFunction(string name, List<CssComponent> arguments) : CssComponent
{
    public string Name { get; } = name;

    public List<CssComponent> Arguments { get; } = arguments;

    public override string ToString() => $"{Name}(...)";
}

/// <summary>A declaration (CSS Syntax 3, 5.3): a property, its value, whether it is !important.</summary>
internal sealed class CssDeclaration(string name, List<CssComponent> value, bool important)
{
    /// <summary>The property's name, lowercase unless it is a custom property (--name).</summary>
    public string Name { get; } = name;

    public List<CssComponent> Value { get; } = value;

    public bool Important { get; } = important;
}

/// <summary>A rule: a qualified rule (a style rule's selector and block), or an at-rule.</summary>
internal abstract class CssRule
{
}

internal sealed class CssQualifiedRule(List<CssComponent> prelude, List<CssComponent> block) : CssRule
{
    public List<CssComponent> Prelude { get; } = prelude;

    public List<CssComponent> Block { get; } = block;
}

internal sealed class CssAtRule(string name, List<CssComponent> prelude, List<CssComponent>? block) : CssRule
{
    public string Name { get; } = name;

    public List<CssComponent> Prelude { get; } = prelude;

    /// <summary>The block, or null for a rule ended by a semicolon, such as @import.</summary>
    public List<CssComponent>? Block { get; } = block;
}

/// <summary>A parse error in place of a rule or declaration: "invalid", "empty", "extra-input".</summary>
internal sealed class CssParseError(string kind) : CssRule
{
    public string Kind { get; } = kind;
}

internal static class CssNumbers
{
    public static double Parse(string representation) => double.Parse(representation, NumberStyles.Float, CultureInfo.InvariantCulture);
}
