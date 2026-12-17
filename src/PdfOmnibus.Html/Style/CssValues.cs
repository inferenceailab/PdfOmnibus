using PdfOmnibus.Html.Css;

namespace PdfOmnibus.Html.Style;

/// <summary>A computed value (CSS Cascade 4, 4.4), in the form layout reads it.</summary>
internal abstract record CssValue;

/// <summary>A keyword, lowercase: auto, none, bold, ...</summary>
internal sealed record KeywordValue(string Name) : CssValue
{
    public override string ToString() => Name;
}

/// <summary>A length as computed: points, plus a percentage of what it is resolved against at layout (calc() mixes both).</summary>
internal sealed record LengthValue(double Points, double Percent = 0) : CssValue
{
    public static LengthValue Zero { get; } = new(0);

    public bool IsPercentage => Percent != 0;

    /// <summary>The length against a reference length in points.</summary>
    public double Resolve(double reference) => Points + (Percent / 100 * reference);

    public override string ToString() => Percent == 0 ? $"{Points:0.###}pt" : Points == 0 ? $"{Percent:0.###}%" : $"calc({Points:0.###}pt + {Percent:0.###}%)";
}

internal sealed record NumberValue(double Number) : CssValue
{
    public override string ToString() => Number.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
}

internal sealed record ColorValue(CssColor Color) : CssValue
{
    public override string ToString() => Color.ToString();
}

internal sealed record StringValue(string Text) : CssValue
{
    public override string ToString() => $"\"{Text}\"";
}

internal sealed record UrlValue(string Url) : CssValue
{
    public override string ToString() => $"url({Url})";
}

/// <summary>A list of values: font families, counter pairs, a content list, ...</summary>
internal sealed record ListValue(IReadOnlyList<CssValue> Items) : CssValue
{
    public override string ToString() => string.Join(" ", Items);
}

/// <summary>A function kept for layout: counter(), counters(), attr(), string(), element(), target-counter(), leader().</summary>
internal sealed record FunctionValue(string Name, IReadOnlyList<CssValue> Arguments) : CssValue
{
    public override string ToString() => $"{Name}({string.Join(", ", Arguments)})";
}

/// <summary>What a property is computed from: the element's font size, its parent's style, the root's font size.</summary>
internal sealed class ComputeContext
{
    /// <summary>The element's computed font size in points (its parent's while font-size itself is computed).</summary>
    public double FontSize { get; set; } = 12;

    /// <summary>The root element's font size in points, for rem.</summary>
    public double RootFontSize { get; set; } = 12;

    /// <summary>The page area's width and height in points, for vw and vh.</summary>
    public (double Width, double Height) Page { get; set; } = (595.28 - 112.5, 841.89 - 112.5);

    /// <summary>The parent's computed style; null for the root.</summary>
    public ComputedStyle? Parent { get; set; }

    /// <summary>The element's computed color so far, for currentcolor.</summary>
    public CssColor Color { get; set; } = CssColor.Black;

    /// <summary>A context to check a value's syntax with, its numbers made up.</summary>
    public static ComputeContext Validation { get; } = new();
}

/// <summary>Reading values: lengths and their units, numbers, keywords, calc().</summary>
internal static class CssValueReader
{
    /// <summary>The values without white space.</summary>
    public static List<CssComponent> Tokens(List<CssComponent> values) => [.. values.Where(v => !v.IsWhitespace)];

    public static string? Keyword(CssComponent value) => value is CssToken { Kind: CssTokenKind.Ident } ident ? ident.Value.ToLowerInvariant() : null;

    /// <summary>
    /// A length in points, or a percentage, from a dimension, 0, a percentage or calc() (CSS Values 4, 6 and 10);
    /// null when it isn't one, or when it is negative and mustn't be.
    /// </summary>
    public static LengthValue? Length(CssComponent value, ComputeContext context, bool percentages = true, bool negative = true, bool unitless = false)
    {
        LengthValue? length = value switch
        {
            CssToken { Kind: CssTokenKind.Number } n when n.Number == 0 || unitless => new LengthValue(n.Number * 0.75),
            CssToken { Kind: CssTokenKind.Dimension } d => Absolute(d.Number, d.Unit, context) is { } points ? new LengthValue(points) : null,
            CssToken { Kind: CssTokenKind.Percentage } p when percentages => new LengthValue(0, p.Number),
            CssFunction { Name: var name } f when name.Equals("calc", StringComparison.OrdinalIgnoreCase) => Calc(f.Arguments, context) is { Number: false } calc && (percentages || calc.Percent == 0)
                ? new LengthValue(calc.Points, calc.Percent)
                : null,
            _ => null,
        };
        // A negative calc() isn't refused: it is clamped when used, as its percentage may outweigh it (CSS Values 4, 10.12).
        return length is null || (!negative && value is not CssFunction && (length.Points < 0 || length.Percent < 0)) ? null : length;
    }

