namespace PdfOmnibus.Fo;

/// <summary>
/// Column widths from content, for table-layout="auto" (XSL 1.1, 7.28.16; CSS 2.1, 17.5.2.2): as CSS Tables 3 shares
/// them and WeasyPrint does, each column's min- and max-content widths from its cells, the table as wide as it says or
/// as its columns want (within its container's width), and what is left over or missing shared out.
/// </summary>
/// <remarks>
/// <para><b>Columns:</b> a column's min-content width is its widest cell's widest word, its max-content width its
/// widest cell unwrapped, each with the cell's borders and padding. A width on the column, or on a cell in it, makes it
/// constrained: its max-content width is that width (or its min-content width, if larger). A percentage is of the
/// table's width. A cell spanning columns gives them what they lack of it, as their max-content widths share it.</para>
/// <para><b>Sharing:</b> narrower than the columns want, each column gets its min-content width and the room left goes
/// first to percentages, then to constrained columns, then to the rest, as their wants share it; wider, each column gets
/// what it wants and the rest goes to the unconstrained ones, as their max-content widths share it.</para>
/// </remarks>
internal sealed partial class FoTable
{
    // Whether the columns are sized from their content: table-layout="auto" said, as the HTML package says it.
    private bool Automatic => _table.IsSpecified("table-layout") && _table.Get("table-layout") == "auto";

    // The columns' wants from the cells that keep their widths, once a table: what is measured afresh on each call.
    private AutoColumns? _auto;

    // The slots' widths for the table-layout="auto": each column's width, with the separation (separate borders).
    private double[] AutoWidths(double available)
    {
        int n = _columns.Count;
        if (n == 0)
        {
            return [];
        }

        // Single cells first, then the cells spanning columns, which give what their columns lack. Single cells only
        // raise their column's wants, so those of the cells that keep their widths are taken once; a cell showing a page
        // number or a marker is measured again for each page, and the spanning cells go on top in order, as they did.
        _auto ??= AutoColumns.Of(this);
        double[] min = [.. _auto.Min], max = [.. _auto.Max], percent = [.. _auto.Percent], given = [.. _auto.Given];
        bool[] constrained = [.. _auto.Constrained];
        foreach (FoCell cell in _auto.Changing)
        {
            Want(cell, Widths(cell), min, max, percent, constrained, given);
        }

        foreach ((FoCell cell, CellWidths? kept) in _auto.Spanning)
        {
            (double cellMin, double cellMax) = kept ?? Widths(cell);
            int[] spanned = [.. Enumerable.Range(cell.Column, Math.Min(cell.Span, n - cell.Column))];
            double between = (spanned.Length - 1) * _gapH;
            Share(min, spanned, cellMin - between - spanned.Sum(c => min[c]), max);
            Share(max, spanned, cellMax - between - spanned.Sum(c => max[c]), max);
        }

        for (int c = 0; c < n; c++)
        {
            max[c] = constrained[c] ? Math.Max(min[c], given[c]) : Math.Max(max[c], min[c]);
        }

        // The table's width: what it says, at least what its columns need; else what they want, within the room.
        double spacing = n * _gapH, insets = _separate ? _box.Left.Width + _box.Right.Width + _box.PaddingLeft + _box.PaddingRight + _gapH : 0;
        double least = min.Sum() + spacing, most = max.Sum() + spacing;
        double slots = _table.Length("width") is { } tableWidth
            ? Math.Max(tableWidth.Resolve(available + insets) - insets, least)
            : available <= least ? least : Math.Min(available, most);
        double assignable = slots - spacing;

        double[] widths = Distribute(assignable, min, max, percent, constrained);
        return [.. widths.Select(width => width + _gapH)];
    }

    // A cell's min- and max-content widths with its borders and padding; a width on it (not a percentage) is its max.
    private static CellWidths Widths(FoCell cell)
    {
        double extra = cell.Horizontal - cell.GapH; // its borders and padding
        double cellMin = (FoIntrinsic.MinOf(cell.Content) ?? 0) + extra;
        double cellMax = Math.Max(cellMin, (FoIntrinsic.Of(cell.Content) ?? 0) + extra);
        return cell.Element.Length("width") is { IsPercent: false } width ? new(cellMin, Math.Max(cellMin, width.Value + extra)) : new(cellMin, cellMax);
    }

    // What a single cell asks of its column: its widths, its percentage, or its width as the column's given one.
    private static void Want(FoCell cell, CellWidths widths, double[] min, double[] max, double[] percent, bool[] constrained, double[] given)
    {
        int c = cell.Column;
        min[c] = Math.Max(min[c], widths.Min);
        max[c] = Math.Max(max[c], widths.Max);
        switch (cell.Element.Length("width"))
        {
            case { IsPercent: true } share:
                percent[c] = Math.Max(percent[c], share.Value);
                break;
            case { }:
                constrained[c] = true;
                given[c] = Math.Max(given[c], widths.Max);
                break;
        }
    }

    // Whether a cell's content can be wider or narrower on another page: a page number, a citation or a marker in it.
    private static bool Changes(FoElement element) =>
        element.Elements.Any(e => e.Name is "page-number" or "page-number-citation" or "retrieve-marker" || Changes(e));

    private readonly record struct CellWidths(double Min, double Max);

