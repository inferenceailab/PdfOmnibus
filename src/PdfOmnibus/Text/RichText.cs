using System.Globalization;
using System.Text;
using PdfOmnibus.Content;

namespace PdfOmnibus.Text;

/// <summary>A run of text in one style: its font and size, color, and whether it is underlined.</summary>
/// <param name="Text">The text; a line feed starts a new paragraph.</param>
/// <param name="Style">Its font and size. The spans' alignment and spacing come from <see cref="RichTextBlock.Create"/>.</param>
public sealed record TextSpan(string Text, TextStyle Style)
{
    /// <summary>The text's color. Default black.</summary>
    public Color Color { get; init; } = Color.Black;

    /// <summary>Whether a line is drawn under the text (not under the spaces at its end).</summary>
    public bool Underline { get; init; }

    /// <summary>
    /// Whether pairs of letters the font kerns, by its GPOS or kern table, are moved as it says
    /// (<see cref="Fonts.Font.GetKerning(char, char)"/>): pairs within the span's words, and across a break opportunity
    /// inside one, as after a hyphen; not pairs with a space, as Antenna House Formatter leaves them. Default false.
    /// </summary>
    public bool Kerning { get; init; }

    /// <summary>
    /// An object the line holds in place of text, as if it were a character: an image, a box laid out elsewhere. The
    /// span's text is one object replacement character (U+FFFC) for each; the line makes room for it and leaves drawing
    /// it to the caller, at its piece's place. Null for text.
    /// </summary>
    public InlineObject? Object { get; init; }

    /// <summary>How far the text sits above the line's baseline, in points; negative below it: superscripts, subscripts.</summary>
    public double Rise { get; init; }

    /// <summary>
    /// How wide the letters and the spaces between them are, in percent of the font's own (<c>Tz</c>, 9.3.4): 80 for text
    /// squeezed to four fifths of its width, as high as before. Lines break by the widths this gives. Default 100.
    /// </summary>
    public double HorizontalScaling { get; init; } = 100;

    /// <summary>
    /// Whether the spaces a line ends with in this span count when the line is aligned, as preserved white space does:
    /// XSL's <c>white-space-treatment="preserve"</c> in Antenna House, CSS's <c>pre</c> and <c>pre-wrap</c> in WeasyPrint.
    /// Otherwise a line leaves them out, as it leaves them out of whether its words fit. Default false.
    /// </summary>
    public bool PreserveSpaces { get; init; }
}

/// <summary>An object placed in a line of rich text as if it were a character (see <see cref="TextSpan.Object"/>).</summary>
/// <param name="Width">Its width in points.</param>
/// <param name="Ascent">How far it reaches above the baseline, in points.</param>
/// <param name="Descent">How far it reaches below the baseline, in points: positive below it.</param>
public sealed record InlineObject(double Width, double Ascent, double Descent)
{
    /// <summary>
    /// Whether it takes the room its line has left, shared with the line's other stretching objects (a leader, say):
    /// <see cref="Width"/> is then its least. Its lines are not justified.
    /// </summary>
    public bool Stretches { get; init; }

    /// <summary>What the caller needs to draw it.</summary>
    public object? Tag { get; init; }
}

/// <summary>Text of one span on one line, at its place.</summary>
/// <param name="Span">Which span the text is from.</param>
/// <param name="Text">The text, with the spaces after it: shown, they draw nothing but keep the words apart for readers.</param>
/// <param name="X">Where it starts, in points from the block's left edge.</param>
/// <param name="Width">How wide it is without the spaces at its end.</param>
public sealed record RichTextPiece(int Span, string Text, double X, double Width);

/// <summary>One line of a <see cref="RichTextBlock"/>.</summary>
/// <param name="Start">Where the line starts in the spans' text, taken together.</param>
/// <param name="Pieces">The line's text, span by span, left to right.</param>
/// <param name="Top">The line's top, in points below the block's top.</param>
/// <param name="Height">The line's height: its largest font's line height, times the line spacing.</param>
/// <param name="Baseline">The baseline, in points below the block's top: the same for every span on the line.</param>
/// <param name="Width">The width of the text on the line, without the spaces at its end.</param>
/// <param name="EndsParagraph">True for the last line of a paragraph.</param>
public sealed record RichTextLine(int Start, IReadOnlyList<RichTextPiece> Pieces, double Top, double Height, double Baseline, double Width, bool EndsParagraph);

