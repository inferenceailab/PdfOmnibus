using System.Globalization;
using System.Xml.Linq;
using PdfOmnibus.Content;

namespace PdfOmnibus.Fo;

/// <summary>
/// SVG given inline in fo:instream-foreign-object (XSL 1.1, 6.6.6): the part of SVG 1.1 that draws shapes, read once
/// and drawn as PDF paths. The svg element may be in the SVG namespace or in none, as Antenna House accepts both.
/// </summary>
/// <remarks>
/// <para><b>Elements:</b> svg (width, height, viewBox), g, rect (with rx and ry), line, circle, ellipse, polyline,
/// polygon and path (every command, arcs included); title and desc are skipped; defs and clipPath are read only where
/// clip-path refers to them (FoSvg.Clip.cs). Any other element is refused by name.</para>
/// <para><b>Painting:</b> fill, fill-opacity, fill-rule, stroke, stroke-width, stroke-opacity, stroke-linecap,
/// stroke-linejoin, stroke-miterlimit, stroke-dasharray, opacity, transform, display, visibility and clip-path, as
/// attributes or in style, inherited through g as SVG inherits them. Colors are XSL-FO's: names, #rgb, rgb() and cmyk() for DeviceCMYK. Fill is black and stroke none unless
/// set, as in SVG.</para>
/// <para><b>Units:</b> a user unit is a CSS pixel (0.75pt); lengths may carry pt, pc, in, cm, mm or px. The drawing
/// is clipped to its viewport, as SVG clips an svg element.</para>
/// </remarks>
internal sealed partial class FoSvg : IFoDrawing
{
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const double PointsPerPixel = 0.75;
    private const double Kappa = 0.5522847498307936; // a quarter circle's Bézier control distance, per radius

    private static readonly Dictionary<string, double> Units = new(StringComparer.Ordinal)
    {
        ["px"] = 1,
        ["pt"] = 1 / PointsPerPixel,
        ["pc"] = 12 / PointsPerPixel,
        ["in"] = 96,
        ["cm"] = 96 / 2.54,
        ["mm"] = 96 / 25.4,
    };

    private static readonly HashSet<string> Skipped = ["title", "desc", "metadata"];

    private readonly List<Shape> _shapes = [];

    // The svg's elements by id, for clip-path to refer to: the first of each id, wherever it is.
    private readonly Dictionary<string, XElement> _ids;

    private FoSvg(double width, double height, (double X, double Y, double Width, double Height)? viewBox, Dictionary<string, XElement> ids)
    {
        Width = width;
        Height = height;
        ViewBox = viewBox;
        _ids = ids;
    }

    /// <summary>The drawing's width in points, from the svg element's width (or its viewBox's).</summary>
    public double Width { get; }

    /// <summary>The drawing's height in points.</summary>
    public double Height { get; }

    private (double X, double Y, double Width, double Height)? ViewBox { get; }

    /// <summary>Whether the element is an svg element, in the SVG namespace or in none.</summary>
    public static bool IsSvg(XElement element) =>
        element.Name.LocalName == "svg" && (element.Name.Namespace == XNamespace.None || element.Name.NamespaceName == SvgNamespace);

    /// <summary>Reads an svg element.</summary>
    /// <exception cref="FoException">An element or value this reader doesn't know.</exception>
    public static FoSvg Read(XElement svg, string path)
    {
        double? width = Attribute(svg, "width") is { } w ? Length(w, $"{path}/svg width") : null;
        double? height = Attribute(svg, "height") is { } h ? Length(h, $"{path}/svg height") : null;
        (double, double, double, double)? viewBox = null;
        if (Attribute(svg, "viewBox") is { } box)
        {
            double[] numbers = Numbers(box, $"{path}/svg viewBox");
            viewBox = numbers is [var x, var y, var vw, var vh] && vw > 0 && vh > 0
                ? (x, y, vw, vh) : throw new FoException($"The svg's viewBox=\"{box}\" is not four numbers with a positive width and height (at {path}).");
        }

        if (width < 0 || height < 0)
        {
            throw new FoException($"The svg's width and height can't be negative (at {path}); SVG 1.1, 5.1.2.");
        }

        double pixelsWide = width ?? viewBox?.Item3 ?? throw new FoException($"The svg has no width and no viewBox to size it (at {path}).");
        double pixelsHigh = height ?? viewBox?.Item4 ?? throw new FoException($"The svg has no height and no viewBox to size it (at {path}).");
        var ids = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (XElement element in svg.Descendants())
        {
            if (Attribute(element, "id") is { } id)
            {
                ids.TryAdd(id, element);
            }
        }

        var drawing = new FoSvg(pixelsWide * PointsPerPixel, pixelsHigh * PointsPerPixel, viewBox, ids);
        drawing.ReadChildren(svg, Paint.Initial, Matrix.Identity, $"{path}/svg", []);
        return drawing;
    }

