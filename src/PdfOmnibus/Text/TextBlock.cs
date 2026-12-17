using System.Globalization;
using System.Text;
using PdfOmnibus.Fonts;

namespace PdfOmnibus.Text;

/// <summary>How lines sit between the left and right edges of a <see cref="TextBlock"/>.</summary>
public enum TextAlignment
{
    /// <summary>Where the paragraph's text starts: the left edge for left-to-right text, the right edge for right-to-left.</summary>
    Start,

    /// <summary>Where the paragraph's text ends: the right edge for left-to-right text, the left edge for right-to-left.</summary>
    End,

    /// <summary>Lines start at the left edge.</summary>
    Left,
    /// <summary>Lines are centered.</summary>
    Center,
    /// <summary>Lines end at the right edge.</summary>
    Right,

    /// <summary>
    /// Both edges straight: the space left on a line is shared out between its spaces. The last line
    /// of each paragraph, and lines without spaces, are aligned to the start.
    /// </summary>
    Justify,
}

/// <summary>How a <see cref="TextBlock"/> is set: font, size, direction, alignment and spacing.</summary>
/// <param name="Font">A standard font (<c>StandardFont.Helvetica</c> converts) or an embedded <see cref="PdfFont"/>.</param>
/// <param name="Size">Font size in points.</param>
public sealed record TextStyle(Font Font, double Size)
{
    /// <summary>Default <see cref="TextAlignment.Start"/>: left for left-to-right paragraphs, right for right-to-left ones.</summary>
    public TextAlignment Alignment { get; init; } = TextAlignment.Start;

    /// <summary>
    /// Each paragraph's direction. Default <see cref="TextDirection.Auto"/>: from its first strong letter,
    /// so a paragraph that starts in Hebrew or Arabic runs right to left.
    /// </summary>
    public TextDirection Direction { get; init; } = TextDirection.Auto;

    /// <summary>Times the font's line height (<see cref="Font.GetLineHeight"/>): 1 is single spacing, 1.5 one and a half. Default 1.</summary>
    public double LineSpacing { get; init; } = 1;

    /// <summary>Extra space after each paragraph, in points. Default 0.</summary>
    public double ParagraphSpacing { get; init; }

    /// <summary>Apply the font's kerning pairs, when measuring and when drawing. Default off.</summary>
    public bool Kerning { get; init; }

    /// <summary>
    /// Turns the text into glyphs. Default: <see cref="DefaultTextShaper"/>, one glyph per character.
    /// Complex scripts need a shaping engine, plugged in here.
    /// </summary>
    public ITextShaper Shaper { get; init; } = DefaultTextShaper.Instance;

    /// <summary>
    /// Fonts for the characters <see cref="Font"/> lacks, tried in order: each grapheme cluster is
    /// drawn with the first font that has all of it. Spaces, punctuation and digits stay in the font of
    /// the text before them when it has them, so a word in another script doesn't split its sentence.
    /// <code>
    /// new TextStyle(notoSans, 11) { Fallbacks = [notoSansHebrew, notoSansArabic] }
    /// </code>
    /// The line height still comes from <see cref="Font"/>.
    /// </summary>
    public IReadOnlyList<Font> Fallbacks { get; init; } = [];
}

/// <summary>Glyphs of a line drawn with one font.</summary>
/// <param name="Font">The style's font or one of its fallbacks.</param>
/// <param name="Start">Where the run's characters start in the line's text.</param>
/// <param name="Length">How many UTF-16 code units of the line's text they take.</param>
/// <param name="Glyphs">The run's glyphs in drawing order; their clusters index into the line's text.</param>
public sealed record GlyphRun(Font Font, int Start, int Length, IReadOnlyList<ShapedGlyph> Glyphs);

/// <summary>One line of a <see cref="TextBlock"/>.</summary>
/// <param name="Start">Where the line starts in the block's text (a UTF-16 index).</param>
/// <param name="Text">What the line shows, in reading order: without the spaces and line separators it ends with.</param>
/// <param name="Width">The width of <paramref name="Text"/> in points, before justification.</param>
/// <param name="X">Where the line starts, in points from the block's left edge: the alignment.</param>
/// <param name="Baseline">The line's baseline, in points below the block's top.</param>
/// <param name="WordSpacing">Extra points after each space (U+0020) when justified, otherwise 0.</param>
/// <param name="EndsParagraph">True for the last line of a paragraph: before a line separator or at the end.</param>
/// <param name="Runs">The line's glyphs in drawing order, left to right, in runs of one font.</param>
public sealed record TextLine(int Start, string Text, double Width, double X, double Baseline, double WordSpacing, bool EndsParagraph,
    IReadOnlyList<GlyphRun> Runs)
{
    /// <summary>All the line's glyphs in drawing order; their clusters index into <see cref="Text"/>.</summary>
    public IReadOnlyList<ShapedGlyph> Glyphs => [.. Runs.SelectMany(run => run.Glyphs)];
}

