using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using HarfBuzzSharp;
using PdfOmnibus.Fonts;
using PdfOmnibus.Text;
using HbBuffer = HarfBuzzSharp.Buffer;
using HbFont = HarfBuzzSharp.Font;
using PdfOmnibusFont = PdfOmnibus.Fonts.Font;

namespace PdfOmnibus.Shaping.HarfBuzz;

/// <summary>
/// Shapes text with HarfBuzz, the engine browsers and LibreOffice use, so embedded fonts show every
/// script the way the font intends: ligatures (fi), marks placed on letters, Arabic letters joined
/// in their initial, medial and final forms, Devanagari vowel signs and conjuncts.
/// <code>
/// using var shaper = new HarfBuzzShaper();
/// var style = new TextStyle(notoArabic, 14) { Shaper = shaper, Alignment = TextAlignment.Right };
/// page.Content.DrawText(TextBlock.Create("مرحبا بالعالم", style, 300), 72, 720);
/// </code>
/// </summary>
/// <remarks>
/// <para>HarfBuzz reads the font's GSUB table (which glyphs replace which) and GPOS table (where each
/// glyph goes, kerning included). It guesses each run's script and language from the text, and its
/// direction too unless <see cref="ShapingOptions.Direction"/> gives it, as layout does from the
/// bidirectional algorithm. Right-to-left runs come back in drawing order, with their clusters
/// counting down; <see cref="Content.ContentBuilder.ShowGlyphs"/> then marks them with
/// <c>/ActualText</c> so they copy in reading order.</para>
/// <para>Standard fonts have no font file to shape with; they go to <see cref="DefaultTextShaper"/>.</para>
/// </remarks>
public sealed class HarfBuzzShaper : ITextShaper, IDisposable
{
    private static readonly Tag Kern = Tag.Parse("kern");

    private readonly ConditionalWeakTable<PdfFont, Shaping> _fonts = new();
#if !NET
    private readonly List<WeakReference<Shaping>> _made = []; // netstandard2.0's table can't be enumerated
#endif
    private bool _disposed;

    /// <inheritdoc/>
    public IReadOnlyList<ShapedGlyph> Shape(PdfOmnibusFont font, string text, int start, int length, ShapingOptions options)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start + length, text.Length, nameof(length));
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (font is not PdfFont embedded)
        {
            return DefaultTextShaper.Instance.Shape(font, text, start, length, options);
        }

        if (length == 0)
        {
            return [];
        }

        Shaping shaping = _fonts.GetValue(embedded, Make);
        using var buffer = new HbBuffer();
        buffer.AddUtf16(text, start, length); // clusters count from the start of text, as PdfOmnibus expects
        buffer.Direction = options.Direction switch
        {
            TextDirection.LeftToRight => Direction.LeftToRight,
            TextDirection.RightToLeft => Direction.RightToLeft, // HarfBuzz then mirrors brackets itself
            _ => Direction.Invalid,                              // guessed from the script below
        };
        buffer.GuessSegmentProperties(); // script, language, and the direction if not set
        shaping.Font.Shape(buffer, new Feature(Kern, options.Kerning ? 1u : 0u));

        GlyphInfo[] infos = buffer.GlyphInfos;
        GlyphPosition[] positions = buffer.GlyphPositions;
        var glyphs = new ShapedGlyph[infos.Length];
        for (int i = 0; i < infos.Length; i++)
        {
            int cluster = (int)infos[i].Cluster;
            if (infos[i].Codepoint == 0)
            {
                Rune character = Rune.GetRuneAt(text, cluster);
                throw new ArgumentException(
                    $"Font {embedded.FontName} has no glyph for '{character}' (U+{character.Value:X4}) at index {cluster}.", nameof(text));
            }

            glyphs[i] = new ShapedGlyph((int)infos[i].Codepoint, cluster, positions[i].XAdvance * shaping.Scale,
                positions[i].XOffset * shaping.Scale, positions[i].YOffset * shaping.Scale);
        }

        return glyphs;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
#if NET
        foreach (var (_, shaping) in _fonts)
        {
            shaping.Dispose();
        }

        _fonts.Clear();
#else
        foreach (WeakReference<Shaping> made in _made)
        {
            if (made.TryGetTarget(out Shaping? shaping))
            {
                shaping.Dispose();
            }
        }

        _made.Clear();
#endif
    }

    private Shaping Make(PdfFont font)
    {
        var shaping = new Shaping(font.Source);
#if !NET
        _made.RemoveAll(made => !made.TryGetTarget(out _));
        _made.Add(new WeakReference<Shaping>(shaping));
#endif
        return shaping;
    }

    // A HarfBuzz font made once per embedded font: the file copied into native memory, the face, the font.
    private sealed class Shaping : IDisposable
    {
        private readonly Blob _blob;
        private readonly Face _face;

        public Shaping(FontSource source)
        {
            // HarfBuzz must own its copy of the font file: a blob over a managed array (as Blob.FromStream
            // makes) points at memory the garbage collector may move, and shaping after a collection crashes.
            // Duplicate mode copies the data while the array is pinned for this one call.
            GCHandle pin = GCHandle.Alloc(source.Data, GCHandleType.Pinned);
            try
            {
                _blob = new Blob(pin.AddrOfPinnedObject(), source.Data.Length, MemoryMode.Duplicate);
            }
            finally
            {
                pin.Free();
            }

            _face = new Face(_blob, source.FaceIndex);
            Font = new HbFont(_face); // its scale is the font's units per em, so positions come in font units
            Scale = 1000.0 / _face.UnitsPerEm;
        }

        public HbFont Font { get; }

        /// <summary>Font units → glyph space units (1000 per em).</summary>
        public double Scale { get; }

        public void Dispose()
        {
            Font.Dispose();
            _face.Dispose();
            _blob.Dispose();
        }
    }
}
