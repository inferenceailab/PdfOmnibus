using System.IO.Compression;
using System.Text;
using System.Text.Json;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// Decoding stream data (ISO 32000-1, 7.4): Flate and LZW with predictors, ASCII85, ASCIIHex, RunLength,
/// chains of filters, and image formats left encoded. The fixtures come from
/// tools/fixtures/make_filter_fixtures.py, each confirmed by pypdf or Pillow (or by a spec reference where
/// those can't decode).
/// </summary>
public class FilterTests
{
    private static readonly string FixtureFile = Path.Combine(AppContext.BaseDirectory, "Fixtures", "filters", "filters.json");

    private static PdfStream Stream(byte[] data, PdfObject? filter, PdfObject? parameters = null)
    {
        var stream = new PdfStream(data);
        stream.Dictionary["Filter"] = filter;
        stream.Dictionary["DecodeParms"] = parameters;
        return stream;
    }

    private static byte[] Decode(string data, params string[] filters) =>
        Stream(Encoding.Latin1.GetBytes(data), filters.Length == 1 ? new PdfName(filters[0]) : new PdfArray(filters.Select(f => new PdfName(f)))).GetDecodedData();

    private static string Text(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    // ---------------------------------------------------------------- the fixtures

    public static TheoryData<string> Cases()
    {
        var names = new TheoryData<string>();
        foreach (JsonElement fixture in JsonDocument.Parse(File.ReadAllText(FixtureFile)).RootElement.EnumerateArray())
        {
            names.Add(fixture.GetProperty("name").GetString()!);
        }

        return names;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Fixture_decodes_to_its_original_bytes(string name)
    {
        JsonElement fixture = JsonDocument.Parse(File.ReadAllText(FixtureFile)).RootElement.EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == name);
        var filters = new PdfArray(fixture.GetProperty("filters").EnumerateArray().Select(f => new PdfName(f.GetString()!)));
        var parameters = new PdfArray(fixture.GetProperty("parms").EnumerateArray().Select(p =>
        {
            if (p.ValueKind == JsonValueKind.Null)
            {
                return (PdfObject)PdfNull.Instance;
            }

            var dictionary = new PdfDictionary();
            foreach (JsonProperty entry in p.EnumerateObject())
            {
                dictionary[entry.Name] = new PdfInteger(entry.Value.GetInt64());
            }

            return dictionary;
        }));

        PdfStream stream = Stream(Convert.FromBase64String(fixture.GetProperty("encoded").GetString()!), filters, parameters);

        Assert.Equal(Convert.FromBase64String(fixture.GetProperty("decoded").GetString()!), stream.GetDecodedData());
    }

    // ---------------------------------------------------------------- one filter at a time

    [Fact]
    public void Lzw_decodes_the_specs_example() // 7.4.4.2: "-----A---B" is the codes 256 45 258 258 65 259 66 257
    {
        byte[] encoded = [0x80, 0x0B, 0x60, 0x50, 0x22, 0x0C, 0x0C, 0x85, 0x01];
        Assert.Equal("-----A---B", Text(Stream(encoded, new PdfName("LZWDecode")).GetDecodedData()));
    }

    [Theory]
    [InlineData("48656C6C6F>", "Hello")]
    [InlineData("48 65\n6c 6C\t6F>", "Hello")] // whitespace and lowercase
    [InlineData("4865 7>", "He\x0070")]          // an odd count: the last digit gets a 0
    [InlineData("4865", "He")]                   // no end marker
    [InlineData(">", "")]
    public void Ascii_hex(string encoded, string decoded) =>
        Assert.Equal(decoded, Text(Decode(encoded, "ASCIIHexDecode")));

    [Theory]
    [InlineData("87cURD]i,\"Ebo80~>", "Hello World!")]
    [InlineData("z~>", "\0\0\0\0")]
    [InlineData("<~87cURD]i,\"Ebo80~>", "Hello World!")] // the Adobe-style opening
    [InlineData("87cUR\nD]i,\"\r\nEbo80~>", "Hello World!")]
    [InlineData("~>", "")]
    public void Ascii85(string encoded, string decoded) =>
        Assert.Equal(decoded, Text(Decode(encoded, "ASCII85Decode")));

    [Theory]
    [InlineData("8~>")]      // one character can't make a byte
    [InlineData("s8W-\"~>")] // a group above 2^32 - 1
    [InlineData("ab{c~>")]   // not a base-85 digit
    public void Bad_ascii85_is_an_error(string encoded) =>
        Assert.Throws<FormatException>(() => Decode(encoded, "ASCII85Decode"));

    [Fact]
    public void Run_length() =>
        Assert.Equal("abcXXXXXde", Text(Stream([2, (byte)'a', (byte)'b', (byte)'c', 252, (byte)'X', 1, (byte)'d', (byte)'e', 128, 7], new PdfName("RunLengthDecode")).GetDecodedData()));

    [Fact]
    public void Flate_round_trips_through_PdfOmnibuss_own_writer()
    {
        byte[] original = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("BT /F1 12 Tf (Hello) Tj ET\n", 50)));
        var stream = new PdfStream(original);
        stream.CompressFlate();
        Assert.Equal(original, stream.GetDecodedData());
    }

    [Fact]
    public void Truncated_flate_data_keeps_what_was_decoded()
    {
        byte[] original = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 2000).Select(i => $"{i} ")));
        var stream = new PdfStream(original);
        stream.CompressFlate();
        byte[] decoded = Stream(stream.Data[..(stream.Data.Length / 2)], new PdfName("FlateDecode")).GetDecodedData();

        Assert.NotEmpty(decoded);
        Assert.Equal(original[..decoded.Length], decoded);
    }

    [Fact]
    public void Raw_deflate_without_the_zlib_header_is_read_too()
    {
        using var buffer = new MemoryStream();
        using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write("raw deflate"u8);
        }

        Assert.Equal("raw deflate", Text(Stream(buffer.ToArray(), new PdfName("FlateDecode")).GetDecodedData()));
    }

    [Fact]
    public void Raw_deflate_that_starts_like_a_zlib_header_is_read_too()
    {
        // A stored deflate block, not final, with 3 padding bits that make its first byte 0x78; its length (1)
        // makes the second byte pass the zlib check. Read as zlib it fails at once; read as raw deflate it is "A".
        byte[] data = [0x78, 0x01, 0x00, 0xFE, 0xFF, (byte)'A', 0x01, 0x00, 0x00, 0xFF, 0xFF];
        Assert.Equal(0, ((data[0] << 8) | data[1]) % 31); // passes for a zlib header

        Assert.Equal("A", Text(Stream(data, new PdfName("FlateDecode")).GetDecodedData()));
    }

    [Fact]
    public void Flate_data_that_never_inflates_is_a_format_error() =>
        Assert.Throws<FormatException>(() => Stream([0x78, 0x9C, 0xFF, 0xFF, 0xFF], new PdfName("FlateDecode")).GetDecodedData());

    // ---------------------------------------------------------------- the chain

    [Fact]
    public void Filters_apply_in_order() // ASCIIHex first, then ASCII85 on what it gives
    {
        string hex = Convert.ToHexString("87cURDZ~>"u8) + ">";
        Assert.Equal("Hello", Text(Decode(hex, "ASCIIHexDecode", "ASCII85Decode")));
        Assert.Throws<FormatException>(() => Decode(hex, "ASCII85Decode", "ASCIIHexDecode")); // the other way round makes no sense
    }

    [Fact]
    public void Image_formats_stay_encoded()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
        string hex = Convert.ToHexString(jpeg) + ">";
        Assert.Equal(jpeg, Decode(hex, "ASCIIHexDecode", "DCTDecode")); // ASCIIHex undone, the JPEG data kept
        foreach (string image in new[] { "DCTDecode", "JPXDecode", "JBIG2Decode", "CCITTFaxDecode", "DCT", "CCF" })
        {
            Assert.Equal(jpeg, Stream(jpeg, new PdfName(image)).GetDecodedData());
        }
    }

    [Fact]
    public void Inline_image_abbreviations_are_understood() =>
        Assert.Equal("Hi", Text(Decode("4869>", "AHx")));

    [Fact]
    public void No_filter_returns_the_data() =>
        Assert.Equal("plain", Text(Stream("plain"u8.ToArray(), null).GetDecodedData()));

    [Fact]
    public void Unknown_filters_and_encryption_are_not_supported_yet()
    {
        Assert.Throws<NotSupportedException>(() => Decode("x", "MadeUpDecode"));
        var crypt = new PdfDictionary { ["Name"] = new PdfName("StdCF") };
        Assert.Throws<NotSupportedException>(() => Stream("x"u8.ToArray(), new PdfName("Crypt"), crypt).GetDecodedData());
        Assert.Equal("x", Text(Stream("x"u8.ToArray(), new PdfName("Crypt")).GetDecodedData())); // the Identity crypt filter
    }

    [Fact]
    public void Unknown_predictors_are_errors()
    {
        var parameters = new PdfDictionary { ["Predictor"] = new PdfInteger(7) };
        var stream = new PdfStream("x"u8.ToArray());
        stream.CompressFlate();
        stream.Dictionary["DecodeParms"] = parameters;
        Assert.Throws<FormatException>(stream.GetDecodedData);
    }
}
