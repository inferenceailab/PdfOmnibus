using System.Buffers.Binary;
using System.Security.Cryptography;
using PdfOmnibus.Content;
using PdfOmnibus.Images;
using PdfOmnibus.Images.Png;

namespace PdfOmnibus.Tests;

/// <summary>
/// BMP decoding against Pillow: tools/fixtures/make_bmp_fixtures.py drew the files in
/// tests/PdfOmnibus.Tests/Fixtures/bmp, in every form the decoder reads and some it must refuse, and wrote what Pillow
/// decodes from each. Also the pixel density images carry, and telling formats apart by their first bytes.
/// </summary>
public class BmpTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "bmp");

    // name -> "width height sha256" or "error ..."
    private static readonly Dictionary<string, string[]> Expected = File.ReadAllLines(Path.Combine(Folder, "expected-rgba8.txt"))
        .Select(line => line.Split(' '))
        .ToDictionary(parts => parts[0], parts => parts[1..]);

    public static TheoryData<string> Files() => [.. Expected.Keys];

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Folder, name));

    [Theory]
    [MemberData(nameof(Files))]
    public void Bmp_file_decodes_as_pillow_decodes_it(string name)
    {
        string[] expected = Expected[name];

        if (expected[0] == "error")
        {
            Assert.Throws<FormatException>(() => BmpDecoder.Decode(Read(name)));
            return;
        }

        BmpPixels pixels = BmpDecoder.Decode(Read(name));
        Assert.Equal(int.Parse(expected[0]), pixels.Width);
        Assert.Equal(int.Parse(expected[1]), pixels.Height);
        Assert.Equal(expected[2], Convert.ToHexString(SHA256.HashData(pixels.ToRgba8())).ToLowerInvariant());
    }

    [Fact]
    public void A_bmp_becomes_an_rgb_image_with_its_alpha_and_resolution()
    {
        PdfImage alpha = PdfImage.FromBmp(Read("32bit-v5-alpha.bmp"));
        PdfImage plain = PdfImage.FromBmp(Read("24bit-top-down.bmp"));

        Assert.Equal((13, 7, DeviceColorSpace.DeviceRgb), (alpha.Width, alpha.Height, alpha.ColorSpace));
        Assert.True(alpha.HasTransparency);
        Assert.False(plain.HasTransparency);
        Assert.Equal(96, plain.Resolution!.Value.X, 1); // 3780 pixels per meter
        Assert.Equal(300, PdfImage.FromBmp(Read("pillow-24bit.bmp")).Resolution!.Value.Y, 1);
    }

    [Fact]
    public void Png_and_jpeg_files_give_their_resolution_when_they_have_one()
    {
        byte[] png = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "pngsuite", "basn2c08.png"));
        byte[] jpeg = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "jpeg", "rgb.jpg"));

        Assert.Equal(new ImageResolution(150, 150), Rounded(PdfImage.FromPng(WithPhys(png, 5906)).Resolution));
        Assert.Equal(new ImageResolution(200, 100), PdfImage.FromJpeg(WithDensity(jpeg, units: 1, 200, 100)).Resolution);
        Assert.Equal(new ImageResolution(254, 254), Rounded(PdfImage.FromJpeg(WithDensity(jpeg, units: 2, 100, 100)).Resolution));
        Assert.Null(PdfImage.FromJpeg(WithDensity(jpeg, units: 0, 1, 1)).Resolution); // an aspect ratio only
    }

    [Theory]
    [InlineData("bmp", "rle8.bmp")]
    [InlineData("pngsuite", "basn3p08.png")]
    [InlineData("jpeg", "gray.jpg")]
    public void Load_tells_the_format_by_the_first_bytes(string folder, string name)
    {
        PdfImage image = PdfImage.Load(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", folder, name)));

        Assert.True(image.Width > 0);
        Assert.Throws<FormatException>(() => PdfImage.Load("GIF89a........"u8.ToArray()));
    }

    private static ImageResolution? Rounded(ImageResolution? resolution) =>
        resolution is { } r ? new ImageResolution(Math.Round(r.X), Math.Round(r.Y)) : null;

    // The PNG with a pHYs chunk (pixels per meter, unit 1) after its IHDR.
    private static byte[] WithPhys(byte[] png, uint perMeter)
    {
        var body = new byte[9];
        BinaryPrimitives.WriteUInt32BigEndian(body, perMeter);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(4), perMeter);
        body[8] = 1;
        byte[] typed = [.. "pHYs"u8, .. body];
        var chunk = new byte[4 + typed.Length + 4];
        BinaryPrimitives.WriteUInt32BigEndian(chunk, 9);
        typed.CopyTo(chunk, 4);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(4 + typed.Length), Crc32.Compute(typed));
        const int AfterHeader = 8 + 25; // the signature, then IHDR's length, type, 13 bytes and CRC
        return [.. png[..AfterHeader], .. chunk, .. png[AfterHeader..]];
    }

    // The JPEG with its JFIF density set: the APP0 segment right after SOI.
    private static byte[] WithDensity(byte[] jpeg, byte units, int x, int y)
    {
        byte[] copy = [.. jpeg];
        Assert.True(copy[2] == 0xFF && copy[3] == 0xE0 && copy.AsSpan(6, 5).SequenceEqual("JFIF\0"u8));
        copy[13] = units;
        BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(14), (ushort)x);
        BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(16), (ushort)y);
        return copy;
    }
}
