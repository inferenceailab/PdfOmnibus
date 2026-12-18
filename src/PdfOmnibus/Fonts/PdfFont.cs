using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using PdfOmnibus.Fonts.TrueType;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Fonts;

/// <summary>
/// An OpenType font embedded in a document, with TrueType outlines (.ttf) or CFF ones (.otf). Unlike the standard
/// fonts it can show any character the font file has: Greek, Cyrillic, symbols, characters beyond the Basic
/// Multilingual Plane.
/// <code>
/// PdfFont noto = document.EmbedFont(fonts, "Noto Sans");
/// page.Content.BeginText().SetFont(noto, 12).ShowText("Καλημέρα, Привет").EndText();
/// </code>
/// </summary>
/// <remarks>
/// <para>It is embedded as a composite font (ISO 32000-1, 9.7), which has no 256-character limit:</para>
/// <code>
/// Type0 font            /Encoding /Identity-H: each 2-byte code in the text is a glyph ID
///  ├ ToUnicode CMap     glyph ID → Unicode, so text can be copied and searched (9.10.3)
///  └ CIDFontType2       /W: glyph widths, /CIDToGIDMap /Identity
///     └ FontDescriptor  flags and metrics
///        └ FontFile2    the TrueType font program: only the glyphs used (a subset)
/// </code>
/// <para>A font with CFF outlines has a CIDFontType0 instead, whose FontFile3 (/Subtype /CIDFontType0C) holds a
/// CID-keyed CFF program in which each glyph's CID is its glyph ID (9.7.4.2), so codes are glyph IDs here too.</para>
/// <para>The subset, widths and ToUnicode map are written when the document is saved, because only
/// then is it known which glyphs were used. A subset font's name starts with a 6-letter tag, like
/// "QKNWSJ+NotoSans-Regular" (9.6.4).</para>
/// <para>Measuring works as for standard fonts (see <see cref="Font"/>); kerning comes from the pair
/// adjustments of the font's GPOS table, or its kern table when GPOS has none, as HarfBuzz kerns. ShowText draws one glyph per character: no kerning, ligatures or complex-script
/// shaping yet (Phase 5).</para>
/// </remarks>
public sealed class PdfFont : Font
{
    // OS/2 fsType bits (OpenType spec): the font's license for embedding.
    private const int RestrictedLicense = 0x0002;
    private const int NoSubsetting = 0x0100;
    private const int BitmapOnly = 0x0200;

    private readonly SortedDictionary<int, string> _usedGlyphs = []; // glyph ID → the text it stands for
    private readonly PdfDictionary _type0;
    private readonly PdfDictionary _cidFont;
    private readonly PdfDictionary _descriptor;
    private readonly PdfStream _fontFile = new([]);
    private readonly PdfStream _toUnicode = new([]);
    private readonly PdfReference _reference;
    private readonly double _scale; // font units → PDF glyph space (1000 per em)

    internal PdfFont(PdfDocument document, FontSource source, TrueTypeFont font, PdfObjectTable objects)
    {
        CheckEmbeddable(font);
        Document = document;
        Source = source;
        TrueType = font;
        _scale = 1000.0 / font.UnitsPerEm;

        // Font descriptor (9.8, Table 122): metrics in glyph space, 1000 units per em.
        _descriptor = new PdfDictionary
        {
            ["Type"] = new PdfName("FontDescriptor"),
            ["Flags"] = new PdfInteger(Flags(font)),
            ["FontBBox"] = PdfArray.FromNumbers(font.BoundingBox.XMin * _scale, font.BoundingBox.YMin * _scale,
                font.BoundingBox.XMax * _scale, font.BoundingBox.YMax * _scale),
            ["ItalicAngle"] = new PdfReal(font.ItalicAngle),
            ["Ascent"] = new PdfReal(font.Ascender * _scale),
            ["Descent"] = new PdfReal(font.Descender * _scale),
            ["CapHeight"] = new PdfReal((font.CapHeight != 0 ? font.CapHeight : font.Ascender) * _scale),
            ["StemV"] = new PdfReal(StemV(font.WeightClass)),
            [font.HasCffOutlines ? "FontFile3" : "FontFile2"] = objects.Add(_fontFile),
        };
        if (font.HasCffOutlines)
        {
            _fontFile.Dictionary["Subtype"] = new PdfName("CIDFontType0C"); // Table 126
        }
        if (font.XHeight != 0)
        {
            _descriptor["XHeight"] = new PdfReal(font.XHeight * _scale);
        }

        // CIDFontType2 (9.7.4, Table 117): a TrueType font addressed by CID; with /Identity, CID = glyph ID.
        // CIDFontType0: a CFF font, whose charset makes CID = glyph ID (see CffSubsetter).
        _cidFont = new PdfDictionary
        {
            ["Type"] = new PdfName("Font"),
            ["Subtype"] = new PdfName(font.HasCffOutlines ? "CIDFontType0" : "CIDFontType2"),
            ["CIDSystemInfo"] = new PdfDictionary
            {
                ["Registry"] = PdfString.FromText("Adobe"),
                ["Ordering"] = PdfString.FromText("Identity"),
                ["Supplement"] = new PdfInteger(0),
            },
            ["FontDescriptor"] = objects.Add(_descriptor),
        };
        if (!font.HasCffOutlines)
        {
            _cidFont["CIDToGIDMap"] = new PdfName("Identity"); // only for CIDFontType2
        }

        // Type0 (9.7.6, Table 121): what pages refer to.
        _type0 = new PdfDictionary
        {
            ["Type"] = new PdfName("Font"),
            ["Subtype"] = new PdfName("Type0"),
            ["Encoding"] = new PdfName("Identity-H"),
            ["DescendantFonts"] = new PdfArray(objects.Add(_cidFont)),
            ["ToUnicode"] = objects.Add(_toUnicode),
        };
        _reference = objects.Add(_type0);
    }

