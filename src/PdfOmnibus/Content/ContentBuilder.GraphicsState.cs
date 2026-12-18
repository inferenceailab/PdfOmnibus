namespace PdfOmnibus.Content;

/// <summary>Special graphics state operators: q, Q and cm (ISO 32000-1, 8.4.4, Table 57).</summary>
public sealed partial class ContentBuilder
{
    /// <summary>
    /// <c>q</c>: saves the graphics state on a stack (8.4.2). Until the matching
    /// <see cref="RestoreState"/>, you can change transforms, fonts and (later) colors
    /// without affecting anything drawn after it.
    /// </summary>
    public ContentBuilder SaveState()
    {
        Require(nameof(SaveState), Level.Page);
        if (_savedStates.Count == MaxStateDepth)
        {
            throw new InvalidOperationException(
                $"SaveState() is nested more than {MaxStateDepth} levels deep (ISO 32000-1, Annex C.2).");
        }

        _savedStates.Push(new SavedState(_state));
        WriteOperator("q");
        return this;
    }

    /// <summary><c>Q</c>: restores the graphics state saved by the matching <see cref="SaveState"/>.</summary>
    public ContentBuilder RestoreState()
    {
        Require(nameof(RestoreState), Level.Page);
        if (!_savedStates.TryPop(out SavedState saved))
        {
            throw new InvalidOperationException("RestoreState() without a matching SaveState().");
        }

        _state = saved.State;
        if (_buffer.Length == saved.End)
        {
            _buffer.SetLength(saved.Start); // nothing was drawn inside the clip
            return this;
        }

        WriteOperator("Q");
        return this;
    }

    /// <summary>
    /// <c>cm</c>: transforms the coordinate system with the matrix [a b c d e f] (8.3.4).
    /// A point (x, y) is drawn at (a·x + c·y + e, b·x + d·y + f).
    /// </summary>
    /// <remarks>
    /// Each transform applies inside the previous ones: Translate(100, 0) then Rotate(90)
    /// rotates around the point that was (100, 0). Wrap transforms in SaveState()/RestoreState()
    /// to undo them; there is no operator that resets the matrix.
    /// </remarks>
    public ContentBuilder Transform(double a, double b, double c, double d, double e, double f) =>
        WriteTransform(nameof(Transform), a, b, c, d, e, f);

    /// <summary>Moves the origin by (tx, ty): <c>1 0 0 1 tx ty cm</c> (8.3.3).</summary>
    public ContentBuilder Translate(double tx, double ty) => WriteTransform(nameof(Translate), 1, 0, 0, 1, tx, ty);

    /// <summary>Scales the axes: <c>sx 0 0 sy 0 0 cm</c> (8.3.3). Negative values mirror.</summary>
    public ContentBuilder Scale(double sx, double sy) => WriteTransform(nameof(Scale), sx, 0, 0, sy, 0, 0);

    /// <summary>
    /// Rotates the axes counterclockwise around the current origin:
    /// <c>cos θ  sin θ  −sin θ  cos θ  0 0 cm</c> (8.3.3).
    /// </summary>
    public ContentBuilder Rotate(double degrees)
    {
        double radians = degrees * Math.PI / 180;
        double cos = Math.Cos(radians);
        double sin = Math.Sin(radians);
        return WriteTransform(nameof(Rotate), cos, sin, -sin, cos, 0, 0);
    }

    private ContentBuilder WriteTransform(string operation, double a, double b, double c, double d, double e, double f)
    {
        Require(operation, Level.Page);
        WriteMatrix("cm", a, b, c, d, e, f);
        Transformed(a, b, c, d);
        return this;
    }
}
