using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PdfOmnibus.Fo;
using PdfOmnibus.Html.Css;
using PdfOmnibus.Html.Style;

namespace PdfOmnibus.Html.Layout;

/// <summary>
/// Lays styled HTML out as formatting objects (ADR 0005): each box the CSS visual formatting model makes becomes the
/// formatting object XSL 1.1 has for it, its computed values written as XSL-FO properties. Blocks are fo:blocks
/// (in an fo:block-container when they have a size), inline boxes fo:inlines, list items list blocks, tables tables;
/// images are external graphics, inline SVG foreign objects, links basic links. White space is handled here, as CSS
/// Text 3 says, so the formatter keeps what it is given. Layout modes PdfOmnibus doesn't do are refused by name.
/// </summary>
internal sealed partial class HtmlLayout
{
    private readonly HtmlDocument _document;
    private readonly StyleResolver _styles;
    private readonly FoBuilder _fo;
    private readonly CounterStyles _counterStyles;
    private readonly Counters _counters = new();
    private readonly Uri? _base;
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private readonly PageRules _pageRules;
    private int _quotes;
    private bool _lineStart = true; // at a line's start or right after a space: a collapsible space here goes
    private FoElement? _pendingSpace; // a collapsible space waiting to see whether the line goes on
    private readonly bool _loads; // a resource loader reads images, whatever their URL; without one, only files are read

    private HtmlLayout(HtmlDocument document, StyleResolver styles, IReadOnlyList<CssStyleSheet> sheets, Uri? baseUri, FoOptions? options)
    {
        _document = document;
        _styles = styles;
        _fo = new FoBuilder((options ?? new FoOptions()) with { CssMargins = true, CssTables = true, CssPositions = true });
        _counterStyles = new CounterStyles([StyleResolver.UserAgent, .. sheets]);
        _base = baseUri;
        _pageRules = new PageRules([StyleResolver.UserAgent, .. sheets]);
        _loads = options?.LoadResource is not null;
    }

    /// <summary>
    /// The FO tree of a document: its stylesheets read (&lt;style&gt;, and &lt;link&gt; through <paramref name="load"/>),
    /// its styles resolved, its boxes laid out as formatting objects.
    /// </summary>
    /// <param name="document">The parsed document.</param>
    /// <param name="location">Where the document is, for relative URLs; null resolves them against the current directory.</param>
    /// <param name="load">Reads a linked or imported stylesheet; null leaves them out.</param>
    /// <param name="options">The formatter's options.</param>
    /// <exception cref="HtmlException">A layout mode PdfOmnibus doesn't do: flexbox, grid, floats, absolute positioning, ...</exception>
    public static FoDocument Build(HtmlDocument document, Uri? location = null, Func<Uri, string?>? load = null, FoOptions? options = null) =>
        Build(document, location, load, options, out _);

    /// <summary>The FO tree of a document, and the fonts its @font-face rules give, for the formatter to look in first.</summary>
    /// <param name="document">The parsed document.</param>
    /// <param name="location">Where the document is, for relative URLs; null resolves them against the current directory.</param>
    /// <param name="load">Reads a linked or imported stylesheet; null leaves them out.</param>
    /// <param name="options">The formatter's options.</param>
    /// <param name="fonts">The faces of the document's @font-face rules.</param>
    /// <exception cref="HtmlException">A layout mode PdfOmnibus doesn't do: flexbox, grid, floats, absolute positioning, ...</exception>
    /// <param name="before">Author stylesheets before the document's own, which these override.</param>
    /// <param name="after">Author stylesheets after the document's own, which override them.</param>
    public static FoDocument Build(HtmlDocument document, Uri? location, Func<Uri, string?>? load, FoOptions? options, out PdfOmnibus.Fonts.IFontResolver fonts,
        IEnumerable<string>? before = null, IEnumerable<string>? after = null)
    {
        var warnings = new List<string>();
        var media = new CssMedia();
        List<CssStyleSheet> sheets =
        [
            .. (before ?? []).Select(css => CssStyleSheet.Parse(css, media, location, load)),
            .. StyleResolver.DocumentSheets(document, media, location, load, warnings),
            .. (after ?? []).Select(css => CssStyleSheet.Parse(css, media, location, load)),
        ];
        PageSetup page = PageSetup.Of([StyleResolver.UserAgent, .. sheets]);
        var styles = new StyleResolver(sheets, (page.Width - page.Margins.Left - page.Margins.Right, page.Height - page.Margins.Top - page.Margins.Bottom));
        styles.Resolve(document);
        Uri? baseUri = document.Descendants().FirstOrDefault(e => e.Is("base") && e.GetAttribute("href") is not null) is { } baseElement
            && Uri.TryCreate(location, baseElement.GetAttribute("href"), out Uri? resolved) ? resolved : location;
        var layout = new HtmlLayout(document, styles, sheets, baseUri, options);
        foreach (string warning in warnings)
        {
            layout._fo.Warn(warning);
        }

        fonts = FontFaces.Load(sheets, baseUri, layout._fo.Warn, options?.LoadResource);

        return layout.Build();
    }