/// <summary>
/// Text broken into lines that fit a width, ready to draw with <see cref="Content.ContentBuilder.DrawText(TextBlock, double, double)"/>:
/// <code>
/// var style = new TextStyle(StandardFont.TimesRoman, 11) { Alignment = TextAlignment.Justify };
/// TextBlock block = TextBlock.Create(text, style, width: 300);
/// page.Content.DrawText(block, x: 72, top: 720);   // block.Height tells where the next block can go
/// </code>
/// </summary>
/// <remarks>
/// <para>Each paragraph's directions come from the Unicode Bidirectional Algorithm (<see cref="BidiParagraph"/>):
/// right-to-left words inside left-to-right text and the other way round. Every run of one direction and
/// one font (see <see cref="TextStyle.Fallbacks"/>) is shaped into glyphs by <see cref="TextStyle.Shaper"/>,
/// which gives the widths. Lines break where UAX #14
/// allows (<see cref="LineBreaker"/>): each line takes as many words as fit (greedy line filling). Then each
/// line's runs are put in drawing order and shaped again on their own, for the line's exact width and glyphs.
/// Spaces at the end of a line don't count towards its width. A word wider than the whole line is broken
/// between two characters (grapheme clusters), so nothing sticks out.</para>
/// <para>Line separators (LF, CR LF, U+2028, U+2029 and the others UAX #14 calls mandatory breaks)
/// end paragraphs. The first baseline sits the font's ascender below the top; each next one a line
/// height (× <see cref="TextStyle.LineSpacing"/>) lower, plus <see cref="TextStyle.ParagraphSpacing"/>
/// after a paragraph. The block ends at the last line's descender.</para>
/// </remarks>
public sealed class TextBlock
{
    private TextBlock(string text, TextStyle style, double width, IReadOnlyList<TextLine> lines, double height)
    {
        Text = text;
        Style = style;
        Width = width;
        Lines = lines;
        Height = height;
    }

    /// <summary>The text, as given.</summary>
    public string Text { get; }

    /// <summary>The style the text was laid out in.</summary>
    public TextStyle Style { get; }

    /// <summary>The width the lines were fitted to, in points.</summary>
    public double Width { get; }

    /// <summary>From the top of the first line to the bottom of the last, in points; 0 for empty text.</summary>
    public double Height { get; }

    /// <summary>The lines, top to bottom.</summary>
    public IReadOnlyList<TextLine> Lines { get; }

