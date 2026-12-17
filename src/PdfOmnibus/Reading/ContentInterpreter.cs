using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;

namespace PdfOmnibus.Reading;

/// <summary>
/// Runs a content stream (ISO 32000-1, 7.8.2, 8 and 9): reads its operands and operators, keeps the graphics
/// and text state they set, and reports to a listener what they draw. Form XObjects are run in place, with their
/// own matrix and resources.
/// </summary>
/// <remarks>
/// <para>Text shown advances the text matrix by each glyph's width (9.4.4), so a string placed after another with no
/// new position starts where the first ended, which needs the fonts' widths (<see cref="ReadFont"/>).</para>
/// <para>Content is read leniently, as viewers read it: unknown operators and operators without enough operands
/// are skipped, and a stream that breaks off ends there.</para>
/// </remarks>
internal sealed class ContentInterpreter(PdfObjectTable objects, IContentListener listener)
{
    private const int MaxFormDepth = 16; // forms drawn inside forms; a form that draws itself stops at once

    private readonly Dictionary<PdfDictionary, ReadFont> _fonts = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<PdfStream> _forms = new(ReferenceEqualityComparer.Instance);
    private readonly Stack<State> _saved = new();
    private readonly List<MarkedContent> _marked = [];
    private readonly List<PathSegment> _path = [];
    private State _state = new();
    private PdfDictionary? _resources;
    private int _floor; // Q doesn't restore what was saved outside the current form
    private Matrix _textMatrix = Matrix.Identity;
    private Matrix _lineMatrix = Matrix.Identity;
    private (double X, double Y) _current;
    private (double X, double Y) _subpathStart;
    private bool _clip;
    private bool _clipEvenOdd;

    /// <summary>
    /// Told of every operator once it has run, with where it is in the content, for code that rewrites content: it
    /// copies what it keeps byte for byte. With one, form XObjects aren't run in place: <c>Do</c> reaches it as any
    /// operator, with <see cref="Ctm"/> and <see cref="Resources"/> as they were for it.
    /// </summary>
    public IOperatorListener? Operators { get; init; }

    // Throw where content breaks off, instead of reading it as the end of the page: redaction must see all of it
    // (12.5.6.23). Small slips are read as viewers read them either way. Read otherwise, they would move the text, and a
    // mark over it would miss it.
    public bool Strict { get; init; }

    /// <summary>The current transformation matrix: content space to the space <see cref="Run"/> started in.</summary>
    public Matrix Ctm => _state.Ctm;

    /// <summary>The resources names are looked up in.</summary>
    public PdfDictionary? Resources => _resources;

    /// <summary>Runs content drawn with <paramref name="resources"/>, starting from <paramref name="ctm"/>.</summary>
    public void Run(byte[] content, PdfDictionary? resources, Matrix ctm)
    {
        _state.Ctm = ctm;
        _resources = resources;
        Execute(content);
    }

    private void Execute(byte[] content)
    {
        var lexer = new PdfLexer(content) { Lenient = true };
        var operands = new List<PdfObject>();
        int start = -1; // where the current operator's first operand starts
        while (true)
        {
            Token token;
            try
            {
                token = lexer.Next();
            }
            catch (PdfParseException) when (!Strict)
            {
                return; // the content breaks off: what came before was drawn
            }

            if (start < 0 && token.Kind != TokenKind.EndOfFile)
            {
                start = token.Position;
            }

            switch (token.Kind)
            {
                case TokenKind.EndOfFile:
                    // Numbers and names left over draw nothing. A string is text cut off from its operator.
                    if (Strict && operands.Any(operand => operand is PdfString or PdfArray or PdfDictionary))
                    {
                        throw new PdfParseException("Incomplete content operator", token.Position);
                    }

                    return;
                case TokenKind.Integer:
                    operands.Add(new PdfInteger(token.Integer));
                    break;
                case TokenKind.Real:
                    operands.Add(new PdfReal(token.Real));
                    break;
                case TokenKind.String:
                    operands.Add(new PdfString(token.Bytes!));
                    break;
                case TokenKind.HexString:
                    operands.Add(new PdfString(token.Bytes!, PdfStringFormat.Hexadecimal));
                    break;
                case TokenKind.Name:
                    operands.Add(new PdfName(token.Text!));
                    break;
                case TokenKind.ArrayStart or TokenKind.DictionaryStart:
                    var parser = new PdfParser(content, lenient: true) { Position = token.Position };
                    try
                    {
                        operands.Add(parser.ParseObject());
                    }
                    catch (PdfParseException) when (!Strict)
                    {
                        return;
                    }

                    lexer.Position = parser.Position;
                    break;
                case TokenKind.Keyword when token.Text is "true" or "false":
                    operands.Add(PdfBoolean.From(token.Text == "true"));
                    break;
                case TokenKind.Keyword when token.Text == "null":
                    operands.Add(PdfNull.Instance);
                    break;
                case TokenKind.Keyword when token.Text == "BI":
                    InlineImage(content, lexer);
                    Operators?.Operator("BI", operands, content, start, lexer.Position);
                    operands.Clear();
                    start = -1;
                    break;
                case TokenKind.Keyword:
                    Operator(token.Text!, operands);
                    Operators?.Operator(token.Text!, operands, content, start, lexer.Position);
                    operands.Clear();
                    start = -1;
                    break;
            }
        }
    }

