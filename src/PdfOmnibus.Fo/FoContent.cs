using PdfOmnibus.Layout;

namespace PdfOmnibus.Fo;

/// <summary>An area of a page in page coordinates: its left and top edges (y up) and its size.</summary>
internal readonly record struct FoArea(double Left, double Top, double Width, double Height);

/// <summary>
/// What the formatting objects of one formatting run share: the options, fonts and images, the page being laid out,
/// the reference areas being drawn into, warnings.
/// </summary>
internal sealed class FoState(FoFontSelector fonts, FoOptions options)
{
    private readonly Dictionary<string, (PdfOmnibus.Images.PdfImage? Image, PdfPageForm? Page, FoSvgFile? Svg)> _graphics = new(StringComparer.Ordinal);
    private readonly Dictionary<PdfOmnibus.Images.PdfImage, PdfOmnibus.Images.PdfImage> _shades = []; // in color → in gray
    private readonly Dictionary<string, PdfDocument> _pdfs = new(StringComparer.Ordinal);

    public FoFontSelector Fonts { get; } = fonts;

    public FoOptions Options { get; } = options;

    /// <summary>The number of the page being laid out, as fo:page-number shows it.</summary>
    public int Folio { get; set; } = 1;

    /// <summary>
    /// Keeps, widows and orphans give way: set for a page whose content can't otherwise start, as content that can't be
    /// kept together must still break somewhere.
    /// </summary>
    public bool Relaxed { get; set; }

