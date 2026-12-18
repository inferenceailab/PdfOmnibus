using System.Globalization;
using System.Text.RegularExpressions;
using PdfOmnibus.Content;
using PdfOmnibus.Layout;

namespace PdfOmnibus.Fo;

/// <summary>
/// A table (XSL 1.1, 6.7): columns as table-column gives them (lengths, percentages of the table's width,
/// proportional-column-width() sharing what is left), or from their content where table-layout="auto" is said
/// (FoTable.Auto.cs); cells spanning columns, a header repeated on every page the table continues on, rows kept with
/// their neighbors as keeps say. Where table-layout="fixed" is said, a column without a width takes its first row's
/// cell's, as CSS's fixed layout does.
/// </summary>
/// <remarks>
/// <para><b>Borders</b> follow the collapsing model, XSL's initial one (6.7.2, CSS 2.1 17.6.2): where two cells, a
/// row or the table meet, one border wins (hidden, then the wider, then by style, then the cell over the row over
/// the table, the cell above or left over this one), centered on the grid line. A cell's padding is inside its half
/// of the borders. With border-collapse="separate", each cell keeps its own borders, border-separation apart, and the
/// table's border, padding and background are a box around them (CSS 2.1 17.6.1).</para>
/// <para><b>Rows</b> break across pages unless kept together; at a break each cell shows what fits.</para>
/// </remarks>
internal sealed partial class FoTable : LayoutElement
{
    private const double Tolerance = 1e-6;
    private readonly FoElement _table;
    private readonly FoState _state;
    private readonly FoBox _box;
    private readonly List<(FoLength? Length, double Proportion)> _columns = [];
    private readonly List<FoRow> _header = [], _body = [], _footer = [];
    private readonly bool _omitHeader, _omitFooter;
    private readonly bool _separate; // border-collapse="separate": each cell its own borders, border-separation between
    private readonly double _gapH, _gapV;
    private int _next; // the first body row not drawn in full
    private bool _started;
    private FoRow? _broken; // the row that starts a part after a break: its own top border only, as Antenna House draws it
    private bool _continued; // whether that row goes on from the page before, known before this page draws it
    private readonly List<FoCell>[] _active; // for each body row, the cells spanning rows that cover it
    private LayoutContext? _page; // the page being laid out, which each cell gets as the table reaches it
    private int _pageCount; // how many pages have begun: a cell's PageGiven says which it has

    public FoTable(FoElement table, FoState state)
    {
        _table = table;
        _state = state;
        _box = FoBox.Of(table);
        if (table.Get("table-layout") is not ("fixed" or "auto" or ""))
        {
            state.Warn($"table-layout=\"{table.Get("table-layout")}\" is laid out as fixed (at {table.Path}).");
        }

        _separate = table.Get("border-collapse") == "separate";
        (_gapH, _gapV) = _separate ? Separation(table) : (0, 0);

        foreach (FoElement column in table.ElementsNamed("table-column"))
        {
            int repeated = int.TryParse(column.Get("number-columns-repeated"), out int n) && n > 0 ? n : 1;
            (FoLength?, double) width = Width(column);
            _columns.AddRange(Enumerable.Repeat(width, repeated));
        }

        foreach (FoElement header in table.ElementsNamed("table-header"))
        {
            _header.AddRange(Rows(header));
        }

        foreach (FoElement body in table.ElementsNamed("table-body"))
        {
            _body.AddRange(Rows(body));
        }

        foreach (FoElement footer in table.ElementsNamed("table-footer"))
        {
            _footer.AddRange(Rows(footer));
        }

        foreach (FoRow row in _header.Concat(_footer).Where(row => row.Spans.Count > 0))
        {
            throw new FoException($"number-rows-spanned in a {row.Group.Name} is not formatted yet (at {row.Spans[0].Element.Path}).");
        }

        // Each spanning cell's last row, within the body, and the rows it covers: found once, not again for each row
        // on each page, which grows with the square of a long table's rows.
        _active = new List<FoCell>[_body.Count];
        for (int r = 0; r < _body.Count; r++)
        {
            foreach (FoCell cell in _body[r].Spans)
            {
                cell.FirstRow = r;
                cell.LastRow = Math.Min(r + cell.RowSpan - 1, _body.Count - 1);
                for (int i = r; i <= cell.LastRow; i++)
                {
                    (_active[i] ??= []).Add(cell);
                }
            }
        }

        int count = _header.Concat(_body).Concat(_footer).SelectMany(row => row.Cells.Concat(row.Spans)).Select(c => c.Column + c.Span).DefaultIfEmpty(0).Max();
        while (_columns.Count < count)
        {
            _columns.Add((null, 1)); // a column the table-columns don't give shares what is left
        }

        // table-layout="fixed" said (as CSS's is): a column without a width takes its first row's cell's, with the cell's
        // borders and padding (CSS 2.1, 17.5.2.1).
        if (table.IsSpecified("table-layout") && table.Get("table-layout") == "fixed" && (_header.Count > 0 ? _header[0] : _body.FirstOrDefault()) is { } first)
        {
            foreach (FoCell cell in first.Cells.Where(cell => cell.Span == 1 && cell.Column < _columns.Count && _columns[cell.Column].Length is null))
            {
                if (cell.Element.Length("width") is { } cellWidth)
                {
                    double extra = cell.PaddingLeft + cell.PaddingRight + cell.Element.BorderWidth("left") + cell.Element.BorderWidth("right");
                    _columns[cell.Column] = (cellWidth.IsPercent ? cellWidth : new FoLength(cellWidth.Value + extra), 0);
                }
            }
        }

        _omitHeader = table.Get("table-omit-header-at-break") == "true";
        _omitFooter = table.Get("table-omit-footer-at-break") == "true";
        if (_separate)
        {
            Separate([.. _header, .. _body, .. _footer]);
        }
        else
        {
            Collapse([.. _header, .. _body, .. _footer]);
            _outer = state.Options.CssTables ? OuterHalves() : default;
        }
    }