    private FoDocument Build()
    {
        Pages(_fo.Add(_fo.Root, "layout-master-set"));

        foreach (string warning in _styles.Warnings)
        {
            _fo.Warn(warning);
        }

        return _fo.Build(Info());
    }

    // The title, author, subject and keywords WeasyPrint takes from <title> and <meta> (HTML, 4.2.5.1).
    private Dictionary<string, string> Info()
    {
        var info = new Dictionary<string, string>(StringComparer.Ordinal);
        if (_document.Title is { Length: > 0 } title)
        {
            info["title"] = title;
        }

        foreach (HtmlElement meta in _document.Descendants().Where(e => e.Is("meta")))
        {
            string? name = meta.GetAttribute("name")?.ToLowerInvariant(), content = meta.GetAttribute("content");
            string? key = name switch { "author" => "author", "description" => "subject", "keywords" => "keywords", "generator" => "creator", _ => null };
            if (key is not null && content is not null)
            {
                info[key] = content;
            }
        }

        return info;
    }

    // --- Blocks ---

    private void Block(FoElement parent, HtmlElement element, double width)
    {
        ElementStyles styles = _styles.Styles(element);
        ComputedStyle style = styles.Element;
        Refuse(element, style);
        string display = style.Display;
        if (display == "none" || (style.Keyword("position") == "fixed" && element != _placing))
        {
            return; // a fixed box is drawn on every page, from the static content
        }

        if (IsRunning(style) && element != _running)
        {
            Running(parent, element, style, width);
            return;
        }

        if (display is "table" or "inline-table")
        {
            Table(parent, element, styles, width);
            return;
        }

        if (display.Contains("list-item", StringComparison.Ordinal) && style.Keyword("list-style-position") == "outside")
        {
            ListItem(parent, element, styles, width);
            return;
        }

        _counters.Apply(element, style, listItem: display.Contains("list-item", StringComparison.Ordinal));
        var box = new Box(style, width);
        FoElement target = parent;
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        if (box.Width is not null || box.Height is not null)
        {
            // A sized block: a block-container of that size holds it (XSL 1.1, 6.5.3), with its margins, padding, border
            // and background, so they reach the height it is given.
            Dictionary<string, string> container = Between(Container(box), element);
            Decoration(container, style, box);
            target = _fo.Add(parent, "block-container", container);
            properties["margin-left"] = properties["margin-right"] = "0pt";
        }
        else
        {
            Margins(properties, box);
            Between(properties, element);
            Decoration(properties, style, box);
        }

        Text(properties, style);
        Breaks(properties, style);
        Id(properties, element);
        Bookmark(properties, element, style);
        FoElement block = _fo.Add(target, "block", properties);
        StringSet(block, element, style);
        if (display.Contains("list-item", StringComparison.Ordinal))
        {
            Marker(block, element, styles); // inside: the marker is the first inline content
        }

        Content(block, element, styles, box.ContentWidth);
    }

