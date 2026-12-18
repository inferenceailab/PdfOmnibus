using PdfOmnibus.IO;

namespace PdfOmnibus.Content;

/// <summary>Writing shorter content: coordinates with fewer decimals, and places relative to the ones before.</summary>
public sealed partial class ContentBuilder
{
    // Compact coordinates: a hundredth of a point is 0.0035 mm, less than a pixel at 7,200 dpi.
    private const int CompactDecimals = 2;

    // Compact TJ adjustments, in thousandths of the font size: a tenth of one is 0.001 points in 10-point text.
    private const int CompactAdjustmentDecimals = 1;

    // Where the text object's current line starts, before rounding, when it is known: the text matrix is then a
    // translation only. _textOffset: an origin moved by SaveStateAndClip that no operator of the text object has made
    // up for yet, so its (0, 0) isn't where the caller takes it to be.
    private bool _lineKnown;
    private double _lineX;
    private double _lineY;
    private bool _textOffset;

    /// <summary>
    /// Whether what is drawn from here on is written in fewer bytes, looking the same: coordinates to a hundredth of a
    /// point (finer where a transform enlarges them), text placed by its distance from the text before it (<c>Td</c>)
    /// instead of from the origin (<c>Tm</c>), and what is inside <see cref="SaveStateAndClip"/> by its distance from the
    /// clip's corner. Default false: five decimals, and each operator as it was called.
    /// </summary>
    /// <remarks>
    /// The cells of a table then mostly read the same, which Flate compresses to little. Nothing changes for the caller:
    /// coordinates are still those of the page, or of the last transform. Scale factors, colors, line widths and font
    /// sizes keep their five decimals.
    /// </remarks>
    /// <example><code>
    /// page.Content.Compact = true;
    /// page.Content.DrawText(block, 72, 720);
    /// </code></example>
    public bool Compact
    {
        get;
        set
        {
            field = value;
            _lineKnown = false; // what is written of a line's start depends on it
        }
    }

    /// <summary>
    /// Saves the state and clips what is drawn next to a rectangle, until the matching <see cref="RestoreState"/>
    /// (<c>q</c>, <c>re</c>, <c>W</c>, <c>n</c>). When nothing is drawn before that, the clip isn't written either.
    /// </summary>
    /// <example><code>
    /// page.Content.SaveStateAndClip(72, 600, 200, 100).DrawText(block, 72, 700).RestoreState();
    /// </code></example>
    public ContentBuilder SaveStateAndClip(double x, double y, double width, double height)
    {
        long start = _buffer.Length;
        SaveState();
        if (Compact && (x != _state.OriginX || y != _state.OriginY))
        {
            // The origin goes to the rectangle's corner, and what is given in the caller's coordinates is written
            // relative to it: the same content in two cells of a table is then the same bytes.
            WriteMatrix("cm", 1, 0, 0, 1, x, y);
            _state = _state with { OriginX = x, OriginY = y };
        }

        Rectangle(x, y, width, height).Clip().EndPath();
        _savedStates.Push(_savedStates.Pop() with { Start = start, End = _buffer.Length });
        return this;
    }

    // The decimals coordinates are written with: one more for each power of ten the transforms in effect enlarge them by.
    private int Decimals => !Compact ? PdfFormat.Decimals
        : _state.Scale <= 1 ? CompactDecimals
        : (int)Math.Min(PdfFormat.Decimals, CompactDecimals + Math.Ceiling(Math.Log10(_state.Scale) - 1e-3));

    private double Rounded(double value) => Compact ? Math.Round(value, Decimals, MidpointRounding.AwayFromZero) : value;

    // A shift within text, as it is written: 0 when it rounds to nothing, and needs no operand.
    private double Adjustment(double shift) => Compact ? Math.Round(shift, CompactAdjustmentDecimals, MidpointRounding.AwayFromZero) : shift;