    private void Operator(string name, List<PdfObject> operands)
    {
        switch (name)
        {
            // Graphics state (8.4.4)
            case "q":
                _saved.Push(_state.Clone());
                break;
            case "Q" when _saved.Count > _floor:
                _state = _saved.Pop();
                break;
            case "cm" when Numbers(operands, 6) is { } m:
                _state.Ctm = new Matrix(m[0], m[1], m[2], m[3], m[4], m[5]) * _state.Ctm;
                break;
            case "w" when Numbers(operands, 1) is { } w:
                _state.LineWidth = w[0];
                break;
            case "gs" when Last<PdfName>(operands) is { } state:
                GraphicsStateParameters(Resource("ExtGState", state.Value));
                break;

            // Paths (8.5.2) and painting (8.5.3)
            case "m" when Numbers(operands, 2) is { } p:
                _current = _subpathStart = _state.Ctm.Transform(p[0], p[1]);
                _path.Add(new PathSegment(PathSegmentKind.MoveTo, [_current]));
                break;
            case "l" when Numbers(operands, 2) is { } p:
                LineTo(p[0], p[1]);
                break;
            case "c" when Numbers(operands, 6) is { } p:
                CurveTo(_state.Ctm.Transform(p[0], p[1]), _state.Ctm.Transform(p[2], p[3]), _state.Ctm.Transform(p[4], p[5]));
                break;
            case "v" when Numbers(operands, 4) is { } p:
                CurveTo(_current, _state.Ctm.Transform(p[0], p[1]), _state.Ctm.Transform(p[2], p[3]));
                break;
            case "y" when Numbers(operands, 4) is { } p:
                var end = _state.Ctm.Transform(p[2], p[3]);
                CurveTo(_state.Ctm.Transform(p[0], p[1]), end, end);
                break;
            case "h":
                ClosePath();
                break;
            case "re" when Numbers(operands, 4) is { } r:
                _current = _subpathStart = _state.Ctm.Transform(r[0], r[1]);
                _path.Add(new PathSegment(PathSegmentKind.MoveTo, [_current]));
                LineTo(r[0] + r[2], r[1]);
                LineTo(r[0] + r[2], r[1] + r[3]);
                LineTo(r[0], r[1] + r[3]);
                ClosePath();
                break;
            case "S":
                Paint(stroke: true, fill: false, evenOdd: false);
                break;
            case "s":
                ClosePath();
                Paint(stroke: true, fill: false, evenOdd: false);
                break;
            case "f" or "F":
                Paint(stroke: false, fill: true, evenOdd: false);
                break;
            case "f*":
                Paint(stroke: false, fill: true, evenOdd: true);
                break;
            case "B":
                Paint(stroke: true, fill: true, evenOdd: false);
                break;
            case "B*":
                Paint(stroke: true, fill: true, evenOdd: true);
                break;
            case "b":
                ClosePath();
                Paint(stroke: true, fill: true, evenOdd: false);
                break;
            case "b*":
                ClosePath();
                Paint(stroke: true, fill: true, evenOdd: true);
                break;
            case "n":
                Paint(stroke: false, fill: false, evenOdd: false);
                break;
            case "W" or "W*":
                (_clip, _clipEvenOdd) = (true, name == "W*");
                break;

            // Text objects and positioning (9.4)
            case "BT":
                _textMatrix = _lineMatrix = Matrix.Identity;
                break;
            case "Td" when Numbers(operands, 2) is { } t:
                MoveText(t[0], t[1]);
                break;
            case "TD" when Numbers(operands, 2) is { } t:
                _state.Leading = -t[1];
                MoveText(t[0], t[1]);
                break;
            case "Tm" when Numbers(operands, 6) is { } m:
                _textMatrix = _lineMatrix = new Matrix(m[0], m[1], m[2], m[3], m[4], m[5]);
                break;
            case "T*":
                MoveText(0, -_state.Leading);
                break;

            // Text state (9.3)
            case "Tc" when Numbers(operands, 1) is { } v:
                _state.CharacterSpacing = v[0];
                break;
            case "Tw" when Numbers(operands, 1) is { } v:
                _state.WordSpacing = v[0];
                break;
            case "Tz" when Numbers(operands, 1) is { } v:
                _state.HorizontalScaling = v[0] / 100;
                break;
            case "TL" when Numbers(operands, 1) is { } v:
                _state.Leading = v[0];
                break;
            case "Tr" when Numbers(operands, 1) is { } v:
                _state.RenderingMode = (int)v[0];
                break;
            case "Ts" when Numbers(operands, 1) is { } v:
                _state.Rise = v[0];
                break;
            case "Tf" when operands.Count >= 2 && operands[^2] is PdfName font && operands[^1] is PdfNumber size:
                SetFont(font.Value, Resource("Font", font.Value), size.ToDouble());
                break;

            // Showing text (9.4.3)
            case "Tj" when Last<PdfString>(operands) is { } text:
                Show(text);
                break;
            case "'" when Last<PdfString>(operands) is { } text:
                MoveText(0, -_state.Leading);
                Show(text);
                break;
            case "\"" when operands.Count >= 3 && Numbers(operands[..^1], 2) is { } spacing && operands[^1] is PdfString text:
                (_state.WordSpacing, _state.CharacterSpacing) = (spacing[0], spacing[1]);
                MoveText(0, -_state.Leading);
                Show(text);
                break;
            case "TJ" when Last<PdfArray>(operands) is { } array:
                foreach (PdfObject item in array)
                {
                    if (item is PdfString text)
                    {
                        Show(text);
                    }
                    else if (item is PdfNumber adjustment)
                    {
                        // A number moves the next glyph back by thousandths of the font size (9.4.3): left, or in
                        // vertical writing up.
                        double move = -adjustment.ToDouble() / 1000 * _state.FontSize;
                        _textMatrix = (_state.Font?.Vertical == true ? Matrix.Translation(0, move) : Matrix.Translation(move * _state.HorizontalScaling, 0)) * _textMatrix;
                    }
                }

                break;

            // Color (8.6.8)
            case "G" when Numbers(operands, 1) is { } c:
                _state.Stroke = new PaintColor("DeviceGray", c);
                break;
            case "g" when Numbers(operands, 1) is { } c:
                _state.Fill = new PaintColor("DeviceGray", c);
                break;
            case "RG" when Numbers(operands, 3) is { } c:
                _state.Stroke = new PaintColor("DeviceRGB", c);
                break;
            case "rg" when Numbers(operands, 3) is { } c:
                _state.Fill = new PaintColor("DeviceRGB", c);
                break;
            case "K" when Numbers(operands, 4) is { } c:
                _state.Stroke = new PaintColor("DeviceCMYK", c);
                break;
            case "k" when Numbers(operands, 4) is { } c:
                _state.Fill = new PaintColor("DeviceCMYK", c);
                break;
            case "CS" when Last<PdfName>(operands) is { } space:
                _state.Stroke = Initial(space.Value);
                break;
            case "cs" when Last<PdfName>(operands) is { } space:
                _state.Fill = Initial(space.Value);
                break;
            case "SC" or "SCN":
                _state.Stroke = _state.Stroke with { Components = [.. operands.OfType<PdfNumber>().Select(n => n.ToDouble())] };
                break;
            case "sc" or "scn":
                _state.Fill = _state.Fill with { Components = [.. operands.OfType<PdfNumber>().Select(n => n.ToDouble())] };
                break;

            // XObjects (8.8) and marked content (14.6)
            case "Do" when Last<PdfName>(operands) is { } xobject:
                XObject(xobject.Value);
                break;
            case "BMC" when Last<PdfName>(operands) is { } tag:
                _marked.Add(new MarkedContent(tag.Value, null, null));
                break;
            case "BDC" when operands.Count >= 2 && operands[^2] is PdfName tag:
                PdfDictionary? properties = operands[^1] switch
                {
                    PdfDictionary inline => inline,
                    PdfName named => Resource("Properties", named.Value) as PdfDictionary,
                    _ => null,
                };
                _marked.Add(new MarkedContent(tag.Value, objects.Resolve<PdfInteger>(properties?["MCID"]) is { } mcid ? (int)mcid.Value : null, properties));
                break;
            case "EMC" when _marked.Count > 0:
                _marked.RemoveAt(_marked.Count - 1);
                break;
        }
    }

