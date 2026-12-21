using System.Xml.Linq;
using PdfOmnibus.Content;
using PdfOmnibus.Images;

namespace PdfOmnibus.Fo;

/// <summary>
/// What an svg draws in a frame of its own: nested svg elements and symbols (SVG 1.1, 7.9 and 5.5), use (5.6), images
/// (5.7) and patterns (13.3), fitted by viewBox and preserveAspectRatio (7.7, 7.8).
/// </summary>
/// <remarks>
/// <para><b>use</b> draws the element it refers to again, which inherits the use element's paint; only elements of the
/// same svg can be referred to.</para>
/// <para><b>image</b> takes JPEG, PNG, BMP and TIFF given in the file as base64 data: URIs; links to other files are refused.</para>
/// <para><b>pattern</b> is drawn tile by tile, clipped to the shape it fills or to the area of the stroke it paints
/// (FoSvg.Stroke.cs). It isn't written as a PDF pattern (ISO 32000-1, 8.7.3): viewers draw thin lines between the tiles
/// of a turned one, stronger than between tiles drawn one by one. Gradients, and patterns on text or dashed strokes, are
/// refused by name.</para>
/// </remarks>
internal sealed partial class FoSvg
{
    private const int MaxDepth = 32;         // use and patterns inside one another; more leads back to itself
    private const int MaxElements = 1000000; // read in all, as use and patterns can multiply without end
    private const int MaxTiles = 250000;     // of a pattern in one shape: 4 pixels wide, they cover an A3 page twice
    private const int SizePerElement = 8;    // path segments or characters that count as an element where they repeat

    private readonly Dictionary<XElement, PdfImage> _images = [];

    /// <summary>preserveAspectRatio: where the content goes in what its frame has to spare (0 to 1), and how it is scaled.</summary>
    private readonly record struct Aspect(double X, double Y, bool Stretch, bool Slice)
    {
        // A value SVG doesn't know counts as none given, as in browsers: xMidYMid meet.
        public static Aspect Parse(string? text)
        {
            string[] words = [.. (text ?? "").Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Where(word => word != "defer")];
            string align = words.Length > 0 ? words[0] : "xMidYMid";
            if (align == "none")
            {
                return new Aspect(0, 0, Stretch: true, Slice: false);
            }

            return align.Length == 8 && Part(align[..4], "xMin", "xMid", "xMax") is { } x && Part(align[4..], "YMin", "YMid", "YMax") is { } y
                ? new Aspect(x, y, Stretch: false, Slice: words.Length > 1 && words[1] == "slice")
                : new Aspect(0.5, 0.5, Stretch: false, Slice: false);
        }

        private static double? Part(string text, string min, string mid, string max) => text == min ? 0 : text == mid ? 0.5 : text == max ? 1 : null;

        /// <summary>The transform that takes a box into a frame of this size at the origin.</summary>
        public Matrix Fit((double X, double Y, double Width, double Height) box, double width, double height)
        {
            double sx = width / box.Width, sy = height / box.Height;
            if (!Stretch)
            {
                sx = sy = Slice ? Math.Max(sx, sy) : Math.Min(sx, sy);
            }

            return new Matrix(sx, 0, 0, sy, ((width - (box.Width * sx)) * X) - (box.X * sx), ((height - (box.Height * sy)) * Y) - (box.Y * sy));
        }
    }

    private static (double X, double Y, double Width, double Height)? ViewBoxOf(XElement element, string at) =>
        Attribute(element, "viewBox") is not { } box ? null
        : Numbers(box, $"{at} viewBox") is [var x, var y, var width, var height] && width > 0 && height > 0 ? (x, y, width, height)
        : throw new FoException($"The svg's viewBox=\"{box}\" is not four numbers with a positive width and height (at {at}).");

    private static Matrix Moved(double x, double y) => new(1, 0, 0, 1, x, y);

    private static List<Segment> Frame(double x, double y, double width, double height) =>
        [new(Op.Move, [x, y]), new(Op.Line, [x + width, y]), new(Op.Line, [x + width, y + height]), new(Op.Line, [x, y + height]), new(Op.Close, [])];

