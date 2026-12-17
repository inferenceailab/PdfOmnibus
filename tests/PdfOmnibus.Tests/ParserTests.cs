using System.Text;
using System.Text.RegularExpressions;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Images;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// The object parser (ISO 32000-1, 7.3): values, references, indirect objects and streams, the
/// fallback for a wrong /Length, and every object PdfOmnibus's own writer produces.
/// </summary>
public class ParserTests
{
    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");

    private static PdfObject Parse(string text, Func<PdfReference, PdfObject?>? resolve = null) =>
        new PdfParser(Encoding.Latin1.GetBytes(text), resolve).ParseObject();

    [Fact]
    public void Lenient_parsing_skips_stray_delimiters_and_keys_that_are_not_names()
    {
        // A stray ")" and ">", an integer, an array and a dictionary where keys belong: real files have them.
        byte[] text = "<< /A 1 ) /B 2 > 7 /C [1 2] [/X] /D << /E 3 >> << /F 4 >> /G 5 >>"u8.ToArray();

        var dictionary = (PdfDictionary)new PdfParser(text, lenient: true).ParseObject();

        Assert.Equal(["A", "B", "C", "D", "G"], dictionary.Select(e => e.Key.Value));
        Assert.Equal(3, ((PdfInteger)((PdfDictionary)dictionary["D"]!)["E"]!).Value);
        Assert.Throws<PdfParseException>(() => new PdfParser(text).ParseObject()); // strict, the default
    }

    // ---------------------------------------------------------------- values

    [Fact]
    public void Simple_values()
    {
        Assert.Equal(42, ((PdfInteger)Parse("42")).Value);
        Assert.Equal(-0.5, ((PdfReal)Parse("-.5")).Value);
        Assert.Equal(new PdfName("Type"), Parse("/Type"));
        Assert.Same(PdfBoolean.True, Parse("true"));
        Assert.Same(PdfBoolean.False, Parse("false"));
        Assert.Same(PdfNull.Instance, Parse("null"));
    }

    [Fact]
    public void Strings_keep_their_form()
    {
        var literal = (PdfString)Parse("(a\\(b)");
        var hex = (PdfString)Parse("<616263>");
        Assert.Equal(("a(b", PdfStringFormat.Literal), (Encoding.Latin1.GetString(literal.Bytes), literal.Format));
        Assert.Equal(("abc", PdfStringFormat.Hexadecimal), (Encoding.Latin1.GetString(hex.Bytes), hex.Format));
    }

    [Theory]
    [InlineData("12 0 R", "12 0 R")]
    [InlineData("[1 0 R 2 3]", "[1 0 R 2 3]")]  // a reference, then two integers
    [InlineData("[1 2 3]", "[1 2 3]")]
    [InlineData("[1 2 R]", "[1 2 R]")]
    [InlineData("[1 2]", "[1 2]")]               // lookahead past the end of the array
    public void References_are_found_by_looking_ahead(string text, string written) =>
        Assert.Equal(written, Parse(text).ToString());

    [Fact]
    public void Arrays_and_dictionaries_nest()
    {
        var dictionary = (PdfDictionary)Parse("<< /Kids [<< /A [1 [2 (x)]] >> 3 0 R] /Count 2 >>");
        var kids = (PdfArray)dictionary["Kids"]!;
        Assert.Equal("<< /A [1 [2 (x)]] >>", kids[0].ToString());
        Assert.Equal(new PdfReference(3, 0), kids[1]);
        Assert.Equal(2, ((PdfInteger)dictionary["Count"]!).Value);
    }

    [Fact]
    public void A_key_without_a_value_is_dropped() =>
        Assert.Equal("<< /A 1 >>", Parse("<< /A 1 /B >>").ToString());

    [Theory]
    [InlineData("<< 1 2 >>")]     // a key must be a name
    [InlineData("[1 2")]          // unterminated
    [InlineData("obj")]           // not a value
    [InlineData("")]
    public void Malformed_objects_are_errors(string text) =>
        Assert.Throws<PdfParseException>(() => Parse(text));

    [Fact]
    public void Indirect_objects_carry_their_number()
    {
        var (reference, value) = new PdfParser(Encoding.ASCII.GetBytes("%junk\n12 3 obj\n<< /A 1 >>\nendobj\n")).ParseIndirectObject(6);
        Assert.Equal(new PdfReference(12, 3), reference);
        Assert.Equal("<< /A 1 >>", value.ToString());
        Assert.Throws<PdfParseException>(() => new PdfParser(Encoding.ASCII.GetBytes("12 0 R")).ParseIndirectObject(0));
    }

    // ---------------------------------------------------------------- streams

    private static PdfStream Stream(string text, Func<PdfReference, PdfObject?>? resolve = null) => (PdfStream)Parse(text, resolve);

    private static string Data(PdfStream stream) => Encoding.Latin1.GetString(stream.Data);

    [Theory]
    [InlineData("<< /Length 5 >>\nstream\nhello\nendstream")]
    [InlineData("<< /Length 5 >>stream\r\nhello\r\nendstream")] // CR LF after "stream" and before "endstream"
    [InlineData("<< /Length 5 >>\nstream\nhelloendstream")]     // no end-of-line before "endstream"
    public void Stream_data_is_length_bytes(string text) =>
        Assert.Equal("hello", Data(Stream(text)));

    [Fact]
    public void Length_wins_over_an_endstream_inside_the_data() =>
        Assert.Equal("a endstream b", Data(Stream("<< /Length 13 >>\nstream\na endstream b\nendstream")));