    /// <exception cref="InvalidOperationException">The font's license forbids embedding.</exception>
    internal static void CheckEmbeddable(TrueTypeFont font)
    {
        if ((font.FsType & (RestrictedLicense | BitmapOnly)) != 0)
        {
            throw new InvalidOperationException(
                $"The license of font {font.PostScriptName} forbids embedding its outlines (OS/2 fsType 0x{font.FsType:X4}).");
        }
    }

    /// <summary>The font's PostScript name, for example "NotoSans-Regular".</summary>
    public override string FontName => TrueType.PostScriptName;

    /// <summary>The font's family name, from its name table: "Noto Sans".</summary>
    public string FamilyName => TrueType.FamilyName;

    /// <summary>The font's style within its family, from its name table: "Bold Italic".</summary>
    public string SubfamilyName => TrueType.SubfamilyName;

    /// <summary>From the hhea table, scaled to 1000 units per em.</summary>
    public override double Ascender => TrueType.Ascender * _scale;

    /// <inheritdoc cref="Ascender"/>
    public override double Descender => TrueType.Descender * _scale;

    /// <inheritdoc cref="Ascender"/>
    public override double LineGap => TrueType.LineGap * _scale;

    /// <inheritdoc/>
    public override double TypoAscender => TrueType.HasOs2Metrics ? TrueType.TypoAscender * _scale : Ascender;

    /// <inheritdoc/>
    public override double TypoDescender => TrueType.HasOs2Metrics ? TrueType.TypoDescender * _scale : Descender;

    /// <inheritdoc/>
    public override double WinDescent => TrueType.HasOs2Metrics ? TrueType.WinDescent * _scale : -Descender;

    /// <inheritdoc/>
    public override bool UseTypoMetrics => TrueType.UseTypoMetrics;

    /// <summary>From the OS/2 table; the ascender when the font doesn't give it.</summary>
    public override double CapHeight => (TrueType.CapHeight != 0 ? TrueType.CapHeight : TrueType.Ascender) * _scale;

    /// <summary>From the OS/2 table; half the cap height when the font doesn't give it.</summary>
    public override double XHeight => TrueType.XHeight != 0 ? TrueType.XHeight * _scale : CapHeight / 2;

    internal PdfDocument Document { get; }

    /// <summary>The font file and face this font was embedded from, for example to shape text with HarfBuzz.</summary>
    public FontSource Source { get; }

    internal TrueTypeFont TrueType { get; }

    /// <summary>The Type0 font dictionary, which page resources point to. Asking for it makes the font one the document uses.</summary>
    internal PdfReference Reference
    {
        get
        {
            IsUsed = true;
            return _reference;
        }
    }

    /// <summary>
    /// Whether anything refers to the font: a page's resources, an appearance's, a form's. A font that only measured text
    /// isn't written to the file.
    /// </summary>
    internal bool IsUsed { get; private set; }

    /// <summary>The numbers of the font's own objects.</summary>
    internal IEnumerable<int> ObjectNumbers =>
        ((PdfReference[])[_reference, (PdfReference)((PdfArray)_type0["DescendantFonts"]!)[0], (PdfReference)_type0["ToUnicode"]!,
            (PdfReference)_cidFont["FontDescriptor"]!, (PdfReference)_descriptor[TrueType.HasCffOutlines ? "FontFile3" : "FontFile2"]!])
        .Select(reference => reference.ObjectNumber);

    /// <summary>
    /// Turns text into 2-byte glyph IDs for a content stream, and records each glyph and the
    /// character it shows, for the subset and the ToUnicode map.
    /// </summary>
    /// <exception cref="ArgumentException">The font has no glyph for a character.</exception>
    internal byte[] Encode(string text)
    {
        var codes = new List<byte>(text.Length * 2);
        var used = new List<(int Glyph, string Text)>();
        int index = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            int glyph = GlyphFor(rune, index);
            codes.Add((byte)(glyph >> 8));
            codes.Add((byte)glyph);
            used.Add((glyph, rune.ToString()));
            index += rune.Utf16SequenceLength;
        }

        // Only record once the whole text is known to be showable.
        foreach (var (glyph, character) in used)
        {
            Use(glyph, character);
        }