    /// <summary>Breaks <paramref name="text"/> into lines no wider than <paramref name="width"/> points.</summary>
    /// <exception cref="ArgumentException">The font has no glyph for a character.</exception>
    public static TextBlock Create(string text, TextStyle style, double width)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(style);
        ArgumentNullException.ThrowIfNull(style.Font);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(style.Size, nameof(style));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);

        List<Paragraph> paragraphs = Paragraphs(text, style.Direction);
        var measure = new Measure(text, style, paragraphs);
        var lines = new List<(int Start, int End, bool EndsParagraph)>();
        IReadOnlyList<LineBreak> breaks = LineBreaker.FindBreaks(text);
        int start = 0, j = 0;
        int? fits = null; // the furthest break where the line still fits
        while (j < breaks.Count)
        {
            var (index, mandatory) = breaks[j];
            if (measure.Width(start, VisibleEnd(text, start, index)) <= width + 1e-9)
            {
                if (mandatory)
                {
                    lines.Add((start, index, true));
                    (start, fits) = (index, null);
                }
                else
                {
                    fits = index;
                }

                j++;
            }
            else if (fits is int end)
            {
                lines.Add((start, end, false)); // then try the same break again on the next line
                (start, fits) = (end, null);
            }
            else
            {
                // A word wider than the line: put as much of it on the line as fits.
                int visibleEnd = VisibleEnd(text, start, index);
                int split = measure.Fit(start, visibleEnd, width);
                if (split < visibleEnd)
                {
                    lines.Add((start, split, false));
                    start = split;
                }
                else
                {
                    // A single character wider than the line: it gets the line to itself, up to the break.
                    lines.Add((start, index, mandatory));
                    (start, fits) = (index, null);
                    j++;
                }
            }
        }

        return new TextBlock(text, style, width, Place(text, style, width, paragraphs, lines), BlockHeight(style, lines));
    }

    /// <summary>A paragraph of the text, <c>[Start, End)</c> without its separator, with its directions.</summary>
    private sealed record Paragraph(int Start, int End, BidiParagraph Bidi)
    {
        // The paragraph's runs of one direction in text[start..end], in drawing order; indexes into the whole text.
        public IEnumerable<BidiRun> Runs(int start, int end) =>
            Bidi.GetVisualRuns(start - Start, end - Start).Select(run => run with { Start = run.Start + Start });
    }

    // P1: the text split at line separators, each part resolved by the bidirectional algorithm.
    private static List<Paragraph> Paragraphs(string text, TextDirection direction)
    {
        var paragraphs = new List<Paragraph>();
        int start = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i == text.Length || IsSeparator(text[i]))
            {
                paragraphs.Add(new Paragraph(start, i, BidiParagraph.Create(text[start..i], direction)));
                start = i + 1;
            }
        }

        return paragraphs;
    }

    private static List<TextLine> Place(string text, TextStyle style, double width, List<Paragraph> paragraphs,
        List<(int Start, int End, bool EndsParagraph)> lines)
    {
        double size = style.Size;
        double lineHeight = style.Font.GetLineHeight(size) * style.LineSpacing;
        double baseline = style.Font.Ascender * size / 1000;
        var placed = new List<TextLine>(lines.Count);
        foreach (var (start, end, endsParagraph) in lines)
        {
            int visibleEnd = VisibleEnd(text, start, end);
            Paragraph paragraph = paragraphs.Last(p => p.Start <= start);
            var runs = new List<GlyphRun>();
            foreach (BidiRun bidi in paragraph.Runs(start, visibleEnd))
            {
                // Runs of one font, drawn from the right in a right-to-left run.
                var fonts = FontRuns(text, style, bidi.Start, bidi.Start + bidi.Length).ToList();
                if (bidi.IsRightToLeft)
                {
                    fonts.Reverse();
                }

                foreach (var (font, runStart, runEnd) in fonts)
                {
                    ShapedGlyph[] shaped = [.. Shape(text, style, font, runStart, runEnd - runStart, bidi.Direction)
                        .Select(glyph => glyph with { Cluster = glyph.Cluster - start })];
                    runs.Add(new GlyphRun(font, runStart - start, runEnd - runStart, shaped));
                }
            }

            string line = text[start..visibleEnd];
            double lineWidth = runs.Sum(run => run.Glyphs.Sum(glyph => glyph.Advance)) * size / 1000;
            double room = width - lineWidth;
            int spaces = line.Count(c => c == ' ');
            bool rightToLeft = paragraph.Bidi.IsRightToLeft;
            var (x, wordSpacing) = style.Alignment switch
            {
                TextAlignment.Justify when !endsParagraph && spaces > 0 && room > 0 => (0.0, room / spaces),
                TextAlignment.Left => (0.0, 0.0),
                TextAlignment.Center => (room / 2, 0.0),
                TextAlignment.Right => (room, 0.0),
                TextAlignment.End => (rightToLeft ? 0.0 : room, 0.0),
                _ => (rightToLeft ? room : 0.0, 0.0), // Start, and the lines Justify leaves alone
            };

            placed.Add(new TextLine(start, line, lineWidth, x, baseline, wordSpacing, endsParagraph, runs));
            baseline += lineHeight + (endsParagraph ? style.ParagraphSpacing : 0);
        }

        return placed;
    }

    // Ascender of the first line, a line height (and any paragraph spacing) per further line, descender of the last.
    private static double BlockHeight(TextStyle style, List<(int Start, int End, bool EndsParagraph)> lines)
    {
        if (lines.Count == 0)
        {
            return 0;
        }

        double size = style.Size;
        double lineHeight = style.Font.GetLineHeight(size) * style.LineSpacing;
        int paragraphGaps = lines.Take(lines.Count - 1).Count(line => line.EndsParagraph);
        return ((style.Font.Ascender - style.Font.Descender) * size / 1000) + ((lines.Count - 1) * lineHeight) + (paragraphGaps * style.ParagraphSpacing);
    }

    // The end of what a line shows: without trailing spaces (SP) and line separators (BK, CR, LF, NL).
    private static int VisibleEnd(string text, int start, int end)
    {
        while (end > start && IsTrimmed(text[end - 1]))
        {
            end--;
        }

        return end;
    }

    private static bool IsTrimmed(char c) => c is ' ' || IsSeparator(c);

    // UAX #14 classes BK, CR, LF and NL: they end a line and have no glyph.
    private static bool IsSeparator(char c) => c is '\n' or '\r' or '\v' or '\f' or '\x85' or '\x2028' or '\x2029';

    // The fonts of text[start..end): runs of grapheme clusters drawn with the same font.
    private static IEnumerable<(Font Font, int Start, int End)> FontRuns(string text, TextStyle style, int start, int end)
    {
        if (style.Fallbacks.Count == 0 || start == end)
        {
            yield return (style.Font, start, end);
            yield break;
        }

        Font? current = null;
        int runStart = start;
        for (int i = start; i < end;)
        {
            int length = StringInfo.GetNextTextElementLength(text.AsSpan(i, end - i));
            Font font = ChooseFont(text, i, length, style, current);
            if (current is not null && font != current)
            {
                yield return (current, runStart, i);
                runStart = i;
            }

            current = font;
            i += length;
        }

        yield return (current!, runStart, end);
    }

    // The font for one grapheme cluster: the previous one for spaces, punctuation and digits it has;
    // otherwise the first of the style's font and its fallbacks that has every character.
    private static Font ChooseFont(string text, int start, int length, TextStyle style, Font? previous)
    {
        ReadOnlySpan<char> cluster = text.AsSpan(start, length);
        if (previous is not null && !HasLetter(cluster) && CanShow(previous, cluster))
        {
            return previous;
        }

        if (CanShow(style.Font, cluster))
        {
            return style.Font;
        }

        foreach (Font fallback in style.Fallbacks)
        {
            if (CanShow(fallback, cluster))
            {
                return fallback;
            }
        }

        return previous ?? style.Font; // no font has it: shaping reports the missing character
    }

    private static bool HasLetter(ReadOnlySpan<char> cluster)
    {
        foreach (Rune rune in cluster.EnumerateRunes())
        {
            if (BidiData.GetClass(rune.Value) is BidiClass.L or BidiClass.R or BidiClass.AL)
            {
                return true;
            }
        }

        return false;
    }

    private static bool CanShow(Font font, ReadOnlySpan<char> cluster)
    {
        foreach (Rune rune in cluster.EnumerateRunes())
        {
            if (!font.TryGetGlyph(rune, out _) && !DefaultTextShaper.IsInvisibleControl(rune.Value))
            {
                return false;
            }
        }

        return true;
    }

    // The style's shaper on text[start..(start + length)], checking that its clusters fall in that range.
    private static IReadOnlyList<ShapedGlyph> Shape(string text, TextStyle style, Font font, int start, int length, TextDirection direction)
    {
        IReadOnlyList<ShapedGlyph> glyphs = style.Shaper.Shape(font, text, start, length, new ShapingOptions(style.Kerning, direction));
        if (glyphs.Any(glyph => glyph.Cluster < start || glyph.Cluster >= start + length))
        {
            throw new InvalidOperationException($"{style.Shaper.GetType().Name} returned a glyph for a character outside the text it was given.");
        }

        return glyphs;
    }

    /// <summary>
    /// Widths of any part of the text, from running totals of the shaped glyphs' advances, each counted
    /// at its cluster: <c>Width(a, b) = total[b] - total[a]</c>. Kerning is part of the advance of the
    /// glyph before the pair, so a line's last glyph may carry kerning with the next line's first: a
    /// fraction of a point, and the line is shaped again on its own once it is set.
    /// </summary>
    private sealed class Measure
    {
        private readonly string _text;
        private readonly double _scale;
        private readonly double[] _total; // glyph space units before each UTF-16 index

        public Measure(string text, TextStyle style, List<Paragraph> paragraphs)
        {
            _text = text;
            _scale = style.Size / 1000;
            var advances = new double[text.Length];

            // Each run of one direction on its own: line separators have no glyphs.
            foreach (Paragraph paragraph in paragraphs)
            {
                foreach (BidiRun run in paragraph.Runs(paragraph.Start, paragraph.End))
                {
                    foreach (var (font, start, end) in FontRuns(text, style, run.Start, run.Start + run.Length))
                    {
                        foreach (ShapedGlyph glyph in Shape(text, style, font, start, end - start, run.Direction))
                        {
                            advances[glyph.Cluster] += glyph.Advance;
                        }
                    }
                }
            }

            _total = new double[text.Length + 1];
            for (int i = 0; i < text.Length; i++)
            {
                _total[i + 1] = _total[i] + advances[i];
            }
        }

        public double Width(int start, int end) => end <= start ? 0 : (_total[end] - _total[start]) * _scale;

        /// <summary>The end of the longest run of whole grapheme clusters from start that fits; at least one cluster.</summary>
        public int Fit(int start, int end, double width)
        {
            int fit = start + StringInfo.GetNextTextElementLength(_text, start);
            while (fit < end)
            {
                int next = fit + StringInfo.GetNextTextElementLength(_text, fit);
                if (Width(start, Math.Min(next, end)) > width + 1e-9)
                {
                    break;
                }

                fit = next;
            }

            return Math.Min(fit, end);
        }
    }
}
