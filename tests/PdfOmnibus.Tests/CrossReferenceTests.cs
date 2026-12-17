using System.Text;
using System.Text.Json;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;

namespace PdfOmnibus.Tests;

/// <summary>
/// Reading cross-reference tables and streams, trailers, incremental updates and hybrid files
/// (ISO 32000-1, 7.5.4–7.5.8). The fixtures come from tools/fixtures/make_xref_fixtures.py, with what qpdf
/// reads from them.
/// </summary>
public class CrossReferenceTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "xref");

    // An object by number, parsed where the cross-reference says it starts.
    private static PdfObject Resolve(byte[] file, CrossReference xref, PdfObject? value) => value is PdfReference reference
        ? new PdfParser(file).ParseIndirectObject((int)xref.Entries[reference.ObjectNumber].Value).Value
        : value!;

    public static TheoryData<string> Fixtures()
    {
        var files = new TheoryData<string>();
        foreach (JsonElement fixture in JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "expected.json"))).RootElement.EnumerateArray())
        {
            files.Add(fixture.GetProperty("file").GetString()!);
        }

        return files;
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Fixtures_read_as_qpdf_reads_them(string file)
    {
        JsonElement expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "expected.json"))).RootElement.EnumerateArray()
            .Single(f => f.GetProperty("file").GetString() == file);
        byte[] bytes = File.ReadAllBytes(Path.Combine(Folder, file));

        CrossReference xref = CrossReference.Read(bytes);

        var inUse = xref.Entries.Where(e => e.Value.Kind == XrefKind.Offset)
            .ToDictionary(e => e.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), e => (e.Value.Value, e.Value.Generation));
        var qpdf = expected.GetProperty("inUse").EnumerateObject()
            .ToDictionary(o => o.Name, o => ((long)o.Value[0].GetInt32(), o.Value[1].GetInt32()));
        Assert.Equal(qpdf.OrderBy(e => e.Key), inUse.OrderBy(e => e.Key));
        Assert.Equal(expected.GetProperty("sections").GetInt32(), xref.Sections);

        // Follow the trailer: the page count and the title, as qpdf found them.
        var catalog = (PdfDictionary)Resolve(bytes, xref, xref.Trailer["Root"]);
        var pages = (PdfDictionary)Resolve(bytes, xref, catalog["Pages"]);
        var info = (PdfDictionary)Resolve(bytes, xref, xref.Trailer["Info"]);
        Assert.Equal(expected.GetProperty("pages").GetInt32(), ((PdfInteger)pages["Count"]!).Value);
        Assert.Equal(expected.GetProperty("title").GetString(), ((PdfString)info["Title"]!).ToText());
    }

    [Fact]
    public void An_incremental_update_wins_over_what_it_replaces()
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(Folder, "incremental.pdf"));
        CrossReference xref = CrossReference.Read(bytes);

        Assert.Equal(3, xref.Sections);              // the original table, then two update streams
        Assert.Null(xref.Trailer["Prev"]);           // /Prev is about sections, not the document
        Assert.Equal(new PdfReference(3, 0), xref.Trailer["Root"]);
    }

    [Fact]
    public void A_hybrid_files_hidden_objects_come_from_its_xref_stream()
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(Folder, "hybrid.pdf"));
        CrossReference xref = CrossReference.Read(bytes);

        Assert.Equal(XrefKind.Offset, xref.Entries[4].Kind); // listed only in the /XRefStm stream
        Assert.Equal("Hidden from old readers", ((PdfString)((PdfDictionary)Resolve(bytes, xref, xref.Trailer["Info"]))["Title"]!).ToText());
    }

    [Fact]
    public void Every_file_PdfOmnibus_writes_is_found_object_by_object()
    {
        var document = new PdfDocument();
        document.AddPage().Content.BeginText().SetFont(Fonts.StandardFont.Helvetica, 12).ShowText("x").EndText();
        document.AddPage();
        document.Outline.Add("A", Destination.Fit(document.Pages[1]));
        using var stream = new MemoryStream();
        document.Save(stream);
        byte[] bytes = stream.ToArray();

        CrossReference xref = CrossReference.Read(bytes);

        Assert.Equal(document.Objects.Count, xref.Entries.Count); // object 0 and every object written
        Assert.Equal(XrefKind.Free, xref.Entries[0].Kind);
        for (int number = 1; number < document.Objects.Count; number++)
        {
            Assert.Equal(new PdfReference(number, 0), new PdfParser(bytes).ParseIndirectObject((int)xref.Entries[number].Value).Reference);
        }

        Assert.Equal(document.Objects.Count, ((PdfInteger)xref.Trailer["Size"]!).Value);
    }

    // ---------------------------------------------------------------- handmade files

    [Fact]
    public void A_prev_loop_ends()
    {
        string objects = "%PDF-1.4\n1 0 obj\n<< /A 1 >>\nendobj\n";
        int xref = objects.Length;
        byte[] bytes = Encoding.Latin1.GetBytes(objects
            + $"xref\n0 2\n0000000000 65535 f \n0000000009 00000 n \ntrailer\n<< /Size 2 /Prev {xref} >>\nstartxref\n{xref}\n%%EOF\n");

        CrossReference result = CrossReference.Read(bytes);
        Assert.Equal(1, result.Sections);
        Assert.Equal(9, result.Entries[1].Value);
    }

    [Fact]
    public void A_stream_without_a_type_field_lists_objects_in_use()
    {
        // /W [0 2 1]: no type field, so every entry is type 1; /Index lists objects 1 and 5 to 6.
        byte[] rows = [0, 9, 0, 0, 20, 0, 0, 30, 1];
        string header = "%PDF-1.5\n";
        string stream = $"7 0 obj\n<< /Type /XRef /Size 8 /W [0 2 1] /Index [1 1 5 2] /Root 1 0 R /Length {rows.Length} >>\nstream\n";
        byte[] bytes = [.. Encoding.Latin1.GetBytes(header + stream), .. rows,
            .. Encoding.Latin1.GetBytes($"\nendstream\nendobj\nstartxref\n{header.Length}\n%%EOF\n")];

        CrossReference xref = CrossReference.Read(bytes);

        Assert.Equal([1, 5, 6], xref.Entries.Keys.Order());
        Assert.Equal((XrefKind.Offset, 9L, 0), (xref.Entries[1].Kind, xref.Entries[1].Value, xref.Entries[1].Generation));
        Assert.Equal((XrefKind.Offset, 30L, 1), (xref.Entries[6].Kind, xref.Entries[6].Value, xref.Entries[6].Generation));
        Assert.Equal(new PdfReference(1, 0), xref.Trailer["Root"]); // the stream's dictionary is the trailer
        Assert.Equal(8, ((PdfInteger)xref.Trailer["Size"]!).Value);
        Assert.Null(xref.Trailer["W"]);                             // without what only describes the stream
        Assert.Null(xref.Trailer["Length"]);
        Assert.Null(xref.Trailer["Type"]);
    }

    [Theory]
    [InlineData("%PDF-1.4\nno cross-reference at all\n%%EOF")]
    [InlineData("%PDF-1.4\nstartxref\nnot-a-number\n%%EOF")]
    [InlineData("%PDF-1.4\nstartxref\n999999\n%%EOF")]          // past the end
    [InlineData("%PDF-1.4\n/Junk here\nstartxref\n9\n%%EOF")]   // neither a table nor a stream there
    public void Broken_cross_references_are_errors(string text) =>
        Assert.Throws<PdfParseException>(() => CrossReference.Read(Encoding.Latin1.GetBytes(text)));
}