    /// <summary>
    /// The box around a table with separate borders (6.7.2, CSS 2.1 17.6.1): the table's own border, background and
    /// padding, and half the border-separation inside them, as each cell's slot has the other half around the cell.
    /// </summary>
    public static FoBox SeparateBox(FoElement table)
    {
        var (h, v) = Separation(table);
        FoBox box = FoBox.Of(table);
        return box with
        {
            PaddingTop = box.PaddingTop + (v / 2),
            PaddingBottom = box.PaddingBottom + (v / 2),
            PaddingLeft = box.PaddingLeft + (h / 2),
            PaddingRight = box.PaddingRight + (h / 2),
        };
    }

    // border-separation: the space between cells across and down, one length for both.
    private static (double Horizontal, double Vertical) Separation(FoElement table)
    {
        string[] lengths = table.Get("border-separation").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        double Length(string value) => FoValues.Length($"{table.Path}: border-separation", value, table.FontSize).Resolve(0);
        return lengths switch
        {
            [var both] => (Length(both), Length(both)),
            [var across, var down, ..] => (Length(across), Length(down)),
            _ => (0, 0),
        };
    }

    // Separate borders: each cell keeps its own, in its slot inside half the separation on each side.
    private void Separate(List<FoRow> rows)
    {
        foreach (FoCell cell in rows.SelectMany(row => row.Cells.Concat(row.Spans)))
        {
            FoSides sides = FoSides.Of(cell.Element);
            cell.Borders = _state.Share(new FoCellBorders(sides.Top, sides.Top, sides.Right, sides.Bottom, sides.Left));
            (cell.Separate, cell.GapH, cell.GapV) = (true, _gapH, _gapV);
        }
    }

    /// <summary>The content of the cells that have it built: the others start from nothing drawn anyway.</summary>
    protected override IEnumerable<LayoutElement> Children =>
        _header.Concat(_body).Concat(_footer).SelectMany(row => row.Cells.Concat(row.Spans)).Select(cell => cell.Built).OfType<LayoutElement>();

