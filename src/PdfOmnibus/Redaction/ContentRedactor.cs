using System.Globalization;
using System.Text;
using PdfOmnibus.Annotations;
using PdfOmnibus.IO;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Redaction;

/// <summary>Where a redactor files the XObjects it makes: a page's resources, or those of a form's redacted copy.</summary>
internal interface IRedactionResources
{
    /// <summary>The resources the content looks names up in, as they were.</summary>
    PdfDictionary? Dictionary { get; }

    /// <summary>The resources with what the redactor filed: what the rewritten content looks names up in.</summary>
    PdfDictionary? Current { get; }

    /// <summary>Files an XObject the redactor made and returns its name.</summary>
    PdfName AddXObject(PdfReference xobject);

    /// <summary>Files a property list for marked content (/Properties) and returns its name.</summary>
    PdfName AddProperties(PdfReference properties);

    /// <summary>Drops an entry the rewritten content doesn't use.</summary>
    void Remove(string category, PdfName name);

    /// <summary>Puts another object under a name, such as a font that shows nothing for one that showed what went.</summary>
    void Set(string category, PdfName name, PdfObject value);
}

/// <summary>What the redaction of one page needs throughout: the areas, the report, and the forms being redacted.</summary>
internal sealed class RedactionContext(PdfObjectTable objects, IReadOnlyList<RedactedArea> areas, RedactionReport report, ImagePolicy images)
{
    public PdfObjectTable Objects => objects;

    /// <summary>How far to go with images whose coding spreads what was in an area.</summary>
    public ImagePolicy Images => images;

    public IReadOnlyList<RedactedArea> Areas => areas;

    public RedactionReport Report => report;

    /// <summary>The forms being redacted, outermost first: one that draws itself stops there.</summary>
    public HashSet<PdfStream> Forms { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The resource entries of objects replaced by redacted copies: left out when saving, if nothing else uses them.</summary>
    public List<PdfObject?> Replaced { get; } = [];

    /// <summary>The marked-content IDs of the page's content that lost something, whose structure elements may describe it.</summary>
    public HashSet<int> Mcids { get; } = [];

    /// <summary>The /JBIG2Globals of the JBIG2 images redacted, cleared or removed: the shapes of what was redacted, which
    /// other images may still share.</summary>
    public HashSet<PdfStream> Jbig2Globals { get; } = new(ReferenceEqualityComparer.Instance);
}

/// <summary>
/// Rewrites a content stream without what lies in redacted areas (ISO 32000-1, 12.5.6.23): glyphs whose boxes are
/// in an area leave their strings, their advance kept so the rest stays where it was; paths lose their parts in an
/// area; images lose their pixels there, or go whole; forms that draw there are replaced by redacted copies. What
/// the areas don't reach is copied byte for byte.
/// </summary>
/// <remarks>
/// <para>A glyph goes when an area meets the inner 80% of its box (its width, from the font's descent to its ascent),
/// as MuPDF has it: a glyph whose outer tenth is all an area reaches stands nine tenths outside it, where it shows;
/// and where a font is taller than the line spacing, the line above an area doesn't lose glyphs whose boxes dip into
/// it. Text in a clipping mode that loses all its glyphs leaves an empty clip, not none.</para>
/// <para>Where glyphs go, the numbers of a TJ array between the glyphs that stay are summed into one: what each
/// glyph that went, and each kerning between them, measured isn't left to be read back from them.</para>
/// </remarks>
internal sealed class ContentRedactor : IContentListener, IOperatorListener
{
    /// <summary>The share of a glyph's box on each side that an area may reach without taking the glyph.</summary>
    internal const double GlyphMargin = 0.1;

    private const int MaxFormDepth = 16;
    private const double Flatness = 0.05; // how far a flattened curve may stray from the curve, in points

    private static readonly HashSet<string> PathConstruction = ["m", "l", "c", "v", "y", "h", "re", "W", "W*"];
    private static readonly HashSet<string> PathPainting = ["S", "s", "f", "F", "f*", "B", "B*", "b", "b*", "n"];
    private static readonly HashSet<string> TextShowing = ["Tj", "'", "\"", "TJ"];
    private static readonly PdfName[] DescribingKeys = [new("ActualText"), new("Alt"), new("E")];