    /// <summary>SVG takes its fonts as it draws.</summary>
    public void Prepare(FoFontSelector fonts)
    {
    }

    /// <summary>Draws the drawing into the box whose bottom-left corner is (x, y), scaled to its size.</summary>
    public void Draw(ContentBuilder output, double x, double y, double width, double height, Func<Color, Color> color)
    {
        // A zero width or height disables rendering (SVG 1.1, 5.1.2), and an empty box shows nothing either.
        if (Width <= 0 || Height <= 0 || !(width > 0) || !(height > 0))
        {
            return;
        }

        // User units → points: the viewBox (or the svg's own size in pixels) stretched over the box, y turned up.
        var (vx, vy, vw, vh) = ViewBox ?? (0, 0, Width / PointsPerPixel, Height / PointsPerPixel);
        double sx = width / vw, sy = height / vh;
        if (ViewBox is not null)
        {
            // preserveAspectRatio's default, xMidYMid meet: uniform, centered.
            double scale = Math.Min(sx, sy);
            x += (width - (vw * scale)) / 2;
            y += (height - (vh * scale)) / 2;
            sx = sy = scale;
        }

        output.SaveState();
        output.Rectangle(x, y, width, height).Clip().EndPath();
        output.Transform(sx, 0, 0, -sy, x - (vx * sx), y + height + (vy * sy));
        foreach (Shape shape in _shapes)
        {
            shape.Draw(output, color);
        }

        output.RestoreState();
    }

