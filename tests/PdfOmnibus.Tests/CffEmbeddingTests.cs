using System.IO.Compression;
using PdfOmnibus.Fonts;
using PdfOmnibus.Fonts.TrueType;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// .otf fonts embedded as CIDFontType0 with a CFF subset: the subset's structure, read back with PdfOmnibus's own
/// CFF reader, and the PDF objects around it. tools/validate/validate.py checks the same subsets with fontTools.
/// ISO 32000-1, 9.7.4, 9.9; Adobe TN #5176 and #5177.
/// </summary>
public class CffEmbeddingTests
{
    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");

    private static TrueTypeFont Load(string file) => TrueTypeFont.Parse(File.ReadAllBytes(Path.Combine(Fonts, file)));

    // Glyphs of the test fonts: 0 .notdef, 1 space, 2 A, 3 B (calls local subroutine 0), 4 a (calls global subroutine 0), 5 smile.
    private static CffTable Subset(string file, params int[] glyphs) => CffTable.Parse(CffSubsetter.Subset(Load(file), glyphs));

    private static readonly byte[] Return = [11];

    // ---------------------------------------------------------------- the subset

    [Fact]
    public void Subset_holds_the_glyphs_used_and_maps_each_to_its_glyph_id_as_cid()
    {
        TrueTypeFont font = Load("PdfLibTestCff-Regular.otf");
        CffTable subset = Subset("PdfLibTestCff-Regular.otf", 2, 5);

        Assert.True(subset.IsCidKeyed);
        Assert.Equal([0, 2, 5], subset.GlyphNames); // CIDs: the glyph IDs in the font file
        Assert.Equal(3, subset.CharStrings.Count);
        Assert.Equal(font.GetGlyphData(2).ToArray(), subset.CharStrings.Item(subset.Data, 1).ToArray());
        Assert.Equal(font.GetGlyphData(5).ToArray(), subset.CharStrings.Item(subset.Data, 2).ToArray());
        Assert.Equal(6.0, CffTable.Find(subset.TopDict, 1234)!.Numbers[0]); // CIDCount: up to the last CID
    }

    [Fact]
    public void Subset_has_the_identity_ros()
    {
        CffTable subset = Subset("PdfLibTestCff-Regular.otf", 2);
        IReadOnlyList<double> ros = CffTable.Find(subset.TopDict, CffTable.RosOp)!.Numbers;
        string String(double sid) => System.Text.Encoding.ASCII.GetString(subset.Strings.Item(subset.Data, (int)sid - 391));

        Assert.Equal(CffTable.RosOp, subset.TopDict[0].Operator); // ROS comes first
        Assert.Equal(("Adobe", "Identity", 0.0), (String(ros[0]), String(ros[1]), ros[2]));
    }

    [Fact]
    public void Subroutines_keep_their_numbers_and_only_those_called_keep_their_code()
    {
        CffTable original = Load("PdfLibTestCff-Regular.otf").Cff!;
        CffTable withB = Subset("PdfLibTestCff-Regular.otf", 3);  // B calls local subroutine 0
        CffTable withA = Subset("PdfLibTestCff-Regular.otf", 2);  // A calls none
        CffTable withLowerA = Subset("PdfLibTestCff-Regular.otf", 4);  // a calls global subroutine 0

        Assert.Equal(original.FontDicts[0].Subrs!.Value.Item(original.Data, 0).ToArray(), withB.FontDicts[0].Subrs!.Value.Item(withB.Data, 0).ToArray());
        Assert.Equal(Return, withB.GlobalSubrs.Item(withB.Data, 0).ToArray()); // a calls the global one; a isn't used
        Assert.Equal(Return, withA.FontDicts[0].Subrs!.Value.Item(withA.Data, 0).ToArray());
        Assert.Equal(original.GlobalSubrs.Item(original.Data, 0).ToArray(), withLowerA.GlobalSubrs.Item(withLowerA.Data, 0).ToArray());
    }