    private readonly RedactionContext _context;
    private readonly IRedactionResources _resources;
    private readonly List<byte[]> _chunks = [];
    private readonly List<TextEvent> _texts = [];
    private readonly List<Mark> _marks = [];
    private readonly ContentInterpreter _interpreter;
    private PathEvent? _path;
    private ImageEvent? _image;
    private int _pathStart = -1;
    private bool _pathBroken;
    private bool _clipKept; // glyphs in a clipping mode (Tr 4 to 7) kept in the current text object
    private bool _clipRemoved; // and removed

    private ContentRedactor(RedactionContext context, IRedactionResources resources)
    {
        _context = context;
        _resources = resources;
        _interpreter = new ContentInterpreter(context.Objects, this) { Operators = this, Strict = true };
    }

    /// <summary>Whether anything was removed or rewritten.</summary>
    public bool Changed { get; private set; }

    /// <summary>
    /// Redacts content drawn with <paramref name="resources"/> from <paramref name="ctm"/> (to the page's user space,
    /// where the areas are). <see cref="Changed"/> says whether <see cref="Output"/> differs from it.
    /// </summary>
    public static ContentRedactor Run(RedactionContext context, byte[] content, IRedactionResources resources, Matrix ctm)
    {
        var redactor = new ContentRedactor(context, resources);
        redactor._interpreter.Run(content, resources.Dictionary, ctm);
        redactor.Finish(content);
        return redactor;
    }

    /// <summary>The rewritten content.</summary>
    public byte[] Output()
    {
        using var output = new MemoryStream();
        foreach (byte[] chunk in _chunks)
        {
            output.Write(chunk);
            output.WriteByte((byte)'\n');
        }

        return output.ToArray();
    }

    void IContentListener.ShowText(TextEvent text) => _texts.Add(text);

    void IContentListener.PaintPath(PathEvent path) => _path = path;

    void IContentListener.DrawImage(ImageEvent image) => _image = image;

    void IOperatorListener.Operator(string name, IReadOnlyList<PdfObject> operands, byte[] content, int start, int end)
    {
        try
        {
            if (PathConstruction.Contains(name))
            {
                if (_pathStart < 0)
                {
                    _pathStart = start;
                }

                return;
            }

            if (_pathStart >= 0 && !PathPainting.Contains(name))
            {
                // Only W and W* may come between a path and its painting operator (8.5.3): what does is copied, the path with it.
                Copy(content, _pathStart, start);
                (_pathStart, _pathBroken) = (-1, true);
            }

            if (PathPainting.Contains(name))
            {
                Paint(content, start, end);
            }
            else if (TextShowing.Contains(name))
            {
                Text(name, operands, content, start, end);
            }
            else
            {
                switch (name)
                {
                    case "Do":
                        Do(operands, content, start, end);
                        break;
                    case "BI":
                        Image(_image, null, content, start, end);
                        break;
                    case "sh":
                        Shading(operands, content, start, end);
                        break;
                    case "BMC" or "BDC":
                        Begin(name, operands, content, start, end);
                        break;
                    case "BT":
                        Copy(content, start, end);
                        (_clipKept, _clipRemoved) = (false, false);
                        break;
                    case "ET":
                        Copy(content, start, end);
                        if (_clipRemoved && !_clipKept)
                        {
                            // The glyphs were to clip what follows to their shapes, all in areas: what follows shows
                            // nowhere, not everywhere (9.3.6).
                            Chunk("0 0 0 0 re W n"u8.ToArray());
                        }

                        break;
                    case "EMC":
                        Copy(content, start, end);
                        if (_marks.Count > 0)
                        {
                            Close(_marks[^1]);
                            _marks.RemoveAt(_marks.Count - 1);
                        }

                        break;
                    default:
                        Copy(content, start, end);
                        break;
                }
            }
        }
        finally
        {
            _texts.Clear();
            _path = null;
            _image = null;
        }
    }

    // The end: a path never painted is copied as it was, and marked content never closed has its text checked.
    private void Finish(byte[] content)
    {
        if (_pathStart >= 0)
        {
            Copy(content, _pathStart, content.Length);
        }

        foreach (Mark mark in Enumerable.Reverse(_marks))
        {
            Close(mark);
        }
    }

