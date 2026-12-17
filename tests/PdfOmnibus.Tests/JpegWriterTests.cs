using PdfOmnibus.Images.Jpeg;

namespace PdfOmnibus.Tests;

/// <summary>
/// JPEG written from DCT coefficients (ITU-T T.81): every test image, progressive ones included, comes back
/// coefficient for coefficient as one baseline scan; only the markers that say how the samples are coded stay; a
/// 16-bit quantization step makes the frame extended sequential; and the forward DCT undoes the inverse.
/// </summary>
public class JpegWriterTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "jpeg-decode");

    public static TheoryData<string> Images() => JpegDecoderTests.Images();

    private static JpegImage Load(string name) => JpegImage.Read(File.ReadAllBytes(Path.Combine(Folder, name + ".jpg")));

    [Theory]
    [MemberData(nameof(Images))]
    public void Images_come_back_coefficient_for_coefficient(string name)
    {
        JpegImage image = Load(name);
        byte[] written = JpegWriter.Write(image);
        JpegImage again = JpegImage.Read(written);

        Assert.False(again.Progressive);
        Assert.Equal((image.Width, image.Height), (again.Width, again.Height));
        Assert.Equal(image.Components.Select(c => (c.Id, c.H, c.V, c.QuantizationTable)), again.Components.Select(c => (c.Id, c.H, c.V, c.QuantizationTable)));
        for (int c = 0; c < image.Components.Count; c++)
        {
            Assert.Equal(image.Components[c].Coefficients, again.Components[c].Coefficients);
            Assert.Equal(image.QuantizationTables[image.Components[c].QuantizationTable], again.QuantizationTables[again.Components[c].QuantizationTable]);
        }

        Assert.Equal(image.AdobeTransform, again.AdobeTransform);
        Assert.Equal(image.ToSamples(), again.ToSamples());
        Assert.Equal(0xC0, written[Marker(written, 0xC0) + 1]); // baseline
    }

    // EXIF (with its thumbnail), XMP, ICC profiles and comments can hold a copy or a description of the picture.
    [Fact]
    public void Only_the_markers_that_say_how_samples_are_coded_are_written()
    {
        byte[] source = File.ReadAllBytes(Path.Combine(Folder, "cmyk.jpg"));
        byte[] exif = [0xFF, 0xE1, 0x00, 0x0D, .. "Exif\0\0thumb"u8];
        byte[] comment = [0xFF, 0xFE, 0x00, 0x08, .. "secret"u8];
        byte[] data = [.. source[..2], .. exif, .. comment, .. source[2..]];

        byte[] written = JpegWriter.Write(JpegImage.Read(data));

        var markers = Markers(written).ToList();
        Assert.DoesNotContain(0xE1, markers);
        Assert.DoesNotContain(0xFE, markers);
        Assert.Contains(0xEE, markers); // Adobe's APP14: CMYK, no transform
        Assert.Equal(-1, written.AsSpan().IndexOf("secret"u8));
        Assert.Equal(-1, written.AsSpan().IndexOf("thumb"u8));
    }

    // A JFIF 1.02 segment can hold an RGB thumbnail, and Adobe's any bytes after its twelve: both are written anew,
    // JFIF's version, units and densities with a 0 × 0 thumbnail, Adobe's twelve bytes alone.
    [Fact]
    public void Jfif_and_Adobe_segments_are_written_anew_without_what_follows_them()
    {
        byte[] source = File.ReadAllBytes(Path.Combine(Folder, "rgb-444.jpg"));
        int jfifLength = (source[4] << 8) | source[5];
        byte[] jfif = [.. "JFIF\0"u8, 1, 2, 1, 0, 72, 0, 72, 2, 2, .. Enumerable.Repeat((byte)0xAB, 12)];
        byte[] adobe = [.. "Adobe"u8, 0, 100, 0, 0, 0, 0, 1, .. "extra"u8];
        byte[] data =
        [
            0xFF, 0xD8, 0xFF, 0xE0, 0, (byte)(jfif.Length + 2), .. jfif, 0xFF, 0xEE, 0, (byte)(adobe.Length + 2), .. adobe,
            .. source[(4 + jfifLength)..],
        ];

        byte[] written = JpegWriter.Write(JpegImage.Read(data));

        Assert.Equal([0xFF, 0xE0, 0, 16, .. "JFIF\0"u8, 1, 2, 1, 0, 72, 0, 72, 0, 0], written[2..20]);
        Assert.Equal([0xFF, 0xEE, 0, 14, .. "Adobe"u8, 0, 100, 0, 0, 0, 0, 1], written[20..36]);
        Assert.Equal(-1, written.AsSpan().IndexOf("extra"u8));
        Assert.Equal(-1, written.AsSpan().IndexOf(Enumerable.Repeat((byte)0xAB, 12).ToArray()));
    }

    // A quantization step over 255 needs a 16-bit table, which baseline doesn't allow: extended sequential (SOF1).
    [Fact]
    public void A_16_bit_quantization_step_makes_the_frame_extended_sequential()
    {
        JpegImage image = Load("gray");
        image.QuantizationTables[0]![63] = 300;

        byte[] written = JpegWriter.Write(image);
        JpegImage again = JpegImage.Read(written);

        Assert.Contains(0xC1, Markers(written));
        Assert.Equal(300, again.QuantizationTables[0]![63]);
        Assert.Equal(image.Components[0].Coefficients, again.Components[0].Coefficients);
    }

    // With every step 1, the forward transform of samples, transformed back, gives the samples within a level.
    [Fact]
    public void The_forward_transform_undoes_the_inverse()
    {
        var random = new Random(7);
        byte[] samples = new byte[64];
        random.NextBytes(samples);
        ushort[] steps = [.. Enumerable.Repeat((ushort)1, 64)];
        short[] coefficients = new short[64];
        byte[] back = new byte[64];

        JpegDct.Forward(samples, 0, 8, steps, coefficients);
        JpegDct.Inverse(coefficients, steps, back, 0, 8);

        Assert.All(samples.Zip(back), pair => Assert.InRange(pair.First - pair.Second, -1, 1));
    }

    private static int Marker(byte[] data, int code) => Enumerable.Range(0, data.Length - 1).First(i => data[i] == 0xFF && data[i + 1] == code);

    // The markers of the segments before the scan, in order.
    private static IEnumerable<int> Markers(byte[] data)
    {
        for (int at = 2; at + 3 < data.Length && data[at] == 0xFF;)
        {
            int marker = data[at + 1];
            yield return marker;
            if (marker == 0xDA)
            {
                yield break;
            }

            at += 2 + ((data[at + 2] << 8) | data[at + 3]);
        }
    }
}
