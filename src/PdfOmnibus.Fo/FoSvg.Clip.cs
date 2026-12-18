using System.Text.RegularExpressions;
using System.Xml.Linq;
using PdfOmnibus.Content;

namespace PdfOmnibus.Fo;

/// <summary>
/// Clipping paths (SVG 1.1, 14.3): clip-path="url(#id)" on a shape or a group draws it only inside the shapes of that
/// clipPath element, wherever it is in the svg, in defs or not.
/// </summary>
/// <remarks>
/// <para>A clipPath's children are rect, circle, ellipse, polyline, polygon and path, or a use of one, each with its
/// transform and clip-rule (inherited from the clipPath); a hidden child (display or visibility) adds nothing, nor a line, which has
/// no inside. clipPathUnits is userSpaceOnUse, the user units of the element clipped, or objectBoundingBox, the box
/// around that element's geometry; the clipPath's own transform applies inside those units. clip-path on a clipPath
/// intersects its region with another one.</para>
/// <para>Each region becomes one PDF clipping path (<c>W n</c>, or <c>W* n</c> for evenodd; ISO 32000-1, 8.5.4) in the
/// svg's user units, around the shape's drawing. Regions nest by intersecting, as SVG nests them. A clipPath of several
/// children clips to their outlines together under the nonzero rule: their union, unless two overlap winding opposite
/// ways. clip-path on a child of a clipPath, and references to other files, are refused by name.</para>
/// </remarks>
internal sealed partial class FoSvg
{
    private const int MaxClipDepth = 16; // a clipPath whose clip-path leads back to itself ends here

    /// <summary>A clipping region in the svg's user units: one path, clipped to with its rule. No segments: nothing shows.</summary>
    private sealed record ClipRegion(List<Segment> Outline, FillRule Rule);

    // The clipPath element clip-path refers to: url(#id) with or without quotes; none for none or no clip-path.
    private XElement? ClipPathOf(Dictionary<string, string> declared, string at)
    {
        if (declared.GetValueOrDefault("clip-path")?.Trim() is not { } value || value == "none")
        {
            return null;
        }

        Match reference = ClipReference().Match(value);
        if (!reference.Success)
        {
            throw new FoException($"clip-path=\"{value}\" isn't url(#id) of a clipPath in this svg (at {at}).");
        }

        string id = reference.Groups[1].Value;
        return !_ids.TryGetValue(id, out XElement? element)
            ? throw new FoException($"clip-path refers to #{id}, which this svg doesn't have (at {at}).")
            : element.Name.LocalName == "clipPath"
                ? element
                : throw new FoException($"clip-path refers to #{id}, a <{element.Name.LocalName}>, not a <clipPath> (at {at}).");
    }

#if NET
    [GeneratedRegex(ClipReferenceText)]
    private static partial Regex ClipReference();
#else
    private static readonly Regex ClipReferenceRegex = new(ClipReferenceText, RegexOptions.Compiled);

    private static Regex ClipReference() => ClipReferenceRegex;
#endif

    private const string ClipReferenceText = @"^url\(\s*['""]?#([^'""\s)]+)['""]?\s*\)$";