    // --- Text (9.4.3) ---

    private void Text(string name, IReadOnlyList<PdfObject> operands, byte[] content, int start, int end)
    {
        var gone = _texts.Select(text => text.Glyphs.Select(glyph => Covered(text, glyph)).ToArray()).ToList();
        int removed = gone.Sum(flags => flags.Count(f => f));
        for (int i = 0; i < _texts.Count; i++)
        {
            if (_texts[i].RenderingMode >= 4)
            {
                _clipKept |= gone[i].Any(f => !f);
                _clipRemoved |= gone[i].Any(f => f);
            }
        }

        if (removed == 0)
        {
            Copy(content, start, end);
            return;
        }

        // The glyphs that stay, in strings; between them one number for all that moved the position: TJ numbers
        // and the advances of the glyphs that went, in thousandths of the font size (9.4.3, 9.4.4).
        var items = new List<PdfObject>();
        var bytes = new List<byte>();
        double moved = 0;

        void Strings()
        {
            if (bytes.Count > 0)
            {
                items.Add(new PdfString([.. bytes], PdfStringFormat.Hexadecimal));
                bytes.Clear();
            }
        }

        void Kept(byte[] glyph)
        {
            if (Math.Abs(moved) > 1e-9)
            {
                Strings();
                items.Add(new PdfReal(Math.Round(moved, 3)));
                moved = 0;
            }

            bytes.AddRange(glyph);
        }

        // The runs of removed glyphs, as they read: what the rest of the document is searched for.
        var run = new StringBuilder();
        void EndRun()
        {
            if (run.ToString().Trim() is { Length: > 0 } text)
            {
                _context.Report.RemovedText.Add(text);
            }

            run.Clear();
        }

        IEnumerable<PdfObject> elements = name == "TJ" && operands.Count > 0 && operands[^1] is PdfArray array ? array : [operands[^1]];
        int strings = 0;
        foreach (PdfObject element in elements)
        {
            if (element is PdfNumber number)
            {
                moved += number.ToDouble();
            }
            else if (element is PdfString && strings < _texts.Count)
            {
                TextEvent text = _texts[strings];
                bool[] flags = gone[strings++];
                double scale = text.Vertical ? text.FontSize : text.FontSize * text.HorizontalScaling; // a TJ number's unit (9.4.3)
                for (int i = 0; i < text.Glyphs.Count; i++)
                {
                    if (!flags[i])
                    {
                        EndRun();
                        Kept(text.Glyphs[i].Bytes);
                        continue;
                    }

                    run.Append(text.Glyphs[i].Text);
                    if (text.Font is { } font)
                    {
                        _context.Report.FontsTouched.Add(font);
                    }

                    if (Math.Abs(scale) > 1e-12)
                    {
                        moved -= text.Glyphs[i].Advance / scale * 1000;
                    }
                }
            }
        }

        Strings();
        EndRun();
        if (Math.Abs(moved) > 1e-9)
        {
            items.Add(new PdfReal(Math.Round(moved, 3)));
        }

        var rewritten = new StringBuilder();
        if (name == "'")
        {
            rewritten.Append("T* ");
        }
        else if (name == "\"" && operands.Count >= 3 && operands[^3] is PdfNumber word && operands[^2] is PdfNumber character)
        {
            rewritten.Append(CultureInfo.InvariantCulture, $"{PdfFormat.Real(word.ToDouble())} Tw {PdfFormat.Real(character.ToDouble())} Tc T* ");
        }

        Chunk(Encoding.ASCII.GetBytes(rewritten.ToString()), new PdfArray(items), " TJ"u8.ToArray());
        _context.Report.GlyphsRemoved += removed;
        Removed();
    }