    /// <summary>How many cells have their content built now: those on the page being laid out, not the whole table's.</summary>
    internal int BuiltCells => Children.Count();

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) => Plan(available, null);

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available) => Plan(available, canvas);

    /// <summary>
    /// A page starts. Each cell gets it as the table reaches the cell (<see cref="Content"/>), just before it is
    /// measured: the header's and footer's on every page, the body's from where the table goes on. Telling every cell
    /// of a long table on every page made the work per page grow with the table.
    /// </summary>
    public override void BeginPage(LayoutContext context)
    {
        _page = context;
        _pageCount++;
    }

    // A cell's content, given the page first if it hasn't it yet.
    private LayoutElement Content(FoCell cell)
    {
        if (_page is { } page && cell.PageGiven != _pageCount)
        {
            cell.Content.BeginPage(page);
            cell.PageGiven = _pageCount;
        }

        return cell.Content;
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        _next = 0;
        _started = false;
        foreach (FoRow row in _body)
        {
            row.Started = false;
        }
    }

    // The table's rows on this page: the header, then body rows as they fit and keep, then the footer. Measured first,
    // then drawn: the table's background goes behind them.
    private SpacePlan Plan(Size available, LayoutCanvas? canvas)
    {
        if (_started && _next >= _body.Count) // done; a table with no body rows still shows its header once
        {
            return SpacePlan.Empty;
        }

        double left = _separate ? 0 : _box.MarginLeft.Resolve(available.Width), right = _separate ? 0 : _box.MarginRight.Resolve(available.Width);
        var outer = _outer;
        left += outer.Left;
        right += outer.Right;
        double[] widths = Widths(available.Width - left - right);
        var rows = new List<(FoRow Row, int Index, double Top, double Height)>(); // Index -1 for the header's, -2 the footer's
        double used = _started ? 0 : outer.Top;
        bool header = _header.Count > 0 && (!_started || !_omitHeader);
        _broken = _started && !header ? _body[_next] : null;
        _continued = _broken?.Started == true;
        if (header)
        {
            foreach (FoRow row in _header)
            {
                foreach (FoCell cell in row.Cells)
                {
                    cell.Content.Reset(); // shown again on every page
                }

                SpacePlan plan = RowPlan(row, widths, available.Height - used, null, 0);
                if (plan.Kind != SpacePlanKind.FullRender)
                {
                    return SpacePlan.Wrap;
                }

                rows.Add((row, -1, used, plan.Height));
                used += plan.Height;
            }
        }

        // The footer (6.7.7): under the last body row, and under the body rows of each page the table breaks on unless
        // table-omit-footer-at-break says so; its room is kept for it.
        double footerHeight = 0;
        foreach (FoRow row in _footer)
        {
            foreach (FoCell cell in row.Cells)
            {
                cell.Content.Reset();
            }

            footerHeight += RowPlan(row, widths, FoContainer.Unbounded, null, 0).Height;
        }

        Fitted fitted = Fit(widths, available.Height - used - footerHeight, used);
        bool footer = _footer.Count > 0 && (!_omitFooter || fitted.Kind == SpacePlanKind.FullRender);
        if (_footer.Count > 0 && _omitFooter && fitted.Kind != SpacePlanKind.FullRender)
        {
            // Only at the table's end: without its room the rows may all fit, but then the footer wouldn't; the rows
            // that leave it room stay here, and the rest go on with it.
            Fitted bare = Fit(widths, available.Height - used, used);
            fitted = bare.Kind == SpacePlanKind.FullRender ? fitted : bare;
        }

        SpacePlanKind kind = fitted.Kind;
        rows.AddRange(fitted.Rows);
        used = fitted.Used;

        // Kept together: all of it here, or none of it, unless no page holds it.
        if (kind == SpacePlanKind.Wrap || (kind == SpacePlanKind.PartialRender && !_started && _box.KeepTogether && !_state.Relaxed))
        {
            return SpacePlan.Wrap;
        }

        if (footer)
        {
            foreach (FoRow row in _footer)
            {
                double height = RowPlan(row, widths, FoContainer.Unbounded, null, 0).Height;
                rows.Add((row, -2, used, height));
                used += height;
            }
        }

        if (canvas?.Offset(left, 0) is { } table)
        {
            List<SpanPart> spans = Spans(fitted, rows); // before drawing: whether a span starts here, its rows not begun
            if (table.Content is { } background && _box.Background is { } color && !_separate)
            {
                background.SaveState().SetFillColor(color).Rectangle(table.Left, table.Top - used, widths.Sum(), used).Fill().RestoreState();
            }

            foreach (var (row, index, top, height) in rows)
            {
                if (index == -2)
                {
                    foreach (FoCell cell in row.Cells)
                    {
                        cell.Content.Reset();
                    }
                }

                SpacePlan plan = RowPlan(row, widths, available.Height - top, table, top, height, index >= 0 ? Covered(index) : null);
                if (index >= 0)
                {
                    row.Started = true;
                    if (plan.Kind == SpacePlanKind.FullRender)
                    {
                        _next = index + 1;
                    }
                }
            }

            foreach (SpanPart span in spans)
            {
                DrawSpan(span, widths, table);
            }

            if (table.Content is { } output)
            {
                bool open = fitted.PartialRow >= 0 && rows[^1].Index == fitted.PartialRow; // the last row goes on: no bottom border
                if (_separate)
                {
                    SeparateBorders(output, table, widths, [.. rows.Select(r => (r.Row, r.Top, r.Height))], spans, open);
                }
                else
                {
                    Borders(output, table, widths, [.. rows.Select(r => (r.Row, r.Top, r.Height))], spans, open);
                }
            }

            Release(rows, spans);
            _started = true;
        }

        return kind == SpacePlanKind.FullRender ? SpacePlan.Full(available.Width, used + outer.Bottom) : SpacePlan.Partial(available.Width, used);
    }

    // The cells drawn in full give up their content: nothing measures them again before a reset, and then it is built
    // again. Kept until the document's end, the content of a long table's cells took several times the memory of its
    // elements. Static content, drawn again on the next page, and a layout only tried keep it.
    private void Release(List<(FoRow Row, int Index, double Top, double Height)> rows, List<SpanPart> spans)
    {
        if (_state.Repeating || _state.Simulating || _table.MarginRow is not null)
        {
            return;
        }

        foreach (FoCell cell in rows.Where(r => r.Index >= 0 && r.Index < _next).SelectMany(r => r.Row.Cells).Concat(spans.Select(span => span.Cell).Where(cell => cell.LastRow < _next)))
        {
            cell.Release();
        }
    }

    // CSS tables with collapsing borders: half of the widest outer border on each side, inside the table's box.
    private (double Left, double Right, double Top, double Bottom) _outer;

    private (double Left, double Right, double Top, double Bottom) OuterHalves()
    {
        List<FoRow> rows = [.. _header, .. _body, .. _footer];
        List<FoCell> cells = [.. rows.SelectMany(row => row.Cells.Concat(row.Spans))];
        if (cells.Count == 0)
        {
            return default;
        }

        double Half(IEnumerable<FoBorderSide> sides) => sides.Select(side => side.Width).DefaultIfEmpty(0).Max() / 2;
        return (Half(cells.Where(c => c.Column == 0).Select(c => c.Left)), Half(cells.Where(c => c.Column + c.Span == _columns.Count).Select(c => c.Right)),
            Half(rows[0].Cells.Concat(rows[0].Spans).Select(c => c.Top)), Half(rows[^1].Cells.Select(c => c.Bottom)));
    }

    // The body rows that fit the room as they keep, from the next one; the row a cell spanning rows ends in as high as
    // the cell needs over its rows here (as Antenna House adds it to the last row). A row may break inside a span, as
    // Antenna House breaks it: the spanning cell goes on with it on the next page. PartialRow is the row broken, or -1.
    private readonly record struct Fitted(SpacePlanKind Kind, List<(FoRow Row, int Index, double Top, double Height)> Rows, double Used, Dictionary<FoCell, double> SpanTops, int PartialRow);

    private Fitted Fit(double[] widths, double room, double start)
    {
        var rows = new List<(FoRow Row, int Index, double Top, double Height)>();
        var tops = new Dictionary<FoCell, double>(ReferenceEqualityComparer.Instance);
        double used = start;
        SpacePlanKind kind = SpacePlanKind.FullRender;
        bool placed = false;
        int partial = -1;
        for (int i = _next; i < _body.Count; i++)
        {
            FoRow row = _body[i];
            List<FoCell> active = Active(i);
            SpacePlan plan = RowPlan(row, widths, start + room - used, null, 0);
            double height = plan.Height;
            foreach (FoCell cell in active.Where(c => c.LastRow == i && plan.Kind == SpacePlanKind.FullRender))
            {
                double top = tops.TryGetValue(cell, out double known) ? known : used;
                height = Math.Max(height, SpanNeed(cell, widths, top == used && cell.FirstRow != i) - (used - top));
            }

            bool keepWithNext = row.KeepWithNext || (i + 1 < _body.Count && _body[i + 1].KeepWithPrevious);
            bool fits = plan.Kind is SpacePlanKind.FullRender or SpacePlanKind.PartialRender;
            if (!fits || (used + height > start + room + Tolerance && !(_state.Relaxed && !placed))
                || (plan.Kind == SpacePlanKind.FullRender && keepWithNext && !_state.Relaxed && !NextStarts(i, widths, start + room - used - height)))
            {
                kind = placed ? SpacePlanKind.PartialRender : SpacePlanKind.Wrap;
                break;
            }

            foreach (FoCell cell in active)
            {
                tops.TryAdd(cell, used); // its first row here
            }

            rows.Add((row, i, used, height));
            used += height;
            placed = true;
            if (plan.Kind == SpacePlanKind.PartialRender)
            {
                kind = SpacePlanKind.PartialRender;
                partial = i;
                break;
            }
        }

        return new Fitted(kind, rows, used, tops, partial);
    }

    // The cells spanning rows that cover body row i: started at it or before, ending at it or after.
    private List<FoCell> Active(int i) => _active[i] ?? [];

    // The columns of body row i that a cell from a row above covers: its row's background stays out of them.
    private HashSet<int> Covered(int i) =>
        [.. Active(i).Where(cell => cell.FirstRow < i).SelectMany(cell => Enumerable.Range(cell.Column, cell.Span))];

    // How high a spanning cell needs its rows here to be: its borders and padding, and what is left of its content.
    private double SpanNeed(FoCell cell, double[] widths, bool continued)
    {
        double vertical = SpanVertical(cell, continued);
        var space = new Size(Math.Max(0, CellWidth(cell, widths) - cell.Horizontal), FoContainer.Unbounded);
        double content = Content(cell).Measure(space) is { Draws: true } plan ? plan.Height : 0;
        return vertical + (continued ? content : Math.Max(content, cell.MinHeight));
    }

    // A spanning cell's borders and padding above and below its content: none above where it goes on from a page
    // before, as a broken row's.
    private static double SpanVertical(FoCell cell, bool continued) =>
        cell.Vertical - (continued ? cell.TopBorder + cell.PaddingTop : 0);

    // A spanning cell's part on this page: from the top of its first row here to the bottom of its last.
    private readonly record struct SpanPart(FoCell Cell, double Top, double Height, bool Starts, bool Ends);

    private static List<SpanPart> Spans(Fitted fitted, List<(FoRow Row, int Index, double Top, double Height)> rows) =>
        [.. fitted.SpanTops.Select(entry =>
        {
            var (cell, top) = entry;
            var last = rows.Where(r => r.Index >= cell.FirstRow && r.Index <= cell.LastRow).MaxBy(r => r.Index);
            return new SpanPart(cell, top, last.Top + last.Height - top, rows.Any(r => r.Index == cell.FirstRow && !r.Row.Started),
                last.Index == cell.LastRow && last.Index != fitted.PartialRow);
        })];

    // Draws a spanning cell over its rows here: its background, then what of its content fits, aligned as display-align
    // says once all of it is here.
    private void DrawSpan(SpanPart span, double[] widths, LayoutCanvas canvas)
    {
        FoCell cell = span.Cell;
        double x = ColumnX(cell.Column, widths), width = CellWidth(cell, widths);
        ContentBuilder? output = canvas.Content;
        if (output is not null && cell.Background is { } background)
        {
            output.SaveState().SetFillColor(background)
                .Rectangle(canvas.Left + x + (cell.GapH / 2), canvas.Top - span.Top - span.Height + (cell.GapV / 2), width - cell.GapH, span.Height - cell.GapV).Fill().RestoreState();
        }

        double vertical = SpanVertical(cell, !span.Starts);
        var space = new Size(Math.Max(0, width - cell.Horizontal), Math.Max(0, span.Height - vertical));
        SpacePlan plan = Content(cell).Measure(space);
        if (!plan.Draws)
        {
            return;
        }

        double free = space.Height - plan.Height;
        double align = !span.Ends || plan.Kind != SpacePlanKind.FullRender || free <= 0 ? 0 : cell.DisplayAlign switch { "center" => free / 2, "after" => free, _ => 0 };
        double above = span.Starts ? cell.TopInset + cell.PaddingTop : cell.GapV / 2;
        LayoutCanvas inside = canvas.Offset(x + cell.LeftInset + cell.PaddingLeft, span.Top + above);
        _state.References.Push(new FoArea(inside.Left, inside.Top, space.Width, space.Height));
        Content(cell).Draw(inside.Offset(0, align), space);
        _state.References.Pop();
    }

    // A cell's half of its top border: none for the row that starts a part after a break.
    private double TopHalf(FoRow row, FoCell cell) => (cell.GapV / 2) + (TopBorder(row, cell).Width / (cell.Separate ? 1 : 2));

    // A cell's top border on this part: resolved with the row above it; for a row that starts a part after a break,
    // the cell's and its row's own, as the row above is on another page; none for a row that goes on from the page
    // before, as Antenna House discards a border and padding at a break (their conditionality, 7.8.9).
    private FoBorderSide TopBorder(FoRow row, FoCell cell) =>
        row != _broken ? cell.Top : Continued(row) ? Discarded : cell.OwnTop;

    private static readonly FoBorderSide Discarded = new(0, "none", Color.Black);

    // Whether the row goes on from the page before: drawn in part there.
    private bool Continued(FoRow row) => row == _broken && _continued;

    // A cell's borders and padding above and below its content: no top padding where the row goes on.
    private double Vertical(FoRow row, FoCell cell) =>
        cell.Vertical - cell.TopInset + TopHalf(row, cell) - (Continued(row) ? cell.PaddingTop : 0);

    // Whether the start of the row after this one fits in the room left: what a keep-with-next needs.
    // Rows kept with the next ones form a chain: each must fit whole after this one, until a row that may break
    // after it, which only has to start; a row that breaks inside keeps the chain too.
    private bool NextStarts(int i, double[] widths, double room)
    {
        for (int next = i + 1; next < _body.Count; next++)
        {
            SpacePlan plan = RowPlan(_body[next], widths, room, null, 0);
            bool kept = _body[next].KeepWithNext || (next + 1 < _body.Count && _body[next + 1].KeepWithPrevious);
            if (plan.Kind == SpacePlanKind.Wrap)
            {
                return false;
            }

            if (!kept || plan.Kind != SpacePlanKind.FullRender)
            {
                return true;
            }

            room -= plan.Height;
        }

        return true;
    }

    // A row in the height: all of it, a part (each cell what fits), or nothing. With a canvas, draws it at offset y, at
    // least `least` high (as a cell spanning down to it may need), its background out of the `covered` columns.
    private SpacePlan RowPlan(FoRow row, double[] widths, double height, LayoutCanvas? canvas, double y, double least = 0, HashSet<int>? covered = null)
    {
        var plans = new SpacePlan[row.Cells.Count];
        var spaces = new Size[row.Cells.Count];
        bool full = true, any = false;
        for (int c = 0; c < row.Cells.Count; c++)
        {
            FoCell cell = row.Cells[c];
            double room = height - Vertical(row, cell);
            spaces[c] = new Size(Math.Max(0, CellWidth(cell, widths) - cell.Horizontal), Math.Max(0, room));
            plans[c] = room < -Tolerance ? SpacePlan.Wrap : Content(cell).Measure(spaces[c]);
            full &= plans[c].Kind is SpacePlanKind.FullRender or SpacePlanKind.Empty;
            any |= plans[c].Draws;
        }

        double rowHeight = Math.Max(row.MinHeight, least);
        for (int c = 0; c < row.Cells.Count; c++)
        {
            FoCell cell = row.Cells[c];
            double content = plans[c].Draws ? plans[c].Height : 0;
            rowHeight = Math.Max(rowHeight, Vertical(row, cell) + (full && !row.Started ? Math.Max(content, cell.MinHeight) : content));
        }

        SpacePlan plan;
        if (full && rowHeight <= height + Tolerance)
        {
            plan = SpacePlan.Full(0, rowHeight);
        }
        else if (!any || (!_state.Relaxed && (row.KeepTogether || plans.Any(p => p.Kind == SpacePlanKind.Wrap))))
        {
            // A row breaks only where each cell with content left can show some of it, as Antenna House breaks rows:
            // otherwise all of it goes to the next page.
            return SpacePlan.Wrap;
        }
        else
        {
            plan = SpacePlan.Partial(0, Math.Min(rowHeight, height));
        }

        if (canvas is not null)
        {
            DrawRow(row, widths, canvas, y, plan.Height, plans, spaces, plan.Kind == SpacePlanKind.FullRender, covered);
        }

        return plan;
    }

    private void DrawRow(FoRow row, double[] widths, LayoutCanvas canvas, double y, double height, SpacePlan[] plans, Size[] spaces, bool full, HashSet<int>? covered)
    {
        ContentBuilder? output = canvas.Content;
        if (output is not null && row.Background is { } separateBackground && _separate)
        {
            // Separate borders: the row's background shows under its cells, not in the separation between them.
            output.SaveState().SetFillColor(separateBackground);
            foreach (FoCell cell in row.Cells)
            {
                double x = ColumnX(cell.Column, widths), width = CellWidth(cell, widths);
                output.Rectangle(canvas.Left + x + (_gapH / 2), canvas.Top - y - height + (_gapV / 2), width - _gapH, height - _gapV);
            }

            output.Fill().RestoreState();
        }
        else if (output is not null && row.Background is { } rowBackground)
        {
            // Across the row, but not under a cell spanning down from a row above: that cell's area is its own.
            output.SaveState().SetFillColor(rowBackground);
            for (int c = 0; c < widths.Length;)
            {
                if (covered?.Contains(c) == true)
                {
                    c++;
                    continue;
                }

                int end = c;
                while (end < widths.Length && covered?.Contains(end) != true)
                {
                    end++;
                }

                output.Rectangle(canvas.Left + ColumnX(c, widths), canvas.Top - y - height, widths.Skip(c).Take(end - c).Sum(), height);
                c = end;
            }

            output.Fill().RestoreState();
        }

        for (int c = 0; c < row.Cells.Count; c++)
        {
            FoCell cell = row.Cells[c];
            double x = ColumnX(cell.Column, widths), width = CellWidth(cell, widths);
            if (output is not null && cell.Background is { } background)
            {
                output.SaveState().SetFillColor(background)
                    .Rectangle(canvas.Left + x + (cell.GapH / 2), canvas.Top - y - height + (cell.GapV / 2), width - cell.GapH, height - cell.GapV).Fill().RestoreState();
            }

            if (!plans[c].Draws)
            {
                continue;
            }

            // display-align: the content's place in the row's height, once all of it is here.
            double free = height - Vertical(row, cell) - plans[c].Height;
            double align = !full || free <= 0 ? 0 : cell.DisplayAlign switch { "center" => free / 2, "after" => free, _ => 0 };
            LayoutCanvas inside = canvas.Offset(x + cell.LeftInset + cell.PaddingLeft, y + TopHalf(row, cell) + (Continued(row) ? 0 : cell.PaddingTop));
            _state.References.Push(new FoArea(inside.Left, inside.Top, spaces[c].Width, height - Vertical(row, cell)));
            Content(cell).Draw(inside.Offset(0, align), spaces[c]);
            _state.References.Pop();
        }
    }

    // The borders of the rows drawn on this page: each cell's top and left, the last column's right, and the
    // bottom of the last row here.
    private void Borders(ContentBuilder output, LayoutCanvas canvas, double[] widths, List<(FoRow Row, double Top, double Height)> rows, List<SpanPart> spans, bool open)
    {
        // A spanning cell's edges over its part: its top where it starts (its own top border where it goes on from a page
        // before), its left, its right in the last column, and its bottom where it ends or the page does.
        double bottomOfRows = rows.Count > 0 ? rows[^1].Top + rows[^1].Height : 0;
        foreach (SpanPart span in spans)
        {
            FoCell cell = span.Cell;
            double x = canvas.Left + ColumnX(cell.Column, widths), width = CellWidth(cell, widths);
            double y = canvas.Top - span.Top, bottom = y - span.Height;
            if (span.Starts)
            {
                Edge(output, x - (cell.Left.Width / 2), y, x + width + (cell.Right.Width / 2), y, cell.Top);
            }

            Edge(output, x, y, x, bottom, cell.Left);
            if (cell.Column + cell.Span == widths.Length)
            {
                Edge(output, x + width, y, x + width, bottom, cell.Right);
            }

            if (span.Ends || (!open && Math.Abs(span.Top + span.Height - bottomOfRows) < Tolerance))
            {
                Edge(output, x - (cell.Left.Width / 2), bottom, x + width + (cell.Right.Width / 2), bottom, cell.Bottom);
            }
        }

        for (int r = 0; r < rows.Count; r++)
        {
            var (row, top, height) = rows[r];
            foreach (FoCell cell in row.Cells)
            {
                double x = canvas.Left + ColumnX(cell.Column, widths), width = CellWidth(cell, widths);
                double y = canvas.Top - top;
                Edge(output, x - (cell.Left.Width / 2), y, x + width + (cell.Right.Width / 2), y, TopBorder(row, cell));
                Edge(output, x, y, x, y - height, cell.Left);
                if (cell.Column + cell.Span == widths.Length)
                {
                    Edge(output, x + width, y, x + width, y - height, cell.Right);
                }

                if (r == rows.Count - 1 && !open)
                {
                    Edge(output, x - (cell.Left.Width / 2), y - height, x + width + (cell.Right.Width / 2), y - height, cell.Bottom);
                }
            }
        }
    }

    // Separate borders: each cell's four around its border box, inside half the separation; none at a break, where
    // the cell goes on.
    private void SeparateBorders(ContentBuilder output, LayoutCanvas canvas, double[] widths, List<(FoRow Row, double Top, double Height)> rows, List<SpanPart> spans, bool open)
    {
        void Box(FoCell cell, double top, double height, FoBorderSide topSide, bool bottom)
        {
            double x = canvas.Left + ColumnX(cell.Column, widths) + (_gapH / 2), width = CellWidth(cell, widths) - _gapH;
            var box = FoBox.Of(cell.Element) with { Top = topSide, Bottom = cell.Bottom, Left = cell.Left, Right = cell.Right };
            FoBorders.Draw(output, x, canvas.Top - top - (_gapV / 2), width, height - _gapV, box, topSide.Width > 0, bottom);
        }

        foreach (SpanPart span in spans)
        {
            Box(span.Cell, span.Top, span.Height, span.Starts ? span.Cell.Top : Discarded, span.Ends);
        }

        for (int r = 0; r < rows.Count; r++)
        {
            var (row, top, height) = rows[r];
            foreach (FoCell cell in row.Cells)
            {
                Box(cell, top, height, TopBorder(row, cell), r < rows.Count - 1 || !open);
            }
        }
    }

    private static void Edge(ContentBuilder output, double x1, double y1, double x2, double y2, FoBorderSide side)
    {
        if (side.Width > 0)
        {
            FoBorders.Segment(output, x1, y1, x2, y2, side);
        }
    }

    /// <summary>How wide the columns are together in this much room: the table's width without its own border and padding.</summary>
    internal double ColumnsWidth(double available) => Widths(available).Sum();

    // The column widths: lengths and percentages of the table's width as given; what is left shared by proportion.
    private double[] Widths(double available)
    {
        if (_table.MarginRow is { } margins && _columns.Count == 7 && _body.Count == 1)
        {
            return MarginWidths(available, margins);
        }

        if (Automatic)
        {
            return AutoWidths(available);
        }

        // Separate borders: the table's width less its border, padding and outer separation is its slots'.
        double insets = _separate ? _box.Left.Width + _box.Right.Width + _box.PaddingLeft + _box.PaddingRight + _gapH : 0;
        bool shares = _columns.Any(c => c.Length is null || c.Length.Value.IsPercent);
        double table = _table.Length("width") is { } width ? width.Resolve(available + insets) - insets : shares ? available : _columns.Sum(c => c.Length!.Value.Value);
        double fixedWidth = _columns.Where(c => c.Length is not null).Sum(c => c.Length!.Value.Resolve(table));
        double proportions = _columns.Where(c => c.Length is null).Sum(c => c.Proportion);
        double rest = Math.Max(0, table - fixedWidth);
        return [.. _columns.Select(c => c.Length is { } length ? length.Resolve(table) : proportions > 0 ? rest * c.Proportion / proportions : 0)];
    }

    // A row of margin boxes (CSS Paged Media 3, 5.3.2): the corners' columns as given; A, B and C, and the room between
    // them, from what A, B and C hold on this page (FoMarginBoxes).
    private double[] MarginWidths(double available, FoMarginRow row)
    {
        var widths = new double[7];
        widths[0] = _columns[0].Length?.Resolve(available) ?? 0;
        widths[6] = _columns[6].Length?.Resolve(available) ?? 0;
        double side = Math.Max(0, available - widths[0] - widths[6]);
        FoMarginBox Box(int index)
        {
            if (!row.Generated[index] || _body[0].Cells.FirstOrDefault(c => c.Column == 1 + (2 * index)) is not { } cell)
            {
                return default;
            }

            // Content that can't say how wide it is (a table) may take the whole side.
            double min = FoIntrinsic.MinOf(cell.Content) ?? 0;
            return new FoMarginBox(true, row.Sizes[index], cell.Horizontal - cell.GapH, min, Math.Max(min, FoIntrinsic.Of(cell.Content) ?? side));
        }

        FoMarginBoxes.Slots(side, Box(0), Box(1), Box(2)).CopyTo(widths, 1);
        return widths;
    }

    private static double ColumnX(int column, double[] widths) => widths.Take(column).Sum();

    private static double CellWidth(FoCell cell, double[] widths) => widths.Skip(cell.Column).Take(cell.Span).Sum();

    // A table-column's width: a length or percentage, or a proportion of what the others leave.
    private static (FoLength?, double) Width(FoElement column)
    {
        string value = column.Get("column-width");
        if (value is "" or "auto")
        {
            return (null, 1);
        }

        if (ProportionalPattern().Match(value) is { Success: true } proportional)
        {
            return (null, double.Parse(proportional.Groups[1].Value, CultureInfo.InvariantCulture));
        }

        return (FoValues.Length($"{column.Path}: column-width", value, column.FontSize), 0);
    }

