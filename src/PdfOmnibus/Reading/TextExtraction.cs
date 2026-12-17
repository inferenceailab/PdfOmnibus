using System.Text;

namespace PdfOmnibus.Reading;

/// <summary>A word on a page: its letters, and the upright rectangle around them.</summary>
public sealed record Word(string Text, double Left, double Bottom, double Right, double Top, IReadOnlyList<Letter> Letters);

/// <summary>
/// Letters to words, lines and a reading order: what <see cref="PdfPage.ExtractText"/> and <see cref="PdfPage.GetWords"/> do.
/// </summary>
/// <remarks>
/// <para>The order letters are drawn in is rarely the order a person reads them in, so the page is laid out again
/// from positions alone, in three steps:</para>
/// <list type="number">
/// <item><b>Runs:</b> letters in content order go on along a baseline; a space, or a gap of more than 0.15 em, starts a
/// new word; a gap of more than an em, as between columns or table cells, a new run.</item>
/// <item><b>Segments:</b> runs on one baseline that touch are joined, whatever order they were drawn in.</item>
/// <item><b>Order (recursive XY-cut):</b> the segments are split at the widest empty gap, recursively. A vertical
/// gap is taken as a gutter between columns, which read one after the other, when it is wider than any horizontal
/// gap and each side holds at least three lines; otherwise the page is split into rows, top to bottom. Table cells
/// thus read row by row, and text columns column by column.</item>
/// </list>
/// <para>Text that isn't upright is measured along its own baseline. This is a simple reading order: tagged files
/// tell the real one through their structure, which this doesn't read yet.</para>
/// </remarks>
internal static class TextExtraction
{
    private const double WordGap = 0.15;   // ems between letters that make a new word
    private const double RunGap = 1.0;     // ems between letters that make a new run
    private const double SameLine = 0.3;   // ems between baselines of one line
    private const int ColumnLines = 3;     // lines each side of a gutter needs for the sides to be columns

    /// <summary>The page's words in reading order, line by line.</summary>
    public static List<List<Word>> Lines(IReadOnlyList<Letter> letters)
    {
        List<Segment> ordered = Order(Segments(Runs(letters)));
        var lines = new List<List<Word>>();
        Segment? previous = null;
        foreach (Segment segment in ordered)
        {
            // A segment on the same baseline as the one before, to its right, continues the line (table cells).
            if (previous is not null && SameBaseline(previous, segment) && segment.U >= previous.UEnd)
            {
                lines[^1].AddRange(segment.Words);
            }
            else
            {
                lines.Add([.. segment.Words]);
            }

            previous = segment;
        }

        return lines;
    }

    /// <summary>The text in reading order: words joined by spaces, lines by line breaks.</summary>
    public static string Text(IReadOnlyList<Letter> letters)
    {
        var text = new StringBuilder();
        foreach (List<Word> line in Lines(letters))
        {
            text.AppendJoin(' ', line.Select(word => word.Text)).Append('\n');
        }

        return text.ToString();
    }

    // Step 1: letters in content order, chained along their baseline into runs of words.
    private static List<Segment> Runs(IReadOnlyList<Letter> letters)
    {
        var runs = new List<Segment>();
        Segment? run = null;
        List<Letter>? word = null;
        bool spaced = false;
        Positioned? last = null;
        foreach (Letter letter in letters)
        {
            if (letter.Text.Length == 0)
            {
                continue; // a glyph that stands for no text
            }

            if (string.IsNullOrWhiteSpace(letter.Text))
            {
                spaced = true;
                continue;
            }

            var current = new Positioned(letter);
            double em = Math.Max(letter.FontSize, 0.01);
            bool continues = last is { } previous && run is not null
                && Math.Abs(previous.Letter.Angle - letter.Angle) < 1
                && Math.Abs(current.V - previous.V) <= SameLine * Math.Max(em, previous.Letter.FontSize)
                && current.U >= previous.UEnd - (0.5 * em)
                && current.U - previous.UEnd <= RunGap * em;
            if (!continues)
            {
                run = new Segment(letter.Angle, current.V);
                runs.Add(run);
                word = null;
            }

            if (word is null || spaced || current.U - last!.Value.UEnd > WordGap * em)
            {
                word = [];
                run!.Pending.Add(word);
            }

            word.Add(letter);
            run!.Extend(current, letter);
            spaced = false;
            last = current;
        }

        foreach (Segment segment in runs)
        {
            segment.Seal();
        }

        return runs;
    }

    // Step 2: runs on one baseline, close enough to touch, joined in the order they sit.
    private static List<Segment> Segments(List<Segment> runs)
    {
        var segments = new List<Segment>();
        foreach (Segment run in runs.OrderBy(r => Math.Round(r.Angle)).ThenByDescending(r => r.V).ThenBy(r => r.U))
        {
            Segment? into = segments.LastOrDefault(s => SameBaseline(s, run) && run.U >= s.U && run.U - s.UEnd <= RunGap * Math.Max(s.Size, run.Size));
            if (into is null)
            {
                segments.Add(run);
            }
            else
            {
                into.Absorb(run);
            }
        }

        return segments;
    }