    private void MoveText(double tx, double ty) => _textMatrix = _lineMatrix = Matrix.Translation(tx, ty) * _lineMatrix;

    // Each glyph: drawn with Trm = [size·Th 0 0 size 0 rise] × Tm × CTM (9.4.2), then the text matrix moves on by
    // its width at the font size, plus character spacing, plus word spacing for a one-byte code 32 (9.4.4). In
    // vertical writing (9.7.4.3) the glyph stands on its position vector and the text matrix moves down by its
    // vertical width instead, horizontal scaling left out.
    private void Show(PdfString text)
    {
        ReadFont? font = _state.Font;
        byte[] bytes = text.Bytes.ToArray();
        List<(int Code, int Length)> codes = font?.Codes(bytes) ?? [.. bytes.Select(b => ((int)b, 1))];
        var glyphs = new List<Glyph>(codes.Count);
        Matrix start = _textMatrix;
        var parameters = new Matrix(_state.FontSize * _state.HorizontalScaling, 0, 0, _state.FontSize, 0, _state.Rise);
        int offset = 0;
        foreach (var (code, length) in codes)
        {
            double width = font?.Width(code, length) ?? 0;
            double spacing = _state.CharacterSpacing + (length == 1 && code == 32 ? _state.WordSpacing : 0);
            string unicode = font?.Unicode(code, length) ?? ((char)code).ToString();
            if (font?.Vertical == true)
            {
                var (w1, vx, vy) = font.VerticalMetrics(code, length);
                double down = (w1 * _state.FontSize) + spacing;
                glyphs.Add(new Glyph(code, bytes[offset..(offset + length)], unicode, width, down, Matrix.Translation(-vx, -vy) * parameters * _textMatrix * _state.Ctm));
                _textMatrix = Matrix.Translation(0, down) * _textMatrix;
            }
            else
            {
                double advance = ((width * _state.FontSize) + spacing) * _state.HorizontalScaling;
                glyphs.Add(new Glyph(code, bytes[offset..(offset + length)], unicode, width, advance, parameters * _textMatrix * _state.Ctm));
                _textMatrix = Matrix.Translation(advance, 0) * _textMatrix;
            }

            offset += length;
        }

        listener.ShowText(new TextEvent(glyphs, _state.FontName, font?.Dictionary, _state.FontSize, _state.CharacterSpacing, _state.WordSpacing,
            _state.HorizontalScaling, _state.Rise, _state.RenderingMode, start, _state.Ctm, _state.Fill, [.. _marked])
        {
            Ascent = font?.Ascent ?? 0.8,
            Descent = font?.Descent ?? -0.2,
            Vertical = font?.Vertical == true,
        });
    }

