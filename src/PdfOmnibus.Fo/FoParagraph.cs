using System.Globalization;
using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Layout;
using PdfOmnibus.Text;

namespace PdfOmnibus.Fo;

/// <summary>
/// A paragraph: the text and inline formatting objects between a block's block-level children, in lines of the
/// block's line height (7.16.4), aligned as text-align says.
/// </summary>
/// <remarks>
/// <para><b>White space</b> is handled as XSL 1.1 says (7.16.7 to 7.16.12): runs collapse to one space, line feeds
/// become spaces unless preserved, and spaces at the start and end of the paragraph and around a preserved line feed
/// go.</para>
/// <para><b>wrap-option="no-wrap"</b> keeps each line whole however long; past the block's edge it overflows, and an
/// <c>overflow="hidden"</c> box around it clips it.</para>
/// <para><b>Pages:</b> the paragraph breaks between lines, leaving at least <c>orphans</c> lines at the bottom of a
/// page and taking at least <c>widows</c> to the top of the next (both 2 at first).</para>
/// </remarks>
internal sealed class FoParagraph : LayoutElement, IFoIntrinsic
{
    private const double Tolerance = 1e-6, Unbounded = 1e7;
    private readonly FoElement _block;
    private readonly List<FoNode> _items;
    private readonly FoState _state;
    private readonly bool _numbered; // shows the page number, so it is made again for each page until it starts
    private readonly bool _noWrap;
    private readonly TextAlignment _alignment;
    private readonly int _orphans, _widows;
    private List<TextSpan>? _spans;
    private List<FoElement?> _links = []; // the fo:basic-link of each span, if any
    private List<FoElement?> _notes = []; // the fo:footnote whose citation each span is, if any
    private List<FoElement> _styles = []; // the formatting object each span's text is in
    private readonly Dictionary<FoElement, FoGraphic> _graphics = new(ReferenceEqualityComparer.Instance); // graphics within the text
    private readonly Dictionary<FoElement, LayoutElement> _containers = new(ReferenceEqualityComparer.Instance); // inline containers' content
    private List<(FoElement Inline, int Start, int End)> _decorations = []; // inlines with a background, border or padding: their edges' spans
    private double _spacing = 1; // the lines' height over the block font's natural line height
    private int _spansFor; // the page the spans were made for
    private int _position; // where the text not yet drawn starts
    private bool _started;
    private (double Width, int Position, double Scale, RichTextBlock Block, LineBox[] Boxes)? _layout;
    private readonly bool _cssLines; // line-stacking-strategy="line-height": lines as CSS stacks them

    private FoParagraph(FoElement block, List<FoNode> items, FoState state)
    {
        _block = block;
        _items = items;
        _state = state;
        _numbered = items.OfType<FoElement>().Any(e => e.Name is "page-number" or "page-number-citation" or "retrieve-marker"
            || Descendants(e).Any(d => d.Name is "page-number" or "page-number-citation" or "retrieve-marker"));
        _noWrap = block.Get("wrap-option") == "no-wrap";
        _alignment = block.Get("text-align") switch
        {
            "center" => TextAlignment.Center,
            "end" or "right" => TextAlignment.Right,
            "justify" => TextAlignment.Justify,
            _ => TextAlignment.Start,
        };
        _orphans = Count(block, "orphans");
        _widows = Count(block, "widows");
        _cssLines = block.Get("line-stacking-strategy") == "line-height";
        Unapplied(block, state);
    }

    // Properties PdfOmnibus accepts but doesn't apply to text yet: said once a document, not ignored silently.
    private static void Unapplied(FoElement block, FoState state)
    {
        if (block.Get("text-indent") is var indent && indent.Trim() is not ("0pt" or "0" or "") && block.Points("text-indent") != 0)
        {
            state.Warn("text-indent isn't applied yet: first lines start where the block's other lines do.");
        }

        if (block.Get("text-align-last") is not ("relative" or "start" or "left" or ""))
        {
            state.Warn("text-align-last isn't applied yet: a justified block's last line is aligned at its start.");
        }

        if (block.Get("visibility") is "hidden" or "collapse")
        {
            state.Warn("visibility=\"hidden\" isn't applied yet: the text is drawn.");
        }

        if (block.Get("hyphenate") == "true")
        {
            state.Warn("hyphenate isn't applied yet: words aren't hyphenated at line ends.");
        }
    }

    /// <summary>A line's place: its top below the first line's, its height, and its baseline below its top.</summary>
    private readonly record struct LineBox(double Top, double Height, double Baseline);

    /// <summary>Text in a style; or an object in the line (an inline's edge, a leader), its text an object character.</summary>
    private readonly record struct Piece(string Text, FoElement Style, InlineObject? Object = null)
    {
        public static implicit operator Piece((string Text, FoElement Style) piece) => new(piece.Text, piece.Style);
    }

    /// <summary>An inline container's content, laid out this wide and high.</summary>
    private sealed record ContainerBox(LayoutElement Content, double Width, double Height);

    /// <summary>The start or end of an inline with a background, border or padding: as wide as its border and padding.</summary>
    private sealed record InlineEdge(FoElement Inline, bool Start);

