using PdfOmnibus.Content;

namespace PdfOmnibus.Layout;

/// <summary>A cell of a <see cref="Table"/>: its content, how many columns and rows it spans, and its background.</summary>
/// <param name="Content">What the cell shows, inside the table's <see cref="Table.CellPadding"/>.</param>
public sealed record TableCell(LayoutElement Content)
{
    /// <summary>How many columns the cell takes. Default 1.</summary>
    public int ColumnSpan { get; init; } = 1;

    /// <summary>How many rows the cell takes. Default 1.</summary>
    public int RowSpan { get; init; } = 1;

    /// <summary>A color filling the whole cell, its padding included. Default none.</summary>
    public Color? Background { get; init; }

    /// <summary>Where the content sits in a cell taller than it. Default the top.</summary>
    public VerticalAlignment VerticalAlignment { get; init; } = VerticalAlignment.Top;
}

/// <summary>
/// Cells in rows and columns. Cells are added in reading order and take the next free place, around cells spanning
/// rows from above. Header rows (<see cref="AddHeader(TableCell)"/>) are drawn again at the top of every page the table
/// goes on to.
/// </summary>
/// <remarks>
/// <para><b>Columns</b> are sized as a <see cref="Row"/>'s items are: <see cref="RowWidth.Constant"/>,
/// <see cref="RowWidth.Auto"/> (the widest of the column's cells that span only it, measured before anything is
/// drawn) or <see cref="RowWidth.Relative"/> (a share of what is left).</para>
/// <para><b>Rows</b> are as tall as their tallest cell; a cell spanning rows that needs more makes the last of them
/// taller. Rows tied together by a cell spanning them stay on one page.</para>
/// <para><b>Pages:</b> a row that doesn't fit goes to the next page, after the header. A row with a cell that fits in
/// part (a long text) is split instead: each cell draws what fits, the rest goes on the next page. Wrap a cell's
/// content in an element that doesn't split to keep its row whole.</para>
/// </remarks>
public sealed class Table : LayoutElement
{
    private readonly RowWidth[] _columns;
    private readonly Grid _header, _body;
    private int _nextBand; // the first band of body rows not yet drawn in full
    private bool _started; // whether any body row is drawn
    private (double Available, double[] Widths)? _widths;
    private LayoutContext? _page; // the page being laid out, which each cell gets as the table reaches it
    private readonly HashSet<LayoutElement> _given = new(ReferenceEqualityComparer.Instance); // the cells given it

    /// <summary>A table with these columns, left to right.</summary>
    public Table(IEnumerable<RowWidth> columns)
    {
        _columns = [.. columns ?? throw new ArgumentNullException(nameof(columns))];
        if (_columns.Length == 0)
        {
            throw new ArgumentException("A table needs a column.", nameof(columns));
        }

        _header = new Grid(_columns.Length);
        _body = new Grid(_columns.Length);
    }

    /// <summary>How many columns the table has.</summary>
    public int ColumnCount => _columns.Length;

    /// <summary>The space between a cell's edges and its content, in points. Default 4.</summary>
    public double CellPadding { get; init; } = 4;

    /// <summary>The width of the lines drawn around every cell, in points. Default 0: no lines.</summary>
    public double BorderWidth { get; init; }

    /// <summary>The color of the lines around the cells. Default black.</summary>
    public Color BorderColor { get; init; } = Color.Black;

    /// <summary>Whether the header rows are drawn again on every page the table goes on to. Default true.</summary>
    public bool RepeatHeader { get; init; } = true;

    /// <summary>Adds a cell to the header rows.</summary>
    public Table AddHeader(TableCell cell)
    {
        _header.Add(Check(cell));
        return this;
    }

    /// <summary>Adds a header cell spanning one column and one row.</summary>
    public Table AddHeader(LayoutElement content) => AddHeader(new TableCell(content));

    /// <summary>Adds a cell, in the next free place.</summary>
    public Table Add(TableCell cell)
    {
        _body.Add(Check(cell));
        return this;
    }

    /// <summary>Adds a cell spanning one column and one row.</summary>
    public Table Add(LayoutElement content) => Add(new TableCell(content));