    [Fact]
    public void Name_keyed_font_gets_one_font_dict_with_its_private_dict()
    {
        CffTable original = Load("PdfLibTestCff-Regular.otf").Cff!;
        CffTable subset = Subset("PdfLibTestCff-Regular.otf", 3);

        CffFontDict fd = Assert.Single(subset.FontDicts);
        Assert.Equal(original.FontDicts[0].Private.Where(e => e.Operator != CffTable.SubrsOp).Select(e => e.Bytes),
            fd.Private.Where(e => e.Operator != CffTable.SubrsOp).Select(e => e.Bytes));
        Assert.All(subset.FontDictOfGlyph, f => Assert.Equal(0, f));
    }

    [Fact]
    public void Cid_keyed_font_keeps_its_font_dicts_and_which_glyph_uses_which()
    {
        CffTable subset = Subset("PdfLibTestCid-Regular.otf", 2, 3, 4);

        Assert.Equal([0, 2, 3, 4], subset.GlyphNames); // the glyph IDs, not the font's own CIDs (34, 35, 66)
        Assert.Equal(2, subset.FontDicts.Count);
        Assert.Equal([0, 0, 1, 1], subset.FontDictOfGlyph);
        Assert.NotEqual(Return, subset.FontDicts[1].Subrs!.Value.Item(subset.Data, 0).ToArray()); // B's local subroutine
    }

    [Fact]
    public void Font_matrix_moves_from_the_top_dict_into_the_font_dict()
    {
        CffTable subset = Subset("PdfLibTestCff-Em2048.otf", 2);

        Assert.Null(subset.FontMatrix);
        Assert.Equal([1 / 2048.0, 0, 0, 1 / 2048.0, 0, 0], CffTable.Find(subset.FontDicts[0].Dict, CffTable.FontMatrixOp)!.Numbers);
        Assert.Null(CffTable.Find(Subset("PdfLibTestCff-Regular.otf", 2).FontDicts[0].Dict, CffTable.FontMatrixOp)); // the default: none
    }

    [Fact]
    public void Unused_original_dict_entries_are_left_out()
    {
        CffTable subset = Subset("PdfLibTestCff-Regular.otf", 2);
        Assert.DoesNotContain(subset.TopDict, e => e.Operator is 13 or 14 or CffTable.EncodingOp or CffTable.PrivateOp);
    }

