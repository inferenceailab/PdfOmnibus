namespace PdfOmnibus.Redaction;

/// <summary>
/// An area whose content a redaction removes: a convex polygon in the page's user space, counterclockwise. A
/// quadrilateral of /QuadPoints becomes the hull of its four corners, whatever order a tool wrote them in.
/// </summary>
/// <remarks>
/// <para>What lies outside a convex polygon splits into one convex region per edge: outside edge i and inside the
/// edges before it. The regions don't overlap, so a filled shape cut into its parts in each, with the same fill rule,
/// fills what it filled before, less the area (Sutherland and Hodgman's clipping keeps a shape's winding numbers
/// inside each half-plane it clips to).</para>
/// </remarks>
internal sealed class RedactedArea
{
    private const double Epsilon = 1e-9;

    public RedactedArea(IEnumerable<(double X, double Y)> corners)
    {
        Points = Hull(corners);
        if (Points.Count < 3)
        {
            throw new ArgumentException("A redacted area needs three corners that aren't on one line.", nameof(corners));
        }

        Left = Points.Min(p => p.X);
        Right = Points.Max(p => p.X);
        Bottom = Points.Min(p => p.Y);
        Top = Points.Max(p => p.Y);
    }

    /// <summary>The corners, counterclockwise.</summary>
    public IReadOnlyList<(double X, double Y)> Points { get; }

    public double Left { get; }

    public double Bottom { get; }

    public double Right { get; }

    public double Top { get; }

    /// <summary>
    /// The area grown by <paramref name="distance"/> on every side: each edge moved out, corners where the moved edges
    /// meet. It holds every point that near the area, and a little more at its corners.
    /// </summary>
    public RedactedArea Grown(double distance)
    {
        if (distance <= 0)
        {
            return this;
        }

        int n = Points.Count;
        var moved = new (double X, double Y)[n][];
        for (int i = 0; i < n; i++)
        {
            var (a, b) = (Points[i], Points[(i + 1) % n]);
            double length = Math.Sqrt(((b.X - a.X) * (b.X - a.X)) + ((b.Y - a.Y) * (b.Y - a.Y)));
            var (nx, ny) = ((b.Y - a.Y) / length * distance, -(b.X - a.X) / length * distance); // outward: right of a→b
            moved[i] = [(a.X + nx, a.Y + ny), (b.X + nx, b.Y + ny)];
        }

        var corners = new List<(double X, double Y)>(n);
        for (int i = 0; i < n; i++)
        {
            var (p, q) = (moved[(i + n - 1) % n], moved[i]);
            var (d1x, d1y, d2x, d2y) = (p[1].X - p[0].X, p[1].Y - p[0].Y, q[1].X - q[0].X, q[1].Y - q[0].Y);
            double cross = (d1x * d2y) - (d1y * d2x);
            if (Math.Abs(cross) < 1e-12)
            {
                corners.Add(q[0]);
                continue;
            }

            double t = (((q[0].X - p[0].X) * d2y) - ((q[0].Y - p[0].Y) * d2x)) / cross;
            corners.Add((p[0].X + (t * d1x), p[0].Y + (t * d1y)));
        }

        return new RedactedArea(corners);
    }

