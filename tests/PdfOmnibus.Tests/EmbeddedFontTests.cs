using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Fonts.TrueType;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// Embedded TrueType fonts: Type0 / CIDFontType2 with Identity-H, ToUnicode,
/// and showing text with them. ISO 32000-1, 9.7, 9.8, 9.9, 9.10.3, 9.4.3.
/// </summary>
public class EmbeddedFontTests
{
    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");

    private static byte[] FontBytes(string file) => File.ReadAllBytes(Path.Combine(Fonts, file));

    private static string Text(ContentBuilder content) => Encoding.ASCII.GetString(content.ToArray());

    private static PdfObject Resolve(PdfDocument document, PdfObject? reference) =>
        document.Objects.Entries.Single(entry => entry.Reference == (PdfReference)reference!).Value;

    private static byte[] Inflate(byte[] data)
    {
        using var zlib = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>Draws text with an embedded font, saves, and returns the font's objects.</summary>
    private static FontObjects Draw(string text, string file = "PdfLibTest-Regular.ttf", bool compress = true, int face = 0)
    {
        var document = new PdfDocument { CompressContent = compress };
        PdfFont font = document.EmbedFont(FontBytes(file), face);
        PdfPage page = document.AddPage();
        page.Content.BeginText().SetFont(font, 12).ShowText(text).EndText();
        string pdf = PdfAssert.SaveAndCheck(document);
        return new FontObjects(document, page, font, pdf);
    }

    private sealed record FontObjects(PdfDocument Document, PdfPage Page, PdfFont Font, string Pdf)
    {
        public PdfDictionary Type0 => (PdfDictionary)Resolve(Document, Font.Reference);

        public PdfDictionary CidFont => (PdfDictionary)Resolve(Document, ((PdfArray)Type0["DescendantFonts"]!)[0]);

        public PdfDictionary Descriptor => (PdfDictionary)Resolve(Document, CidFont["FontDescriptor"]);

        public PdfStream FontFile => (PdfStream)Resolve(Document, Descriptor["FontFile2"]);

        public PdfStream ToUnicode => (PdfStream)Resolve(Document, Type0["ToUnicode"]);

        public string ToUnicodeText => Encoding.ASCII.GetString(
            ToUnicode.Dictionary["Filter"] is null ? ToUnicode.Data : Inflate(ToUnicode.Data));
    }

    // Returns a copy of a font with its OS/2 fsType (embedding permissions) set.
    private static byte[] WithFsType(byte[] font, ushort fsType)
    {
        byte[] copy = [.. font];
        for (int i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(copy.AsSpan(4)); i++)
        {
            if (copy.AsSpan(12 + (i * 16), 4).SequenceEqual("OS/2"u8))
            {
                int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(copy.AsSpan(12 + (i * 16) + 8));
                BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(offset + 8), fsType);
            }
        }

        return copy;
    }

    // ---------------------------------------------------------------- embedding

    [Fact]
    public void Embedding_reads_the_font_and_reuses_it_for_the_same_data()
    {
        var document = new PdfDocument();
        byte[] data = FontBytes("PdfLibTest-Regular.ttf");
        PdfFont font = document.EmbedFont(data);

        Assert.Equal(("PdfLibTest-Regular", "PdfLib Test", "Regular"), (font.FontName, font.FamilyName, font.SubfamilyName));
        Assert.Same(font, document.EmbedFont(data));
        Assert.NotSame(font, document.EmbedFont(FontBytes("PdfLibTest-Regular.ttf"))); // different array: a new font
    }

    [Fact]
    public void Resolver_overload_embeds_the_registered_font_or_explains_what_is_missing()
    {
        var registry = new FontRegistry().AddFile("PdfLib Test", FontStyle.Bold, Path.Combine(Fonts, "PdfLibTest-Bold.ttf"));
        var document = new PdfDocument();

        Assert.Equal("PdfLibTest-Bold", document.EmbedFont(registry, "PdfLib Test", FontStyle.Bold).FontName);
        var error = Assert.Throws<InvalidOperationException>(() => document.EmbedFont(registry, "PdfLib Test"));
        Assert.Contains("PdfLib Test Regular", error.Message);
    }

