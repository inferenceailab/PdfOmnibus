using PdfOmnibus.Fonts;

namespace PdfOmnibus.Tests;

public class WinAnsiEncodingTests
{
    [Fact]
    public void Encodes_ascii_latin1_and_cp1252_extras() =>
        Assert.Equal(
            new byte[] { (byte)'A', 0xE9, 0x80, 0x97, 0x93 },
            WinAnsiEncoding.Encode("Aé€—“"));

    [Fact]
    public void Rejects_characters_outside_the_encoding()
    {
        var error = Assert.Throws<ArgumentException>(() => WinAnsiEncoding.Encode("سلام"));
        Assert.Contains("U+0633", error.Message);
    }
}
