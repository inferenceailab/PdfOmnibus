using System.IO.Compression;
using System.Text;
using PdfOmnibus.Filters;

namespace PdfOmnibus.Tests;

/// <summary>
/// Text extraction cases from the pdf.js corpus where PdfOmnibus's text differed from what pypdf, poppler and MuPDF
/// read, each rebuilt by hand: the writer's mistake, and the text viewers show despite it.
/// </summary>
public class CorpusTextTests
{
    // One page showing content with font /F1.
    private static string Text(string content, string font, params string[] more) => PdfDocument.Open(OpenTests.Pdf(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 100] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            font,
            .. more,
        ])).Pages[0].ExtractText().Trim();

    private const string Helvetica = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>";

    private static string Stream(string dictionary, byte[] data) =>
        $"<< {dictionary} /Length {data.Length} >>\nstream\n{Encoding.Latin1.GetString(data)}\nendstream";

    [Fact]
    public void A_bare_minus_in_a_TJ_array_is_a_zero_adjustment() // bug1953099
    {
        Assert.Equal("extensively", Text("BT /F1 12 Tf 10 50 Td [(e)-4(x)12(t)-(e)-4(n)(s)-(ively)] TJ ET", Helvetica));
    }

    [Fact]
    public void A_ToUnicode_given_as_Identity_H_reads_codes_as_their_own_Unicode() // issue11915, issue12418, bug1650302
    {
        string font = "<< /Type /Font /Subtype /Type0 /BaseFont /Arial /Encoding /Identity-H /ToUnicode /Identity-H /DescendantFonts [6 0 R] >>";
        string descendant = "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Arial /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> >>";

        Assert.Equal("Uvolnění", Text("BT /F1 12 Tf 10 50 Td <00550076006F006C006E011B006E00ED> Tj ET", font, descendant));
    }

    // Deflate data in a zlib wrapper whose Adler-32 checksum is wrong.
    private static byte[] WrongChecksum(byte[] data)
    {
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal))
        {
            zlib.Write(data);
        }

        byte[] bytes = compressed.ToArray();
        bytes[^1] ^= 0xFF;
        return bytes;
    }

    [Theory]
    [InlineData(300)]
    [InlineData(100_000)] // more than one read of the inflater: its last bytes must not be lost either
    public void Flate_data_with_a_wrong_checksum_inflates_whole(int length)
    {
        byte[] data = [.. Enumerable.Range(0, length).Select(i => (byte)(i * 7 % 251))];

        Assert.Equal(data, CompressionFilters.DecodeFlate(WrongChecksum(data)));
    }

    [Fact]
    public void A_ToUnicode_CMap_with_a_wrong_checksum_still_maps() // issue11651
    {
        byte[] cmap = Encoding.Latin1.GetBytes("begincmap\n/CMapName /Adobe-Identity-UC> def\n1 begincodespacerange <0000> <FFFF> endcodespacerange\n"
            + "2 beginbfchar <002B> <0048> <0048> <0069> endbfchar\nendcmap\n");
        string font = "<< /Type /Font /Subtype /Type0 /BaseFont /NotoSans /Encoding /Identity-H /ToUnicode 6 0 R /DescendantFonts [7 0 R] >>";
        string descendant = "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /NotoSans /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> >>";

        Assert.Equal("Hi", Text("BT /F1 12 Tf 10 50 Td <002B0048> Tj ET", font, Stream("/Filter /FlateDecode", WrongChecksum(cmap)), descendant));
    }

    // A Type3 font whose glyphs are named by /Differences.
    private static string Type3(string differences, string baseFont = "") =>
        $"<< /Type /Font /Subtype /Type3 {baseFont} /FontMatrix [0.001 0 0 0.001 0 0] /FontBBox [0 0 1000 1000] /FirstChar 65 /LastChar 66 /Widths [500 500] "
        + $"/Encoding << /Differences [{differences}] >> /CharProcs << >> >>";

    [Fact]
    public void Glyphs_named_a_and_their_code_are_that_code_not_dingbats() // french_diacritics, issue918: TeX's bitmap fonts
    {
        Assert.Equal("AB", Text("BT /F1 12 Tf 10 50 Td (AB) Tj ET", Type3("65 /a65 /a66")));
    }

    [Fact]
    public void In_a_Dingbats_font_the_same_names_are_dingbats()
    {
        Assert.Equal("✔✕", Text("BT /F1 12 Tf 10 50 Td (AB) Tj ET", "<< /Type /Font /Subtype /Type1 /BaseFont /ZapfDingbats /Encoding << /Differences [65 /a20 /a21] >> >>"));
        Assert.Equal("✔", Text("BT /F1 12 Tf 10 50 Td (A) Tj ET", Type3("65 /a20", "/BaseFont /MyDingbats")));
    }

    // A Type1 font with no /Encoding: its embedded program (object 7) sets up its own.
    private const string EmbeddedType1 = "<< /Type /Font /Subtype /Type1 /BaseFont /CMR10 /FirstChar 0 /LastChar 255 /FontDescriptor 6 0 R >>";

    [Fact]
    public void A_Type1_programs_own_encoding_is_its_built_in_one() // issue6231_1, issue6901: TeX's Computer Modern
    {
        byte[] program = Encoding.Latin1.GetBytes("%!PS-AdobeFont-1.0: CMR10\n/FontName /CMR10 def\n/Encoding 256 array\n0 1 255 {1 index exch /.notdef put} for\n"
            + "dup 11 /ff put\ndup 58 /period put\nreadonly def\ncurrentdict end\ncurrentfile eexec\nÙÖÐ");
        string descriptor = "<< /Type /FontDescriptor /FontName /CMR10 /Flags 4 /FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 700 /Descent -200 /CapHeight 700 /StemV 80 /FontFile 7 0 R >>";

        Assert.Equal("ﬀ.", Text("BT /F1 12 Tf 10 50 Td <0B3A> Tj ET", EmbeddedType1, descriptor, Stream($"/Length1 {program.Length - 3} /Length2 3 /Length3 0", program)));
    }

    [Fact]
    public void A_Type1_program_with_StandardEncoding_keeps_it()
    {
        byte[] program = Encoding.Latin1.GetBytes("%!PS-AdobeFont-1.0: Test\n/Encoding StandardEncoding def\ncurrentfile eexec\n");
        string descriptor = "<< /Type /FontDescriptor /FontName /CMR10 /Flags 32 /FontBBox [0 0 1000 1000] /ItalicAngle 0 /Ascent 700 /Descent -200 /CapHeight 700 /StemV 80 /FontFile 7 0 R >>";

        Assert.Equal("A:", Text("BT /F1 12 Tf 10 50 Td (A:) Tj ET", EmbeddedType1, descriptor, Stream($"/Length1 {program.Length} /Length2 0 /Length3 0", program)));
    }
}