    /// <summary>The paragraph of these items: a rule for a leader alone on its line, null for only white space.</summary>
    public static LayoutElement? Create(FoElement block, List<FoNode> items, FoState state)
    {
        FoElement[] elements = [.. items.OfType<FoElement>()];
        if (elements is [{ Name: "leader" } leader] && items.OfType<FoText>().All(text => string.IsNullOrWhiteSpace(text.Text)))
        {
            return new FoRuleLine(block, leader, state);
        }

        if (elements is [{ Name: "external-graphic" or "instream-foreign-object" } graphic] && items.OfType<FoText>().All(text => string.IsNullOrWhiteSpace(text.Text)))
        {
            return graphic is { Name: "instream-foreign-object", Drawing: null } ? null : new FoGraphicLine(block, new FoGraphic(graphic, state), state); // empty: nothing to draw
        }

        var paragraph = new FoParagraph(block, items, state);
        return paragraph.Spans().Count == 0 && !paragraph._numbered ? null : paragraph; // a citation has no text until pages are counted
    }

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available)
    {
        if (Layout(available.Width) is not { } block)
        {
            return SpacePlan.Empty;
        }

        LineBox[] boxes = _layout!.Value.Boxes;
        int fit = Fit(block, boxes, available.Height);
        return fit == 0 ? SpacePlan.Wrap
            : fit == block.Lines.Count ? SpacePlan.Full(available.Width, Bottom(boxes, fit))
            : SpacePlan.Partial(available.Width, Bottom(boxes, fit));
    }

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        if (Layout(available.Width) is not { } block)
        {
            return;
        }

        LineBox[] boxes = _layout!.Value.Boxes;
        int fit = Fit(block, boxes, available.Height);
        if (canvas.Content is { } content && fit > 0)
        {
            // Each line on its own: its baseline where its line box puts it, and a line kept whole (no-wrap) placed by
            // the alignment, as it may be wider than the block.
            for (int i = 0; i < fit; i++)
            {
                RichTextLine line = block.Lines[i];
                LineBox box = boxes[i];
                double free = available.Width - line.Width;
                double x = !_noWrap ? 0 : _alignment switch { TextAlignment.Center => free / 2, TextAlignment.Right => free, _ => 0 };
                double top = canvas.Top - box.Top - box.Baseline + (line.Baseline - line.Top);
                DrawDecorations(content, block, line, canvas.Left + x, canvas.Top - box.Top - box.Baseline);
                content.DrawText(block, i, 1, canvas.Left + x, top);
                DrawObjects(canvas, content, block, line, canvas.Left + x, canvas.Top - box.Top - box.Baseline);
                RecordLinks(canvas, block, line, box.Height, canvas.Left + x, canvas.Top - box.Top);
            }
        }

        if (fit > 0 && _notes.Any(n => n is not null))
        {
            _state.CommitFootnotes(Footnotes(block, fit)); // their bodies go to this page's foot
        }

        _position += fit == block.Lines.Count ? block.Spans.Sum(span => span.Text.Length) : block.Lines[fit].Start;
        _started = true;
        _layout = null;
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        _position = 0;
        _started = false;
        _layout = null;
        _spans = null;
    }

    /// <inheritdoc/>
    public double? MaxContentWidth()
    {
        List<TextSpan> spans = Spans();
        if (spans.Count == 0)
        {
            return 0;
        }

        RichTextBlock block = RichTextBlock.Create(Sized(spans, 0, maxContent: true), Unbounded, TextAlignment.Start);
        return block.Lines.Count == 0 ? 0 : block.Lines.Max(line => line.Width);
    }

    /// <inheritdoc/>
    public double? MinContentWidth()
    {
        if (_noWrap)
        {
            return MaxContentWidth();
        }

        // The widest run between two break opportunities, without the spaces it ends with.
        IReadOnlyList<TextSpan> spans = Sized(Spans(), 0, maxContent: true);
        string text = string.Concat(spans.Select(span => span.Text));
        var spanOf = new int[text.Length];
        for (int s = 0, at = 0; s < spans.Count; at += spans[s].Text.Length, s++)
        {
            Array.Fill(spanOf, s, at, spans[s].Text.Length);
        }

        double widest = 0;
        int start = 0;
        foreach (LineBreak opportunity in text.Length == 0 ? [] : LineBreaker.FindBreaks(text))
        {
            int end = opportunity.Index;
            while (end > start && text[end - 1] is ' ' or '\t') // as lines trim them (RichTextBlock.TrimSpaces)
            {
                end--;
            }

            double width = 0;
            for (int from = start; from < end;)
            {
                int to = from;
                while (to < end && spanOf[to] == spanOf[from])
                {
                    to++;
                }

                TextSpan span = spans[spanOf[from]];
                string piece = text[from..to].Replace("\n", "", StringComparison.Ordinal);
                width += span.Object is { } item ? item.Width * piece.Length : Kerned(span, piece);
                from = to;
            }

            widest = Math.Max(widest, width);
            start = opportunity.Index;
        }

        return widest;
    }

    // A piece of a span's text: its width, kerned as lines kern it (RichTextBlock), no pair with a space.
    private static double Kerned(TextSpan span, string piece)
    {
        double width = span.Style.Font.MeasureText(piece, span.Style.Size);
        if (!span.Kerning)
        {
            return width;
        }

        Rune? previous = null;
        foreach (Rune rune in piece.EnumerateRunes())
        {
            if (previous is { } left && !Rune.IsWhiteSpace(left) && !Rune.IsWhiteSpace(rune))
            {
                width += span.Style.Font.GetKerning(left.Value, rune.Value) * span.Style.Size / 1000;
            }

            previous = rune;
        }

        return width;
    }

    /// <summary>How wide the paragraph's last line is when laid out in this width: what a leader after it needs.</summary>
    internal double? LastLineWidth(double width)
    {
        List<TextSpan> spans = Spans();
        if (spans.Count == 0 || (width <= 0 && !_noWrap))
        {
            return null;
        }

        RichTextBlock block = RichTextBlock.Create(spans, _noWrap ? Unbounded : width, TextAlignment.Start);
        return block.Lines.Count == 0 ? null : block.Lines[^1].Width;
    }

    // The rest of the text in lines of this width; null when all of it is drawn.
    private RichTextBlock? Layout(double width)
    {
        List<TextSpan> spans = Spans();
        double scale = _state.Condenser?.Scale ?? 1;
        if (_layout is { } cached && cached.Width == width && cached.Position == _position && cached.Scale == scale)
        {
            return cached.Block.Lines.Count == 0 ? null : cached.Block;
        }

        IReadOnlyList<TextSpan> rest = Sized(RichTextBlock.From(spans, _position), width);
        if (rest.All(span => span.Text.Length == 0) || (width <= 0 && !_noWrap))
        {
            return null;
        }

        // Lines as high as line-height for the block's own font, which RichText sizes by the font's natural height.
        double natural = _state.Fonts.Select(_block.Get("font-family"), _block.FontStyle).GetLineHeight(_block.FontSize);
        double spacing = natural > 0 ? _block.LineHeight / natural : 1;
        _spacing = spacing;
        RichTextBlock block = RichTextBlock.Create(scale == 1 ? rest : [.. rest.Select(span => span with { HorizontalScaling = scale * 100 })],
            _noWrap ? Unbounded : width, _noWrap ? TextAlignment.Start : _alignment, spacing);
        LineBox[] boxes = Boxes(block);
        _layout = (width, _position, scale, block, boxes);
        if (_state.Condenser is { } condenser && scale == 1)
        {
            condenser.Note(this, boxes.Length == 0 ? 0 : Bottom(boxes, boxes.Length), Whole(rest, width, spacing));
        }

        return block.Lines.Count == 0 ? null : block;
    }

    // The text between its line feeds, as long as it is: what it and the objects in it need, for FoCondenser.
    private FoCondenser.Line[] Whole(IReadOnlyList<TextSpan> spans, double width, double spacing)
    {
        RichTextBlock block = RichTextBlock.Create(spans, Unbounded, TextAlignment.Start, spacing);
        LineBox[] boxes = Boxes(block);
        return [.. block.Lines.Select((line, i) =>
        {
            List<RichTextPiece> objects = [.. line.Pieces.Where(piece => block.Spans[piece.Span].Object is not null)];
            return new FoCondenser.Line(line.Width - objects.Sum(piece => piece.Width), objects.Sum(piece => block.Spans[piece.Span].Object!.Width * piece.Text.Length),
                boxes[i].Height, width, !_noWrap);
        })];
    }

    // How many lines to draw in the height: those that fit, less any that would leave too few on either side of a page.
    private int Fit(RichTextBlock block, LineBox[] boxes, double height)
    {
        // A line fits with the footnotes it cites, which take room at the page's foot (6.10.3); only when nothing would
        // start an empty page otherwise do lines fit without them.
        bool notes = _notes.Any(n => n is not null);
        int total = block.Lines.Count, fit = 0;
        while (fit < total && boxes[fit].Top + boxes[fit].Height
               + (notes ? _state.FootnoteRoomFor(Footnotes(block, fit + 1)) : 0) <= height + Tolerance)
        {
            fit++;
        }

        if (fit == 0 && notes && _state.Relaxed)
        {
            while (fit < total && boxes[fit].Top + boxes[fit].Height <= height + Tolerance)
            {
                fit++;
            }
        }

        if (fit == total || _state.Relaxed)
        {
            return fit;
        }

        fit = Math.Min(fit, total - _widows);
        return fit < _orphans ? 0 : fit;
    }

    private const char ObjectCharacter = (char)0xFFFC;

    // How far an inline container reaches below the baseline: its last line's descent, as its font and line height put it
    // (and as the lines are stacked), and the padding, border and space after its last block.
    private double ContainerDescent(FoElement container)
    {
        Font font = _state.Fonts.Select(container.Get("font-family"), container.FontStyle);
        double below = _cssLines ? InlineBox(font, container.FontSize, container).Below
            : container.LineHeight - FoStrut.Baseline(font, container.FontSize, container.LineHeight);
        if (container.ElementsNamed("block").LastOrDefault() is { } last)
        {
            below += last.Points("padding-bottom") + last.BorderWidth("bottom");
        }

        return below;
    }

    // A line's text's height: its largest font's line height times the lines' spacing; the block's line height without text.
    private double TextHeight(RichTextBlock block, RichTextLine line)
    {
        double height = 0;
        foreach (RichTextPiece piece in line.Pieces)
        {
            if (block.Spans[piece.Span] is { Object: null } text)
            {
                height = Math.Max(height, text.Style.Font.GetLineHeight(text.Style.Size) * _spacing);
            }
        }

        return height > 0 ? height : _block.LineHeight;
    }

    // The backgrounds and borders of the decorated inlines on a line, behind its text: from the start edge, or the line's
    // start, to the end edge, or the end of the inline's text there, and from the padding over the inline's box to the
    // padding under it: a box one em high, placed as FoStrut does, or in CSS lines from the font's ascent to its descent.
    // The left and right borders are drawn only where the inline starts and ends.
    private void DrawDecorations(ContentBuilder output, RichTextBlock block, RichTextLine line, double left, double baseline)
    {
        foreach (var (inline, start, end) in _decorations)
        {
            double? x0 = null, x1 = null;
            bool first = false, last = false;
            foreach (RichTextPiece piece in line.Pieces)
            {
                int own = Own(block, piece.Span);
                if (own >= start && own <= end)
                {
                    x0 ??= piece.X;
                    x1 = piece.X + piece.Width;
                    first |= own == start;
                    last |= own == end;
                }
            }

            if (x0 is not { } from || x1 is not { } to)
            {
                continue;
            }

            Font font = _state.Fonts.Select(inline.Get("font-family"), inline.FontStyle);
            double ascent = (font.UseTypoMetrics ? font.TypoAscender : font.Ascender) * inline.FontSize / 1000;
            double descent = -(font.UseTypoMetrics ? font.TypoDescender : font.Descender) * inline.FontSize / 1000;
            if (!_cssLines)
            {
                ascent = FoStrut.Baseline(font, inline.FontSize, inline.FontSize);
                descent = inline.FontSize - ascent;
            }

            var box = FoBox.Of(inline);
            double y = baseline + Raised(inline);
            double top = y + ascent + box.PaddingTop + box.Top.Width, bottom = y - descent - box.PaddingBottom - box.Bottom.Width;
            if (box.Background is { } color)
            {
                output.SaveState().SetFillColor(inline.Output(color)).Rectangle(left + from, bottom, to - from, top - bottom).Fill().RestoreState();
            }

            FoBorders.Draw(output, left + from, top, to - from, top - bottom, box with
            {
                Left = first ? box.Left : default,
                Right = last ? box.Right : default,
            }, drawTop: true, drawBottom: true);
        }
    }

    // A span of the lines laid out (the rest of the text, the spans drawn already left out) as one of the paragraph's.
    private int Own(RichTextBlock block, int span) => span + (_styles.Count - block.Spans.Count);

    // The graphics' and inline containers' spans sized for lines this wide: graphics as wide as their viewports, their
    // bottoms on the baseline; containers as wide as they say, else as their content (to the line's width), their last
    // line's baseline on the line's. Sized for the max-content width, a container is as wide as its content.
    private IReadOnlyList<TextSpan> Sized(IReadOnlyList<TextSpan> spans, double width, bool maxContent = false)
    {
        if (_graphics.Count == 0 && _containers.Count == 0)
        {
            return spans;
        }

        var sized = new List<TextSpan>(spans.Count);
        for (int s = 0; s < spans.Count; s++)
        {
            FoElement style = _styles[s + (_styles.Count - spans.Count)]; // spans drawn already are left out
            if (spans[s].Object is not null && _containers.TryGetValue(style, out LayoutElement? blocks))
            {
                double given = style.Length("width")?.Resolve(width) ?? style.Length("inline-progression-dimension")?.Resolve(width) ?? -1;
                double w = given >= 0 ? given : maxContent ? FoIntrinsic.Of(blocks) ?? 0 : Math.Min(FoIntrinsic.Of(blocks) ?? width, width);
                blocks.Reset();
                SpacePlan plan = blocks.Measure(new Size(w, FoContainer.Unbounded));
                blocks.Reset();
                double h = style.Length("height")?.Resolve(0) ?? (plan.Draws ? plan.Height : 0);
                double below = ContainerDescent(style), rise = Raised(style);
                sized.Add(spans[s] with { Object = new InlineObject(w, h - below + rise, below - rise) { Tag = new ContainerBox(blocks, w, h) } });
            }
            else if (spans[s].Object is not null && _graphics.TryGetValue(style, out FoGraphic? graphic))
            {
                var (viewport, content) = graphic.Size(width);
                double rise = Raised(graphic.Element);
                sized.Add(spans[s] with { Object = new InlineObject(viewport.Width, viewport.Height + rise, -rise) { Tag = (graphic, viewport, content) } });
            }
            else
            {
                sized.Add(spans[s]);
            }
        }

        return sized;
    }

    // The graphics on a line, at their pieces' places, their bottoms on the baseline (at y).
    private static void DrawObjects(LayoutCanvas canvas, ContentBuilder output, RichTextBlock block, RichTextLine line, double left, double baseline)
    {
        foreach (RichTextPiece piece in line.Pieces)
        {
            if (block.Spans[piece.Span].Object is { Tag: ValueTuple<FoGraphic, Size, Size>(var graphic, var viewport, var content) } item)
            {
                double x = left + piece.X;
                foreach (char _ in piece.Text)
                {
                    graphic.Draw(output, x, baseline + item.Ascent, viewport, content);
                    x += item.Width;
                }
            }
            else if (block.Spans[piece.Span].Object is { Tag: ContainerBox container } box)
            {
                container.Content.Reset();
                container.Content.Draw(canvas.Offset(left + piece.X - canvas.Left, canvas.Top - (baseline + box.Ascent)), new Size(container.Width, container.Height));
            }
            else if (block.Spans[piece.Span] is { Object.Tag: FoElement { Name: "leader" } leader } span)
            {
                DrawLeader(output, leader, span, left + piece.X, baseline + span.Rise, piece.Width);
            }
        }
    }

    // A leader's pattern across its width (7.22): a rule centered on the baseline, or dots in its font that end where it
    // ends; space draws nothing.
    private static void DrawLeader(ContentBuilder output, FoElement leader, TextSpan span, double x, double baseline, double width)
    {
        switch (leader.Get("leader-pattern"))
        {
            case "rule":
                double thickness = leader.Points("rule-thickness");
                FoBorders.Line(output, x, baseline - (thickness / 2), width, thickness, leader.Get("rule-style"), leader.Output(leader.Color("color") ?? Color.Black));
                break;
            case "dots":
                Font font = span.Style.Font;
                double dot = font.MeasureText(".", span.Style.Size);
                int count = dot > 0 ? (int)Math.Floor((width + 1e-6) / dot) : 0;
                if (count > 0)
                {
                    output.SaveState().SetFillColor(span.Color).BeginText().SetFont(font, span.Style.Size)
                        .SetTextMatrix(1, 0, 0, 1, x + width - (count * dot), baseline).ShowText(new string('.', count)).EndText().RestoreState();
                }

                break;
        }
    }

    // How far text in an element sits above the block's baseline: the baseline-shifts of the inlines it is in, added.
    private double Raised(FoElement element)
    {
        double rise = 0;
        for (FoElement? e = element; e is not null && e != _block; e = e.Parent)
        {
            rise += Shift(e);
        }

        return rise;
    }

    // How far an inline is raised by baseline-shift (7.13.3): super and sub by a third of the font size, a length or a
    // percentage of the line height.
    private static double Shift(FoElement element) => element.Get("baseline-shift").Trim() switch
    {
        "" or "baseline" => 0,
        "super" => element.FontSize / 3,
        "sub" => -element.FontSize / 3,
        var value => FoValues.Length($"{element.Path}: baseline-shift", value, element.FontSize).Resolve(element.LineHeight),
    };

    private static double Bottom(LineBox[] boxes, int lines) => boxes[lines - 1].Top + boxes[lines - 1].Height;

    // Where the lines go. As Antenna House stacks them, a line is as high as RichText makes it (its largest font's line
    // height times the block's spacing), its baseline where FoStrut says. As CSS stacks them (CSS 2.1, 10.8.1), a line
    // box reaches from the highest top to the lowest bottom of the block's strut and the inline boxes on it.
    private LineBox[] Boxes(RichTextBlock block)
    {
        var boxes = new LineBox[block.Lines.Count];
        Font font = _state.Fonts.Select(_block.Get("font-family"), _block.FontStyle);
        double top = 0;
        for (int i = 0; i < boxes.Length; i++)
        {
            RichTextLine line = block.Lines[i];
            if (!_cssLines)
            {
                // The text's line, its baseline where FoStrut puts it; a graphic within it reaches above with the
                // half-leading over it, as alone on a line.
                List<InlineObject> graphics = [.. line.Pieces.Select(p => block.Spans[p.Span].Object).OfType<InlineObject>().Where(o => o.Tag is ValueTuple<FoGraphic, Size, Size> or ContainerBox)];
                double textHeight = graphics.Count == 0 ? line.Height : TextHeight(block, line);
                double strut = FoStrut.Baseline(font, _block.FontSize, textHeight);
                double lineAbove = strut, lineBelow = textHeight - strut;
                if (graphics.Count > 0)
                {
                    double halfLeading = (textHeight - _block.FontSize) / 2;
                    lineAbove = Math.Max(strut, graphics.Max(o => o.Ascent) + halfLeading);
                    lineBelow = Math.Max(lineBelow, graphics.Max(o => o.Descent));
                }

                boxes[i] = new LineBox(top, lineAbove + lineBelow, lineAbove);
                top += lineAbove + lineBelow;
                continue;
            }

            var (above, below) = InlineBox(font, _block.FontSize, _block);
            foreach (int span in line.Pieces.Select(piece => piece.Span).Distinct())
            {
                TextSpan text = block.Spans[span];
                var (spanAbove, spanBelow) = text.Object is { } item ? (item.Ascent, item.Descent)
                    : InlineBox(text.Style.Font, text.Style.Size, _styles[Own(block, span)]) is var (a, b) ? (a + text.Rise, b - text.Rise) : default;
                (above, below) = (Math.Max(above, spanAbove), Math.Max(below, spanBelow));
            }

            boxes[i] = new LineBox(top, above + below, above);
            top += above + below;
        }

        return boxes;
    }

    // An inline box's reach above and below the baseline: the font's ascent and descent, as HarfBuzz takes them, with
    // half the leading (line-height less their sum) on each side. line-height normal is their sum, as in WeasyPrint.
    private static (double Above, double Below) InlineBox(Font font, double size, FoElement style)
    {
        double ascent = (font.UseTypoMetrics ? font.TypoAscender : font.Ascender) * size / 1000;
        double descent = -(font.UseTypoMetrics ? font.TypoDescender : font.Descender) * size / 1000;
        double halfLeading = style.Get("line-height").Trim() == "normal" ? 0 : (style.LineHeight - ascent - descent) / 2;
        return (ascent + halfLeading, descent + halfLeading);
    }

    // The spans of the paragraph, white space handled across them; made again for a new page until any is drawn.
    private List<TextSpan> Spans()
    {
        if (_spans is not null && !(_numbered && !_started && _spansFor != _state.Folio))
        {
            return _spans;
        }

        var pieces = new List<Piece>();
        foreach (FoNode item in _items)
        {
            Collect(item, pieces);
        }

        // Collapse and trim across spans (7.16.8 and 7.16.12): a space after a space (or at the start, or after a line
        // feed) goes, unless white-space-collapse is false and white-space-treatment preserve; one before a line feed
        // goes as white-space-treatment says. Each span remembers the fo:basic-link it is in, if any.
        var spans = new List<TextSpan>();
        var links = new List<FoElement?>();
        var notes = new List<FoElement?>();
        var styles = new List<FoElement>();
        bool afterSpace = true;
        foreach (var (text, style, item) in pieces)
        {
            if (item is not null)
            {
                // An inline's edge leaves white space as it was; a leader is content, as text is.
                Font itemFont = _state.Fonts.Select(style.Get("font-family"), style.FontStyle);
                spans.Add(new TextSpan(text, new TextStyle(itemFont, style.FontSize)) { Object = item, Rise = Raised(style) });
                links.Add(Link(style));
                notes.Add(null);
                styles.Add(style);
                afterSpace = item.Tag is InlineEdge && afterSpace;
                continue;
            }

            string treatment = style.Get("white-space-treatment");
            bool keepSpaces = treatment == "preserve" && style.Get("white-space-collapse") == "false";
            bool beforeLinefeed = treatment is "ignore-if-surrounding-linefeed" or "ignore-if-before-linefeed" or "ignore";
            var kept = new StringBuilder();
            foreach (char c in text)
            {
                if (c == '\n')
                {
                    // A preserved line feed: the space before it goes too.
                    if (beforeLinefeed && kept.Length > 0 && kept[^1] == ' ')
                    {
                        kept.Length--;
                    }
                    else if (beforeLinefeed && kept.Length == 0 && spans.Count > 0 && spans[^1].Text.EndsWith(' '))
                    {
                        spans[^1] = spans[^1] with { Text = spans[^1].Text[..^1] };
                    }

                    kept.Append('\n');
                    afterSpace = true;
                }
                else if (c == ' ')
                {
                    if (!afterSpace || keepSpaces)
                    {
                        kept.Append(' ');
                    }

                    afterSpace = true;
                }
                else
                {
                    kept.Append(c);
                    afterSpace = false;
                }
            }

            if (kept.Length > 0)
            {
                foreach (TextSpan span in Spans(kept.ToString(), style))
                {
                    spans.Add(span);
                    links.Add(Link(style));
                    notes.Add(Ancestor(style, "footnote"));
                    styles.Add(style);
                }
            }
        }

        // The paragraph's last space goes too, unless white space is preserved.
        bool preservedAtEnd = pieces.Count > 0 && pieces[^1].Style.Get("white-space-treatment") == "preserve";
        while (!preservedAtEnd && spans.Count > 0 && spans[^1].Text.EndsWith(' '))
        {
            string trimmed = spans[^1].Text.TrimEnd(' ');
            if (trimmed.Length == 0)
            {
                spans.RemoveAt(spans.Count - 1);
                links.RemoveAt(links.Count - 1);
                notes.RemoveAt(notes.Count - 1);
                styles.RemoveAt(styles.Count - 1);
            }
            else
            {
                spans[^1] = spans[^1] with { Text = trimmed };
            }
        }

        // Each decorated inline's spans, from its start edge to its end edge.
        var decorations = new List<(FoElement, int, int)>();
        var open = new Stack<int>();
        for (int s = 0; s < spans.Count; s++)
        {
            if (spans[s].Object?.Tag is InlineEdge { Start: true })
            {
                open.Push(s);
            }
            else if (spans[s].Object?.Tag is InlineEdge { Start: false } end && open.Count > 0)
            {
                decorations.Add((end.Inline, open.Pop(), s));
            }
        }

        _spans = spans;
        _links = links;
        _notes = notes;
        _styles = styles;
        _decorations = decorations;
        _spansFor = _state.Folio;
        _layout = null;
        return spans;
    }

    // A link's rectangle on a line: from its first piece's start to its last's end, one per run of pieces of the same
    // link; the formatter makes them link annotations once every id's place is known.
    private void RecordLinks(LayoutCanvas canvas, RichTextBlock block, RichTextLine line, double height, double left, double top)
    {
        if (canvas.Page is not { } page)
        {
            return;
        }

        for (int i = 0; i < line.Pieces.Count;)
        {
            FoElement? link = _links[Own(block, line.Pieces[i].Span)];
            int end = i + 1;
            while (end < line.Pieces.Count && _links[Own(block, line.Pieces[end].Span)] == link)
            {
                end++;
            }

            if (link is not null)
            {
                // As high as the link's font size, centered in the line: its em box, as Antenna House draws the link.
                double x0 = left + line.Pieces[i].X, x1 = left + line.Pieces[end - 1].X + line.Pieces[end - 1].Width;
                double size = Math.Min(link.FontSize, height), emTop = top - ((height - size) / 2);
                _state.Links.Add((page, x0, emTop - size, x1 - x0, size, link));
            }

            i = end;
        }
    }

    // The fo:basic-link a text is in, between its styling element and the block, if any.
    private FoElement? Link(FoElement style) => Ancestor(style, "basic-link");

    private FoElement? Ancestor(FoElement style, string name)
    {
        for (FoElement? e = style; e is not null && e != _block; e = e.Parent)
        {
            if (e.Name == name)
            {
                return e;
            }
        }

        return null;
    }

    // The footnotes cited in the first lines of the block, in order.
    private List<FoElement> Footnotes(RichTextBlock block, int lines)
    {
        var footnotes = new List<FoElement>();
        for (int i = 0; i < lines; i++)
        {
            foreach (RichTextPiece piece in block.Lines[i].Pieces)
            {
                if (_notes[Own(block, piece.Span)] is { } note && !footnotes.Contains(note))
                {
                    footnotes.Add(note);
                }
            }
        }

        return footnotes;
    }

    // The text of a node with the element whose properties style it; page numbers as the current page's.
    private void Collect(FoNode node, List<Piece> pieces)
    {
        switch (node)
        {
            case FoText text:
                pieces.Add((Normalize(text.Text, text.Parent!), text.Parent!));
                break;
            case FoElement { Name: "page-number" } number:
                pieces.Add((_state.Folio.ToString(CultureInfo.InvariantCulture), number));
                break;
            case FoElement { Name: "page-number-citation" } citation:
                // The page its id was on in the pass before; nothing yet in the first.
                if (_state.Cited.TryGetValue(citation.Get("ref-id"), out int page))
                {
                    pieces.Add((page.ToString(CultureInfo.InvariantCulture), citation));
                }

                break;
            case FoElement { Name: "retrieve-marker" } retrieve:
                // The retrieved marker's content, inheriting from here; nothing when no marker qualifies on this page.
                if (_state.Retrieve(retrieve) is { } retrieved)
                {
                    foreach (FoNode child in retrieved.CopyUnder(retrieve).Children)
                    {
                        Collect(child, pieces);
                    }
                }

                break;
            case FoElement { Name: "marker" } marker:
                _state.Warn($"An fo:marker inside text is not formatted yet; it was left out (at {marker.Path}).");
                break;
            case FoElement { Name: "footnote" } footnote when !footnote.ElementsNamed("footnote-body").Any():
                throw new FoException($"fo:footnote has no fo:footnote-body (at {footnote.Path}).");
            case FoElement { Name: "footnote" } footnote:
                // Its citation where it stands; its body at the foot of the page the citation is drawn on.
                foreach (FoNode child in footnote.Children.Where(c => c is not FoElement { Name: "footnote-body" }))
                {
                    Collect(child, pieces);
                }

                break;
            case FoElement { Name: "inline" or "basic-link" } inline:
                // A background, border or padding: edges as wide as the border and padding at the start and the end.
                bool decorated = inline.Color("background-color") is not null
                    || new[] { "top", "right", "bottom", "left" }.Any(side => inline.BorderWidth(side) > 0 || inline.Points($"padding-{side}") > 0);
                if (decorated)
                {
                    pieces.Add(new Piece(ObjectCharacter.ToString(), inline, new InlineObject(inline.BorderWidth("left") + inline.Points("padding-left"), 0, 0) { Tag = new InlineEdge(inline, true) }));
                }

                foreach (FoNode child in inline.Children)
                {
                    Collect(child, pieces);
                }

                if (decorated)
                {
                    pieces.Add(new Piece(ObjectCharacter.ToString(), inline, new InlineObject(inline.BorderWidth("right") + inline.Points("padding-right"), 0, 0) { Tag = new InlineEdge(inline, false) }));
                }

                break;
            case FoElement { Name: "leader" } leader:
                // A leader-length in percent fills what the line leaves (its maximum is the line); a length is fixed.
                string length = leader.Get("leader-length").Trim();
                InlineObject filler = length.EndsWith('%')
                    ? new InlineObject(0, 0, 0) { Stretches = true, Tag = leader }
                    : new InlineObject(leader.Points("leader-length"), 0, 0) { Tag = leader };
                pieces.Add(new Piece(ObjectCharacter.ToString(), leader, filler));
                break;
            case FoElement { Name: "instream-foreign-object", Drawing: null }:
                break; // empty: nothing to draw
            case FoElement { Name: "inline-container" } container:
                // Its blocks laid out apart, in the line as a character would be (6.6.8); sized when the line's width is known.
                if (!_containers.ContainsKey(container))
                {
                    _containers[container] = FoContent.Cell(container, _state);
                }

                pieces.Add((ObjectCharacter.ToString(), container));
                break;
            case FoElement { Name: "external-graphic" or "instream-foreign-object" } graphic:
                // In the line as a character would be, its bottom on the baseline; sized when the line's width is known.
                if (!_graphics.ContainsKey(graphic))
                {
                    _graphics[graphic] = new FoGraphic(graphic, _state);
                }

                pieces.Add((ObjectCharacter.ToString(), graphic));
                break;
            case FoElement element:
                _state.Warn($"fo:{element.Name} is not formatted yet; it was left out (at {element.Path}).");
                break;
        }
    }

    // Line feeds as linefeed-treatment says; other white space as one space each (collapsed later).
    private static string Normalize(string text, FoElement element)
    {
        string linefeeds = element.Get("linefeed-treatment");
        var normalized = new StringBuilder(text.Length);
        foreach (char c in text.Replace("\r\n", "\n", StringComparison.Ordinal))
        {
            if (c == '\n')
            {
                normalized.Append(linefeeds switch { "preserve" => "\n", "ignore" => "", "treat-as-zero-width-space" => "​", _ => " " });
            }
            else
            {
                normalized.Append(c is '\t' or '\r' ? ' ' : c);
            }
        }

        return normalized.ToString();
    }

    // A text's spans: in its family list's first font that has its characters, and where that one lacks some, in runs
    // of the first after it that has them (font fallback per character); its weight and style the nearest each has.
    private IEnumerable<TextSpan> Spans(string text, FoElement style)
    {
        IReadOnlyList<Font> fonts = _state.Fonts.SelectAll(style.Get("font-family"), style.FontWeight, style.FontStyle.HasFlag(FontStyle.Italic));
        if (_graphics.ContainsKey(style) || _containers.ContainsKey(style))
        {
            yield return new TextSpan(text, new TextStyle(fonts[0], style.FontSize)) { Object = new InlineObject(0, 0, 0) };
            yield break;
        }

        string shown = Transform(text, style.Get("text-transform"));
        if (fonts.Count == 1 || fonts[0].CanShow(shown.Replace("\n", "", StringComparison.Ordinal)))
        {
            yield return Span(shown, style, fonts[0]);
            yield break;
        }

        var run = new StringBuilder();
        Font? runFont = null;
        foreach (Rune character in shown.EnumerateRunes())
        {
            string piece = character.ToString();
            Font font = character.Value == '\n' ? runFont ?? fonts[0] : fonts.FirstOrDefault(f => f.CanShow(piece)) ?? runFont ?? fonts[0];
            if (runFont is not null && font != runFont)
            {
                yield return Span(run.ToString(), style, runFont);
                run.Clear();
            }

            runFont = font;
            run.Append(piece);
        }

        if (runFont is not null && run.Length > 0)
        {
            yield return Span(run.ToString(), style, runFont);
        }
    }

    private TextSpan Span(string text, FoElement style, Font font)
    {
        return new(Showable(text, font, style), new TextStyle(font, style.FontSize))
        {
            Rise = Raised(style),
            Color = style.Color("color") ?? Color.Black,
            Underline = style.Get("text-decoration").Contains("underline", StringComparison.Ordinal),
            // Antenna House's axf:kerning-mode: none, pair, or auto, which leaves it to the options.
            Kerning = style.Get("axf:kerning-mode") switch { "none" => false, "pair" => true, _ => _state.Options.Kerning },
            // Preserved spaces at a line's end count when it is aligned, at a wrap as at a line feed: Antenna House keeps
            // them there, though XSL's suppress-at-line-break="auto" would suppress them at a wrap (7.17.3).
            PreserveSpaces = style.Get("white-space-treatment") == "preserve",
        };
    }

    // What the font shows of the text: a zero-width format character it lacks (a zero-width space, a joiner) goes, any
    // other character it lacks is a question mark, with a warning. Fonts per character come with font fallback.
    private string Showable(string text, Font font, FoElement style)
    {
        if (font.CanShow(text.Replace("\n", "", StringComparison.Ordinal)))
        {
            return text;
        }

        var shown = new StringBuilder(text.Length);
        foreach (Rune character in text.EnumerateRunes())
        {
            if (character.Value == '\n' || font.CanShow(character.ToString()))
            {
                shown.Append(character.ToString());
            }
            else if (Rune.GetUnicodeCategory(character) != UnicodeCategory.Format)
            {
                shown.Append(font.CanShow("?") ? "?" : "");
                _state.Warn($"The font for \"{style.Get("font-family")}\" has no U+{character.Value:X4}; it was drawn as \"?\". A font resolver with a font that has it shows it (at {style.Path}).");
            }
        }

        return shown.ToString();
    }

    private static string Transform(string text, string transform) => transform switch
    {
        "uppercase" => text.ToUpperInvariant(),
        "lowercase" => text.ToLowerInvariant(),
        "capitalize" => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text),
        _ => text,
    };

    private static int Count(FoElement element, string property) =>
        int.TryParse(element.Get(property), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) && count > 0 ? count : 1;

    private static IEnumerable<FoElement> Descendants(FoElement element) => element.Elements.SelectMany(child => Descendants(child).Prepend(child));
}