    // An element's content: ::before, its children, ::after (CSS 2.1, 12.1).
    private void Content(FoElement block, HtmlElement element, ElementStyles styles, double width)
    {
        _lineStart = true;
        _pendingSpace = null;
        _counters.Enter();
        Generated(block, element, styles, "before", width);
        foreach (HtmlNode child in element.Children)
        {
            // Named pages: the body's children of this page sequence only.
            if (_only is not null && element == _document.Body && (child is not HtmlElement e || !_only.Contains(e)))
            {
                continue;
            }

            Node(block, child, styles.Element, width);
        }

        Generated(block, element, styles, "after", width);
        _counters.Leave();
        _pendingSpace = null; // a space at a block's end goes
        _lineStart = true;
    }

    private void Node(FoElement parent, HtmlNode node, ComputedStyle parentStyle, double width)
    {
        switch (node)
        {
            case HtmlText text:
                Text(parent, text.Data, parentStyle);
                break;
            case HtmlElement element when element.Namespace == HtmlNamespace.Svg && element.Name == "svg":
                Svg(parent, element);
                break;
            case HtmlElement element when element.Namespace == HtmlNamespace.Html:
                ComputedStyle style = _styles.Styles(element).Element;
                if (IsBlockLevel(style.Display))
                {
                    _pendingSpace = null;
                    Block(parent, element, width);
                    _lineStart = true;
                }
                else
                {
                    Inline(parent, element, width);
                }

                break;
        }
    }

    private static bool IsBlockLevel(string display) => display is "block" or "list-item" or "table" or "flow-root" or "table-caption" or "flex" or "grid"
        || (display.StartsWith("table-", StringComparison.Ordinal) && display != "table-cell");

    // --- Inline boxes ---

    private void Inline(FoElement parent, HtmlElement element, double width)
    {
        ElementStyles styles = _styles.Styles(element);
        ComputedStyle style = styles.Element;
        Refuse(element, style);
        if (style.Display == "none" || style.Keyword("position") == "fixed")
        {
            return;
        }

        if (IsRunning(style) && element != _running)
        {
            Running(parent, element, style, width);
            return;
        }

        StringSet(parent, element, style);
        switch (element.Name)
        {
            case "img":
                _counters.Apply(element, style, listItem: false);
                Image(parent, element, style, width);
                return;
            case "br":
                FlushSpace(drop: true);
                _fo.Text(parent, "\n");
                _lineStart = true;
                return;
            case "wbr":
                _fo.Text(parent, "​");
                return;
        }

        if (style.Display == "inline-block")
        {
            InlineBlock(parent, element, styles, width);
            return;
        }

        if (style.Display == "inline-table")
        {
            _fo.Warn($"display: inline-table is laid out inline for now (at {Path(element)}).");
        }

        _counters.Apply(element, style, listItem: false);
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        InlineDecoration(properties, style);
        Text(properties, style);
        Id(properties, element);
        string name = "inline";
        if (element.Is("a") && element.GetAttribute("href") is { } href)
        {
            name = "basic-link";
            if (href.StartsWith('#') && href.Length > 1)
            {
                properties["internal-destination"] = href[1..];
            }
            else if (Resolve(href) is { } target)
            {
                properties["external-destination"] = $"url('{target.AbsoluteUri}')";
            }
            else
            {
                name = "inline";
            }
        }

        FlushSpace(drop: false);
        FoElement inline = _fo.Add(parent, name, properties);
        _counters.Enter();
        Generated(inline, element, styles, "before", width);
        foreach (HtmlNode child in element.Children)
        {
            Node(inline, child, style, width);
        }

        Generated(inline, element, styles, "after", width);
        _counters.Leave();
    }

    // An inline-block: an fo:inline-container, as wide as its width says or as its content (shrink-to-fit), holding a
    // block with its padding, border and background (CSS 2.1, 10.3.9).
    private void InlineBlock(FoElement parent, HtmlElement element, ElementStyles styles, double width)
    {
        ComputedStyle style = styles.Element;
        _counters.Apply(element, style, listItem: false);
        var box = new Box(style, width);
        var container = new Dictionary<string, string>(StringComparer.Ordinal);
        if (box.Width is { } given)
        {
            container["width"] = Pt(given + box.PaddingLeft + box.PaddingRight + box.BorderLeft + box.BorderRight);
        }

        if (box.MarginLeft != 0 || box.MarginRight != 0)
        {
            _fo.Warn($"An inline-block's left and right margins aren't laid out yet (at {Path(element)}).");
        }

        Id(container, element);
        FlushSpace(drop: false);
        FoElement fo = _fo.Add(parent, "inline-container", container);
        var properties = new Dictionary<string, string>(StringComparer.Ordinal) { ["margin-left"] = "0pt", ["margin-right"] = "0pt" };
        Decoration(properties, style, box);
        Text(properties, style);
        Content(_fo.Add(fo, "block", properties), element, styles, box.ContentWidth);
        _lineStart = false; // what follows is on the same line, a space before it kept
        _pendingSpace = null;
    }

