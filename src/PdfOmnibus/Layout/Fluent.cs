using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Text;

namespace PdfOmnibus.Layout;

/// <summary>
/// Builds a layout and renders it onto new pages, describing it from the outside in: a page has a header, a footer
/// and content; each of those is a <see cref="LayoutSlot"/> that takes one element, after any number of wrappers.
/// </summary>
/// <example><code>
/// document.Compose(PageSize.A4, page =>
/// {
///     page.Margin(56);
///     page.DefaultTextStyle(text => text with { Size = 11 });
///     page.Footer().Text(p => $"Page {p.PageNumber} of {p.PageCount}").AlignCenter();
///     page.Content().Column(column =>
///     {
///         column.Spacing(12);
///         column.Item().Text("Report").FontSize(20).Bold();
///         column.Item().Background(Color.Gray(0.95)).Padding(8).Text("A note on a gray background.");
///     });
/// });
/// </code></example>
public static class ComposeExtensions
{
    /// <summary>Lays out what <paramref name="page"/> describes on pages of <paramref name="size"/>, added to the document.</summary>
    /// <returns>The pages added.</returns>
    public static IReadOnlyList<PdfPage> Compose(this PdfDocument document, PageSize size, Action<PageBuilder> page)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(page);
        var builder = new PageBuilder(size);
        page(builder);
        (PageTemplate template, LayoutElement content) = builder.Build();
        return LayoutRenderer.Render(document, content, template);
    }
}

/// <summary>How text looks in the fluent API: the font family and style, size, color and paragraph settings.</summary>
/// <remarks>Slots pass it on to what is inside them; <see cref="LayoutSlot.DefaultTextStyle"/> changes it there.</remarks>
public sealed record TextFormat
{
    /// <summary>Helvetica, 10 points, black, aligned to the start.</summary>
    public static TextFormat Default { get; } = new();

    /// <summary>The font family; <see cref="FontStyle"/> picks the face.</summary>
    public FontFamily Family { get; init; } = FontFamily.Helvetica;

    /// <summary>Regular, bold, italic or both.</summary>
    public FontStyle FontStyle { get; init; } = FontStyle.Regular;

    /// <summary>The font size in points.</summary>
    public double Size { get; init; } = 10;

    /// <summary>The text color.</summary>
    public Color Color { get; init; } = Color.Black;

    /// <summary>Whether the text is underlined.</summary>
    public bool Underline { get; init; }

    /// <summary>Where lines sit between the edges.</summary>
    public TextAlignment Alignment { get; init; } = TextAlignment.Start;

    /// <summary>Times each line's height: 1 is single spacing.</summary>
    public double LineSpacing { get; init; } = 1;

    /// <summary>Extra space after each paragraph but the last, in points.</summary>
    public double ParagraphSpacing { get; init; }

    internal TextSpan Span(string text) => new(text, new TextStyle(Family[FontStyle], Size)) { Color = Color, Underline = Underline };
}

/// <summary>
/// A place for one element, in a page, a column item, a row item or a table cell. Wrappers (padding, background,
/// alignment…) each return the slot inside them; a final call (text, a column, a table…) fills it.
/// </summary>
/// <example><code>slot.Padding(4).Background(Color.Gray(0.9)).AlignRight().Text("Total").Bold();</code></example>
public sealed class LayoutSlot
{
    private Func<TextFormat, LayoutElement>? _build;

    internal LayoutSlot()
    {
    }

    /// <summary>Space on every side.</summary>
    public LayoutSlot Padding(double all) => Padding(all, all, all, all);

    /// <summary>Space left and right, and above and below.</summary>
    public LayoutSlot Padding(double horizontal, double vertical) => Padding(horizontal, vertical, horizontal, vertical);

    /// <summary>Space on each side.</summary>
    public LayoutSlot Padding(double left, double top, double right, double bottom) => Wrap(child => new Padding(child, left, top, right, bottom));

    /// <summary>A color behind what is inside, filling the space it takes.</summary>
    public LayoutSlot Background(Color color) => Wrap(child => new Background(child, color));

    /// <summary>A line around what is inside.</summary>
    public LayoutSlot Border(double width, Color color) => Wrap(child => new Border(child, width, color));

    /// <summary>Places what is inside in the space it is given.</summary>
    public LayoutSlot Align(HorizontalAlignment horizontal, VerticalAlignment vertical = VerticalAlignment.Top) => Wrap(child => new Align(child, horizontal, vertical));

    /// <summary>What is inside, at the left of the width.</summary>
    public LayoutSlot AlignLeft() => Align(HorizontalAlignment.Left);

    /// <summary>What is inside, centered across the width.</summary>
    public LayoutSlot AlignCenter() => Align(HorizontalAlignment.Center);