/// <summary>
/// A paragraph (or several) in mixed styles, broken into lines of a given width: words in bold, a larger size, another
/// color. Lines break where Unicode allows (UAX #14, as <see cref="TextBlock"/> does); a word longer than a line is
/// broken between characters. Spans of different sizes share each line's baseline.
/// </summary>
/// <remarks>
/// Each character is drawn with its span's font, one glyph per character, as <see cref="ContentBuilder.ShowText"/>
/// draws it. For text that needs shaping (Arabic, Devanagari), right-to-left order, or fallback fonts, use
/// <see cref="TextBlock"/>, which has one style.
/// </remarks>
public sealed class RichTextBlock
{
    private RichTextBlock(IReadOnlyList<TextSpan> spans, double width, IReadOnlyList<RichTextLine> lines, double height)
    {
        Spans = spans;
        Width = width;
        Lines = lines;
        Height = height;
    }

    /// <summary>The spans, as given.</summary>
    public IReadOnlyList<TextSpan> Spans { get; }

    /// <summary>The width the lines were broken to.</summary>
    public double Width { get; }

    /// <summary>The lines, top to bottom.</summary>
    public IReadOnlyList<RichTextLine> Lines { get; }

    /// <summary>The height of all the lines, with the spacing after paragraphs between them.</summary>
    public double Height { get; }

    /// <summary>Breaks the spans into lines of <paramref name="width"/> points.</summary>
    /// <param name="spans">The text, span by span.</param>
    /// <param name="width">The width of a line, in points.</param>
    /// <param name="alignment">Where lines sit between the edges; <see cref="TextAlignment.Justify"/> widens the spaces of all but a paragraph's last line.</param>
    /// <param name="lineSpacing">Times each line's height: 1 is single spacing.</param>
    /// <param name="paragraphSpacing">Extra space after each paragraph but the last, in points.</param>
    /// <exception cref="ArgumentException">A span's font lacks a character of its text.</exception>
    public static RichTextBlock Create(IReadOnlyList<TextSpan> spans, double width, TextAlignment alignment = TextAlignment.Start,
        double lineSpacing = 1, double paragraphSpacing = 0)
    {
        ArgumentNullException.ThrowIfNull(spans);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        string text = string.Concat(spans.Select(span => span.Text));
        var spanOf = new int[text.Length];
        int at = 0;
        for (int s = 0; s < spans.Count; s++)
        {
            string shown = Shown(spans[s].Text);
            if (spans[s].Object is not null)
            {
                if (spans[s].Text.Any(c => c != ObjectCharacter))
                {
                    throw new ArgumentException($"Span {s} is an object; its text is object replacement characters (U+FFFC) only.", nameof(spans));
                }
            }
            else if (!spans[s].Style.Font.CanShow(shown))
            {
                throw new ArgumentException($"The font of span {s} can't show all of \"{spans[s].Text}\".", nameof(spans));
            }

            Array.Fill(spanOf, s, at, spans[s].Text.Length);
            at += spans[s].Text.Length;
        }

        // Units: the text between two break opportunities, each in pieces where spans change.
        var units = new List<Unit>();
        int start = 0;
        foreach (LineBreak opportunity in text.Length == 0 ? [] : LineBreaker.FindBreaks(text))
        {
            units.AddRange(Split(new Unit(start, opportunity.Index, opportunity.IsMandatory), text, spanOf, spans, width));
            start = opportunity.Index;
        }

        var lines = new List<RichTextLine>();
        var line = new List<Unit>();
        double top = 0;

        void Finish(bool endsParagraph)
        {
            if (line.Count == 0)
            {
                return;
            }

            lines.Add(Line(line, text, spanOf, spans, width, top, alignment, lineSpacing, endsParagraph));
            top = lines[^1].Top + lines[^1].Height + (endsParagraph ? paragraphSpacing : 0);
            line.Clear();
        }

        foreach (Unit unit in units)
        {
            double before = line.Sum(u => u.Measure(text, spanOf, spans).Full);
            if (line.Count > 0 && before + unit.Measure(text, spanOf, spans).Visible > width + 1e-9)
            {
                Finish(endsParagraph: false);
            }

            line.Add(unit);
            if (unit.Mandatory)
            {
                Finish(endsParagraph: true);
            }
        }

        Finish(endsParagraph: true);
        double height = lines.Count == 0 ? 0 : lines[^1].Top + lines[^1].Height;
        return new RichTextBlock(spans, width, lines, height);
    }

