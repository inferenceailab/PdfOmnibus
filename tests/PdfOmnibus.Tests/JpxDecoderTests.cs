using System.Text.Json;
using PdfOmnibus.Images.Jpx;

namespace PdfOmnibus.Tests;

/// <summary>
/// The JPEG 2000 decoder (ITU-T T.800) against OpenJPEG (tools/fixtures/make_jpx_fixtures.py). Lossless cases go
/// through decomposition levels, code-block sizes and styles, layers, precincts, every progression order and
/// progression order changes, tiles and offsets, SOP and EPH, tile-parts, packed packet headers, a region of interest,
/// the reversible component transform, 1 to 16 bits, signed and sub-sampled components, JP2 files and codestreams
/// alone, and each decodes to its picture exactly. Lossy cases, the 9-7 wavelet with its quantization,
/// derived too, and the irreversible component transform, decode to the samples OpenJPEG gives, exactly, so to what
/// viewers built on it show. Damaged data fails.
/// </summary>
public class JpxDecoderTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "jpx");

    internal sealed record Plane(int Width, int Height, int Dx, int Dy);

    internal sealed record Picture(string Name, int Precision, bool Signed, List<Plane> Planes);

    internal sealed record Case(string Name, string File, string Picture, string? Expected);

    internal sealed record Fixtures(List<Picture> Pictures, List<Case> Cases);

    internal static readonly Fixtures Manifest =
        JsonSerializer.Deserialize<Fixtures>(File.ReadAllText(Path.Combine(Folder, "manifest.json")))!;

    public static TheoryData<string> Cases() => [.. Manifest.Cases.Select(c => c.Name)];

    internal static byte[] Data(string name) => File.ReadAllBytes(Path.Combine(Folder, Manifest.Cases.Single(c => c.Name == name).File));

    // Samples as a .bin file holds them, plane by plane: a byte each up to 8 bits deep, two big-endian above, two's
    // complement when signed.
    internal static int[][] Samples(Picture picture, string file)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Folder, file));
        int size = picture.Precision > 8 ? 2 : 1, at = 0;
        var planes = new int[picture.Planes.Count][];
        for (int c = 0; c < planes.Length; c++)
        {
            planes[c] = new int[picture.Planes[c].Width * picture.Planes[c].Height];
            for (int i = 0; i < planes[c].Length; i++, at += size)
            {
                int value = size == 1 ? data[at] : (data[at] << 8) | data[at + 1];
                planes[c][i] = picture.Signed && value >= 1 << ((8 * size) - 1) ? value - (1 << (8 * size)) : value;
            }
        }

        return planes;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Cases_decode_as_openjpeg_decodes_them(string name)
    {
        Case fixture = Manifest.Cases.Single(c => c.Name == name);
        Picture picture = Manifest.Pictures.Single(p => p.Name == fixture.Picture);

        JpxImage image = JpxDecoder.Decode(Data(name), out JpxDecoding decoding);

        Assert.Equal((picture.Planes[0].Width, picture.Planes[0].Height), (image.Width, image.Height));
        Assert.Equal(picture.Planes.Count, image.Components.Count);
        int[][] expected = Samples(picture, fixture.Expected ?? picture.Name + ".bin");
        for (int c = 0; c < picture.Planes.Count; c++)
        {
            JpxPlane plane = image.Components[c];
            Plane want = picture.Planes[c];
            Assert.Equal((want.Width, want.Height, want.Dx, want.Dy), (plane.Width, plane.Height, plane.Dx, plane.Dy));
            Assert.Equal((picture.Precision, picture.Signed), (plane.Precision, plane.Signed));
            Assert.Equal(expected[c], plane.Samples);
        }

        string[] cut = ["a tile's data ending before its last packet", "a tile-part longer than the data left", "no EOC marker"];
        Assert.Equal(name.EndsWith("-cut", StringComparison.Ordinal) ? cut : [], decoding.Differences);
        Assert.Equal(fixture.File.EndsWith(".jp2", StringComparison.Ordinal), image.Header is not null);
    }

    // The JP2 header box's image header and colour specification.
    [Fact]
    public void A_jp2_file_has_its_header()
    {
        JpxHeader header = JpxDecoder.Decode(Data("rgb-jp2")).Header!;

        Assert.Equal((50, 37, 3, 7), (header.Width, header.Height, header.Components, header.Bits));
        Assert.Equal(16, Assert.Single(header.Colors).Enumerated); // sRGB
    }

    // A codestream cut short decodes what came before, and says so; one cut inside its main header fails.
    [Fact]
    public void Data_cut_short_decodes_what_came_before()
    {
        byte[] data = Data("gray-layers");

        JpxDecoder.Decode(data[..(data.Length * 2 / 3)], out JpxDecoding decoding);

        Assert.Contains("a tile's data ending before its last packet", decoding.Differences);
        Assert.Throws<FormatException>(() => JpxDecoder.Decode(data[..40]));
    }

    [Fact]
    public void Data_that_is_neither_a_jp2_file_nor_a_codestream_fails()
    {
        Assert.Throws<FormatException>(() => JpxDecoder.Decode([1, 2, 3, 4]));
        Assert.Throws<FormatException>(() => JpxDecoder.Decode([]));
    }

    // SIZ's grid with the image area past the reference grid's end.
    [Fact]
    public void An_impossible_grid_fails()
    {
        byte[] data = Data("gray-default");
        data[4 + 2 + 2 + 3] = 0; // Xsiz's lowest byte: 61 becomes 0
        data[4 + 2 + 2 + 2] = 0;

        Assert.Throws<FormatException>(() => JpxDecoder.Decode(data));
    }
}