    [Fact]
    public void An_indirect_length_is_resolved()
    {
        PdfStream stream = Stream("<< /Length 7 0 R >>\nstream\nhello\nendstream",
            reference => reference == new PdfReference(7, 0) ? new PdfInteger(5) : null);
        Assert.Equal("hello", Data(stream));
    }

    [Theory]
    [InlineData("<< /Length 3 >>\nstream\nhello world\nendstream")]  // too short
    [InlineData("<< /Length 99 >>\nstream\nhello world\nendstream")] // past the end
    [InlineData("<< >>\nstream\nhello world\r\nendstream")]           // missing
    [InlineData("<< /Length 7 0 R >>\nstream\nhello world\nendstream")] // unresolvable
    public void A_wrong_length_falls_back_to_the_next_endstream(string text) =>
        Assert.Equal("hello world", Data(Stream(text)));

    [Fact]
    public void A_stream_without_endstream_is_an_error() =>
        Assert.Throws<PdfParseException>(() => Stream("<< /Length 3 >>\nstream\nhello"));

    [Fact]
    public void The_dictionary_is_kept_with_its_filter() =>
        Assert.Equal(new PdfName("FlateDecode"), Stream("<< /Length 1 /Filter /FlateDecode >>\nstream\nx\nendstream").Dictionary["Filter"]);

    // ---------------------------------------------------------------- everything PdfOmnibus writes

    [Fact]
    public void Every_object_PdfOmnibus_writes_parses_back()
    {
        PdfDocument document = RichDocument();
        using var file = new MemoryStream();
        document.Save(file);
        byte[] bytes = file.ToArray();

        // The writer's cross-reference table says where each object starts: "0000012345 00000 n".
        string text = Encoding.Latin1.GetString(bytes);
        int xref = int.Parse(Regex.Match(text, @"startxref\s+(\d+)\s+%%EOF\s*$").Groups[1].Value);
        MatchCollection entries = Regex.Matches(text[xref..], @"(\d{10}) (\d{5}) ([nf])");
        var parser = new PdfParser(bytes);
        int checkedObjects = 0;
        for (int number = 1; number < entries.Count; number++)
        {
            var (reference, value) = parser.ParseIndirectObject(int.Parse(entries[number].Groups[1].Value));
            Assert.Equal(new PdfReference(number, 0), reference);
            AssertSame(document.Objects.Resolve(reference), value, $"object {number}");
            checkedObjects++;
        }

        Assert.Equal(document.Objects.Count - 1, checkedObjects);
    }

    // A document that uses every kind of object the writer produces: text, an embedded font, an image,
    // opacity, a link, bookmarks, named destinations, page labels, viewer preferences, XMP.
    private static PdfDocument RichDocument()
    {
        var document = new PdfDocument();
        document.Info.Title = "Caf\x00E9 (menu)";
        PdfPage page = document.AddPage(), second = document.AddPage();
        PdfFont font = document.EmbedFont(File.ReadAllBytes(Path.Combine(Fonts, "PdfLibTest-Regular.ttf")));
        page.Content.DrawText(TextBlock.Create("AB aB", new TextStyle(font, 12) { Fallbacks = [StandardFont.Helvetica] }, 200), 72, 720);
        page.Content.SetOpacity(0.5).DrawImage(PdfImage.FromPixels(2, 1, DeviceColorSpace.DeviceRgb, [255, 0, 0, 0, 0, 255]), 72, 600, 40, 20);
        page.AddLink(72, 700, 50, 12, "https://example.com/a b");
        document.SetNamedDestination("second", Destination.Fit(second));
        document.Outline.Add("Second", Destination.Named("second")).Add("Top", Destination.At(second, top: 800));
        document.SetPageLabel(0, PageNumberStyle.LowerRoman);
        document.ViewerPreferences.DisplayDocTitle = true;
        document.OpenAction = Destination.Named("second");
        return document;
    }

    // Structural equality: same kinds and values; numbers to the writer's 5 decimals; null entries are absent.
    private static void AssertSame(PdfObject expected, PdfObject actual, string path)
    {
        switch (expected)
        {
            case PdfNumber number:
                Assert.True(actual is PdfNumber, $"{path}: expected a number, got {actual.GetType().Name}");
                Assert.Equal(number.ToDouble(), ((PdfNumber)actual).ToDouble(), precision: 5);
                break;
            case PdfString text:
                Assert.Equal(text.Bytes.ToArray(), Assert.IsType<PdfString>(actual).Bytes.ToArray());
                break;
            case PdfArray array:
                var parsedArray = Assert.IsType<PdfArray>(actual);
                Assert.Equal(array.Count, parsedArray.Count);
                for (int i = 0; i < array.Count; i++)
                {
                    AssertSame(array[i], parsedArray[i], $"{path}[{i}]");
                }

                break;
            case PdfDictionary dictionary:
                AssertSameDictionary(dictionary, Assert.IsType<PdfDictionary>(actual), path);
                break;
            case PdfStream stream:
                var parsedStream = Assert.IsType<PdfStream>(actual);
                AssertSameDictionary(stream.Dictionary, parsedStream.Dictionary, path);
                Assert.Equal(stream.Data, parsedStream.Data);
                break;
            default:
                Assert.Equal(expected, actual); // names, references, booleans, null
                break;
        }
    }

    private static void AssertSameDictionary(PdfDictionary expected, PdfDictionary actual, string path)
    {
        var keys = expected.Where(entry => entry.Value is not PdfNull).Select(entry => entry.Key.Value).Order().ToList();
        Assert.Equal(keys, actual.Select(entry => entry.Key.Value).Order().ToList());
        foreach (string key in keys)
        {
            AssertSame(expected[key]!, actual[key]!, $"{path}/{key}");
        }
    }
}