    private void SetFont(string resource, PdfObject? value, double size)
    {
        _state.FontName = resource;
        _state.FontSize = size;
        _state.Font = value is PdfDictionary dictionary ? Font(dictionary) : null;
    }

    private ReadFont Font(PdfDictionary dictionary)
    {
        if (!_fonts.TryGetValue(dictionary, out ReadFont? font))
        {
            font = new ReadFont(dictionary, objects);
            _fonts.Add(dictionary, font);
        }

        return font;
    }

    // An ExtGState dictionary (8.4.5): its line width and font, the parameters that matter here.
    private void GraphicsStateParameters(PdfObject? value)
    {
        if (value is not PdfDictionary parameters)
        {
            return;
        }

        if (objects.Resolve<PdfNumber>(parameters["LW"]) is { } width)
        {
            _state.LineWidth = width.ToDouble();
        }

        if (objects.Resolve<PdfArray>(parameters["Font"]) is { Count: 2 } font && objects.Resolve<PdfNumber>(font[1]) is { } size)
        {
            SetFont(font[0] is PdfReference reference ? $"{reference.ObjectNumber} {reference.Generation} R" : "", objects.Resolve<PdfObject>(font[0]), size.ToDouble());
        }
    }

    private void LineTo(double x, double y)
    {
        _current = _state.Ctm.Transform(x, y);
        _path.Add(new PathSegment(PathSegmentKind.LineTo, [_current]));
    }