    /// <summary>What is inside, at the right of the width.</summary>
    public LayoutSlot AlignRight() => Align(HorizontalAlignment.Right);

    /// <summary>A fixed width.</summary>
    public LayoutSlot Width(double points) => Wrap(child => new Constrain(child, width: points));

    /// <summary>A fixed height.</summary>
    public LayoutSlot Height(double points) => Wrap(child => new Constrain(child, height: points));

    /// <summary>Changes how text inside looks: <c>text => text with { Size = 9 }</c>.</summary>
    public LayoutSlot DefaultTextStyle(Func<TextFormat, TextFormat> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var inner = new LayoutSlot();
        Fill(format => inner.Build(change(format)));
        return inner;
    }

    /// <summary>An element made some other way.</summary>
    public void Element(LayoutElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        Fill(_ => element);
    }

    /// <summary>Text in one style, which the returned builder sets. A line feed starts a paragraph.</summary>
    public TextBuilder Text(string text)
    {
        var builder = new TextBuilder();
        builder.Span(text);
        Fill(builder.Build);
        return builder;
    }

    /// <summary>Text made anew on each page from its number and the page count: <c>p => $"Page {p.PageNumber} of {p.PageCount}"</c>.</summary>
    public TextBuilder Text(Func<LayoutContext, string> text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var builder = new TextBuilder(text);
        Fill(builder.Build);
        return builder;
    }

    /// <summary>Text in mixed styles: <c>text => { text.Span("Total: "); text.Span("€ 10").Bold(); }</c>.</summary>
    public void Text(Action<TextBuilder> spans)
    {
        ArgumentNullException.ThrowIfNull(spans);
        var builder = new TextBuilder();
        spans(builder);
        Fill(builder.Build);
    }

    /// <summary>Elements one under the other.</summary>
    public void Column(Action<ColumnBuilder> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var builder = new ColumnBuilder();
        items(builder);
        Fill(builder.Build);
    }

    /// <summary>Elements side by side.</summary>
    public void Row(Action<RowBuilder> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var builder = new RowBuilder();
        items(builder);
        Fill(builder.Build);
    }

    /// <summary>A table.</summary>
    public void Table(Action<TableBuilder> table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var builder = new TableBuilder();
        table(builder);
        Fill(builder.Build);
    }

    /// <summary>A line across the full width.</summary>
    public void HorizontalRule(double thickness = 0.5, Color? color = null) => Fill(_ => new HorizontalRule(thickness, color ?? Color.Black));

    /// <summary>Empty space of a fixed height.</summary>
    public void Spacer(double height) => Fill(_ => new Spacer(height));

    /// <summary>
    /// A barcode or 2D code <paramref name="width"/> points wide, quiet zones included: <c>slot.Barcode(QrCode.Encode(url), 80)</c>.
    /// Without a height, a 2D code is as high as its shape makes it and a linear barcode 15 mm, its text included.
    /// </summary>
    public void Barcode(Barcodes.Barcode barcode, double width, double? height = null, Barcodes.BarcodeStyle? style = null)
    {
        var element = new BarcodeElement(barcode, width, height, style);
        Fill(_ => element);
    }

    /// <summary>Ends the page: what follows starts on the next one.</summary>
    public void PageBreak() => Fill(_ => new PageBreak());

    /// <summary>Content made anew for each page, from its number and the page count: a header left out on the first page.</summary>
    public void PerPage(Action<LayoutContext, LayoutSlot> content)
    {
        ArgumentNullException.ThrowIfNull(content);
        Fill(format => new PerPage(page =>
        {
            var slot = new LayoutSlot();
            content(page, slot);
            return slot.Build(format);
        }));
    }

    internal LayoutElement Build(TextFormat format) => _build?.Invoke(format) ?? new Column([]);

    private LayoutSlot Wrap(Func<LayoutElement, LayoutElement> wrap)
    {
        var inner = new LayoutSlot();
        Fill(format => wrap(inner.Build(format)));
        return inner;
    }

    private void Fill(Func<TextFormat, LayoutElement> build)
    {
        if (_build is not null)
        {
            throw new InvalidOperationException("This slot already has its element: a slot takes one. Use a column or a row for more.");
        }

        _build = build;
    }
}