    // A glyph goes when an area meets its box less GlyphMargin on each side; a glyph without a box, when one holds its origin.
    private bool Covered(TextEvent text, Glyph glyph)
    {
        Matrix m = glyph.RenderingMatrix;
        double inset = glyph.Width * GlyphMargin, rise = (text.Ascent - text.Descent) * GlyphMargin;
        var (left, right, bottom, top) = (inset, glyph.Width - inset, text.Descent + rise, text.Ascent - rise);
        (double X, double Y)[] box = [m.Transform(left, bottom), m.Transform(right, bottom), m.Transform(right, top), m.Transform(left, top)];
        double size = RedactedArea.Size(box);
        var bounds = Bounds(box);
        foreach (RedactedArea area in _context.Areas)
        {
            if (!area.MayMeet(bounds.Left, bounds.Bottom, bounds.Right, bounds.Top))
            {
                continue;
            }

            if (size < 1e-9 ? area.Contains(m.Transform(0, 0)) : area.Overlap(box) > 1e-9)
            {
                return true;
            }
        }

        return false;
    }

    // --- Paths (8.5) ---

    private void Paint(byte[] content, int start, int end)
    {
        int from = _pathStart >= 0 ? _pathStart : start;
        bool broken = _pathBroken;
        (_pathStart, _pathBroken) = (-1, false);
        PathEvent? path = _path;
        if (path is null || !(path.Fill || path.Stroke) || !Subpaths(path.Segments).Any(subpath => Touching(subpath, path.Stroke ? HalfWidth(path) : 0).Count > 0))
        {
            Copy(content, from, end);
            return;
        }

        if (broken)
        {
            Copy(content, from, end);
            _context.Report.Warn("A path broken by other operators before its painting operator was kept whole, though it reaches a redacted area.");
            return;
        }

        var rewritten = new StringBuilder();
        if (path.Clip)
        {
            // The clipping path stays as it was, for what follows; only what is painted changes.
            rewritten.Append(Encoding.Latin1.GetString(content, from, start - from)).Append("\nn\n");
        }

        if (path.Ctm.Inverse() is { } inverse)
        {
            if (path.Fill)
            {
                Fill(path, inverse, rewritten);
            }

            if (path.Stroke)
            {
                Stroke(path, inverse, rewritten);
            }
        }

        Chunk(Encoding.Latin1.GetBytes(rewritten.ToString()));
        _context.Report.PathsCut++;
        Removed();
    }

    // A fill: subpaths away from the areas as they were; the others flattened, closed, and cut to what is outside.
    private void Fill(PathEvent path, Matrix inverse, StringBuilder output)
    {
        int written = output.Length;
        foreach (List<PathSegment> subpath in Subpaths(path.Segments))
        {
            List<RedactedArea> touching = Touching(subpath, 0);
            if (touching.Count == 0)
            {
                Segments(subpath, inverse, output);
                continue;
            }

            List<List<(double X, double Y)>> parts = [Flatten(subpath)];
            foreach (RedactedArea area in touching)
            {
                parts = [.. parts.SelectMany(area.FillOutside)];
            }

            foreach (List<(double X, double Y)> part in parts)
            {
                Polyline(part, inverse, output, close: true);
            }
        }

        if (output.Length > written)
        {
            output.Append(path.EvenOdd ? "f*\n" : "f\n");
        }
    }

    // A stroke: subpaths away from the areas as they were; the others flattened and cut into open lines outside the
    // areas grown by half the line width, so what is left doesn't paint into them (a cap may reach their edge).
    private void Stroke(PathEvent path, Matrix inverse, StringBuilder output)
    {
        int written = output.Length;
        double half = HalfWidth(path);
        foreach (List<PathSegment> subpath in Subpaths(path.Segments))
        {
            List<RedactedArea> touching = [.. Touching(subpath, half).Select(area => area.Grown(half))];
            if (touching.Count == 0)
            {
                Segments(subpath, inverse, output);
                continue;
            }

            List<(double X, double Y)> line = Flatten(subpath);
            bool closed = subpath[^1].Kind == PathSegmentKind.Close;
            if (closed)
            {
                line.Add(line[0]);
            }

            List<List<(double X, double Y)>> lines = [line];
            foreach (RedactedArea area in touching)
            {
                lines = [.. lines.SelectMany(area.LineOutside)];
            }

            // A closed subpath cut once is one line through where it started, not two.
            if (closed && lines.Count >= 2 && lines[0][0] == line[0] && lines[^1][^1] == line[^1])
            {
                lines[^1].AddRange(lines[0].Skip(1));
                lines.RemoveAt(0);
            }

            foreach (List<(double X, double Y)> part in lines)
            {
                Polyline(part, inverse, output, close: false);
            }
        }

        if (output.Length > written)
        {
            output.Append("S\n");
        }
    }

