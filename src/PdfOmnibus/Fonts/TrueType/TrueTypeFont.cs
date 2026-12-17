using System.Buffers.Binary;
using System.Text;

namespace PdfOmnibus.Fonts.TrueType;

/// <summary>
/// An OpenType font file, with TrueType or CFF outlines, read far enough to measure text and embed the font: the
/// table directory, metrics, names, the character map and the glyph outlines (OpenType spec, "Font file" and the
/// tables named below). Nothing is rendered; outlines are kept as raw bytes for embedding.
/// </summary>
/// <remarks>
/// <para>A font file is a directory of tables, each found by a four-letter tag:</para>
/// <code>
/// head  units per em, bounding box, loca format       hhea  ascender, descender, line gap
/// maxp  number of glyphs                              hmtx  advance width of every glyph
/// cmap  Unicode code point → glyph ID                 loca  where each glyph starts in glyf
/// glyf  glyph outlines                                name  family, style, PostScript name
/// OS/2  weight, embedding permissions, cap height     post  italic angle, fixed pitch
/// kern  kerning pairs (optional)                      CFF   glyph outlines of an "OTTO" font, instead of loca and glyf
/// GPOS  kerning pairs of the kern feature (optional)  GDEF  glyph classes the GPOS lookups skip by
/// </code>
/// <para>Glyph ID 0 is .notdef, the "missing character" box. Fonts with CFF outlines are read like the others, from
/// the same tables; only their outlines are in the CFF table (<see cref="Cff"/>). CFF2, the variable fonts' table,
/// is rejected with <see cref="NotSupportedException"/>.</para>
/// </remarks>
internal sealed class TrueTypeFont
{
    // fontTools' order of preference for the Unicode cmap (platform, encoding), so both pick the same table.
    private static readonly (int Platform, int Encoding)[] CmapPreference =
        [(3, 10), (0, 6), (0, 4), (3, 1), (0, 3), (0, 2), (0, 1), (0, 0)];

    private static readonly string[] RequiredTables = ["head", "hhea", "maxp", "hmtx", "cmap"];

    private readonly byte[] _data;
    private readonly Dictionary<string, (int Offset, int Length)> _tables;
    private ushort[] _advances = [];
    private short[] _leftSideBearings = [];
    private int[] _glyphOffsets = []; // from loca: GlyphCount + 1 offsets into glyf
    private Dictionary<int, int> _cmap = [];
    private readonly Dictionary<(int Left, int Right), int> _kerning = [];
    private GposKerning? _gpos;

    private TrueTypeFont(byte[] data, Dictionary<string, (int Offset, int Length)> tables)
    {
        _data = data;
        _tables = tables;
    }

    public string FamilyName { get; private set; } = "";

    public string SubfamilyName { get; private set; } = "";

    public string FullName { get; private set; } = "";

    /// <summary>The name PDF uses for the font (/BaseFont), for example "NotoSans-Regular".</summary>
    public string PostScriptName { get; private set; } = "";

    /// <summary>Glyph space units per em: 1000 for many fonts, 2048 for others. Metrics below use these units.</summary>
    public int UnitsPerEm { get; private set; }

    public int GlyphCount { get; private set; }

    public (short XMin, short YMin, short XMax, short YMax) BoundingBox { get; private set; }

    public ushort MacStyle { get; private set; }

    public short Ascender { get; private set; }

    public short Descender { get; private set; }

    public short LineGap { get; private set; }

    /// <summary>The OS/2 table's typographic ascender (sTypoAscender), in font units; 0 without an OS/2 table.</summary>
    public short TypoAscender { get; private set; }

    /// <summary>The OS/2 table's typographic descender (sTypoDescender), in font units: negative, below the baseline.</summary>
    public short TypoDescender { get; private set; }

    /// <summary>The OS/2 table's Windows descent (usWinDescent), in font units: positive, below the baseline.</summary>
    public int WinDescent { get; private set; }

