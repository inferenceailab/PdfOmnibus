using PdfOmnibus.Fo;
using PdfOmnibus.Html.Css;
using PdfOmnibus.Html.Style;

namespace PdfOmnibus.Html.Layout;

/// <summary>The box model (CSS 2.1, 8 and 10.3), CSS values as XSL-FO properties, and tables (17).</summary>
internal sealed partial class HtmlLayout
{
    /// <summary>
    /// A block box's margins, borders, padding and content width, in points, against its containing block's width:
    /// percentages resolved, box-sizing applied, auto margins sharing what a set width leaves (10.3.3).
    /// </summary>
    private sealed class Box
    {
        public Box(ComputedStyle style, double containing, bool contentBox = false)
        {
            double Length(string property) => style.Length(property)?.Resolve(containing) ?? 0;
            (PaddingTop, PaddingRight, PaddingBottom, PaddingLeft) = (Length("padding-top"), Length("padding-right"), Length("padding-bottom"), Length("padding-left"));
            (BorderTop, BorderRight, BorderBottom, BorderLeft) = (Length("border-top-width"), Length("border-right-width"), Length("border-bottom-width"), Length("border-left-width"));
            (MarginTop, MarginBottom) = (Length("margin-top"), Length("margin-bottom"));
            double horizontal = PaddingLeft + PaddingRight + BorderLeft + BorderRight;
            bool borderBox = !contentBox && style.Keyword("box-sizing") == "border-box";
            if (style.Length("width") is { } width)
            {
                Width = Math.Max(0, width.Resolve(containing) - (borderBox ? horizontal : 0));
            }

            if (style.Length("max-width") is { } max && max.Resolve(containing) - (borderBox ? horizontal : 0) is var maximum && (Width ?? double.MaxValue) > maximum && Width is not null)
            {
                Width = Math.Max(0, maximum);
            }

            if (style.Length("height") is { IsPercentage: false } height)
            {
                Height = Math.Max(0, height.Points - (borderBox ? PaddingTop + PaddingBottom + BorderTop + BorderBottom : 0));
            }

            bool autoLeft = style.Keyword("margin-left") == "auto", autoRight = style.Keyword("margin-right") == "auto";
            MarginLeft = autoLeft ? 0 : Length("margin-left");
            MarginRight = autoRight ? 0 : Length("margin-right");
            if (Width is { } w && (autoLeft || autoRight))
            {
                double rest = Math.Max(0, containing - w - horizontal - MarginLeft - MarginRight);
                (MarginLeft, MarginRight) = (autoLeft, autoRight) switch
                {
                    (true, true) => (rest / 2, rest / 2),
                    (true, false) => (rest, MarginRight),
                    _ => (MarginLeft, rest),
                };
            }

            ContentWidth = Width ?? Math.Max(0, containing - MarginLeft - MarginRight - horizontal);
        }

        public double MarginTop { get; }

        public double MarginRight { get; }

        public double MarginBottom { get; }

        public double MarginLeft { get; }

        public double PaddingTop { get; }

        public double PaddingRight { get; }

        public double PaddingBottom { get; }

        public double PaddingLeft { get; }

        public double BorderTop { get; }

        public double BorderRight { get; }

        public double BorderBottom { get; }

        public double BorderLeft { get; }

        /// <summary>The content width a width property sets; null for auto.</summary>
        public double? Width { get; }

        public double? Height { get; }

        /// <summary>The width the content is laid out in.</summary>
        public double ContentWidth { get; }
    }

    // Vertical margins are spaces, which the formatter resolves as CSS collapses margins; horizontal ones are margins,
    // so that the content starts where CSS puts it (XSL 1.1, 5.3.2).
    private static void Margins(Dictionary<string, string> properties, Box box)
    {
        properties["space-before"] = Pt(box.MarginTop);
        properties["space-after"] = Pt(box.MarginBottom);
        properties["margin-left"] = Pt(box.MarginLeft);
        properties["margin-right"] = Pt(box.MarginRight);
    }

    private static Dictionary<string, string> Container(Box box)
    {
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        Margins(properties, box);
        if (box.Width is { } width)
        {
            properties["width"] = Pt(width); // the content's: the container draws the padding and border around it
        }

        if (box.Height is { } height)
        {
            properties["height"] = Pt(height);
        }

        return properties;
    }

