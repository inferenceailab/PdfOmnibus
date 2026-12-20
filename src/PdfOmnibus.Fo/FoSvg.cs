using System.Globalization;
using System.Xml.Linq;
using PdfOmnibus.Content;

namespace PdfOmnibus.Fo;

/// <summary>
/// SVG, inline in fo:instream-foreign-object (XSL 1.1, 6.6.6), in a file an fo:external-graphic names
/// (<see cref="FoSvgFile"/>) or on its own (<see cref="SvgDrawing"/>): the part of
/// SVG 1.1 that draws shapes, text and images, read once and drawn as PDF paths, text and images. Its elements may be in
/// the SVG namespace or in none, as Antenna House accepts both.
/// </summary>
/// <remarks>
/// <para><b>Elements:</b> svg (width, height, viewBox, preserveAspectRatio), also inside one another, g, use, symbol,
/// image and pattern (FoSvg.Nested.cs), text and tspan (FoSvg.Text.cs), rect (with rx and ry), line, circle, ellipse,
/// polyline, polygon and path (every command, arcs included); title, desc and elements of other vocabularies are
/// skipped; what defs, symbol, pattern and clipPath (FoSvg.Clip.cs) hold is read only where something refers to it. Any
/// other element is refused by name.</para>
/// <para><b>Painting:</b> fill, fill-opacity, fill-rule, stroke, stroke-width, stroke-opacity, stroke-linecap,
/// stroke-linejoin, stroke-miterlimit, stroke-dasharray, stroke-dashoffset, opacity, transform, display, visibility and
/// clip-path, as attributes or in style, inherited through g as SVG inherits them. Colors are XSL-FO's: names, #rgb,
/// rgb(), and cmyk() and rgb-icc() for DeviceCMYK; and currentColor, the color property. Fill is black and stroke none unless set, as in
/// SVG. A font property PdfOmnibus can't draw is refused where text has it, not on a shape, where drawing programs write
/// them too.</para>
/// <para><b>Units:</b> a user unit is a CSS pixel (0.75pt); lengths may carry pt, pc, in, cm, mm or px, or be
/// percentages of the svg around them (7.10), or of the tile in a pattern, as Antenna House takes them. The drawing is
/// clipped to its viewport, as SVG clips an svg element.</para>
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

    private List<Item> _items = []; // what is read goes here: the drawing's, or those of a pattern's tile

    // The svg's elements by id, for clip-path, use and fill to refer to: the first of each id, wherever it is.
    private readonly Dictionary<string, XElement> _ids = new(StringComparer.Ordinal);
    private readonly XElement _root;
    private readonly Aspect _aspect;
    private long _elements; // read so far, again for each use and each tile of a pattern
    private Means? _means;

    private FoSvg(XElement root, double width, double height, (double X, double Y, double Width, double Height)? viewBox, Aspect aspect)
    {
        _root = root;
        Width = width;
        Height = height;
        ViewBox = viewBox;
        _aspect = aspect;
        foreach (XElement element in root.Descendants())
        {
            if (Attribute(element, "id") is { } id)
            {
                _ids.TryAdd(id, element);
            }
        }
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
    /// <param name="svg">The element.</param>
    /// <param name="path">Where it is, for messages.</param>
    /// <param name="area">What a file's width and height are percentages of, in points (<see cref="FoSvgFile"/>). Without it they are lengths.</param>
    /// <param name="css">Whether a file without a size of its own gets the one CSS gives an image (CSS 2.1, 10.3.2 and 10.6.2).</param>
    /// <exception cref="FoException">An element or value this reader doesn't know.</exception>
    public static FoSvg Read(XElement svg, string path, (double Width, double Height)? area = null, bool css = false)
    {
        (double X, double Y, double Width, double Height)? viewBox = ViewBoxOf(svg, $"{path}/svg");
        double? width = Side("width", area?.Width), height = Side("height", area?.Height);
        if (area is { } around && (width is null || height is null))
        {
            if (css && width is null && height is null)
            {
                (width, height) = (viewBox is null ? 300 : around.Width / PointsPerPixel, viewBox is null ? 150 : null);
            }

            (width, height) = (width, height, viewBox) switch
            {
                ({ } across, null, { } box) => (across, across * box.Height / box.Width),
                (null, { } down, { } box) => (down * box.Width / box.Height, down),
                _ => (width ?? around.Width / PointsPerPixel, height ?? around.Height / PointsPerPixel),
            };
        }

        // A side in pixels; null when the svg doesn't give it, and for CSS when it is a percentage.
        double? Side(string name, double? whole) => Attribute(svg, name) is not { } value ? null
            : whole is { } points && value.Trim().EndsWith('%') ? css ? null : Extent(value, points / PointsPerPixel, $"{path}/svg {name}")
            : Length(value, $"{path}/svg {name}");

        if (width < 0 || height < 0)
        {
            throw new FoException($"The svg's width and height can't be negative (at {path}); SVG 1.1, 5.1.2.");
        }

        double pixelsWide = width ?? viewBox?.Width ?? throw new FoException($"The svg has no width and no viewBox to size it (at {path}).");
        double pixelsHigh = height ?? viewBox?.Height ?? throw new FoException($"The svg has no height and no viewBox to size it (at {path}).");
        var drawing = new FoSvg(svg, pixelsWide * PointsPerPixel, pixelsHigh * PointsPerPixel, viewBox, Aspect.Parse(Attribute(svg, "preserveAspectRatio")));
        var context = new Context(Paint.Initial, Matrix.Identity, [], viewBox?.Width ?? pixelsWide, viewBox?.Height ?? pixelsHigh, Depth: 0);
        drawing.ReadChildren(svg, context.With(Declared(svg), $"{path}/svg"), $"{path}/svg");
        return drawing;
    }

    /// <summary>SVG's text takes its fonts from the formatter, and its images are gray when the formatter's are.</summary>
    public void Prepare(FoState state) => _means = new Means(color => color, state.Shade, state.Fonts);

    /// <summary>Draws the drawing into the box whose bottom-left corner is (x, y), scaled to its size.</summary>
    public void Draw(ContentBuilder output, double x, double y, double width, double height, Func<Color, Color> color) =>
        Draw(output, x, y, width, height, (_means ?? throw new InvalidOperationException("Prepare gives the drawing its fonts first.")) with { Color = color });

    /// <summary>Draws the drawing into the box whose bottom-left corner is (x, y), its text in these fonts.</summary>
    public void Draw(ContentBuilder output, double x, double y, double width, double height, FoFontSelector fonts) =>
        Draw(output, x, y, width, height, new Means(color => color, image => image, fonts));

    private void Draw(ContentBuilder output, double x, double y, double width, double height, Means means)
    {
        // A zero width or height disables rendering (SVG 1.1, 5.1.2), and an empty box shows nothing either.
        if (Width <= 0 || Height <= 0 || !(width > 0) || !(height > 0))
        {
            return;
        }

        // User units → points: the viewBox, or the svg's own size in pixels stretched over the box, y turned up.
        Matrix fit = ViewBox is { } box ? _aspect.Fit(box, width, height) : new Matrix(width * PointsPerPixel / Width, 0, 0, height * PointsPerPixel / Height, 0, 0);
        output.SaveStateAndClip(x, y, width, height);
        output.Transform(fit.A, 0, 0, -fit.D, x + fit.E, y + height - fit.F);
        DrawItems(_items, output, means);
        output.RestoreState();
    }

    // Each item inside the clips around it. Items in a row share the clips they have in common: a group of thousands of
    // shapes writes its clip path once.
    private static void DrawItems(List<Item> items, ContentBuilder output, Means means)
    {
        var open = new List<ClipRegion>(); // each in a state of its own
        foreach (Item item in items)
        {
            // Nothing to paint, or a clip that leaves nothing.
            if (!item.Shows || item.Clips.Any(clip => clip.Outline.Count == 0))
            {
                continue;
            }

            int shared = 0;
            while (shared < open.Count && shared < item.Clips.Count && ReferenceEquals(open[shared], item.Clips[shared]))
            {
                shared++;
            }

            for (; open.Count > shared; open.RemoveAt(open.Count - 1))
            {
                output.RestoreState();
            }

            foreach (ClipRegion clip in item.Clips.Skip(shared))
            {
                output.SaveState();
                Write(output, clip.Outline);
                output.Clip(clip.Rule).EndPath();
                open.Add(clip);
            }

            item.Draw(output, means);
        }

        foreach (ClipRegion _ in open)
        {
            output.RestoreState();
        }
    }

    /// <summary>What a drawing is drawn with: how its colors and its images are written (gray, perhaps), and its fonts.</summary>
    private sealed record Means(Func<Color, Color> Color, Func<Images.PdfImage, Images.PdfImage> Image, FoFontSelector Fonts);

    /// <summary>
    /// What an element is read in: the paint it inherits, the transform from its user units to the svg's, the clips
    /// around it, outermost first, the size percentages are of, and how many uses and patterns it is in.
    /// </summary>
    private readonly record struct Context(Paint Paint, Matrix Matrix, IReadOnlyList<ClipRegion> Clips, double Width, double Height, int Depth)
    {
        /// <summary>What a percentage is of when it goes neither across nor down, as a circle's radius (SVG 1.1, 7.10).</summary>
        public double Diagonal => Math.Sqrt(((Width * Width) + (Height * Height)) / 2);

        /// <summary>This context with the painting properties an element declares.</summary>
        public Context With(Dictionary<string, string> declared, string at) => this with { Paint = Paint.With(declared, Diagonal, at) };
    }

    private void ReadChildren(XElement parent, Context context, string path)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (XElement child in parent.Elements())
        {
            // Another vocabulary's data is left out, as SVG viewers and Antenna House leave it out (SVG 1.1, 23.1).
            string name = child.Name.LocalName;
            counts[name] = counts.GetValueOrDefault(name) + 1;
            if (!IsSvgName(child) || Skipped.Contains(name))
            {
                continue;
            }

            // Drawn only where something refers to them (SVG 1.1, 5.3.2, 5.5, 13.3, 14.3.5).
            string at = $"{path}/{name}[{counts[name]}]";
            if (name is "defs" or "clipPath" or "symbol" or "pattern" or "linearGradient" or "radialGradient" or "style")
            {
                RefuseStyleSheets(child, at);
                continue;
            }

            ReadElement(child, context, at);
        }
    }

    private static bool IsSvgName(XElement element) => element.Name.NamespaceName is "" or SvgNamespace;

    // An element and what is in it, as items to draw; use is the element that refers to it, if one does.
    private void ReadElement(XElement element, Context context, string at, XElement? use = null)
    {
        Count(1, context.Depth, at);

        // display="none" leaves the element out with everything in it (SVG 1.1, 11.5): not inherited, but nothing
        // under it is drawn, so it isn't read either.
        Dictionary<string, string> declared = Declared(element);
        if (declared.GetValueOrDefault("display") == "none")
        {
            return;
        }

        RefuseUndrawnReferences(declared, at);
        Context own = context.With(declared, at) with
        {
            Matrix = Attribute(element, "transform") is { } text ? Transform(text, at).Then(context.Matrix) : context.Matrix,
        };
        XElement? clipPath = ClipPathOf(declared, at);
        int first = _items.Count;
        switch (element.Name.LocalName)
        {
            case "g":
                ReadChildren(element, own, at);
                break;
            case "svg" or "symbol":
                ReadFrame(element, declared, own, use, at);
                break;
            case "use":
                ReadUse(element, own, at);
                break;
            case "image":
                ReadImage(element, own, at);
                break;
            case "text":
                ReadText(element, declared, own, at);
                break;
            default:
                ReadShape(element, own, at);
                break;
        }

        // An element's clip goes around what it draws, inside the clips around the element and outside those within it;
        // with objectBoundingBox units it needs the box around its items, so it is added once they are read.
        if (clipPath is not null && first < _items.Count)
        {
            List<ClipRegion> regions = Regions(clipPath, own, () => BoundsOf(first, own.Matrix), at);
            for (int i = first; i < _items.Count; i++)
            {
                _items[i] = _items[i] with { Clips = [.. context.Clips, .. regions, .. _items[i].Clips.Skip(context.Clips.Count)] };
            }
        }
    }

    private void ReadShape(XElement element, Context context, string at)
    {
        List<Segment> outline = Outline(element, context, at);
        Paint paint = context.Paint;
        if (outline.Count == 0 || !paint.Visible)
        {
            return;
        }

        paint.RefuseUnknownDashes(at);

        // The fill, then the stroke over it, whichever of the two a pattern paints. A gradient or pattern that would show nothing isn't looked at.
        bool flat = !HasInside(outline); // a line, or a path all on one
        if (paint.FillServer is { } fill && !flat)
        {
            ReadPattern(fill, outline, paint.FillRule, outline, paint.Opacity * paint.FillOpacity, context, $"{at} fill");
        }

        _items.Add(new Shape(outline, paint, flat, context.Matrix, context.Clips));
        if (paint.StrokeServer is { } stroke && paint.StrokeWidth > 0 && StrokeArea(outline, paint) is { Count: > 0 } area)
        {
            if (paint.Dashes.Any(d => d > 0))
            {
                throw new FoException($"A dashed SVG stroke with #{stroke} isn't supported (at {at}); PdfOmnibus dashes strokes in colors.");
            }

            ReadPattern(stroke, area, FillRule.NonZero, outline, paint.Opacity * paint.StrokeOpacity, context, $"{at} stroke");
        }
    }

    // A shape element's outline in its own user units, its percentages of the context's size.
    private static List<Segment> Outline(XElement element, Context context, string at) => element.Name.LocalName switch
    {
        "rect" => Rect(element, context, at),
        "line" => [new(Op.Move, [Across(element, "x1", context, at), Down(element, "y1", context, at)]), new(Op.Line, [Across(element, "x2", context, at), Down(element, "y2", context, at)])],
        "circle" => Circle(Across(element, "cx", context, at), Down(element, "cy", context, at), Number(element, "r", context.Diagonal, at)),
        "ellipse" => Ellipse(Across(element, "cx", context, at), Down(element, "cy", context, at), Across(element, "rx", context, at), Down(element, "ry", context, at)),
        "polyline" or "polygon" => Polygon(element, at, closed: element.Name.LocalName == "polygon"),
        "path" => FoSvgPath.Parse(Attribute(element, "d") ?? "", at),
        var name => throw new FoException($"SVG <{name}> isn't supported (at {at}); PdfOmnibus draws svg, g, use, symbol, rect, line, circle, ellipse, polyline, polygon, path, text and image, and clips to shapes."),
    };

    private static List<Segment> Rect(XElement rect, Context context, string at)
    {
        double x = Across(rect, "x", context, at, 0), y = Down(rect, "y", context, at, 0), w = Across(rect, "width", context, at), h = Down(rect, "height", context, at);
        double? rx = Attribute(rect, "rx") is null ? null : Across(rect, "rx", context, at), ry = Attribute(rect, "ry") is null ? null : Down(rect, "ry", context, at);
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

    private static List<Segment> Circle(double cx, double cy, double r) => Ellipse(cx, cy, r, r);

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

    // An element's length, or percentage of a whole: what is around it, across, down, or neither.
    private static double Number(XElement element, string name, double whole, string at, double? fallback = null) =>
        Attribute(element, name) is { } text ? Extent(text, whole, $"{at} {name}")
        : fallback ?? throw new FoException($"SVG <{element.Name.LocalName}> needs {name} (at {at}).");

    private static double Across(XElement element, string name, Context context, string at, double? fallback = null) => Number(element, name, context.Width, at, fallback);

    private static double Down(XElement element, string name, Context context, string at, double? fallback = null) => Number(element, name, context.Height, at, fallback);

    private static double Extent(string text, double whole, string at) => TryExtent(text, whole) ?? Length(text, at);

    private static double? TryExtent(string text, double whole) =>
        text.Trim() is var value && value.EndsWith('%') ? FoValues.Number(value[..^1]) / 100 * whole : TryLength(value);

    /// <summary>A length in user units (pixels): a number, or a number with an absolute unit.</summary>
    internal static double Length(string text, string at) => TryLength(text)
        ?? throw new FoException($"\"{text}\" is not an SVG length PdfOmnibus knows (at {at}): a number, or one in px, pt, pc, in, cm or mm.");

    private static double? TryLength(string text)
    {
        string value = text.Trim();
        int split = value.Length;
        while (split > 0 && char.IsAsciiLetter(value[split - 1]))
        {
            split--;
        }

        string unit = value[split..];
        return !double.TryParse(value[..split], NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? null
            : unit.Length == 0 ? number
            : Units.TryGetValue(unit, out double pixels) ? number * pixels
            : null;
    }

    // What a list holds, separated by commas or white space.
    private static string[] Values(string list) => list.Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Numbers separated by commas or white space, or by nothing before a sign: <c>10-5</c> is two.</summary>
    internal static double[] Numbers(string text, string at)
    {
        var numbers = new List<double>();
        foreach (string part in Values(text))
        {
            int start = 0;
            for (int i = 1; i <= part.Length; i++)
            {
                if (i == part.Length || (part[i] is '-' or '+' && part[i - 1] is not ('e' or 'E')))
                {
                    numbers.Add(double.TryParse(part[start..i], NumberStyles.Float, CultureInfo.InvariantCulture, out double n)
                        ? n : throw new FoException($"\"{part}\" is not a number (at {at})."));
                    start = i;
                }
            }
        }

        return [.. numbers];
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
    /// false for hidden or collapse; inherited, so a child can show again. FillServer and StrokeServer are the id of the
    /// pattern or gradient to paint with instead of a color; FillsCurrent and StrokesCurrent say the color is Current, the
    /// color property as written. UnknownOffset is a stroke-dashoffset that can't be read.
    /// </summary>
    private sealed record Paint(Color? Fill, Color? Stroke, double StrokeWidth, double FillOpacity, double StrokeOpacity, double Opacity,
        FillRule FillRule, LineCap Cap, LineJoin Join, double MiterLimit, double[] Dashes, double DashOffset, bool Visible, TextStyle Text,
        string? FillServer = null, string? StrokeServer = null, bool FillsCurrent = false, bool StrokesCurrent = false, string? Current = null, string? UnknownOffset = null)
    {
        public static Paint Initial { get; } =
            new(Content.Color.Gray(0), null, 1, 1, 1, 1, FillRule.NonZero, LineCap.Butt, LineJoin.Miter, 4, [], 0, Visible: true, TextStyle.Initial);

        // The painting properties an element declares, over what it inherits. Percentages are of the diagonal.
        public Paint With(Dictionary<string, string> declared, double diagonal, string at)
        {
            // The font size first: spacing in em is of it.
            Paint paint = declared.TryGetValue("font-size", out string? size) ? this with { Text = Text.With("font-size", size) } : this;

            // A group's opacity, which SVG applies to the group drawn as a whole, is multiplied into each shape's: the
            // same unless shapes of the group overlap.
            foreach (var (name, value) in declared)
            {
                // All of these but opacity are inherited anyway.
                if (name == "font-size" || (value == "inherit" && name != "opacity"))
                {
                    continue;
                }

                string where = $"{at} {name}";
                paint = name switch
                {
                    "color" => IsCurrent(value) ? paint : paint with { Current = value },
                    "fill" => paint with { Fill = ColorOf(value, where), FillServer = ServerOf(value, where), FillsCurrent = IsCurrent(value) },
                    "stroke" => paint with { Stroke = ColorOf(value, where), StrokeServer = ServerOf(value, where), StrokesCurrent = IsCurrent(value) },
                    "stroke-width" => paint with { StrokeWidth = Extent(value, diagonal, where) },
                    "fill-opacity" => paint with { FillOpacity = Fraction(value, where) },
                    "stroke-opacity" => paint with { StrokeOpacity = Fraction(value, where) },
                    "opacity" => paint with { Opacity = Opacity * Fraction(value, where) },
                    "fill-rule" => paint with { FillRule = value == "evenodd" ? FillRule.EvenOdd : FillRule.NonZero },
                    "stroke-linecap" => paint with { Cap = value switch { "round" => LineCap.Round, "square" => LineCap.ProjectingSquare, _ => LineCap.Butt } },
                    "stroke-linejoin" => paint with { Join = value switch { "round" => LineJoin.Round, "bevel" => LineJoin.Bevel, _ => LineJoin.Miter } },
                    "stroke-miterlimit" => paint with { MiterLimit = Math.Max(1, Length(value, where)) },
                    "stroke-dasharray" => paint with { Dashes = value == "none" ? [] : [.. Values(value).Select(dash => Extent(dash, diagonal, where))] },
                    "stroke-dashoffset" => TryExtent(value, diagonal) is { } offset ? paint with { DashOffset = offset, UnknownOffset = null } : paint with { UnknownOffset = value },
                    "visibility" => paint with { Visible = value switch { "hidden" or "collapse" => false, "visible" => true, _ => paint.Visible } },
                    _ => paint.Text.With(name, value) is var text && !ReferenceEquals(text, paint.Text) ? paint with { Text = text } : paint,
                };
            }

            if (paint.FillsCurrent || paint.StrokesCurrent)
            {
                Color? current = paint.Current is { } color ? ColorOf(color, $"{at} color") : Initial.Fill;
                paint = paint with { Fill = paint.FillsCurrent ? current : paint.Fill, Stroke = paint.StrokesCurrent ? current : paint.Stroke };
            }

            return paint;
        }

        /// <summary>Refuses a stroke-dashoffset that can't be read where a dashed line has it.</summary>
        public void RefuseUnknownDashes(string at)
        {
            if (UnknownOffset is not null && Stroke is not null && StrokeWidth > 0 && Dashes.Any(d => d > 0))
            {
                throw new FoException($"A dashed SVG stroke with stroke-dashoffset=\"{UnknownOffset}\" isn't supported (at {at}).");
            }
        }

        /// <summary>Sets the colors, opacities and line style to paint with.</summary>
        public void Set(ContentBuilder output, Func<Color, Color> color, Color? fill, Color? stroke)
        {
            if (fill is { } f)
            {
                output.SetFillColor(color(f));
                if (FillOpacity * Opacity < 1)
                {
                    output.SetFillOpacity(FillOpacity * Opacity);
                }
            }

            if (stroke is { } s)
            {
                output.SetStrokeColor(color(s)).SetLineWidth(StrokeWidth).SetLineCap(Cap).SetLineJoin(Join).SetMiterLimit(MiterLimit);
                if (Dashes.Any(d => d > 0))
                {
                    // An odd number of lengths is repeated (11.4), and PDF takes no negative offset.
                    double[] dashes = Dashes.Length % 2 == 0 ? Dashes : [.. Dashes, .. Dashes];
                    double length = dashes.Sum();
                    output.SetLineDash(dashes, ((DashOffset % length) + length) % length);
                }

                if (StrokeOpacity * Opacity < 1)
                {
                    output.SetStrokeOpacity(StrokeOpacity * Opacity);
                }
            }
        }

        private static bool IsCurrent(string value) => value.Trim().Equals("currentColor", StringComparison.OrdinalIgnoreCase);

        private static bool IsUrl(string value) => value.TrimStart().StartsWith("url(", StringComparison.Ordinal);

        // The id in fill="url(#id)"; null for a color.
        private static string? ServerOf(string value, string at) =>
            !IsUrl(value) ? null
            : ClipReference().Match(value.Trim()) is { Success: true } reference ? reference.Groups[1].Value
            : throw new FoException($"\"{value}\" isn't url(#id) of something in this svg (at {at}).");

        private static Color? ColorOf(string value, string at) =>
            value is "none" || IsCurrent(value) || IsUrl(value) ? null : FoValues.Color(at, value);

        private static double Fraction(string value, string at) =>
            Math.Clamp(FoValues.Number(value) ?? throw new FoException($"\"{value}\" is not a number from 0 to 1 (at {at})."), 0, 1);
    }

    /// <summary>Something to draw: its transform to the svg's user units, and the clips it is drawn inside, outermost first, in those units.</summary>
    private abstract record Item(Matrix Transform, IReadOnlyList<ClipRegion> Clips)
    {
        /// <summary>Whether there is anything to paint.</summary>
        public abstract bool Shows { get; }

        /// <summary>The box around its geometry, its transform and then <paramref name="to"/> applied.</summary>
        public abstract (double Left, double Top, double Right, double Bottom)? Bounds(Matrix to);

        /// <summary>The box around all it paints, its stroke too, its transform applied; null when that isn't known.</summary>
        public virtual (double Left, double Top, double Right, double Bottom)? Painted => null;

        /// <summary>How much there is to write of it: path segments or characters.</summary>
        public virtual int Size => 0;

        public void Draw(ContentBuilder output, Means means)
        {
            output.SaveState();
            if (Transform != Matrix.Identity)
            {
                output.Transform(Transform.A, Transform.B, Transform.C, Transform.D, Transform.E, Transform.F);
            }

            DrawInPlace(output, means);
            output.RestoreState();
        }

        /// <summary>Draws it in its own user units, in a graphics state of its own.</summary>
        protected abstract void DrawInPlace(ContentBuilder output, Means means);
    }

    /// <summary>
    /// A shape: its outline in its own user units and how it's painted. A flat one, without an inside, isn't filled: PDF
    /// viewers would draw a thin line there, browsers draw nothing.
    /// </summary>
    private sealed record Shape(List<Segment> Outline, Paint Paint, bool Flat, Matrix Transform, IReadOnlyList<ClipRegion> Clips) : Item(Transform, Clips)
    {
        private Color? Fill => Flat ? null : Paint.Fill;

        private Color? Stroke => Paint.StrokeWidth > 0 ? Paint.Stroke : null;

        public override bool Shows => Fill is not null || Stroke is not null;

        public override (double Left, double Top, double Right, double Bottom)? Bounds(Matrix to) => FoSvg.Bounds(Transformed(Outline, Transform.Then(to)));

        public override (double Left, double Top, double Right, double Bottom)? Painted
        {
            get
            {
                List<Segment> painted = Fill is null ? [] : [.. Outline];
                if (Stroke is not null)
                {
                    painted.AddRange(StrokeArea(Outline, Paint));
                    if (Outline.Exists(segment => segment.Op == Op.Curve) && FoSvg.Bounds(Outline) is var (left, top, right, bottom))
                    {
                        // The stroke's area takes a curve as lines, which fall short of where it turns: half a width out.
                        double half = Paint.StrokeWidth / 2;
                        painted.AddRange(Frame(left - half, top - half, right - left + Paint.StrokeWidth, bottom - top + Paint.StrokeWidth));
                    }
                }

                return FoSvg.Bounds(Transformed(painted, Transform));
            }
        }

        public override int Size => Outline.Count;

        protected override void DrawInPlace(ContentBuilder output, Means means)
        {
            Paint.Set(output, means.Color, Fill, Stroke);
            Write(output, Outline);
            _ = (Fill, Stroke) switch
            {
                (not null, not null) => output.FillAndStroke(Paint.FillRule),
                (not null, null) => output.Fill(Paint.FillRule),
                _ => output.Stroke(),
            };
        }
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
