using System.Text.RegularExpressions;
using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus;

/// <summary>
/// Shape annotations: squares, circles, lines, polygons, polylines, ink and stamps (ISO 32000-1, 12.5.6.7 to
/// 12.5.6.13), each with its own appearance, its border in /BS and its interior color in /IC.
/// </summary>
public sealed partial class PdfPage
{
    /// <summary>A rectangle (12.5.6.8), (x, y) its bottom-left corner: its border inside the rectangle, filled if an interior color is given.</summary>
    public PdfAnnotation AddSquare(double x, double y, double width, double height, MarkupOptions? options = null,
        Color? interior = null, double borderWidth = 1, IReadOnlyList<double>? dash = null) =>
        Box("Square", x, y, width, height, options, interior, borderWidth, dash);

    /// <summary>An ellipse inside the rectangle (12.5.6.8), (x, y) its bottom-left corner.</summary>
    public PdfAnnotation AddCircle(double x, double y, double width, double height, MarkupOptions? options = null,
        Color? interior = null, double borderWidth = 1, IReadOnlyList<double>? dash = null) =>
        Box("Circle", x, y, width, height, options, interior, borderWidth, dash);

    /// <summary>
    /// A line from (x1, y1) to (x2, y2) (12.5.6.7), with an ending at each end: an arrow is
    /// <c>end: PdfLineEnding.ClosedArrow</c>. A closed ending is filled with the interior color.
    /// </summary>
    public PdfAnnotation AddLine(double x1, double y1, double x2, double y2, MarkupOptions? options = null,
        PdfLineEnding start = PdfLineEnding.None, PdfLineEnding end = PdfLineEnding.None, Color? interior = null,
        double width = 1, IReadOnlyList<double>? dash = null)
    {
        PdfAnnotation line = Path("Line", [(x1, y1), (x2, y2)], closed: false, options, interior, width, dash, (start, end));
        line.Dictionary["L"] = PdfArray.FromNumbers(x1, y1, x2, y2);
        return line;
    }

    /// <summary>A closed polygon through the points (12.5.6.9), filled if an interior color is given.</summary>
    public PdfAnnotation AddPolygon(IEnumerable<(double X, double Y)> points, MarkupOptions? options = null,
        Color? interior = null, double borderWidth = 1, IReadOnlyList<double>? dash = null) =>
        Path("Polygon", Points(points, 3), closed: true, options, interior, borderWidth, dash, null);

    /// <summary>An open line through the points (12.5.6.9), with an ending at each end.</summary>
    public PdfAnnotation AddPolyline(IEnumerable<(double X, double Y)> points, MarkupOptions? options = null,
        PdfLineEnding start = PdfLineEnding.None, PdfLineEnding end = PdfLineEnding.None, Color? interior = null,
        double width = 1, IReadOnlyList<double>? dash = null) =>
        Path("PolyLine", Points(points, 2), closed: false, options, interior, width, dash, (start, end));

