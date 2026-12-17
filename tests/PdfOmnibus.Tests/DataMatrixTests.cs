using System.Text;
using PdfOmnibus.Barcodes;

namespace PdfOmnibus.Tests;

/// <summary>
/// DataMatrix ECC 200 (ISO/IEC 16022:2006). Codewords as pystrich, an independent encoder, gives them;
/// the files written at the end, every symbol size, are decoded back by zxing-cpp.
/// </summary>
public class DataMatrixTests
{
    [Fact]
    public void Digits_go_two_to_a_codeword_with_their_error_correction()
    {
        DataMatrix code = DataMatrix.Encode("123456");

        Assert.Equal((10, 10), (code.Rows, code.Columns));
        Assert.Equal([142, 164, 186, 114, 25, 5, 88, 102], code.Codewords);
    }

    [Fact]
    public void Padding_is_129_then_randomized_by_position()
    {
        // "1" is 50; then 129; then at position 3, 129 + (149 · 3 mod 253) + 1 = 324, less 254: 70.
        Assert.Equal([50, 129, 70, 179, 12, 116, 204, 52], DataMatrix.Encode("1").Codewords);
    }

    [Fact]
    public void Capitals_go_in_c40_and_small_letters_in_text_three_to_two_codewords()
    {
        // A, I, M are C40 values 14, 22, 26: 1600 · 14 + 40 · 22 + 26 + 1 = 23307, codewords 91 and 11.
        DataMatrix c40 = DataMatrix.Encode("AIMAIMAIM");
        DataMatrix text = DataMatrix.Encode("aimaimaim");

        Assert.Equal([230, 91, 11, 91, 11, 91, 11, 254, 5, 15, 173, 75, 230, 225, 226, 153, 165, 9], c40.Codewords);
        Assert.Equal([239, 91, 11, 91, 11, 91, 11, 254], text.Codewords[..8]);
    }

    [Fact]
    public void The_last_unlatch_goes_when_the_symbol_is_full_without_it()
    {
        // Latch, two pairs, unlatch: six codewords, but 12 × 12 holds five, and the unlatch may go at the end.
        DataMatrix code = DataMatrix.Encode("AIMAIM");

        Assert.Equal((12, 12), (code.Rows, code.Columns));
        Assert.Equal([230, 91, 11, 91, 11], code.Codewords[..5]);
    }

    [Fact]
    public void Text_beyond_ascii_is_latin_1_or_utf_8_after_an_eci()
    {
        // ECI 000003, ISO 8859-1; é is 233: an upper shift and 233 - 127. pystrich writes the same.
        Assert.Equal([241, 4, 235, 106, 117, 235, 106], DataMatrix.Encode("été").Codewords[..7]);
        Assert.Equal([66, 102, 103], DataMatrix.Encode("Aef").Codewords[..3]); // ASCII: no ECI

        DataMatrix japanese = DataMatrix.Encode("日本");
        Assert.Equal([241, 27], japanese.Codewords[..2]); // ECI 000026, UTF-8
    }

    [Fact]
    public void Binary_data_goes_in_base_256_with_a_randomized_length()
    {
        byte[] data = [.. Enumerable.Range(0, 20).Select(i => (byte)(200 + i))];

        DataMatrix code = DataMatrix.Encode(data);

        // ASCII would take 40 codewords (an upper shift each); Base 256 takes 22. The length 20 at position 2
        // is randomized: 20 + (149 · 2 mod 255) + 1 = 64.
        Assert.Equal(231, code.Codewords[0]);
        Assert.Equal(64, code.Codewords[1]);
        Assert.Equal((byte)((200 + ((149 * 3 % 255) + 1)) % 256), code.Codewords[2]);
        Assert.Equal("C8C9CACBCCCDCECFD0D1D2D3D4D5D6D7D8D9DADB", code.Data);
    }

    [Fact]
    public void Rectangular_and_given_sizes_are_chosen()
    {
        DataMatrix rectangular = DataMatrix.Encode("12345678901234567890", DataMatrixShape.Rectangular);
        DataMatrix any = DataMatrix.Encode("12345678901234567890", DataMatrixShape.Any);
        DataMatrix given = DataMatrix.Encode("A", 16, 48);

        Assert.Equal((8, 32), (rectangular.Rows, rectangular.Columns)); // ten codewords, which 8 × 32 holds
        Assert.Equal((8, 32), (any.Rows, any.Columns)); // smaller than the 16 × 16 a square needs
        Assert.Equal((16, 48), (given.Rows, given.Columns));
        Assert.Contains("isn't a DataMatrix size", Assert.Throws<ArgumentException>(() => DataMatrix.Encode("A", 15, 15)).Message);
        Assert.Contains("holds 5", Assert.Throws<ArgumentException>(() => DataMatrix.Encode("ABCDEFGHIJKLMNOP", 12, 12)).Message);
        Assert.Contains("holds 1558", Assert.Throws<ArgumentException>(() => DataMatrix.Encode(new string('x', 3000))).Message); // 2002 in Text
    }

