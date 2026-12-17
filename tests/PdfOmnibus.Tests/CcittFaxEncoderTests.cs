using PdfOmnibus.Images.Ccitt;

namespace PdfOmnibus.Tests;

/// <summary>
/// The Group 4 (ITU-T T.6) coder: it codes the fixture pictures to the very bytes libtiff codes them to (so libtiff
/// reads them back), and random pictures of awkward widths come back from the decoder sample for sample, whichever
/// value is black.
/// </summary>
public class CcittFaxEncoderTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ccitt");

    [Theory]
    [InlineData("page", 301, 97)]
    [InlineData("noise", 64, 40)]
    [InlineData("runs", 2700, 212)]
    [InlineData("wide", 5400, 4)]
    public void Pictures_are_coded_as_libtiff_codes_them(string name, int width, int height)
    {
        byte[] samples = File.ReadAllBytes(Path.Combine(Folder, name + ".raw"));

        byte[] coded = CcittFaxEncoder.Encode(samples, width, height, blackIs1: false);

        Assert.Equal(File.ReadAllBytes(Path.Combine(Folder, name + "-libtiff-g4.bin")), coded);
    }

    [Theory]
    [InlineData(1, 0.5, false)]
    [InlineData(7, 0.3, true)]
    [InlineData(8, 0.5, false)]
    [InlineData(9, 0.05, false)]
    [InlineData(65, 0.5, true)]
    [InlineData(300, 0.02, false)]
    [InlineData(300, 0.98, true)]
    [InlineData(2561, 0.001, false)]
    public void Random_pictures_come_back_from_the_decoder(int width, double density, bool blackIs1)
    {
        var random = new Random(width);
        int height = 37, stride = (width + 7) / 8;
        byte[] samples = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            // Runs of either color, some rows copying the one above with small shifts, as scans have them.
            bool black = false;
            for (int x = 0; x < width; x++)
            {
                if (y > 0 && y % 3 != 0)
                {
                    int from = Math.Clamp(x + random.Next(-1, 2), 0, width - 1);
                    black = Bit(samples, ((y - 1) * stride * 8) + from) == (blackIs1 ? 1 : 0);
                }
                else if (random.NextDouble() < density)
                {
                    black = !black;
                }

                if (black == blackIs1)
                {
                    samples[(y * stride) + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                }
            }
        }

        byte[] coded = CcittFaxEncoder.Encode(samples, width, height, blackIs1);
        byte[] decoded = CcittFaxDecoder.Decode(coded, new CcittFaxParameters { K = -1, Columns = width, Rows = height, BlackIs1 = blackIs1 }, out int rows);

        Assert.Equal(height, rows);
        Assert.Equal(samples, decoded);
    }

    // Padding bits don't matter; no rows give EOFB alone.
    [Fact]
    public void Padding_is_ignored_and_no_rows_give_EOFB_alone()
    {
        byte[] clean = [0b1111_0000, 0b0000_1111], padded = [0b1111_0111, 0b0000_1111];

        Assert.Equal(CcittFaxEncoder.Encode(clean, 5, 2, blackIs1: false), CcittFaxEncoder.Encode(padded, 5, 2, blackIs1: false));
        Assert.Equal([0x00, 0x10, 0x01], CcittFaxEncoder.Encode([], 10, 0, blackIs1: false));
    }

    private static int Bit(byte[] data, int position) => (data[position >> 3] >> (7 - (position & 7))) & 1;
}