    /// <summary>Freehand drawing (12.5.6.13): each stroke a list of points, drawn with round ends and joins.</summary>
    /// <exception cref="ArgumentException">No stroke, or a stroke without points.</exception>
    public PdfAnnotation AddInk(IEnumerable<IEnumerable<(double X, double Y)>> strokes, MarkupOptions? options = null, double width = 1.5)
    {
        ArgumentNullException.ThrowIfNull(strokes);
        List<(double X, double Y)[]> lines = [.. strokes.Select(stroke => Points(stroke, 1))];
        if (lines.Count == 0)
        {
            throw new ArgumentException("Ink needs at least one stroke.", nameof(strokes));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        options ??= new MarkupOptions();
        Color color = options.Color ?? Color.Black;
        var rect = Bounds(lines.SelectMany(l => l), width / 2 + 1);
        var appearance = new AppearanceStream(_document);
        ContentBuilder content = appearance.Content.SaveState().SetStrokeColor(color).SetLineWidth(width)
            .SetLineCap(LineCap.Round).SetLineJoin(LineJoin.Round);
        foreach ((double X, double Y)[] line in lines)
        {
            content.MoveTo(line[0].X, line[0].Y);
            foreach (var (px, py) in line.Length == 1 ? line : line.Skip(1))
            {
                content.LineTo(px, py); // a single point draws as a dot with round caps
            }
        }

        content.Stroke().RestoreState();
        PdfDictionary annotation = Markup("Ink", rect, options, color, PdfAnnotationFlags.Print);
        annotation["InkList"] = new PdfArray([.. lines.Select(line => (PdfObject)PdfArray.FromNumbers([.. line.SelectMany(p => new[] { p.X, p.Y })]))]);
        annotation["BS"] = Border(width, null);
        return Add(annotation, appearance.Finish(rect.Item1, rect.Item2, rect.Item3, rect.Item4));
    }

    /// <summary>
    /// A rubber stamp (12.5.6.12): one of the standard ones, its words in capitals in a rounded frame, as large as fit,
    /// in Helvetica Bold (or <see cref="MarkupOptions.Font"/>).
    /// </summary>
    public PdfAnnotation AddStamp(double x, double y, double width, double height, PdfStampName name = PdfStampName.Draft, MarkupOptions? options = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        options ??= new MarkupOptions();
        Color color = options.Color ?? name switch
        {
            PdfStampName.Approved or PdfStampName.Final or PdfStampName.Sold or PdfStampName.ForPublicRelease => Color.Rgb(0.1, 0.5, 0.1),
            PdfStampName.NotApproved or PdfStampName.Expired or PdfStampName.NotForPublicRelease or PdfStampName.Confidential or PdfStampName.TopSecret => Color.Rgb(0.8, 0.1, 0.1),
            _ => Color.Rgb(0.15, 0.25, 0.7),
        };
        string words = Regex.Replace(name.ToString(), "(?<=[a-z])(?=[A-Z])", " ").ToUpperInvariant();
        Font font = options.Font ?? StandardFont.HelveticaBold;
        double frame = Math.Max(1, Math.Min(width, height) / 14);
        double size = Math.Min(height * 0.55, (width - (6 * frame)) / Math.Max(font.MeasureText(words, 1), 1e-9));

        return Stamp(x, y, width, height, name.ToString(), options, color, content =>
        {
            content.SaveState().SetStrokeColor(color).SetLineWidth(frame)
                .RoundedRectangle(frame / 2, frame / 2, width - frame, height - frame, Math.Min(width, height) / 6).Stroke();
            double capHeight = font.CapHeight * size / 1000;
            content.BeginText().SetFont(font, size).SetFillColor(color)
                .SetTextMatrix(1, 0, 0, 1, (width - font.MeasureText(words, size)) / 2, (height - capHeight) / 2).ShowText(words).EndText();
            content.RestoreState();
        });
    }

    /// <summary>
    /// A stamp of one's own (12.5.6.12): <paramref name="draw"/> draws it into a box <paramref name="width"/> by
    /// <paramref name="height"/> points, (0, 0) its bottom-left corner; <paramref name="name"/> names it for viewers.
    /// </summary>
    public PdfAnnotation AddStamp(double x, double y, double width, double height, Action<ContentBuilder> draw, string name = "Custom", MarkupOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        options ??= new MarkupOptions();
        return Stamp(x, y, width, height, name, options, options.Color ?? Color.Black, draw);
    }

    private PdfAnnotation Stamp(double x, double y, double width, double height, string name, MarkupOptions options, Color color, Action<ContentBuilder> draw)
    {
        var appearance = new AppearanceStream(_document);
        draw(appearance.Content);
        PdfDictionary annotation = Markup("Stamp", (x, y, x + width, y + height), options, color, PdfAnnotationFlags.Print);
        annotation["Name"] = new PdfName(name);
        return Add(annotation, appearance.Finish(0, 0, width, height));
    }

    // A square or circle: the border inside the rectangle, by half its width (12.5.6.8, /RD left out: none).
    private PdfAnnotation Box(string subtype, double x, double y, double width, double height, MarkupOptions? options, Color? interior, double borderWidth, IReadOnlyList<double>? dash)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegative(borderWidth);
        options ??= new MarkupOptions();
        Color color = options.Color ?? Color.Black;
        var appearance = new AppearanceStream(_document);
        ContentBuilder content = appearance.Content.SaveState();
        Style(content, color, interior, borderWidth, dash);
        double inset = borderWidth / 2, w = Math.Max(0, width - borderWidth), h = Math.Max(0, height - borderWidth);
        if (subtype == "Circle")
        {
            content.Ellipse(width / 2, height / 2, w / 2, h / 2);
        }
        else
        {
            content.Rectangle(inset, inset, w, h);
        }

        Paint(content, interior, borderWidth).RestoreState();
        PdfDictionary annotation = Markup(subtype, (x, y, x + width, y + height), options, color, PdfAnnotationFlags.Print);
        Decorate(annotation, interior, borderWidth, dash);
        return Add(annotation, appearance.Finish(0, 0, width, height));
    }