    private static bool SameBaseline(Segment a, Segment b) =>
        Math.Abs(a.Angle - b.Angle) < 1 && Math.Abs(a.V - b.V) <= SameLine * Math.Max(a.Size, b.Size);

    // Step 3: recursive XY-cut over the segments' upright rectangles.
    private static List<Segment> Order(List<Segment> segments)
    {
        if (segments.Count <= 1)
        {
            return segments;
        }

        double em = segments.Select(s => s.Size).Order().ElementAt(segments.Count / 2);
        var columns = Cut(segments, s => s.Left, s => s.Right, minimumGap: 0.5 * em);
        var rows = Cut(segments, s => -s.Top, s => -s.Bottom, minimumGap: 0);
        if (columns is { } c && c.First.Count >= ColumnLines && c.Second.Count >= ColumnLines && (rows is null || c.Gap > rows.Value.Gap))
        {
            return [.. Order(c.First), .. Order(c.Second)];
        }

        if (rows is { } r)
        {
            return [.. Order(r.First), .. Order(r.Second)];
        }

        // Nothing to cut: lines overlap, as the cells of a tight table do. Top to bottom, then left to right.
        return [.. segments.OrderByDescending(s => s.V).ThenBy(s => s.U)];
    }

    // The items split in two at the widest empty stretch of an axis (wider than minimumGap); null if there's none.
    // Splitting at the widest stretch first keeps aligned lines of two columns from being cut into rows.
    private static (List<Segment> First, List<Segment> Second, double Gap)? Cut(List<Segment> segments, Func<Segment, double> start, Func<Segment, double> end, double minimumGap)
    {
        List<Segment> sorted = [.. segments.OrderBy(start)];
        double widest = minimumGap, reach = double.NegativeInfinity;
        int at = -1;
        for (int i = 0; i < sorted.Count; i++)
        {
            double gap = start(sorted[i]) - reach;
            if (i > 0 && gap > widest)
            {
                (widest, at) = (gap, i);
            }

            reach = Math.Max(reach, end(sorted[i]));
        }

        return at < 0 ? null : (sorted[..at], sorted[at..], widest);
    }

    // A letter measured along its baseline: U along it, V across it.
    private readonly record struct Positioned(Letter Letter, double U, double V, double UEnd)
    {
        public Positioned(Letter letter)
            : this(letter, 0, 0, 0)
        {
            double angle = letter.Angle * Math.PI / 180, cos = Math.Cos(angle), sin = Math.Sin(angle);
            U = (letter.X * cos) + (letter.Y * sin);
            V = (-letter.X * sin) + (letter.Y * cos);
            UEnd = U + letter.Width;
        }
    }

    // Words on one baseline, with where they reach along it and the upright rectangle around them.
    private sealed class Segment(double angle, double v)
    {
        public double Angle { get; } = angle;

        public double V { get; } = v;

        public double U { get; private set; } = double.PositiveInfinity;

        public double UEnd { get; private set; } = double.NegativeInfinity;

        public double Size { get; private set; }

        public double Left { get; private set; } = double.PositiveInfinity;

        public double Right { get; private set; } = double.NegativeInfinity;

        public double Bottom { get; private set; } = double.PositiveInfinity;

        public double Top { get; private set; } = double.NegativeInfinity;

        public List<List<Letter>> Pending { get; } = [];

        public List<Word> Words { get; } = [];

        public void Extend(Positioned position, Letter letter)
        {
            (U, UEnd, Size) = (Math.Min(U, position.U), Math.Max(UEnd, position.UEnd), Math.Max(Size, letter.FontSize));
            (Left, Right) = (Math.Min(Left, letter.Box.Left), Math.Max(Right, letter.Box.Right));
            (Bottom, Top) = (Math.Min(Bottom, letter.Box.Bottom), Math.Max(Top, letter.Box.Top));
        }

        public void Seal() => Words.AddRange(Pending.Where(word => word.Count > 0).Select(word => new Word(string.Concat(word.Select(l => l.Text)),
            word.Min(l => l.Box.Left), word.Min(l => l.Box.Bottom), word.Max(l => l.Box.Right), word.Max(l => l.Box.Top), word)));

        public void Absorb(Segment other)
        {
            Words.AddRange(other.Words);
            (U, UEnd, Size) = (Math.Min(U, other.U), Math.Max(UEnd, other.UEnd), Math.Max(Size, other.Size));
            (Left, Right, Bottom, Top) = (Math.Min(Left, other.Left), Math.Max(Right, other.Right), Math.Min(Bottom, other.Bottom), Math.Max(Top, other.Top));
        }
    }
}
