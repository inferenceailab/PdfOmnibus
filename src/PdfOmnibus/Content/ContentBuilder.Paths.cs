namespace PdfOmnibus.Content;

/// <summary>
/// Path construction, painting and clipping operators (ISO 32000-1, 8.5, Tables 59–61).
/// A path is built from segments and ended by exactly one painting operator:
/// <code>
/// 100 100 m             start at (100, 100)
/// 200 100 l             line to (200, 100)
/// 150 180 l             line to (150, 180)
/// h                     close: line back to (100, 100)
/// B                     fill and stroke
/// </code>
/// While a path is open, only path operators are allowed (8.2, Figure 9).
/// </summary>
public sealed partial class ContentBuilder
{
    // ---------------------------------------------------------------- Construction (8.5.2)

    /// <summary><c>m</c>: starts a new subpath at (x, y). Starts a path if none is open.</summary>
    public ContentBuilder MoveTo(double x, double y) =>
        Construct(nameof(MoveTo), Level.Page | Level.Path, "m", x, y);

    /// <summary><c>l</c>: straight line from the current point to (x, y).</summary>
    public ContentBuilder LineTo(double x, double y) =>
        Construct(nameof(LineTo), Level.Path, "l", x, y);

    /// <summary>
    /// <c>c</c>: cubic Bézier curve from the current point to (x3, y3), pulled toward the
    /// control points (x1, y1) and (x2, y2).
    /// </summary>
    public ContentBuilder CurveTo(double x1, double y1, double x2, double y2, double x3, double y3) =>
        Construct(nameof(CurveTo), Level.Path, "c", x1, y1, x2, y2, x3, y3);

    /// <summary><c>v</c>: like <see cref="CurveTo"/>, but the first control point is the current point.</summary>
    public ContentBuilder CurveToV(double x2, double y2, double x3, double y3) =>
        Construct(nameof(CurveToV), Level.Path, "v", x2, y2, x3, y3);

    /// <summary><c>y</c>: like <see cref="CurveTo"/>, but the second control point is the end point (x3, y3).</summary>
    public ContentBuilder CurveToY(double x1, double y1, double x3, double y3) =>
        Construct(nameof(CurveToY), Level.Path, "y", x1, y1, x3, y3);

    /// <summary>
    /// <c>h</c>: closes the current subpath with a straight line back to its start point.
    /// A segment added afterwards starts a new subpath.
    /// </summary>
    public ContentBuilder ClosePath() =>
        Construct(nameof(ClosePath), Level.Path, "h");

    /// <summary>
    /// <c>re</c>: adds a closed rectangle as its own subpath. (x, y) is a corner; negative width
    /// or height extend left or down. Starts a path if none is open.
    /// </summary>
    public ContentBuilder Rectangle(double x, double y, double width, double height)
    {
        RequireConstruction(nameof(Rectangle), Level.Page | Level.Path);
        WriteRectangle(x, y, width, height);
        return this;
    }

    // ---------------------------------------------------------------- Painting (8.5.3)

    /// <summary><c>S</c>: strokes the path with the current line style and stroke color.</summary>
    public ContentBuilder Stroke() => Paint(nameof(Stroke), "S");

    /// <summary><c>s</c>: closes the current subpath, then strokes.</summary>
    public ContentBuilder CloseAndStroke() => Paint(nameof(CloseAndStroke), "s");

    /// <summary><c>f</c> or <c>f*</c>: fills the path with the fill color. Open subpaths are closed implicitly.</summary>
    public ContentBuilder Fill(FillRule rule = FillRule.NonZero) =>
        Paint(nameof(Fill), Choose(rule, "f", "f*"));

    /// <summary><c>B</c> or <c>B*</c>: fills, then strokes the same path.</summary>
    public ContentBuilder FillAndStroke(FillRule rule = FillRule.NonZero) =>
        Paint(nameof(FillAndStroke), Choose(rule, "B", "B*"));

    /// <summary><c>b</c> or <c>b*</c>: closes the current subpath, fills, then strokes.</summary>
    public ContentBuilder CloseFillAndStroke(FillRule rule = FillRule.NonZero) =>
        Paint(nameof(CloseFillAndStroke), Choose(rule, "b", "b*"));

    /// <summary>
    /// <c>n</c>: ends the path without painting it. Used after <see cref="Clip"/>, when the path
    /// should only clip.
    /// </summary>
    public ContentBuilder EndPath() => Paint(nameof(EndPath), "n");

    // ---------------------------------------------------------------- Clipping (8.5.4)

    /// <summary>
    /// <c>W</c> or <c>W*</c>: after the next painting operator, nothing is drawn outside this path.
    /// It must come right before the painting operator, usually <see cref="EndPath"/>.
    /// The only way to undo clipping is <see cref="RestoreState"/>, so call <see cref="SaveState"/> first.
    /// </summary>
    public ContentBuilder Clip(FillRule rule = FillRule.NonZero)
    {
        Require(nameof(Clip), Level.Path);
        if (_clipPending)
        {
            throw new InvalidOperationException("Clip() was already called for this path. Paint it next, usually with EndPath().");
        }

        _clipPending = true;
        WriteOperator(Choose(rule, "W", "W*"));
        return this;
    }

    private ContentBuilder Construct(string operation, Level allowed, string op, params ReadOnlySpan<double> points)
    {
        RequireConstruction(operation, allowed);
        WritePoints(op, points);
        return this;
    }

    private void RequireConstruction(string operation, Level allowed)
    {
        Require(operation, allowed);
        if (_clipPending)
        {
            throw new InvalidOperationException(
                $"{operation}() can't follow Clip(): the clipping operator must come right before " +
                "the painting operator (ISO 32000-1, 8.5.4).");
        }

        _level = Level.Path;
    }

    private ContentBuilder Paint(string operation, string op)
    {
        Require(operation, Level.Path);
        _level = Level.Page;
        _clipPending = false;
        WriteOperator(op);
        return this;
    }

    private static string Choose(FillRule rule, string nonZero, string evenOdd) => rule switch
    {
        FillRule.NonZero => nonZero,
        FillRule.EvenOdd => evenOdd,
        _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "Unknown fill rule."),
    };
}
