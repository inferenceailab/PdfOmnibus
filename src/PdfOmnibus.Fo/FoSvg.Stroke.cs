using PdfOmnibus.Content;

namespace PdfOmnibus.Fo;

/// <summary>
/// The area a stroke covers (SVG 1.1, 11.4), as an outline to clip to: a pattern that paints a stroke is drawn inside it.
/// </summary>
/// <remarks>
/// The area is put together from a box for each line, a shape for each join and cap, all winding the same way, so that
/// under the nonzero rule they are their union. Curves are taken as short lines.
/// </remarks>
internal sealed partial class FoSvg
{
    private const int CurveSteps = 16; // lines a curve is taken as: within 0.1% of its size

    private static List<Segment> StrokeArea(List<Segment> outline, Paint paint)
    {
        double half = paint.StrokeWidth / 2;
        var area = new List<Segment>();
        foreach (var (points, closed) in Lines(outline))
        {
            int lines = closed ? points.Count : points.Count - 1;
            for (int i = 0; i < lines; i++)
            {
                (double X, double Y) from = points[i], to = points[(i + 1) % points.Count], along = Direction(from, to);
                double before = paint.Cap == LineCap.ProjectingSquare && !closed && i == 0 ? half : 0;
                double after = paint.Cap == LineCap.ProjectingSquare && !closed && i == lines - 1 ? half : 0;
                from = (from.X - (along.X * before), from.Y - (along.Y * before));
                to = (to.X + (along.X * after), to.Y + (along.Y * after));
                (double X, double Y) side = (-along.Y * half, along.X * half);
                AddPolygon(area, (from.X + side.X, from.Y + side.Y), (to.X + side.X, to.Y + side.Y), (to.X - side.X, to.Y - side.Y), (from.X - side.X, from.Y - side.Y));
            }

            for (int i = closed ? 0 : 1; i < lines; i++)
            {
                AddJoin(area, points[(i + points.Count - 1) % points.Count], points[i], points[(i + 1) % points.Count], half, paint);
            }

            if (!closed && paint.Cap == LineCap.Round)
            {
                area.AddRange(Ellipse(points[0].X, points[0].Y, half, half));
                area.AddRange(Ellipse(points[^1].X, points[^1].Y, half, half));
            }
        }

        return area;
    }

    // What fills the gap outside the corner where two lines meet.
    private static void AddJoin(List<Segment> area, (double X, double Y) from, (double X, double Y) corner, (double X, double Y) to, double half, Paint paint)
    {
        (double X, double Y) into = Direction(from, corner), outOf = Direction(corner, to);
        double turn = (into.X * outOf.Y) - (into.Y * outOf.X), same = (into.X * outOf.X) + (into.Y * outOf.Y); // sine and cosine
        if (Math.Abs(turn) < 1e-9 && same > 0)
        {
            return; // straight on
        }

        if (paint.Join == LineJoin.Round)
        {
            area.AddRange(Ellipse(corner.X, corner.Y, half, half));
            return;
        }

        double outside = turn > 0 ? -half : half;
        (double X, double Y) first = (corner.X - (into.Y * outside), corner.Y + (into.X * outside)), second = (corner.X - (outOf.Y * outside), corner.Y + (outOf.X * outside));

        // The miter's length over the line's width is 1 / cos(half the turn); beyond the limit the corner is cut (11.4).
        double ratio = 1 / Math.Sqrt(Math.Max((1 + same) / 2, 1e-12));
        if (paint.Join == LineJoin.Miter && ratio <= paint.MiterLimit)
        {
            double reach = outside / (1 + same);
            AddPolygon(area, corner, first, (corner.X - ((into.Y + outOf.Y) * reach), corner.Y + ((into.X + outOf.X) * reach)), second);
        }
        else
        {
            AddPolygon(area, corner, first, second);
        }
    }

    // A polygon, its points in the order that winds as Ellipse does.
    private static void AddPolygon(List<Segment> area, params (double X, double Y)[] points)
    {
        double twice = points.Select((p, i) => points[(i + 1) % points.Length] is var next ? (p.X * next.Y) - (next.X * p.Y) : 0).Sum();
        IEnumerable<(double X, double Y)> order = twice < 0 ? Enumerable.Reverse(points) : points;
        area.AddRange(order.Select((p, i) => new Segment(i == 0 ? Op.Move : Op.Line, [p.X, p.Y])));
        area.Add(new Segment(Op.Close, []));
    }

    // Whether a fill of the outline shows: one of its subpaths isn't all on one straight line. A curve is on a line when its
    // four points are.
    private static bool HasInside(List<Segment> outline)
    {
        (double X, double Y) start = default;
        (double X, double Y)? along = null; // the subpath's direction, once it has a second point
        foreach (Segment segment in outline)
        {
            double[] p = segment.Points;
            if (segment.Op is Op.Move or Op.Close)
            {
                (start, along) = (segment.Op == Op.Move ? (p[0], p[1]) : start, null); // what follows a close starts where the subpath did
                continue;
            }

            for (int i = 0; i + 1 < p.Length; i += 2)
            {
                (double X, double Y) point = (p[i], p[i + 1]);
                if (along is not var (x, y))
                {
                    along = point == start ? null : Direction(start, point);
                }
                else if (!(Math.Abs(((point.X - start.X) * y) - ((point.Y - start.Y) * x)) <= 1e-9))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static (double X, double Y) Direction((double X, double Y) from, (double X, double Y) to)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y, length = Math.Sqrt((dx * dx) + (dy * dy));
        return (dx / length, dy / length);
    }

    // An outline's subpaths as points joined by lines, no two in a row the same; subpaths without a line are left out.
    private static List<(List<(double X, double Y)> Points, bool Closed)> Lines(List<Segment> outline)
    {
        var subpaths = new List<(List<(double X, double Y)> Points, bool Closed)>();
        var points = new List<(double X, double Y)>();
        void Add(double x, double y)
        {
            if (points.Count == 0 || points[^1] != (x, y))
            {
                points.Add((x, y));
            }
        }

        void End(bool closed)
        {
            if (closed && points.Count > 1 && points[0] == points[^1])
            {
                points.RemoveAt(points.Count - 1);
            }

            if (points.Count > 1)
            {
                subpaths.Add((points, closed));
            }
        }

        foreach (Segment segment in outline)
        {
            double[] p = segment.Points;
            switch (segment.Op)
            {
                case Op.Move:
                    End(closed: false);
                    points = [(p[0], p[1])];
                    break;
                case Op.Line:
                    Add(p[0], p[1]);
                    break;
                case Op.Curve:
                    (double x, double y) = points[^1];
                    for (int i = 1; i <= CurveSteps; i++)
                    {
                        Add(Cubic(x, p[0], p[2], p[4], (double)i / CurveSteps), Cubic(y, p[1], p[3], p[5], (double)i / CurveSteps));
                    }

                    break;
                default:
                    (double X, double Y) start = points[0];
                    End(closed: true);
                    points = [start]; // what follows a close starts where the subpath did
                    break;
            }
        }

        End(closed: false);
        return subpaths;
    }
}