    [Fact]
    public void Type0_font_uses_identity_h_and_a_cidfonttype2()
    {
        FontObjects font = Draw("AB");

        Assert.Equal("/Type0", font.Type0["Subtype"]!.ToString());
        Assert.Equal("/Identity-H", font.Type0["Encoding"]!.ToString());
        Assert.Equal("/CIDFontType2", font.CidFont["Subtype"]!.ToString());
        Assert.Equal("<< /Registry (Adobe) /Ordering (Identity) /Supplement 0 >>", font.CidFont["CIDSystemInfo"]!.ToString());
        Assert.Equal("/Identity", font.CidFont["CIDToGIDMap"]!.ToString());
    }

    [Fact]
    public void Subset_name_has_a_six_letter_tag_everywhere()
    {
        FontObjects font = Draw("AB");
        string name = font.Type0["BaseFont"]!.ToString();

        Assert.Matches(new Regex(@"^/[A-Z]{6}\+PdfLibTest-Regular$"), name);
        Assert.Equal(name, font.CidFont["BaseFont"]!.ToString());
        Assert.Equal(name, font.Descriptor["FontName"]!.ToString());
    }

    [Fact]
    public void Subset_tag_is_stable_for_the_same_glyphs_and_changes_with_them()
    {
        Assert.Equal(Draw("AB").Type0["BaseFont"]!.ToString(), Draw("BA").Type0["BaseFont"]!.ToString());
        Assert.NotEqual(Draw("AB").Type0["BaseFont"]!.ToString(), Draw("Aa").Type0["BaseFont"]!.ToString());
    }

    [Fact]
    public void Widths_list_the_used_glyphs_in_runs()
    {
        Assert.Equal("[2 [600 550]]", Draw("AB").CidFont["W"]!.ToString());          // glyphs 2 and 3: one run
        Assert.Equal("[2 [600] 6 [600]]", Draw("A\xC1").CidFont["W"]!.ToString());   // glyphs 2 and 6: two runs
    }

    [Fact]
    public void Widths_and_metrics_are_scaled_to_1000_units_per_em()
    {
        FontObjects font = Draw("A", "PdfLibTest-Em2048.ttf");

        Assert.Equal("[2 [292.96875]]", font.CidFont["W"]!.ToString()); // 600 · 1000 / 2048
        Assert.Equal("390.625", font.Descriptor["Ascent"]!.ToString());  // 800 · 1000 / 2048
    }

    [Fact]
    public void Descriptor_carries_flags_and_metrics()
    {
        PdfDictionary descriptor = Draw("A").Descriptor;

        Assert.Equal("4", descriptor["Flags"]!.ToString()); // symbolic
        Assert.Equal("[0 0 800 800]", descriptor["FontBBox"]!.ToString()); // head bbox: the smile glyph is 800 x 800
        Assert.Equal(("0", "800", "-200", "700", "500", "95"), (descriptor["ItalicAngle"]!.ToString(), descriptor["Ascent"]!.ToString(),
            descriptor["Descent"]!.ToString(), descriptor["CapHeight"]!.ToString(), descriptor["XHeight"]!.ToString(), descriptor["StemV"]!.ToString()));
    }

    [Fact]
    public void Font_file_is_the_compressed_subset_with_its_length()
    {
        FontObjects font = Draw("AB");
        byte[] program = Inflate(font.FontFile.Data);
        TrueTypeFont subset = TrueTypeFont.Parse(program);

        Assert.Equal(program.Length.ToString(), font.FontFile.Dictionary["Length1"]!.ToString());
        Assert.Equal(4, subset.GlyphCount); // up to B, glyph 3
        Assert.False(subset.GetGlyphData(2).IsEmpty);
        Assert.False(subset.GetGlyphData(3).IsEmpty);
        Assert.True(subset.GetGlyphData(1).IsEmpty); // space wasn't used
    }

    [Fact]
    public void Collection_face_is_embedded_as_a_single_font()
    {
        FontObjects font = Draw("A", "PdfLibTest.ttc", face: 1);
        byte[] program = Inflate(font.FontFile.Data);

        Assert.False(program.AsSpan().StartsWith("ttcf"u8));
        Assert.Equal("PdfLibTest-Bold", TrueTypeFont.Parse(program).PostScriptName);
        Assert.Equal("[2 [650]]", font.CidFont["W"]!.ToString()); // the bold widths
    }

