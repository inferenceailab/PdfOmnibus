using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using PdfOmnibus.Fonts;
using PdfOmnibus.Fonts.TrueType;

namespace PdfOmnibus.Tests;

/// <summary>
/// The OpenType parser against fontTools (tools/fixtures/make_font_reference.py wrote the reference)
/// and against the hand-made test fonts, whose every value is known.
/// </summary>
public class TrueTypeParserTests
{
    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");

    private static readonly JsonElement[] References =
        [.. JsonDocument.Parse(File.ReadAllText(Path.Combine(Fonts, "reference.json"))).RootElement.EnumerateArray()];

    public static TheoryData<string, int> AllFaces()
    {
        var faces = new TheoryData<string, int>();
        foreach (JsonElement reference in References)
        {
            faces.Add(reference.GetProperty("file").GetString()!, reference.GetProperty("face").GetInt32());
        }

        return faces;
    }

    private static TrueTypeFont Load(string file, int face = 0) =>
        TrueTypeFont.Parse(File.ReadAllBytes(Path.Combine(Fonts, file)), face);

    private static TrueTypeFont TestFont => Load("PdfLibTest-Regular.ttf");

    // SHA-256 over length-prefixed chunks, built like make_font_reference.py does.
    private static string Fingerprint(IEnumerable<byte[]> chunks)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var length = new byte[4];
        foreach (byte[] chunk in chunks)
        {
            BinaryPrimitives.WriteInt32BigEndian(length, chunk.Length);
            hash.AppendData(length);
            hash.AppendData(chunk);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static byte[] BigEndian(int value, int bytes)
    {
        var buffer = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, value);
        return buffer[(4 - bytes)..];
    }

    // ---------------------------------------------------------------- against fontTools

    [Theory]
    [MemberData(nameof(AllFaces))]
    public void Names_and_metrics_match_fonttools(string file, int face)
    {
        JsonElement expected = References.Single(r => r.GetProperty("file").GetString() == file && r.GetProperty("face").GetInt32() == face);
        TrueTypeFont font = Load(file, face);

        Assert.Equal(expected.GetProperty("familyName").GetString(), font.FamilyName);
        Assert.Equal(expected.GetProperty("subfamilyName").GetString(), font.SubfamilyName);
        Assert.Equal(expected.GetProperty("fullName").GetString(), font.FullName);
        Assert.Equal(expected.GetProperty("postScriptName").GetString(), font.PostScriptName);
        Assert.Equal(expected.GetProperty("unitsPerEm").GetInt32(), font.UnitsPerEm);
        Assert.Equal(expected.GetProperty("glyphCount").GetInt32(), font.GlyphCount);
        int[] box = [.. expected.GetProperty("boundingBox").EnumerateArray().Select(e => e.GetInt32())];
        Assert.Equal((box[0], box[1], box[2], box[3]), ((int)font.BoundingBox.XMin, (int)font.BoundingBox.YMin, (int)font.BoundingBox.XMax, (int)font.BoundingBox.YMax));
        Assert.Equal(expected.GetProperty("macStyle").GetInt32(), font.MacStyle);
        Assert.Equal(expected.GetProperty("ascender").GetInt32(), font.Ascender);
        Assert.Equal(expected.GetProperty("descender").GetInt32(), font.Descender);
        Assert.Equal(expected.GetProperty("lineGap").GetInt32(), font.LineGap);
        Assert.Equal(expected.GetProperty("weightClass").GetInt32(), font.WeightClass);
        Assert.Equal(expected.GetProperty("fsType").GetInt32(), font.FsType);
        Assert.Equal(expected.GetProperty("capHeight").GetInt32(), font.CapHeight);
        Assert.Equal(expected.GetProperty("xHeight").GetInt32(), font.XHeight);
        Assert.Equal(expected.GetProperty("italicAngle").GetDouble(), font.ItalicAngle);
        Assert.Equal(expected.GetProperty("isFixedPitch").GetBoolean(), font.IsFixedPitch);
    }

