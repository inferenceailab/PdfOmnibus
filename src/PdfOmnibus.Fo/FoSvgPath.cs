using System.Globalization;
using static PdfOmnibus.Fo.FoSvg;

namespace PdfOmnibus.Fo;

/// <summary>
/// SVG path data (SVG 1.1, 8.3): every command, absolute and relative, turned into moves, lines, cubic curves and
/// closes. Quadratic curves become cubic ones; elliptical arcs become cubic curves of at most a quarter turn each.
/// </summary>
internal static class FoSvgPath
{
    /// <exception cref="FoException">Path data that isn't valid.</exception>
    public static List<Segment> Parse(string data, string at)
    {
        var segments = new List<Segment>();
        var reader = new Reader(data, at);
        double x = 0, y = 0, startX = 0, startY = 0;
        double lastControlX = 0, lastControlY = 0; // the previous curve's second control point, for S and T
        char previous = ' ';
        char command = ' ';
        while (reader.SkipSeparators())
        {
            if (char.IsAsciiLetter(reader.Peek))
            {
                command = reader.Next();
            }
            else if (command == ' ')
            {
                throw new FoException($"SVG path data must start with a command (at {at}).");
            }
            else if (command is 'M' or 'm')
            {
                command = command == 'M' ? 'L' : 'l'; // numbers after a moveto are linetos
            }
            else if (command is 'Z' or 'z')
            {
                throw new FoException($"SVG path data has numbers after a closepath (at {at}).");
            }

            bool relative = char.IsLower(command);
            double ox = relative ? x : 0, oy = relative ? y : 0;
            switch (char.ToUpperInvariant(command))
            {
                case 'M':
                    (x, y) = (ox + reader.Number(), oy + reader.Number());
                    (startX, startY) = (x, y);
                    segments.Add(new(Op.Move, [x, y]));
                    break;
                case 'L':
                    (x, y) = (ox + reader.Number(), oy + reader.Number());
                    segments.Add(new(Op.Line, [x, y]));
                    break;
                case 'H':
                    x = ox + reader.Number();
                    segments.Add(new(Op.Line, [x, y]));
                    break;
                case 'V':
                    y = (relative ? y : 0) + reader.Number();
                    segments.Add(new(Op.Line, [x, y]));
                    break;
                case 'C':
                    {
                        double x1 = ox + reader.Number(), y1 = oy + reader.Number(), x2 = ox + reader.Number(), y2 = oy + reader.Number();
                        (x, y) = (ox + reader.Number(), oy + reader.Number());
                        segments.Add(new(Op.Curve, [x1, y1, x2, y2, x, y]));
                        (lastControlX, lastControlY) = (x2, y2);
                        break;
                    }

                case 'S':
                    {
                        // The first control point mirrors the previous curve's second, or is the current point.
                        bool follows = char.ToUpperInvariant(previous) is 'C' or 'S';
                        double x1 = follows ? (2 * x) - lastControlX : x, y1 = follows ? (2 * y) - lastControlY : y;
                        double x2 = ox + reader.Number(), y2 = oy + reader.Number();
                        (x, y) = (ox + reader.Number(), oy + reader.Number());
                        segments.Add(new(Op.Curve, [x1, y1, x2, y2, x, y]));
                        (lastControlX, lastControlY) = (x2, y2);
                        break;
                    }

                case 'Q':
                    {
                        double qx = ox + reader.Number(), qy = oy + reader.Number();
                        segments.Add(Quadratic(x, y, qx, qy, x = ox + reader.Number(), y = oy + reader.Number()));
                        (lastControlX, lastControlY) = (qx, qy);
                        break;
                    }

                case 'T':
                    {
                        bool follows = char.ToUpperInvariant(previous) is 'Q' or 'T';
                        double qx = follows ? (2 * x) - lastControlX : x, qy = follows ? (2 * y) - lastControlY : y;
                        segments.Add(Quadratic(x, y, qx, qy, x = ox + reader.Number(), y = oy + reader.Number()));
                        (lastControlX, lastControlY) = (qx, qy);
                        break;
                    }

                case 'A':
                    {
                        double rx = Math.Abs(reader.Number()), ry = Math.Abs(reader.Number()), rotation = reader.Number();
                        bool large = reader.Flag(), sweep = reader.Flag();
                        double endX = ox + reader.Number(), endY = oy + reader.Number();
                        segments.AddRange(Arc(x, y, rx, ry, rotation, large, sweep, endX, endY));
                        (x, y) = (endX, endY);
                        break;
                    }

                case 'Z':
                    segments.Add(new(Op.Close, []));
                    (x, y) = (startX, startY);
                    break;
                default:
                    throw new FoException($"'{command}' is not an SVG path command (at {at}).");
            }

            previous = command;
        }

        return segments;
    }

    private static Segment Quadratic(double x0, double y0, double qx, double qy, double x, double y) =>
        new(Op.Curve, [x0 + (2.0 / 3 * (qx - x0)), y0 + (2.0 / 3 * (qy - y0)), x + (2.0 / 3 * (qx - x)), y + (2.0 / 3 * (qy - y)), x, y]);