/// <summary>Sets how text looks; the same methods style a whole text and a span of it.</summary>
public abstract class TextFormatter<TSelf>
    where TSelf : TextFormatter<TSelf>
{
    private protected TextFormatter()
    {
    }

    internal Func<TextFormat, TextFormat> Changes { get; private set; } = format => format;

    /// <summary>The bold face of the family.</summary>
    public TSelf Bold() => Change(format => format with { FontStyle = format.FontStyle | FontStyle.Bold });

    /// <summary>The italic face of the family.</summary>
    public TSelf Italic() => Change(format => format with { FontStyle = format.FontStyle | FontStyle.Italic });

    /// <summary>The font size in points.</summary>
    public TSelf FontSize(double size) => Change(format => format with { Size = size });

    /// <summary>The text color.</summary>
    public TSelf FontColor(Color color) => Change(format => format with { Color = color });

    /// <summary>Another font family.</summary>
    public TSelf FontFamily(FontFamily family) => Change(format => format with { Family = family });

    /// <summary>A line under the text.</summary>
    public TSelf Underline() => Change(format => format with { Underline = true });

    private protected TSelf Change(Func<TextFormat, TextFormat> change)
    {
        Func<TextFormat, TextFormat> before = Changes;
        Changes = format => change(before(format));
        return (TSelf)this;
    }
}

/// <summary>Text: its spans, and how all of it looks and sits in its lines.</summary>
public sealed class TextBuilder : TextFormatter<TextBuilder>
{
    private readonly List<SpanBuilder> _spans = [];
    private readonly Func<LayoutContext, string>? _perPage;

    internal TextBuilder(Func<LayoutContext, string>? perPage = null) => _perPage = perPage;

    /// <summary>Adds text in the text's style, which the returned builder can change for this span.</summary>
    public SpanBuilder Span(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var span = new SpanBuilder(text);
        _spans.Add(span);
        return span;
    }

    /// <summary>Where lines sit between the edges.</summary>
    public TextBuilder Alignment(TextAlignment alignment) => Change(format => format with { Alignment = alignment });

    /// <summary>Lines start at the left edge.</summary>
    public TextBuilder AlignLeft() => Alignment(TextAlignment.Left);

    /// <summary>Lines are centered.</summary>
    public TextBuilder AlignCenter() => Alignment(TextAlignment.Center);

    /// <summary>Lines end at the right edge.</summary>
    public TextBuilder AlignRight() => Alignment(TextAlignment.Right);

    /// <summary>Lines reach both edges, but for each paragraph's last.</summary>
    public TextBuilder Justify() => Alignment(TextAlignment.Justify);

    /// <summary>Times each line's height: 1 is single spacing.</summary>
    public TextBuilder LineSpacing(double spacing) => Change(format => format with { LineSpacing = spacing });

    /// <summary>Extra space after each paragraph but the last, in points.</summary>
    public TextBuilder ParagraphSpacing(double points) => Change(format => format with { ParagraphSpacing = points });

    internal LayoutElement Build(TextFormat inherited)
    {
        TextFormat format = Changes(inherited);
        return _perPage is null
            ? Element(format, _spans.Select(span => span.Changes(format).Span(span.Text)))
            : new PerPage(page => Element(format, [format.Span(_perPage(page))]));
    }

    private static TextElement Element(TextFormat format, IEnumerable<TextSpan> spans) =>
        new(spans, format.Alignment, format.LineSpacing, format.ParagraphSpacing);
}

/// <summary>A span of text: it looks as its text does, but for what is set here.</summary>
public sealed class SpanBuilder : TextFormatter<SpanBuilder>
{
    internal SpanBuilder(string text) => Text = text;

    internal string Text { get; }
}

/// <summary>The items of a column, top to bottom.</summary>
public sealed class ColumnBuilder
{
    private readonly List<LayoutSlot> _items = [];
    private double _spacing;

    internal ColumnBuilder()
    {
    }

    /// <summary>The space between items, in points.</summary>
    public ColumnBuilder Spacing(double points)
    {
        _spacing = points;
        return this;
    }

    /// <summary>Adds an item.</summary>
    public LayoutSlot Item()
    {
        var item = new LayoutSlot();
        _items.Add(item);
        return item;
    }

    internal LayoutElement Build(TextFormat format) => new Column(_items.Select(item => item.Build(format)), _spacing);
}

/// <summary>The items of a row, left to right, each with its width.</summary>
public sealed class RowBuilder
{
    private readonly List<(RowWidth Width, LayoutSlot Slot)> _items = [];
    private double _spacing;

    internal RowBuilder()
    {
    }

    /// <summary>The space between items, in points.</summary>
    public RowBuilder Spacing(double points)
    {
        _spacing = points;
        return this;
    }

    /// <summary>An item taking a share of what the others leave.</summary>
    public LayoutSlot RelativeItem(double weight = 1) => Item(RowWidth.Relative(weight));

    /// <summary>An item of a fixed width.</summary>
    public LayoutSlot ConstantItem(double points) => Item(RowWidth.Constant(points));

    /// <summary>An item as wide as it needs.</summary>
    public LayoutSlot AutoItem() => Item(RowWidth.Auto);

    internal LayoutElement Build(TextFormat format) => new Row(_items.Select(item => (item.Width, item.Slot.Build(format))), _spacing);

    private LayoutSlot Item(RowWidth width)
    {
        var slot = new LayoutSlot();
        _items.Add((width, slot));
        return slot;
    }
}

