using System.Text.Json;
using PdfOmnibus.Images.Ccitt;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// The CCITT fax decoder (ITU-T T.4, T.6) against libtiff: pictures tools/fixtures/make_ccitt_fixtures.py coded with
/// libtiff (Group 4, Group 3 with EOLs, Modified Huffman) and with its own coder for what TIFF can't hold (K &gt; 0,
/// aligned Group 4, EOLs in Group 4, no EOLs with K &gt; 0, no /Rows), checked by libtiff where TIFF can hold it,
/// decode to the pictures bit for bit. Damaged data fails; damaged rows are put up with as /DamagedRowsBeforeError
/// says.
/// </summary>
public class CcittFaxDecoderTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ccitt");

    internal sealed record Coded(string File, string Picture, int Width, int Height, int K, bool EndOfLine, bool EncodedByteAlign, bool EndOfBlock, int Rows);

    internal static readonly Dictionary<string, Coded> Manifest =
        JsonSerializer.Deserialize<List<Coded>>(File.ReadAllText(Path.Combine(Folder, "manifest.json")))!.ToDictionary(c => c.File);

    public static TheoryData<string> Files() => [.. Manifest.Keys.Order()];

    internal static CcittFaxParameters Parameters(Coded coded) => new()
    {
        K = coded.K,
        EndOfLine = coded.EndOfLine,
        EncodedByteAlign = coded.EncodedByteAlign,
        EndOfBlock = coded.EndOfBlock,
        Columns = coded.Width,
        Rows = coded.Rows,
    };

    private static byte[] Data(string file) => File.ReadAllBytes(Path.Combine(Folder, file));

    private static byte[] Picture(string name) => File.ReadAllBytes(Path.Combine(Folder, name + ".raw"));

    [Theory]
    [MemberData(nameof(Files))]
    public void Coded_pictures_decode_to_their_samples_bit_for_bit(string file)
    {
        Coded coded = Manifest[file];

        byte[] samples = CcittFaxDecoder.Decode(Data(file), Parameters(coded), out int rows);

        Assert.Equal(coded.Height, rows);
        Assert.Equal(Picture(coded.Picture), samples);
    }

    // 1 bits black: every pixel the other way round, the padding still 0.
    [Fact]
    public void BlackIs1_turns_every_pixel_round()
    {
        Coded coded = Manifest["page-libtiff-g4.bin"];
        byte[] white = Picture("page");

        byte[] samples = CcittFaxDecoder.Decode(Data(coded.File), Parameters(coded) with { BlackIs1 = true }, out int _);

        int stride = (coded.Width + 7) / 8;
        byte padding = (byte)(0xFF << (8 - (coded.Width % 8)));
        Assert.Equal(white.Select((b, i) => (byte)(i % stride == stride - 1 ? ~b & padding : ~b)), samples);
    }

    // /Rows, with /EndOfBlock false, or the most rows the caller wants, stop the decoding before the data's end; with
    // /EndOfBlock true, the end-of-block code overrides /Rows (Table 11), as pdf.js reads it.
    [Fact]
    public void Rows_stop_the_decoding_unless_EndOfBlock_overrides_them()
    {
        Coded coded = Manifest["page-libtiff-g4.bin"]; // ends with EOFB
        byte[] picture = Picture("page");
        int stride = (coded.Width + 7) / 8;

        byte[] first = CcittFaxDecoder.Decode(Data(coded.File), Parameters(coded) with { Rows = 10, EndOfBlock = false }, out int rows);
        byte[] capped = CcittFaxDecoder.Decode(Data(coded.File), Parameters(coded) with { Rows = 0 }, out int cappedRows, maxRows: 7);
        byte[] all = CcittFaxDecoder.Decode(Data(coded.File), Parameters(coded) with { Rows = 10, EndOfBlock = true }, out int allRows);

        Assert.Equal((10, 7, coded.Height), (rows, cappedRows, allRows));
        Assert.Equal(picture[..(10 * stride)], first);
        Assert.Equal(picture[..(7 * stride)], capped);
        Assert.Equal(picture, all);
    }

    // Data that ends between rows ends the image there; data that ends inside one is damaged.
    [Fact]
    public void Data_ending_between_rows_ends_the_image()
    {
        Coded coded = Manifest["page-libtiff-mh.bin"]; // each row starts on a byte, so rows can be cut off whole
        byte[] data = Data(coded.File);
        int at = RowStarts(data, coded)[40];

        byte[] samples = CcittFaxDecoder.Decode(data[..at], Parameters(coded) with { Rows = 0 }, out int rows);

        Assert.Equal(40, rows);
        Assert.Equal(Picture("page")[..samples.Length], samples);
        Assert.Throws<FormatException>(() => CcittFaxDecoder.Decode(data[..(at - 1)], Parameters(coded), out int _));
    }

    // A code no table has, in one-dimensional and in two-dimensional data: FormatException.
    [Theory]
    [InlineData("page-libtiff-mh.bin")]
    [InlineData("page-libtiff-g4.bin")]
    [InlineData("noise-g3-2d-k4.bin")]
    public void Damaged_data_fails(string file)
    {
        Coded coded = Manifest[file];
        byte[] data = Data(file);
        data.AsSpan(data.Length / 2, 3).Clear(); // 24 0 bits: no run or mode code, and an EOL in the middle of a row

        Assert.Throws<FormatException>(() => CcittFaxDecoder.Decode(data, Parameters(coded), out int _));
    }

    // A row coded longer than /Columns says.
    [Fact]
    public void Rows_longer_than_Columns_fail()
    {
        Coded coded = Manifest["page-libtiff-mh.bin"];

        Assert.Throws<FormatException>(() => CcittFaxDecoder.Decode(Data(coded.File), Parameters(coded) with { Columns = coded.Width - 1 }, out int _));
    }

    // With EOLs, a damaged row is found its end by the next EOL; /DamagedRowsBeforeError says how many to put up with,
    // each replaced by the row above (Table 11).
    [Fact]
    public void Damaged_rows_are_put_up_with_as_DamagedRowsBeforeError_says()
    {
        Coded coded = Manifest["page-libtiff-g3.bin"];
        byte[] data = Data(coded.File);

        Damage(data, row: 12);

        Assert.Throws<FormatException>(() => CcittFaxDecoder.Decode(data, Parameters(coded), out int _));
        byte[] samples = CcittFaxDecoder.Decode(data, Parameters(coded) with { DamagedRowsBeforeError = 1 }, out CcittFaxDecoding decoding);

        int stride = (coded.Width + 7) / 8;
        byte[] expected = Picture("page");
        expected.AsSpan(11 * stride, stride).CopyTo(expected.AsSpan(12 * stride));
        Assert.Equal((coded.Height, 1), (decoding.Rows, decoding.DamagedRows));
        Assert.Equal(expected, samples);
    }

    // Where viewers read data differently, the decoder says so (docs/research/ccitt-redaction.md, section 1.4): rows
    // without the EOL /EndOfLine promises, EOLs of aligned K > 0 rows placed as Ghostscript places them.
    [Theory]
    [InlineData("page-libtiff-g3.bin", false, 0, 0)]
    [InlineData("page-libtiff-g4.bin", true, 97, 0)]
    [InlineData("page-g3-2d-k2-fill.bin", false, 0, 0)]
    [InlineData("page-g3-2d-k2-tag-on-byte.bin", false, 0, 97)]
    public void What_viewers_read_differently_is_reported(string file, bool endOfLine, int withoutEndOfLine, int offByte)
    {
        Coded coded = Manifest[file];

        byte[] samples = CcittFaxDecoder.Decode(Data(file), Parameters(coded) with { EndOfLine = coded.EndOfLine || endOfLine }, out CcittFaxDecoding decoding);

        Assert.Equal(Picture(coded.Picture), samples);
        Assert.Equal((withoutEndOfLine, offByte), (decoding.RowsWithoutEndOfLine, decoding.EndsOfLineOffByte));
    }

    // Row `row`'s first code (after its EOL) made no white run's: eight 0 bits and a 1, which isn't an EOL either.
    internal static void Damage(byte[] data, int row)
    {
        long at = EndsOfLines(data)[row];
        foreach (var (offset, bit) in "0000000011111".Select((c, i) => (i, c - '0')))
        {
            SetBit(data, at + offset, bit);
        }
    }

    // The extension code that starts uncompressed mode (T.4, 4.2.2.2): refused by name.
    [Fact]
    public void Uncompressed_mode_is_refused()
    {
        var parameters = new CcittFaxParameters { K = -1, Columns = 8 };

        var refused = Assert.Throws<NotSupportedException>(() => CcittFaxDecoder.Decode([0x03, 0xC0, 0x00], parameters, out int _));
        Assert.Contains("uncompressed", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Columns_must_be_positive() =>
        Assert.Throws<FormatException>(() => CcittFaxDecoder.Decode([0x80], new CcittFaxParameters { K = -1, Columns = 0 }, out int _));

    // /DecodeParms read with Table 11's defaults.
    [Fact]
    public void Parameters_come_from_DecodeParms_with_their_defaults()
    {
        var objects = new PdfObjectTable();
        var dictionary = new PdfDictionary
        {
            ["K"] = new PdfInteger(-1),
            ["Columns"] = new PdfInteger(2480),
            ["BlackIs1"] = PdfBoolean.True,
        };

        Assert.Equal(new CcittFaxParameters { K = -1, Columns = 2480, BlackIs1 = true }, CcittFaxParameters.From(dictionary, objects));
        Assert.Equal(new CcittFaxParameters { K = 0, Columns = 1728, Rows = 0, EndOfBlock = true }, CcittFaxParameters.From(null, objects));
    }

    // Where each row starts in Modified Huffman data, whose rows start on a byte: decoded row by row.
    private static List<int> RowStarts(byte[] data, Coded coded)
    {
        var starts = new List<int>();
        for (int at = 0, row = 0; row <= 40; row++)
        {
            starts.Add(at);
            at += Bytes(data[at..], coded);
        }

        return starts;
    }

    // The bytes one row of Modified Huffman data takes: the shortest start that decodes to a whole row.
    private static int Bytes(byte[] data, Coded coded)
    {
        for (int length = 1; ; length++)
        {
            try
            {
                CcittFaxDecoder.Decode(data[..length], Parameters(coded) with { Rows = 1 }, out int rows);
                if (rows == 1)
                {
                    return length;
                }
            }
            catch (FormatException)
            {
            }
        }
    }

    // The bit after each EOL.
    private static List<long> EndsOfLines(byte[] data)
    {
        var ends = new List<long>();
        int zeros = 0;
        for (long at = 0; at < data.Length * 8L; at++)
        {
            if (((data[at >> 3] >> (7 - (int)(at & 7))) & 1) == 0)
            {
                zeros++;
            }
            else
            {
                if (zeros >= 11)
                {
                    ends.Add(at + 1);
                }

                zeros = 0;
            }
        }

        return ends;
    }

    private static void SetBit(byte[] data, long at, int bit)
    {
        int mask = 0x80 >> (int)(at & 7);
        data[at >> 3] = (byte)(bit == 1 ? data[at >> 3] | mask : data[at >> 3] & ~mask);
    }
}