    // An elliptical arc (SVG 1.1, F.6.5 and F.6.6): its center from the end points, then cubic curves of at most 90°.
    private static IEnumerable<Segment> Arc(double x1, double y1, double rx, double ry, double degrees, bool large, bool sweep, double x2, double y2)
    {
        if ((x1 == x2 && y1 == y2) || rx == 0 || ry == 0)
        {
            if (x1 != x2 || y1 != y2)
            {
                yield return new(Op.Line, [x2, y2]); // no radius: a straight line
            }

            yield break;
        }

        double phi = degrees * Math.PI / 180, cos = Math.Cos(phi), sin = Math.Sin(phi);
        double dx = (x1 - x2) / 2, dy = (y1 - y2) / 2;
        double x1p = (cos * dx) + (sin * dy), y1p = (-sin * dx) + (cos * dy);

        // Radii too small for the end points grow until they fit (F.6.6).
        double lambda = (x1p * x1p / (rx * rx)) + (y1p * y1p / (ry * ry));
        if (lambda > 1)
        {
            rx *= Math.Sqrt(lambda);
            ry *= Math.Sqrt(lambda);
        }

        double numerator = (rx * rx * ry * ry) - (rx * rx * y1p * y1p) - (ry * ry * x1p * x1p);
        double denominator = (rx * rx * y1p * y1p) + (ry * ry * x1p * x1p);
        double factor = Math.Sqrt(Math.Max(0, numerator / denominator)) * (large == sweep ? -1 : 1);
        double cxp = factor * rx * y1p / ry, cyp = -factor * ry * x1p / rx;
        double cx = (cos * cxp) - (sin * cyp) + ((x1 + x2) / 2), cy = (sin * cxp) + (cos * cyp) + ((y1 + y2) / 2);

        double start = Math.Atan2((y1p - cyp) / ry, (x1p - cxp) / rx);
        double sweepAngle = Math.Atan2((-y1p - cyp) / ry, (-x1p - cxp) / rx) - start;
        if (sweep && sweepAngle < 0)
        {
            sweepAngle += 2 * Math.PI;
        }
        else if (!sweep && sweepAngle > 0)
        {
            sweepAngle -= 2 * Math.PI;
        }

        int pieces = (int)Math.Ceiling(Math.Abs(sweepAngle) / (Math.PI / 2) - 1e-9);
        double step = sweepAngle / pieces, k = 4.0 / 3 * Math.Tan(step / 4);
        (double X, double Y) Point(double angle, double scale, bool derivative) => derivative
            ? ((-rx * Math.Sin(angle) * cos) - (ry * Math.Cos(angle) * sin), (-rx * Math.Sin(angle) * sin) + (ry * Math.Cos(angle) * cos))
            : (cx + (rx * Math.Cos(angle) * cos) - (ry * Math.Sin(angle) * sin), cy + (rx * Math.Cos(angle) * sin) + (ry * Math.Sin(angle) * cos));
        for (int i = 0; i < pieces; i++)
        {
            double a1 = start + (i * step), a2 = a1 + step;
            var (p1x, p1y) = Point(a1, 1, false);
            var (d1x, d1y) = Point(a1, 1, true);
            var (p2x, p2y) = i == pieces - 1 ? (x2, y2) : Point(a2, 1, false);
            var (d2x, d2y) = Point(a2, 1, true);
            yield return new(Op.Curve, [p1x + (k * d1x), p1y + (k * d1y), p2x - (k * d2x), p2y - (k * d2y), p2x, p2y]);
        }
    }

    // Path data's numbers: signs and dots may start a new number with no separator ("1-2", "0.5.5"); flags are one digit.
    private sealed class Reader(string data, string at)
    {
        private int _at;

        public char Peek => data[_at];

        public char Next() => data[_at++];

        // Skips white space and commas; false at the end.
        public bool SkipSeparators()
        {
            while (_at < data.Length && (char.IsWhiteSpace(data[_at]) || data[_at] == ','))
            {
                _at++;
            }

            return _at < data.Length;
        }

        public double Number()
        {
            if (!SkipSeparators())
            {
                throw new FoException($"SVG path data ends where a number should be (at {at}).");
            }

            int start = _at;
            if (data[_at] is '+' or '-')
            {
                _at++;
            }

            bool dot = false, exponent = false;
            while (_at < data.Length)
            {
                char c = data[_at];
                if (char.IsAsciiDigit(c))
                {
                    _at++;
                }
                else if (c == '.' && !dot && !exponent)
                {
                    dot = true;
                    _at++;
                }
                else if (c is 'e' or 'E' && !exponent && _at > start)
                {
                    exponent = true;
                    _at++;
                    if (_at < data.Length && data[_at] is '+' or '-')
                    {
                        _at++;
                    }
                }
                else
                {
                    break;
                }
            }

            return double.TryParse(data.AsSpan(start, _at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                ? number : throw new FoException($"SVG path data has \"{data[start..Math.Max(_at, start + 1)]}\" where a number should be (at {at}).");
        }

        public bool Flag()
        {
            if (!SkipSeparators() || data[_at] is not ('0' or '1'))
            {
                throw new FoException($"An SVG arc's flags must be 0 or 1 (at {at}).");
            }

            return data[_at++] == '1';
        }
    }
}
