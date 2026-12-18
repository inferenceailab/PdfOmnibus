using PdfOmnibus.IO;

namespace PdfOmnibus.Content;

/// <summary>
/// Line style operators (ISO 32000-1, 8.4.3 and 8.4.4, Table 57). They control how
/// <see cref="Stroke"/> draws a path:
/// <code>
/// 2 w             line width 2 points
/// 1 J             round caps
/// 2 j             bevel joins
/// 4 M             miter limit 4
/// [6 3] 0 d       dashes: 6 on, 3 off, starting at the beginning of the pattern
/// </code>
/// Line style is graphics state: <see cref="RestoreState"/> brings back the previous one.
/// The defaults are width 1, butt caps, miter joins, miter limit 10 and a solid line (8.4.1, Table 52).
/// </summary>
public sealed partial class ContentBuilder
{
    /// <summary>
    /// <c>w</c>: line width in user space units (8.4.3.2). 0 means the thinnest line the device can
    /// draw, which can be nearly invisible on high-resolution printers.
    /// </summary>
    public ContentBuilder SetLineWidth(double width)
    {
        if (width < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "Line width can't be negative.");
        }

        return WriteLineStyle(nameof(SetLineWidth), "w", width);
    }

    /// <summary><c>J</c>: the shape at the ends of open subpaths and dashes (8.4.3.3).</summary>
    public ContentBuilder SetLineCap(LineCap cap) =>
        WriteLineStyle(nameof(SetLineCap), "J", (int)CheckDefined(cap, nameof(cap)));

    /// <summary><c>j</c>: the shape of corners (8.4.3.4).</summary>
    public ContentBuilder SetLineJoin(LineJoin join) =>
        WriteLineStyle(nameof(SetLineJoin), "j", (int)CheckDefined(join, nameof(join)));

    /// <summary>
    /// <c>M</c>: how pointed a miter join may get before it is cut off like a bevel (8.4.3.5).
    /// The limit is the longest allowed ratio of miter length to line width, so it can't be below 1.
    /// The default 10 cuts off corners sharper than about 11.5 degrees.
    /// </summary>
    public ContentBuilder SetMiterLimit(double limit)
    {
        if (limit < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "The miter limit must be at least 1.");
        }

        return WriteLineStyle(nameof(SetMiterLimit), "M", limit);
    }

    /// <summary>
    /// <c>d</c>: dashed lines (8.4.3.6). <paramref name="pattern"/> alternates dash and gap
    /// lengths: <c>[6, 3]</c> is 6 on, 3 off. <paramref name="phase"/> is how far into the pattern
    /// the line starts. An empty pattern is a solid line.
    /// </summary>
    public ContentBuilder SetLineDash(IReadOnlyList<double> pattern, double phase = 0)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        if (pattern.Any(length => length < 0))
        {
            throw new ArgumentException("Dash and gap lengths can't be negative.", nameof(pattern));
        }

        if (pattern.Count > 0 && pattern.All(length => length == 0))
        {
            throw new ArgumentException("A dash pattern can't be all zeros (ISO 32000-1, 8.4.3.6).", nameof(pattern));
        }

        if (phase < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(phase), phase, "The dash phase can't be negative.");
        }

        Require(nameof(SetLineDash), Level.Page | Level.Text);
        _output.Write($"[{string.Join(' ', pattern.Select(length => PdfFormat.Real(length)))}] ");
        WriteOperator("d", phase);
        return this;
    }

    /// <summary><c>[] 0 d</c>: back to solid lines.</summary>
    public ContentBuilder SetSolidLine() => SetLineDash([]);

    // General graphics state operators are allowed at page level and in text objects (8.2, Figure 9).
    private ContentBuilder WriteLineStyle(string operation, string op, double operand)
    {
        Require(operation, Level.Page | Level.Text);
        WriteOperator(op, operand);
        return this;
    }

    private static T CheckDefined<T>(T value, string name)
        where T : struct, Enum =>
        Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(name, value, $"Unknown {typeof(T).Name}.");
}
