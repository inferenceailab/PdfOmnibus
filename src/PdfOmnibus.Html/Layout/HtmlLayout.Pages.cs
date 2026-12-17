using PdfOmnibus.Fo;
using PdfOmnibus.Html.Css;
using PdfOmnibus.Html.Style;

namespace PdfOmnibus.Html.Layout;

/// <summary>
/// Paged media (CSS Paged Media 3, GCPM 3) as XSL-FO's pages: each @page variant a simple-page-master (the document's
/// first page, right pages and left pages, for each page name), its margin boxes static content in regions around the
/// body; counter(page) and counter(pages) page numbers; string-set and running elements markers that string() and
/// element() retrieve; named pages page sequences of their own; headings' bookmarks a bookmark tree.
/// </summary>
/// <remarks>
/// <para><b>Margin boxes:</b> the top and bottom ones a row of five boxes, the corners as wide as the page's side
/// margins; the three between them as wide as their content asks on each page, the middle one centred (Paged Media 3,
/// 5.3.2, as WeasyPrint sizes them). The left and right ones three boxes down the page area's height, as WeasyPrint
/// shares it.</para>
/// </remarks>
internal sealed partial class HtmlLayout
{
    private static readonly string[] TopBoxes = ["top-left-corner", "top-left", "top-center", "top-right", "top-right-corner"];
    private static readonly string[] BottomBoxes = ["bottom-left-corner", "bottom-left", "bottom-center", "bottom-right", "bottom-right-corner"];
    private static readonly string[] LeftBoxes = ["left-top", "left-middle", "left-bottom"];
    private static readonly string[] RightBoxes = ["right-top", "right-middle", "right-bottom"];
    private const string LastPage = "pdfomnibus-last-page";

    private readonly List<(int Level, string Label, string Id, bool Open)> _bookmarks = [];
    private bool _pagesCounted; // counter(pages) is shown: the last page's id goes at the flow's end
    private int _generatedIds;
    private HtmlElement? _running; // a running element being laid out into its marker
    private HashSet<HtmlElement>? _only; // with named pages: the body's children in this page sequence
    private readonly HashSet<HtmlElement> _noTopMargin = [], _noBottomMargin = []; // html and body between page sequences
    private List<HtmlElement> _fixed = []; // position: fixed, drawn on every page
    private HtmlElement? _placing; // a fixed element being laid out where it is drawn

    // The pages: a page sequence for each run of the body's children on the same named page, then the bookmarks.
    private void Pages(FoElement masters)
    {
        HtmlElement? root = _document.DocumentElement, body = _document.Body;
        if (root is null)
        {
            return;
        }

        // Fixed boxes (CSS 2.1, 9.6.1): on every page, against its page area; the outermost of them, which aren't hidden.
        _fixed = [.. _document.Descendants().Where(e => _styles.Styles(e).Element is { Display: not "none" } s && s.Keyword("position") == "fixed"
            && !Ancestors(e).Any(a => _styles.Styles(a).Element is var outer && (outer.Display == "none" || outer.Keyword("position") == "fixed")))];
        string? Name(HtmlElement element) => _styles.Styles(element).Element["page"] is StringValue name ? name.Text : null;
        string? bodyName = body is null ? Name(root) : Name(body) ?? Name(root);
        List<(string? Name, List<HtmlElement> Children)> runs = [];
        if (body is not null && body.Children.OfType<HtmlElement>().Any(e => Name(e) is not null))
        {
            foreach (HtmlElement child in body.Children.OfType<HtmlElement>())
            {
                string? name = Name(child) ?? bodyName;
                if (runs.Count == 0 || runs[^1].Name != name)
                {
                    runs.Add((name, []));
                }

                runs[^1].Children.Add(child);
            }
        }
        else
        {
            runs.Add((bodyName, []));
        }

        for (int i = 0; i < runs.Count; i++)
        {
            FoElement flow = PageSequence(masters, runs[i].Name, i, out double width);
            _only = runs.Count > 1 ? [.. runs[i].Children] : null;
            _noTopMargin.Clear();
            _noBottomMargin.Clear();
            if (i > 0)
            {
                _noTopMargin.UnionWith([root, .. body is null ? [] : new[] { body }]);
            }

            if (i < runs.Count - 1)
            {
                _noBottomMargin.UnionWith([root, .. body is null ? [] : new[] { body }]);
            }

            Block(flow, root, width);
            if (i == runs.Count - 1 && _pagesCounted)
            {
                _fo.Add(flow, "block", new Dictionary<string, string> { ["id"] = LastPage });
            }
        }

        _only = null;
        Bookmarks();
    }