/// <summary>
/// A leader as a rule (7.22): leader-length long and rule-thickness thick, centered on the baseline; alone on a line of
/// the block's line height placed by text-align, or after text on its last line where it fits.
/// </summary>
internal sealed class FoRuleLine : LayoutElement, IFoIntrinsic
{
    /// <inheritdoc/>
    public double? MaxContentWidth() => _leader.Points("leader-length", 0, 0);

    /// <inheritdoc/>
    public double? MinContentWidth() => MaxContentWidth();

    private readonly FoElement _block, _leader;
    private readonly FoState _state;
    private readonly FoParagraph? _after;
    private readonly bool _space;
    private bool _drawn;

    /// <param name="block">The block the leader is in.</param>
    /// <param name="leader">The leader.</param>
    /// <param name="state">The formatting run.</param>
    /// <param name="after">The text before the leader in the block, whose last line the leader goes on when it fits.</param>
    /// <param name="space">Whether a space separates that text from the leader.</param>
    public FoRuleLine(FoElement block, FoElement leader, FoState state, FoParagraph? after = null, bool space = false)
    {
        _block = block;
        _leader = leader;
        _state = state;
        _after = after;
        _space = space;
        if (leader.Get("leader-pattern") is not ("rule" or "space"))
        {
            state.Warn($"leader-pattern=\"{leader.Get("leader-pattern")}\" is not formatted yet; the leader is left blank (at {leader.Path}).");
        }
    }

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) =>
        _drawn ? SpacePlan.Empty
        : Shared(available.Width) is not null ? SpacePlan.Full(available.Width, 0)
        : _block.LineHeight <= available.Height + 1e-6 ? SpacePlan.Full(available.Width, _block.LineHeight)
        : SpacePlan.Wrap;

    // Where the leader starts on the text's last line, when it fits after it; null when it needs a line of its own.
    private double? Shared(double width)
    {
        double length = _leader.Points("leader-length", width, width);
        double space = _space ? _state.Fonts.Select(_block.Get("font-family"), _block.FontStyle).MeasureText(" ", _block.FontSize) : 0;
        return _after?.LastLineWidth(width) is { } used && used + space + length <= width + 1e-6 ? used + space : null;
    }

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        _drawn = true;
        if (canvas.Content is not { } content || _leader.Get("leader-pattern") != "rule")
        {
            return;
        }

        double length = _leader.Points("leader-length", available.Width, available.Width);
        double thickness = _leader.Points("rule-thickness");
        double free = available.Width - length;
        double x = _block.Get("text-align") switch { "center" => free / 2, "end" or "right" => free, _ => 0 };

        // The baseline as text on the line would have it: this line's, or the text's last line's, just above.
        Font font = _state.Fonts.Select(_block.Get("font-family"), _block.FontStyle);
        double baseline = canvas.Top - FoStrut.Baseline(font, _block.FontSize, _block.LineHeight);
        if (Shared(available.Width) is { } after)
        {
            (x, baseline) = (after, baseline + _block.LineHeight);
        }
        // Centered on the baseline, and drawn as Antenna House draws a solid rule: round caps, clipped to the rule's
        // length and three times its thickness, so viewers show a hairline the same way.
        string style = _leader.Get("rule-style");
        Color color = _leader.Color("color") ?? Color.Black;
        if (style != "solid" || length <= 0 || thickness <= 0)
        {
            FoBorders.Line(content, canvas.Left + x, baseline - (thickness / 2), length, thickness, style, color);
            return;
        }

        double left = canvas.Left + x;
        content.SaveStateAndClip(left, baseline - (1.5 * thickness), length, 3 * thickness)
            .SetLineCap(LineCap.Round).SetStrokeColor(color).SetLineWidth(thickness)
            .MoveTo(left, baseline).LineTo(left + length, baseline).Stroke()
            .RestoreState();
    }

    /// <inheritdoc/>
    public override void Reset() => _drawn = false;
}