    // A line, polygon or polyline through points in page space, with its endings; its rectangle takes them all in.
    private PdfAnnotation Path(string subtype, (double X, double Y)[] points, bool closed, MarkupOptions? options, Color? interior, double width,
        IReadOnlyList<double>? dash, (PdfLineEnding Start, PdfLineEnding End)? endings)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        options ??= new MarkupOptions();
        Color color = options.Color ?? Color.Black;
        double size = Math.Max(6, width * 4); // an ending's length, as viewers draw them
        var appearance = new AppearanceStream(_document);
        ContentBuilder content = appearance.Content.SaveState();
        Style(content, color, interior, width, dash);
        content.MoveTo(points[0].X, points[0].Y);
        foreach (var (px, py) in points.Skip(1))
        {
            content.LineTo(px, py);
        }

        if (closed)
        {
            content.ClosePath();
            Paint(content, interior, width);
        }
        else
        {
            content.Stroke();
        }

        var extra = new List<(double X, double Y)>();
        if (endings is var (start, end))
        {
            content.SetSolidLine();
            extra.AddRange(Ending(content, start, points[0], points[1], size, interior));
            extra.AddRange(Ending(content, end, points[^1], points[^2], size, interior));
        }

        content.RestoreState();
        var rect = Bounds(points.Concat(extra), (width / 2) + 1);
        PdfDictionary annotation = Markup(subtype, rect, options, color, PdfAnnotationFlags.Print);
        if (subtype != "Line")
        {
            annotation["Vertices"] = PdfArray.FromNumbers([.. points.SelectMany(p => new[] { p.X, p.Y })]);
        }

        if (endings is var (first, last) && (first, last) != (PdfLineEnding.None, PdfLineEnding.None))
        {
            annotation["LE"] = new PdfArray([new PdfName(first.ToString()), new PdfName(last.ToString())]);
        }