    // --- Text and white space (CSS Text 3, 4) ---

    private void Text(FoElement parent, string data, ComputedStyle style)
    {
        string whiteSpace = style.Keyword("white-space") ?? "normal";
        bool collapse = whiteSpace is "normal" or "nowrap" or "pre-line";
        bool keepLines = whiteSpace is "pre" or "pre-wrap" or "pre-line" or "break-spaces";
        string text = Transform(data, style.Keyword("text-transform"));
        if (!collapse)
        {
            FlushSpace(drop: false);
            _fo.Text(parent, text);
            _lineStart = text.EndsWith('\n');
            return;
        }

        // Runs of spaces, tabs and (unless kept) line breaks are one space; at a line's start none.
        string collapsed = keepLines
            ? CollapsedSpaces().Replace(text.Replace("\t", " ", StringComparison.Ordinal), " ").Replace(" \n", "\n", StringComparison.Ordinal).Replace("\n ", "\n", StringComparison.Ordinal)
            : CollapsedWhiteSpace().Replace(text, " ");
        foreach (string piece in SplitKeepingSpaces(collapsed))
        {
            if (piece == " ")
            {
                if (!_lineStart)
                {
                    _pendingSpace ??= parent;
                }

                continue;
            }

            if (piece == "\n")
            {
                FlushSpace(drop: true);
                _fo.Text(parent, "\n");
                _lineStart = true;
                continue;
            }

            FlushSpace(drop: false);
            _fo.Text(parent, piece);
            _lineStart = false;
        }
    }

#if NET
    [GeneratedRegex(CollapsedWhiteSpaceText)]
    private static partial Regex CollapsedWhiteSpace();

    [GeneratedRegex(CollapsedSpacesText)]
    private static partial Regex CollapsedSpaces();
#else
    private static readonly Regex CollapsedWhiteSpaceRegex = new(CollapsedWhiteSpaceText, RegexOptions.Compiled);
    private static readonly Regex CollapsedSpacesRegex = new(CollapsedSpacesText, RegexOptions.Compiled);

    private static Regex CollapsedWhiteSpace() => CollapsedWhiteSpaceRegex;

    private static Regex CollapsedSpaces() => CollapsedSpacesRegex;
#endif

    private const string CollapsedWhiteSpaceText = @"[ \t\n\r\f]+";
    private const string CollapsedSpacesText = @"[ \t]+";