    /// <summary>Whether the font has an OS/2 table with the metrics above.</summary>
    public bool HasOs2Metrics { get; private set; }

    /// <summary>Whether OS/2 fsSelection's USE_TYPO_METRICS bit (7) asks for the typographic metrics to place lines by.</summary>
    public bool UseTypoMetrics { get; private set; }

    public ushort WeightClass { get; private set; } = 400;

    /// <summary>OS/2 embedding permissions; bit 1 (0x0002) means the font may not be embedded.</summary>
    public ushort FsType { get; private set; }

    public short CapHeight { get; private set; }

    public short XHeight { get; private set; }

    public double ItalicAngle { get; private set; }

    public bool IsFixedPitch { get; private set; }

    /// <summary>Every mapped character: Unicode code point → glyph ID. Characters mapped to glyph 0 are left out.</summary>
    public IReadOnlyDictionary<int, int> CharacterToGlyph => _cmap;

    public IEnumerable<string> TableTags => _tables.Keys;

    /// <summary>The CFF table of a font with PostScript outlines ("OTTO"); null for TrueType outlines.</summary>
    public CffTable? Cff { get; private set; }

    /// <summary>Whether the outlines are CFF charstrings rather than TrueType glyphs.</summary>
    public bool HasCffOutlines => Cff is not null;

    /// <summary>Kerning pairs from the kern table: (left glyph ID, right glyph ID) → adjustment in font units.</summary>
    public IReadOnlyDictionary<(int Left, int Right), int> KerningPairs => _kerning;

    /// <summary>
    /// Whether the GPOS table has a kern feature for Latin text, so <see cref="GetKerning(int, int)"/> reads its pairs and not
    /// the kern table's, as HarfBuzz does.
    /// </summary>
    public bool KernsFromGpos => _gpos?.ReplacesKernTable == true;

    /// <summary>How many fonts the file holds: the count of a TrueType collection, otherwise 1.</summary>
    public static int CountFaces(ReadOnlySpan<byte> data) =>
        data.Length >= 12 && data.StartsWith("ttcf"u8) ? (int)BinaryPrimitives.ReadUInt32BigEndian(data[8..]) : 1;

    public static TrueTypeFont Parse(FontSource source) => Parse(source.Data, source.FaceIndex);

    /// <exception cref="FormatException">The data is not an OpenType font, or it is damaged.</exception>
    /// <exception cref="NotSupportedException">A variable font with CFF2 outlines.</exception>
    public static TrueTypeFont Parse(byte[] data, int faceIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(data);

        // A wrong face index is the caller's mistake, not a damaged file, so check it before the
        // catch below turns out-of-range reads into FormatException.
        int faces = CountFaces(data);
        if (faceIndex < 0 || faceIndex >= faces)
        {
            throw new ArgumentOutOfRangeException(nameof(faceIndex), faceIndex,
                faces == 1 ? "The file holds a single font, so the face index must be 0." : $"The collection holds {faces} fonts.");
        }

        try
        {
            var font = new TrueTypeFont(data, ReadTableDirectory(data, faceIndex));
            font.ReadHead();
            font.GlyphCount = BinaryPrimitives.ReadUInt16BigEndian(font.Table("maxp")[4..]);
            font.ReadHorizontalMetrics();
            font.ReadOutlines();
            font.ReadCmap();
            font.ReadNames();
            font.ReadOs2();
            font.ReadPost();
            font.ReadKern();
            font._gpos = GposKerning.Read(font.TableMemory("GPOS"), font.TableMemory("GDEF"));
            return font;
        }
        catch (ArgumentOutOfRangeException error)
        {
            throw new FormatException("The font file is truncated or damaged.", error);
        }
    }

    /// <summary>The glyph for a Unicode code point, or 0 (.notdef) when the font doesn't have it.</summary>
    public int GetGlyphId(int codePoint) => _cmap.GetValueOrDefault(codePoint);

