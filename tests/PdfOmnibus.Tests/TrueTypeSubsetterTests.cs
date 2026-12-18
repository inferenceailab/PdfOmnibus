using System.Buffers.Binary;
using System.Text;
using PdfOmnibus.Fonts.TrueType;

namespace PdfOmnibus.Tests;

/// <summary>TrueType subsetting: only the glyphs a document uses, glyph IDs kept (OpenType spec; ISO 32000-1, 9.9).</summary>
public class TrueTypeSubsetterTests
{
    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");

    private static TrueTypeFont Load(string file) => TrueTypeFont.Parse(File.ReadAllBytes(Path.Combine(Fonts, file)));

    private static readonly TrueTypeFont TestFont = Load("PdfLibTest-Regular.ttf");

    private static readonly TrueTypeFont Noto = Load("noto/NotoSans-Regular.ttf");

    private static TrueTypeFont Subset(TrueTypeFont font, params int[] glyphs) =>
        TrueTypeFont.Parse(TrueTypeSubsetter.Subset(font, glyphs));

    // The subset pads each kept glyph with zeros to a 4-byte boundary, as fontTools does for long loca.
    private static void AssertSameGlyph(ReadOnlySpan<byte> original, ReadOnlySpan<byte> subset)
    {
        Assert.Equal((original.Length + 3) & ~3, subset.Length);
        Assert.True(subset[..original.Length].SequenceEqual(original), "glyph bytes differ");
        Assert.False(subset[original.Length..].ContainsAnyExcept((byte)0), "padding is not zero");
    }