    // Padding, borders and background, side by side.
    private void Decoration(Dictionary<string, string> properties, ComputedStyle style, Box box)
    {
        properties["padding-top"] = Pt(box.PaddingTop);
        properties["padding-right"] = Pt(box.PaddingRight);
        properties["padding-bottom"] = Pt(box.PaddingBottom);
        properties["padding-left"] = Pt(box.PaddingLeft);
        Borders(properties, style, (box.BorderTop, box.BorderRight, box.BorderBottom, box.BorderLeft));
        Background(properties, style);
    }

    private void Borders(Dictionary<string, string> properties, ComputedStyle style, (double Top, double Right, double Bottom, double Left) widths)
    {
        foreach (var (side, width) in new[] { ("top", widths.Top), ("right", widths.Right), ("bottom", widths.Bottom), ("left", widths.Left) })
        {
            string borderStyle = style.Keyword($"border-{side}-style") ?? "none";
            if (borderStyle is "none" or "hidden" || width <= 0)
            {
                continue;
            }

            properties[$"border-{side}-width"] = Pt(width);
            properties[$"border-{side}-style"] = borderStyle;
            properties[$"border-{side}-color"] = Color(style.Color($"border-{side}-color"));
        }
    }

    private void Background(Dictionary<string, string> properties, ComputedStyle style)
    {
        CssColor background = style.Color("background-color");
        if (background.A > 0)
        {
            properties["background-color"] = Color(background);
        }

        if (style["background-image"] is not KeywordValue { Name: "none" })
        {
            _fo.Warn("background-image isn't drawn yet; the background color is.");
        }
    }

    private void InlineDecoration(Dictionary<string, string> properties, ComputedStyle style)
    {
        Background(properties, style);
        foreach (string side in new[] { "top", "right", "bottom", "left" })
        {
            if (style.Length($"padding-{side}") is { Points: > 0 } padding)
            {
                properties[$"padding-{side}"] = Pt(padding.Points);
            }
        }

        Borders(properties, style, (Points(style, "border-top-width"), Points(style, "border-right-width"), Points(style, "border-bottom-width"), Points(style, "border-left-width")));
        switch (style["vertical-align"])
        {
            case KeywordValue { Name: "sub" or "super" } shift: // half the element's font size, as WeasyPrint and Pango shift it
                properties["baseline-shift"] = Pt((shift.Name == "super" ? 0.5 : -0.5) * style.FontSize);
                break;
            case LengthValue length when length.Points != 0 || length.Percent != 0:
                properties["baseline-shift"] = Pt(length.Resolve(LineHeight(style)));
                break;
        }
    }

    private static double Points(ComputedStyle style, string property) => style.Length(property)?.Points ?? 0;