    // The areas a subpath's points (control points too, whose hull holds the curves) may reach, `reach` further.
    private List<RedactedArea> Touching(List<PathSegment> subpath, double reach)
    {
        var (left, bottom, right, top) = Bounds(subpath.SelectMany(segment => segment.Points));
        return [.. _context.Areas.Where(area => area.MayMeet(left - reach, bottom - reach, right + reach, top + reach))];
    }

    // Half the line width in the page's space: how far a stroke paints from its path.
    private static double HalfWidth(PathEvent path) => path.LineWidth * path.Ctm.Scale / 2;

    private static List<List<PathSegment>> Subpaths(IReadOnlyList<PathSegment> segments)
    {
        var subpaths = new List<List<PathSegment>>();
        foreach (PathSegment segment in segments)
        {
            if (segment.Kind == PathSegmentKind.MoveTo || subpaths.Count == 0)
            {
                subpaths.Add([]);
            }

            subpaths[^1].Add(segment);
        }

        return [.. subpaths.Where(subpath => subpath.Any(segment => segment.Points.Count > 0))];
    }

    // A subpath as points: curves split into lines that stray from them by no more than Flatness.
    private static List<(double X, double Y)> Flatten(List<PathSegment> subpath)
    {
        var points = new List<(double X, double Y)>();
        foreach (PathSegment segment in subpath)
        {
            switch (segment.Kind)
            {
                case PathSegmentKind.MoveTo or PathSegmentKind.LineTo:
                    points.Add(segment.Points[0]);
                    break;
                case PathSegmentKind.CurveTo when points.Count > 0:
                    var (p0, p1, p2, p3) = (points[^1], segment.Points[0], segment.Points[1], segment.Points[2]);
                    double bend = Math.Max(Length(p0.X - (2 * p1.X) + p2.X, p0.Y - (2 * p1.Y) + p2.Y), Length(p1.X - (2 * p2.X) + p3.X, p1.Y - (2 * p2.Y) + p3.Y));
                    int steps = Math.Clamp((int)Math.Ceiling(Math.Sqrt(0.75 * bend / Flatness)), 1, 500);
                    for (int i = 1; i <= steps; i++)
                    {
                        double t = (double)i / steps, u = 1 - t;
                        points.Add((
                            (u * u * u * p0.X) + (3 * u * u * t * p1.X) + (3 * u * t * t * p2.X) + (t * t * t * p3.X),
                            (u * u * u * p0.Y) + (3 * u * u * t * p1.Y) + (3 * u * t * t * p2.Y) + (t * t * t * p3.Y)));
                    }

                    break;
            }
        }

        return points;
    }

    private static void Segments(List<PathSegment> subpath, Matrix inverse, StringBuilder output)
    {
        foreach (PathSegment segment in subpath)
        {
            foreach (var point in segment.Points)
            {
                Point(point, inverse, output);
            }

            output.Append(segment.Kind switch
            {
                PathSegmentKind.MoveTo => "m\n",
                PathSegmentKind.LineTo => "l\n",
                PathSegmentKind.CurveTo => "c\n",
                _ => "h\n",
            });
        }
    }

    private static void Polyline(List<(double X, double Y)> points, Matrix inverse, StringBuilder output, bool close)
    {
        for (int i = 0; i < points.Count; i++)
        {
            Point(points[i], inverse, output);
            output.Append(i == 0 ? "m\n" : "l\n");
        }

        if (close)
        {
            output.Append("h\n");
        }
    }

    private static void Point((double X, double Y) point, Matrix inverse, StringBuilder output)
    {
        var (x, y) = inverse.Transform(point.X, point.Y);
        output.Append(PdfFormat.Real(Math.Round(x, 4))).Append(' ').Append(PdfFormat.Real(Math.Round(y, 4))).Append(' ');
    }

    // --- Images (8.9) and forms (8.10) ---

