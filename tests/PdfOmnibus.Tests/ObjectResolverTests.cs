using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;

namespace PdfOmnibus.Tests;

/// <summary>
/// Finding objects at their offsets and inside object streams (ISO 32000-1, 7.5.7), in files from Word,
/// Chromium, LibreOffice, Ghostscript and qpdf. Each fixture's JSON says what qpdf reads from it; it comes from
/// tools/fixtures/make_producer_fixtures.py.
/// </summary>
public partial class ObjectResolverTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "producers");

    public static TheoryData<string> Producers() => [.. Directory.GetFiles(Folder, "*.pdf").Select(file => Path.GetFileNameWithoutExtension(file)!).Order()];

    [GeneratedRegex(@"^(\d+) (\d+) R$")]
    private static partial Regex ReferencePattern();

    [Theory]
    [MemberData(nameof(Producers))]
    public void Every_object_reads_as_qpdf_reads_it(string producer)
    {
        JsonElement expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, producer + ".json"))).RootElement;
        var resolver = new ObjectResolver(File.ReadAllBytes(Path.Combine(Folder, producer + ".pdf")));

        // Where each object is: at an offset, or in an object stream at an index.
        var qpdfXref = expected.GetProperty("xref").EnumerateObject().ToDictionary(
            entry => int.Parse(entry.Name, CultureInfo.InvariantCulture),
            entry => (entry.Value[0].GetString() == "offset" ? XrefKind.Offset : XrefKind.InObjectStream, entry.Value[1].GetInt64(), entry.Value[2].GetInt32()));
        var xref = resolver.CrossReference.Entries.Where(e => e.Value.Kind != XrefKind.Free)
            .ToDictionary(e => e.Key, e => (e.Value.Kind, e.Value.Value, e.Value.Generation));
        Assert.Equal(qpdfXref.OrderBy(e => e.Key), xref.OrderBy(e => e.Key));

        // Every object, value by value.
        int compared = 0;
        foreach (JsonProperty entry in expected.GetProperty("objects").EnumerateObject().Where(e => e.Name.StartsWith("obj:", StringComparison.Ordinal)))
        {
            Match reference = ReferencePattern().Match(entry.Name[4..]);
            PdfObject? value = resolver.Resolve(new PdfReference(int.Parse(reference.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(reference.Groups[2].Value, CultureInfo.InvariantCulture)));
            if (entry.Value.TryGetProperty("stream", out JsonElement stream))
            {
                AssertSame(stream.GetProperty("dict"), Assert.IsType<PdfStream>(value).Dictionary, entry.Name);
            }
            else
            {
                AssertSame(entry.Value.GetProperty("value"), value, entry.Name);
            }

            compared++;
        }

        Assert.Equal(qpdfXref.Count, compared);

        // Every stream qpdf can decode decodes to the same bytes.
        foreach (JsonProperty stream in expected.GetProperty("streams").EnumerateObject())
        {
            var data = (PdfStream)resolver.Resolve(new PdfReference(int.Parse(stream.Name, CultureInfo.InvariantCulture), 0))!;
            Assert.True(stream.Value.GetString() == Convert.ToHexStringLower(SHA256.HashData(data.GetDecodedData())), $"stream {stream.Name}");
        }

        // The trailer, and the pages it leads to.
        JsonElement trailer = expected.GetProperty("objects").GetProperty("trailer").GetProperty("value");
        foreach (string key in new[] { "Root", "Info", "ID", "Size" })
        {
            if (trailer.TryGetProperty("/" + key, out JsonElement value))
            {
                AssertSame(value, resolver.Trailer[key], "trailer /" + key);
            }
        }

        var pages = (PdfDictionary)resolver.Resolve(((PdfDictionary)resolver.Resolve(resolver.Trailer["Root"])!)["Pages"])!;
        Assert.Equal(expected.GetProperty("pages").GetInt32(), ((PdfInteger)pages["Count"]!).Value);
    }

    [Fact]
    public void The_fixtures_cover_object_streams_and_hybrid_files()
    {
        int InObjectStreams(string producer) => new ObjectResolver(File.ReadAllBytes(Path.Combine(Folder, producer + ".pdf")))
            .CrossReference.Entries.Count(e => e.Value.Kind == XrefKind.InObjectStream);

        Assert.All(new[] { "word", "ghostscript", "qpdf-objstm" }, producer => Assert.True(InObjectStreams(producer) > 20, producer));
        Assert.Equal(0, InObjectStreams("chromium"));    // a classic table
        Assert.Equal(0, InObjectStreams("libreoffice")); // a classic table, with indirect /Length values
        Assert.True(File.ReadAllBytes(Path.Combine(Folder, "word.pdf")).AsSpan().IndexOf("/XRefStm"u8) >= 0, "Word writes a hybrid file");
    }

    // qpdf's JSON (version 2): null, booleans, numbers, "/Name", "u:text", "b:hex", "12 0 R", arrays, and
    // dictionaries keyed "/Key". A null value in a dictionary is the same as no entry (7.3.7).
    internal static void AssertSame(JsonElement expected, PdfObject? actual, string path)
    {
        switch (expected.ValueKind)
        {
            case JsonValueKind.Null:
                Assert.True(actual is null or PdfNull, $"{path}: expected null, got {actual}");
                break;
            case JsonValueKind.True or JsonValueKind.False:
                Assert.True(actual is PdfBoolean b && b.Value == expected.GetBoolean(), $"{path}: expected {expected}, got {actual}");
                break;
            case JsonValueKind.Number when expected.GetRawText().AsSpan().IndexOfAny('.', 'e', 'E') >= 0:
                Assert.True(actual is PdfReal real && Math.Abs(real.Value - expected.GetDouble()) < 1e-9, $"{path}: expected the real {expected}, got {actual}");
                break;
            case JsonValueKind.Number:
                Assert.True(actual is PdfInteger integer && integer.Value == expected.GetInt64(), $"{path}: expected the integer {expected}, got {actual}");
                break;
            case JsonValueKind.String:
                string text = expected.GetString()!;
                Match reference = ReferencePattern().Match(text);
                if (text.StartsWith("u:", StringComparison.Ordinal))
                {
                    Assert.True(actual is PdfString s && s.ToText() == text[2..], $"{path}: expected the text {text}, got {(actual as PdfString)?.ToText() ?? actual?.ToString()}");
                }
                else if (text.StartsWith("b:", StringComparison.Ordinal))
                {
                    Assert.True(actual is PdfString s && Convert.ToHexStringLower(s.Bytes) == text[2..], $"{path}: expected the bytes {text}, got {actual}");
                }
                else if (text.StartsWith('/'))
                {
                    Assert.True(actual is PdfName name && name.Value == text[1..], $"{path}: expected the name {text}, got {actual}");
                }
                else if (reference.Success)
                {
                    Assert.True(actual is PdfReference r && r.ObjectNumber == int.Parse(reference.Groups[1].Value, CultureInfo.InvariantCulture)
                        && r.Generation == int.Parse(reference.Groups[2].Value, CultureInfo.InvariantCulture), $"{path}: expected {text}, got {actual}");
                }
                else
                {
                    Assert.Fail($"{path}: a qpdf value this test doesn't know: {text}");
                }

                break;
            case JsonValueKind.Array:
                var array = Assert.IsType<PdfArray>(actual);
                Assert.True(expected.GetArrayLength() == array.Count, $"{path}: expected {expected.GetArrayLength()} items, got {array.Count}");
                int i = 0;
                foreach (PdfObject item in array)
                {
                    AssertSame(expected[i], item, $"{path}[{i}]");
                    i++;
                }

                break;
            case JsonValueKind.Object:
                var dictionary = Assert.IsType<PdfDictionary>(actual);
                var entries = expected.EnumerateObject().Where(e => e.Value.ValueKind != JsonValueKind.Null).ToList();
                Assert.Equal(entries.Select(e => e.Name[1..]).Order(StringComparer.Ordinal), dictionary.Select(e => e.Key.Value).Order(StringComparer.Ordinal));
                foreach (JsonProperty entry in entries)
                {
                    AssertSame(entry.Value, dictionary[entry.Name[1..]], $"{path} {entry.Name}");
                }

                break;
            default:
                Assert.Fail($"{path}: unexpected JSON {expected}");
                break;
        }
    }

    // ---------------------------------------------------------------- handmade files

    // A PDF 1.5 file: the direct objects at offsets, the packed ones in object stream 9, all found through
    // a cross-reference stream (object 10, /W [1 4 2]). index gives the index the cross-reference states.
    private static byte[] Build((int Number, string Body)[] direct, (int Number, string Body)[] packed, Func<int, int>? index = null)
    {
        var header = new StringBuilder();
        var objects = new StringBuilder();
        foreach (var (number, body) in packed)
        {
            header.Append(CultureInfo.InvariantCulture, $"{number} {objects.Length} ");
            objects.Append(body).Append('\n');
        }

        var file = new StringBuilder("%PDF-1.5\n");
        var rows = new Dictionary<int, (int Type, int Field2, int Field3)>();
        foreach (var (number, body) in direct)
        {
            rows[number] = (1, file.Length, 0);
            file.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{body}\nendobj\n");
        }

        string data = header.ToString() + objects;
        rows[9] = (1, file.Length, 0);
        file.Append(CultureInfo.InvariantCulture, $"9 0 obj\n<< /Type /ObjStm /N {packed.Length} /First {header.Length} /Length {data.Length} >>\nstream\n{data}\nendstream\nendobj\n");
        for (int i = 0; i < packed.Length; i++)
        {
            rows[packed[i].Number] = (2, 9, index?.Invoke(i) ?? i);
        }

        int xref = file.Length;
        rows[10] = (1, xref, 0);
        var table = new StringBuilder();
        for (int number = 0; number <= 10; number++)
        {
            var (type, field2, field3) = rows.GetValueOrDefault(number, (0, 0, number == 0 ? 65535 : 0));
            table.Append((char)type).Append((char)(field2 >> 24)).Append((char)((field2 >> 16) & 0xFF)).Append((char)((field2 >> 8) & 0xFF)).Append((char)(field2 & 0xFF))
                .Append((char)(field3 >> 8)).Append((char)(field3 & 0xFF));
        }

        file.Append(CultureInfo.InvariantCulture, $"10 0 obj\n<< /Type /XRef /Size 11 /W [1 4 2] /Root 1 0 R /Length {table.Length} >>\nstream\n{table}\nendstream\nendobj\n");
        file.Append(CultureInfo.InvariantCulture, $"startxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(file.ToString());
    }

    [Fact]
    public void Objects_come_out_of_an_object_stream()
    {
        byte[] file = Build([(1, "<< /Type /Catalog /Pages 2 0 R >>")],
            [(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"), (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>"), (4, "(Text)"), (5, "42")]);
        var resolver = new ObjectResolver(file);

        var pages = (PdfDictionary)resolver.Resolve(new PdfReference(2, 0))!;
        Assert.Equal(1, ((PdfInteger)pages["Count"]!).Value);
        Assert.Equal("Text", ((PdfString)resolver.Resolve(new PdfReference(4, 0))!).ToText());
        Assert.Equal(42, ((PdfInteger)resolver.Resolve(new PdfReference(5, 0))!).Value);
        var page = (PdfDictionary)resolver.Resolve(((PdfArray)pages["Kids"]!).First())!;
        Assert.Equal(792, ((PdfInteger)((PdfArray)page["MediaBox"]!).Last()).Value);
        Assert.Same(pages, resolver.Resolve(new PdfReference(2, 0))); // parsed once, then kept
    }

    [Fact]
    public void A_wrong_index_in_the_cross_reference_is_looked_up_by_number()
    {
        byte[] file = Build([(1, "<< /Type /Catalog >>")], [(2, "(two)"), (3, "(three)")], index: i => 1 - i); // indices swapped
        var resolver = new ObjectResolver(file);

        Assert.Equal("two", ((PdfString)resolver.Resolve(new PdfReference(2, 0))!).ToText());
        Assert.Equal("three", ((PdfString)resolver.Resolve(new PdfReference(3, 0))!).ToText());
    }

    [Fact]
    public void References_to_nothing_resolve_to_null()
    {
        var resolver = new ObjectResolver(Build([(1, "<< /Type /Catalog >>")], [(2, "(two)")]));

        Assert.Null(resolver.Resolve(new PdfReference(5, 0)));  // free in the cross-reference
        Assert.Null(resolver.Resolve(new PdfReference(50, 0))); // not in it at all
        Assert.Null(resolver.Resolve(new PdfReference(1, 3)));  // another generation
        Assert.Null(resolver.Resolve(new PdfReference(2, 1)));  // objects in object streams have generation 0
        Assert.Equal("x", ((PdfString)resolver.Resolve((PdfObject)PdfString.FromText("x"))!).ToText()); // not a reference: itself
    }

    [Fact]
    public void A_stream_whose_length_refers_to_itself_still_reads()
    {
        // /Length 1 0 R inside object 1: resolving the length would need the object being parsed.
        var resolver = new ObjectResolver(Build([(1, "<< /Length 1 0 R >>\nstream\nabc\nendstream")], [(2, "(two)")]));

        Assert.Equal("abc"u8.ToArray(), ((PdfStream)resolver.Resolve(new PdfReference(1, 0))!).GetDecodedData());
    }

    [Fact]
    public void An_entry_pointing_into_something_that_is_not_an_object_stream_is_null()
    {
        // Object 3 claims to live in object 1, which is a dictionary.
        byte[] file = Build([(1, "<< /Type /Catalog >>")], [(2, "(two)")]);
        string text = Encoding.Latin1.GetString(file);
        int xrefStream = text.LastIndexOf("10 0 obj", StringComparison.Ordinal);
        int rows = text.IndexOf("stream\n", xrefStream, StringComparison.Ordinal) + "stream\n".Length;
        file[rows + (3 * 7)] = 2;     // object 3: type 2
        file[rows + (3 * 7) + 4] = 1; // in "object stream" 1

        Assert.Null(new ObjectResolver(file).Resolve(new PdfReference(3, 0)));
    }
}