    /// <inheritdoc/>
    protected override IEnumerable<LayoutElement> Children => _header.Cells.Concat(_body.Cells).Select(placed => placed.Cell.Content);

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) => Plan(available, null);

    /// <summary>
    /// A page starts. Each cell gets it as the table reaches the cell, before it is measured: the header's on every
    /// page, the body's from where the table goes on. Telling every cell of a long table on every page made the work
    /// per page grow with the table.
    /// </summary>
    public override void BeginPage(LayoutContext context)
    {
        _page = context;
        _given.Clear();
    }

    // A cell's content, given the page first if it hasn't it yet.
    private LayoutElement Content(TableCell cell)
    {
        if (_page is { } page && _given.Add(cell.Content))
        {
            cell.Content.BeginPage(page);
        }

        return cell.Content;
    }

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available) => Plan(available, canvas);

    /// <inheritdoc/>
    public override void Reset()
    {
        base.Reset();
        _nextBand = 0;
        _started = false;
        _widths = null;
    }

    private TableCell Check(TableCell cell)
    {
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(cell.Content, nameof(cell));
        if (cell.ColumnSpan < 1 || cell.ColumnSpan > _columns.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(cell), $"A cell spans from 1 to {_columns.Length} columns, not {cell.ColumnSpan}.");
        }

        return cell.RowSpan >= 1 ? cell : throw new ArgumentOutOfRangeException(nameof(cell), $"A cell spans at least 1 row, not {cell.RowSpan}.");
    }

    // Measures (and with a canvas, draws) the header and as many bands of body rows as fit.
    private SpacePlan Plan(Size available, LayoutCanvas? canvas)
    {
        // A table without body rows shows its header rows once, as its body.
        Grid body = _body.Rows > 0 ? _body : _header;
        Grid? header = _body.Rows > 0 && _header.Rows > 0 && (RepeatHeader || !_started) ? _header : null;
        IReadOnlyList<(int First, int Last)> bands = body.Bands;
        if (_nextBand >= bands.Count)
        {
            return SpacePlan.Empty;
        }

        double[] widths = Widths(available);
        double used = 0;
        var headerLayouts = new List<Band>();
        foreach ((int First, int Last) rows in header?.Bands ?? [])
        {
            if (Lay(header!, rows, widths, available.Height - used) is not { Whole: true } band)
            {
                return SpacePlan.Wrap;
            }

            headerLayouts.Add(band);
            used += band.Height;
        }

        var bodyLayouts = new List<(int Index, Band Band)>();
        bool partial = false;
        for (int b = _nextBand; b < bands.Count; b++)
        {
            if (Lay(body, bands[b], widths, available.Height - used) is not { } band)
            {
                partial = true;
                break;
            }

            bodyLayouts.Add((b, band));
            used += band.Height;
            if (!band.Whole)
            {
                partial = true;
                break;
            }
        }

        if (bodyLayouts.Count == 0)
        {
            return SpacePlan.Wrap; // not a row fits: the table moves on, its header with it
        }

        if (canvas is not null)
        {
            double y = 0;
            foreach (Band band in headerLayouts)
            {
                DrawBand(canvas.Offset(0, y), band, widths);
                y += band.Height;
            }

            if (headerLayouts.Count > 0)
            {
                foreach (Placed placed in _header.Cells)
                {
                    placed.Cell.Content.Reset(); // drawn again on the next page
                }
            }

            foreach ((int index, Band band) in bodyLayouts)
            {
                DrawBand(canvas.Offset(0, y), band, widths);
                y += band.Height;
                if (band.Whole)
                {
                    _nextBand = index + 1;
                }
            }

            _started = true;
        }

        double width = widths.Sum();
        return partial ? SpacePlan.Partial(width, used) : SpacePlan.Full(width, used);
    }

    // Lays out a band of rows in the height left: whole, split (a single row with a cell that fits in part), or null
    // when it doesn't fit.
    private Band? Lay(Grid grid, (int First, int Last) rows, double[] widths, double height)
    {
        double padding = CellPadding;
        var cells = new List<(Placed Cell, SpacePlan Plan)>();
        foreach (Placed placed in grid.CellsIn(rows.First, rows.Last))
        {
            var space = new Size(Math.Max(0, Span(widths, placed) - (2 * padding)), Math.Max(0, height - (2 * padding)));
            cells.Add((placed, Content(placed.Cell).Measure(space)));
        }

        double Needs(SpacePlan plan) => (plan.Draws ? plan.Height : 0) + (2 * padding);

        var heights = new double[rows.Last - rows.First + 1];
        if (cells.All(cell => cell.Plan.Kind is SpacePlanKind.FullRender or SpacePlanKind.Empty))
        {
            foreach ((Placed cell, SpacePlan plan) in cells.Where(cell => cell.Cell.Cell.RowSpan == 1))
            {
                heights[cell.Row - rows.First] = Math.Max(heights[cell.Row - rows.First], Needs(plan));
            }

            foreach ((Placed cell, SpacePlan plan) in cells.Where(cell => cell.Cell.Cell.RowSpan > 1).OrderBy(cell => cell.Cell.Cell.RowSpan))
            {
                int first = cell.Row - rows.First, last = first + cell.Cell.RowSpan - 1;
                double missing = Needs(plan) - heights[first..(last + 1)].Sum();
                if (missing > 0)
                {
                    heights[last] += missing;
                }
            }

            if (heights.Sum() <= height + Tolerance)
            {
                return new Band(rows.First, true, heights, cells, height);
            }
        }

        if (heights.Length == 1 && cells.Any(cell => cell.Plan.Kind == SpacePlanKind.PartialRender))
        {
            heights[0] = cells.Where(cell => cell.Plan.Kind is SpacePlanKind.PartialRender or SpacePlanKind.FullRender).Max(cell => Needs(cell.Plan));
            return new Band(rows.First, false, heights, cells, height);
        }

        return null;
    }

    // Draws a band: the cells' backgrounds, their content, then the lines around them.
    private void DrawBand(LayoutCanvas canvas, Band band, double[] widths)
    {
        double padding = CellPadding;
        var tops = new double[band.Heights.Length];
        for (int r = 1; r < tops.Length; r++)
        {
            tops[r] = tops[r - 1] + band.Heights[r - 1];
        }

        var rectangles = band.Cells.Select(cell =>
        {
            int row = cell.Cell.Row - band.First;
            double x = widths.Take(cell.Cell.Column).Sum();
            double height = band.Heights[row..Math.Min(row + cell.Cell.Cell.RowSpan, band.Heights.Length)].Sum();
            return (cell.Cell, cell.Plan, X: x, Y: tops[row], Width: Span(widths, cell.Cell), Height: height);
        }).ToList();

        foreach (var cell in rectangles.Where(cell => cell.Cell.Cell.Background is not null))
        {
            canvas.Content?.SaveState().SetFillColor(cell.Cell.Cell.Background!.Value)
                .Rectangle(canvas.Left + cell.X, canvas.Top - cell.Y - cell.Height, cell.Width, cell.Height).Fill().RestoreState();
        }

        foreach (var cell in rectangles.Where(cell => cell.Plan.Draws))
        {
            // Whole, the content gets the cell's height and sits in it as the cell says; split, the height it was
            // measured in, so it draws the part it planned.
            double inner = band.Whole ? cell.Height - (2 * padding) : band.Available - (2 * padding);
            double free = band.Whole ? Math.Max(0, inner - cell.Plan.Height) : 0;
            double offset = cell.Cell.Cell.VerticalAlignment switch
            {
                VerticalAlignment.Middle => free / 2,
                VerticalAlignment.Bottom => free,
                _ => 0,
            };
            Content(cell.Cell.Cell).Draw(canvas.Offset(cell.X + padding, cell.Y + padding + offset), new Size(Math.Max(0, cell.Width - (2 * padding)), Math.Max(0, inner - offset)));
        }

        if (BorderWidth > 0 && canvas.Content is { } content)
        {
            content.SaveState().SetStrokeColor(BorderColor).SetLineWidth(BorderWidth);
            foreach (var cell in rectangles)
            {
                content.Rectangle(canvas.Left + cell.X, canvas.Top - cell.Y - cell.Height, cell.Width, cell.Height);
            }

            content.Stroke().RestoreState();
        }
    }

    // The columns' widths for this space, worked out once, before anything is drawn.
    private double[] Widths(Size available)
    {
        if (_widths is { } known && known.Available == available.Width)
        {
            return known.Widths;
        }

        var widths = new double[_columns.Length];
        double free = available.Width;
        for (int c = 0; c < _columns.Length; c++)
        {
            widths[c] = _columns[c] switch
            {
                RowWidth.ConstantWidth constant => constant.Points,
                RowWidth.AutoWidth => _header.Cells.Concat(_body.Cells).Where(placed => placed.Column == c && placed.Cell.ColumnSpan == 1)
                    .Select(placed => Content(placed.Cell).Measure(new Size(Math.Max(0, free - (2 * CellPadding)), Math.Max(0, available.Height - (2 * CellPadding)))))
                    .Select(plan => (plan.Draws ? plan.Width : 0) + (2 * CellPadding)).DefaultIfEmpty(0).Max(),
                _ => 0,
            };
        }

        double rest = Math.Max(0, free - widths.Sum());
        double weights = _columns.OfType<RowWidth.RelativeWidth>().Sum(relative => relative.Weight);
        for (int c = 0; c < _columns.Length; c++)
        {
            if (_columns[c] is RowWidth.RelativeWidth relative)
            {
                widths[c] = rest * relative.Weight / weights;
            }
        }

        _widths = (available.Width, widths);
        return widths;
    }

    private static double Span(double[] widths, Placed cell) => widths.Skip(cell.Column).Take(cell.Cell.ColumnSpan).Sum();

    private readonly record struct Placed(TableCell Cell, int Row, int Column);

    // A band of rows laid out: whether whole or split, the rows' heights, and each cell's plan.
    private sealed record Band(int First, bool Whole, double[] Heights, List<(Placed Cell, SpacePlan Plan)> Cells, double Available)
    {
        public double Height => Heights.Sum();
    }

    // Where the cells go: each in the next free place in reading order, around cells spanning rows from above.
    private sealed class Grid(int columns)
    {
        private readonly List<bool[]> _taken = [];
        private int _row, _column;
        private List<(int First, int Last)>? _bands;
        private List<int>? _rowStarts; // for each row, the index in Cells of its first cell, and the count at the end

        public List<Placed> Cells { get; } = [];

        // The cells starting in rows first to last, in the order they were added. Cells go in reading order, so a row's
        // cells follow each other: found from the row's start, not by looking at every cell of the table for each band.
        public IEnumerable<Placed> CellsIn(int first, int last)
        {
            List<int> starts = _rowStarts ??= RowStarts();
            int from = starts[Math.Min(first, Rows)], to = starts[Math.Min(last + 1, Rows)];
            for (int i = from; i < to; i++)
            {
                yield return Cells[i];
            }
        }

        private List<int> RowStarts()
        {
            var starts = new List<int>(Rows + 1);
            int i = 0;
            for (int row = 0; row <= Rows; row++)
            {
                while (i < Cells.Count && Cells[i].Row < row)
                {
                    i++;
                }

                starts.Add(i);
            }

            return starts;
        }

        public int Rows => _taken.Count;

        // Runs of rows that cells spanning rows tie together: each stays on one page.
        public IReadOnlyList<(int First, int Last)> Bands => _bands ??= FindBands();

        public void Add(TableCell cell)
        {
            while (_column + cell.ColumnSpan > columns || !Free(cell))
            {
                if (++_column + cell.ColumnSpan > columns)
                {
                    (_row, _column) = (_row + 1, 0);
                }
            }

            for (int r = _row; r < _row + cell.RowSpan; r++)
            {
                while (_taken.Count <= r)
                {
                    _taken.Add(new bool[columns]);
                }

                Array.Fill(_taken[r], true, _column, cell.ColumnSpan);
            }

            Cells.Add(new Placed(cell, _row, _column));
            _column += cell.ColumnSpan;
            _bands = null;
            _rowStarts = null;
        }

        private bool Free(TableCell cell)
        {
            for (int r = _row; r < Math.Min(_row + cell.RowSpan, _taken.Count); r++)
            {
                if (_taken[r].AsSpan(_column, cell.ColumnSpan).Contains(true))
                {
                    return false;
                }
            }

            return true;
        }

        private List<(int First, int Last)> FindBands()
        {
            var bands = new List<(int First, int Last)>();
            for (int first = 0; first < Rows;)
            {
                int last = first;
                for (bool grew = true; grew;)
                {
                    int reach = CellsIn(first, last).Select(cell => cell.Row + cell.Cell.RowSpan - 1).DefaultIfEmpty(last).Max();
                    grew = reach > last;
                    last = Math.Max(last, reach);
                }

                bands.Add((first, last));
                first = last + 1;
            }

            return bands;
        }
    }
}