    [Fact]
    public void Font_that_forbids_embedding_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            new PdfDocument().EmbedFont(WithFsType(FontBytes("PdfLibTest-Regular.ttf"), 0x0002)));
        Assert.Contains("forbids embedding", error.Message);
        Assert.Throws<InvalidOperationException>(() => new PdfDocument().EmbedFont(WithFsType(FontBytes("PdfLibTest-Regular.ttf"), 0x0200)));
    }

    [Fact]
    public void Font_that_forbids_subsetting_is_embedded_whole_without_a_tag()
    {
        var document = new PdfDocument();
        PdfFont font = document.EmbedFont(WithFsType(FontBytes("PdfLibTest-Regular.ttf"), 0x0100));
        document.AddPage().Content.BeginText().SetFont(font, 12).ShowText("A").EndText();
        PdfAssert.SaveAndCheck(document);
        var objects = new FontObjects(document, document.Pages[0], font, "");

        Assert.Equal("/PdfLibTest-Regular", objects.Type0["BaseFont"]!.ToString());
        Assert.Equal(8, TrueTypeFont.Parse(Inflate(objects.FontFile.Data)).GlyphCount);
    }

    // ---------------------------------------------------------------- ToUnicode

    [Fact]
    public void Consecutive_glyphs_and_characters_become_a_range()
    {
        string cmap = Draw("AB", compress: false).ToUnicodeText;
        Assert.Contains("1 beginbfrange\n<0002> <0003> <0041>\nendbfrange", cmap);
    }

    [Fact]
    public void Other_glyphs_become_single_entries()
    {
        string cmap = Draw("A\xC1", compress: false).ToUnicodeText;
        Assert.Contains("2 beginbfchar\n<0002> <0041>\n<0006> <00C1>\nendbfchar", cmap);
    }

    [Fact]
    public void Characters_outside_the_bmp_map_to_surrogate_pairs()
    {
        string cmap = Draw(char.ConvertFromUtf32(0x1F600), compress: false).ToUnicodeText;
        Assert.Contains("<0007> <D83DDE00>", cmap);
    }

    [Fact]
    public void Cmap_has_the_standard_header_and_footer()
    {
        string cmap = Draw("A", compress: false).ToUnicodeText;
        Assert.StartsWith("/CIDInit /ProcSet findresource begin\n", cmap);
        Assert.Contains("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def", cmap);
        Assert.Contains("1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange", cmap);
        Assert.EndsWith("CMapName currentdict /CMap defineresource pop\nend\nend\n", cmap);
    }

    [Fact]
    public void Blocks_hold_at_most_100_entries()
    {
        // 112 characters, every other one of Latin Extended-A and Cyrillic: no two in a row, so each
        // needs its own bfchar entry, more than one block holds.
        string text = new([.. Enumerable.Range(0x100, 0x80).Concat(Enumerable.Range(0x400, 0x60)).Where(c => c % 2 == 0).Select(c => (char)c)]);
        string cmap = Draw(text, "noto/NotoSans-Regular.ttf", compress: false).ToUnicodeText;

        int[] counts = [.. Regex.Matches(cmap, @"(\d+) beginbfchar").Select(m => int.Parse(m.Groups[1].Value))];
        Assert.Equal([100, 12], counts);
        Assert.Equal(text.Length, counts.Sum());
    }

    [Fact]
    public void ToUnicode_follows_the_document_compression_setting()
    {
        Assert.Null(Draw("A", compress: false).ToUnicode.Dictionary["Filter"]);
        Assert.Equal("/FlateDecode", Draw("A", compress: true).ToUnicode.Dictionary["Filter"]!.ToString());
    }

    // ---------------------------------------------------------------- showing text

    [Fact]
    public void Text_is_written_as_two_byte_glyph_ids_in_hex()
    {
        var document = new PdfDocument();
        PdfFont font = document.EmbedFont(FontBytes("PdfLibTest-Regular.ttf"));
        ContentBuilder content = document.AddPage().Content
            .BeginText().SetFont(font, 12).SetLeading(14)
            .ShowText("AB").NextLineAndShowText("a").NextLineAndShowText("A", 1, 2)
            .EndText();

        Assert.Equal("BT\n/F1 12 Tf\n14 TL\n<00020003> Tj\n<0004> '\n1 2 <0002> \"\nET\n", Text(content));
    }

    [Fact]
    public void Missing_character_throws_and_writes_nothing()
    {
        var document = new PdfDocument();
        PdfFont font = document.EmbedFont(FontBytes("PdfLibTest-Regular.ttf"));
        ContentBuilder content = document.AddPage().Content.BeginText().SetFont(font, 12);

        var error = Assert.Throws<ArgumentException>(() => content.NextLineAndShowText("AZ", 1, 1));
        Assert.Contains("PdfLibTest-Regular has no glyph for 'Z' (U+005A) at index 1", error.Message);
        Assert.Equal("BT\n/F1 12 Tf\nET\n", Text(content.EndText())); // no operands or partial text written
        Assert.False(font.CanShow("AZ"));
    }

    [Fact]
    public void Surrogate_pairs_show_one_glyph()
    {
        var document = new PdfDocument();
        PdfFont font = document.EmbedFont(FontBytes("PdfLibTest-Regular.ttf"));
        ContentBuilder content = document.AddPage().Content.BeginText().SetFont(font, 12).ShowText(char.ConvertFromUtf32(0x1F600)).EndText();

        Assert.Contains("<0007> Tj", Text(content));
    }

    [Fact]
    public void Restoring_the_state_brings_back_the_standard_font_encoding()
    {
        var document = new PdfDocument();
        PdfFont font = document.EmbedFont(FontBytes("PdfLibTest-Regular.ttf"));
        ContentBuilder content = document.AddPage().Content
            .SetFont(StandardFont.Helvetica, 10)
            .SaveState().SetFont(font, 12).RestoreState()
            .BeginText().ShowText("Z").EndText();

        Assert.EndsWith("BT\n(Z) Tj\nET\n", Text(content));
    }

    [Fact]
    public void Page_resources_point_to_the_type0_font()
    {
        FontObjects font = Draw("A");
        var fonts = (PdfDictionary)((PdfDictionary)font.Page.Dictionary["Resources"]!)["Font"]!;
        Assert.Equal(font.Font.Reference, fonts["F1"]);
    }

    [Fact]
    public void Fonts_from_another_document_are_refused()
    {
        PdfFont foreign = new PdfDocument().EmbedFont(FontBytes("PdfLibTest-Regular.ttf"));
        var error = Assert.Throws<ArgumentException>(() => new PdfDocument().AddPage().Content.SetFont(foreign, 12));
        Assert.Contains("another document", error.Message);
    }

    [Fact]
    public void Measuring_and_checking_text()
    {
        PdfFont font = new PdfDocument().EmbedFont(FontBytes("PdfLibTest-Em2048.ttf"));
        Assert.Equal((600 + 550) * 10 / 2048.0, font.MeasureText("AB", 10), precision: 10);
        Assert.True(font.CanShow("AB" + char.ConvertFromUtf32(0x1F600)));
        Assert.Throws<ArgumentException>(() => font.MeasureText("Z", 10));
    }

    [Fact]
    public void Mixed_scripts_with_noto_save_as_a_valid_file()
    {
        FontObjects font = Draw("Hello, Καλημέρα, Привет!", "noto/NotoSans-Regular.ttf");
        Assert.Matches(new Regex(@"^/[A-Z]{6}\+NotoSans-Regular$"), font.Type0["BaseFont"]!.ToString());
        Assert.True(font.FontFile.Data.Length < 20_000);
    }

    // ---------------------------------------------------------------- fonts nothing shows

    private static int FontPrograms(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        PdfDocument opened = PdfDocument.Open(stream.ToArray());
        return opened.Objects.Entries.Count(entry => entry.Value is PdfDictionary dictionary && dictionary["Type"] is PdfName { Value: "FontDescriptor" });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_font_that_only_measured_text_isnt_written_until_it_shows_some(bool compressStructure)
    {
        var document = new PdfDocument { CompressStructure = compressStructure };
        PdfFont measured = document.EmbedFont(FontBytes("PdfLibTest-Regular.ttf")), shown = document.EmbedFont(FontBytes("noto/NotoSans-Regular.ttf"));
        Assert.True(measured.MeasureText("AB", 10) > 0);
        PdfPage page = document.AddPage();
        page.Content.BeginText().SetFont(shown, 12).ShowText("A").EndText();

        if (!compressStructure)
        {
            Assert.DoesNotContain("PdfLibTest", PdfAssert.SaveAndCheck(document), StringComparison.Ordinal); // its numbers are free entries
        }

        Assert.Equal(1, FontPrograms(document));

        // The document goes on: the font is there once a page uses it.
        page.Content.BeginText().SetFont(measured, 12).ShowText("A").EndText();
        Assert.Equal(2, FontPrograms(document));
    }
}
