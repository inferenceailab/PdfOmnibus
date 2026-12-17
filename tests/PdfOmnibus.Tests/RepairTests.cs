using System.Globalization;
using System.Text;
using System.Text.Json;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;

namespace PdfOmnibus.Tests;

/// <summary>
/// Opening damaged files the way viewers do: rebuilding the cross-reference by scanning for objects, and
/// strict mode for when damage should be an error (ISO 32000-1, 7.5). The damaged fixtures come from
/// tools/fixtures/make_damaged_fixtures.py, with what qpdf and pypdf make of them.
/// </summary>
public class RepairTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private static JsonElement Expected => JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures, "damaged", "expected.json"))).RootElement;

    // What each repair must say, at least.
    private static readonly Dictionary<string, string> Warning = new()
    {
        ["shifted-offsets.pdf"] = "objects weren't where the cross-reference said",
        ["no-startxref.pdf"] = "rebuilt by scanning the file",
        ["no-xref.pdf"] = "No trailer found while scanning the file",
        ["wrong-startxref.pdf"] = "rebuilt by scanning the file",
        ["broken-page.pdf"] = "Object 10 can't be read",
    };

    public static TheoryData<string> Damaged() => [.. Expected.EnumerateObject().Select(f => f.Name)];

    [Theory]
    [MemberData(nameof(Damaged))]
    public void Damaged_files_open_as_qpdf_repairs_them(string file)
    {
        JsonElement expected = Expected.GetProperty(file);
        JsonElement qpdf = expected.GetProperty("qpdf");
        PdfDocument original = PdfDocument.Open(Path.Combine(Fixtures, expected.GetProperty("from").GetString()!));

        PdfDocument document = PdfDocument.Open(Path.Combine(Fixtures, "damaged", file));

        Assert.Equal(qpdf.GetProperty("pages").GetInt32(), document.Pages.Count);
        Assert.Equal(qpdf.GetProperty("title").GetString(), document.Info.Title);
        Assert.Equal(original.Pages.Take(document.Pages.Count).Select(p => (p.Width, p.Height)), document.Pages.Select(p => (p.Width, p.Height)));
        Assert.Contains(document.Warnings, w => w.Contains(Warning[file], StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Damaged))]
    public void Repaired_files_have_every_object_of_the_original(string file)
    {
        // Every object qpdf read from the sound file is the same in the repaired one, except the broken page.
        string from = Expected.GetProperty(file).GetProperty("from").GetString()!;
        JsonElement objects = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures, Path.ChangeExtension(from, ".json")))).RootElement.GetProperty("objects");
        var resolver = new ObjectResolver(File.ReadAllBytes(Path.Combine(Fixtures, "damaged", file)));

        foreach (JsonProperty entry in objects.EnumerateObject().Where(e => e.Name.StartsWith("obj:", StringComparison.Ordinal)))
        {
            string[] parts = entry.Name[4..].Split(' ');
            var reference = new PdfReference(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture));
            PdfObject? value = resolver.Resolve(reference);
            if (file == "broken-page.pdf" && reference.ObjectNumber == 10)
            {
                Assert.Null(value);
            }
            else if (entry.Value.TryGetProperty("stream", out JsonElement stream))
            {
                ObjectResolverTests.AssertSame(stream.GetProperty("dict"), Assert.IsType<PdfStream>(value).Dictionary, entry.Name);
            }
            else
            {
                ObjectResolverTests.AssertSame(entry.Value.GetProperty("value"), value, entry.Name);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Damaged))]
    public void Strict_mode_makes_damage_an_error(string file) =>
        Assert.Throws<PdfParseException>(() => PdfDocument.Open(Path.Combine(Fixtures, "damaged", file), new PdfOpenOptions { Strict = true }));

    public static TheoryData<string> Sound() =>
        [.. new[] { "producers", "xref", "pages" }.SelectMany(folder => Directory.GetFiles(Path.Combine(Fixtures, folder), "*.pdf"))
            .Select(path => Path.GetRelativePath(Fixtures, path).Replace('\\', '/')).Order()];

    [Theory]
    [MemberData(nameof(Sound))]
    public void Sound_files_give_no_warnings(string file)
    {
        // Strict and lenient read the same; every object loads without a warning.
        byte[] data = File.ReadAllBytes(Path.Combine(Fixtures, file));
        PdfDocument document = PdfDocument.Open(data);
        foreach (var (reference, _) in document.Objects.Entries)
        {
            document.Objects.Resolve(reference);
        }

        Assert.Empty(document.Warnings);
        Assert.Equal(document.Pages.Count, PdfDocument.Open(data, new PdfOpenOptions { Strict = true }).Pages.Count);
    }

    // ---------------------------------------------------------------- scanning

    // Objects, then whatever tail, with no cross-reference at all.
    private static byte[] Objects(string text) => Encoding.Latin1.GetBytes("%PDF-1.7\n" + text);

    [Fact]
    public void A_scan_skips_stream_data_and_keeps_the_last_copy_of_an_object()
    {
        byte[] file = Objects(
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n" +
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n" +
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Contents 4 0 R >>\nendobj\n" +
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 300] /Contents 4 0 R >>\nendobj\n" +              // a later copy: it wins
            "4 0 obj\n<< /Length 47 >>\nstream\n3 0 obj << /Type /Page /MediaBox [0 0 1 1] >>\nendstream\nendobj\n"); // later still, but data

        PdfDocument document = PdfDocument.Open(file);

        Assert.Equal((200.0, 300.0), (Assert.Single(document.Pages).Width, document.Pages[0].Height));
        Assert.Contains(document.Warnings, w => w.Contains("No trailer found", StringComparison.Ordinal));
    }

    [Fact]
    public void A_scan_reads_object_streams_and_cross_reference_streams()
    {
        // The catalog and pages live in an object stream; the trailer is a cross-reference stream's dictionary.
        string packed = "<< /Type /Catalog /Pages 2 0 R >> << /Type /Pages /Kids [3 0 R] /Count 1 >>";
        string header = "1 0 2 34 ";
        string data = header + packed;
        byte[] file = Objects(
            $"5 0 obj\n<< /Type /ObjStm /N 2 /First {header.Length} /Length {data.Length} >>\nstream\n{data}\nendstream\nendobj\n" +
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 50 70] >>\nendobj\n" +
            "6 0 obj\n<< /Title (From the scan) >>\nendobj\n" +
            "7 0 obj\n<< /Type /XRef /Size 8 /W [1 1 1] /Root 1 0 R /Info 6 0 R /Length 0 >>\nstream\n\nendstream\nendobj\n" +
            "startxref\n999\n%%EOF\n"); // points nowhere

        PdfDocument document = PdfDocument.Open(file);

        Assert.Equal((50.0, 70.0), (Assert.Single(document.Pages).Width, document.Pages[0].Height));
        Assert.Equal("From the scan", document.Info.Title);
    }

    [Fact]
    public void Words_that_contain_keywords_are_not_keywords()
    {
        // "endobj", "/stream", "objective" and "1 0 objection" must not start objects or skip data.
        byte[] file = Objects(
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R /Note (objective) /stream true >>\nendobj\n" +
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 /Text (1 0 objection) >>\nendobj\n" +
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 10 20] >>\nendobj\n");

        CrossReference scanned = CrossReference.Scan(file);

        Assert.Equal([1, 2, 3], scanned.Entries.Keys.Order());
        Assert.Equal(new PdfReference(1, 0), scanned.Trailer["Root"]);
    }

    [Fact]
    public void A_catalog_given_inline_in_the_trailer_is_used()
    {
        // No cross-reference, and a trailer with the catalog itself instead of a reference to it (pdf.js issue 9105).
        byte[] file = Objects(
            "1 0 obj\n<< /Type /Pages /Kids [2 0 R] /Count 1 >>\nendobj\n" +
            "2 0 obj\n<< /Type /Page /Parent 1 0 R /MediaBox [0 0 30 40] >>\nendobj\n" +
            "trailer\n<< /Root << /Pages 1 0 R >> >>\n");

        Assert.Equal(30.0, Assert.Single(PdfDocument.Open(file).Pages).Width);
    }

    [Fact]
    public void A_root_the_cross_reference_calls_free_is_found_by_scanning()
    {
        // The table lists the catalog, object 1, as free (pdf.js issue 18986 has rows shifted that way).
        string objects = "%PDF-1.7\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n";
        int pages = objects.Length;
        objects += "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n";
        int page = objects.Length;
        objects += "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 50 60] >>\nendobj\n";
        int xref = objects.Length;
        byte[] file = Encoding.Latin1.GetBytes(objects + "xref\n0 4\n0000000000 65535 f\r\n0000000000 65535 f\r\n"
            + $"{pages:D10} 00000 n\r\n{page:D10} 00000 n\r\ntrailer\n<< /Size 4 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");

        PdfDocument document = PdfDocument.Open(file);

        Assert.Equal(50.0, Assert.Single(document.Pages).Width);
        Assert.Contains(document.Warnings, w => w.Contains("/Root leads nowhere", StringComparison.Ordinal));
        Assert.Throws<PdfParseException>(() => PdfDocument.Open(file, new PdfOpenOptions { Strict = true }));
    }

    [Fact]
    public void A_file_with_nothing_to_find_is_an_error()
    {
        Assert.Throws<PdfParseException>(() => PdfDocument.Open(Objects("no objects here\n")));
        Assert.Throws<PdfParseException>(() => PdfDocument.Open(Objects("1 0 obj\n<< /Type /Pages /Kids [] >>\nendobj\n"))); // no catalog
    }
}
