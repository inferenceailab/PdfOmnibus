using System.Text;
using PdfOmnibus.Barcodes;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// QR codes (ISO/IEC 18004:2015). The worked example of annex I codeword for codeword, the capacities of
/// table 7, alignment positions of annex E; the files written at the end, every version at every level, are decoded
/// back by zxing-cpp.
/// </summary>
public class QrCodeTests
{
    [Fact]
    public void The_standards_worked_example_gives_its_codewords()
    {
        // Annex I: "01234567" as 1-M, one numeric segment, padded, and its ten error correction codewords.
        QrCode code = QrCode.Encode("01234567", QrErrorCorrection.Medium);

        Assert.Equal(1, code.Version);
        Assert.Equal(21, code.Columns);
        Assert.Equal(
            [16, 32, 12, 86, 97, 128, 236, 17, 236, 17, 236, 17, 236, 17, 236, 17, 165, 36, 212, 193, 237, 54, 199, 135, 44, 85],
            code.Codewords);
    }

    [Theory]
    [InlineData(1, QrErrorCorrection.Low, 19)]
    [InlineData(1, QrErrorCorrection.Medium, 16)]
    [InlineData(1, QrErrorCorrection.Quartile, 13)]
    [InlineData(1, QrErrorCorrection.High, 9)]
    [InlineData(5, QrErrorCorrection.Quartile, 62)]
    [InlineData(10, QrErrorCorrection.Medium, 216)]
    [InlineData(40, QrErrorCorrection.Low, 2956)]
    [InlineData(40, QrErrorCorrection.Medium, 2334)]
    [InlineData(40, QrErrorCorrection.Quartile, 1666)]
    [InlineData(40, QrErrorCorrection.High, 1276)]
    public void Data_capacities_are_those_of_table_7(int version, QrErrorCorrection level, int codewords) =>
        Assert.Equal(codewords, QrCode.DataCodewords(version, level));

    [Fact]
    public void The_smallest_version_that_fits_is_chosen()
    {
        // 1-H holds 17 digits, 1-L 25 alphanumeric characters, 40-L 2953 bytes (table 7).
        Assert.Equal(1, QrCode.Encode(new string('7', 17), QrErrorCorrection.High).Version);
        Assert.Equal(2, QrCode.Encode(new string('7', 18), QrErrorCorrection.High).Version);
        Assert.Equal(1, QrCode.Encode(new string('A', 25), QrErrorCorrection.Low).Version);
        Assert.Equal(2, QrCode.Encode(new string('A', 26), QrErrorCorrection.Low).Version);
        Assert.Equal(40, QrCode.Encode(new string('a', 2953), QrErrorCorrection.Low).Version);
        Assert.Contains("version 40 holds 2956", Assert.Throws<ArgumentException>(() => QrCode.Encode(new string('a', 2954), QrErrorCorrection.Low)).Message);
    }

    [Fact]
    public void A_version_too_small_says_which_one_is_needed()
    {
        var error = Assert.Throws<ArgumentException>(() => QrCode.Encode(new string('a', 40), QrErrorCorrection.Medium, version: 2));

        Assert.Contains("it needs version 3", error.Message);
        Assert.Equal(5, QrCode.Encode("a", version: 5).Version);
        Assert.Equal(37, QrCode.Encode("a", version: 5).Columns);
    }

    [Fact]
    public void Digits_and_capitals_inside_text_get_their_own_segments_where_that_saves_room()
    {
        // All in bytes: 4 + 8 + 46 · 8 = 380 bits, version 4 at M. Mixed: byte "id " (36 bits), the 40 digits in a
        // numeric segment (4 + 10 + 134), byte " ok" (36): 220 bits, which fit the 224 of 2-M.
        string text = "id " + new string('9', 40) + " ok";

        QrCode code = QrCode.Encode(text, QrErrorCorrection.Medium);

        Assert.Equal(2, code.Version);
        Assert.Equal(0b0100, code.Codewords[0] >> 4); // byte mode first
        Assert.Equal(0b0001, code.Codewords[4] & 0x0F); // numeric mode after 4 + 8 + 24 bits
    }

    [Fact]
    public void Text_that_isnt_ascii_is_utf_8_after_an_eci()
    {
        QrCode code = QrCode.Encode("Grüße", QrErrorCorrection.Medium);

        // ECI 0111, designator 26 (00011010), then byte mode 0100 and the count of 7 UTF-8 bytes.
        Assert.Equal(0b0111_0001, code.Codewords[0]);
        Assert.Equal(0b1010_0100, code.Codewords[1]);
        Assert.Equal(7, code.Codewords[2]);
        Assert.Equal((byte)'G', code.Codewords[3]);
        Assert.Equal(0b0100, QrCode.Encode("Gruesse").Codewords[0] >> 4); // ASCII: no ECI
    }

    [Fact]
    public void Bytes_go_in_one_byte_segment()
    {
        QrCode code = QrCode.Encode([0x00, 0xFF, 0x10], QrErrorCorrection.Low);

        Assert.Equal([0x40, 0x30, 0x0F, 0xF1, 0x00], code.Codewords[..5]); // 0100, count 3, 00 FF 10, terminator
        Assert.Equal("00FF10", code.Data);
    }