    /// <summary>
    /// The regions a clipPath clips an element to: its own, then those of the clipPath's clip-path. <paramref name="space"/>
    /// is the element's own context, which takes its user units to the svg's; <paramref name="bounds"/> gives the box
    /// around the element's geometry in its user units, for objectBoundingBox.
    /// </summary>
    private List<ClipRegion> Regions(XElement clipPath, Context space, Func<(double Left, double Top, double Right, double Bottom)?> bounds, string at, int depth = 0)
    {
        if (depth > MaxClipDepth)
        {
            throw new FoException($"The clipPath #{Attribute(clipPath, "id")} clips itself through clip-path (at {at}).");
        }

        string where = $"{at} clip-path #{Attribute(clipPath, "id")}";
        Matrix? units = (Attribute(clipPath, "clipPathUnits") ?? "userSpaceOnUse") switch
        {
            "userSpaceOnUse" => space.Matrix,
            "objectBoundingBox" => bounds() is var (left, top, right, bottom) && right > left && bottom > top
                ? new Matrix(right - left, 0, 0, bottom - top, left, top).Then(space.Matrix)
                : null, // a box without area: nothing shows (14.3.5)
            var other => throw new FoException($"clipPathUnits=\"{other}\" is neither userSpaceOnUse nor objectBoundingBox (at {where})."),
        };

        Dictionary<string, string> declared = Declared(clipPath);
        var parts = new List<(List<Segment> Outline, FillRule Rule)>();
        if (units is { } inside)
        {
            Matrix content = Attribute(clipPath, "transform") is { } transform ? Transform(transform, where).Then(inside) : inside;

            // A clipPath inherits from its own ancestors, not from the element it clips (14.3.5): clip-rule and
            // visibility as set from the svg down to it.
            FillRule inherited = FillRule.NonZero;
            bool visible = true;
            foreach (XElement element in Lineage(clipPath))
            {
                Dictionary<string, string> set = Declared(element);
                inherited = Rule(set, inherited);
                visible = Visibility(set, visible);
            }

            foreach (XElement child in clipPath.Elements())
            {
                string name = child.Name.LocalName, part = $"{where}/{name}";
                Dictionary<string, string> own = Declared(child);
                if (Skipped.Contains(name) || own.GetValueOrDefault("display") == "none" || !Visibility(own, visible))
                {
                    continue;
                }

                if (own.GetValueOrDefault("clip-path")?.Trim() is { } nested && nested != "none")
                {
                    throw new FoException($"clip-path on an element inside a clipPath isn't supported (at {part}).");
                }

                XElement shape = child;
                Matrix matrix = Attribute(child, "transform") is { } text ? Transform(text, part).Then(content) : content;
                FillRule rule = Rule(own, inherited);
                if (name == "use")
                {
                    // The shape it refers to, moved by x and y, with the transform and clip-rule of both (14.3.5).
                    shape = Referenced(child, part);
                    part = $"{part} #{Attribute(shape, "id")}";
                    matrix = Moved(Across(child, "x", space, part, 0), Down(child, "y", space, part, 0)).Then(matrix);
                    matrix = Attribute(shape, "transform") is { } its ? Transform(its, part).Then(matrix) : matrix;
                    rule = Rule(Declared(shape), rule);
                }

                List<Segment> outline = Outline(shape, space, part);
                if (shape.Name.LocalName != "line" && outline.Count > 0)
                {
                    parts.Add((Transformed(outline, matrix), rule));
                }
            }
        }

        // One child: its outline and rule. Several: their union, as one path under the nonzero rule.
        List<ClipRegion> regions = [parts switch
        {
            [] => new ClipRegion([], FillRule.NonZero),
            [var (outline, rule)] => new ClipRegion(outline, rule),
            _ => new ClipRegion([.. parts.SelectMany(p => p.Outline)], FillRule.NonZero),
        }];
        if (ClipPathOf(declared, where) is { } next)
        {
            regions.AddRange(Regions(next, space, bounds, at, depth + 1));
        }

        return regions;
    }

    // The outermost svg element, down to this one.
    private List<XElement> Lineage(XElement element)
    {
        var lineage = new List<XElement>();
        for (XElement? at = element; at is not null; at = at.Parent)
        {
            lineage.Add(at);
            if (at == _root)
            {
                break;
            }
        }

        lineage.Reverse();
        return lineage;
    }

    private static bool Visibility(Dictionary<string, string> declared, bool inherited) => declared.GetValueOrDefault("visibility") switch
    {
        "hidden" or "collapse" => false,
        "visible" => true,
        _ => inherited,
    };

    private static FillRule Rule(Dictionary<string, string> declared, FillRule inherited) => declared.GetValueOrDefault("clip-rule") switch
    {
        "evenodd" => FillRule.EvenOdd,
        "nonzero" => FillRule.NonZero,
        _ => inherited,
    };

    // An outline with every point moved by the transform: a Bézier curve's control points move with it, so it stays exact.
    private static List<Segment> Transformed(List<Segment> outline, Matrix matrix) =>
    [
        .. outline.Select(segment =>
        {
            double[] points = new double[segment.Points.Length];
            for (int i = 0; i + 1 < points.Length; i += 2)
            {
                (points[i], points[i + 1]) = matrix.Apply(segment.Points[i], segment.Points[i + 1]);
            }

            return segment with { Points = points };
        }),
    ];