    /// <summary>The spans from a position in their text on: what is left to lay out after some lines are drawn.</summary>
    public static IReadOnlyList<TextSpan> From(IReadOnlyList<TextSpan> spans, int position)
    {
        var rest = new List<TextSpan>();
        int at = 0;
        foreach (TextSpan span in spans)
        {
            int end = at + span.Text.Length;
            if (end > position)
            {
                rest.Add(position > at ? span with { Text = span.Text[(position - at)..] } : span);
            }

            at = end;
        }

        return rest;
    }

    // A line's pieces, placed: merged by span, aligned, on a shared baseline.
    private static RichTextLine Line(List<Unit> units, string text, int[] spanOf, IReadOnlyList<TextSpan> spans, double width,
        double top, TextAlignment alignment, double lineSpacing, bool endsParagraph)
    {
        double ascent = 0, descent = 0, natural = 0;
        int stretching = 0;
        foreach (int s in units.SelectMany(u => Enumerable.Range(u.Start, u.End - u.Start)).Select(i => spanOf[i]).Distinct())
        {
            TextStyle style = spans[s].Style;
            if (spans[s].Object is { } item)
            {
                ascent = Math.Max(ascent, item.Ascent);
                descent = Math.Min(descent, -item.Descent);
                stretching += item.Stretches ? units.Sum(u => Enumerable.Range(u.Start, u.End - u.Start).Count(i => spanOf[i] == s)) : 0;
                continue;
            }

            ascent = Math.Max(ascent, (style.Font.Ascender * style.Size / 1000) + spans[s].Rise);
            descent = Math.Min(descent, (style.Font.Descender * style.Size / 1000) + spans[s].Rise);
            natural = Math.Max(natural, style.Font.GetLineHeight(style.Size));
        }

        double height = Math.Max(natural * lineSpacing, ascent - descent);
        double baseline = top + ascent + ((height - (ascent - descent)) / 2);
        var measures = units.Select(u => u.Measure(text, spanOf, spans)).ToList();
        double visible = measures.Take(measures.Count - 1).Sum(m => m.Full) + measures[^1].Aligned;

        // Stretching objects share the room the line has left, which then has none for alignment or justification.
        double stretch = stretching > 0 ? Math.Max(0, width - visible) / stretching : 0;
        visible += stretch * stretching;

        // Kerned spans kern across words too, which measuring the words one by one leaves out.
        for (int u = 1; u < units.Count; u++)
        {
            int at = units[u].Start;
            if (spanOf[at] == spanOf[at - 1] && spans[spanOf[at]].Kerning)
            {
                TextStyle style = spans[spanOf[at]].Style;
                visible += Kern(style.Font, Rune.GetRuneAt(text, char.IsLowSurrogate(text[at - 1]) && at > 1 ? at - 2 : at - 1), Rune.GetRuneAt(text, at)) * style.Size / 1000 * spans[spanOf[at]].HorizontalScaling / 100;
            }
        }

        int gaps = units.Count - 1;
        double x = alignment switch
        {
            TextAlignment.Center => (width - visible) / 2,
            TextAlignment.Right or TextAlignment.End => width - visible,
            _ => 0,
        };
        double extra = alignment == TextAlignment.Justify && !endsParagraph && gaps > 0 && stretching == 0 ? Math.Max(0, width - visible) / gaps : 0;

        var pieces = new List<RichTextPiece>();
        for (int u = 0; u < units.Count; u++)
        {
            foreach (var (s, from, to) in units[u].Pieces(spanOf))
            {
                string piece = Shown(text[from..to]);
                if (piece.Length > 0)
                {
                    TextStyle style = spans[s].Style;
                    bool kerning = spans[s].Kerning;
                    if (kerning && pieces.Count > 0 && pieces[^1].Span == s && pieces[^1].Text.Length > 0)
                    {
                        // The pair across two words of the span, as within a word.
                        x += Kern(style.Font, Rune.GetRuneAt(pieces[^1].Text, LastRune(pieces[^1].Text)), Rune.GetRuneAt(piece, 0)) * style.Size / 1000 * spans[s].HorizontalScaling / 100;
                    }

                    double full = SpanWidth(spans[s], piece) + (spans[s].Object is { Stretches: true } ? stretch * piece.Length : 0);
                    pieces.Add(new RichTextPiece(s, piece, x, spans[s].Object is null ? SpanWidth(spans[s], TrimSpaces(piece)) : full));
                    x += full;
                }
            }

            x += extra;
        }

        int start = units[0].Start;
        return new RichTextLine(start, pieces, top, height, baseline, visible, endsParagraph);
    }