    private void CurveTo((double X, double Y) control1, (double X, double Y) control2, (double X, double Y) end)
    {
        _current = end;
        _path.Add(new PathSegment(PathSegmentKind.CurveTo, [control1, control2, end]));
    }

    private void ClosePath()
    {
        if (_path.Count > 0)
        {
            _path.Add(new PathSegment(PathSegmentKind.Close, []));
            _current = _subpathStart;
        }
    }

    // A painting operator ends the path: reported when it was stroked, filled or clips (n without W paints nothing).
    private void Paint(bool stroke, bool fill, bool evenOdd)
    {
        if (_path.Count > 0 && (stroke || fill || _clip))
        {
            listener.PaintPath(new PathEvent([.. _path], stroke, fill, fill ? evenOdd : _clipEvenOdd, _clip, _state.LineWidth,
                _state.Ctm, _state.Fill, _state.Stroke, [.. _marked]));
        }

        _path.Clear();
        _clip = false;
    }

    // Do (8.8): an image is reported; a form's content runs in place, its /Matrix in front of the CTM and its
    // /Resources (or the page's) in use, its state saved and restored around it (8.10).
    private void XObject(string name)
    {
        if (Resource("XObject", name) is not PdfStream stream)
        {
            return;
        }

        string? subtype = objects.Resolve<PdfName>(stream.Dictionary["Subtype"])?.Value;
        if (subtype == "Image")
        {
            listener.DrawImage(new ImageEvent(_state.Ctm, name, stream, null, null, [.. _marked]));
            return;
        }

        if (subtype != "Form" || Operators is not null || _forms.Count >= MaxFormDepth || !_forms.Add(stream))
        {
            return;
        }

        byte[] content;
        try
        {
            content = Filters.StreamFilters.Decode(stream, objects);
        }
        catch (Exception e) when (e is FormatException or NotSupportedException)
        {
            _forms.Remove(stream);
            return;
        }

        var (state, resources, floor, saved, marked) = (_state.Clone(), _resources, _floor, _saved.Count, _marked.Count);
        var (textMatrix, lineMatrix) = (_textMatrix, _lineMatrix);
        try
        {
            if (objects.Resolve<PdfArray>(stream.Dictionary["Matrix"]) is { Count: 6 } matrix && matrix.Select(objects.Resolve<PdfNumber>).ToArray() is [{ } a, { } b, { } c, { } d, { } e, { } f])
            {
                _state.Ctm = new Matrix(a.ToDouble(), b.ToDouble(), c.ToDouble(), d.ToDouble(), e.ToDouble(), f.ToDouble()) * _state.Ctm;
            }

            _resources = objects.Resolve<PdfDictionary>(stream.Dictionary["Resources"]) ?? _resources;
            _floor = saved;
            Execute(content);
        }
        finally
        {
            while (_saved.Count > saved)
            {
                _saved.Pop();
            }

            _marked.RemoveRange(Math.Min(marked, _marked.Count), Math.Max(0, _marked.Count - marked));
            (_state, _resources, _floor, _textMatrix, _lineMatrix) = (state, resources, floor, textMatrix, lineMatrix);
            _path.Clear();
            _forms.Remove(stream);
        }
    }