#if NET
    [GeneratedRegex(ProportionalPatternText)]
    private static partial Regex ProportionalPattern();
#else
    private static readonly Regex ProportionalPatternRegex = new(ProportionalPatternText, RegexOptions.Compiled);

    private static Regex ProportionalPattern() => ProportionalPatternRegex;
#endif

    private const string ProportionalPatternText = @"^\s*proportional-column-width\(\s*([\d.]+)\s*\)\s*$";

    // The rows of a header, body or footer, their cells placed in columns; a cell spanning rows keeps its columns from
    // the cells of the rows under it.
    private IEnumerable<FoRow> Rows(FoElement group)
    {
        var busy = new List<int>(); // per column, how many rows from this one a cell above still spans
        foreach (FoElement element in group.Elements)
        {
            if (element.Name != "table-row")
            {
                throw new FoException($"fo:{element.Name} directly in a table-body is not formatted yet: use fo:table-row (at {element.Path}).");
            }

            var row = new FoRow(element, group);
            int next = 0;
            foreach (FoElement cell in element.ElementsNamed("table-cell"))
            {
                // The next column no cell from a row above still spans (7.29.14), unless the cell says which.
                while (Busy(busy, next))
                {
                    next++;
                }

                int column = int.TryParse(cell.Get("column-number"), out int number) && number > 0 ? number - 1 : next;
                int span = int.TryParse(cell.Get("number-columns-spanned"), out int s) && s > 0 ? s : 1;
                int rows = int.TryParse(cell.Get("number-rows-spanned"), out int r) && r > 0 ? r : 1;
                if (_state.Building)
                {
                    FoContent.Cell(cell, _state); // for its errors and warnings
                }

                var placed = new FoCell(cell, column, span, _state) { RowSpan = rows };
                (rows > 1 ? row.Spans : row.Cells).Add(placed);
                for (int c = column; c < column + span; c++)
                {
                    while (busy.Count <= c)
                    {
                        busy.Add(0);
                    }

                    busy[c] = Math.Max(busy[c], rows);
                }

                next = column + span;
            }

            for (int c = 0; c < busy.Count; c++)
            {
                busy[c] = Math.Max(0, busy[c] - 1); // a row of each span spent
            }

            yield return row;
        }
    }

    private static bool Busy(List<int> busy, int column) => column < busy.Count && busy[column] > 0;

    // Resolves every cell's borders against its neighbors, its row, its row group and the table (the collapsing model).
    private void Collapse(List<FoRow> rows)
    {
        FoSides table = FoSides.Of(_table);

        // Which cell covers each row and column: a cell spanning rows covers them all.
        var grid = new Dictionary<(int Row, int Column), FoCell>();
        for (int r = 0; r < rows.Count; r++)
        {
            foreach (FoCell cell in rows[r].Cells.Concat(rows[r].Spans))
            {
                for (int dr = 0; dr < cell.RowSpan && r + dr < rows.Count; dr++)
                {
                    for (int c = cell.Column; c < cell.Column + cell.Span; c++)
                    {
                        grid[(r + dr, c)] = cell;
                    }
                }
            }
        }

        for (int r = 0; r < rows.Count; r++)
        {
            FoRow row = rows[r];
            foreach (FoCell cell in row.Cells.Concat(row.Spans))
            {
                int end = Math.Min(r + cell.RowSpan - 1, rows.Count - 1);
                FoRow? above = r > 0 ? rows[r - 1] : null, below = end + 1 < rows.Count ? rows[end + 1] : null;
                bool groupStart = above is null || above.Group != row.Group, groupEnd = below is null || below.Group != rows[end].Group;
                FoCell? up = grid.GetValueOrDefault((r - 1, cell.Column));
                FoCell? down = grid.GetValueOrDefault((end + 1, cell.Column));
                FoCell? leftCell = grid.GetValueOrDefault((r, cell.Column - 1));
                FoCell? rightCell = grid.GetValueOrDefault((r, cell.Column + cell.Span));
                bool first = cell.Column == 0, lastColumn = cell.Column + cell.Span == _columns.Count;

                var top = new List<FoBorderSide>();
                if (up is not null)
                {
                    top.AddRange([FoSides.Of(up.Element).Bottom, FoSides.Of(above!.Element).Bottom]);
                }

                top.AddRange([FoSides.Of(cell.Element).Top, FoSides.Of(row.Element).Top]);
                if (groupStart)
                {
                    top.Add(FoSides.Of(row.Group).Top);
                }

                if (above is null)
                {
                    top.Add(table.Top);
                }

                var bottom = new List<FoBorderSide> { FoSides.Of(cell.Element).Bottom, FoSides.Of(row.Element).Bottom };
                if (down is not null)
                {
                    bottom.AddRange([FoSides.Of(down.Element).Top, FoSides.Of(below!.Element).Top]);
                }

                if (groupEnd)
                {
                    bottom.Add(FoSides.Of(row.Group).Bottom);
                }

                if (below is null)
                {
                    bottom.Add(table.Bottom);
                }

                var leftSides = new List<FoBorderSide>();
                if (leftCell is not null)
                {
                    leftSides.Add(FoSides.Of(leftCell.Element).Right);
                }

                leftSides.Add(FoSides.Of(cell.Element).Left);
                if (first)
                {
                    leftSides.AddRange([FoSides.Of(row.Element).Left, FoSides.Of(row.Group).Left, table.Left]);
                }

                var rightSides = new List<FoBorderSide> { FoSides.Of(cell.Element).Right };
                if (rightCell is not null)
                {
                    rightSides.Add(FoSides.Of(rightCell.Element).Left);
                }

                if (lastColumn)
                {
                    rightSides.AddRange([FoSides.Of(row.Element).Right, FoSides.Of(row.Group).Right, table.Right]);
                }

                FoBorderSide ownTop = Winner([FoSides.Of(cell.Element).Top, FoSides.Of(row.Element).Top]);
                cell.Borders = _state.Share(new FoCellBorders(Winner(top), ownTop, Winner(rightSides), Winner(bottom), Winner(leftSides)));
            }
        }
    }

    // The border that wins where several meet (CSS 2.1, 17.6.2.1): hidden, then the widest, then the style that ranks
    // highest, then the first given.
    internal static FoBorderSide Winner(IReadOnlyList<FoBorderSide> sides)
    {
        if (sides.Any(s => s.Style == "hidden"))
        {
            return new FoBorderSide(0, "hidden", Color.Black);
        }

        FoBorderSide best = new(0, "none", Color.Black);
        foreach (FoBorderSide side in sides.Where(s => s.Width > 0))
        {
            if (side.Width > best.Width + Tolerance || (Math.Abs(side.Width - best.Width) <= Tolerance && Rank(side.Style) > Rank(best.Style)))
            {
                best = side;
            }
        }

        return best;
    }

    private static int Rank(string style) => style switch
    {
        "double" => 8,
        "solid" => 7,
        "dashed" => 6,
        "dotted" => 5,
        "ridge" => 4,
        "outset" => 3,
        "groove" => 2,
        "inset" => 1,
        _ => 0,
    };
}