    // The box around the items read since first, in the user units of the element they are in (whose transform to the svg's is group).
    private (double Left, double Top, double Right, double Bottom)? BoundsOf(int first, Matrix group)
    {
        if (group.Inverse() is not { } back)
        {
            return null;
        }

        (double Left, double Top, double Right, double Bottom)? box = null;
        for (int i = first; i < _items.Count; i++)
        {
            if (_items[i].Bounds(back) is var (left, top, right, bottom))
            {
                box = box is var (l, t, r, b) ? (Math.Min(l, left), Math.Min(t, top), Math.Max(r, right), Math.Max(b, bottom)) : (left, top, right, bottom);
            }
        }

        return box;
    }

    /// <summary>
    /// The box around an outline's geometry (SVG 1.1's bounding box, strokes left out): its points, and where each curve
    /// turns, found where its derivative is zero, not its control points.
    /// </summary>
    private static (double Left, double Top, double Right, double Bottom)? Bounds(List<Segment> outline)
    {
        double left = double.PositiveInfinity, top = double.PositiveInfinity, right = double.NegativeInfinity, bottom = double.NegativeInfinity;
        void Add(double x, double y)
        {
            (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x), Math.Min(top, y), Math.Max(bottom, y));
        }

        (double X, double Y) current = (0, 0);
        foreach (Segment segment in outline)
        {
            double[] p = segment.Points;
            switch (segment.Op)
            {
                case Op.Move or Op.Line:
                    current = (p[0], p[1]);
                    Add(p[0], p[1]);
                    break;
                case Op.Curve:
                    foreach (double t in Turns(current.X, p[0], p[2], p[4]).Concat(Turns(current.Y, p[1], p[3], p[5])))
                    {
                        Add(Cubic(current.X, p[0], p[2], p[4], t), Cubic(current.Y, p[1], p[3], p[5], t));
                    }

                    current = (p[4], p[5]);
                    Add(p[4], p[5]);
                    break;
            }
        }

        return double.IsFinite(left) ? (left, top, right, bottom) : null;
    }

    private static double Cubic(double p0, double p1, double p2, double p3, double t)
    {
        double u = 1 - t;
        return (u * u * u * p0) + (3 * u * u * t * p1) + (3 * u * t * t * p2) + (t * t * t * p3);
    }

    // Where a cubic's coordinate turns, strictly between its ends: the roots of its derivative, a t² + b t + c.
    private static IEnumerable<double> Turns(double p0, double p1, double p2, double p3)
    {
        double a = p3 - (3 * p2) + (3 * p1) - p0, b = 2 * (p2 - (2 * p1) + p0), c = p1 - p0;
        double[] roots = Math.Abs(a) < 1e-12
            ? Math.Abs(b) < 1e-12 ? [] : [-c / b]
            : ((b * b) - (4 * a * c)) is var d && d >= 0 ? [(-b + Math.Sqrt(d)) / (2 * a), (-b - Math.Sqrt(d)) / (2 * a)] : [];
        return roots.Where(t => t is > 0 and < 1);
    }

    // What defs may hold for these properties isn't drawn; a shape that uses it is refused, not drawn without it.
    private static void RefuseUndrawnReferences(Dictionary<string, string> declared, string at)
    {
        foreach (string property in (string[])["mask", "filter", "marker", "marker-start", "marker-mid", "marker-end"])
        {
            if (declared.GetValueOrDefault(property)?.Trim() is { } value && value != "none")
            {
                throw new FoException($"SVG {property}=\"{value}\" isn't supported (at {at}); PdfOmnibus draws fills, strokes and clip paths.");
            }
        }
    }

    // CSS in an svg would restyle its shapes; PdfOmnibus reads style attributes only, so a style sheet is refused, not ignored.
    private static void RefuseStyleSheets(XElement element, string at)
    {
        if (element.DescendantsAndSelf().Any(e => e.Name.LocalName == "style" && !string.IsNullOrWhiteSpace(e.Value)))
        {
            throw new FoException($"SVG <style> isn't supported (at {at}); give the properties as attributes or in style attributes.");
        }
    }
}