    // BI key value ... ID data EI (8.9.7): the dictionary's entries, then the data up to an EI that stands alone.
    private void InlineImage(byte[] content, PdfLexer lexer)
    {
        var dictionary = new PdfDictionary();
        while (true)
        {
            Token key = lexer.Next();
            if (key.Kind == TokenKind.EndOfFile)
            {
                if (Strict)
                {
                    throw new PdfParseException("Incomplete inline image dictionary", key.Position);
                }

                return;
            }

            if (key is { Kind: TokenKind.Keyword, Text: "ID" })
            {
                break;
            }

            if (key.Kind != TokenKind.Name)
            {
                continue;
            }

            var parser = new PdfParser(content, lenient: true) { Position = lexer.Position };
            try
            {
                dictionary[key.Text!] = parser.ParseObject();
            }
            catch (PdfParseException) when (!Strict)
            {
                return;
            }

            lexer.Position = parser.Position;
        }

        int start = Math.Min(lexer.Position + 1, content.Length); // ID is followed by one white-space character
        int end = start;
        while (end + 1 < content.Length && !(content[end] == 'E' && content[end + 1] == 'I'
            && (end == start || PdfLexer.IsWhitespace(content[end - 1]))
            && (end + 2 == content.Length || PdfLexer.IsWhitespace(content[end + 2]) || PdfLexer.IsDelimiter(content[end + 2]))))
        {
            end++;
        }

        if (Strict && end + 1 >= content.Length)
        {
            throw new PdfParseException("Incomplete inline image data", start);
        }

        int dataEnd = end > start && PdfLexer.IsWhitespace(content[end - 1]) ? end - 1 : end;
        lexer.Position = Math.Min(end + 2, content.Length);
        listener.DrawImage(new ImageEvent(_state.Ctm, null, null, dictionary, content[start..Math.Max(start, dataEnd)], [.. _marked]));
    }

    // A named resource of the current resources (7.8.3), such as a font or an XObject.
    private PdfObject? Resource(string category, string name) =>
        objects.Resolve<PdfObject>(objects.Resolve<PdfDictionary>(_resources?[category])?[name]) is { } value and not PdfNull ? value : null;

    // A color space's initial color (8.6.8): black for the device spaces, the first values of others.
    private static PaintColor Initial(string space) => new(space, space switch
    {
        "DeviceGray" or "G" => [0],
        "DeviceRGB" or "RGB" => [0, 0, 0],
        "DeviceCMYK" or "CMYK" => [0, 0, 0, 1],
        _ => [],
    });

    // The last count operands, as numbers; null when there are fewer, or one isn't a number.
    private static double[]? Numbers(List<PdfObject> operands, int count)
    {
        if (operands.Count < count)
        {
            return null;
        }

        var values = new double[count];
        for (int i = 0; i < count; i++)
        {
            if (operands[operands.Count - count + i] is not PdfNumber number)
            {
                return null;
            }

            values[i] = number.ToDouble();
        }

        return values;
    }

    private static T? Last<T>(List<PdfObject> operands)
        where T : PdfObject => operands.Count > 0 ? operands[^1] as T : null;

    // What q saves and Q restores (8.4.1, 9.3.1); the text and line matrices belong to the text object instead.
    private sealed class State
    {
        public Matrix Ctm { get; set; } = Matrix.Identity;

        public double LineWidth { get; set; } = 1;

        public PaintColor Fill { get; set; } = PaintColor.Black;

        public PaintColor Stroke { get; set; } = PaintColor.Black;

        public double CharacterSpacing { get; set; }

        public double WordSpacing { get; set; }

        public double HorizontalScaling { get; set; } = 1;

        public double Leading { get; set; }

        public ReadFont? Font { get; set; }

        public string FontName { get; set; } = "";

        public double FontSize { get; set; }

        public int RenderingMode { get; set; }

        public double Rise { get; set; }

        public State Clone() => (State)MemberwiseClone();
    }
}

/// <summary>What a <see cref="ContentInterpreter"/> tells of each operator once it has run.</summary>
internal interface IOperatorListener
{
    /// <summary>
    /// An operator has run: its operands, and where it is in <paramref name="content"/>, from its first operand to the
    /// end of the operator (for <c>BI</c>, to the end of its <c>EI</c>). Events it caused have been reported before.
    /// </summary>
    void Operator(string name, IReadOnlyList<PdfObject> operands, byte[] content, int start, int end);
}