    /// <summary>Whether the point is inside the area or on its edge.</summary>
    public bool Contains((double X, double Y) point)
    {
        for (int i = 0; i < Points.Count; i++)
        {
            if (Side(Points[i], Points[(i + 1) % Points.Count], point) < -1e-6)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether every point is in the area: for a path, its points and control points, whose hull holds its curves.</summary>
    public bool Covers(IEnumerable<(double X, double Y)> points) => points.All(Contains);

    /// <summary>Whether the upright rectangle meets the area's own, a quick test before an exact one.</summary>
    public bool MayMeet(double left, double bottom, double right, double top) =>
        left <= Right && right >= Left && bottom <= Top && top >= Bottom;

    /// <summary>The area of a convex polygon's part inside this area.</summary>
    public double Overlap(IReadOnlyList<(double X, double Y)> convex)
    {
        List<(double X, double Y)> inside = [.. convex];
        for (int i = 0; i < Points.Count && inside.Count > 0; i++)
        {
            inside = Clip(inside, Points[i], Points[(i + 1) % Points.Count]);
        }

        return Size(inside);
    }

    /// <summary>
    /// The parts of a closed polygon outside the area: one per region outside it that the polygon reaches. Filled
    /// together with the polygon's own fill rule, with its other subpaths' parts, they fill what it did less the area.
    /// </summary>
    public List<List<(double X, double Y)>> FillOutside(IReadOnlyList<(double X, double Y)> polygon)
    {
        var parts = new List<List<(double X, double Y)>>();
        for (int i = 0; i < Points.Count; i++)
        {
            // Outside edge i: the half-plane to the left of the edge reversed.
            List<(double X, double Y)> part = Clip([.. polygon], Points[(i + 1) % Points.Count], Points[i]);
            for (int j = 0; j < i && part.Count > 0; j++)
            {
                part = Clip(part, Points[j], Points[(j + 1) % Points.Count]);
            }

            if (part.Count >= 3 && Size(part) > Epsilon)
            {
                parts.Add(part);
            }
        }

        return parts;
    }

    /// <summary>
    /// The parts of an open polyline outside the area, as polylines: each segment less the stretch inside the area
    /// (Cyrus and Beck), pieces that meet joined again.
    /// </summary>
    public List<List<(double X, double Y)>> LineOutside(IReadOnlyList<(double X, double Y)> polyline)
    {
        var lines = new List<List<(double X, double Y)>>();
        List<(double X, double Y)>? current = null;

        void Keep((double X, double Y) from, (double X, double Y) to)
        {
            if (current is not null && Same(current[^1], from))
            {
                current.Add(to);
            }
            else
            {
                current = [from, to];
                lines.Add(current);
            }
        }

        for (int i = 0; i + 1 < polyline.Count; i++)
        {
            var (p, q) = (polyline[i], polyline[i + 1]);
            if (Inside(p, q) is not var (enter, exit))
            {
                Keep(p, q);
                continue;
            }

            if (enter > Epsilon)
            {
                Keep(p, At(p, q, enter));
            }

            if (exit < 1 - Epsilon)
            {
                Keep(At(p, q, exit), q);
            }
        }

        return lines;
    }

    // The stretch [enter, exit] of the segment p→q inside the area, as fractions of it; null when it stays outside.
    private (double Enter, double Exit)? Inside((double X, double Y) p, (double X, double Y) q)
    {
        double enter = 0, exit = 1;
        for (int i = 0; i < Points.Count; i++)
        {
            var (a, b) = (Points[i], Points[(i + 1) % Points.Count]);
            double atP = Side(a, b, p), atQ = Side(a, b, q);
            if (atP < 0 && atQ < 0)
            {
                return null;
            }

            if (atP < 0 || atQ < 0)
            {
                double t = atP / (atP - atQ);
                if (atP < 0)
                {
                    enter = Math.Max(enter, t);
                }
                else
                {
                    exit = Math.Min(exit, t);
                }
            }
        }

        return exit - enter > Epsilon ? (enter, exit) : null;
    }

    // Sutherland–Hodgman: the polygon's part to the left of the line a→b (on it included).
    internal static List<(double X, double Y)> Clip(List<(double X, double Y)> polygon, (double X, double Y) a, (double X, double Y) b)
    {
        var result = new List<(double X, double Y)>(polygon.Count + 2);
        for (int i = 0; i < polygon.Count; i++)
        {
            var (current, next) = (polygon[i], polygon[(i + 1) % polygon.Count]);
            double atCurrent = Side(a, b, current), atNext = Side(a, b, next);
            if (atCurrent >= 0)
            {
                result.Add(current);
            }

            if ((atCurrent >= 0) != (atNext >= 0))
            {
                result.Add(At(current, next, atCurrent / (atCurrent - atNext)));
            }
        }

        return result;
    }

    /// <summary>The area of a polygon (the shoelace formula), whichever way it turns.</summary>
    internal static double Size(IReadOnlyList<(double X, double Y)> polygon)
    {
        double twice = 0;
        for (int i = 0; i < polygon.Count; i++)
        {
            var (p, q) = (polygon[i], polygon[(i + 1) % polygon.Count]);
            twice += (p.X * q.Y) - (q.X * p.Y);
        }

        return Math.Abs(twice) / 2;
    }

    // Positive to the left of a→b, negative to its right, scaled by the edge's length.
    private static double Side((double X, double Y) a, (double X, double Y) b, (double X, double Y) p) =>
        ((b.X - a.X) * (p.Y - a.Y)) - ((b.Y - a.Y) * (p.X - a.X));

    private static (double X, double Y) At((double X, double Y) p, (double X, double Y) q, double t) =>
        (p.X + ((q.X - p.X) * t), p.Y + ((q.Y - p.Y) * t));

    private static bool Same((double X, double Y) p, (double X, double Y) q) => Math.Abs(p.X - q.X) < 1e-9 && Math.Abs(p.Y - q.Y) < 1e-9;

    // Andrew's monotone chain: the convex hull, counterclockwise, without points on its edges.
    private static List<(double X, double Y)> Hull(IEnumerable<(double X, double Y)> corners)
    {
        var points = corners.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        if (points.Count < 3)
        {
            return points;
        }

        var hull = new List<(double X, double Y)>();
        foreach (var pass in new[] { points, Enumerable.Reverse(points).ToList() })
        {
            int floor = hull.Count;
            foreach (var p in pass)
            {
                while (hull.Count >= floor + 2 && Side(hull[^2], hull[^1], p) <= Epsilon)
                {
                    hull.RemoveAt(hull.Count - 1);
                }

                hull.Add(p);
            }

            hull.RemoveAt(hull.Count - 1);
        }

        return hull;
    }
}
