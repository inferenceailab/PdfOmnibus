using System.Text;
using PdfOmnibus.Fonts;
using PdfOmnibus.Text;

namespace PdfOmnibus.Content;

/// <summary>Drawing text that <see cref="TextBlock"/> has broken into lines.</summary>
public sealed partial class ContentBuilder
{
    /// <summary>
    /// Draws a <see cref="TextBlock"/> with its top-left corner at (<paramref name="x"/>, <paramref name="top"/>),
    /// one line at a time in a single text object. The font and spacing are restored afterwards
    /// (the block is drawn between <c>q</c> and <c>Q</c>).
    /// </summary>
    /// <remarks>
    /// <para>Justified lines need extra space after each space character. With a standard font that
    /// is word spacing, <c>Tw</c> (9.3.3), which applies to the single-byte code 32. Embedded fonts
    /// use two-byte codes, where Tw does nothing, so their lines are shown with <c>TJ</c> and an
    /// adjustment after each space instead (9.4.3).</para>
    /// <para>Each line is drawn from the glyphs its <see cref="TextStyle.Shaper"/> placed, as with
    /// <see cref="ShowGlyphs"/>: kerning and any other change to a glyph's advance become TJ adjustments.
    /// A line with words in fallback fonts switches fonts between its runs; a line whose glyphs aren't
    /// drawn in reading order (right-to-left text, reordered vowel signs) carries its text as /ActualText.</para>
    /// </remarks>
    public ContentBuilder DrawText(TextBlock block, double x, double top)
    {
        ArgumentNullException.ThrowIfNull(block);
        Require(nameof(DrawText), Level.Page);

        TextStyle style = block.Style;
        double wordSpacing = 0; // the Tw in effect
        SaveState();
        BeginText();
        SetFont(style.Font, style.Size);
        foreach (TextLine line in block.Lines)
        {
            SetTextMatrix(1, 0, 0, 1, x + line.X, top - line.Baseline);

            // Justified: standard fonts widen their spaces with Tw; embedded fonts, whose two-byte codes
            // Tw ignores, get wider space advances, which come out as TJ adjustments.
            if (line.Runs.Any(run => run.Font is not PdfFont) && line.WordSpacing != wordSpacing)
            {
                wordSpacing = line.WordSpacing;
                SetWordSpacing(wordSpacing);
            }

            double extra = line.WordSpacing * 1000 / style.Size; // points → thousandths of the font size
            GlyphRun[] runs =
            [
                .. line.Runs.Select(run => run.Font is PdfFont && extra != 0
                    ? run with { Glyphs = [.. run.Glyphs.Select(glyph => line.Text[glyph.Cluster] == ' ' ? glyph with { Advance = glyph.Advance + extra } : glyph)] }
                    : run),
            ];
            ShowRuns(line.Text, runs, style.Size);

            // Tagged, a line broken at a space ends with it: drawn, it shows nothing, but readers that join the
            // element's text (screen readers, reflow) get "which order", not "whichorder".
            int next = line.Start + line.Text.Length;
            if (_tagOpen && !line.EndsParagraph && next < block.Text.Length && block.Text[next] == ' ')
            {
                ShowText(" ");
            }
        }

        EndText();
        RestoreState();
        return this;
    }

    /// <summary>
    /// Draws text in mixed styles (<see cref="RichTextBlock"/>) with its top-left corner at (<paramref name="x"/>,
    /// <paramref name="top"/>): each piece in its span's font, size and color, on its line's baseline, underlined if
    /// its span is.
    /// </summary>
    public ContentBuilder DrawText(RichTextBlock block, double x, double top)
    {
        ArgumentNullException.ThrowIfNull(block);
        return DrawText(block, 0, block.Lines.Count, x, top);
    }

    /// <summary>
    /// Draws some of a rich text block's lines: <paramref name="count"/> of them from line <paramref name="first"/>,
    /// the first with its top at <paramref name="top"/>. For text laid out across pages, or lines placed one by one.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The lines aren't all in the block.</exception>
    public ContentBuilder DrawText(RichTextBlock block, int first, int count, double x, double top)
    {
        ArgumentNullException.ThrowIfNull(block);
        if (first < 0 || count < 0 || first + count > block.Lines.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(count), $"Lines {first} to {first + count - 1} aren't all in a block of {block.Lines.Count}.");
        }

        Require(nameof(DrawText), Level.Page);
        if (count <= 0)
        {
            return this;
        }

        double shift = block.Lines[first].Top;
        IEnumerable<RichTextLine> lines = block.Lines.Skip(first).Take(count);
        SaveState();
        BeginText();
        Font? font = null;
        double size = 0, scaling = 100;
        Color? color = null;
        foreach (RichTextLine line in lines)
        {
            foreach (RichTextPiece piece in line.Pieces)
            {
                TextSpan span = block.Spans[piece.Span];
                if (span.Object is not null)
                {
                    continue; // the caller's to draw
                }

                if (!Equals(span.Style.Font, font) || span.Style.Size != size)
                {
                    (font, size) = (span.Style.Font, span.Style.Size);
                    SetFont(font, size);
                }

                if (span.HorizontalScaling != scaling)
                {
                    scaling = span.HorizontalScaling;
                    SetHorizontalScaling(scaling);
                }

                if (color != span.Color)
                {
                    color = span.Color;
                    SetFillColor(span.Color);
                }

                SetTextMatrix(1, 0, 0, 1, x + piece.X, top - (line.Baseline - shift) + span.Rise);
                if (span.Kerning && Kerned(piece.Text, span.Style.Font) is { Count: > 0 } adjustments)
                {
                    ShowTextWithAdjustments(piece.Text, adjustments);
                }
                else
                {
                    ShowText(piece.Text);
                }
            }
        }

        EndText();

        // Underlines: a tenth of the size below the baseline, a sixteenth thick, in the text's color. Within a span
        // they run on under the spaces to its next word on the line, widened by justification or not.
        foreach (RichTextLine line in lines)
        {
            for (int i = 0; i < line.Pieces.Count; i++)
            {
                RichTextPiece piece = line.Pieces[i];
                TextSpan span = block.Spans[piece.Span];
                if (!span.Underline || piece.Width <= 0 || span.Object is not null)
                {
                    continue;
                }

                double end = i + 1 < line.Pieces.Count && line.Pieces[i + 1].Span == piece.Span ? line.Pieces[i + 1].X : piece.X + piece.Width;
                double y = top - (line.Baseline - shift) + span.Rise - (span.Style.Size * 0.1);
                SetStrokeColor(span.Color).SetLineWidth(span.Style.Size / 16).MoveTo(x + piece.X, y).LineTo(x + end, y).Stroke();
            }
        }

        RestoreState();
        return this;
    }

    // The font's kerning between each two letters of a text (not with a space), as TJ adjustments before the second.
    private static List<TextAdjustment> Kerned(string text, Font font)
    {
        var adjustments = new List<TextAdjustment>();
        Rune? previous = null;
        for (int i = 0; i < text.Length;)
        {
            Rune rune = Rune.GetRuneAt(text, i);
            if (previous is { } left && RichTextBlock.Kern(font, left, rune) is var kern && kern != 0)
            {
                adjustments.Add(new TextAdjustment(i, kern));
            }

            previous = rune;
            i += rune.Utf16SequenceLength;
        }

        return adjustments;
    }
}
