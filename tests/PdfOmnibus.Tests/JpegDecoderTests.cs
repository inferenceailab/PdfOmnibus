using PdfOmnibus.Images.Jpeg;

namespace PdfOmnibus.Tests;

/// <summary>
/// The JPEG decoder (ITU-T T.81) against libjpeg: images tools/fixtures/make_jpeg_fixtures.py saved with Pillow, in
/// gray, color with each chroma subsampling, progressive, with restart markers and in CMYK, decoded to libjpeg's
/// samples within a level or two (its inverse DCT is an integer approximation, this one exact); and the coding
/// processes PdfOmnibus doesn't decode, refused by name.
/// </summary>
public class JpegDecoderTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "jpeg-decode");

    public static TheoryData<string> Images() =>
        [.. Directory.GetFiles(Folder, "*.jpg").Select(file => Path.GetFileNameWithoutExtension(file)).Order()];

    // Each component's samples within a level of libjpeg's: gray and CMYK as they come, color in YCbCr, before either
    // turns it into RGB.
    [Theory]
    [MemberData(nameof(Images))]
    public void Images_decode_to_libjpegs_samples_within_a_level(string name)
    {
        JpegImage image = JpegImage.Read(File.ReadAllBytes(Path.Combine(Folder, name + ".jpg")));
        string ycc = Path.Combine(Folder, name + ".ycc");
        bool color = File.Exists(ycc);
        byte[] expected = File.ReadAllBytes(color ? ycc : Path.Combine(Folder, name + ".raw"));
        byte[] samples = image.ToSamples(colorTransform: color ? 0 : null);
        if (name.StartsWith("cmyk", StringComparison.Ordinal))
        {
            // Pillow reads Adobe's CMYK inverted, as Photoshop writes it; DCTDecode gives the samples as they are.
            expected = [.. expected.Select(b => (byte)(255 - b))];
        }

        Assert.Equal((61, 45), (image.Width, image.Height));
        Assert.Equal(expected.Length, samples.Length);
        Assert.True(Worst(expected, samples) <= 1, $"{name}: worst {Worst(expected, samples)}");
    }

    // In RGB, the YCbCr levels' rounding grows by up to the conversion's largest factor, 1.772.
    [Theory]
    [MemberData(nameof(Images))]
    public void Color_images_decode_to_libjpegs_rgb_within_three_levels(string name)
    {
        if (!File.Exists(Path.Combine(Folder, name + ".ycc")))
        {
            return;
        }

        byte[] expected = File.ReadAllBytes(Path.Combine(Folder, name + ".raw"));
        byte[] samples = JpegImage.Read(File.ReadAllBytes(Path.Combine(Folder, name + ".jpg"))).ToSamples();
        Assert.True(Worst(expected, samples) <= 3, $"{name}: worst {Worst(expected, samples)}");
        Assert.True(expected.Zip(samples, (a, b) => (double)Math.Abs(a - b)).Average() < 0.05);
    }

    // Three components named R, G and B, without a JFIF or Adobe marker, are RGB, not YCbCr, as libjpeg and pdf.js read
    // them: the fixture's ids changed and its JFIF marker made another APPn.
    [Fact]
    public void Components_named_R_G_and_B_are_taken_for_rgb()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Folder, "rgb-444.jpg"));
        Assert.Equal(0xE0, data[3]);
        data[3] = 0xE1;
        int sof = Marker(data, 0xC0), sos = Marker(data, 0xDA);
        (data[sof + 10], data[sof + 13], data[sof + 16]) = ((byte)'R', (byte)'G', (byte)'B');
        (data[sos + 5], data[sos + 7], data[sos + 9]) = ((byte)'R', (byte)'G', (byte)'B');

        JpegImage image = JpegImage.Read(data);
        Assert.False(image.Transformed());
        Assert.Equal(JpegImage.Read(File.ReadAllBytes(Path.Combine(Folder, "rgb-444.jpg"))).ToSamples(colorTransform: 0), image.ToSamples());
    }

    // Coding processes PDF files rarely hold and PdfOmnibus doesn't decode, named in the exception: the frame's marker or
    // precision changed in a decodable file.
    [Theory]
    [InlineData(0xC9, 8, "Arithmetic-coded")]
    [InlineData(0xC3, 8, "Lossless")]
    [InlineData(0xC5, 8, "Hierarchical")]
    [InlineData(0xC0, 12, "12-bit")]
    public void Processes_PdfOmnibus_doesnt_decode_are_refused_by_name(int marker, int precision, string name)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Folder, "gray.jpg"));
        int sof = Array.FindIndex(data, 2, b => b == 0xC0) - 1;
        Assert.Equal(0xFF, data[sof]);
        data[sof + 1] = (byte)marker;
        data[sof + 4] = (byte)precision;

        var error = Assert.Throws<NotSupportedException>(() => JpegImage.Read(data));
        Assert.Contains(name, error.Message, StringComparison.Ordinal);
    }

    // A frame header claiming 65,535 × 65,535 samples is refused before anything that size is made.
    [Fact]
    public void A_size_past_what_PdfOmnibus_decodes_is_refused()
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Folder, "gray.jpg"));
        int sof = Array.FindIndex(data, 2, b => b == 0xC0) - 1;
        data[sof + 5] = data[sof + 6] = data[sof + 7] = data[sof + 8] = 0xFF;

        Assert.Contains("larger than PdfOmnibus decodes", Assert.Throws<NotSupportedException>(() => JpegImage.Read(data)).Message, StringComparison.Ordinal);
    }

    // Damaged data: cut short anywhere, or bytes changed, it decodes to something or fails with FormatException
    // (NotSupportedException where a change makes a frame of another process), never anything else.
    [Theory]
    [InlineData("rgb-420-progressive")]
    [InlineData("rgb-420-restarts")]
    [InlineData("cmyk")]
    public void Damaged_data_fails_with_FormatException(string name)
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Folder, name + ".jpg"));
        var random = new Random(name.Length);
        IEnumerable<byte[]> damaged = Enumerable.Range(1, original.Length / 7).Select(i => original[..(i * 7)])
            .Concat(Enumerable.Range(0, 300).Select(_ =>
            {
                byte[] copy = (byte[])original.Clone();
                for (int i = random.Next(1, 4); i > 0; i--)
                {
                    copy[random.Next(2, copy.Length)] = (byte)random.Next(256);
                }

                return copy;
            }));
        foreach (byte[] data in damaged)
        {
            try
            {
                JpegImage.Read(data).ToSamples();
            }
            catch (Exception error) when (error is FormatException or NotSupportedException)
            {
            }
        }
    }

    // Where the marker FF <code> starts.
    private static int Marker(byte[] data, int code) => Enumerable.Range(0, data.Length - 1).First(i => data[i] == 0xFF && data[i + 1] == code);

    private static int Worst(byte[] expected, byte[] actual) => expected.Zip(actual, (a, b) => Math.Abs(a - b)).Max();
}