    [Theory]
    [MemberData(nameof(AllFaces))]
    public void Sample_characters_map_to_the_same_glyphs_and_widths(string file, int face)
    {
        JsonElement expected = References.Single(r => r.GetProperty("file").GetString() == file && r.GetProperty("face").GetInt32() == face);
        TrueTypeFont font = Load(file, face);

        foreach (JsonProperty sample in expected.GetProperty("samples").EnumerateObject())
        {
            int codePoint = int.Parse(sample.Name, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            int glyph = font.GetGlyphId(codePoint);
            Assert.Equal(sample.Value[0].GetInt32(), glyph);
            Assert.Equal(sample.Value[1].GetInt32(), font.GetAdvanceWidth(glyph));
        }
    }

    [Theory]
    [MemberData(nameof(AllFaces))]
    public void Whole_cmap_widths_and_outlines_match_fonttools(string file, int face)
    {
        JsonElement expected = References.Single(r => r.GetProperty("file").GetString() == file && r.GetProperty("face").GetInt32() == face);
        TrueTypeFont font = Load(file, face);

        Assert.Equal(expected.GetProperty("cmapCount").GetInt32(), font.CharacterToGlyph.Count);
        Assert.Equal(expected.GetProperty("cmapHash").GetString(),
            Fingerprint(font.CharacterToGlyph.OrderBy(m => m.Key).Select(m => (byte[])[.. BigEndian(m.Key, 4), .. BigEndian(m.Value, 4)])));
        Assert.Equal(expected.GetProperty("advanceHash").GetString(),
            Fingerprint(Enumerable.Range(0, font.GlyphCount).Select(g => BigEndian(font.GetAdvanceWidth(g), 2))));
        Assert.Equal(expected.GetProperty("outlineHash").GetString(),
            Fingerprint(Enumerable.Range(0, font.GlyphCount).Select(g => font.GetGlyphData(g).ToArray())));
    }

    [Theory]
    [MemberData(nameof(AllFaces))]
    public void Kerning_pairs_match_fonttools(string file, int face)
    {
        JsonElement expected = References.Single(r => r.GetProperty("file").GetString() == file && r.GetProperty("face").GetInt32() == face);
        TrueTypeFont font = Load(file, face);

        Assert.Equal(
            expected.GetProperty("kerning").EnumerateArray().Select(p => (p[0].GetInt32(), p[1].GetInt32(), p[2].GetInt32())),
            font.KerningPairs.Select(p => (p.Key.Left, p.Key.Right, p.Value)).Order());
    }

    // ---------------------------------------------------------------- kern tables fontTools can't write

    // A subtable's 16-bit length wraps past 10,920 pairs, so the next subtable must be found from the pair count.
    [Fact]
    public void A_kern_subtable_longer_than_its_16_bit_length_is_read_whole()
    {
        var many = Enumerable.Range(0, 11_000).Select(i => (Left: i >> 8, Right: i & 0xFF, Value: -1)).ToArray();
        byte[] kern = MicrosoftKern((0x0001, many), (0x0001, [(2, 4, -40)]));
        Assert.True(14 + (6 * many.Length) > ushort.MaxValue);

        TrueTypeFont font = TrueTypeFont.Parse(WithTable(File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTest-Bold.ttf")), "kern", kern));

        Assert.Equal(11_000, font.KerningPairs.Count);
        Assert.Equal(-1, font.GetKerning(10_999 >> 8, 10_999 & 0xFF));
        Assert.Equal(-41, font.GetKerning(2, 4)); // -1 from the first subtable, -40 from the second
    }

    [Fact]
    public void A_truncated_kern_table_keeps_the_pairs_it_has()
    {
        byte[] kern = MicrosoftKern((0x0001, [(2, 4, -40), (3, 2, -30), (5, 6, 10)]));
        TrueTypeFont font = TrueTypeFont.Parse(WithTable(File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTest-Bold.ttf")), "kern", kern[..^4]));

        Assert.Equal([((2, 4), -40), ((3, 2), -30)], font.KerningPairs.Select(p => (p.Key, p.Value)).Order());
    }

    [Theory]
    [InlineData(0x0101, 0)]    // format 1 doesn't exist; skipped
    [InlineData(0x0003, 0)]    // minimum values, not adjustments
    [InlineData(0x0000, 0)]    // vertical text
    [InlineData(0x0009, -50)]  // override: replaces the -40 before it instead of adding
    public void Kern_coverage_flags_decide_whether_a_subtable_counts(int coverage, int extra)
    {
        byte[] kern = coverage == 0x0101
            ? MicrosoftKern((0x0001, [(2, 4, -40)]), (coverage, []))
            : MicrosoftKern((0x0001, [(2, 4, -40)]), (coverage, [(2, 4, -50)]));
        TrueTypeFont font = TrueTypeFont.Parse(WithTable(File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTest-Bold.ttf")), "kern", kern));

        Assert.Equal(extra == 0 ? -40 : extra, font.GetKerning(2, 4));
    }

    // A Microsoft kern table (version 0) of format 0 subtables.
    private static byte[] MicrosoftKern(params (int Coverage, (int Left, int Right, int Value)[] Pairs)[] subtables)
    {
        var table = new List<byte>();
        table.AddRange(BigEndian(0, 2));
        table.AddRange(BigEndian(subtables.Length, 2));
        foreach (var (coverage, pairs) in subtables)
        {
            table.AddRange(BigEndian(0, 2));
            table.AddRange(BigEndian((14 + (6 * pairs.Length)) & 0xFFFF, 2)); // wraps like real fonts do
            table.AddRange(BigEndian(coverage, 2));
            table.AddRange(BigEndian(pairs.Length, 2));
            table.AddRange(new byte[6]); // searchRange, entrySelector, rangeShift: unused when reading
            foreach (var (left, right, value) in pairs.OrderBy(p => (p.Left, p.Right)))
            {
                table.AddRange(BigEndian(left, 2));
                table.AddRange(BigEndian(right, 2));
                table.AddRange(BigEndian(value & 0xFFFF, 2));
            }
        }

        return [.. table];
    }

    // The font with one table added or replaced. The parser doesn't check checksums, so they stay 0.
    private static byte[] WithTable(byte[] font, string tag, byte[] data)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = font.AsSpan(12 + (i * 16), 16);
            int offset = BinaryPrimitives.ReadInt32BigEndian(record[8..]);
            tables[System.Text.Encoding.ASCII.GetString(record[..4])] = font.AsSpan(offset, BinaryPrimitives.ReadInt32BigEndian(record[12..])).ToArray();
        }

        tables[tag] = data;
        var output = new List<byte>(font[..4]);
        output.AddRange(BigEndian(tables.Count, 2));
        output.AddRange(new byte[6]);
        int position = 12 + (16 * tables.Count);
        foreach (var (name, table) in tables)
        {
            output.AddRange(System.Text.Encoding.ASCII.GetBytes(name));
            output.AddRange(new byte[4]);
            output.AddRange(BigEndian(position, 4));
            output.AddRange(BigEndian(table.Length, 4));
            position += (table.Length + 3) & ~3;
        }

        foreach (byte[] table in tables.Values)
        {
            output.AddRange(table);
            output.AddRange(new byte[((table.Length + 3) & ~3) - table.Length]);
        }

        return [.. output];
    }

    // ---------------------------------------------------------------- the hand-made test font

    [Fact]
    public void Test_font_maps_its_characters_including_one_outside_the_bmp()
    {
        TrueTypeFont font = TestFont;
        Assert.Equal(1, font.GetGlyphId(' '));
        Assert.Equal(2, font.GetGlyphId('A'));
        Assert.Equal(6, font.GetGlyphId(0xC1));      // Aacute
        Assert.Equal(7, font.GetGlyphId(0x1F600));   // only in the format 12 subtable
        Assert.Equal(0, font.GetGlyphId('Z'));       // missing: .notdef
        Assert.Equal(7, font.CharacterToGlyph.Count);
    }

    [Fact]
    public void Test_font_widths_and_outlines()
    {
        TrueTypeFont font = TestFont;
        Assert.Equal(600, font.GetAdvanceWidth(font.GetGlyphId('A')));
        Assert.Equal(250, font.GetAdvanceWidth(font.GetGlyphId(' ')));
        Assert.True(font.GetGlyphData(font.GetGlyphId(' ')).IsEmpty);                        // space has no outline
        Assert.Equal(1, BinaryPrimitives.ReadInt16BigEndian(font.GetGlyphData(2)));          // A: one contour
        Assert.Equal(-1, BinaryPrimitives.ReadInt16BigEndian(font.GetGlyphData(6)));         // Aacute: composite
    }

    [Fact]
    public void Test_font_names_and_heights()
    {
        TrueTypeFont font = TestFont;
        Assert.Equal(("PdfLib Test", "Regular", "PdfLibTest-Regular"), (font.FamilyName, font.SubfamilyName, font.PostScriptName));
        Assert.Equal((1000, 800, -200, 700, 500), (font.UnitsPerEm, (int)font.Ascender, (int)font.Descender, (int)font.CapHeight, (int)font.XHeight));
    }

    [Fact]
    public void Collection_faces_are_separate_fonts()
    {
        byte[] collection = File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTest.ttc"));
        Assert.Equal(2, TrueTypeFont.CountFaces(collection));
        Assert.Equal("Bold", TrueTypeFont.Parse(collection, 1).SubfamilyName);
        Assert.Equal(650, TrueTypeFont.Parse(collection, 1).GetAdvanceWidth(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrueTypeFont.Parse(collection, 2));
    }

    [Fact]
    public void Font_source_carries_the_face_index()
    {
        var source = new FontSource(File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTest.ttc")), FaceIndex: 1);
        Assert.Equal("PdfLibTest-Bold", TrueTypeFont.Parse(source).PostScriptName);
    }

    [Fact]
    public void Noto_sans_covers_latin_greek_and_cyrillic()
    {
        TrueTypeFont noto = Load("noto/NotoSans-Regular.ttf");
        Assert.Equal("NotoSans-Regular", noto.PostScriptName);
        Assert.All("AzéΩαДжЖ€", c => Assert.NotEqual(0, noto.GetGlyphId(c)));
        Assert.Equal(0, noto.FsType); // installable embedding: may be embedded
    }

    // ---------------------------------------------------------------- CFF outlines

    public static TheoryData<string> CffFonts() => ["PdfLibTestCff-Regular.otf", "PdfLibTestCff-Em2048.otf", "PdfLibTestCid-Regular.otf"];

    [Theory]
    [MemberData(nameof(CffFonts))]
    public void Cff_structure_matches_fonttools(string file)
    {
        JsonElement expected = References.Single(r => r.GetProperty("file").GetString() == file).GetProperty("cff");
        TrueTypeFont font = Load(file);
        CffTable cff = font.Cff!;

        Assert.True(font.HasCffOutlines);
        Assert.Equal(expected.GetProperty("cidKeyed").GetBoolean(), cff.IsCidKeyed);
        Assert.Equal(expected.GetProperty("glyphNames").EnumerateArray().Select(e => e.GetInt32()), cff.GlyphNames);
        Assert.Equal(expected.GetProperty("fontDicts").EnumerateArray().Select(e => e.GetInt32()), cff.FontDictOfGlyph);
        Assert.Equal(expected.GetProperty("globalSubrs").GetInt32(), cff.GlobalSubrs.Count);
        Assert.Equal(expected.GetProperty("localSubrs").EnumerateArray().Select(e => e.GetInt32()), cff.FontDicts.Select(fd => fd.Subrs?.Count ?? 0));
    }

    [Fact]
    public void Cff_font_is_measured_from_its_tables_like_a_truetype_font()
    {
        TrueTypeFont font = Load("PdfLibTestCff-Regular.otf");
        Assert.Equal(("PdfLib Test CFF", "PdfLibTestCff-Regular"), (font.FamilyName, font.PostScriptName));
        Assert.Equal(4, font.GetGlyphId('a'));
        Assert.Equal(5, font.GetGlyphId(0x1F600));   // only in the format 12 subtable
        Assert.Equal(600, font.GetAdvanceWidth(font.GetGlyphId('A')));
        Assert.Equal(-40, font.GetKerning(font.GetGlyphId('A'), font.GetGlyphId('a')));
        Assert.Equal([247, 142, 14], font.GetGlyphData(font.GetGlyphId(' ')).ToArray()); // a space: its width (250) and endchar
        Assert.DoesNotContain("glyf", font.TableTags);
    }

    [Fact]
    public void Cff_font_matrix_is_read_when_the_font_has_one()
    {
        Assert.Equal([1 / 2048.0, 0, 0, 1 / 2048.0, 0, 0], Load("PdfLibTestCff-Em2048.otf").Cff!.FontMatrix!);
        Assert.Equal(2048, Load("PdfLibTestCff-Em2048.otf").UnitsPerEm);
    }

    [Fact]
    public void Cid_keyed_cff_has_a_private_dict_for_each_font_dict()
    {
        CffTable cff = Load("PdfLibTestCid-Regular.otf").Cff!;
        Assert.Equal(2, cff.FontDicts.Count);
        Assert.All(cff.FontDicts, fd => Assert.NotNull(CffTable.Find(fd.Private, 6))); // BlueValues, different in each
        Assert.NotEqual(CffTable.Find(cff.FontDicts[0].Private, 6)!.Numbers, CffTable.Find(cff.FontDicts[1].Private, 6)!.Numbers);
        Assert.True(cff.FdSelectRange.Length > 0);
        Assert.True(cff.CharsetRange.Length > 0);
    }

    [Fact]
    public void Cff_dict_numbers_read_in_every_encoding()
    {
        // 0 (139), 107 (246), 108 (247 0), -1131 (254 255), 1000 (28 03 E8), 100000 (29 ...), -2.25 (30 E2 A2 5F), 1.5E-3 (30 1A 5C 3F)
        byte[] dict = [139, 246, 247, 0, 254, 255, 28, 0x03, 0xE8, 29, 0x00, 0x01, 0x86, 0xA0, 30, 0xE2, 0xA2, 0x5F, 30, 0x1A, 0x5C, 0x3F, 12, 7];
        CffDictEntry entry = Assert.Single(CffDictEntry.ReadAll(dict));
        Assert.Equal(1207, entry.Operator);
        Assert.Equal([0, 107, 108, -1131, 1000, 100000, -2.25, 1.5e-3], entry.Numbers);
    }

    [Theory]
    [InlineData(new byte[] { 2, 0, 4, 1 }, "version")]                 // CFF2's header
    [InlineData(new byte[] { 1, 0 }, "too short")]
    [InlineData(new byte[] { 1, 0, 4, 1, 0, 1, 5, 0 }, "INDEX")]       // offsets of 5 bytes
    [InlineData(new byte[] { 1, 0, 4, 1, 0, 1, 1, 1, 9 }, "INDEX")]    // an item past the end
    public void Damaged_cff_tables_throw_format_exceptions(byte[] table, string message)
    {
        var error = Assert.Throws<FormatException>(() => CffTable.Parse(table));
        Assert.Contains(message, error.Message, StringComparison.OrdinalIgnoreCase);
    }

    // Damaged copies of each CFF font parse, or fail with FormatException or NotSupportedException: never another
    // exception, a hang, or a glyph that can't be read or subset after parsing succeeded.
    [Theory]
    [MemberData(nameof(CffFonts))]
    public void Mutants_of_cff_fonts_parse_or_throw_format_exceptions(string file)
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Fonts, file));
        int cff = TableOffset(original, "CFF ");
        var failures = new List<string>();
        for (int mutant = 0; mutant < 600; mutant++)
        {
            // Half the mutants damage only the CFF table, where the new code is; the rest anywhere.
            byte[] data;
            string what;
            if (mutant % 2 == 0)
            {
                (byte[] table, what) = MalformedInputTests.Mutate(original[cff..], mutant);
                data = [.. original[..cff], .. table];
            }
            else
            {
                (data, what) = MalformedInputTests.Mutate(original, mutant);
            }

            try
            {
                TrueTypeFont font = TrueTypeFont.Parse(data);
                for (int glyph = 0; glyph < font.GlyphCount; glyph++)
                {
                    _ = font.GetGlyphData(glyph);
                    _ = font.GetAdvanceWidth(glyph);
                }

                // And it can be subset, its charstrings followed or given up on cleanly.
                CffTable.Parse(CffSubsetter.Subset(font, Enumerable.Range(0, font.GlyphCount)));
            }
            catch (Exception e) when (e is FormatException or NotSupportedException)
            {
            }
            catch (Exception e)
            {
                failures.Add($"mutant {mutant} ({what}): {e.GetType().Name}: {e.Message}");
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(10)));
    }

    // Where a table starts, from the table directory.
    private static int TableOffset(byte[] font, string tag)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = font.AsSpan(12 + (i * 16), 16);
            if (System.Text.Encoding.ASCII.GetString(record[..4]) == tag)
            {
                return (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            }
        }

        throw new ArgumentException($"No {tag} table.", nameof(tag));
    }

    // ---------------------------------------------------------------- errors

    [Fact]
    public void Single_font_with_a_face_index_throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Load("PdfLibTest-Regular.ttf", 1));

    [Fact]
    public void Data_that_is_not_a_font_throws()
    {
        byte[] png = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "pngsuite", "basn0g08.png"));
        Assert.Throws<FormatException>(() => TrueTypeFont.Parse(png));
    }