    /// <summary>Advance width in font units. Glyphs past the last hmtx entry use its width.</summary>
    public int GetAdvanceWidth(int glyphId)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(glyphId);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(glyphId, GlyphCount);
        return _advances[glyphId];
    }

    /// <summary>Distance from the glyph origin to the left edge of its outline, in font units.</summary>
    public int GetLeftSideBearing(int glyphId)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(glyphId);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(glyphId, GlyphCount);
        return _leftSideBearings[glyphId];
    }

    /// <summary>
    /// How much to move <paramref name="rightGlyph"/> when it follows <paramref name="leftGlyph"/>, in font
    /// units: negative moves it closer. 0 when the font has no such pair.
    /// </summary>
    /// <remarks>
    /// As HarfBuzz kerns: from the pair adjustments of GPOS's kern feature (<see cref="GposKerning"/>) when it has one
    /// for Latin text, or for the script of the left glyph; otherwise from the kern table.
    /// </remarks>
    public int GetKerning(int leftGlyph, int rightGlyph) => GetKerning(leftGlyph, rightGlyph, rightToLeft: false);

    /// <summary>
    /// The kerning between two glyphs side by side in text running <paramref name="rightToLeft"/> or not, in font
    /// units. GPOS lists pairs in reading order, so in right-to-left text the right glyph is the pair's first; the kern
    /// table lists them left to right whatever the direction.
    /// </summary>
    public int GetKerning(int leftGlyph, int rightGlyph, bool rightToLeft)
    {
        if (_gpos is { } gpos)
        {
            if (rightToLeft ? gpos.TryGet(rightGlyph, leftGlyph, out int kerning) : gpos.TryGet(leftGlyph, rightGlyph, out kerning))
            {
                return kerning;
            }

            if (gpos.ReplacesKernTable)
            {
                return 0;
            }
        }

        return _kerning.GetValueOrDefault((leftGlyph, rightGlyph));
    }

    /// <summary>
    /// A glyph's raw bytes: from the glyf table, empty for glyphs without an outline, like space; or its charstring
    /// from the CFF table, which is never empty (a space is "endchar").
    /// </summary>
    public ReadOnlySpan<byte> GetGlyphData(int glyphId)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(glyphId);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(glyphId, GlyphCount);
        if (Cff is not null)
        {
            return Cff.CharStrings.Item(Cff.Data, glyphId);
        }

        int start = _glyphOffsets[glyphId];
        return Table("glyf")[start.._glyphOffsets[glyphId + 1]];
    }

    /// <summary>A whole table's bytes, or an empty span when the font doesn't have it.</summary>
    public ReadOnlySpan<byte> GetTable(string tag) => _tables.ContainsKey(tag) ? Table(tag) : [];

    private ReadOnlyMemory<byte> TableMemory(string tag) =>
        _tables.TryGetValue(tag, out var table) ? _data.AsMemory(table.Offset, table.Length) : ReadOnlyMemory<byte>.Empty;

    private ReadOnlySpan<byte> Table(string tag)
    {
        if (!_tables.TryGetValue(tag, out var table))
        {
            throw new FormatException($"The font has no {tag} table.");
        }

        return _data.AsSpan(table.Offset, table.Length);
    }

    // Offset table and table records ("Organization of an OpenType font").
    private static Dictionary<string, (int, int)> ReadTableDirectory(byte[] data, int faceIndex)
    {
        ReadOnlySpan<byte> file = data;
        int directory = 0;
        if (file.StartsWith("ttcf"u8))
        {
            // Collection header: tag, version, font count, then one table directory offset per font.
            directory = (int)BinaryPrimitives.ReadUInt32BigEndian(file[(12 + (faceIndex * 4))..]);
        }

        uint version = BinaryPrimitives.ReadUInt32BigEndian(file[directory..]);
        if (version is not (0x00010000 or 0x74727565 or 0x4F54544F)) // 1.0, "true" or "OTTO"
        {
            throw new FormatException("Not an OpenType font: the file has neither the TrueType nor the CFF signature.");
        }

        int count = BinaryPrimitives.ReadUInt16BigEndian(file[(directory + 4)..]);
        var tables = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = file.Slice(directory + 12 + (i * 16), 16);
            string tag = Encoding.ASCII.GetString(record[..4]);
            long offset = BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            long length = BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            if (offset + length > data.Length)
            {
                throw new FormatException($"The font's {tag} table runs past the end of the file.");
            }

            tables[tag] = ((int)offset, (int)length);
        }

        foreach (string tag in RequiredTables.Where(tag => !tables.ContainsKey(tag)))
        {
            throw new FormatException($"The font has no {tag} table, which OpenType fonts need.");
        }

        return tables;
    }

    private void ReadHead()
    {
        ReadOnlySpan<byte> head = Table("head");
        if (BinaryPrimitives.ReadUInt32BigEndian(head[12..]) != 0x5F0F3CF5)
        {
            throw new FormatException("The font's head table has the wrong magic number.");
        }

        UnitsPerEm = BinaryPrimitives.ReadUInt16BigEndian(head[18..]);
        BoundingBox = (BinaryPrimitives.ReadInt16BigEndian(head[36..]), BinaryPrimitives.ReadInt16BigEndian(head[38..]),
            BinaryPrimitives.ReadInt16BigEndian(head[40..]), BinaryPrimitives.ReadInt16BigEndian(head[42..]));
        MacStyle = BinaryPrimitives.ReadUInt16BigEndian(head[44..]);
    }

    // hhea gives the line metrics and how many hmtx entries have their own width; later glyphs repeat the last.
    private void ReadHorizontalMetrics()
    {
        ReadOnlySpan<byte> hhea = Table("hhea");
        Ascender = BinaryPrimitives.ReadInt16BigEndian(hhea[4..]);
        Descender = BinaryPrimitives.ReadInt16BigEndian(hhea[6..]);
        LineGap = BinaryPrimitives.ReadInt16BigEndian(hhea[8..]);
        int metricCount = BinaryPrimitives.ReadUInt16BigEndian(hhea[34..]);
        if (metricCount == 0 || metricCount > GlyphCount)
        {
            throw new FormatException($"The font's hhea table lists {metricCount} widths for {GlyphCount} glyphs.");
        }

        // hmtx: metricCount pairs of (advance, left side bearing), then left side bearings only.
        ReadOnlySpan<byte> hmtx = Table("hmtx");
        _advances = new ushort[GlyphCount];
        _leftSideBearings = new short[GlyphCount];
        for (int i = 0; i < GlyphCount; i++)
        {
            _advances[i] = BinaryPrimitives.ReadUInt16BigEndian(hmtx[(Math.Min(i, metricCount - 1) * 4)..]);
            _leftSideBearings[i] = BinaryPrimitives.ReadInt16BigEndian(
                hmtx[(i < metricCount ? (i * 4) + 2 : (metricCount * 4) + ((i - metricCount) * 2))..]);
        }
    }

    // The outlines: CFF charstrings, or TrueType glyphs that loca finds in glyf. A font may have neither glyf nor CFF
    // only if it's a CFF2 font, which isn't supported.
    private void ReadOutlines()
    {
        if (_tables.ContainsKey("CFF "))
        {
            Cff = CffTable.Parse(Table("CFF "));
            if (Cff.CharStrings.Count != GlyphCount)
            {
                throw new FormatException($"The font's maxp table counts {GlyphCount} glyphs, its CFF table {Cff.CharStrings.Count}.");
            }
        }
        else if (_tables.ContainsKey("glyf") && _tables.ContainsKey("loca"))
        {
            ReadLoca();
        }
        else if (_tables.ContainsKey("CFF2"))
        {
            throw new NotSupportedException("Variable fonts with CFF2 outlines are not supported; use a static instance of the font.");
        }
        else
        {
            throw new FormatException($"The font has no {(_tables.ContainsKey("loca") ? "glyf" : _tables.ContainsKey("glyf") ? "loca" : "glyf or CFF")} table: no outlines.");
        }
    }

    // loca: GlyphCount + 1 offsets into glyf; short format stores offset / 2 in 16 bits.
    private void ReadLoca()
    {
        bool longOffsets = BinaryPrimitives.ReadInt16BigEndian(Table("head")[50..]) == 1;
        ReadOnlySpan<byte> loca = Table("loca");
        int glyfLength = _tables["glyf"].Length;
        _glyphOffsets = new int[GlyphCount + 1];
        for (int i = 0; i <= GlyphCount; i++)
        {
            long offset = longOffsets
                ? BinaryPrimitives.ReadUInt32BigEndian(loca[(i * 4)..])
                : BinaryPrimitives.ReadUInt16BigEndian(loca[(i * 2)..]) * 2L;
            if (offset > glyfLength || (i > 0 && offset < _glyphOffsets[i - 1]))
            {
                throw new FormatException($"The font's loca table has an invalid offset for glyph {i}.");
            }

            _glyphOffsets[i] = (int)offset;
        }
    }

    private void ReadCmap()
    {
        ReadOnlySpan<byte> cmap = Table("cmap");
        int count = BinaryPrimitives.ReadUInt16BigEndian(cmap[2..]);
        var subtables = new Dictionary<(int, int), int>();
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = cmap.Slice(4 + (i * 8), 8);
            subtables.TryAdd((BinaryPrimitives.ReadUInt16BigEndian(record), BinaryPrimitives.ReadUInt16BigEndian(record[2..])),
                (int)BinaryPrimitives.ReadUInt32BigEndian(record[4..]));
        }

        foreach (var key in CmapPreference)
        {
            if (subtables.TryGetValue(key, out int offset))
            {
                ReadOnlySpan<byte> subtable = cmap[offset..];
                switch (BinaryPrimitives.ReadUInt16BigEndian(subtable))
                {
                    case 4:
                        ReadCmapFormat4(subtable);
                        return;
                    case 12:
                        ReadCmapFormat12(subtable);
                        return;
                }
            }
        }

        throw new NotSupportedException("The font has no Unicode character map in format 4 or 12.");
    }

    // Format 4: segments of consecutive BMP code points, each mapped by a delta or through glyphIdArray.
    private void ReadCmapFormat4(ReadOnlySpan<byte> table)
    {
        int segments = BinaryPrimitives.ReadUInt16BigEndian(table[6..]) / 2;
        int endCodes = 14;
        int startCodes = endCodes + (segments * 2) + 2;
        int deltas = startCodes + (segments * 2);
        int rangeOffsets = deltas + (segments * 2);

        for (int s = 0; s < segments; s++)
        {
            int end = BinaryPrimitives.ReadUInt16BigEndian(table[(endCodes + (s * 2))..]);
            int start = BinaryPrimitives.ReadUInt16BigEndian(table[(startCodes + (s * 2))..]);
            int delta = BinaryPrimitives.ReadInt16BigEndian(table[(deltas + (s * 2))..]);
            int rangeOffsetPosition = rangeOffsets + (s * 2);
            int rangeOffset = BinaryPrimitives.ReadUInt16BigEndian(table[rangeOffsetPosition..]);

            for (int c = start; c <= end && c != 0xFFFF; c++)
            {
                int glyph;
                if (rangeOffset == 0)
                {
                    glyph = (c + delta) & 0xFFFF;
                }
                else
                {
                    // The offset counts from where it is stored, into glyphIdArray.
                    int index = BinaryPrimitives.ReadUInt16BigEndian(table[(rangeOffsetPosition + rangeOffset + ((c - start) * 2))..]);
                    glyph = index == 0 ? 0 : (index + delta) & 0xFFFF;
                }

                Map(c, glyph);
            }
        }
    }

    // Format 12: groups of consecutive code points (any plane) mapped to consecutive glyphs.
    private void ReadCmapFormat12(ReadOnlySpan<byte> table)
    {
        long groups = BinaryPrimitives.ReadUInt32BigEndian(table[12..]);
        for (long g = 0; g < groups; g++)
        {
            ReadOnlySpan<byte> group = table.Slice(16 + (int)(g * 12), 12);
            long start = BinaryPrimitives.ReadUInt32BigEndian(group);
            long end = Math.Min(BinaryPrimitives.ReadUInt32BigEndian(group[4..]), 0x10FFFF);
            long glyph = BinaryPrimitives.ReadUInt32BigEndian(group[8..]);
            for (long c = start; c <= end; c++)
            {
                Map((int)c, (int)(glyph + (c - start)));
            }
        }
    }

    private void Map(int codePoint, int glyph)
    {
        if (glyph > 0 && glyph < GlyphCount)
        {
            _cmap[codePoint] = glyph;
        }
    }

    // name: like fontTools' getDebugName, an English Windows or Mac record wins, otherwise any decodable one.
    private void ReadNames()
    {
        ReadOnlySpan<byte> table = GetTable("name");
        if (table.IsEmpty)
        {
            return;
        }

        int count = BinaryPrimitives.ReadUInt16BigEndian(table[2..]);
        int storage = BinaryPrimitives.ReadUInt16BigEndian(table[4..]);
        var english = new Dictionary<int, string>();
        var any = new Dictionary<int, string>();
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = table.Slice(6 + (i * 12), 12);
            int platform = BinaryPrimitives.ReadUInt16BigEndian(record);
            int language = BinaryPrimitives.ReadUInt16BigEndian(record[4..]);
            int nameId = BinaryPrimitives.ReadUInt16BigEndian(record[6..]);
            int length = BinaryPrimitives.ReadUInt16BigEndian(record[8..]);
            int offset = BinaryPrimitives.ReadUInt16BigEndian(record[10..]);
            if (nameId is not (1 or 2 or 4 or 6) || english.ContainsKey(nameId))
            {
                continue;
            }

            ReadOnlySpan<byte> bytes = table.Slice(storage + offset, length);
            string text = platform == 1 ? Encoding.Latin1.GetString(bytes) : Encoding.BigEndianUnicode.GetString(bytes);
            any[nameId] = text;
            if ((platform, language) is (1, 0) or (3, 0x409))
            {
                english[nameId] = text;
            }
        }

        string Name(int id) => english.GetValueOrDefault(id) ?? any.GetValueOrDefault(id) ?? "";
        FamilyName = Name(1);
        SubfamilyName = Name(2);
        FullName = Name(4);
        PostScriptName = Name(6);
    }

    private void ReadOs2()
    {
        ReadOnlySpan<byte> os2 = GetTable("OS/2");
        if (os2.Length < 78)
        {
            return;
        }

        WeightClass = BinaryPrimitives.ReadUInt16BigEndian(os2[4..]);
        FsType = BinaryPrimitives.ReadUInt16BigEndian(os2[8..]);
        TypoAscender = BinaryPrimitives.ReadInt16BigEndian(os2[68..]);
        TypoDescender = BinaryPrimitives.ReadInt16BigEndian(os2[70..]);
        WinDescent = BinaryPrimitives.ReadUInt16BigEndian(os2[76..]);
        HasOs2Metrics = true;
        UseTypoMetrics = (BinaryPrimitives.ReadUInt16BigEndian(os2[62..]) & 0x80) != 0;
        if (BinaryPrimitives.ReadUInt16BigEndian(os2) >= 2 && os2.Length >= 90)
        {
            XHeight = BinaryPrimitives.ReadInt16BigEndian(os2[86..]);
            CapHeight = BinaryPrimitives.ReadInt16BigEndian(os2[88..]);
        }
    }

    private void ReadPost()
    {
        ReadOnlySpan<byte> post = GetTable("post");
        if (post.Length < 16)
        {
            return;
        }

        ItalicAngle = BinaryPrimitives.ReadInt32BigEndian(post[4..]) / 65536.0; // 16.16 fixed point
        IsFixedPitch = BinaryPrimitives.ReadUInt32BigEndian(post[12..]) != 0;
    }

    // kern (OpenType spec, "kern"; Apple TrueType Reference Manual, "kern"): lists of glyph pairs and how much
    // to move the second glyph. Two headers exist:
    //   Microsoft  version uint16 = 0, nTables uint16; subtable: version, length uint16, coverage uint16
    //   Apple      version 16.16 = 1.0, nTables uint32; subtable: length uint32, coverage uint16, tupleIndex
    // Only format 0 (a sorted list of pairs) is read, and only subtables for ordinary horizontal text.
    // Most modern fonts keep their kerning in GPOS instead (GposKerning), which then wins, as in HarfBuzz.
    private void ReadKern()
    {
        ReadOnlySpan<byte> kern = GetTable("kern");
        if (kern.Length < 8)
        {
            return;
        }

        bool apple = BinaryPrimitives.ReadUInt16BigEndian(kern) == 1;
        long count = apple ? BinaryPrimitives.ReadUInt32BigEndian(kern[4..]) : BinaryPrimitives.ReadUInt16BigEndian(kern[2..]);
        int headerLength = apple ? 8 : 6;
        int offset = apple ? 8 : 4;
        for (long i = 0; i < count && offset + headerLength + 8 <= kern.Length; i++)
        {
            ReadOnlySpan<byte> subtable = kern[offset..];
            int coverage = BinaryPrimitives.ReadUInt16BigEndian(subtable[4..]); // at byte 4 in both headers
            long length = apple ? BinaryPrimitives.ReadUInt32BigEndian(subtable) : BinaryPrimitives.ReadUInt16BigEndian(subtable[2..]);

            // Microsoft: format in the high byte; flags 1 horizontal, 2 minimum values, 4 cross-stream, 8 override.
            // Apple: format in the low byte; flags 0x8000 vertical, 0x4000 cross-stream, 0x2000 variation.
            int format = apple ? coverage & 0xFF : coverage >> 8;
            bool horizontal = apple ? (coverage & 0xE000) == 0 : (coverage & 0x07) == 0x01;
            bool replace = !apple && (coverage & 0x08) != 0;

            if (format == 0)
            {
                ReadOnlySpan<byte> pairs = subtable[headerLength..];
                int pairCount = BinaryPrimitives.ReadUInt16BigEndian(pairs);

                // A 16-bit length overflows past 10,920 pairs, so the length comes from the pair count.
                length = headerLength + 8 + (pairCount * 6L);
                if (horizontal)
                {
                    pairCount = Math.Min(pairCount, (pairs.Length - 8) / 6); // ignore pairs cut off by a truncated table
                    for (int p = 0; p < pairCount; p++)
                    {
                        ReadOnlySpan<byte> pair = pairs[(8 + (p * 6))..];
                        var key = (BinaryPrimitives.ReadUInt16BigEndian(pair), BinaryPrimitives.ReadUInt16BigEndian(pair[2..]));
                        int value = BinaryPrimitives.ReadInt16BigEndian(pair[4..]);
                        _kerning[key] = replace ? value : _kerning.GetValueOrDefault(key) + value;
                    }
                }
            }

            if (length < headerLength || offset + length > kern.Length)
            {
                break;
            }

            offset += (int)length;
        }
    }
}
