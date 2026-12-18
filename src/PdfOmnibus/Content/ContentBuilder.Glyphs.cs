using PdfOmnibus.Fonts;
using PdfOmnibus.IO;
using PdfOmnibus.Objects;
using PdfOmnibus.Text;

namespace PdfOmnibus.Content;

/// <summary>Showing glyphs that an <see cref="ITextShaper"/> has placed.</summary>
public sealed partial class ContentBuilder
{
    /// <summary>
    /// Shows shaped glyphs at the current position in the current font (9.4.3): <c>Tj</c> when every
    /// glyph advances by its own width, otherwise <c>TJ</c> with the differences, and <c>Ts</c> around
    /// glyphs drawn above or below the baseline.
    /// </summary>
    /// <param name="text">
    /// The text the glyphs' clusters index into. An embedded font's ToUnicode map takes each glyph's
    /// characters from it, so a ligature copies as the letters it joins. When the map can't give the
    /// text back (glyphs drawn out of logical order, as in right-to-left text or a Devanagari vowel
    /// sign drawn before its consonant; glyphs that stand for no text; a glyph the map already holds
    /// for other text), the glyphs are marked with the text as <c>/ActualText</c> (14.9.4).
    /// </param>
    /// <param name="glyphs">Glyphs in drawing order, from <see cref="ITextShaper.Shape"/> for the current font.</param>
    /// <exception cref="ArgumentException">A cluster outside the text, or a glyph the font doesn't have.</exception>
    public ContentBuilder ShowGlyphs(string text, IReadOnlyList<ShapedGlyph> glyphs)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(glyphs);
        RequireFont(nameof(ShowGlyphs));
        Font font = (Font?)_state.EmbeddedFont ?? StandardFontMetrics.For(_state.StandardFont);
        ShowRuns(text, [new GlyphRun(font, 0, text.Length, glyphs)], _state.FontSize);
        return this;
    }

    /// <summary>
    /// Shows a line's runs of glyphs, switching fonts between runs. The line is marked with its text as
    /// /ActualText when its glyphs won't give it back in reading order through the fonts' ToUnicode maps.
    /// </summary>
    private void ShowRuns(string text, IReadOnlyList<GlyphRun> runs, double size)
    {
        // Check everything before writing anything.
        var widths = new double[runs.Count][];
        for (int r = 0; r < runs.Count; r++)
        {
            GlyphRun run = runs[r];
            widths[r] = new double[run.Glyphs.Count];
            for (int i = 0; i < run.Glyphs.Count; i++)
            {
                int cluster = run.Glyphs[i].Cluster;
                if (cluster < 0 || cluster >= text.Length)
                {
                    throw new ArgumentException($"Glyph {i} has cluster {cluster}, outside the text.", nameof(runs));
                }

                widths[r][i] = run.Font.GlyphWidth(run.Glyphs[i].Glyph);
            }
        }

        if (runs.All(run => run.Glyphs.Count == 0))
        {
            return;
        }

        // In reading order when the clusters only grow from glyph to glyph, and each embedded glyph maps back to its text.
        bool faithful = true;
        int previous = -1;
        foreach (GlyphRun run in runs)
        {
            if (run.Glyphs.Count > 0)
            {
                faithful &= run.Glyphs[0].Cluster > previous;
                previous = run.Glyphs[^1].Cluster;
            }

            if (run.Font is PdfFont embedded)
            {
                faithful &= RecordText(embedded, text, run.Glyphs, Math.Min(run.Start + run.Length, text.Length));
            }
            else
            {
                faithful &= run.Glyphs.Select(glyph => glyph.Cluster).Zip(run.Glyphs.Skip(1).Select(glyph => glyph.Cluster)).All(pair => pair.First < pair.Second);
            }
        }

        if (!faithful)
        {
            _output.Write("/Span << /ActualText ");
            int first = runs.SelectMany(run => run.Glyphs).Min(glyph => glyph.Cluster);
            int end = runs.Max(run => run.Start + run.Length);
            PdfString.FromText(text[first..Math.Min(Math.Max(end, first), text.Length)]).WriteTo(_output);
            _output.Write(" >> BDC\n");
        }

        for (int r = 0; r < runs.Count; r++)
        {
            GlyphRun run = runs[r];
            if (run.Glyphs.Count == 0)
            {
                continue;
            }

            if (!IsCurrentFont(run.Font))
            {
                SetFont(run.Font, size);
            }

            WriteGlyphs(run.Glyphs, widths[r], twoByteCodes: run.Font is PdfFont);
        }

        if (!faithful)
        {
            _output.Write("EMC\n");
        }
    }

    private bool IsCurrentFont(Font font) => font switch
    {
        PdfFont embedded => _state.EmbeddedFont == embedded,
        StandardFontMetrics standard => _state.EmbeddedFont is null && _state.StandardFont == standard.Font,
        _ => false,
    };

    private void WriteGlyphs(IReadOnlyList<ShapedGlyph> glyphs, double[] widths, bool twoByteCodes)
    {
        // Runs of glyphs at the same height; in each, pieces of glyphs with the shift (glyph space units) before them.
        var runs = new List<(double Rise, List<(double Shift, List<byte> Codes)> Pieces)>();
        double shift = 0;
        for (int i = 0; i < glyphs.Count; i++)
        {
            ShapedGlyph glyph = glyphs[i];
            shift = Adjustment(shift + glyph.OffsetX);
            if (runs.Count == 0 || runs[^1].Rise != glyph.OffsetY)
            {
                runs.Add((glyph.OffsetY, []));
            }

            var pieces = runs[^1].Pieces;
            if (pieces.Count == 0 || shift != 0)
            {
                pieces.Add((shift, []));
            }

            if (twoByteCodes)
            {
                pieces[^1].Codes.Add((byte)(glyph.Glyph >> 8));
            }

            pieces[^1].Codes.Add((byte)glyph.Glyph);
            shift = glyph.Advance - widths[i] - glyph.OffsetX; // what the viewer's own advance misses
        }

        shift = Adjustment(shift);
        PdfString String(List<byte> codes) =>
            twoByteCodes ? new PdfString([.. codes], PdfStringFormat.Hexadecimal) : new PdfString([.. codes]);

        if (runs is [{ Rise: 0, Pieces: [{ Shift: 0 } only] }] && shift == 0)
        {
            String(only.Codes).WriteTo(_output);
            _output.Write(" Tj\n");
            return;
        }

        double baseRise = _state.TextRise;
        for (int r = 0; r < runs.Count; r++)
        {
            if (runs[r].Rise != 0 || (r > 0 && runs[r - 1].Rise != 0))
            {
                WriteOperator("Ts", baseRise + (runs[r].Rise * _state.FontSize / 1000));
            }

            // A TJ number is subtracted from the position, in thousandths of the font size: the opposite of the shift.
            _output.Write((byte)'[');
            var pieces = runs[r].Pieces;
            for (int p = 0; p < pieces.Count; p++)
            {
                if (pieces[p].Shift != 0)
                {
                    _output.Write($"{PdfFormat.Real(-pieces[p].Shift)} ");
                }

                String(pieces[p].Codes).WriteTo(_output);
                if (p < pieces.Count - 1)
                {
                    _output.Write((byte)' ');
                }
            }

            if (r == runs.Count - 1 && shift != 0)
            {
                _output.Write($" {PdfFormat.Real(-shift)}");
            }

            _output.Write("] TJ\n");
        }

        if (runs[^1].Rise != 0)
        {
            WriteOperator("Ts", baseRise);
        }
    }

    // Each cluster's characters go to the first glyph drawn for it; its other glyphs stand for none. The
    // last cluster ends at end. True when the ToUnicode map gives the text back: each glyph maps to what
    // it shows, in logical order.
    private static bool RecordText(PdfFont font, string text, IReadOnlyList<ShapedGlyph> glyphs, int end)
    {
        int[] clusters = [.. glyphs.Select(glyph => glyph.Cluster).Distinct().Order()];
        var seen = new HashSet<int>();
        bool faithful = true;
        int previous = -1;
        foreach (ShapedGlyph glyph in glyphs)
        {
            int next = Array.BinarySearch(clusters, glyph.Cluster) + 1;
            int clusterEnd = Math.Max(next < clusters.Length ? clusters[next] : end, glyph.Cluster + 1);
            string shows = seen.Add(glyph.Cluster) ? text[glyph.Cluster..Math.Min(clusterEnd, text.Length)] : "";
            string mapped = font.Use(glyph.Glyph, shows);
            faithful &= shows.Length > 0 && mapped == shows && glyph.Cluster > previous;
            previous = glyph.Cluster;
        }

        return faithful;
    }
}