    // Use elements and patterns that lead back to themselves are too deep, or too many.
    private void Count(long elements, int depth, string at)
    {
        _elements += elements;
        if (depth > MaxDepth || _elements > MaxElements)
        {
            throw new FoException($"The svg's use elements or patterns lead back to themselves, or repeat too often (at {at}).");
        }
    }

    private static string? Href(XElement element) => element.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value.Trim();

    // The element of this svg that href, or xlink:href, refers to as #id.
    private XElement Referenced(XElement element, string at)
    {
        string href = Href(element) ?? throw new FoException($"SVG <{element.Name.LocalName}> needs href (at {at}).");
        return !href.StartsWith('#') ? throw new FoException($"SVG <{element.Name.LocalName}> refers to \"{href}\" (at {at}); PdfOmnibus draws elements of the same svg only.")
            : _ids.TryGetValue(href[1..], out XElement? target) ? target
            : throw new FoException($"SVG <{element.Name.LocalName}> refers to {href}, which this svg doesn't have (at {at}).");
    }

    // ---------------------------------------------------------------- svg, symbol, use

    // An svg or symbol element: a frame at (x, y) with user units of its own in it. A use element that gives a size gives it.
    private void ReadFrame(XElement element, Dictionary<string, string> declared, Context context, XElement? use, string at)
    {
        double width = use is not null && Attribute(use, "width") is not null ? Across(use, "width", context, at) : Across(element, "width", context, at, context.Width);
        double height = use is not null && Attribute(use, "height") is not null ? Down(use, "height", context, at) : Down(element, "height", context, at, context.Height);
        if (width < 0 || height < 0)
        {
            throw new FoException($"The svg's width and height can't be negative (at {at}); SVG 1.1, 5.1.2.");
        }

        if (width == 0 || height == 0)
        {
            return; // which turns it off
        }

        Matrix placed = Moved(Across(element, "x", context, at, 0), Down(element, "y", context, at, 0)).Then(context.Matrix);
        IReadOnlyList<ClipRegion> clips = declared.GetValueOrDefault("overflow") is "visible" or "auto" ? context.Clips
            : [.. context.Clips, new ClipRegion(Transformed(Frame(0, 0, width, height), placed), FillRule.NonZero)];
        (double X, double Y, double Width, double Height)? box = ViewBoxOf(element, at);
        Matrix inside = box is { } view ? Aspect.Parse(Attribute(element, "preserveAspectRatio")).Fit(view, width, height).Then(placed) : placed;
        ReadChildren(element, context with { Matrix = inside, Clips = clips, Width = box?.Width ?? width, Height = box?.Height ?? height }, at);
    }

    private void ReadUse(XElement use, Context context, string at)
    {
        XElement target = Referenced(use, at);
        Matrix moved = Moved(Across(use, "x", context, at, 0), Down(use, "y", context, at, 0)).Then(context.Matrix);
        ReadElement(target, context with { Matrix = moved, Depth = context.Depth + 1 }, $"{at} #{Attribute(target, "id")}", use);
    }

    // ---------------------------------------------------------------- image

    private void ReadImage(XElement element, Context context, string at)
    {
        double width = Across(element, "width", context, at, context.Width), height = Down(element, "height", context, at, context.Height);
        if (width <= 0 || height <= 0 || !context.Paint.Visible)
        {
            return;
        }

        if (!_images.TryGetValue(element, out PdfImage? image))
        {
            _images[element] = image = ImageOf(element, at);
        }

        var aspect = Aspect.Parse(Attribute(element, "preserveAspectRatio"));
        Matrix placed = Moved(Across(element, "x", context, at, 0), Down(element, "y", context, at, 0)).Then(context.Matrix);
        IReadOnlyList<ClipRegion> clips = aspect.Slice ? [.. context.Clips, new ClipRegion(Transformed(Frame(0, 0, width, height), placed), FillRule.NonZero)] : context.Clips;

        // Its pixels run y down from the top, as user units do; a PDF image is drawn y up.
        Matrix pixels = new Matrix(1, 0, 0, -1, 0, image.Height).Then(aspect.Fit((0, 0, image.Width, image.Height), width, height)).Then(placed);
        _items.Add(new Picture(image, context.Paint.Opacity, pixels, clips));
    }