    /// <summary>A unit's length in points (CSS Values 4, 6): absolute units, and those of the font and the page.</summary>
    public static double? Absolute(double value, string unit, ComputeContext context) => unit.ToLowerInvariant() switch
    {
        "px" => value * 0.75,
        "pt" => value,
        "pc" => value * 12,
        "in" => value * 72,
        "cm" => value * 72 / 2.54,
        "mm" => value * 72 / 25.4,
        "q" => value * 72 / 101.6,
        "em" => value * context.FontSize,
        "rem" => value * context.RootFontSize,
        "ex" => value * context.FontSize * 0.5,
        "ch" => value * context.FontSize * 0.5,
        "lh" => value * context.FontSize * 1.2,
        "vw" => value * context.Page.Width / 100,
        "vh" => value * context.Page.Height / 100,
        "vmin" => value * Math.Min(context.Page.Width, context.Page.Height) / 100,
        "vmax" => value * Math.Max(context.Page.Width, context.Page.Height) / 100,
        _ => null,
    };

    public static double? Number(CssComponent value) => value switch
    {
        CssToken { Kind: CssTokenKind.Number } n => n.Number,
        CssFunction { Name: var name } f when name.Equals("calc", StringComparison.OrdinalIgnoreCase) => Calc(f.Arguments, ComputeContext.Validation) is { Number: true } calc ? calc.Points : null,
        _ => null,
    };

    public static int? Integer(CssComponent value) => value is CssToken { Kind: CssTokenKind.Number, IsInteger: true } n ? (int)n.Number : null;

    /// <summary>A calc() sum (CSS Values 4, 10): points and a percentage, or a plain number.</summary>
    internal readonly record struct CalcResult(double Points, double Percent, bool Number);

    public static CalcResult? Calc(List<CssComponent> arguments, ComputeContext context)
    {
        List<CssComponent> values = Tokens(arguments);
        int i = 0;
        CalcResult? result = Sum(values, ref i, context);
        return i == values.Count ? result : null;
    }

    private static CalcResult? Sum(List<CssComponent> values, ref int i, ComputeContext context)
    {
        CalcResult? total = Product(values, ref i, context);
        while (total is not null && i < values.Count && values[i] is CssToken op && (op.IsDelim('+') || op.IsDelim('-')))
        {
            i++;
            CalcResult? next = Product(values, ref i, context);
            if (next is null || next.Value.Number != total.Value.Number)
            {
                return null;
            }

            double sign = op.IsDelim('-') ? -1 : 1;
            total = new CalcResult(total.Value.Points + (sign * next.Value.Points), total.Value.Percent + (sign * next.Value.Percent), total.Value.Number);
        }

        return total;
    }

    private static CalcResult? Product(List<CssComponent> values, ref int i, ComputeContext context)
    {
        CalcResult? product = Term(values, ref i, context);
        while (product is not null && i < values.Count && values[i] is CssToken op && (op.IsDelim('*') || op.IsDelim('/')))
        {
            i++;
            CalcResult? next = Term(values, ref i, context);
            if (next is null)
            {
                return null;
            }

            if (op.IsDelim('*') && (product.Value.Number || next.Value.Number))
            {
                var (factor, other) = product.Value.Number ? (product.Value.Points, next.Value) : (next.Value.Points, product.Value);
                product = new CalcResult(other.Points * factor, other.Percent * factor, other.Number);
            }
            else if (op.IsDelim('/') && next.Value.Number && next.Value.Points != 0)
            {
                product = new CalcResult(product.Value.Points / next.Value.Points, product.Value.Percent / next.Value.Points, product.Value.Number);
            }
            else
            {
                return null;
            }
        }

        return product;
    }

    private static CalcResult? Term(List<CssComponent> values, ref int i, ComputeContext context)
    {
        if (i >= values.Count)
        {
            return null;
        }

        CssComponent value = values[i++];
        return value switch
        {
            CssToken { Kind: CssTokenKind.Number } n => new CalcResult(n.Number, 0, true),
            CssToken { Kind: CssTokenKind.Percentage } p => new CalcResult(0, p.Number, false),
            CssToken { Kind: CssTokenKind.Dimension } d => Absolute(d.Number, d.Unit, context) is { } points ? new CalcResult(points, 0, false) : null,
            CssBlock { Open: '(' } block => Calc(block.Content, context),
            CssFunction { Name: var name } f when name.Equals("calc", StringComparison.OrdinalIgnoreCase) => Calc(f.Arguments, context),
            _ => null,
        };
    }
}