    [Fact]
    public void Each_data_region_has_its_finder_and_timing_patterns()
    {
        DataMatrix code = DataMatrix.Encode(new string('7', 100)); // 50 codewords: 32 × 32, four regions of 14 × 14

        Assert.Equal(32, code.Rows);
        foreach (int start in new[] { 0, 16 })
        {
            Assert.All(Enumerable.Range(0, 32), i => Assert.True(code.IsDark(start, i))); // left edges solid
            Assert.All(Enumerable.Range(0, 32), i => Assert.True(code.IsDark(i, start + 15))); // bottom edges solid
            Assert.All(Enumerable.Range(0, 32), i => Assert.Equal(i % 2 == 0, code.IsDark(i, start))); // top edges alternate
            Assert.All(Enumerable.Range(0, 15), i => Assert.Equal(i % 2 == 1, code.IsDark(start + 15, i))); // right edges alternate
        }
    }

    [Fact]
    public void The_largest_symbol_splits_its_data_into_ten_blocks()
    {
        DataMatrix code = DataMatrix.Encode(new string('9', 3116)); // 1558 digit pairs: 144 × 144, full

        Assert.Equal(144, code.Rows);
        Assert.Equal(1558 + 620, code.Codewords.Length);
    }

    /// <summary>
    /// Writes a DataMatrix code of every size next to the test binaries, with the text each holds, for zxing-cpp
    /// (tools/validate/barcodes.py) to decode: digits, capitals, mixed and binary-looking text by turns.
    /// </summary>
    [Fact]
    public void DataMatrix_codes_are_written_for_external_decoding()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "DataMatrixOutput");
        System.IO.Directory.CreateDirectory(folder);
        (int Rows, int Columns, int Data)[] sizes =
        [
            (10, 10, 3), (12, 12, 5), (14, 14, 8), (16, 16, 12), (18, 18, 18), (20, 20, 22), (22, 22, 30), (24, 24, 36),
            (26, 26, 44), (32, 32, 62), (36, 36, 86), (40, 40, 114), (44, 44, 144), (48, 48, 174), (52, 52, 204),
            (64, 64, 280), (72, 72, 368), (80, 80, 456), (88, 88, 576), (96, 96, 696), (104, 104, 816),
            (120, 120, 1050), (132, 132, 1304), (144, 144, 1558),
            (8, 18, 5), (8, 32, 10), (12, 26, 16), (12, 36, 22), (16, 36, 32), (16, 48, 49),
        ];
        for (int k = 0; k < sizes.Length; k++)
        {
            var (rows, columns, data) = sizes[k];
            int room = Math.Max(1, data * 4 / 5);
            string text = (k % 4) switch
            {
                0 => Repeat("0123456789", room * 2),
                1 => Repeat("PDFLIB DATAMATRIX ", room * 3 / 2),
                2 => Repeat("Lot 2026/0042-a, Größe M; ", Math.Max(1, room * 2 / 3)),
                _ => Repeat("label serial no. ", room * 3 / 2),
            };
            DataMatrix code = DataMatrix.Encode(text, rows, columns);
            var document = new PdfDocument();
            double module = 4;
            document.AddPage(new PageSize((code.Width + 4) * module, (code.Height + 4) * module)).Content
                .DrawBarcode(code, 2 * module, 2 * module, code.Width * module, code.Height * module);
            string name = $"dm-{rows:000}x{columns:000}";
            document.Save(Path.Combine(folder, name + ".pdf"));
            File.WriteAllText(Path.Combine(folder, name + ".txt"), $"DataMatrix\n{text}\n", new UTF8Encoding(false));
        }

        // And the paths the sizes don't take: an unlatch left out, a Base 256 run, UTF-8 after an ECI.
        foreach (var (name, text) in new[] { ("dm-c40-end", "AIMAIM"), ("dm-base256", "ÀÁÂÃÄÅÆÇÈÉÊËÌÍÎÏ"), ("dm-utf8", "日本語のラベル Größe") })
        {
            DataMatrix code = DataMatrix.Encode(text);
            var document = new PdfDocument();
            document.AddPage(new PageSize((code.Width + 4) * 4, (code.Height + 4) * 4)).Content.DrawBarcode(code, 8, 8, code.Width * 4, code.Height * 4);
            document.Save(Path.Combine(folder, name + ".pdf"));
            File.WriteAllText(Path.Combine(folder, name + ".txt"), $"DataMatrix\n{text}\n", new UTF8Encoding(false));
        }

        Assert.Equal(33, System.IO.Directory.GetFiles(folder, "dm-*.pdf").Length);
        Assert.Equal([241, 4, 231], DataMatrix.Encode("ÀÁÂÃÄÅÆÇÈÉÊËÌÍÎÏ").Codewords[..3]);
    }

    private static string Repeat(string pattern, int length) =>
        string.Concat(Enumerable.Repeat(pattern, (length / pattern.Length) + 1))[..Math.Max(1, length)];
}