/// <summary>A table row: its cells, and what the row itself asks for.</summary>
internal sealed class FoRow(FoElement element, FoElement group)
{
    public FoElement Element { get; } = element;

    /// <summary>The table-header or table-body the row is in.</summary>
    public FoElement Group { get; } = group;

    public List<FoCell> Cells { get; } = [];

    /// <summary>The cells starting in this row that span more rows (number-rows-spanned), laid out over them.</summary>
    public List<FoCell> Spans { get; } = [];

    public Color? Background { get; } = element.Color("background-color");

    public double MinHeight { get; } = element.Points("height");

    public bool KeepWithNext { get; } = FoContent.Keeps(element, "keep-with-next");

    public bool KeepWithPrevious { get; } = FoContent.Keeps(element, "keep-with-previous");

    public bool KeepTogether { get; } = FoContent.Keeps(element, "keep-together");

    /// <summary>Whether part of the row is drawn: then its cells' minimum height is spent.</summary>
    public bool Started { get; set; }
}

/// <summary>A cell's padding, background, height (at least) and display-align, shared by the cells that have the same.</summary>
internal sealed record FoCellStyle(double PaddingTop, double PaddingRight, double PaddingBottom, double PaddingLeft, Color? Background, double MinHeight, string DisplayAlign)
{
    public static FoCellStyle Of(FoElement element) => element.Style.Cell(element);

