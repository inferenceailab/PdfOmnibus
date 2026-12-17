using System.Text.Json;
using PdfOmnibus.Images.Jbig2;

namespace PdfOmnibus.Tests;

/// <summary>
/// The JBIG2 decoder (ITU-T T.88) against pdfium and pdf.js: the cases tools/fixtures/make_jbig2_fixtures.py codes
/// with its own coder (generic regions in each template, with adaptive pixels moved and typical prediction, MMR, a
/// striped page of unknown height, regions combined each way on a black page, a region of unknown length), which
/// pdfium and pdf.js decode to the same samples (tools/fixtures/check_jbig2_fixtures.py), decode bit for bit; damaged
/// data fails.
/// </summary>
public class Jbig2DecoderTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "jbig2");

    internal sealed record Case(string Name, int Width, int Height, bool Globals);

    internal static readonly Dictionary<string, Case> Manifest =
        JsonSerializer.Deserialize<List<Case>>(File.ReadAllText(Path.Combine(Folder, "manifest.json")))!.ToDictionary(c => c.Name);

    public static TheoryData<string> Cases() => [.. Manifest.Keys.Order()];

    internal static byte[] Data(string name) => File.ReadAllBytes(Path.Combine(Folder, name + ".jb2"));

    internal static byte[]? Globals(string name) => Manifest[name].Globals ? File.ReadAllBytes(Path.Combine(Folder, name + ".globals.jb2")) : null;

    [Theory]
    [MemberData(nameof(Cases))]
    public void Cases_decode_to_the_samples_pdfium_and_pdfjs_give(string name)
    {
        Case expected = Manifest[name];

        Jbig2Bitmap page = Jbig2Decoder.Decode(Globals(name), Data(name));

        Assert.Equal((expected.Width, expected.Height), (page.Width, page.Height));
        Assert.Equal(File.ReadAllBytes(Path.Combine(Folder, name + ".raw")), Jbig2Decoder.Samples(page));
    }

    // Data cut inside a segment's header or data.
    [Theory]
    [InlineData(10)]
    [InlineData(40)]
    [InlineData(200)]
    public void Cut_data_fails(int length) =>
        Assert.Throws<FormatException>(() => Jbig2Decoder.Decode(null, Data("page-t0")[..length]));

    // A region before any page information segment, and data with no page at all.
    [Fact]
    public void Data_without_a_page_fails()
    {
        byte[] data = Data("page-t0");
        int region = 11 + 19; // the page information segment's header and data

        Assert.Throws<FormatException>(() => Jbig2Decoder.Decode(null, data[region..]));
        Assert.Throws<FormatException>(() => Jbig2Decoder.Decode(null, []));
    }

    // A segment type T.88 doesn't define is damage.
    [Fact]
    public void Unknown_segment_types_fail()
    {
        byte[] data = Data("page-t0");
        int region = 11 + 19;
        data[region + 4] = 17; // the region segment's type

        var thrown = Assert.Throws<FormatException>(() => Jbig2Decoder.Decode(null, data));
        Assert.Contains("17", thrown.Message, StringComparison.Ordinal);
    }

    // What pdfium and jbig2dec read differently is reported (docs/research/jbig2-redaction.md, section 9.3): of the
    // cases, only the intermediate region a refinement refers to; segments after the end of the page; a necessary
    // extension.
    [Theory]
    [MemberData(nameof(Cases))]
    public void Only_what_viewers_read_differently_is_reported(string name)
    {
        Jbig2Decoder.Decode(Globals(name), Data(name), out Jbig2Decoding decoding);

        Assert.Equal(name == "refinement" ? ["intermediate regions"] : [], decoding.Differences);
    }

    [Theory]
    [InlineData(false, "segments after the end of the page")]
    [InlineData(true, "a necessary extension")]
    public void Segments_viewers_treat_differently_are_reported(bool extension, string difference)
    {
        byte[] data = Data("page-t0");
        // A whole segment after the end of the page; or an extension, its type's "necessary" bit set, before it.
        byte[] more = extension ? [0, 0, 0, 7, 62, 0, 1, 0, 0, 0, 4, 0x80, 0, 0, 1] : [0, 0, 0, 7, 49, 0, 1, 0, 0, 0, 0];
        int end = data.Length - 11; // the end of page segment
        byte[] changed = extension ? [.. data[..end], .. more, .. data[end..]] : [.. data, .. more];

        Jbig2Decoder.Decode(null, changed, out Jbig2Decoding decoding);

        Assert.Equal([difference], decoding.Differences);
    }

    // A JBIG2 file header before the segments, sequential or random-access (T.88, D.4), which PDF leaves out: read past,
    // and reported, since pdfium and pdf.js show such an image blank.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_file_header_is_read_past_and_reported(bool sequential)
    {
        byte[] data = Data("page-t1");
        byte[] header = [0x97, 0x4A, 0x42, 0x32, 0x0D, 0x0A, 0x1A, 0x0A, (byte)(sequential ? 1 : 0), 0, 0, 0, 1];
        byte[] file = sequential ? [.. header, .. data] : [.. header, .. RandomAccess(data)];

        Jbig2Bitmap page = Jbig2Decoder.Decode(null, file, out Jbig2Decoding decoding);

        Assert.Equal(["a JBIG2 file header, which PDF leaves out"], decoding.Differences);
        Assert.Equal(File.ReadAllBytes(Path.Combine(Folder, "page-t1.raw")), Jbig2Decoder.Samples(page));
        Jbig2Decoder.Decode(null, data, out Jbig2Decoding plain);
        Assert.Empty(plain.Differences);
    }

    // The same segments in the random-access organisation (D.2): every header first, then every segment's data. The
    // cases' headers are 11 bytes (short form, no referred-to segments, a page byte), each followed by its data.
    private static byte[] RandomAccess(byte[] data)
    {
        var headers = new List<byte>();
        var bodies = new List<byte>();
        for (int at = 0; at < data.Length;)
        {
            int length = (data[at + 7] << 24) | (data[at + 8] << 16) | (data[at + 9] << 8) | data[at + 10];
            headers.AddRange(data.AsSpan(at, 11).ToArray());
            bodies.AddRange(data.AsSpan(at + 11, length).ToArray());
            at += 11 + length;
        }

        headers.AddRange([0, 0, 0, 9, 51, 0, 1, 0, 0, 0, 0]); // end of file
        return [.. headers, .. bodies];
    }
}