        Decorate(annotation, interior, width, dash);
        return Add(annotation, appearance.Finish(rect.Item1, rect.Item2, rect.Item3, rect.Item4));
    }

    // Draws an ending at `at`, the line coming from `from`; returns the points it reaches, for the rectangle.
    private static IEnumerable<(double X, double Y)> Ending(ContentBuilder content, PdfLineEnding ending, (double X, double Y) at, (double X, double Y) from, double size, Color? interior)
    {
        if (ending == PdfLineEnding.None)
        {
            return [];
        }

        var (dx, dy) = Unit(from, at); // pointing out of the line
        (double X, double Y) P(double along, double across) => (at.X + (dx * along) - (dy * across), at.Y + (dy * along) + (dx * across));
        (double X, double Y)[] shape = ending switch
        {
            PdfLineEnding.OpenArrow or PdfLineEnding.ClosedArrow => [P(-size, size / 2.5), at, P(-size, -size / 2.5)],
            PdfLineEnding.ROpenArrow or PdfLineEnding.RClosedArrow => [P(size, size / 2.5), at, P(size, -size / 2.5)],
            PdfLineEnding.Butt => [P(0, size / 2), P(0, -size / 2)],
            PdfLineEnding.Slash => [P(size / 4, size / 2.3), P(-size / 4, -size / 2.3)],
            PdfLineEnding.Square => [P(-size / 2, -size / 2), P(size / 2, -size / 2), P(size / 2, size / 2), P(-size / 2, size / 2)],
            PdfLineEnding.Diamond => [P(-size / 2, 0), P(0, -size / 2), P(size / 2, 0), P(0, size / 2)],
            _ => [P(-size / 2, -size / 2), P(size / 2, size / 2)], // a circle's bounds
        };

        bool closed = ending is PdfLineEnding.ClosedArrow or PdfLineEnding.RClosedArrow or PdfLineEnding.Square or PdfLineEnding.Diamond or PdfLineEnding.Circle;
        if (ending == PdfLineEnding.Circle)
        {
            content.Circle(at.X, at.Y, size / 2);
        }
        else
        {
            content.MoveTo(shape[0].X, shape[0].Y);
            foreach (var (px, py) in shape.Skip(1))
            {
                content.LineTo(px, py);
            }

            if (closed)
            {
                content.ClosePath();
            }
        }

        if (closed && interior is not null)
        {
            content.FillAndStroke();
        }
        else
        {
            content.Stroke();
        }

        return shape;
    }

    private static void Style(ContentBuilder content, Color color, Color? interior, double width, IReadOnlyList<double>? dash)
    {
        content.SetStrokeColor(color).SetLineWidth(width);
        if (interior is { } fill)
        {
            content.SetFillColor(fill);
        }

        if (dash is { Count: > 0 })
        {
            content.SetLineDash(dash);
        }
    }

    private static ContentBuilder Paint(ContentBuilder content, Color? interior, double width) =>
        (interior is not null, width > 0) switch
        {
            (true, true) => content.FillAndStroke(),
            (true, false) => content.Fill(),
            (false, true) => content.Stroke(),
            _ => content.EndPath(),
        };

    // The border style (12.5.4): its width, solid or dashed; and the interior color.
    private static void Decorate(PdfDictionary annotation, Color? interior, double width, IReadOnlyList<double>? dash)
    {
        annotation["BS"] = Border(width, dash);
        if (interior is { } fill)
        {
            annotation["IC"] = ColorArray(fill);
        }
    }

    private static PdfDictionary Border(double width, IReadOnlyList<double>? dash)
    {
        var border = new PdfDictionary { ["W"] = new PdfReal(width), ["S"] = new PdfName(dash is { Count: > 0 } ? "D" : "S") };
        if (dash is { Count: > 0 })
        {
            border["D"] = PdfArray.FromNumbers([.. dash]);
        }

        return border;
    }

    private static (double X, double Y)[] Points(IEnumerable<(double X, double Y)> points, int least)
    {
        ArgumentNullException.ThrowIfNull(points);
        (double X, double Y)[] all = [.. points];
        return all.Length >= least ? all : throw new ArgumentException($"This needs at least {least} point{(least == 1 ? "" : "s")}.", nameof(points));
    }

    private static (double, double, double, double) Bounds(IEnumerable<(double X, double Y)> points, double margin)
    {
        List<(double X, double Y)> all = [.. points];
        return (all.Min(p => p.X) - margin, all.Min(p => p.Y) - margin, all.Max(p => p.X) + margin, all.Max(p => p.Y) + margin);
    }
}