    // A unit wider than a line on its own is broken between characters (grapheme clusters).
    private static IEnumerable<Unit> Split(Unit unit, string text, int[] spanOf, IReadOnlyList<TextSpan> spans, double width)
    {
        if (unit.Measure(text, spanOf, spans).Visible <= width + 1e-9)
        {
            yield return unit;
            yield break;
        }

        int start = unit.Start;
        double used = 0;
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(text[unit.Start..unit.End]);
        while (elements.MoveNext())
        {
            int from = unit.Start + elements.ElementIndex, to = from + elements.GetTextElement().Length;
            double w = SpanWidth(spans[spanOf[from]], Shown(text[from..to]));
            if (used > 0 && used + w > width + 1e-9)
            {
                yield return new Unit(start, from, false);
                start = from;
                used = 0;
            }

            used += w;
        }

        yield return new Unit(start, unit.End, unit.Mandatory);
    }

    /// <summary>
    /// A text without the spaces it ends with, which a line doesn't count when it is aligned: U+0020 and tabs. A no-break
    /// space, an en space and the other space characters keep their width, as XSL's suppress-at-line-break="auto" says
    /// (7.17.3) and Antenna House and WeasyPrint lay them out.
    /// </summary>
    internal static string TrimSpaces(string text) => text.TrimEnd(' ', '\t');

    /// <summary>The kerning between two characters, in glyph space units, when neither is a space: what kerned spans apply.</summary>
    internal static double Kern(Fonts.Font font, Rune left, Rune right) =>
        Rune.IsWhiteSpace(left) || Rune.IsWhiteSpace(right) ? 0 : font.GetKerning(left.Value, right.Value);

    private const char ObjectCharacter = (char)0xFFFC;

    // A piece of a span's width: its objects', or its text's.
    private static double SpanWidth(TextSpan span, string text) =>
        span.Object is { } item ? item.Width * text.Count(c => c == ObjectCharacter) : TextWidth(span.Style, text, span.Kerning) * span.HorizontalScaling / 100;

    // A text's width, with the kerning between its letters when the span is kerned.
    private static double TextWidth(TextStyle style, string text, bool kerning)
    {
        double width = style.Font.MeasureText(text, style.Size);
        if (!kerning)
        {
            return width;
        }

        Rune? previous = null;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (previous is { } left)
            {
                width += Kern(style.Font, left, rune) * style.Size / 1000;
            }

            previous = rune;
        }

        return width;
    }

    // Where the last character of a text starts: the high surrogate of a pair.
    private static int LastRune(string text) => text.Length > 1 && char.IsLowSurrogate(text[^1]) ? text.Length - 2 : text.Length - 1;

    // What a piece of text shows: without the line separators it may end with.
    private static string Shown(string text) =>
        string.Concat(text.Where(c => c is not ((char)0x0A or (char)0x0D or (char)0x2028 or (char)0x2029)));

    /// <summary>The text between two break opportunities.</summary>
    private readonly record struct Unit(int Start, int End, bool Mandatory)
    {
        public IEnumerable<(int Span, int From, int To)> Pieces(int[] spanOf)
        {
            int from = Start;
            for (int i = Start + 1; i <= End; i++)
            {
                if (i == End || spanOf[i] != spanOf[from])
                {
                    yield return (spanOf[from], from, i);
                    from = i;
                }
            }
        }

        // Its width with the spaces it ends with; without them, which is what must fit; and without those not preserved,
        // which is what a line ending with it is aligned by.
        public (double Full, double Visible, double Aligned) Measure(string text, int[] spanOf, IReadOnlyList<TextSpan> spans)
        {
            double full = 0, visible = 0, aligned = 0;
            foreach (var (s, from, to) in Pieces(spanOf))
            {
                string piece = Shown(text[from..to]);
                double width = SpanWidth(spans[s], piece);
                string kept = TrimSpaces(piece);
                visible = kept.Length > 0 ? full + SpanWidth(spans[s], kept) : visible;
                aligned = spans[s].PreserveSpaces && piece.Length > 0 ? full + width : kept.Length > 0 ? full + SpanWidth(spans[s], kept) : aligned;
                full += width;
            }

            return (full, visible, aligned);
        }
    }
}