    internal static FoCellStyle Compute(FoElement element) => new(
        element.Points("padding-top"), element.Points("padding-right"), element.Points("padding-bottom"), element.Points("padding-left"),
        element.Color("background-color"), element.Points("height"), element.Get("display-align"));
}

/// <summary>A cell's borders once resolved, shared by the cells that have the same; <c>OwnTop</c> is the cell's and its row's alone.</summary>
internal sealed record FoCellBorders(FoBorderSide Top, FoBorderSide OwnTop, FoBorderSide Right, FoBorderSide Bottom, FoBorderSide Left);

/// <summary>A table cell: where it is, its content, padding and background, and its borders once resolved.</summary>
internal sealed class FoCell(FoElement element, int column, int span, FoState state)
{
    private readonly FoCellStyle _style = FoCellStyle.Of(element);

    public FoElement Element { get; } = element;

    public int Column { get; } = column;

    public int Span { get; } = span;

    /// <summary>How many rows it spans (number-rows-spanned), 1 for most.</summary>
    public int RowSpan { get; init; } = 1;

    /// <summary>For a cell spanning rows of the body: the indexes of its first and last body rows.</summary>
    public int FirstRow { get; set; }

    public int LastRow { get; set; }

    /// <summary>
    /// Its content, built when the layout first asks for it, as only the cells on a page being laid out need it
    /// (<see cref="Release"/>).
    /// </summary>
    public LayoutElement Content => Built ??= FoContent.Cell(Element, state);

