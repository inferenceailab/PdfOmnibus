using System.Globalization;
using System.Text;
using PdfOmnibus.Html.Css;

namespace PdfOmnibus.Html.Style;

/// <summary>
/// HTML's presentational hints (HTML, 15.3): what old attributes say about style, as declarations of no specificity
/// that the author's rules override. Those print templates use: table, cell and image sizes and alignment, colors,
/// cellspacing and cellpadding, borders, font, list types. And SVG's presentation attributes for text (SVG 1.1, 6.4),
/// which the page's rules override too, and which sizes in em and inherited values are of.
/// </summary>
internal static class PresentationalHints
{
    /// <summary>
    /// What an svg inherits from the page around it: its text goes on in that font, and currentColor is that color. An
    /// attribute of the same name wins over what is inherited, so each of them is a hint.
    /// </summary>
    internal static readonly string[] SvgInherited = ["font-family", "font-size", "font-weight", "font-style", "letter-spacing", "word-spacing", "visibility", "color"];

    public static IEnumerable<CssDeclaration> Of(HtmlElement element)
    {
        if (element.Namespace != HtmlNamespace.Html)
        {
            return element.Namespace == HtmlNamespace.Svg ? OfSvg(element) : [];
        }

        var css = new StringBuilder();
        void Set(string property, string? value)
        {
            if (value is not null)
            {
                css.Append(CultureInfo.InvariantCulture, $"{property}: {value};");
            }
        }

        string? Attribute(string name) => element.GetAttribute(name);
        string name = element.Name;

        if (name is "table" or "td" or "th" or "tr" or "thead" or "tbody" or "tfoot" or "body" or "col" or "colgroup")
        {
            Set("background-color", Color(Attribute("bgcolor")));
        }

        if (name is "table" or "td" or "th" or "col" or "colgroup" or "img" or "hr")
        {
            Set("width", Dimension(Attribute("width"), zeroAllowed: name is not ("td" or "th")));
        }

        if (name is "table" or "td" or "th" or "tr" or "img")
        {
            Set("height", Dimension(Attribute("height"), zeroAllowed: true));
        }

        if (name is "td" or "th" or "tr" or "thead" or "tbody" or "tfoot" or "div" or "p" or "caption" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
        {
            Set("text-align", Attribute("align")?.Trim().ToLowerInvariant() switch
            {
                "left" => "left",
                "right" => "right",
                "center" or "middle" => "center",
                "justify" => "justify",
                _ => null,
            });
        }

        if (name is "td" or "th" or "tr" or "thead" or "tbody" or "tfoot" or "col" or "colgroup")
        {
            Set("vertical-align", OneOf(Attribute("valign"), "top", "middle", "bottom", "baseline"));
        }

        switch (name)
        {
            case "body":
                Set("color", Color(Attribute("text")));
                break;
            case "table":
                Set("border-spacing", Pixels(Attribute("cellspacing")));
                if (Border(element) is { } border)
                {
                    Set("border-width", border + "px");
                    Set("border-style", "outset");
                }

                if (Attribute("align")?.Trim().Equals("center", StringComparison.OrdinalIgnoreCase) == true)
                {
                    Set("margin-left", "auto");
                    Set("margin-right", "auto");
                }

                break;
            case "td" or "th":
                if (Table(element) is { } table)
                {
                    Set("padding", Pixels(table.GetAttribute("cellpadding")));
                    if (Border(table) is > 0)
                    {
                        Set("border", "1px inset gray");
                    }
                }

                if (Attribute("nowrap") is not null && Dimension(Attribute("width"), zeroAllowed: false) is null)
                {
                    Set("white-space", "nowrap");
                }

                break;
            case "img":
                if (int.TryParse(Attribute("border"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int imageBorder) && imageBorder >= 0)
                {
                    Set("border", $"{imageBorder}px solid");
                }

                Set("margin-left", Pixels(Attribute("hspace")));
                Set("margin-right", Pixels(Attribute("hspace")));
                Set("margin-top", Pixels(Attribute("vspace")));
                Set("margin-bottom", Pixels(Attribute("vspace")));
                Set("vertical-align", OneOf(Attribute("align"), "top", "middle", "bottom", "baseline"));
                break;
            case "font":
                Set("color", Color(Attribute("color")));
                Set("font-family", Attribute("face") is { Length: > 0 } face ? string.Join(", ", face.Split(',').Select(f => $"\"{f.Trim()}\"")) : null);
                Set("font-size", FontSize(Attribute("size")));
                break;
            case "hr":
                Set("color", Color(Attribute("color")));
                if (Attribute("noshade") is not null)
                {
                    Set("border-style", "solid");
                }

                Set("height", Pixels(Attribute("size")));
                break;
            case "ol" or "li" when Attribute("type") is { } type:
                Set("list-style-type", type switch
                {
                    "1" => "decimal",
                    "a" => "lower-alpha",
                    "A" => "upper-alpha",
                    "i" => "lower-roman",
                    "I" => "upper-roman",
                    _ => type.ToLowerInvariant() is "disc" or "circle" or "square" ? type.ToLowerInvariant() : null,
                });
                break;
            case "ul":
                Set("list-style-type", OneOf(Attribute("type"), "disc", "circle", "square"));
                break;
        }

        return css.Length == 0 ? [] : CssParser.ParseDeclarationList(css.ToString()).OfType<CssDeclaration>();
    }

    // An attribute's value, trimmed and lowercase, when it is one of the options.
    private static string? OneOf(string? value, params string[] options) =>
        value?.Trim().ToLowerInvariant() is { } word && options.Contains(word) ? word : null;

    private static HtmlElement? Table(HtmlElement cell)
    {
        for (HtmlNode? node = cell.Parent; node is HtmlElement e; node = e.Parent)
        {
            if (e.Is("table"))
            {
                return e;
            }
        }

        return null;
    }

    // A table's border attribute (HTML, 15.3.8): its pixels, 1 when it is there without a number.
    private static int? Border(HtmlElement table) => table.GetAttribute("border") switch
    {
        null => null,
        var value when int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pixels) => Math.Max(0, pixels),
        _ => 1,
    };

    // The rules for parsing dimension values (HTML, 2.3.4.4): pixels, or a percentage.
    private static string? Dimension(string? value, bool zeroAllowed)
    {
        if (value is null)
        {
            return null;
        }

        string text = value.TrimStart(' ', '\t', '\n', '\f', '\r');
        int end = 0;
        while (end < text.Length && (char.IsAsciiDigit(text[end]) || (text[end] == '.' && end > 0)))
        {
            end++;
        }

        if (end == 0 || !double.TryParse(text[..end], NumberStyles.Float, CultureInfo.InvariantCulture, out double number) || (number == 0 && !zeroAllowed))
        {
            return null;
        }

        string digits = number.ToString(CultureInfo.InvariantCulture);
        return end < text.Length && text[end] == '%' ? digits + "%" : digits + "px";
    }

    private static string? Pixels(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pixels) && pixels >= 0 ? $"{pixels}px" : null;

    // A legacy color (HTML, 2.3.6): a name, or hex with or without its #.
    private static string? Color(string? value)
    {
        string? text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Equals("transparent", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (CssColorParser.Parse(text) is not null)
        {
            return text;
        }

        return text.All(char.IsAsciiHexDigit) && text.Length is 3 or 6 ? "#" + text : null;
    }

    // <font size>: 1 to 7, or relative to 3 (HTML, 15.3.4).
    private static string? FontSize(string? value)
    {
        string? text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        int sign = text[0] == '+' ? 1 : text[0] == '-' ? -1 : 0;
        if (!int.TryParse(sign == 0 ? text : text[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
        {
            return null;
        }

        int size = Math.Clamp(sign == 0 ? number : 3 + (sign * number), 1, 7);
        return size switch
        {
            1 => "x-small",
            2 => "small",
            3 => "medium",
            4 => "large",
            5 => "x-large",
            6 => "xx-large",
            _ => "xxx-large",
        };
    }

    // What an svg would inherit, and whether it is displayed. In these attributes, unlike in CSS, a length may be a plain
    // number, of pixels.
    private static IEnumerable<CssDeclaration> OfSvg(HtmlElement element)
    {
        foreach (string property in SvgInherited.Append("display"))
        {
            if (element.GetAttribute(property)?.Trim() is { Length: > 0 } value)
            {
                string unit = property is "font-size" or "letter-spacing" or "word-spacing" && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? "px" : "";
                yield return new CssDeclaration(property, CssParser.ComponentValues(value + unit), important: false);
            }
        }
    }
}