    // A page sequence's masters, its margin boxes' static content, and its flow; the body's width on its right pages.
    private FoElement PageSequence(FoElement masters, string? name, int index, out double bodyWidth)
    {
        ComputedStyle rootStyle = _styles.Styles(_document.DocumentElement!).Element;
        string key = $"s{index}";
        var variants = new List<(string Master, bool First, bool Left)>();
        if (index == 0)
        {
            variants.Add(($"{key}-first", true, false));
        }

        variants.Add(($"{key}-right", false, false));
        variants.Add(($"{key}-left", false, true));
        var statics = new List<(string Region, string[] Names, Dictionary<string, ComputedStyle> Boxes, PageSetup Setup, bool Fixed)>();
        bodyWidth = 0;
        foreach (var (master, first, left) in variants)
        {
            var rules = _pageRules.For(name, first, left).ToList();
            PageSetup setup = PageSetup.Of(rules.Select(r => r.Rule.Declarations));
            ComputedStyle page = _styles.Context(rules.Select(r => (r.Rule.Declarations, r.UserAgent, r.Specificity, r.Rule.Order)), rootStyle);
            if (!left && !first)
            {
                bodyWidth = setup.Area.Width;
            }

            // Each margin box's style, from the rules' margin rules for it, where its content isn't none.
            var boxes = new Dictionary<string, ComputedStyle>(StringComparer.Ordinal);
            foreach (string box in TopBoxes.Concat(BottomBoxes).Concat(LeftBoxes).Concat(RightBoxes))
            {
                var declarations = rules.SelectMany(r => r.Rule.MarginBoxes.Where(m => m.Box == box).Select(m => (m.Declarations, r.UserAgent, r.Specificity, r.Rule.Order))).ToList();
                if (declarations.Count > 0 && _styles.Context(declarations, page) is { } style && style["content"] is ListValue)
                {
                    boxes[box] = style;
                }
            }

            FoElement simple = _fo.Add(masters, "simple-page-master", new Dictionary<string, string>
            {
                ["master-name"] = master,
                ["page-width"] = Pt(setup.Width),
                ["page-height"] = Pt(setup.Height),
            });
            _fo.Add(simple, "region-body", new Dictionary<string, string>
            {
                ["margin-top"] = Pt(setup.Margins.Top),
                ["margin-right"] = Pt(setup.Margins.Right),
                ["margin-bottom"] = Pt(setup.Margins.Bottom),
                ["margin-left"] = Pt(setup.Margins.Left),
            });
            foreach (var (region, names, extent) in new[]
            {
                ("before", TopBoxes, setup.Margins.Top), ("after", BottomBoxes, setup.Margins.Bottom),
                ("start", LeftBoxes, setup.Margins.Left), ("end", RightBoxes, setup.Margins.Right),
            })
            {
                bool fixedHere = region == "before" && _fixed.Count > 0; // the fixed boxes go with the top region's static content
                if ((names.Any(boxes.ContainsKey) && extent > 0) || fixedHere)
                {
                    var properties = new Dictionary<string, string> { ["region-name"] = $"{master}-{region}", ["extent"] = Pt(extent) };
                    if (region is "before" or "after")
                    {
                        properties["precedence"] = "true"; // across the corners: the page's whole width
                    }

                    _fo.Add(simple, $"region-{region}", properties);
                    statics.Add(($"{master}-{region}", names, boxes, setup, fixedHere));
                }
            }
        }

        // Which master a page takes: the document's first, else right (odd) or left (even) pages.
        FoElement sequenceMaster = _fo.Add(masters, "page-sequence-master", new Dictionary<string, string> { ["master-name"] = key });
        FoElement alternatives = _fo.Add(sequenceMaster, "repeatable-page-master-alternatives");
        foreach (var (master, first, left) in variants)
        {
            _fo.Add(alternatives, "conditional-page-master-reference", first
                ? new Dictionary<string, string> { ["master-reference"] = master, ["page-position"] = "first" }
                : new Dictionary<string, string> { ["master-reference"] = master, ["odd-or-even"] = left ? "even" : "odd" });
        }

        FoElement sequence = _fo.Add(_fo.Root, "page-sequence", new Dictionary<string, string> { ["master-reference"] = key });
        foreach (var (region, names, boxes, setup, withFixed) in statics)
        {
            FoElement content = _fo.Add(sequence, "static-content", new Dictionary<string, string> { ["flow-name"] = region });
            if (names.Any(boxes.ContainsKey))
            {
                MarginBoxes(content, names, boxes, setup);
            }

            if (withFixed)
            {
                foreach (HtmlElement element in _fixed)
                {
                    Fixed(content, element, setup);
                }
            }
        }

        return _fo.Add(sequence, "flow", new Dictionary<string, string> { ["flow-name"] = "xsl-region-body" });
    }