    // Text into words, single spaces and line breaks.
    private static IEnumerable<string> SplitKeepingSpaces(string text)
    {
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is ' ' or '\n')
            {
                if (i > start)
                {
                    yield return text[start..i];
                }

                yield return text[i].ToString();
                start = i + 1;
            }
        }

        if (start < text.Length)
        {
            yield return text[start..];
        }
    }

    // A space kept back is written where it was, when more of the line follows; dropped at a line's end. A collapsible
    // space right after it, in this element or another, goes (CSS Text 3, 4.1.1).
    private void FlushSpace(bool drop)
    {
        if (_pendingSpace is { } at && !drop)
        {
            _fo.Text(at, " ");
            _lineStart = true;
        }

        _pendingSpace = null;
    }

    private static string Transform(string text, string? transform) => transform switch
    {
        "uppercase" => text.ToUpperInvariant(),
        "lowercase" => text.ToLowerInvariant(),
        "capitalize" => Regex.Replace(text, @"(?<![\p{L}\p{N}'’])\p{Ll}", m => m.Value.ToUpperInvariant()),
        _ => text,
    };

    // --- Generated content (CSS 2.1, 12) ---

    private void Generated(FoElement parent, HtmlElement element, ElementStyles styles, string pseudo, double width)
    {
        if (!styles.PseudoElements.TryGetValue(pseudo, out ComputedStyle? style) || style["content"] is not ListValue content || style.Display == "none")
        {
            return;
        }

        _counters.Apply(element, style, listItem: false);
        string text = ContentText(content, element);
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        Text(properties, style);
        if (IsBlockLevel(style.Display))
        {
            var box = new Box(style, width);
            Margins(properties, box);
            Decoration(properties, style, box);
            FoElement block = _fo.Add(parent, "block", properties);
            _lineStart = true;
            Text(block, text, style);
            _lineStart = true;
            return;
        }

        InlineDecoration(properties, style);
        FlushSpace(drop: false);
        FoElement inline = _fo.Add(parent, "inline", properties);
        Text(inline, text, style);
    }

    // A content list's text: strings, counters, attributes, quotes (CSS 2.1, 12.2 to 12.4).
    private string ContentText(ListValue content, HtmlElement element)
    {
        var text = new StringBuilder();
        foreach (CssValue item in content.Items)
        {
            switch (item)
            {
                case StringValue s:
                    text.Append(s.Text);
                    break;
                case KeywordValue { Name: "open-quote" }:
                    text.Append(Quote(element, open: true));
                    break;
                case KeywordValue { Name: "close-quote" }:
                    text.Append(Quote(element, open: false));
                    break;
                case KeywordValue { Name: "no-open-quote" }:
                    _quotes++;
                    break;
                case KeywordValue { Name: "no-close-quote" }:
                    _quotes = Math.Max(0, _quotes - 1);
                    break;
                case FunctionValue { Name: "counter" } counter when counter.Arguments.FirstOrDefault() is KeywordValue name:
                    string counterStyle = (counter.Arguments.ElementAtOrDefault(1) as KeywordValue)?.Name ?? "decimal";
                    text.Append(counterStyle == "none" ? "" : _counterStyles.Representation(_counters.Value(name.Name), counterStyle));
                    break;
                case FunctionValue { Name: "counters" } counters when counters.Arguments is [KeywordValue name, StringValue separator, ..]:
                    string style = (counters.Arguments.ElementAtOrDefault(2) as KeywordValue)?.Name ?? "decimal";
                    text.Append(string.Join(separator.Text, _counters.Values(name.Name).Select(v => _counterStyles.Representation(v, style))));
                    break;
                case FunctionValue { Name: "content" }:
                    text.Append(TextContent(element));
                    break;
                case FunctionValue { Name: "attr" } attr when attr.Arguments.FirstOrDefault() is KeywordValue attribute:
                    text.Append(element.GetAttribute(attribute.Name.ToLowerInvariant()) ?? "");
                    break;
                case FunctionValue function:
                    _fo.Warn($"{function.Name}() in content isn't laid out yet; it was left out (at {Path(element)}).");
                    break;
            }
        }

        return text.ToString();
    }

    // Quotes by depth (CSS Generated Content 3, 3.3): auto gives the typographic double then single quotes.
    private string Quote(HtmlElement element, bool open)
    {
        ComputedStyle style = _styles.Styles(element).Element;
        string[] quotes = style["quotes"] is ListValue list ? [.. list.Items.OfType<StringValue>().Select(s => s.Text)] : style.Keyword("quotes") == "none" ? [] : ["“", "”", "‘", "’"];
        if (!open)
        {
            _quotes = Math.Max(0, _quotes - 1);
        }

        int pair = Math.Min(_quotes, (quotes.Length / 2) - 1);
        string quote = quotes.Length == 0 ? "" : quotes[(pair * 2) + (open ? 0 : 1)];
        if (open)
        {
            _quotes++;
        }

        return quote;
    }

    // --- Lists (CSS Lists 3) ---

    private void ListItem(FoElement parent, HtmlElement element, ElementStyles styles, double width)
    {
        ComputedStyle style = styles.Element;
        _counters.Apply(element, style, listItem: true);
        var box = new Box(style, width);

        // The marker hangs left of the item's content: the list block starts that far before it, its body there.
        ComputedStyle marker = styles.PseudoElements.GetValueOrDefault("marker") ?? style;
        string text = MarkerText(element, styles);
        double distance = Math.Max(2 * marker.FontSize, text.Length * 0.6 * marker.FontSize);
        var properties = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["provisional-distance-between-starts"] = Pt(distance),
            ["provisional-label-separation"] = "0pt",
        };
        Margins(properties, box);
        properties["margin-left"] = Pt(box.MarginLeft - distance);
        Breaks(properties, style);
        Id(properties, element);
        FoElement list = _fo.Add(parent, "list-block", properties);
        FoElement item = _fo.Add(list, "list-item");
        var labelText = new Dictionary<string, string>(StringComparer.Ordinal) { ["text-align"] = "end" };
        Text(labelText, marker);
        labelText["text-align"] = "end";
        FoElement label = _fo.Add(_fo.Add(item, "list-item-label", new Dictionary<string, string> { ["end-indent"] = "label-end()" }), "block", labelText);

        // The space a marker ends with ("1. ", "• ") stays between it and the content, as WeasyPrint lays it out: a
        // no-break space, which the label's line keeps at its end.
        string trimmed = text.TrimEnd(' ');
        _fo.Text(label, trimmed + new string(' ', text.Length - trimmed.Length));
        var bodyProperties = new Dictionary<string, string>(StringComparer.Ordinal) { ["margin-left"] = "0pt", ["margin-right"] = "0pt" };
        Decoration(bodyProperties, style, box);
        Text(bodyProperties, style);
        FoElement body = _fo.Add(_fo.Add(item, "list-item-body", new Dictionary<string, string> { ["start-indent"] = "body-start()" }), "block", bodyProperties);
        Content(body, element, styles, box.ContentWidth);
    }

    // An inside marker: the marker's text as the first inline content.
    private void Marker(FoElement block, HtmlElement element, ElementStyles styles)
    {
        string text = MarkerText(element, styles);
        if (text.Length == 0)
        {
            return;
        }

        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        Text(properties, styles.PseudoElements.GetValueOrDefault("marker") ?? styles.Element);
        _fo.Text(_fo.Add(block, "inline", properties), text);
        _lineStart = false;
    }

    // ::marker's content if it has one; else the list style's string or counter (CSS Lists 3, 3).
    private string MarkerText(HtmlElement element, ElementStyles styles)
    {
        ComputedStyle style = styles.Element;
        if (styles.PseudoElements.GetValueOrDefault("marker") is { } marker && marker["content"] is ListValue content)
        {
            return ContentText(content, element);
        }

        return style["list-style-type"] switch
        {
            StringValue text => text.Text,
            KeywordValue { Name: "none" } => "",
            KeywordValue type => _counterStyles.Marker(_counters.Value("list-item"), type.Name),
            _ => "",
        };
    }

    // --- Images and SVG ---

    private void Image(FoElement parent, HtmlElement image, ComputedStyle style, double width)
    {
        string? src = image.GetAttribute("src");
        if (string.IsNullOrWhiteSpace(src))
        {
            return;
        }

        string source;
        if (src.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            source = src.Trim();
        }
        else if (Resolve(src) is { } resolved && (resolved.IsFile || _loads))
        {
            source = resolved.AbsoluteUri;
        }
        else
        {
            throw new HtmlException($"The image \"{src}\" isn't a local file or a data: URL (at {Path(image)}): PdfOmnibus reads images from files; fetch it first.");
        }

        var properties = new Dictionary<string, string>(StringComparer.Ordinal) { ["src"] = $"url('{source.Replace("'", "%27", StringComparison.Ordinal)}')" };
        if (style.Length("width") is { } w)
        {
            properties["content-width"] = Pt(w.Resolve(width));
        }

        if (style.Length("height") is { } h && !h.IsPercentage)
        {
            properties["content-height"] = Pt(h.Points);
        }

        if (properties.ContainsKey("content-width") && properties.ContainsKey("content-height"))
        {
            properties["scaling"] = "non-uniform"; // both given: stretched to them, as CSS sizes a replaced element
        }

        if (style.Length("max-width") is { } max && !properties.ContainsKey("content-width"))
        {
            properties["content-width"] = "scale-down-to-fit";
            properties["width"] = Pt(max.Resolve(width));
        }

        Id(properties, image);
        FlushSpace(drop: false);
        _fo.Add(parent, "external-graphic", properties);
        _lineStart = false;
    }

    // Inline SVG: the svg element's tree as XML, drawn as SVG is in XSL-FO.
    private void Svg(FoElement parent, HtmlElement svg)
    {
        FlushSpace(drop: false);
        XElement xml = ToXml(svg);

        // Its size: CSS width and height, else its attributes, else its viewBox's, else 300 by 150px, the default size
        // of a replaced element (CSS 2.1, 10.3.2).
        ComputedStyle style = _styles.Styles(svg).Element;
        foreach (var (property, fallback) in new[] { ("width", "300"), ("height", "150") })
        {
            if (style.Length(property) is { IsPercentage: false } length)
            {
                xml.SetAttributeValue(property, Pt(length.Points));
            }
            else if (xml.Attribute(property) is null && xml.Attribute("viewBox") is null)
            {
                xml.SetAttributeValue(property, fallback);
            }
        }

        _fo.Svg(parent, xml);
        _lineStart = false;
    }

    // What CSS inherits into an svg from the page around it: its text goes on in that font, and currentColor is that color.
    private static readonly string[] SvgInherited = ["font-family", "font-size", "font-weight", "font-style", "letter-spacing", "word-spacing", "visibility", "color"];

    // What a style sheet may give an element of an svg, besides: the properties of text the SVG reader knows, and display.
    private static readonly string[] SvgGiven = [.. SvgInherited, "font-variant-caps", "text-decoration-line", "direction", "writing-mode", "display"];

    // The computed values an svg's element takes from the page's style sheets, and the svg itself from the page around it,
    // as a style attribute: they win over the element's attributes, and its own style attribute is in them already. A font
    // shorthand there, which the SVG reader doesn't know, is among them as its parts.
    private void StyleSvg(HtmlElement element, XElement xml)
    {
        ComputedStyle style = _styles.Styles(element).Element;
        bool outermost = element.Parent is not HtmlElement { Namespace: HtmlNamespace.Svg };
        List<string> css = [.. (xml.Attribute("style")?.Value ?? "").Split(';').Where(d => !d.Split(':')[0].Trim().Equals("font", StringComparison.OrdinalIgnoreCase))];
        foreach (string property in SvgGiven.Where(p => style.Given.Contains(p) || (outermost && SvgInherited.Contains(p))))
        {
            var (name, value) = property switch
            {
                "font-family" => (property, FontFamily(style[property]).Replace(";", "", StringComparison.Ordinal)),
                "font-size" or "letter-spacing" or "word-spacing" => (property, Pt(style.Length(property)?.Points ?? 0)),
                "font-weight" => (property, ((NumberValue)style[property]).Number.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                "color" => (property, style.Color(property) is { A: > 0 } color ? Color(color) : "transparent"),
                "font-variant-caps" => ("font-variant", style.Keyword(property) ?? "normal"),
                "text-decoration-line" => ("text-decoration", style[property] is ListValue lines ? string.Join(" ", lines.Items) : "none"),
                _ => (property, style.Keyword(property)),
            };
            css.Add($"{name}:{value}");
        }

        xml.SetAttributeValue("style", string.Join(";", css));
    }

    // Names HTML allows that XML doesn't (a colon in an unprefixed name, say) are left out, as an XML serializer would.
    private XElement ToXml(HtmlElement element)
    {
        XNamespace ns = element.Namespace == HtmlNamespace.Svg ? "http://www.w3.org/2000/svg" : element.Namespace == HtmlNamespace.MathML ? "http://www.w3.org/1998/Math/MathML" : "http://www.w3.org/1999/xhtml";
        var xml = new XElement(ns + element.Name);
        foreach (HtmlAttribute attribute in element.Attributes)
        {
            if (!IsXmlName(attribute.Name) || (attribute.Prefix is null && attribute.Name == "xmlns"))
            {
                continue;
            }

            XName name = attribute.Prefix switch
            {
                "xlink" => XName.Get(attribute.Name, "http://www.w3.org/1999/xlink"),
                "xml" => XNamespace.Xml + attribute.Name,
                "xmlns" => XNamespace.Xmlns + attribute.Name,
                _ => attribute.Name,
            };
            if (xml.Attribute(name) is null)
            {
                xml.SetAttributeValue(name, attribute.Value);
            }
        }

        if (element.Namespace == HtmlNamespace.Svg)
        {
            StyleSvg(element, xml);
        }

        foreach (HtmlNode child in element.Children)
        {
            if (child is HtmlElement e && IsXmlName(e.Name))
            {
                xml.Add(ToXml(e));
            }
            else if (child is HtmlText t)
            {
                xml.Add(new XText(t.Data));
            }
        }

        return xml;
    }

    private static bool IsXmlName(string name)
    {
        try
        {
            System.Xml.XmlConvert.VerifyNCName(name);
            return true;
        }
        catch (System.Xml.XmlException)
        {
            return false;
        }
    }

    // --- Helpers ---

    private Uri? Resolve(string address)
    {
        string trimmed = address.Trim();
        return _base is not null && Uri.TryCreate(_base, trimmed, out Uri? resolved) ? resolved
            : Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? absolute) ? absolute
            : Uri.TryCreate(System.IO.Path.GetFullPath(trimmed), UriKind.Absolute, out Uri? local) ? local
            : null;
    }

    // html and body between two page sequences of named pages: no margin at the break.
    private Dictionary<string, string> Between(Dictionary<string, string> properties, HtmlElement element)
    {
        if (_noTopMargin.Contains(element))
        {
            properties["space-before"] = "0pt";
        }

        if (_noBottomMargin.Contains(element))
        {
            properties["space-after"] = "0pt";
        }

        return properties;
    }

    private void Id(Dictionary<string, string> properties, HtmlElement element)
    {
        if (element.Id is { Length: > 0 } id && _ids.Add(id))
        {
            properties["id"] = id;
        }
    }

    // A running element (position: running()) is shown in page margin boxes, not where it is.
    private static bool IsRunning(ComputedStyle style) => style["position"] is FunctionValue { Name: "running" };

    // ADR 0005: layouts PdfOmnibus doesn't do are refused by name, not laid out wrong.
    private static void Refuse(HtmlElement element, ComputedStyle style)
    {
        string? problem = style.Display switch
        {
            "flex" or "inline-flex" or "grid" or "inline-grid" => $"display: {style.Display}",
            _ => null,
        };
        problem ??= style.Keyword("float") is "left" or "right" or "inline-start" or "inline-end" ? $"float: {style.Keyword("float")}" : null;
        problem ??= style.Keyword("position") switch
        {
            "absolute" => "position: absolute",
            "relative" when new[] { "top", "right", "bottom", "left" }.Any(side => style.Length(side) is { Points: not 0 } or { Percent: not 0 }) => "position: relative with an offset",
            _ => null,
        };
        problem ??= style.Keyword("writing-mode") is { } mode && mode != "horizontal-tb" ? $"writing-mode: {mode}" : null;
        problem ??= style.Keyword("direction") == "rtl" ? "direction: rtl" : null;
        // Nothing that isn't shown is laid out, and neither property applies to a run of inline text (CSS Transforms 1, 3;
        // Multicol 1, 3): only to boxes, and replaced elements such as images.
        problem ??= style.Display == "none" || (style.Display == "inline" && element.Name is not ("img" or "svg")) ? null : style.UnsupportedLayout;
        if (problem is not null)
        {
            throw new HtmlException($"{problem} isn't supported (at {Path(element)}): PdfOmnibus lays out blocks, inline text, tables and lists; flexbox, grid, floats and positioning come later.");
        }
    }

    internal static string Path(HtmlElement element)
    {
        var parts = new List<string>();
        for (HtmlNode? node = element; node is HtmlElement e; node = e.Parent)
        {
            int index = e.Parent is { } parent ? parent.Children.OfType<HtmlElement>().Where(s => s.Name == e.Name).TakeWhile(s => s != e).Count() + 1 : 1;
            parts.Insert(0, index > 1 ? $"{e.Name}[{index}]" : e.Name);
        }

        return "/" + string.Join("/", parts);
    }

    internal static string Pt(double points) => points.ToString("0.####", CultureInfo.InvariantCulture) + "pt";
}