    /// <summary>Its content if it is built now.</summary>
    public LayoutElement? Built { get; private set; }

    /// <summary>Whether the content stays once drawn: its table measures it again on later pages (a page number in it).</summary>
    public bool Kept { get; set; }

    /// <summary>Gives up the content, which is built again when asked for, with nothing drawn.</summary>
    public void Release()
    {
        if (!Kept)
        {
            (Built, PageGiven) = (null, 0);
        }
    }

    /// <summary>Which of its table's pages the content was last told of (FoTable.Content).</summary>
    public int PageGiven { get; set; }

    public double PaddingTop => _style.PaddingTop;

    public double PaddingRight => _style.PaddingRight;

    public double PaddingBottom => _style.PaddingBottom;

    public double PaddingLeft => _style.PaddingLeft;

    public Color? Background => _style.Background;

    /// <summary>The height its content gets at least (height is the content rectangle's).</summary>
    public double MinHeight => _style.MinHeight;

    public string DisplayAlign => _style.DisplayAlign;

    /// <summary>Its borders, which its table resolves once its cells are placed.</summary>
    public FoCellBorders Borders { get; set; } = null!;

    public FoBorderSide Top => Borders.Top;

    /// <summary>The top border of the cell and its row alone: what it has at the top of a part after a break.</summary>
    public FoBorderSide OwnTop => Borders.OwnTop;