        return [.. codes];
    }

    /// <summary>
    /// Records that a glyph is shown, for the subset and the /W widths, and the text it stands for, for
    /// the ToUnicode map: a ligature like "fi" stands for two characters; the second glyph of a character
    /// drawn with two glyphs stands for none (""). The map holds one text per glyph: the first one
    /// recorded, unless that was "". Returns the text the map now holds, so a caller can tell when the
    /// map won't give back the text it shows (see ShowGlyphs, which then adds /ActualText).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">No such glyph in the font.</exception>
    internal string Use(int glyph, string text)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(glyph);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(glyph, TrueType.GlyphCount);
        if (!_usedGlyphs.TryGetValue(glyph, out string? known) || (known.Length == 0 && text.Length > 0))
        {
            _usedGlyphs[glyph] = known = text;
        }

        return known;
    }

    /// <summary>Writes the parts that depend on the glyphs used: name with subset tag, widths, font program, ToUnicode.</summary>
    internal void Finish(bool compressToUnicode)
    {
        bool subset = (TrueType.FsType & NoSubsetting) == 0;
        var name = new PdfName(subset ? $"{SubsetTag()}+{BaseName()}" : BaseName());
        _type0["BaseFont"] = name;
        _cidFont["BaseFont"] = name;
        _descriptor["FontName"] = name;
        _cidFont["W"] = Widths();

        // A font that forbids subsetting gets every glyph; the subsetter still turns a collection face into a single font.
        IEnumerable<int> glyphs = subset ? _usedGlyphs.Keys : Enumerable.Range(0, TrueType.GlyphCount);
        if (TrueType.HasCffOutlines)
        {
            _fontFile.SetData(CffSubsetter.Subset(TrueType, glyphs));
        }
        else
        {
            byte[] program = TrueTypeSubsetter.Subset(TrueType, glyphs);
            _fontFile.SetData(program);
            _fontFile.Dictionary["Length1"] = new PdfInteger(program.Length); // the font program's length before compression (Table 125)
        }

        _fontFile.CompressFlate();

        _toUnicode.SetData(ToUnicodeCMap.Build(_usedGlyphs.Where(glyph => glyph.Value.Length > 0)));
        if (compressToUnicode)
        {
            _toUnicode.CompressFlate();
        }
    }

    private int GlyphFor(Rune rune, int index)
    {
        int glyph = TrueType.GetGlyphId(rune.Value);
        return glyph != 0 ? glyph : throw MissingCharacter(rune, index, "text");
    }

    internal override bool TryGetGlyph(Rune character, out int glyph)
    {
        glyph = TrueType.GetGlyphId(character.Value);
        return glyph != 0;
    }

    internal override double GlyphWidth(int glyph) => TrueType.GetAdvanceWidth(glyph) * _scale;

    internal override double GlyphKerning(int left, int right) => TrueType.GetKerning(left, right) * _scale;

    internal override double GlyphKerning(int left, int right, bool rightToLeft) => TrueType.GetKerning(left, right, rightToLeft) * _scale;

    // /W (9.7.4.3): runs of consecutive glyph IDs with their widths: [first [w1 w2 ...] first [...]]
    private PdfArray Widths()
    {
        var widths = new PdfArray();
        PdfArray? run = null;
        int previous = -2;
        foreach (int glyph in _usedGlyphs.Keys)
        {
            if (run is null || glyph != previous + 1)
            {
                run = new PdfArray();
                widths.Add(new PdfInteger(glyph));
                widths.Add(run);
            }

            run.Add(new PdfReal(TrueType.GetAdvanceWidth(glyph) * _scale));
            previous = glyph;
        }

        return widths;
    }

    // Six uppercase letters from a hash of the font and its glyphs: the same subset always gets the same tag.
    private string SubsetTag()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(BaseName()));
        Span<byte> glyphBytes = stackalloc byte[4];
        foreach (int glyph in _usedGlyphs.Keys)
        {
            BinaryPrimitives.WriteInt32BigEndian(glyphBytes, glyph);
            hash.AppendData(glyphBytes);
        }

        byte[] digest = hash.GetHashAndReset();
        return string.Create(6, digest, (letters, bytes) =>
        {
            for (int i = 0; i < letters.Length; i++)
            {
                letters[i] = (char)('A' + (bytes[i] % 26));
            }
        });
    }

    // The PostScript name, keeping only characters a PDF name may hold unescaped.
    private string BaseName()
    {
        string name = new([.. FontName.Where(c => c is > ' ' and <= '~' && "()<>[]{}/%#".IndexOf(c) < 0)]);
        return name.Length > 0 ? name : "EmbeddedFont";
    }

    // Font descriptor flags (Table 123): Symbolic, since the font has glyphs beyond the standard Latin set.
    private static int Flags(TrueTypeFont font)
    {
        int flags = 4;
        if (font.IsFixedPitch)
        {
            flags |= 1;
        }

        if (font.ItalicAngle != 0 || (font.MacStyle & 2) != 0)
        {
            flags |= 64;
        }

        return flags;
    }

    // The font's tables give no stem width; estimate it from the weight class, as PDF producers commonly do.
    private static double StemV(int weightClass) => Math.Round(10 + (0.244 * (weightClass - 50)));
}