    // The shapes of the parent's children, each drawn inside the clips around it, outermost first.
    private void ReadChildren(XElement parent, Paint paint, Matrix matrix, string path, IReadOnlyList<ClipRegion> clips)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (XElement child in parent.Elements())
        {
            string name = child.Name.LocalName;
            counts[name] = counts.GetValueOrDefault(name) + 1;
            string at = $"{path}/{name}[{counts[name]}]";
            if (child.Name.Namespace != parent.Name.Namespace)
            {
                throw new FoException($"The element {child.Name} isn't SVG (at {at}).");
            }

            if (Skipped.Contains(name))
            {
                continue;
            }

            // What defs holds and a clipPath draws only where clip-path refers to them (SVG 1.1, 5.3.2, 14.3.5).
            if (name is "defs" or "clipPath")
            {
                RefuseStyleSheets(child, at);
                continue;
            }

            // display="none" leaves the element out with everything in it (SVG 1.1, 11.5): not inherited, but nothing
            // under it is drawn, so it isn't read either.
            Dictionary<string, string> declared = Declared(child);
            if (declared.GetValueOrDefault("display") == "none")
            {
                continue;
            }

            RefuseUndrawnReferences(declared, at);
            Paint own = paint.With(declared, at);
            Matrix transform = Attribute(child, "transform") is { } text ? Transform(text, at).Then(matrix) : matrix;
            XElement? clipPath = ClipPathOf(declared, at);
            if (name == "g")
            {
                // A group's clip goes around its shapes, inside the clips around the group and outside their own; with
                // objectBoundingBox units it needs the box around them, so it is added once they are read.
                int first = _shapes.Count;
                ReadChildren(child, own, transform, at, clips);
                if (clipPath is not null)
                {
                    List<ClipRegion> regions = Regions(clipPath, transform, () => GroupBounds(first, transform), at);
                    for (int i = first; i < _shapes.Count; i++)
                    {
                        _shapes[i] = _shapes[i] with { Clips = [.. clips, .. regions, .. _shapes[i].Clips.Skip(clips.Count)] };
                    }
                }

                continue;
            }

            List<Segment> outline = Outline(child, at);
            if (outline.Count > 0 && own.Visible)
            {
                IReadOnlyList<ClipRegion> shapeClips = clipPath is null ? clips : [.. clips, .. Regions(clipPath, transform, () => Bounds(outline), at)];
                _shapes.Add(new Shape(outline, own, transform, Open: name == "line", shapeClips)); // a line has no inside; a polyline's is filled
            }
        }
    }

    // A shape element's outline in its own user units.
    private static List<Segment> Outline(XElement element, string at) => element.Name.LocalName switch
    {
        "rect" => Rect(element, at),
        "line" => [new(Op.Move, [Number(element, "x1", at), Number(element, "y1", at)]), new(Op.Line, [Number(element, "x2", at), Number(element, "y2", at)])],
        "circle" => Ellipse(Number(element, "cx", at), Number(element, "cy", at), Number(element, "r", at), Number(element, "r", at)),
        "ellipse" => Ellipse(Number(element, "cx", at), Number(element, "cy", at), Number(element, "rx", at), Number(element, "ry", at)),
        "polyline" or "polygon" => Polygon(element, at, closed: element.Name.LocalName == "polygon"),
        "path" => FoSvgPath.Parse(Attribute(element, "d") ?? "", at),
        var name => throw new FoException($"SVG <{name}> isn't supported (at {at}); PdfOmnibus draws svg, g, rect, line, circle, ellipse, polyline, polygon and path, and clips to clipPath."),
    };

    private static List<Segment> Rect(XElement rect, string at)
    {
        double x = Number(rect, "x", at, 0), y = Number(rect, "y", at, 0), w = Number(rect, "width", at), h = Number(rect, "height", at);
        double? rx = Attribute(rect, "rx") is { } rxText ? Length(rxText, at) : null, ry = Attribute(rect, "ry") is { } ryText ? Length(ryText, at) : null;
        double cornerX = Math.Min(rx ?? ry ?? 0, w / 2), cornerY = Math.Min(ry ?? rx ?? 0, h / 2);
        if (w <= 0 || h <= 0)
        {
            return []; // SVG draws nothing for a rect without area
        }

        if (cornerX <= 0 || cornerY <= 0)
        {
            return [new(Op.Move, [x, y]), new(Op.Line, [x + w, y]), new(Op.Line, [x + w, y + h]), new(Op.Line, [x, y + h]), new(Op.Close, [])];
        }

        double kx = cornerX * Kappa, ky = cornerY * Kappa;
        return
        [
            new(Op.Move, [x + cornerX, y]), new(Op.Line, [x + w - cornerX, y]),
            new(Op.Curve, [x + w - cornerX + kx, y, x + w, y + cornerY - ky, x + w, y + cornerY]), new(Op.Line, [x + w, y + h - cornerY]),
            new(Op.Curve, [x + w, y + h - cornerY + ky, x + w - cornerX + kx, y + h, x + w - cornerX, y + h]), new(Op.Line, [x + cornerX, y + h]),
            new(Op.Curve, [x + cornerX - kx, y + h, x, y + h - cornerY + ky, x, y + h - cornerY]), new(Op.Line, [x, y + cornerY]),
            new(Op.Curve, [x, y + cornerY - ky, x + cornerX - kx, y, x + cornerX, y]), new(Op.Close, []),
        ];
    }

    private static List<Segment> Ellipse(double cx, double cy, double rx, double ry)
    {
        if (rx <= 0 || ry <= 0)
        {
            return [];
        }

        double kx = rx * Kappa, ky = ry * Kappa;
        return
        [
            new(Op.Move, [cx + rx, cy]),
            new(Op.Curve, [cx + rx, cy + ky, cx + kx, cy + ry, cx, cy + ry]),
            new(Op.Curve, [cx - kx, cy + ry, cx - rx, cy + ky, cx - rx, cy]),
            new(Op.Curve, [cx - rx, cy - ky, cx - kx, cy - ry, cx, cy - ry]),
            new(Op.Curve, [cx + kx, cy - ry, cx + rx, cy - ky, cx + rx, cy]),
            new(Op.Close, []),
        ];
    }

    private static List<Segment> Polygon(XElement element, string at, bool closed)
    {
        double[] points = Numbers(Attribute(element, "points") ?? "", at);
        var outline = new List<Segment>();
        for (int i = 0; i + 1 < points.Length; i += 2)
        {
            outline.Add(new(i == 0 ? Op.Move : Op.Line, [points[i], points[i + 1]]));
        }

        if (closed && outline.Count > 0)
        {
            outline.Add(new(Op.Close, []));
        }

        return outline;
    }

    // ---------------------------------------------------------------- values

    internal static string? Attribute(XElement element, string name) => element.Attribute(name)?.Value;

    private static double Number(XElement element, string name, string at, double? fallback = null) =>
        Attribute(element, name) is { } text ? Length(text, $"{at} {name}")
        : fallback ?? throw new FoException($"SVG <{element.Name.LocalName}> needs {name} (at {at}).");

    /// <summary>A length in user units (pixels): a number, or a number with an absolute unit.</summary>
    internal static double Length(string text, string at)
    {
        string value = text.Trim();
        int split = value.Length;
        while (split > 0 && char.IsAsciiLetter(value[split - 1]))
        {
            split--;
        }

        string unit = value[split..];
        if (double.TryParse(value[..split], NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && (unit.Length == 0 || Units.ContainsKey(unit)))
        {
            return unit.Length == 0 ? number : number * Units[unit];
        }

        throw new FoException($"\"{text}\" is not an SVG length PdfOmnibus knows (at {at}): a number, or one in px, pt, pc, in, cm or mm.");
    }

    /// <summary>Numbers separated by commas or white space.</summary>
    internal static double[] Numbers(string text, string at)
    {
        string[] parts = text.Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var numbers = new double[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            numbers[i] = double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
                ? n : throw new FoException($"\"{parts[i]}\" is not a number (at {at}).");
        }

        return numbers;
    }

    // transform (SVG 1.1, 7.6): matrix, translate, scale, rotate, skewX and skewY, applied right to left.
    private static Matrix Transform(string text, string at)
    {
        Matrix result = Matrix.Identity;
        int i = 0;
        while (i < text.Length)
        {
            int open = text.IndexOf('(', i);
            if (open < 0)
            {
                if (!string.IsNullOrWhiteSpace(text[i..].Replace(",", "", StringComparison.Ordinal)))
                {
                    throw new FoException($"transform=\"{text}\" is not a transform list (at {at}).");
                }

                break;
            }

            int close = text.IndexOf(')', open);
            if (close < 0)
            {
                throw new FoException($"transform=\"{text}\" is not a transform list (at {at}).");
            }

            string name = text[i..open].Trim().TrimStart(',').Trim();
            double[] a = Numbers(text[(open + 1)..close], at);
            Matrix step = (name, a.Length) switch
            {
                ("matrix", 6) => new Matrix(a[0], a[1], a[2], a[3], a[4], a[5]),
                ("translate", 1) => new Matrix(1, 0, 0, 1, a[0], 0),
                ("translate", 2) => new Matrix(1, 0, 0, 1, a[0], a[1]),
                ("scale", 1) => new Matrix(a[0], 0, 0, a[0], 0, 0),
                ("scale", 2) => new Matrix(a[0], 0, 0, a[1], 0, 0),
                ("rotate", 1) => Matrix.Rotation(a[0]),
                ("rotate", 3) => new Matrix(1, 0, 0, 1, -a[1], -a[2]).Then(Matrix.Rotation(a[0])).Then(new Matrix(1, 0, 0, 1, a[1], a[2])),
                ("skewX", 1) => new Matrix(1, 0, Math.Tan(a[0] * Math.PI / 180), 1, 0, 0),
                ("skewY", 1) => new Matrix(1, Math.Tan(a[0] * Math.PI / 180), 0, 1, 0, 0),
                _ => throw new FoException($"{name}({text[(open + 1)..close]}) is not an SVG transform PdfOmnibus knows (at {at})."),
            };
            result = step.Then(result); // the rightmost transform applies first
            i = close + 1;
        }

        return result;
    }

    // ---------------------------------------------------------------- model

    internal enum Op
    {
        Move,
        Line,
        Curve,
        Close,
    }

    /// <summary>A path segment in user units: a move or line to a point, a cubic curve (two control points and the end), a close.</summary>
    internal readonly record struct Segment(Op Op, double[] Points);

    /// <summary>An affine transform [a b c d e f], as PDF and SVG write it: x' = a x + c y + e, y' = b x + d y + f.</summary>
    internal readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
    {
        public static Matrix Identity => new(1, 0, 0, 1, 0, 0);

        public static Matrix Rotation(double degrees)
        {
            double r = degrees * Math.PI / 180, cos = Math.Cos(r), sin = Math.Sin(r);
            return new Matrix(cos, sin, -sin, cos, 0, 0);
        }

        /// <summary>Where the transform takes the point (x, y).</summary>
        public (double X, double Y) Apply(double x, double y) => ((A * x) + (C * y) + E, (B * x) + (D * y) + F);

        /// <summary>The transform that undoes this one, or null when it squashes the plane flat.</summary>
        public Matrix? Inverse()
        {
            double determinant = (A * D) - (B * C);
            return Math.Abs(determinant) < 1e-12 ? null : new Matrix(
                D / determinant, -B / determinant, -C / determinant, A / determinant,
                ((C * F) - (D * E)) / determinant, ((B * E) - (A * F)) / determinant);
        }

        /// <summary>This transform, then <paramref name="next"/>.</summary>
        public Matrix Then(Matrix next) => new(
            (A * next.A) + (B * next.C), (A * next.B) + (B * next.D),
            (C * next.A) + (D * next.C), (C * next.B) + (D * next.D),
            (E * next.A) + (F * next.C) + next.E, (E * next.B) + (F * next.D) + next.F);
    }

    // An element's properties: its attributes, then its style declarations, which win over them (SVG 1.1, 6.4).
    private static Dictionary<string, string> Declared(XElement element)
    {
        var declared = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XAttribute attribute in element.Attributes().Where(a => a.Name.Namespace == XNamespace.None))
        {
            declared[attribute.Name.LocalName] = attribute.Value;
        }

        foreach (string declaration in (Attribute(element, "style") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = declaration.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                declared[declaration[..colon].Trim()] = declaration[(colon + 1)..].Trim();
            }
        }

        return declared;
    }

    /// <summary>
    /// The painting properties an element has, its own or inherited (SVG 1.1, 11). Visible is the visibility property,
    /// false for hidden or collapse; inherited, so a child can show again.
    /// </summary>
    private sealed record Paint(Color? Fill, Color? Stroke, double StrokeWidth, double FillOpacity, double StrokeOpacity, double Opacity,
        FillRule FillRule, LineCap Cap, LineJoin Join, double MiterLimit, double[] Dashes, bool Visible)
    {
        public static Paint Initial { get; } = new(Content.Color.Gray(0), null, 1, 1, 1, 1, FillRule.NonZero, LineCap.Butt, LineJoin.Miter, 4, [], Visible: true);

        // The painting properties an element declares, over what it inherits.
        public Paint With(Dictionary<string, string> declared, string at)
        {
            // A group's opacity, which SVG applies to the group drawn as a whole, is multiplied into each shape's: the
            // same unless shapes of the group overlap.
            Paint paint = this;
            foreach (var (name, value) in declared)
            {
                string where = $"{at} {name}";
                paint = name switch
                {
                    "fill" => paint with { Fill = ColorOf(value, where) },
                    "stroke" => paint with { Stroke = ColorOf(value, where) },
                    "stroke-width" => paint with { StrokeWidth = Length(value, where) },
                    "fill-opacity" => paint with { FillOpacity = Fraction(value, where) },
                    "stroke-opacity" => paint with { StrokeOpacity = Fraction(value, where) },
                    "opacity" => paint with { Opacity = Opacity * Fraction(value, where) },
                    "fill-rule" => paint with { FillRule = value == "evenodd" ? FillRule.EvenOdd : FillRule.NonZero },
                    "stroke-linecap" => paint with { Cap = value switch { "round" => LineCap.Round, "square" => LineCap.ProjectingSquare, _ => LineCap.Butt } },
                    "stroke-linejoin" => paint with { Join = value switch { "round" => LineJoin.Round, "bevel" => LineJoin.Bevel, _ => LineJoin.Miter } },
                    "stroke-miterlimit" => paint with { MiterLimit = Math.Max(1, Length(value, where)) },
                    "stroke-dasharray" => paint with { Dashes = value == "none" ? [] : [.. Numbers(value.Replace("px", "", StringComparison.Ordinal), where)] },
                    "visibility" => paint with { Visible = value switch { "hidden" or "collapse" => false, "visible" => true, _ => paint.Visible } },
                    _ => paint,
                };
            }

            return paint;
        }

        private static Color? ColorOf(string value, string at) =>
            value is "none" ? null : FoValues.Color(at, value) ?? null;

        private static double Fraction(string value, string at) =>
            Math.Clamp(FoValues.Number(value) ?? throw new FoException($"\"{value}\" is not a number from 0 to 1 (at {at})."), 0, 1);
    }

    /// <summary>
    /// A shape: its outline in its own user units, how it's painted, its transform to the svg's, and the clips it is
    /// drawn inside, outermost first, in the svg's user units.
    /// </summary>
    private sealed record Shape(List<Segment> Outline, Paint Paint, Matrix Transform, bool Open, IReadOnlyList<ClipRegion> Clips)
    {
        public void Draw(ContentBuilder output, Func<Color, Color> color)
        {
            // An open shape (line, polyline) isn't filled; nothing to paint, nothing drawn. Nor where a clip leaves nothing.
            Color? fill = Open ? null : Paint.Fill;
            Color? stroke = Paint.StrokeWidth > 0 ? Paint.Stroke : null;
            if ((fill is null && stroke is null) || Clips.Any(clip => clip.Outline.Count == 0))
            {
                return;
            }

            output.SaveState();
            foreach (ClipRegion clip in Clips)
            {
                Write(output, clip.Outline);
                output.Clip(clip.Rule).EndPath();
            }

            output.Transform(Transform.A, Transform.B, Transform.C, Transform.D, Transform.E, Transform.F);
            if (fill is { } f)
            {
                output.SetFillColor(color(f));
                if (Paint.FillOpacity * Paint.Opacity < 1)
                {
                    output.SetFillOpacity(Paint.FillOpacity * Paint.Opacity);
                }
            }

            if (stroke is { } s)
            {
                output.SetStrokeColor(color(s)).SetLineWidth(Paint.StrokeWidth).SetLineCap(Paint.Cap).SetLineJoin(Paint.Join).SetMiterLimit(Paint.MiterLimit);
                if (Paint.Dashes.Length > 0 && Paint.Dashes.Any(d => d > 0))
                {
                    output.SetLineDash(Paint.Dashes.Length % 2 == 0 ? Paint.Dashes : [.. Paint.Dashes, .. Paint.Dashes]);
                }

                if (Paint.StrokeOpacity * Paint.Opacity < 1)
                {
                    output.SetStrokeOpacity(Paint.StrokeOpacity * Paint.Opacity);
                }
            }

            Write(output, Outline);
            _ = (fill, stroke) switch
            {
                (not null, not null) => output.FillAndStroke(Paint.FillRule),
                (not null, null) => output.Fill(Paint.FillRule),
                _ => output.Stroke(),
            };
            output.RestoreState();
        }

        private static void Write(ContentBuilder output, List<Segment> outline)
        {
            foreach (Segment segment in outline)
            {
                double[] p = segment.Points;
                _ = segment.Op switch
                {
                    Op.Move => output.MoveTo(p[0], p[1]),
                    Op.Line => output.LineTo(p[0], p[1]),
                    Op.Curve => output.CurveTo(p[0], p[1], p[2], p[3], p[4], p[5]),
                    _ => output.ClosePath(),
                };
            }
        }
    }
}