    /// <summary>The page each id is first drawn on in this pass (7.30.8): what page-number-citation shows in the next.</summary>
    public Dictionary<string, int> Pages { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The pages ids were on in the pass before, which citations show.</summary>
    public Dictionary<string, int> Cited { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Set when a break-before or break-after asks for a new page, not only a new column.</summary>
    public bool PageBreak { get; set; }

    /// <summary>CSS margins: set by a forced break, so the margins at the next page's or column's top are kept.</summary>
    public bool AfterForcedBreak { get; set; }

    /// <summary>CSS margins: whether what is laid out now is at its page's or column's top, nothing before it there.</summary>
    public bool AtAreaTop { get; set; }

    /// <summary>The page being drawn: what absolute-position="fixed" places against.</summary>
    public FoArea Page { get; set; }

    /// <summary>
    /// The reference areas being drawn into, innermost on top: the region, then block-containers and table cells
    /// (XSL 1.1, 4.2.2). An absolutely positioned container places itself against the innermost.
    /// </summary>
    public Stack<FoArea> References { get; } = new();

    /// <summary>What squeezes the text of the block-container being laid out; null when nothing does.</summary>
    public FoCondenser? Condenser { get; set; }

    public List<string> Warnings { get; } = [];

    /// <summary>Where each id is first drawn: its page and the top left of its area, where a link to it leads.</summary>
    public Dictionary<string, (PdfPage Page, double Left, double Top)> Places { get; } = new(StringComparer.Ordinal);

    /// <summary>Set while the formatter lays content out only to try it, as column balancing does: nothing is recorded.</summary>
    public bool Simulating { get; set; }

    /// <summary>
    /// Set while the flows are first built: tables build their cells' content then too, only to find what can't be
    /// formatted before any page is laid out, and again as the layout reaches each cell (<see cref="FoCell.Content"/>).
    /// </summary>
    public bool Building { get; set; } = true;

    /// <summary>Set while static content is laid out, which is drawn again on the next page: its cells keep their content.</summary>
    public bool Repeating { get; set; }

    private readonly Dictionary<object, object> _shared = [];

    /// <summary>One instance for equal values: a long table's cells have few different styles and borders.</summary>
    public T Share<T>(T value)
        where T : class
    {
        if (_shared.TryGetValue(value, out object? known))
        {
            return (T)known;
        }

        _shared[value] = value;
        return value;
    }

    /// <summary>The page being laid out, counted across the document in this pass, and its page-sequence.</summary>
    public int Sheet { get; set; }

    /// <summary>The page-sequence being laid out.</summary>
    public FoElement? Sequence { get; set; }

    /// <summary>The markers recorded in this pass, in the order their elements were drawn.</summary>
    public List<FoMark> Marks { get; } = [];

    /// <summary>Records an element's markers on the page being laid out.</summary>
    public void Mark(IReadOnlyList<FoElement> markers, bool starts, bool ends)
    {
        foreach (FoElement marker in markers)
        {
            Marks.Add(new FoMark(Sheet, Sequence!, Marks.Count, marker.Get("marker-class-name"), marker, starts, ends));
        }
    }

    /// <summary>
    /// The marker an fo:retrieve-marker shows on this page (7.24.5, 7.24.6): of its class, at its retrieve-position
    /// among those on the page; when none on the page qualifies, the last one before it within its retrieve-boundary.
    /// </summary>
    public FoElement? Retrieve(FoElement retrieve)
    {
        string name = retrieve.Get("retrieve-class-name");
        List<FoMark> ofClass = [.. Marks.Where(m => m.Class == name)];
        List<FoMark> onPage = [.. ofClass.Where(m => m.Sheet == Sheet)];
        FoMark? pick = retrieve.Get("retrieve-position") switch
        {
            "first-including-carryover" => onPage.Cast<FoMark?>().FirstOrDefault(),
            "last-starting-within-page" => onPage.Cast<FoMark?>().LastOrDefault(m => m!.Value.Starts),
            "last-ending-within-page" => onPage.Cast<FoMark?>().LastOrDefault(m => m!.Value.Ends),
            _ => onPage.Cast<FoMark?>().FirstOrDefault(m => m!.Value.Starts),
        };
        string boundary = retrieve.Get("retrieve-boundary");
        pick ??= boundary == "page" ? null
            : ofClass.Cast<FoMark?>().LastOrDefault(m => m!.Value.Sheet < Sheet && (boundary == "document" || m.Value.Sequence == Sequence));
        return pick?.Marker;
    }

    /// <summary>The body region's width on the page being laid out: what footnotes are set in.</summary>
    public double BodyWidth { get; set; }

    /// <summary>The static content of xsl-footnote-separator, drawn above a page's footnotes, if the sequence has it.</summary>
    public LayoutElement? Separator { get; set; }

    /// <summary>The footnotes whose citations are drawn on the page, in order (6.10.3).</summary>
    public List<FoElement> PageFootnotes { get; } = [];

    /// <summary>The room the page's footnotes take at the body's foot, their separator included: what the body loses.</summary>
    public double FootnoteRoom { get; private set; }

    private readonly Dictionary<(FoElement, double), double> _footnoteHeights = [];

    /// <summary>A page begins: no footnotes yet.</summary>
    public void BeginFootnotes(double bodyWidth)
    {
        BodyWidth = bodyWidth;
        PageFootnotes.Clear();
        FootnoteRoom = 0;
    }

    /// <summary>The room these footnotes would add to the page's, a separator included when they are its first.</summary>
    public double FootnoteRoomFor(IReadOnlyCollection<FoElement> footnotes)
    {
        List<FoElement> added = [.. footnotes.Where(f => !PageFootnotes.Contains(f))];
        return added.Count == 0 ? 0 : added.Sum(FootnoteHeight) + (PageFootnotes.Count == 0 ? SeparatorHeight() : 0);
    }

    /// <summary>The footnotes of lines just drawn take their room on the page.</summary>
    public void CommitFootnotes(IReadOnlyCollection<FoElement> footnotes)
    {
        FootnoteRoom += FootnoteRoomFor(footnotes);
        PageFootnotes.AddRange(footnotes.Where(f => !PageFootnotes.Contains(f)));
    }

    /// <summary>A footnote body as high as it is set in the body's width.</summary>
    public double FootnoteHeight(FoElement footnote)
    {
        if (!_footnoteHeights.TryGetValue((footnote, BodyWidth), out double height))
        {
            LayoutElement body = FoContent.Cell(footnote.ElementsNamed("footnote-body").First(), this);
            _footnoteHeights[(footnote, BodyWidth)] = height = body.Measure(new Size(BodyWidth, FoContainer.Unbounded)).Height;
        }

        return height;
    }

    /// <summary>The separator's height in the body's width; 0 without one.</summary>
    public double SeparatorHeight()
    {
        if (Separator is null)
        {
            return 0;
        }

        Separator.Reset();
        return Separator.Measure(new Size(BodyWidth, FoContainer.Unbounded)).Height;
    }

    /// <summary>The rectangles of fo:basic-link text drawn, one per line of each link, and the link they are of.</summary>
    public List<(PdfPage Page, double Left, double Bottom, double Width, double Height, FoElement Link)> Links { get; } = [];

    public void Warn(string message)
    {
        if (!Warnings.Contains(message))
        {
            Warnings.Add(message);
        }
    }

    /// <summary>The document pages are laid out in, which PDF pages shown as images are imported into.</summary>
    public PdfDocument? Output { get; init; }

    /// <summary>
    /// The image an src names (7.30.17): a <c>url(...)</c> or a plain path, relative to the options' base folder; a file:
    /// URI; or a data: URI in base64. Each is read once.
    /// </summary>
    /// <exception cref="FoException">The image can't be found or read.</exception>
    public PdfOmnibus.Images.PdfImage Image(string src, string where) =>
        Graphic(src, where) is var graphic && graphic.Image is { } image ? image
            : throw new FoException($"{where}: \"{src}\" is {(graphic.Page is null ? "an SVG drawing" : "a PDF")}, not an image.");

    /// <summary>
    /// The graphic an src names, as <see cref="Image"/> finds it: an image; a page of a PDF made a form of the output
    /// document, the first or the one <c>#page=n</c> names (as Antenna House reads it); or an SVG drawing. Each is read once.
    /// </summary>
    /// <exception cref="FoException">The file can't be found or read, has no such page, or is SVG PdfOmnibus can't draw.</exception>
    public (PdfOmnibus.Images.PdfImage? Image, PdfPageForm? Page, FoSvgFile? Svg) Graphic(string src, string where)
    {
        string uri = src.Trim();
        if (uri.StartsWith("url(", StringComparison.OrdinalIgnoreCase) && uri.EndsWith(')'))
        {
            uri = uri[4..^1].Trim().Trim('"', '\'').Trim();
        }

        if (_graphics.TryGetValue(uri, out var cached))
        {
            return cached;
        }

        int pageNumber = 1;
        string file = uri;
        if (System.Text.RegularExpressions.Regex.Match(uri, @"#page=(\d+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } fragment)
        {
            pageNumber = int.Parse(fragment.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            file = uri[..fragment.Index];
        }

        byte[] data;
        try
        {
            if (file.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int comma = file.IndexOf(',', StringComparison.Ordinal);
                if (comma < 0 || !file[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                {
                    throw new FoException($"{where}: only base64 data: URIs are supported.");
                }

                data = Convert.FromBase64String(file[(comma + 1)..]);
            }
            else
            {
                // A local path, or null for a URL of another scheme.
                string? path = Uri.TryCreate(file, UriKind.Absolute, out Uri? absolute)
                    ? absolute.IsFile ? absolute.LocalPath : null
                    : Path.GetFullPath(Path.Combine(Options.BaseDirectory ?? Environment.CurrentDirectory, Uri.UnescapeDataString(file)));
                if (Options.LoadResource is { } load)
                {
                    Uri location = absolute ?? new Uri(path!);
                    data = load(location) ?? throw new FoException($"{where}: the image \"{src}\" wasn't loaded ({location}).");
                }
                else
                {
                    data = path is not null ? File.ReadAllBytes(path)
                        : throw new FoException($"{where}: \"{src}\" isn't a local file; PdfOmnibus reads images from files and data: URIs only.");
                }
            }

            (PdfOmnibus.Images.PdfImage?, PdfPageForm?, FoSvgFile?) graphic = data.AsSpan().StartsWith("%PDF"u8) ? (null, FormOf(file, data, pageNumber, src, where), null)
                : IsMarkup(data) ? (null, null, Svg(data, src, where))
                : (Shade(PdfOmnibus.Images.PdfImage.Load(data)), null, null);
            _graphics[uri] = graphic;
            return graphic;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or NotSupportedException or System.Xml.XmlException or PdfOmnibus.Parsing.PdfParseException)
        {
            throw new FoException($"{where}: the image \"{src}\" can't be read: {e.Message}", e);
        }
    }

    // Whether a file starts as XML does, in UTF-8 or UTF-16: with "<", after a byte order mark and white space if any.
    private static bool IsMarkup(byte[] data)
    {
        foreach (byte b in data)
        {
            if (b is not (0xEF or 0xBB or 0xBF or 0xFE or 0xFF or 0 or (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            {
                return b == '<';
            }
        }

        return false;
    }

    private FoSvgFile Svg(byte[] data, string src, string where)
    {
        System.Xml.Linq.XElement root = SvgDrawing.Parse(new MemoryStream(data));
        return FoSvg.IsSvg(root) ? new FoSvgFile(root, where, this) : throw new FoException($"{where}: \"{src}\" is {root.Name}, not svg.");
    }

    /// <summary>
    /// An image as the output shows it, gray when that is; each is turned gray once. One whose colors can't be decoded
    /// keeps them: viewers may still show it.
    /// </summary>
    public PdfOmnibus.Images.PdfImage Shade(PdfOmnibus.Images.PdfImage image)
    {
        if (!Options.Grayscale)
        {
            return image;
        }

        if (_shades.TryGetValue(image, out PdfOmnibus.Images.PdfImage? gray))
        {
            return gray;
        }

        try
        {
            gray = image.ToGrayscale();
        }
        catch (Exception e) when (e is FormatException or NotSupportedException)
        {
            gray = image;
        }

        return _shades[image] = gray;
    }

    // A page of a PDF, imported into the output document as a form; the PDF opened once.
    private PdfPageForm FormOf(string file, byte[] data, int number, string src, string where)
    {
        if (!_pdfs.TryGetValue(file, out PdfDocument? pdf))
        {
            _pdfs[file] = pdf = PdfDocument.Open(data);
        }

        if (number < 1 || number > pdf.Pages.Count)
        {
            throw new FoException($"{where}: \"{src}\" has {pdf.Pages.Count} page{(pdf.Pages.Count == 1 ? "" : "s")}; there is no page {number}.");
        }

        return (Output ?? throw new FoException($"{where}: a PDF page can only be shown while formatting a document.")).ImportPageAsForm(pdf.Pages[number - 1]);
    }
}

/// <summary>
/// Turns formatting objects into layout elements: a flow into a stack of blocks, a block into a box around its own
/// stack, text and inline objects between block-level children into paragraphs.
/// </summary>
internal static class FoContent
{
    private static readonly HashSet<string> Inline = ["inline", "inline-container", "basic-link", "footnote", "page-number", "page-number-citation", "leader", "external-graphic", "instream-foreign-object"];

    /// <summary>A flow or static content: its blocks, one under the other.</summary>
    /// <param name="flow">An fo:flow or fo:static-content.</param>
    /// <param name="state">The formatting state.</param>
    /// <param name="area">
    /// Whether each page or column the flow is laid out in is an area of its own, as the body's are: at its top, the
    /// space before the first block is dropped unless it is a margin, as Antenna House drops it.
    /// </param>
    public static LayoutElement Flow(FoElement flow, FoState state, bool area = false) => Stack(Children(flow, state), state, area);

    /// <summary>
    /// A flow cut where its children's span changes: runs of children set in the body's columns, and runs of children
    /// with span="all" across them (7.21.6), in order. Each part starts an area of its own, so its first child's
    /// space-before is dropped there, as Antenna House drops it (a margin stays); a column part's last space-after is
    /// dropped before a spanning part. Each part's pages and columns are areas, as in <see cref="Flow"/>. A page break
    /// before a part's first child or after its last is the formatter's to take, between parts.
    /// </summary>
    public static List<FoPart> FlowParts(FoElement flow, FoState state)
    {
        List<Item> items = Children(flow, state);
        var parts = new List<FoPart>();
        for (int start = 0; start < items.Count;)
        {
            int end = start;
            while (end < items.Count && items[end].Spans == items[start].Spans)
            {
                end++;
            }

            List<Item> run = items[start..end];
            if (end < items.Count)
            {
                run[^1] = run[^1] with { After = 0 };
            }

            parts.Add(new FoPart(items[start].Spans, Stack(run, state, area: true), run[0].BreakBefore == "page", run[^1].BreakAfter == "page"));
            start = end;
        }

        return parts;
    }

    /// <summary>A part of a flow: children in the columns or across them, and whether a page break comes before or after it.</summary>
    internal sealed record FoPart(bool Spans, LayoutElement Part, bool PageBreakBefore, bool PageBreakAfter);

    /// <summary>Whether a flow has children with span="all".</summary>
    public static bool HasSpans(FoElement flow) => flow.Elements.Any(Spans);

    private static bool Spans(FoElement element) => element.Parent is { Name: "flow" } && element.Get("span") == "all";

    // A block-level item with the space it asks for before and after it, the keeps that tie it to its neighbors, and
    // the breaks it asks for: "column" or "page", null for none.
    private readonly record struct Item(LayoutElement Element, double Before, double After, bool KeepWithNext, bool KeepWithPrevious,
        string? BreakBefore = null, string? BreakAfter = null, List<string>? Ids = null, bool Spans = false, bool BeforeIsSpace = false);

    // The block-level children of an element in order; text and inline objects between them form paragraphs.
    private static List<Item> Children(FoElement parent, FoState state)
    {
        var items = new List<Item>();
        var inline = new List<FoNode>();
        FoParagraph? last = null; // the text just before, which a leader may share its last line with
        void Flush()
        {
            last = null;
            if (inline.Count > 0 && FoParagraph.Create(parent, [.. inline], state) is { } paragraph)
            {
                items.Add(new Item(paragraph, 0, 0, false, false, Ids: [.. inline.OfType<FoElement>().SelectMany(Ids)]));
                last = paragraph as FoParagraph;
            }

            inline.Clear();
        }

        foreach (FoNode node in parent.Children)
        {
            switch (node)
            {
                case FoText:
                    inline.Add(node);
                    break;
                case FoElement { Name: "leader" } leader when inline.Any(n => n is FoElement || (n is FoText t && !string.IsNullOrWhiteSpace(t.Text))) && !TextFollows(parent, leader):
                    // A leader after text: on the text's last line if it fits there (after the space before it), else a
                    // line of its own that the text keeps with, as two lines of one block are kept by widows and orphans.
                    // Text after it starts a new line.
                    bool space = inline[^1] is FoText { Text: var before } && before.Length > 0 && char.IsWhiteSpace(before[^1]);
                    Flush();
                    if (last is not null)
                    {
                        items[^1] = items[^1] with { KeepWithNext = true };
                    }

                    items.Add(new Item(new FoRuleLine(parent, leader, state, last, space), 0, 0, false, false, Ids: Own(leader)));
                    break;
                case FoElement { Name: "marker" }:
                    break; // its content shows where fo:retrieve-marker takes it; its element records it (Marked)
                case FoElement { Name: "retrieve-marker" } retrieve when parent.Name is "static-content" or "table-cell":
                    Flush();
                    items.Add(new Item(new FoRetrieved(retrieve, state), 0, 0, false, false));
                    break;
                case FoElement element when Inline.Contains(element.Name) || element.Name == "retrieve-marker":
                    inline.Add(element);
                    break;
                case FoElement { Name: "block" } element:
                    Flush();
                    items.Add(Block(element, state) with { Spans = Spans(element), BeforeIsSpace = !element.IsSpecified("margin-top") });
                    break;
                case FoElement { Name: "list-block" } element:
                    Flush();
                    items.Add(Boxed(element, ListItems(element, state), state) with { Spans = Spans(element), BeforeIsSpace = !element.IsSpecified("margin-top") });
                    break;
                case FoElement { Name: "block-container" } element when element.Get("absolute-position") is "absolute" or "fixed":
                    Flush();
                    FoCondenser.Check(element, state);
                    items.Add(new Item(new FoAbsolute(element, Cell(element, state), state), 0, 0, false, false, Ids: Own(element)));
                    break;
                case FoElement { Name: "block-container" } element:
                    Flush();
                    FoCondenser.Check(element, state);
                    items.Add(Level(Marked(new FoContainer(element, Cell(element, state), state), element, state), element, state)
                        with
                    { Ids = Own(element), Spans = Spans(element), BeforeIsSpace = !element.IsSpecified("margin-top") });
                    break;
                case FoElement { Name: "table" } element:
                    // Separate borders: the table's own border, padding and background around its cells and their separation.
                    Flush();
                    LayoutElement table = element.Get("border-collapse") == "separate" ? SeparateTable(element, state) : new FoTable(element, state);
                    items.Add(Level(Marked(table, element, state), element, state)
                        with
                    { Ids = Own(element), Spans = Spans(element), BeforeIsSpace = !element.IsSpecified("margin-top") });
                    break;
                case FoElement element:
                    throw new FoException($"fo:{element.Name} is not formatted yet (at {element.Path}).");
            }
        }

        Flush();

        // Elements with an id record the page they start on, for page-number-citation.
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Ids is { Count: > 0 } ids)
            {
                items[i] = items[i] with { Element = new FoAnchor(items[i].Element, ids, state), Ids = null };
            }
        }

        return items;
    }

    /// <summary>A reference area's content (a table cell, a block-container): its blocks, one under the other.</summary>
    public static LayoutElement Cell(FoElement cell, FoState state) => Stack(Children(cell, state), state);

    // A table with separate borders: its border, padding and background a box around it, as wide as the table's columns
    // when it doesn't say its width.
    private static LayoutElement SeparateTable(FoElement element, FoState state)
    {
        var table = new FoTable(element, state);
        FoBox box = FoTable.SeparateBox(element);
        var boxed = new FoBlockBox(table, box, state);
        if (element.IsSpecified("width"))
        {
            return boxed;
        }

        double insets = box.Left.Width + box.Right.Width + box.PaddingLeft + box.PaddingRight;
        return new FoNarrowed(boxed, available =>
        {
            double margins = box.MarginLeft.Resolve(available) + box.MarginRight.Resolve(available);
            return Math.Min(available, margins + insets + table.ColumnsWidth(Math.Max(0, available - margins - insets)));
        });
    }

    // Whether text or an inline follows a leader before the next block: then the leader is in the line with them, as a
    // table of contents' dots are.
    private static bool TextFollows(FoElement parent, FoElement leader)
    {
        bool after = false;
        foreach (FoNode node in parent.Children)
        {
            if (node == leader)
            {
                after = true;
                continue;
            }

            switch (node)
            {
                case FoText text when after && !string.IsNullOrWhiteSpace(text.Text):
                    return true;
                case FoElement element when after && Inline.Contains(element.Name):
                    return true;
                case FoElement { Name: not "marker" } when after:
                    return false; // a block first
            }
        }

        return false;
    }

    // A block: a box around the stack of its children. Its margins are spaces (XSL 1.1, 5.3.2) kept at a page break; a
    // first child's space-before joins the block's own unless a border or padding stands between them (4.2.5), and
    // likewise after.
    private static Item Block(FoElement block, FoState state) => Boxed(block, Children(block, state), state);

    // A list block's items (6.8): each its label and body side by side, with the item's spaces, keeps and breaks.
    private static List<Item> ListItems(FoElement list, FoState state)
    {
        var items = new List<Item>();
        foreach (FoElement item in list.Elements)
        {
            if (item.Name != "list-item")
            {
                throw new FoException($"fo:list-block holds fo:list-item elements; fo:{item.Name} isn't one (at {item.Path}).");
            }

            if (item.Elements.ToList() is not [{ Name: "list-item-label" } label, { Name: "list-item-body" } body])
            {
                throw new FoException($"fo:list-item holds an fo:list-item-label, then an fo:list-item-body (at {item.Path}).");
            }

            List<string> ids = [.. Own(item) ?? [], .. Own(label) ?? [], .. Own(body) ?? []];
            items.Add(new Item(Marked(new FoListItem(list, item, Cell(label, state), Cell(body, state), state), item, state),
                Space(item, "top", "before"), Space(item, "bottom", "after"), Keeps(item, "keep-with-next"), Keeps(item, "keep-with-previous"),
                Break(item, "break-before", state), Break(item, "break-after", state), ids.Count > 0 ? ids : null));
        }

        return items;
    }

    // A box around a stack of children: a block's, or a list block's around its items.
    private static Item Boxed(FoElement block, List<Item> children, FoState state)
    {
        var box = FoBox.Of(block);
        double before = Space(block, "top", "before"), after = Space(block, "bottom", "after");
        if (children.Count > 0 && box.Top.Width + box.PaddingTop == 0)
        {
            before = Join(before, children[0].Before, state);
            children[0] = children[0] with { Before = 0 };
        }

        if (children.Count > 0 && box.Bottom.Width + box.PaddingBottom == 0)
        {
            after = Join(after, children[^1].After, state);
            children[^1] = children[^1] with { After = 0 };
        }

        // A first child's break-before is the block's own, as is a last child's break-after.
        string? breakBefore = Break(block, "break-before", state), breakAfter = Break(block, "break-after", state);
        if (children.Count > 0)
        {
            breakBefore = Stronger(breakBefore, children[0].BreakBefore);
            breakAfter = Stronger(breakAfter, children[^1].BreakAfter);
            children[0] = children[0] with { BreakBefore = null };
            children[^1] = children[^1] with { BreakAfter = null };
        }

        LayoutElement element = Marked(new FoBlockBox(Stack(children, state), box, state), block, state);
        return new Item(element, before, after, Keeps(block, "keep-with-next"), Keeps(block, "keep-with-previous"), breakBefore, breakAfter, Own(block));
    }

    // An element with fo:marker children records them on each page it is drawn on (6.13.5).
    private static LayoutElement Marked(LayoutElement element, FoElement source, FoState state) =>
        source.ElementsNamed("marker").ToList() is { Count: > 0 } markers ? new FoMarks(element, markers, state) : element;

    // The element's own id, if it has one.
    private static List<string>? Own(FoElement element) => element.Get("id") is { Length: > 0 } id ? [id] : null;

    // The ids of an inline element and those inside it.
    private static IEnumerable<string> Ids(FoElement element) =>
        (Own(element) ?? []).Concat(element.Elements.SelectMany(Ids));

    // A block-level item other than a block: its spaces, keeps and breaks.
    private static Item Level(LayoutElement element, FoElement source, FoState state) =>
        new(element, Space(source, "top", "before"), Space(source, "bottom", "after"), Keeps(source, "keep-with-next"), Keeps(source, "keep-with-previous"),
            Break(source, "break-before", state), Break(source, "break-after", state));

    // break-before or break-after (7.20.1, 7.20.2): a column, or a page; even-page and odd-page as a page.
    private static string? Break(FoElement element, string property, FoState state)
    {
        switch (element.Get(property))
        {
            case "column":
                return "column";
            case "page":
                return "page";
            case "even-page" or "odd-page":
                state.Warn($"{property}=\"{element.Get(property)}\" breaks to the next page, whichever it is (at {element.Path}).");
                return "page";
            default:
                return null;
        }
    }

    private static string? Stronger(string? a, string? b) => a == "page" || b == "page" ? "page" : a ?? b;

    // The children one under the other; where two meet, the larger of the space after one and before the next (4.3.1:
    // spaces of the same precedence resolve to the greatest).
    private static FoStack Stack(List<Item> items, FoState state, bool area = false)
    {
        var stacked = new List<FoStack.Entry>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            double gap = i == 0 ? items[i].Before : Join(items[i - 1].After, items[i].Before, state);
            bool keep = items[i].KeepWithNext || (i + 1 < items.Count && items[i + 1].KeepWithPrevious);
            double atTop = items[i].BeforeIsSpace ? 0 : items[i].Before; // a margin stays at an area's top; a space doesn't
            stacked.Add(new FoStack.Entry(items[i].Element, gap, keep, items[i].BreakBefore, items[i].BreakAfter, atTop));
        }

        return new FoStack(stacked, items.Count > 0 ? items[^1].After : 0, state, area);
    }

    // Two spaces that meet: the larger (4.3.1), or with CSS margins the largest positive plus the most negative.
    private static double Join(double a, double b, FoState state) =>
        state.Options.CssMargins ? Math.Max(0, Math.Max(a, b)) + Math.Min(0, Math.Min(a, b)) : Math.Max(a, b);

    // The block's space on one side: its margin there if specified, else its space-before or -after.
    private static double Space(FoElement block, string side, string relative) =>
        block.IsSpecified($"margin-{side}") ? block.Points($"margin-{side}") : block.Points($"space-{relative}");

    // A keep is kept unless auto: always, or an integer strength, which PdfOmnibus treats as always.
    internal static bool Keeps(FoElement element, string property) => element.Get(property) is not ("" or "auto");
}

/// <summary>
/// Block-level elements one under the other, each after the space resolved before it. The space stays with the element
/// it precedes, so it is kept at the top of a page as margins are (conditionality retain); in a stack whose pages and
/// columns are areas of their own (the body's flow), only a margin is kept there, as Antenna House keeps it, and a
/// space-before or the space after the element before is dropped. An element kept with the next one moves to the next
/// page when the next one's start wouldn't fit after it.
/// </summary>
/// <summary>Content laid out narrower than the room it is given, at the start of it: as wide as a function of the room says.</summary>
internal sealed class FoNarrowed(LayoutElement content, Func<double, double> width) : LayoutElement
{
    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => [content];

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available)
    {
        SpacePlan plan = content.Measure(available with { Width = width(available.Width) });
        return plan.Kind switch
        {
            SpacePlanKind.FullRender => SpacePlan.Full(available.Width, plan.Height),
            SpacePlanKind.PartialRender => SpacePlan.Partial(available.Width, plan.Height),
            _ => plan,
        };
    }

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available) => content.Draw(canvas, available with { Width = width(available.Width) });
}

internal sealed class FoStack(List<FoStack.Entry> entries, double trailing, FoState state, bool area = false) : LayoutElement, IFoIntrinsic
{
    /// <inheritdoc/>
    public double? MaxContentWidth() => FoIntrinsic.Widest(entries.Select(e => e.Element));

    /// <inheritdoc/>
    public double? MinContentWidth() => FoIntrinsic.Widest(entries.Select(e => e.Element), min: true);

    private const double Tolerance = 1e-6;
    private int _next; // the first entry not drawn in full
    private bool _nextStarted; // whether part of it is drawn, and so its space
    private LayoutContext? _page; // the page being laid out, which each entry gets as the stack reaches it
    private int _given = -1; // the last entry given that page

    /// <summary>An element of the stack, the space before it, whether it is kept with the one after it, and its breaks.</summary>
    internal readonly record struct Entry(LayoutElement Element, double Before, bool KeepWithNext, string? BreakBefore = null, string? BreakAfter = null, double BeforeAtTop = 0);

    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => entries.Select(e => e.Element);

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) => Plan(available, null);

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available) => Plan(available, canvas);

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        _next = 0;
        _nextStarted = false;
        _given = -1;
    }

    /// <summary>
    /// A page starts. Only the entries from where the stack goes on can be drawn on it, and each gets the page as the
    /// stack reaches it (<see cref="Reached"/>), just before it is measured. Telling every entry of the document on every
    /// page made the work per page grow with the document.
    /// </summary>
    public override void BeginPage(LayoutContext context)
    {
        _page = context;
        _given = _next - 1;
    }

    // Entry i, given the page first if it hasn't it yet, and so every entry before it from where the stack goes on.
    private LayoutElement Reached(int i)
    {
        if (_page is { } page)
        {
            for (; _given < i; _given++)
            {
                entries[_given + 1].Element.BeginPage(page);
            }
        }

        return entries[i].Element;
    }

    // Whether this stack is at its page's or column's top is the parent's to say (CSS margins); what each entry is told
    // ends with the plan.
    private SpacePlan Plan(Size available, LayoutCanvas? canvas)
    {
        bool atTop = state.AtAreaTop;
        try
        {
            return Fill(available, canvas, area || atTop);
        }
        finally
        {
            state.AtAreaTop = atTop;
        }
    }

    private SpacePlan Fill(Size available, LayoutCanvas? canvas, bool top)
    {
        double used = 0;
        bool placed = false;

        // The page's footnotes take the body's foot: the body's stack gives up all their room; a stack inside it, the
        // room of those its own entries commit as they are drawn, as the room it was given was already less the others.
        double footnotesBefore = area ? 0 : state.FootnoteRoom;
        bool css = state.Options.CssMargins;
        for (int i = _next; i < entries.Count; i++)
        {
            // A break before this entry, with something already here: the rest goes to the next column or page.
            if (placed && entries[i].BreakBefore is { } breakBefore)
            {
                return Break(breakBefore, canvas, available.Width, used);
            }

            // CSS margins: at the top of a page or column, the space before an entry is kept at the flow's start and
            // after a forced break, else truncated; what it reaches is at the top too, unless that space came first.
            bool atTop = top && !placed;
            double gap;
            if (i == _next && _nextStarted)
            {
                gap = 0;
            }
            else if (css && atTop)
            {
                gap = state.AfterForcedBreak || (area && i == 0) ? entries[i].Before : 0;
                if (canvas is not null)
                {
                    state.AfterForcedBreak = false; // taken: a forced break in what is drawn now sets it again
                }
            }
            else
            {
                gap = area && !placed ? entries[i].BeforeAtTop : entries[i].Before;
            }

            bool childAtTop = css && atTop && gap <= Tolerance;

            state.AtAreaTop = childAtTop;
            double room = available.Height - used - gap - (state.FootnoteRoom - footnotesBefore);
            if (room < -Tolerance && !TakesNoRoom(Reached(i), available.Width))
            {
                return placed ? SpacePlan.Partial(available.Width, used) : SpacePlan.Wrap;
            }

            var space = new Size(available.Width, Math.Max(0, room));
            SpacePlan plan = Reached(i).Measure(space);
            switch (plan.Kind)
            {
                case SpacePlanKind.Empty:
                    if (canvas is not null && i == _next)
                    {
                        (_next, _nextStarted) = (i + 1, false);
                    }

                    continue;
                case SpacePlanKind.Wrap:
                    return placed ? SpacePlan.Partial(available.Width, used) : SpacePlan.Wrap;
                case SpacePlanKind.FullRender when entries[i].KeepWithNext && !state.Relaxed && !NextStarts(i, available.Width, room - plan.Height):
                    return placed ? SpacePlan.Partial(available.Width, used) : SpacePlan.Wrap;
            }

            if (canvas is not null)
            {
                double footnotes = state.FootnoteRoom;
                state.AtAreaTop = childAtTop;
                Reached(i).Draw(canvas.Offset(0, used + gap), space);

                // Footnotes its lines cited took room the measure before couldn't know of: what is left says if it ended.
                if (plan.Kind == SpacePlanKind.FullRender && state.FootnoteRoom > footnotes && Reached(i).Measure(space).Draws)
                {
                    plan = SpacePlan.Partial(plan.Width, plan.Height);
                }
            }

            used += gap + plan.Height;
            placed = true;
            if (plan.Kind == SpacePlanKind.PartialRender)
            {
                if (canvas is not null)
                {
                    _nextStarted = true;
                }

                return SpacePlan.Partial(available.Width, used);
            }

            if (canvas is not null)
            {
                (_next, _nextStarted) = (i + 1, false);
            }

            if (entries[i].BreakAfter is { } breakAfter && i + 1 < entries.Count)
            {
                return Break(breakAfter, canvas, available.Width, used);
            }
        }

        // The last element's space after it, as far as there is room: at a page's end it doesn't matter.
        return placed ? SpacePlan.Full(available.Width, used + Math.Clamp(available.Height - used, 0, trailing)) : SpacePlan.Empty;
    }

    // Whether an element takes no room, as an absolutely positioned container doesn't: it goes where it is even when
    // what came before it overflowed the page, as Antenna House puts it there.
    private static bool TakesNoRoom(LayoutElement element, double width) =>
        element.Measure(new Size(width, 0)) is { Kind: SpacePlanKind.FullRender, Height: <= Tolerance };

    // A break: this column or page ends here. A page break says so, for the formatter to skip the page's other columns.
    private SpacePlan Break(string kind, LayoutCanvas? canvas, double width, double used)
    {
        if (canvas is not null && kind == "page")
        {
            state.PageBreak = true;
        }

        if (canvas is not null)
        {
            state.AfterForcedBreak = true;
        }

        return SpacePlan.Partial(width, used);
    }

    // Whether the start of the entry after this one fits in the room left: what a keep-with-next needs.
    // A chain of entries kept each with the next: each must fit whole after this one, until one that may break after
    // it, which only has to start; an entry that breaks inside keeps the chain too.
    private bool NextStarts(int i, double width, double room)
    {
        bool atTop = state.AtAreaTop;
        state.AtAreaTop = false;
        try
        {
            return ChainStarts(i, width, room);
        }
        finally
        {
            state.AtAreaTop = atTop;
        }
    }

    private bool ChainStarts(int i, double width, double room)
    {
        for (int next = i + 1; next < entries.Count; next++)
        {
            room -= entries[next].Before;
            if (room < -Tolerance)
            {
                return false;
            }

            SpacePlan plan = Reached(next).Measure(new Size(width, Math.Max(0, room)));
            if (plan.Kind == SpacePlanKind.Wrap)
            {
                return false;
            }

            if (!entries[next].KeepWithNext || plan.Kind != SpacePlanKind.FullRender)
            {
                return true;
            }

            room -= plan.Height;
        }

        return true;
    }
}