    [Fact]
    public void Truncated_font_throws()
    {
        byte[] font = File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTest-Regular.ttf"));
        Assert.Throws<FormatException>(() => TrueTypeFont.Parse(font[..300]));
        Assert.Throws<FormatException>(() => TrueTypeFont.Parse(font[..10]));
    }

    [Fact]
    public void A_cff2_font_is_refused_by_name()
    {
        byte[] font = File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTestCff-Regular.otf"));
        int tag = font.AsSpan().IndexOf("CFF "u8);
        font[tag + 3] = (byte)'2';

        var error = Assert.Throws<NotSupportedException>(() => TrueTypeFont.Parse(font));
        Assert.Contains("CFF2", error.Message);
    }

    [Fact]
    public void A_cff_table_whose_glyph_count_differs_from_maxp_throws()
    {
        byte[] font = File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTestCff-Regular.otf"));
        font[TableOffset(font, "maxp") + 5] = 5; // numGlyphs 6 → 5, and as many widths in hmtx; CFF has 6 charstrings
        font[TableOffset(font, "hhea") + 35] = 5;

        var error = Assert.Throws<FormatException>(() => TrueTypeFont.Parse(font));
        Assert.Contains("CFF", error.Message);
    }

    [Fact]
    public void A_font_with_neither_glyf_nor_cff_throws()
    {
        byte[] font = File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTestCff-Regular.otf"));
        font[font.AsSpan().IndexOf("CFF "u8)] = (byte)'X';

        var error = Assert.Throws<FormatException>(() => TrueTypeFont.Parse(font));
        Assert.Contains("glyf or CFF", error.Message);
    }

    [Fact]
    public void Missing_required_table_throws_and_names_it()
    {
        byte[] font = File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTest-Regular.ttf"));
        int tag = font.AsSpan().IndexOf("glyf"u8);
        font[tag + 3] = (byte)'X';

        var error = Assert.Throws<FormatException>(() => TrueTypeFont.Parse(font));
        Assert.Contains("glyf", error.Message);
    }
}