    // The text properties every formatting object is given, so the formatter inherits nothing CSS didn't.
    private void Text(Dictionary<string, string> properties, ComputedStyle style)
    {
        properties["font-family"] = FontFamily(style["font-family"]);
        properties["font-size"] = Pt(style.FontSize);
        properties["font-weight"] = ((NumberValue)style["font-weight"]).Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        properties["font-style"] = style.Keyword("font-style") is "italic" or "oblique" ? "italic" : "normal";
        if (style.Keyword("font-variant-caps") is "small-caps" or "all-small-caps")
        {
            properties["font-variant"] = "small-caps";
        }

        CssColor color = style.Color("color");
        properties["color"] = Color(color);
        properties["line-stacking-strategy"] = "line-height"; // each inline box's line height counts, as in CSS
        properties["line-height"] = style["line-height"] switch
        {
            NumberValue n => n.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            LengthValue l => Pt(l.Points),
            _ => "normal",
        };
        properties["text-align"] = style.Keyword("text-align") switch
        {
            "left" or "start" or "match-parent" => "left",
            "right" or "end" => "right",
            "center" => "center",
            "justify" or "justify-all" => "justify",
            _ => "left",
        };
        if (style.Keyword("text-align-last") is { } last && last != "auto")
        {
            properties["text-align-last"] = last is "start" ? "left" : last is "end" ? "right" : last;
        }

        if (style.Length("text-indent") is { } indent && (indent.Points != 0 || indent.Percent != 0))
        {
            properties["text-indent"] = indent.IsPercentage ? $"{indent.Percent}%" : Pt(indent.Points);
        }

        // Kerning (CSS Fonts 4, 6.4 and 7.2): font-kerning, which font-feature-settings' "kern" overrides; auto leaves
        // it to the formatter's options, on by default, as WeasyPrint leaves it to HarfBuzz.
        string kerning = style.Keyword("font-kerning") switch { "none" => "none", "normal" => "pair", _ => "auto" };
        if (style["font-feature-settings"] is ListValue features && features.Items.OfType<FunctionValue>().LastOrDefault(f => f.Name == "kern") is { } kern)
        {
            kerning = kern.Arguments is [NumberValue { Number: 0 }] ? "none" : "pair";
        }

        properties["axf:kerning-mode"] = kerning;

        if (style.Length("letter-spacing") is { Points: not 0 } letters)
        {
            properties["letter-spacing"] = Pt(letters.Points);
        }

        if (style.Length("word-spacing") is { } words && (words.Points != 0 || words.Percent != 0))
        {
            properties["word-spacing"] = Pt(words.Resolve(style.FontSize * 0.25));
        }

        if (style["text-decoration-line"] is ListValue lines)
        {
            properties["text-decoration"] = string.Join(" ", lines.Items.OfType<KeywordValue>().Where(k => k.Name != "blink").Select(k => k.Name));
        }

        string whiteSpace = style.Keyword("white-space") ?? "normal";
        properties["linefeed-treatment"] = "preserve"; // line breaks are only those the HTML layout writes: <br>, pre
        properties["white-space-collapse"] = "false";
        // Spaces a line ends with count only where CSS preserves them, as WeasyPrint aligns lines: pre, pre-wrap and
        // break-spaces. Elsewhere the HTML layout has collapsed them already, and the line leaves them out.
        properties["white-space-treatment"] = whiteSpace is "pre" or "pre-wrap" or "break-spaces" ? "preserve" : "ignore-if-surrounding-linefeed";
        properties["wrap-option"] = whiteSpace is "nowrap" or "pre" ? "no-wrap" : "wrap";
        if (style.Keyword("visibility") is "hidden" or "collapse")
        {
            properties["visibility"] = "hidden";
        }

        if (style.Keyword("hyphens") == "auto")
        {
            properties["hyphenate"] = "true";
        }
    }

    private static double LineHeight(ComputedStyle style) => style["line-height"] switch
    {
        NumberValue n => n.Number * style.FontSize,
        LengthValue l => l.Points,
        _ => 1.2 * style.FontSize,
    };

    private static string FontFamily(CssValue value) => value is ListValue families
        ? string.Join(", ", families.Items.Select(f => f switch
        {
            StringValue s => $"'{s.Text.Replace("'", "", StringComparison.Ordinal)}'",
            KeywordValue k => k.Name is "system-ui" or "ui-sans-serif" ? "sans-serif" : k.Name is "ui-serif" ? "serif" : k.Name is "ui-monospace" ? "monospace" : k.Name,
            _ => "serif",
        }))
        : "serif";

    private string Color(CssColor color)
    {
        if (color.A < 1 && color.A > 0)
        {
            _fo.Warn("Colors with transparency are drawn opaque.");
        }

        int Byte(double c) => (int)Math.Round(Math.Clamp(c, 0, 1) * 255, MidpointRounding.AwayFromZero);
        return $"#{Byte(color.R):x2}{Byte(color.G):x2}{Byte(color.B):x2}";
    }