    // A region's margin boxes in a table, each box a cell with its own borders (CSS Paged Media 3, 5.3). Across the top
    // or bottom, a row of seven columns: the corners as wide as the page's side margins, and between them A, B and C
    // and the room between them, which the formatter sizes on each page from what the boxes hold there (FoMarginRow).
    // Down a side, rows as WeasyPrint makes them: A at the top, B centred, C at the bottom, sized without their content.
    private void MarginBoxes(FoElement region, string[] names, Dictionary<string, ComputedStyle> boxes, PageSetup setup)
    {
        var (areaWidth, areaHeight) = setup.Area;
        FoElement table = _fo.Add(region, "table", new Dictionary<string, string> { ["table-layout"] = "fixed", ["border-collapse"] = "separate" });
        if (names.Length == 5)
        {
            string[] sides = [names[1], names[2], names[3]];
            table.MarginRow = new FoMarginRow([.. sides.Select(boxes.ContainsKey)], [.. sides.Select(name => boxes.TryGetValue(name, out ComputedStyle? style) ? new Box(style, areaWidth).Width : null)]);
            foreach (double? width in new double?[] { setup.Margins.Left, null, null, null, null, null, setup.Margins.Right })
            {
                _fo.Add(table, "table-column", width is { } w ? new Dictionary<string, string> { ["column-width"] = Pt(w) } : null);
            }

            double height = names[0].StartsWith("top", StringComparison.Ordinal) ? setup.Margins.Top : setup.Margins.Bottom;
            FoElement row = _fo.Add(_fo.Add(table, "table-body"), "table-row", new Dictionary<string, string> { ["height"] = Pt(height) });
            MarginCell(row, names[0], boxes, setup.Margins.Left);
            foreach (string? name in new[] { names[1], null, names[2], null, names[3] })
            {
                MarginCell(row, name, boxes, areaWidth);
            }

            MarginCell(row, names[4], boxes, setup.Margins.Right);
            return;
        }

        double margin = names[0] == "left-top" ? setup.Margins.Left : setup.Margins.Right;
        FoMarginBox Side(string name)
        {
            if (!boxes.TryGetValue(name, out ComputedStyle? style))
            {
                return default;
            }

            var box = new Box(style, margin);
            return new FoMarginBox(true, box.Height, box.PaddingTop + box.PaddingBottom + box.BorderTop + box.BorderBottom, 0, FoMarginBoxes.UnmeasuredHeight);
        }

        double[] slots = FoMarginBoxes.Slots(areaHeight, Side(names[0]), Side(names[1]), Side(names[2]));
        _fo.Add(table, "table-column", new Dictionary<string, string> { ["column-width"] = Pt(margin) });
        FoElement tableBody = _fo.Add(table, "table-body");
        string?[] cells = [names[0], null, names[1], null, names[2]];
        for (int i = 0; i < cells.Length; i++)
        {
            if (slots[i] > 0)
            {
                MarginCell(_fo.Add(tableBody, "table-row", new Dictionary<string, string> { ["height"] = Pt(slots[i]) }), cells[i], boxes, margin);
            }
        }
    }