    // The table directory: tag -> (checksum, offset, length).
    private static Dictionary<string, (uint Checksum, int Offset, int Length)> Directory(byte[] font)
    {
        var tables = new Dictionary<string, (uint, int, int)>();
        for (int i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4)); i++)
        {
            ReadOnlySpan<byte> record = font.AsSpan(12 + (i * 16), 16);
            tables[Encoding.ASCII.GetString(record[..4])] = (BinaryPrimitives.ReadUInt32BigEndian(record[4..]),
                (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]), (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]));
        }

        return tables;
    }

    // ---------------------------------------------------------------- glyphs

    [Fact]
    public void Kept_glyphs_keep_their_bytes_and_ids_and_the_rest_are_emptied()
    {
        TrueTypeFont subset = Subset(TestFont, TestFont.GetGlyphId('A'));

        Assert.Equal(3, subset.GlyphCount); // cut to the highest glyph kept: A is glyph 2
        AssertSameGlyph(TestFont.GetGlyphData(2), subset.GetGlyphData(2));
        AssertSameGlyph(TestFont.GetGlyphData(0), subset.GetGlyphData(0)); // .notdef is always kept
        Assert.Equal(2, subset.GetGlyphId('A'));
    }

    [Fact]
    public void Composite_glyph_brings_its_components()
    {
        Assert.Equal([0, 2, 5, 6], TrueTypeSubsetter.Closure(TestFont, [6])); // Aacute = A + acute

        TrueTypeFont subset = Subset(TestFont, 6);
        Assert.Equal(7, subset.GlyphCount);
        foreach (int g in new[] { 0, 2, 5, 6 })
        {
            AssertSameGlyph(TestFont.GetGlyphData(g), subset.GetGlyphData(g));
        }
        Assert.True(subset.GetGlyphData(3).IsEmpty); // B was not used
        Assert.True(subset.GetGlyphData(4).IsEmpty); // a was not used
    }

    [Fact]
    public void Component_flags_of_every_kind_are_followed()
    {
        // Two components: word arguments + one scale, then byte arguments + a 2x2 matrix.
        byte[] composite =
        [
            0xFF, 0xFF, 0, 0, 0, 0, 0, 0, 0, 0,                 // numberOfContours -1, bounding box
            0x00, 0x29, 0x00, 0x07, 0x00, 0x10, 0x00, 0x20, 0x40, 0x00, // flags: WORDS|SCALE|MORE, glyph 7, args, scale
            0x00, 0x80, 0x00, 0x09, 0x05, 0x06, 0x40, 0, 0, 0, 0, 0, 0x40, 0, // flags: TWO_BY_TWO, glyph 9, byte args, matrix
        ];
        Assert.Equal([7, 9], TrueTypeSubsetter.Components(composite));
        Assert.Empty(TrueTypeSubsetter.Components(TestFont.GetGlyphData(2))); // simple glyph
        Assert.Empty(TrueTypeSubsetter.Components([]));                       // empty glyph
    }

    [Fact]
    public void Metrics_are_kept_for_every_glyph()
    {
        TrueTypeFont subset = Subset(TestFont, 6);
        for (int g = 0; g < subset.GlyphCount; g++)
        {
            Assert.Equal(TestFont.GetAdvanceWidth(g), subset.GetAdvanceWidth(g));
            Assert.Equal(TestFont.GetLeftSideBearing(g), subset.GetLeftSideBearing(g));
        }
    }

    // ---------------------------------------------------------------- cmap

    [Fact]
    public void Cmap_keeps_only_characters_whose_glyphs_are_kept()
    {
        TrueTypeFont subset = Subset(TestFont, 6);
        Assert.Equal(new Dictionary<int, int> { ['A'] = 2, [0xB4] = 5, [0xC1] = 6 }, subset.CharacterToGlyph);
    }

    [Fact]
    public void Characters_outside_the_bmp_stay_mapped()
    {
        byte[] font = TrueTypeSubsetter.Subset(TestFont, [7]);
        Assert.Equal(7, TrueTypeFont.Parse(font).GetGlyphId(0x1F600));
        Assert.Contains("format 12", DescribeCmap(font));
    }

    private static string DescribeCmap(byte[] font)
    {
        var (_, offset, _) = Directory(font)["cmap"];
        int count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(offset + 2));
        return string.Join(", ", Enumerable.Range(0, count).Select(i =>
        {
            ReadOnlySpan<byte> record = font.AsSpan(offset + 4 + (i * 8), 8);
            int format = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(offset + (int)BinaryPrimitives.ReadUInt32BigEndian(record[4..])));
            return $"({BinaryPrimitives.ReadUInt16BigEndian(record)},{BinaryPrimitives.ReadUInt16BigEndian(record[2..])}) format {format}";
        }));
    }

    // ---------------------------------------------------------------- tables and checksums

    [Fact]
    public void A_font_whose_glyphs_draw_nothing_has_no_outlines_and_no_hinting()
    {
        int space = Noto.GetGlyphId(' ');
        byte[] font = TrueTypeSubsetter.Subset(Noto, [space]);
        TrueTypeFont subset = TrueTypeFont.Parse(font);

        Assert.True(subset.GetGlyphData(0).IsEmpty); // .notdef, which nothing shows
        Assert.Equal(Noto.GetAdvanceWidth(space), subset.GetAdvanceWidth(space));
        Assert.Empty(subset.TableTags.Intersect(["cvt ", "fpgm", "prep", "gasp"]));
        Assert.True(font.Length < TrueTypeSubsetter.Subset(Noto, [Noto.GetGlyphId('A')]).Length / 2);

        // .notdef itself asked for is drawn, so it stays as it is, hinting and all.
        Assert.False(Subset(Noto, 0, space).GetGlyphData(0).IsEmpty);
    }

    [Fact]
    public void Hinting_tables_are_copied_and_layout_tables_dropped()
    {
        byte[] font = TrueTypeSubsetter.Subset(Noto, [Noto.GetGlyphId('A')]);
        TrueTypeFont subset = TrueTypeFont.Parse(font);

        Assert.Equal(["OS/2", "cmap", "cvt ", "fpgm", "gasp", "glyf", "head", "hhea", "hmtx", "loca", "maxp", "name", "post", "prep"],
            subset.TableTags.Order(StringComparer.Ordinal));
        Assert.All(new[] { "cvt ", "fpgm", "prep", "OS/2", "name", "gasp" },
            tag => Assert.Equal(Noto.GetTable(tag).ToArray(), subset.GetTable(tag).ToArray()));
    }

    [Fact]
    public void Checksums_and_the_head_adjustment_are_correct()
    {
        byte[] font = TrueTypeSubsetter.Subset(Noto, [.. "Hello".Select(c => Noto.GetGlyphId(c))]);

        foreach (var (tag, (checksum, offset, length)) in Directory(font))
        {
            byte[] table = font.AsSpan(offset, length).ToArray();
            if (tag == "head")
            {
                table.AsSpan(8, 4).Clear(); // the head checksum is computed with checkSumAdjustment = 0
            }

            Assert.Equal(TrueTypeSubsetter.Checksum(table), checksum);
        }

        Assert.Equal(0xB1B0AFBA, TrueTypeSubsetter.Checksum(font));
    }

    [Fact]
    public void Head_uses_long_loca_and_post_is_version_3()
    {
        TrueTypeFont subset = Subset(TestFont, 2);
        Assert.Equal(1, BinaryPrimitives.ReadInt16BigEndian(subset.GetTable("head")[50..]));
        Assert.Equal(0x00030000u, BinaryPrimitives.ReadUInt32BigEndian(subset.GetTable("post")));
        Assert.Equal(32, subset.GetTable("post").Length);
    }

    // ---------------------------------------------------------------- a real font

    [Fact]
    public void Noto_subset_is_small_and_keeps_every_used_glyph()
    {
        const string Text = "Hello, Ωμέγα! Привет 2026 €";
        int[] glyphs = [.. Text.Select(c => Noto.GetGlyphId(c))];
        byte[] font = TrueTypeSubsetter.Subset(Noto, glyphs);
        TrueTypeFont subset = TrueTypeFont.Parse(font);

        Assert.True(font.Length < Noto.GetTable("glyf").Length / 10, $"subset is {font.Length} bytes");
        foreach (char c in Text)
        {
            int glyph = Noto.GetGlyphId(c);
            Assert.Equal(glyph, subset.GetGlyphId(c));
            AssertSameGlyph(Noto.GetGlyphData(glyph), subset.GetGlyphData(glyph));
            Assert.Equal(Noto.GetAdvanceWidth(glyph), subset.GetAdvanceWidth(glyph));
        }
        Assert.Equal(("Noto Sans", "NotoSans-Regular"), (subset.FamilyName, subset.PostScriptName));
    }

    [Fact]
    public void Glyph_outside_the_font_throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => TrueTypeSubsetter.Subset(TestFont, [8]));

    /// <summary>Writes subsets next to the test binaries so independent tools (fontTools) can check them.</summary>
    [Fact]
    public void Subsets_are_written_for_external_checks()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "SubsetOutput");
        System.IO.Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "test-Aacute.ttf"), TrueTypeSubsetter.Subset(TestFont, [6, 7]));
        File.WriteAllBytes(Path.Combine(folder, "noto-text.ttf"),
            TrueTypeSubsetter.Subset(Noto, [.. "Hello, Ωμέγα! Привет 2026 €".Select(c => Noto.GetGlyphId(c))]));
        Assert.True(File.Exists(Path.Combine(folder, "test-Aacute.ttf")));
        Assert.True(File.Exists(Path.Combine(folder, "noto-text.ttf")));
    }
}