    private void WriteNumber(double value, int decimals = PdfFormat.Decimals)
    {
        _output.Write(PdfFormat.Real(value, decimals));
        _output.Write((byte)' ');
    }

    /// <summary>Writes points in the caller's coordinates, x and y in turn, then the operator: <c>72 700 m</c>.</summary>
    private void WritePoints(string op, ReadOnlySpan<double> points)
    {
        int decimals = Decimals;
        for (int i = 0; i < points.Length; i++)
        {
            WriteNumber(points[i] - (i % 2 == 0 ? _state.OriginX : _state.OriginY), decimals);
        }

        WriteOperator(op);
    }

    /// <summary>Writes a rectangle, its width and height between its rounded edges, so one that starts where another ends still does.</summary>
    private void WriteRectangle(double x, double y, double width, double height)
    {
        (x, y) = (x - _state.OriginX, y - _state.OriginY);
        if (Compact)
        {
            (double left, double bottom) = (Rounded(x), Rounded(y));
            (x, y, width, height) = (left, bottom, Rounded(x + width) - left, Rounded(y + height) - bottom);
        }

        WritePoint(x, y);
        WritePoint(width, height);
        WriteOperator("re");
    }

    private void WritePoint(double x, double y)
    {
        int decimals = Decimals;
        WriteNumber(x, decimals);
        WriteNumber(y, decimals);
    }

    /// <summary>Writes a matrix whose translation is in the caller's coordinates, then the operator: <c>1 0 0 1 72 700 cm</c>.</summary>
    private void WriteMatrix(string op, double a, double b, double c, double d, double e, double f)
    {
        foreach (double factor in (ReadOnlySpan<double>)[a, b, c, d])
        {
            WriteNumber(factor);
        }

        WritePoint(e - _state.OriginX, f - _state.OriginY);
        WriteOperator(op);
    }

    // After a transform, coordinates are its own: their origin is where the content stream's is, their size is scaled.
    private void Transformed(double a, double b, double c, double d) =>
        _state = _state with { OriginX = 0, OriginY = 0, Scale = _state.Scale * Math.Max(Math.Sqrt((a * a) + (b * b)), Math.Sqrt((c * c) + (d * d))) };

    // ---------------------------------------------------------------- Text positions

    // BT: the first line starts at the origin, the content stream's.
    private void StartText() => (_lineKnown, _lineX, _lineY, _textOffset) = (Compact, 0, 0, _state.OriginX != 0 || _state.OriginY != 0);

    private void WriteTextMatrix(double a, double b, double c, double d, double e, double f)
    {
        _textOffset = false;
        bool translation = Compact && (a, b, c, d) == (1, 0, 0, 1);
        if (translation && _lineKnown)
        {
            MoveLine(e - _state.OriginX - _lineX, f - _state.OriginY - _lineY);
            return;
        }

        WriteMatrix("Tm", a, b, c, d, e, f);
        (_lineKnown, _lineX, _lineY) = (translation, e - _state.OriginX, f - _state.OriginY);
    }

    private void WriteTextMove(double tx, double ty)
    {
        if (_textOffset)
        {
            (tx, ty) = (tx - _state.OriginX, ty - _state.OriginY);
            _textOffset = false;
        }

        MoveLine(tx, ty);
    }

    // Td. Compact, the distance between the two starts as they are rounded, so that rounding doesn't add up from line to line.
    private void MoveLine(double tx, double ty)
    {
        if (_lineKnown)
        {
            (double x, double y) = (_lineX + tx, _lineY + ty);
            WritePoint(Rounded(x) - Rounded(_lineX), Rounded(y) - Rounded(_lineY));
            (_lineX, _lineY) = (x, y);
        }
        else
        {
            WriteNumber(tx);
            WriteNumber(ty);
        }

        WriteOperator("Td");
    }

    // Text shown or moved down before anything placed it starts at the caller's origin.
    private void PlaceText()
    {
        if (_textOffset)
        {
            WriteTextMove(0, 0);
        }
    }
}