    // A margin box's cell, or an empty one where no box is generated: its borders, padding, background and content, and
    // its vertical-align as display-align.
    private void MarginCell(FoElement row, string? name, Dictionary<string, ComputedStyle> boxes, double containing)
    {
        if (name is null || !boxes.TryGetValue(name, out ComputedStyle? style))
        {
            _fo.Add(_fo.Add(row, "table-cell"), "block");
            return;
        }

        var properties = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["display-align"] = style.Keyword("vertical-align") switch { "top" => "before", "bottom" => "after", _ => "center" },
        };
        Decoration(properties, style, new Box(style, containing));
        FoElement cell = _fo.Add(row, "table-cell", properties);
        var text = new Dictionary<string, string>(StringComparer.Ordinal);
        Text(text, style);
        MarginContent(cell, text, (ListValue)style["content"]);
    }

    // A margin box's content: strings, the page's number and the pages' count, named strings and running elements.
    private void MarginContent(FoElement cell, Dictionary<string, string> text, ListValue content)
    {
        // A running element alone: its marker's blocks straight in the cell.
        if (content.Items is [FunctionValue { Name: "element" } only])
        {
            Retrieve(cell, only, "element");
            return;
        }

        FoElement block = _fo.Add(cell, "block", text);
        foreach (CssValue item in content.Items)
        {
            switch (item)
            {
                case StringValue s:
                    _fo.Text(block, s.Text);
                    break;
                case FunctionValue { Name: "counter" } counter when counter.Arguments.FirstOrDefault() is KeywordValue { Name: "page" }:
                    _fo.Add(block, "page-number");
                    break;
                case FunctionValue { Name: "counter" } counter when counter.Arguments.FirstOrDefault() is KeywordValue { Name: "pages" }:
                    _pagesCounted = true;
                    _fo.Add(block, "page-number-citation", new Dictionary<string, string> { ["ref-id"] = LastPage });
                    break;
                case FunctionValue { Name: "string" or "element" } retrieve:
                    Retrieve(block, retrieve, retrieve.Name);
                    break;
                case FunctionValue function:
                    _fo.Warn($"{function.Name}() in a margin box isn't laid out yet; it was left out.");
                    break;
            }
        }
    }

    // string(name, which) or element(name, which) as the marker it retrieves (GCPM 3, 1.2 and 1.3): the first on the
    // page or the one carried over; the last on the page with last.
    private void Retrieve(FoElement parent, FunctionValue function, string kind)
    {
        if (function.Arguments.FirstOrDefault() is not KeywordValue name)
        {
            return;
        }

        string which = (function.Arguments.ElementAtOrDefault(1) as KeywordValue)?.Name ?? "first";
        _fo.Add(parent, "retrieve-marker", new Dictionary<string, string>
        {
            ["retrieve-class-name"] = $"{kind}-{name.Name}",
            ["retrieve-position"] = which == "last" ? "last-ending-within-page" : "first-including-carryover",
            ["retrieve-boundary"] = "document",
        });
    }

    private static IEnumerable<HtmlElement> Ancestors(HtmlElement element)
    {
        for (HtmlNode? node = element.Parent; node is HtmlElement parent; node = parent.Parent)
        {
            yield return parent;
        }
    }

    // A fixed box: a block-container fixed on the page, where its offsets put it against the page area (FO's fixed
    // containers place against the page); as wide and high as it says, or as its content (FoOptions.CssPositions).
    private void Fixed(FoElement content, HtmlElement element, PageSetup setup)
    {
        ComputedStyle style = _styles.Styles(element).Element;
        var (areaWidth, areaHeight) = setup.Area;
        var properties = new Dictionary<string, string>(StringComparer.Ordinal) { ["absolute-position"] = "fixed" };
        double? Offset(string side, double against) => style.Length(side)?.Resolve(against);
        double? left = Offset("left", areaWidth), right = Offset("right", areaWidth), top = Offset("top", areaHeight), bottom = Offset("bottom", areaHeight);
        if (left is null && right is null)
        {
            left = 0; // its static position, as near as a page allows
        }

        if (top is null && bottom is null)
        {
            top = 0;
        }

        if (left is { } l)
        {
            properties["left"] = Pt(setup.Margins.Left + l);
        }

        if (right is { } r)
        {
            properties["right"] = Pt(setup.Margins.Right + r);
        }

        if (top is { } t)
        {
            properties["top"] = Pt(setup.Margins.Top + t);
        }

        if (bottom is { } b)
        {
            properties["bottom"] = Pt(setup.Margins.Bottom + b);
        }

        var box = new Box(style, areaWidth);
        if (box.Width is { } width)
        {
            properties["width"] = Pt(width + box.PaddingLeft + box.PaddingRight + box.BorderLeft + box.BorderRight + box.MarginLeft + box.MarginRight);
        }

        if (box.Height is { } height)
        {
            properties["height"] = Pt(height + box.PaddingTop + box.PaddingBottom + box.BorderTop + box.BorderBottom);
        }

        FoElement container = _fo.Add(content, "block-container", properties);
        HtmlElement? outer = _placing;
        _placing = element;
        var (lineStart, pending) = (_lineStart, _pendingSpace);
        Block(container, element, areaWidth);
        (_lineStart, _pendingSpace) = (lineStart, pending);
        _placing = outer;
    }

    // An element's string-set (GCPM 3, 1.1): each named string's value, as a marker of the block it is in.
    private void StringSet(FoElement block, HtmlElement element, ComputedStyle style)
    {
        if (style["string-set"] is not ListValue sets)
        {
            return;
        }

        foreach (ListValue set in sets.Items.OfType<ListValue>())
        {
            if (set.Items is [StringValue name, ListValue content])
            {
                FoElement marker = _fo.Add(BlockOf(block), "marker", new Dictionary<string, string> { ["marker-class-name"] = $"string-{name.Text}" });
                _fo.Text(marker, ContentText(content, element));
            }
        }
    }

    // A running element (GCPM 3, 1.3): laid out into a marker of the block it is in, for element() to show.
    private void Running(FoElement parent, HtmlElement element, ComputedStyle style, double width)
    {
        if (style["position"] is not FunctionValue { Arguments: [StringValue name, ..] })
        {
            return;
        }

        var (lineStart, pending) = (_lineStart, _pendingSpace);
        FoElement marker = _fo.Add(BlockOf(parent), "marker", new Dictionary<string, string> { ["marker-class-name"] = $"element-{name.Text}" });
        HtmlElement? outer = _running;
        _running = element;
        Block(marker, element, width);
        _running = outer;
        (_lineStart, _pendingSpace) = (lineStart, pending);
    }

    // The block an element's markers go on: itself, or the nearest one around it.
    private static FoElement BlockOf(FoElement element)
    {
        for (FoElement? e = element; e is not null; e = e.Parent)
        {
            if (e.Name is "block" or "marker")
            {
                return e;
            }
        }

        return element;
    }

    // A heading's bookmark (bookmark-level, bookmark-label, bookmark-state): its label, and an id to go to.
    private void Bookmark(Dictionary<string, string> properties, HtmlElement element, ComputedStyle style)
    {
        if (style["bookmark-level"] is not NumberValue level || _running is not null)
        {
            return;
        }

        string label = style["bookmark-label"] is ListValue content ? ContentText(content, element) : TextContent(element);
        if (string.IsNullOrWhiteSpace(label))
        {
            return;
        }

        if (!properties.TryGetValue("id", out string? id))
        {
            do
            {
                id = $"pdfomnibus-bookmark-{++_generatedIds}";
            }
            while (!_ids.Add(id));

            properties["id"] = id;
        }

        _bookmarks.Add(((int)level.Number, label.Trim(), id, style.Keyword("bookmark-state") != "closed"));
    }

    // The bookmark tree: each bookmark under the last one of a lower level before it.
    private void Bookmarks()
    {
        if (_bookmarks.Count == 0)
        {
            return;
        }

        FoElement tree = _fo.Add(_fo.Root, "bookmark-tree");
        var open = new Stack<(int Level, FoElement Bookmark)>();
        foreach (var (level, label, id, expanded) in _bookmarks)
        {
            while (open.Count > 0 && open.Peek().Level >= level)
            {
                open.Pop();
            }

            FoElement bookmark = _fo.Add(open.Count > 0 ? open.Peek().Bookmark : tree, "bookmark", new Dictionary<string, string>
            {
                ["internal-destination"] = id,
                ["starting-state"] = expanded ? "show" : "hide",
            });
            _fo.Text(_fo.Add(bookmark, "bookmark-title"), label);
            open.Push((level, bookmark));
        }
    }

    // An element's text, its white space collapsed: content(text) (GCPM 3, 1.1).
    private static string TextContent(HtmlElement element) =>
        string.Join(" ", element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