    private void Do(IReadOnlyList<PdfObject> operands, byte[] content, int start, int end)
    {
        PdfName? name = operands.Count > 0 ? operands[^1] as PdfName : null;
        if (_image is not null)
        {
            Image(_image, name, content, start, end);
            return;
        }

        PdfStream? form = name is null ? null : _context.Objects.Resolve<PdfStream>(_context.Objects.Resolve<PdfDictionary>(_interpreter.Resources?["XObject"])?[name]);
        if (name is null || form is null || _context.Objects.Resolve<PdfName>(form.Dictionary["Subtype"])?.Value != "Form")
        {
            Copy(content, start, end);
            return;
        }

        Form(name, form, content, start, end);
    }

    private void Image(ImageEvent? image, PdfName? name, byte[] content, int start, int end)
    {
        if (image is null)
        {
            Copy(content, start, end);
            return;
        }

        Matrix ctm = image.Ctm;
        (double X, double Y)[] corners = [ctm.Transform(0, 0), ctm.Transform(1, 0), ctm.Transform(1, 1), ctm.Transform(0, 1)];
        var (left, bottom, right, top) = Bounds(corners);
        List<RedactedArea> touching = [.. _context.Areas.Where(area => area.MayMeet(left, bottom, right, top) && area.Overlap(corners) > 1e-9)];
        if (touching.Count == 0)
        {
            Copy(content, start, end);
            return;
        }

        Changed = true;
        Removed();
        if (image.XObject is { } shared)
        {
            _context.Jbig2Globals.UnionWith(ImageRedaction.Jbig2Globals(shared, _context.Objects));
        }

        if (touching.Any(area => area.Covers(corners)))
        {
            _context.Report.ImagesRemoved++; // all of it in an area: nothing of it stays
            _context.Replaced.Add(name is null ? null : Entry(name));
            return;
        }

        PdfStream? source = image.XObject ?? ImageRedaction.FromInline(image, _interpreter.Resources, _context.Objects);
        string? reason = null;
        string? notice = null;
        PdfStream? cleared = source is null ? null : ImageRedaction.Clear(source, _context.Objects, ctm, touching, _context.Images, out reason, out notice);
        if (cleared is null)
        {
            _context.Report.ImagesRemoved++;
            _context.Report.Warn(reason is null ? "An inline image partly in a redacted area was removed whole: its samples can't be read." : $"An image partly in a redacted area was removed whole: {reason}");
            return;
        }

        _context.Report.ImagesCleared++;
        if (notice is not null)
        {
            _context.Report.Warn(notice);
        }

        if (name is not null)
        {
            _context.Replaced.Add(Entry(name));
        }

        Chunk(_resources.AddXObject(_context.Objects.Add(cleared)), " Do"u8.ToArray());
    }

    private void Form(PdfName name, PdfStream form, byte[] content, int start, int end)
    {
        if (_context.Forms.Count >= MaxFormDepth || !_context.Forms.Add(form))
        {
            throw new FormatException("Cannot redact a recursive or excessively nested form XObject.");
        }

        try
        {
            Matrix ctm = FormMatrix(form) * _interpreter.Ctm;
            byte[] data = Filters.StreamFilters.Decode(form, _context.Objects, forRedaction: true);

            var resources = new CopiedResources(_context.Objects, _context.Objects.Resolve<PdfDictionary>(form.Dictionary["Resources"]) ?? _interpreter.Resources);
            ContentRedactor inner = Run(_context, data, resources, ctm);
            if (!inner.Changed)
            {
                Copy(content, start, end);
                return;
            }

            byte[] output = inner.Output();
            _context.Replaced.AddRange(ResourceUse.Prune(_context.Objects, resources, [output]));

            // The copy keeps what the form is (its box, matrix, group, structure); not what may hold what it drew:
            // its metadata, and a creator's private data (/PieceInfo), which can hold the content before redaction.
            var dictionary = new PdfDictionary();
            foreach (var (key, value) in form.Dictionary)
            {
                if (key.Value is not ("Length" or "Filter" or "DecodeParms" or "DL" or "Metadata" or "PieceInfo" or "LastModified"))
                {
                    dictionary[key] = value;
                }
            }

            if (resources.Result is { } own)
            {
                dictionary["Resources"] = own;
            }

            var copy = new PdfStream(output, dictionary);
            copy.CompressFlate();
            Chunk(_resources.AddXObject(_context.Objects.Add(copy)), " Do"u8.ToArray());
            _context.Replaced.Add(Entry(name));
            _context.Report.FormsRewritten++;
            Changed = true;
            Removed();
        }
        finally
        {
            _context.Forms.Remove(form);
        }
    }