    // Breaks (CSS Fragmentation 3, 3) as XSL-FO's breaks and keeps.
    private static void Breaks(Dictionary<string, string> properties, ComputedStyle style)
    {
        string? Break(string? value) => value switch
        {
            "page" or "always" or "all" => "page",
            "left" or "verso" => "even-page",
            "right" or "recto" => "odd-page",
            _ => null,
        };
        if (Break(style.Keyword("break-before")) is { } before)
        {
            properties["break-before"] = before;
        }

        if (Break(style.Keyword("break-after")) is { } after)
        {
            properties["break-after"] = after;
        }

        if (style.Keyword("break-before") is "avoid" or "avoid-page")
        {
            properties["keep-with-previous.within-page"] = "always";
        }

        if (style.Keyword("break-after") is "avoid" or "avoid-page")
        {
            properties["keep-with-next.within-page"] = "always";
        }

        if (style.Keyword("break-inside") is "avoid" or "avoid-page")
        {
            properties["keep-together.within-page"] = "always";
        }

        properties["orphans"] = ((NumberValue)style["orphans"]).Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        properties["widows"] = ((NumberValue)style["widows"]).Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    // --- Tables (CSS 2.1, 17) ---

    private void Table(FoElement parent, HtmlElement table, ElementStyles styles, double width)
    {
        ComputedStyle style = styles.Element;
        _counters.Apply(table, style, listItem: false);
        var box = new Box(style, width, contentBox: true); // a table's width is its content's, as WeasyPrint sizes it whatever box-sizing says
        List<HtmlElement> children = [.. table.Children.OfType<HtmlElement>().Where(e => _styles.Styles(e).Element.Display != "none")];
        List<HtmlElement> captions = [.. children.Where(e => _styles.Styles(e).Element.Display == "table-caption")];
        foreach (HtmlElement caption in captions.Where(c => _styles.Styles(c).Element.Keyword("caption-side") != "bottom"))
        {
            Block(parent, caption, box.ContentWidth);
        }

        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        Margins(properties, box);
        Decoration(properties, style, box);
        Text(properties, style);
        Breaks(properties, style);
        Id(properties, table);
        if (box.Width is { } fixedWidth)
        {
            // Collapsed, the columns take the width, the outer borders half outside it (CSS 2.1, 17.6.2); separate, the border
            // and padding are around it.
            properties["width"] = Pt(fixedWidth + (style.Keyword("border-collapse") == "collapse" ? 0 : box.PaddingLeft + box.PaddingRight + box.BorderLeft + box.BorderRight));
        }

        properties["border-collapse"] = style.Keyword("border-collapse") ?? "separate";
        if (style["border-spacing"] is ListValue { Items: [LengthValue h, LengthValue v] })
        {
            properties["border-separation"] = $"{Pt(h.Points)} {Pt(v.Points)}";
        }

        // Fixed only with a width, as WeasyPrint lays it out; else the columns are sized from their content.
        properties["table-layout"] = style.Keyword("table-layout") == "fixed" && box.Width is not null ? "fixed" : "auto";
        FoElement fo = _fo.Add(parent, "table", properties);
        _counters.Enter();
        foreach (HtmlElement column in Columns(children))
        {
            var columnProperties = new Dictionary<string, string>(StringComparer.Ordinal);
            if (_styles.Styles(column).Element.Length("width") is { } columnWidth)
            {
                columnProperties["column-width"] = columnWidth.IsPercentage ? $"{columnWidth.Percent}%" : Pt(columnWidth.Points);
            }

            if (int.TryParse(column.GetAttribute("span"), out int span) && span > 1)
            {
                columnProperties["number-columns-repeated"] = span.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            _fo.Add(fo, "table-column", columnProperties);
        }

        // Its row groups: the first header and footer, every body; rows outside a group are a body of their own (17.2.1).
        HtmlElement? header = children.FirstOrDefault(e => Display(e) == "table-header-group");
        HtmlElement? footer = children.FirstOrDefault(e => Display(e) == "table-footer-group");
        if (header is not null)
        {
            Rows(_fo.Add(fo, "table-header", GroupProperties(header)), header, box.ContentWidth);
        }

        if (footer is not null)
        {
            Rows(_fo.Add(fo, "table-footer", GroupProperties(footer)), footer, box.ContentWidth);
        }

        var loose = new List<HtmlElement>();
        bool anyBody = false;
        void FlushLoose()
        {
            if (loose.Count > 0)
            {
                FoElement body = _fo.Add(fo, "table-body");
                foreach (HtmlElement row in loose)
                {
                    Row(body, row, box.ContentWidth);
                }

                loose.Clear();
                anyBody = true;
            }
        }

        foreach (HtmlElement child in children.Where(e => e != header && e != footer))
        {
            switch (Display(child))
            {
                case "table-row-group" or "table-header-group" or "table-footer-group":
                    FlushLoose();
                    Rows(_fo.Add(fo, "table-body", GroupProperties(child)), child, box.ContentWidth);
                    anyBody = true;
                    break;
                case "table-row":
                    loose.Add(child);
                    break;
            }
        }

        FlushLoose();
        if (!anyBody)
        {
            _fo.Add(_fo.Add(_fo.Add(_fo.Add(fo, "table-body"), "table-row"), "table-cell"), "block"); // a table needs a body
        }

        _counters.Leave();
        foreach (HtmlElement caption in captions.Where(c => _styles.Styles(c).Element.Keyword("caption-side") == "bottom"))
        {
            Block(parent, caption, box.ContentWidth);
        }
    }

    private string Display(HtmlElement element) => _styles.Styles(element).Element.Display;

    // The table's columns: col elements, alone or in colgroups.
    private IEnumerable<HtmlElement> Columns(List<HtmlElement> children)
    {
        foreach (HtmlElement child in children)
        {
            if (Display(child) == "table-column")
            {
                yield return child;
            }
            else if (Display(child) == "table-column-group")
            {
                foreach (HtmlElement column in child.Children.OfType<HtmlElement>().Where(c => Display(c) == "table-column"))
                {
                    yield return column;
                }
            }
        }
    }

    private Dictionary<string, string> GroupProperties(HtmlElement group)
    {
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        ComputedStyle style = _styles.Styles(group).Element;
        Background(properties, style);
        Text(properties, style);
        return properties;
    }

    private void Rows(FoElement group, HtmlElement source, double width)
    {
        _counters.Apply(source, _styles.Styles(source).Element, listItem: false);
        _counters.Enter();
        foreach (HtmlElement row in source.Children.OfType<HtmlElement>().Where(e => Display(e) == "table-row"))
        {
            Row(group, row, width);
        }

        _counters.Leave();
    }

    private void Row(FoElement group, HtmlElement row, double width)
    {
        ComputedStyle style = _styles.Styles(row).Element;
        _counters.Apply(row, style, listItem: false);
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        Background(properties, style);
        Text(properties, style);
        Breaks(properties, style);
        Id(properties, row);
        if (style.Length("height") is { IsPercentage: false, Points: > 0 } height)
        {
            properties["height"] = Pt(height.Points);
        }

        FoElement fo = _fo.Add(group, "table-row", properties);
        List<HtmlElement> cells = [.. row.Children.OfType<HtmlElement>().Where(e => Display(e) == "table-cell")];
        _counters.Enter();
        foreach (HtmlElement cell in cells)
        {
            Cell(fo, cell, width / Math.Max(1, cells.Count));
        }

        if (cells.Count == 0)
        {
            _fo.Add(_fo.Add(fo, "table-cell"), "block");
        }

        _counters.Leave();
    }

    private void Cell(FoElement row, HtmlElement cell, double width)
    {
        ElementStyles styles = _styles.Styles(cell);
        ComputedStyle style = styles.Element;
        _counters.Apply(cell, style, listItem: false);
        var box = new Box(style, width);
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        Decoration(properties, style, box);
        Id(properties, cell);
        if (int.TryParse(cell.GetAttribute("colspan"), out int columns) && columns > 1)
        {
            properties["number-columns-spanned"] = columns.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (int.TryParse(cell.GetAttribute("rowspan"), out int rows) && rows > 1)
        {
            properties["number-rows-spanned"] = rows.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (style.Length("width") is { } cellWidth)
        {
            properties["width"] = cellWidth.IsPercentage ? $"{cellWidth.Percent.ToString(System.Globalization.CultureInfo.InvariantCulture)}%" : Pt(cellWidth.Points);
        }

        properties["display-align"] = style.Keyword("vertical-align") switch
        {
            "middle" => "center",
            "bottom" => "after",
            _ => "before",
        };
        FoElement fo = _fo.Add(row, "table-cell", properties);
        var text = new Dictionary<string, string>(StringComparer.Ordinal);
        Text(text, style);
        Content(_fo.Add(fo, "block", text), cell, styles, box.ContentWidth);
    }
}