/// <summary>A table's columns, settings and cells.</summary>
public sealed class TableBuilder
{
    private readonly List<(bool Header, Func<LayoutElement, TableCell> Cell, LayoutSlot Slot)> _cells = [];
    private RowWidth[] _columns = [];
    private double _padding = 4, _border;
    private Color _borderColor = Color.Black;
    private bool _repeatHeader = true;

    internal TableBuilder()
    {
    }

    /// <summary>The columns, left to right.</summary>
    public TableBuilder Columns(params RowWidth[] columns)
    {
        _columns = columns ?? throw new ArgumentNullException(nameof(columns));
        return this;
    }

    /// <summary>The space between a cell's edges and its content, in points. Default 4.</summary>
    public TableBuilder CellPadding(double points)
    {
        _padding = points;
        return this;
    }

    /// <summary>Lines around every cell.</summary>
    public TableBuilder Border(double width, Color color)
    {
        (_border, _borderColor) = (width, color);
        return this;
    }

    /// <summary>Whether header rows are drawn again on every page. Default true.</summary>
    public TableBuilder RepeatHeader(bool repeat = true)
    {
        _repeatHeader = repeat;
        return this;
    }

    /// <summary>Adds a header cell, in the next free place of the header rows.</summary>
    public LayoutSlot HeaderCell(int columnSpan = 1, int rowSpan = 1, Color? background = null, VerticalAlignment verticalAlignment = VerticalAlignment.Top) =>
        Add(header: true, columnSpan, rowSpan, background, verticalAlignment);

    /// <summary>Adds a cell, in the next free place.</summary>
    public LayoutSlot Cell(int columnSpan = 1, int rowSpan = 1, Color? background = null, VerticalAlignment verticalAlignment = VerticalAlignment.Top) =>
        Add(header: false, columnSpan, rowSpan, background, verticalAlignment);

    internal LayoutElement Build(TextFormat format)
    {
        var table = new Table(_columns) { CellPadding = _padding, BorderWidth = _border, BorderColor = _borderColor, RepeatHeader = _repeatHeader };
        foreach ((bool header, Func<LayoutElement, TableCell> cell, LayoutSlot slot) in _cells)
        {
            _ = header ? table.AddHeader(cell(slot.Build(format))) : table.Add(cell(slot.Build(format)));
        }

        return table;
    }

    private LayoutSlot Add(bool header, int columnSpan, int rowSpan, Color? background, VerticalAlignment verticalAlignment)
    {
        var slot = new LayoutSlot();
        _cells.Add((header, content => new TableCell(content) { ColumnSpan = columnSpan, RowSpan = rowSpan, Background = background, VerticalAlignment = verticalAlignment }, slot));
        return slot;
    }
}

/// <summary>A page's size and margins, header, footer and content.</summary>
public sealed class PageBuilder
{
    private readonly LayoutSlot _header = new(), _footer = new(), _content = new();
    private PageTemplate _template;
    private Func<TextFormat, TextFormat> _text = format => format;

    internal PageBuilder(PageSize size) => _template = new PageTemplate(size);

    /// <summary>The same margin on every side, in points. Default 72.</summary>
    public PageBuilder Margin(double all) => Margin(all, all, all, all);

    /// <summary>Margins left and right, and top and bottom.</summary>
    public PageBuilder Margin(double horizontal, double vertical) => Margin(horizontal, vertical, horizontal, vertical);

    /// <summary>The margin on each side.</summary>
    public PageBuilder Margin(double left, double top, double right, double bottom)
    {
        _template = _template with { MarginLeft = left, MarginTop = top, MarginRight = right, MarginBottom = bottom };
        return this;
    }

    /// <summary>The space between the header and the content, and between the content and the footer. Default 12 each.</summary>
    public PageBuilder Spacing(double header, double footer)
    {
        _template = _template with { HeaderSpacing = header, FooterSpacing = footer };
        return this;
    }

    /// <summary>How text on the page looks, unless a slot changes it: <c>text => text with { Size = 9 }</c>.</summary>
    public PageBuilder DefaultTextStyle(Func<TextFormat, TextFormat> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Func<TextFormat, TextFormat> before = _text;
        _text = format => change(before(format));
        return this;
    }

    /// <summary>What every page shows at the top.</summary>
    public LayoutSlot Header() => _header;

    /// <summary>What every page shows at the bottom.</summary>
    public LayoutSlot Footer() => _footer;

    /// <summary>The content, on as many pages as it takes.</summary>
    public LayoutSlot Content() => _content;

    internal (PageTemplate Template, LayoutElement Content) Build()
    {
        TextFormat format = _text(TextFormat.Default);
        return (_template with { Header = _header.Build(format), Footer = _footer.Build(format) }, _content.Build(format));
    }
}