    // An XObject's entry in the resources, a reference for the document to discard.
    private PdfObject? Entry(PdfName name) => _context.Objects.Resolve<PdfDictionary>(_interpreter.Resources?["XObject"])?[name];

    private Matrix FormMatrix(PdfStream form) =>
        _context.Objects.Resolve<PdfArray>(form.Dictionary["Matrix"]) is { Count: 6 } m && m.Select(_context.Objects.Resolve<PdfNumber>).ToArray() is [{ } a, { } b, { } c, { } d, { } e, { } f]
            ? new Matrix(a.ToDouble(), b.ToDouble(), c.ToDouble(), d.ToDouble(), e.ToDouble(), f.ToDouble())
            : Matrix.Identity;

    // sh (8.7.4.2) paints a shading over the whole clipping region: where that reaches an area, the area is clipped away.
    private void Shading(IReadOnlyList<PdfObject> operands, byte[] content, int start, int end)
    {
        Matrix ctm = _interpreter.Ctm;
        PdfDictionary? shading = operands.Count > 0 && operands[^1] is PdfName name
            ? _context.Objects.Resolve<PdfDictionary>(_context.Objects.Resolve<PdfObject>(_context.Objects.Resolve<PdfDictionary>(_interpreter.Resources?["Shading"])?[name]) switch
            {
                PdfStream stream => stream.Dictionary,
                var other => other,
            })
            : null;
        List<RedactedArea> touching = [.. _context.Areas];
        if (_context.Objects.Resolve<PdfArray>(shading?["BBox"]) is { Count: 4 } box && box.Select(_context.Objects.Resolve<PdfNumber>).ToArray() is [{ } x1, { } y1, { } x2, { } y2])
        {
            (double X, double Y)[] corners = [ctm.Transform(x1.ToDouble(), y1.ToDouble()), ctm.Transform(x2.ToDouble(), y1.ToDouble()), ctm.Transform(x2.ToDouble(), y2.ToDouble()), ctm.Transform(x1.ToDouble(), y2.ToDouble())];
            var (left, bottom, right, top) = Bounds(corners);
            touching = [.. touching.Where(area => area.MayMeet(left, bottom, right, top))];
        }

        if (touching.Count == 0 || ctm.Inverse() is not { } inverse)
        {
            Copy(content, start, end);
            return;
        }

        // Each area cut out of a rectangle far larger than any page, by the even-odd rule (8.5.3.3.3).
        var clip = new StringBuilder("q\n");
        foreach (RedactedArea area in touching)
        {
            Polyline([(-1e5, -1e5), (1e5, -1e5), (1e5, 1e5), (-1e5, 1e5)], inverse, clip, close: true);
            Polyline([.. area.Points], inverse, clip, close: true);
            clip.Append("W* n\n");
        }

        Chunk(Encoding.ASCII.GetBytes(clip.ToString()), content[start..end], "\nQ"u8.ToArray());
        Changed = true;
    }

    // --- Marked content (14.6) ---

    private void Begin(string name, IReadOnlyList<PdfObject> operands, byte[] content, int start, int end)
    {
        PdfName? tag = name == "BDC" ? (operands.Count >= 2 ? operands[^2] as PdfName : null) : (operands.Count >= 1 ? operands[^1] as PdfName : null);
        PdfDictionary? properties = name != "BDC" || operands.Count == 0 ? null : operands[^1] switch
        {
            PdfDictionary inline => inline,
            PdfName named => _context.Objects.Resolve<PdfDictionary>(_context.Objects.Resolve<PdfDictionary>(_interpreter.Resources?["Properties"])?[named]),
            _ => null,
        };
        _marks.Add(new Mark(_chunks.Count, tag, properties));
        Copy(content, start, end);
    }