    [Fact]
    public void Glyph_outside_the_font_throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CffSubsetter.Subset(Load("PdfLibTestCff-Regular.otf"), [6]));

    // ---------------------------------------------------------------- following charstrings

    [Fact]
    public void Calls_are_found_through_the_bias()
    {
        CffCharStrings.Use use = CffCharStrings.Find(Load("PdfLibTestCff-Regular.otf").Cff!, [3, 4])!;
        Assert.Equal([true], use.Global);
        Assert.Equal([true], use.Local[0]);
        Assert.False(use.Seac);
    }

    [Theory]
    [InlineData(107, 1239)]
    [InlineData(1131, 1240)]
    [InlineData(1131, 33899)]
    [InlineData(32768, 33900)]
    public void Bias_depends_on_the_number_of_subroutines(int bias, int count) => Assert.Equal(bias, CffCharStrings.Bias(count));

    [Theory]
    [InlineData(new byte[] { 139, 12, 10, 14 }, "arithmetic: add")]
    [InlineData(new byte[] { 139 + 50, 10, 14 }, "a subroutine that doesn't exist")]
    [InlineData(new byte[] { 10, 14 }, "callsubr with nothing on the stack")]
    [InlineData(new byte[] { 2, 14 }, "a reserved operator")]
    public void Charstrings_that_cant_be_followed_keep_every_subroutine(byte[] program, string why)
    {
        Assert.Null(CffCharStrings.Find(CffWithCharString(program), [5]));
        Assert.NotNull(why);
    }

    [Fact]
    public void Hint_masks_are_skipped_by_the_number_of_stems()
    {
        // Three stems (6 numbers, hstemhm), then hintmask with one byte, which here is 10: it must not be read as callsubr.
        byte[] program = [139, 139, 139, 139, 139, 139, 18, 19, 10, 139 - 107, 10, 14];
        CffCharStrings.Use use = CffCharStrings.Find(CffWithCharString(program), [5])!;
        Assert.Equal([true], use.Local[0]);
    }

    [Fact]
    public void Seac_is_reported()
    {
        CffCharStrings.Use use = CffCharStrings.Find(CffWithCharString([139, 139, 139, 139, 14]), [5])!;
        Assert.True(use.Seac);
    }

    // The test font's CFF with the program in place of glyph 5's (smile), padded after its endchar to the same length.
    private static CffTable CffWithCharString(byte[] program)
    {
        CffTable cff = Load("PdfLibTestCff-Regular.otf").Cff!;
        byte[] table = cff.Data.ToArray();
        int start = cff.CharStrings.Offsets[5], end = cff.CharStrings.Offsets[6];
        Assert.True(program.Length <= end - start, "the test program must fit where smile's charstring is");
        Array.Clear(table, start, end - start);
        program.CopyTo(table, start);
        return CffTable.Parse(table);
    }

    // ---------------------------------------------------------------- the PDF objects

    private static (PdfDocument Document, PdfDictionary CidFont, PdfDictionary Descriptor, byte[] Saved) Draw(string file, string text)
    {
        var document = new PdfDocument();
        PdfFont font = document.EmbedFont(File.ReadAllBytes(Path.Combine(Fonts, file)));
        document.AddPage().Content.BeginText().SetFont(font, 12).ShowText(text).EndText();
        using var output = new MemoryStream();
        document.Save(output);
        PdfObject Resolve(PdfObject? reference) => document.Objects.Entries.Single(entry => entry.Reference == (PdfReference)reference!).Value;
        var type0 = (PdfDictionary)Resolve(font.Reference);
        var cidFont = (PdfDictionary)Resolve(((PdfArray)type0["DescendantFonts"]!)[0]);
        return (document, cidFont, (PdfDictionary)Resolve(cidFont["FontDescriptor"]), output.ToArray());
    }

    [Fact]
    public void Cff_font_is_a_cidfonttype0_with_a_cidfonttype0c_font_file()
    {
        var (document, cidFont, descriptor, _) = Draw("PdfLibTestCff-Regular.otf", "AB");

        Assert.Equal("/CIDFontType0", cidFont["Subtype"]!.ToString());
        Assert.Null(cidFont["CIDToGIDMap"]); // only CIDFontType2 has one
        Assert.Null(descriptor["FontFile2"]);
        var fontFile = (PdfStream)document.Objects.Entries.Single(entry => entry.Reference == (PdfReference)descriptor["FontFile3"]!).Value;
        Assert.Equal("/CIDFontType0C", fontFile.Dictionary["Subtype"]!.ToString());
        Assert.Null(fontFile.Dictionary["Length1"]);

        using var zlib = new ZLibStream(new MemoryStream(fontFile.Data), CompressionMode.Decompress);
        using var program = new MemoryStream();
        zlib.CopyTo(program);
        Assert.Equal([0, 2, 3], CffTable.Parse(program.ToArray()).GlyphNames);
    }

    [Fact]
    public void Widths_and_codes_are_glyph_ids_as_for_truetype_fonts()
    {
        Assert.Equal("[2 [600 550]]", Draw("PdfLibTestCff-Regular.otf", "AB").CidFont["W"]!.ToString());
        Assert.Equal("[3 [550 500]]", Draw("PdfLibTestCid-Regular.otf", "Ba").CidFont["W"]!.ToString());
        Assert.Equal("[2 [600.09766]]", Draw("PdfLibTestCff-Em2048.otf", "A").CidFont["W"]!.ToString()); // 1229 · 1000 / 2048
    }

    [Theory]
    [InlineData("PdfLibTestCff-Regular.otf")]
    [InlineData("PdfLibTestCid-Regular.otf")]
    public void Text_reads_back(string file)
    {
        byte[] saved = Draw(file, "AB aBA \U0001F600").Saved;
        Assert.Equal("AB aBA \U0001F600", PdfDocument.Open(saved).Pages[0].ExtractText().Trim());
    }
}