    public FoBorderSide Right => Borders.Right;

    public FoBorderSide Bottom => Borders.Bottom;

    public FoBorderSide Left => Borders.Left;

    /// <summary>Whether its borders are its own (border-collapse="separate"), not halves of borders it shares.</summary>
    public bool Separate { get; set; }

    /// <summary>With separate borders, the border-separation across and down: half of each either side of the cell.</summary>
    public double GapH { get; set; }

    public double GapV { get; set; }

    /// <summary>Its top border's part above its padding: all of it, separate; half, collapsed.</summary>
    public double TopBorder => Top.Width / (Separate ? 1 : 2);

    /// <summary>Above its padding: half the separation and its top border's part.</summary>
    public double TopInset => (GapV / 2) + TopBorder;

    /// <summary>Left of its padding: half the separation and its left border's part.</summary>
    public double LeftInset => (GapH / 2) + (Left.Width / (Separate ? 1 : 2));

    /// <summary>Its borders (its halves of them, collapsed), padding and separation above and below its content.</summary>
    public double Vertical => GapV + TopBorder + PaddingTop + PaddingBottom + (Bottom.Width / (Separate ? 1 : 2));

    /// <summary>Its borders (its halves of them, collapsed), padding and separation either side of its content.</summary>
    public double Horizontal => GapH + (Left.Width / (Separate ? 1 : 2)) + PaddingLeft + PaddingRight + (Right.Width / (Separate ? 1 : 2));
}