    // Marked content that lost something no longer says what it showed: its /ActualText, /Alt and /E go (14.9).
    private void Close(Mark mark)
    {
        if (!mark.Lost || mark.Tag is null || mark.Properties is not { } properties || !DescribingKeys.Any(properties.ContainsKey))
        {
            return;
        }

        var kept = new PdfDictionary();
        foreach (var (key, value) in properties)
        {
            if (!DescribingKeys.Contains(key))
            {
                kept[key] = value;
            }
        }

        // A property list holding references can't be written inline (14.6.2): it goes to the resources.
        PdfObject operand = kept.Any(entry => entry.Value is PdfReference) ? _resources.AddProperties(_context.Objects.Add(kept)) : kept;
        using var output = new MemoryStream();
        var pdf = new PdfOutput(output);
        mark.Tag.WriteTo(pdf);
        pdf.Write(" ");
        operand.WriteTo(pdf);
        pdf.Write(" BDC");
        _chunks[mark.Chunk] = output.ToArray();
    }

    // Something in the marked content open now was removed.
    private void Removed()
    {
        Changed = true;
        foreach (Mark mark in _marks)
        {
            mark.Lost = true;
            if (_context.Objects.Resolve<PdfInteger>(mark.Properties?["MCID"]) is { } mcid && _context.Forms.Count == 0)
            {
                _context.Mcids.Add((int)mcid.Value);
            }
        }
    }

    // --- Output ---

    private void Copy(byte[] content, int start, int end)
    {
        if (end > start)
        {
            _chunks.Add(content[start..end]);
        }
    }

    private void Chunk(params ReadOnlySpan<object> parts)
    {
        using var output = new MemoryStream();
        var pdf = new PdfOutput(output);
        foreach (object part in parts)
        {
            if (part is PdfObject value)
            {
                value.WriteTo(pdf);
            }
            else
            {
                pdf.Write((byte[])part);
            }
        }

        _chunks.Add(output.ToArray());
    }

    private static (double Left, double Bottom, double Right, double Top) Bounds(IEnumerable<(double X, double Y)> points)
    {
        double left = double.MaxValue, bottom = double.MaxValue, right = double.MinValue, top = double.MinValue;
        foreach (var (x, y) in points)
        {
            (left, right, bottom, top) = (Math.Min(left, x), Math.Max(right, x), Math.Min(bottom, y), Math.Max(top, y));
        }

        return (left, bottom, right, top);
    }

    private static double Length(double x, double y) => Math.Sqrt((x * x) + (y * y));

    private sealed class Mark(int chunk, PdfName? tag, PdfDictionary? properties)
    {
        public int Chunk => chunk;

        public PdfName? Tag => tag;

        public PdfDictionary? Properties => properties;

        public bool Lost { get; set; }
    }
}

/// <summary>The resources of a form's redacted copy: the form's own until the redactor files something, then a copy.</summary>
internal sealed class CopiedResources(PdfObjectTable objects, PdfDictionary? original) : IRedactionResources
{
    private PdfDictionary? _copy;

    public PdfDictionary? Dictionary => original;

    public PdfDictionary? Current => _copy ?? original;

    /// <summary>The copy, when something was filed or dropped; null when the form's own resources do.</summary>
    public PdfDictionary? Result => _copy;

    public PdfName AddXObject(PdfReference xobject) => Add("XObject", "Rd", xobject);

    public PdfName AddProperties(PdfReference properties) => Add("Properties", "Rd", properties);

    public void Remove(string category, PdfName name) => Category(category).Remove(name);

    public void Set(string category, PdfName name, PdfObject value) => Category(category)[name] = value;

    private PdfName Add(string category, string prefix, PdfReference value)
    {
        PdfDictionary entries = Category(category);
        for (int i = entries.Count + 1; ; i++)
        {
            var name = new PdfName($"{prefix}{i}");
            if (!entries.ContainsKey(name))
            {
                entries[name] = value;
                return name;
            }
        }
    }

    private PdfDictionary Category(string category)
    {
        if (_copy is null)
        {
            _copy = new PdfDictionary();
            foreach (var (key, value) in original ?? new PdfDictionary())
            {
                _copy[key] = value;
            }
        }

        if (_copy[category] is PdfDictionary own && !ReferenceEquals(own, objects.Resolve<PdfDictionary>(original?[category])))
        {
            return own;
        }

        var entries = new PdfDictionary();
        foreach (var (key, value) in objects.Resolve<PdfDictionary>(_copy[category]) ?? new PdfDictionary())
        {
            entries[key] = value;
        }

        _copy[category] = entries;
        return entries;
    }
}