    // The columns' wants from the columns and from the single cells that keep their widths; the single cells measured on
    // each call; the spanning cells in order, with their widths when they keep them (measuring every cell
    // again on every page made a long table's layout grow with the square of its rows).
    private sealed class AutoColumns
    {
        public required double[] Min { get; init; }

        public required double[] Max { get; init; }

        public required double[] Percent { get; init; }

        public required bool[] Constrained { get; init; }

        public required double[] Given { get; init; }

        public required List<FoCell> Changing { get; init; }

        public required List<(FoCell Cell, CellWidths? Kept)> Spanning { get; init; }

        public static AutoColumns Of(FoTable table)
        {
            int n = table._columns.Count;
            var auto = new AutoColumns { Min = new double[n], Max = new double[n], Percent = new double[n], Constrained = new bool[n], Given = new double[n], Changing = [], Spanning = [] };
            for (int c = 0; c < n; c++)
            {
                switch (table._columns[c].Length)
                {
                    case { IsPercent: true } share:
                        auto.Percent[c] = share.Value;
                        break;
                    case { } length:
                        (auto.Constrained[c], auto.Given[c]) = (true, length.Value);
                        break;
                }
            }

            foreach (FoCell cell in table._header.Concat(table._body).Concat(table._footer).SelectMany(row => row.Cells.Concat(row.Spans)))
            {
                bool changes = Changes(cell.Element);
                cell.Kept |= changes;
                bool built = cell.Built is not null;
                if (cell.Span > 1)
                {
                    auto.Spanning.Add((cell, changes ? null : Widths(cell)));
                }
                else if (changes)
                {
                    auto.Changing.Add(cell);
                }
                else
                {
                    Want(cell, Widths(cell), auto.Min, auto.Max, auto.Percent, auto.Constrained, auto.Given);
                }

                if (!built)
                {
                    cell.Release(); // built only to be measured: the layout hasn't reached it
                }
            }

            return auto;
        }
    }

    // What spanned columns lack of a cell's width, shared as their max-content widths share it (equally when they have none).
    private static void Share(double[] widths, int[] columns, double lacking, double[] by)
    {
        if (lacking <= 0)
        {
            return;
        }

        double total = columns.Sum(c => by[c]);
        foreach (int c in columns)
        {
            widths[c] += total > 0 ? lacking * by[c] / total : lacking / columns.Length;
        }
    }

    // The width distribution of CSS Tables 3 (3.9.3), as WeasyPrint has it: below the columns' wants, between the guesses
    // around the room; above them, the excess to the columns in order of the groups that take it.
    private static double[] Distribute(double assignable, double[] min, double[] max, double[] percent, bool[] constrained)
    {
        int n = min.Length;
        double[] minGuess = [.. min];
        double[] percentGuess = [.. min];
        double[] specifiedGuess = [.. min];
        double[] maxGuess = [.. max];
        for (int c = 0; c < n; c++)
        {
            if (percent[c] > 0)
            {
                percentGuess[c] = Math.Max(percent[c] / 100 * assignable, min[c]);
                specifiedGuess[c] = percentGuess[c];
                maxGuess[c] = percentGuess[c];
            }
            else if (constrained[c])
            {
                specifiedGuess[c] = max[c];
            }
        }

        double[][] guesses = [minGuess, percentGuess, specifiedGuess, maxGuess];
        if (assignable * (1 + 1e-9) < maxGuess.Sum())
        {
            double[] lower = guesses.Last(g => g.Sum() <= assignable * (1 + 1e-9) || g == minGuess);
            double[] upper = guesses.First(g => g.Sum() >= assignable * (1 - 1e-9));
            if (lower == upper)
            {
                return upper;
            }

            double added = Enumerable.Range(0, n).Sum(c => upper[c] - lower[c]);
            double ratio = added > 0 ? (assignable - lower.Sum()) / added : 0;
            return [.. Enumerable.Range(0, n).Select(c => lower[c] + ((upper[c] - lower[c]) * ratio))];
        }

        double[] widths = maxGuess;
        double excess = assignable - widths.Sum();
        int[] Group(Func<int, bool> takes) => [.. Enumerable.Range(0, n).Where(takes)];
        int[] group;
        if ((group = Group(c => !constrained[c] && percent[c] == 0 && max[c] > 0)).Length > 0)
        {
            double total = group.Sum(c => max[c]);
            foreach (int c in group)
            {
                widths[c] += excess * max[c] / total;
            }
        }
        else if ((group = Group(c => !constrained[c] && percent[c] == 0)).Length > 0)
        {
            foreach (int c in group)
            {
                widths[c] += excess / group.Length;
            }
        }
        else if ((group = Group(c => constrained[c] && percent[c] == 0 && max[c] > 0)).Length > 0)
        {
            double total = group.Sum(c => max[c]);
            foreach (int c in group)
            {
                widths[c] += excess * max[c] / total;
            }
        }
        else if ((group = Group(c => percent[c] > 0 && max[c] > 0)).Length > 0)
        {
            double total = group.Sum(c => percent[c]);
            foreach (int c in group)
            {
                widths[c] += excess * percent[c] / total;
            }
        }
        else
        {
            foreach (int c in Enumerable.Range(0, n))
            {
                widths[c] += excess / n;
            }
        }

        return widths;
    }
}
