using System.Text;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

public class ObjectSerializationTests
{
    [Theory]
    [InlineData("Type", "/Type")]
    [InlineData("A B", "/A#20B")]
    [InlineData("a#b", "/a#23b")]
    [InlineData("(x)/y", "/#28x#29#2Fy")]
    [InlineData("Café", "/Caf#C3#A9")]
    public void Name_escapes_special_characters(string value, string expected) =>
        Assert.Equal(expected, new PdfName(value).ToString());

    [Theory]
    [InlineData(1.5, "1.5")]
    [InlineData(0.1, "0.1")]
    [InlineData(100, "100")]
    [InlineData(-3.25, "-3.25")]
    [InlineData(595.2755905, "595.27559")]
    [InlineData(0.00001, "0.00001")]
    [InlineData(-0.0000001, "0")]
    [InlineData(1e20, "100000000000000000000")]
    public void Real_never_uses_exponent_notation(double value, string expected) =>
        Assert.Equal(expected, new PdfReal(value).ToString());

    [Fact]
    public void Real_rejects_infinity() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfReal(double.PositiveInfinity).ToString());

    [Fact]
    public void Literal_string_escapes_parentheses_backslash_and_control_bytes()
    {
        var bytes = Encoding.Latin1.GetBytes("a(b)c\\\ndé");
        Assert.Equal(@"(a\(b\)c\\\nd\351)", new PdfString(bytes).ToString());
    }

    [Fact]
    public void Hex_string_writes_two_digits_per_byte() =>
        Assert.Equal("<48690A>", new PdfString([0x48, 0x69, 0x0A], PdfStringFormat.Hexadecimal).ToString());

    [Fact]
    public void Text_string_stays_ascii_when_possible() =>
        Assert.Equal("(Hello)", PdfString.FromText("Hello").ToString());

    [Fact]
    public void Text_string_uses_utf16be_with_bom_for_non_ascii() =>
        Assert.Equal("<FEFF00E9>", PdfString.FromText("é").ToString());

    [Theory]
    [InlineData("Hello")]
    [InlineData("Café")]
    [InlineData("مرحبا")]
    public void Text_string_decodes_back(string text) =>
        Assert.Equal(text, PdfString.FromText(text).ToText());

    [Fact]
    public void Text_string_decodes_utf8_with_bom() =>
        Assert.Equal("é", new PdfString([0xEF, 0xBB, 0xBF, 0xC3, 0xA9]).ToText());

    [Fact]
    public void Array_separates_items_with_spaces() =>
        Assert.Equal("[1 2.5 /X true null]", new PdfArray(
            new PdfInteger(1), new PdfReal(2.5), new PdfName("X"), PdfBoolean.True, PdfNull.Instance).ToString());

    [Fact]
    public void Dictionary_keeps_insertion_order()
    {
        var dictionary = new PdfDictionary
        {
            ["Type"] = new PdfName("Catalog"),
            ["Count"] = new PdfInteger(3),
        };
        Assert.Equal("<< /Type /Catalog /Count 3 >>", dictionary.ToString());
    }

    [Fact]
    public void Dictionary_treats_null_as_missing()
    {
        var dictionary = new PdfDictionary { ["A"] = new PdfInteger(1) };
        dictionary["A"] = PdfNull.Instance;
        Assert.False(dictionary.ContainsKey("A"));
        Assert.Equal("<< >>", dictionary.ToString());
    }

    [Fact]
    public void Reference_is_written_as_number_generation_R()
    {
        var table = new PdfObjectTable();
        table.Add(new PdfInteger(1));
        var reference = table.Add(new PdfDictionary());
        Assert.Equal("2 0 R", reference.ToString());
    }

    [Fact]
    public void Stream_writes_length_and_data()
    {
        var stream = new PdfStream(Encoding.ASCII.GetBytes("BT ET"));
        Assert.Equal("<< /Length 5 >>\nstream\nBT ET\nendstream", stream.ToString());
    }

    [Fact]
    public void Stream_cannot_be_written_inline()
    {
        var array = new PdfArray(new PdfStream([1, 2, 3]));
        Assert.Throws<InvalidOperationException>(() => array.ToString());
    }

    [Fact]
    public void Flate_compression_round_trips_and_sets_filter()
    {
        var original = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("BT /F1 12 Tf (abc) Tj ET\n", 50)));
        var stream = new PdfStream(original);
        stream.CompressFlate();

        Assert.True(stream.Data.Length < original.Length);
        Assert.Equal(new PdfName("FlateDecode"), stream.Dictionary["Filter"]);

        using var zlib = new System.IO.Compression.ZLibStream(
            new MemoryStream(stream.Data), System.IO.Compression.CompressionMode.Decompress);
        using var decompressed = new MemoryStream();
        zlib.CopyTo(decompressed);
        Assert.Equal(original, decompressed.ToArray());
    }
}