    private static PdfImage ImageOf(XElement element, string at)
    {
        string href = Href(element) ?? throw new FoException($"SVG <image> needs href (at {at}).");
        int comma = href.IndexOf(',', StringComparison.Ordinal);
        if (!href.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || comma < 0 || !href[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
        {
            throw new FoException($"SVG <image> refers to \"{(href.Length > 60 ? href[..60] + "..." : href)}\" (at {at}); PdfOmnibus draws images given as base64 data: URIs.");
        }

        try
        {
            return PdfImage.Load(Convert.FromBase64String(href[(comma + 1)..]));
        }
        catch (Exception e) when (e is FormatException or NotSupportedException or Parsing.PdfParseException)
        {
            throw new FoException($"The image can't be read (at {at}): {e.Message}", e);
        }
    }

    /// <summary>An image, its transform taking its pixels, y up, to the svg's user units.</summary>
    private sealed record Picture(PdfImage Image, double Opacity, Matrix Transform, IReadOnlyList<ClipRegion> Clips) : Item(Transform, Clips)
    {
        public override bool Shows => true;

        public override (double Left, double Top, double Right, double Bottom)? Bounds(Matrix to) =>
            FoSvg.Bounds(Transformed(Frame(0, 0, Image.Width, Image.Height), Transform.Then(to)));

        public override (double Left, double Top, double Right, double Bottom)? Painted => Bounds(Matrix.Identity);

        protected override void DrawInPlace(ContentBuilder output, Means means)
        {
            if (Opacity < 1)
            {
                output.SetFillOpacity(Opacity);
            }

            output.DrawImage(means.Image(Image), 0, 0, Image.Width, Image.Height);
        }
    }

    // ---------------------------------------------------------------- pattern

    // The tiles of a pattern that show in an area, a shape's inside or its stroke's, clipped to it, in the pattern's own
    // paint with this opacity. The area and the shape's outline are in its user units, which the context takes to the svg's.
    private void ReadPattern(string id, List<Segment> area, FillRule rule, List<Segment> outline, double opacity, Context context, string at)
    {
        string where = $"{at} #{id}";
        List<XElement> chain = PatternChain(id, at, where);
        (double Left, double Top, double Right, double Bottom) shape = Bounds(outline) ?? default;
        string? Given(string name) => chain.Select(p => Attribute(p, name)).FirstOrDefault(value => value is not null);
        bool InBox(string name, string fallback) => (Given(name) ?? fallback) switch
        {
            "objectBoundingBox" => true,
            "userSpaceOnUse" => false,
            var other => throw new FoException($"{name}=\"{other}\" is neither userSpaceOnUse nor objectBoundingBox (at {where})."),
        };

        // Where the first tile is: lengths, or fractions of the box around the shape.
        double boxWidth = shape.Right - shape.Left, boxHeight = shape.Bottom - shape.Top;
        bool inBox = InBox("patternUnits", "objectBoundingBox");
        double Side(string name, double box, double whole) => Given(name) is not { } text ? 0
            : inBox && !text.Trim().EndsWith('%') ? Length(text, $"{where} {name}") * box
            : Extent(text, inBox ? box : whole, $"{where} {name}");
        double x = Side("x", boxWidth, context.Width) + (inBox ? shape.Left : 0), y = Side("y", boxHeight, context.Height) + (inBox ? shape.Top : 0);
        double width = Side("width", boxWidth, context.Width), height = Side("height", boxHeight, context.Height);
        Matrix own = Given("patternTransform") is { } transform ? Transform(transform, where) : Matrix.Identity;
        bool overflows = chain.Select(p => Declared(p).GetValueOrDefault("overflow")).FirstOrDefault(value => value is not null) is "visible" or "auto";
        if (width <= 0 || height <= 0 || own.Inverse() is not { } back)
        {
            return; // no tile, nothing painted
        }

        List<(double X, double Y)> tiles = Tiles((x, y, width, height), area, own, back, overflows)
            ?? throw new FoException($"The pattern #{id} repeats more than {MaxTiles} times in a shape (at {at}).");

        // Its drawing inherits from where the pattern is, not from the shape (13.3).
        XElement content = chain.Find(p => p.Elements().Any()) ?? chain[0];
        Paint paint = Paint.Initial;
        foreach (XElement element in Lineage(content))
        {
            paint = paint.With(Declared(element), context.Diagonal, where);
        }

        paint = paint with { Opacity = opacity };
        (double X, double Y, double Width, double Height)? view = chain.Select(p => ViewBoxOf(p, where)).FirstOrDefault(box => box is not null);

        // It begins at the tile's corner, whatever its units, as browsers draw it. Antenna House differs where the units of the
        // tile and its content do, in a turned pattern with an x or y, and for a viewBox that doesn't begin at 0.
        Matrix units = view is { } v ? Aspect.Parse(Given("preserveAspectRatio")).Fit(v, width, height)
            : InBox("patternContentUnits", "userSpaceOnUse") ? new Matrix(boxWidth, 0, 0, boxHeight, 0, 0)
            : Matrix.Identity;
        Matrix drawing = units.Then(Moved(x, y));

        // One tile, read into items of its own, and what drawing the others costs.
        List<Item> outside = _items, tile = _items = [];
        long before = _elements;
        ReadChildren(content, new Context(paint, drawing, [], view?.Width ?? width, view?.Height ?? height, context.Depth + 1), where);
        _items = outside;
        long size = tile.Sum(item => (long)item.Size) + tile.SelectMany(item => item.Clips).Distinct().Sum(clip => (long)clip.Outline.Count);
        Count((_elements - before + (size / SizePerElement)) * Math.Max(tiles.Count - 1, 0), context.Depth, at);

        tile.RemoveAll(item => !item.Shows);
        if (tile.Count > 0 && tiles.Count > 0)
        {
            bool clipped = !overflows && !tile.TrueForAll(item => StaysIn(item, (x, y, x + width, y + height)));
            _items.Add(new Tiled(tile, tiles, clipped ? Frame(x, y, width, height) : null, own.Then(context.Matrix), [.. context.Clips, new ClipRegion(Transformed(area, context.Matrix), rule)]));
        }
    }

    // How far each tile that shows in an area is from the first one, in the pattern's units, which own takes to the area's
    // and back brings from there; null when there are more than may be drawn.
    private static List<(double X, double Y)>? Tiles((double X, double Y, double Width, double Height) first, List<Segment> area, Matrix own, Matrix back, bool overflows)
    {
        var tiles = new List<(double X, double Y)>();
        if (Bounds(area) is not { } shown || Bounds(Transformed(area, back)) is not { } grid)
        {
            return tiles;
        }

        // A tile that only rounding brings into the area is none: a millionth of a tile doesn't show.
        const double Rounding = 1e-6;
        double firstColumn = Math.Floor(((grid.Left - first.X) / first.Width) + Rounding), lastColumn = Math.Ceiling(((grid.Right - first.X) / first.Width) - Rounding) - 1;
        double firstRow = Math.Floor(((grid.Top - first.Y) / first.Height) + Rounding), rows = Math.Ceiling(((grid.Bottom - first.Y) / first.Height) - Rounding) - firstRow;
        if (!(rows <= MaxTiles))
        {
            return null;
        }

        // A turned pattern's grid goes around the area with room to spare. In each row, tiles whose own box misses the
        // area's are left out, unless what they draw may reach out of them.
        double halfWidth = ((Math.Abs(own.A) * first.Width) + (Math.Abs(own.C) * first.Height)) * (1 - Rounding) / 2;
        double halfHeight = ((Math.Abs(own.B) * first.Width) + (Math.Abs(own.D) * first.Height)) * (1 - Rounding) / 2;
        for (int i = 0; i < rows; i++)
        {
            double row = firstRow + i, from = firstColumn, to = lastColumn;
            if (!overflows)
            {
                var (x, y) = own.Apply(first.X + (first.Width / 2), first.Y + ((row + 0.5) * first.Height)); // the center of column 0
                (from, to) = Between(from, to, x, own.A * first.Width, shown.Left - halfWidth, shown.Right + halfWidth);
                (from, to) = Between(from, to, y, own.B * first.Width, shown.Top - halfHeight, shown.Bottom + halfHeight);
            }

            double columns = to - from + 1;
            if (!(tiles.Count + columns <= MaxTiles))
            {
                return null;
            }

            for (int j = 0; j < columns; j++) // counted, as adding 1 to a column far enough away changes nothing
            {
                tiles.Add(((from + j) * first.Width, row * first.Height));
            }
        }

        return tiles;
    }

    // Of the columns from one to another, those whose center is between two limits; it is at start in column 0, and moves by step.
    private static (double From, double To) Between(double from, double to, double start, double step, double least, double most)
    {
        if (Math.Abs(step) < 1e-9)
        {
            return start > least && start < most ? (from, to) : (0, -1);
        }

        double one = (least - start) / step, other = (most - start) / step;
        return (Math.Max(from, Math.Ceiling(Math.Min(one, other))), Math.Min(to, Math.Floor(Math.Max(one, other))));
    }

    // Whether an item, or one of the clips around it, is inside a frame, so that the frame needs no clip of its own. A
    // thousandth of the frame doesn't show, and the area of a curved stroke is only as exact.
    private static bool StaysIn(Item item, (double Left, double Top, double Right, double Bottom) frame)
    {
        double spareX = (frame.Right - frame.Left) / 1000, spareY = (frame.Bottom - frame.Top) / 1000;
        bool Inside((double Left, double Top, double Right, double Bottom)? box) => box is var (left, top, right, bottom)
            && left >= frame.Left - spareX && right <= frame.Right + spareX && top >= frame.Top - spareY && bottom <= frame.Bottom + spareY;
        return item.Clips.Any(clip => Inside(Bounds(clip.Outline))) || Inside(item.Painted);
    }

    /// <summary>
    /// The tiles of a pattern that show in a shape: what one tile draws, how far each of them is moved, and the frame they
    /// are clipped to, null when nothing in them leaves it. Without a clip, the edges where tiles meet show less in viewers.
    /// </summary>
    private sealed record Tiled(List<Item> Items, List<(double X, double Y)> Tiles, List<Segment>? Frame, Matrix Transform, IReadOnlyList<ClipRegion> Clips) : Item(Transform, Clips)
    {
        public override bool Shows => true;

        /// <summary>None: the shape it paints has the box.</summary>
        public override (double Left, double Top, double Right, double Bottom)? Bounds(Matrix to) => null;

        protected override void DrawInPlace(ContentBuilder output, Means means)
        {
            foreach (var (x, y) in Tiles)
            {
                output.SaveState().Transform(1, 0, 0, 1, x, y);
                if (Frame is not null)
                {
                    Write(output, Frame);
                    output.Clip(FillRule.NonZero).EndPath();
                }

                DrawItems(Items, output, means);
                output.RestoreState();
            }
        }
    }

    // A pattern, then those its href leads to, which give what it leaves out (13.3).
    private List<XElement> PatternChain(string id, string at, string where)
    {
        var chain = new List<XElement>();
        XElement? next = _ids.TryGetValue(id, out XElement? server) ? server : throw new FoException($"SVG paint refers to #{id}, which this svg doesn't have (at {at}).");
        while (next is not null)
        {
            if (next.Name.LocalName != "pattern")
            {
                throw new FoException($"SVG paint with #{id}, a <{next.Name.LocalName}>, isn't supported (at {at}); PdfOmnibus paints with colors and patterns.");
            }

            if (chain.Contains(next))
            {
                throw new FoException($"The pattern #{id} refers to itself (at {at}).");
            }

            chain.Add(next);
            next = Href(next) is null ? null : Referenced(next, where);
        }

        return chain;
    }
}