    [Theory]
    [InlineData(2, new[] { 6, 18 })]
    [InlineData(7, new[] { 6, 22, 38 })]
    [InlineData(22, new[] { 6, 26, 50, 74, 98 })]
    [InlineData(32, new[] { 6, 34, 60, 86, 112, 138 })]
    [InlineData(36, new[] { 6, 24, 50, 76, 102, 128, 154 })]
    [InlineData(40, new[] { 6, 30, 58, 86, 114, 142, 170 })]
    public void Alignment_patterns_sit_where_annex_e_puts_them(int version, int[] positions)
    {
        Assert.Equal(positions, typeof(QrCode).GetNestedType("Symbol", System.Reflection.BindingFlags.NonPublic)!
            .GetMethod("AlignmentPositions", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [version]));

        // The centre of an alignment pattern away from the finders is dark, with a light ring around it.
        QrCode code = QrCode.Encode("a", version: version);
        int last = positions[^1];
        Assert.True(code.IsDark(last, last));
        Assert.False(code.IsDark(last - 1, last));
        Assert.True(code.IsDark(last - 2, last));
    }

    [Fact]
    public void Finders_timing_the_dark_module_and_the_format_are_in_place()
    {
        QrCode code = QrCode.Encode("PDFLIB", QrErrorCorrection.Quartile, mask: 5);
        int size = code.Columns;

        foreach (var (x, y) in new[] { (0, 0), (size - 7, 0), (0, size - 7) })
        {
            Assert.True(code.IsDark(x, y) && code.IsDark(x + 6, y + 6) && code.IsDark(x + 3, y + 3));
            Assert.False(code.IsDark(x + 1, y + 1));
        }

        Assert.All(Enumerable.Range(8, size - 16), i => Assert.Equal(i % 2 == 0, code.IsDark(i, 6)));
        Assert.True(code.IsDark(8, size - 8));
        Assert.Equal(5, code.Mask);

        // Q (11) and mask 5 (101): 11101, its BCH remainder 0110010001, XOR 101010000010010 gives 010000110000011
        // (table C.1); its bits 0 to 5 run down column 8.
        const int format = 0b010000110000011;
        Assert.All(Enumerable.Range(0, 6), i => Assert.Equal(((format >> i) & 1) != 0, code.IsDark(8, i)));
    }

    [Fact]
    public void The_mask_with_the_lowest_penalty_is_chosen_unless_one_is_given()
    {
        string text = "https://example.org/";
        QrCode best = QrCode.Encode(text);

        Assert.InRange(best.Mask, 0, 7);
        Assert.All(Enumerable.Range(0, 8), m => Assert.Equal(m, QrCode.Encode(text, mask: m).Mask));
        Assert.Throws<ArgumentOutOfRangeException>(() => QrCode.Encode(text, mask: 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => QrCode.Encode(text, version: 41));
    }

    private sealed class Paths : IContentListener
    {
        public List<PathEvent> Filled { get; } = [];

        public void PaintPath(PathEvent path)
        {
            if (path.Fill)
            {
                Filled.Add(path);
            }
        }
    }

    [Fact]
    public void A_qr_code_is_drawn_square_and_centred_as_one_filled_path()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        QrCode code = QrCode.Encode("01234567");
        page.Content.DrawBarcode(code, 100, 100, 290, 145); // 29 modules with the quiet zones: 5 points each

        var paths = new Paths();
        page.ReadContent(paths);
        PathEvent path = Assert.Single(paths.Filled);
        var corners = path.Segments.Where(s => s.Kind == PathSegmentKind.MoveTo).Select(s => s.Points[0]).ToList();

        // The top left finder's top row: 7 dark modules, one rectangle, starting after 72.5 points of margin and the quiet zone.
        double left = 100 + ((290 - 145) / 2.0) + (4 * 5);
        double top = 100 + 145 - (4 * 5);
        Assert.Contains(corners, c => Math.Abs(c.X - left) < 1e-6 && Math.Abs(c.Y - (top - 5)) < 1e-6);
        Assert.All(corners, c => Assert.InRange(c.X, left - 1e-6, left + (21 * 5)));
    }

    /// <summary>
    /// Writes a QR code of every version at every level next to the test binaries, with the text each holds, for
    /// zxing-cpp (tools/validate/barcodes.py) to decode: digits, capitals, mixed and non-ASCII text by turns.
    /// </summary>
    [Fact]
    public void Qr_codes_are_written_for_external_decoding()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "QrOutput");
        System.IO.Directory.CreateDirectory(folder);
        foreach (QrErrorCorrection level in Enum.GetValues<QrErrorCorrection>())
        {
            for (int version = 1; version <= 40; version++)
            {
                // Fill most of the version: about 80% of its data codewords in the text's own kind of characters.
                int room = QrCode.DataCodewords(version, level) * 8 * 4 / 5;
                string text = (version % 4) switch
                {
                    0 => Repeat("0123456789", room * 3 / 10),
                    1 => Repeat("PDFLIB QR CODE $%*+-./: ", room * 2 / 11),
                    2 => Repeat("Order 2026-000123456789, line 42: copy paper; ", room / 8),
                    _ => Repeat("Grüße, ça va? Ελληνικά 日本語 ", room / 16),
                };
                QrCode code = QrCode.Encode(text, level, version);
                var document = new PdfDocument();
                double size = code.Width * 3;
                document.AddPage(new PageSize(size, size)).Content.DrawBarcode(code, 0, 0, size, size);
                string name = $"qr-{level}-{version:00}";
                document.Save(Path.Combine(folder, name + ".pdf"));
                File.WriteAllText(Path.Combine(folder, name + ".txt"), $"QrCode\n{text}\n", new UTF8Encoding(false));
            }
        }

        Assert.Equal(160, System.IO.Directory.GetFiles(folder, "qr-*.pdf").Length);
    }

    private static string Repeat(string pattern, int length) =>
        string.Concat(Enumerable.Repeat(pattern, (length / pattern.Length) + 1))[..Math.Max(1, length)];
}
