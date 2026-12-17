using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;

namespace PdfOmnibus.Tests;

/// <summary>
/// Saving an opened document (ISO 32000-1, 7.5): written out in full, every object and key kept, even the
/// ones PdfOmnibus doesn't know. CI also round-trips the pdf.js corpus and has pypdf and qpdf read the results
/// (tools/corpus).
/// </summary>
public partial class SaveOpenedTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    [GeneratedRegex(@"(?m)^(\d{10}) (\d{5}) ([nf])\r$")]
    private static partial Regex TableEntry();

    // Every parser fixture, with the password the encrypted ones need.
    public static TheoryData<string, string?> Files()
    {
        var files = new TheoryData<string, string?>();
        foreach (string folder in new[] { "producers", "xref", "pages", "damaged", "encrypted" })
        {
            foreach (string path in Directory.GetFiles(Path.Combine(Fixtures, folder), "*.pdf").Order())
            {
                string? password = folder == "encrypted"
                    ? JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(path, ".json"))).RootElement.GetProperty("user").GetString()
                    : null;
                files.Add($"{folder}/{Path.GetFileName(path)}", password);
            }
        }

        return files;
    }

    private static byte[] Save(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Every_object_survives_a_round_trip(string file, string? password)
    {
        string path = Path.Combine(Fixtures, file);
        PdfDocument original = PdfDocument.Open(path, new PdfOpenOptions { Password = password });
        PdfReference? encryption = password is null ? null : CrossReference.Read(File.ReadAllBytes(path)).Trailer["Encrypt"] as PdfReference;

        // Every object but the old file's structure (its object streams and cross-reference streams), the
        // empty Info opening adds to a file without one, which saving leaves out, and a broken page tree's root
        // and pages, which saving rebuilds.
        bool rebuilt = original.Warnings.Any(w => w.StartsWith("The page tree is broken", StringComparison.Ordinal));
        var tree = rebuilt ? original.Pages.Select(p => p.Dictionary).Append(original.Objects.Resolve<PdfDictionary>(original.Catalog["Pages"])).ToHashSet() : [];
        var before = original.Objects.Entries
            .Where(e => e.Value is not PdfStream { Dictionary: var d } || d["Type"] is not PdfName { Value: "ObjStm" or "XRef" })
            .Where(e => !ReferenceEquals(e.Value, original.Info.Dictionary) || original.Info.Dictionary.Count > 0)
            .Where(e => !tree.Contains(e.Value as PdfDictionary))
            .ToDictionary(e => e.Reference, e => CompressStructureTests.Canonical(e.Value, original.Objects));
        byte[] saved = Save(original);
        original.CompressStructure = true;
        byte[] compact = Save(original);

        foreach (byte[] bytes in new[] { saved, compact })
        {
            PdfDocument reopened = PdfDocument.Open(bytes, new PdfOpenOptions { Strict = true }); // sound, and no password left
            Assert.False(reopened.IsEncrypted);
            foreach (var (reference, canonical) in before)
            {
                if (reference == encryption)
                {
                    Assert.Same(PdfNull.Instance, reopened.Objects.Resolve(reference)); // the decrypted file has no encryption dictionary
                    continue;
                }

                Assert.True(canonical == CompressStructureTests.Canonical(reopened.Objects.Resolve(reference), reopened.Objects), $"{file}: object {reference.ObjectNumber} {reference.Generation}");
            }

            Assert.Equal(original.Pages.Select(p => (p.Width, p.Height, p.Rotation)), reopened.Pages.Select(p => (p.Width, p.Height, p.Rotation)));
            Assert.Equal(original.Info.Title, reopened.Info.Title);
            Assert.Empty(reopened.Warnings);
        }
    }

    [Fact]
    public void The_trailer_keeps_unknown_keys_and_the_first_half_of_the_id()
    {
        PdfDocument original = PdfDocument.Open(Path.Combine(Fixtures, "producers", "libreoffice.pdf"));
        var reread = CrossReference.Read(Save(original));
        var source = CrossReference.Read(File.ReadAllBytes(Path.Combine(Fixtures, "producers", "libreoffice.pdf")));

        Assert.Equal(((PdfName)source.Trailer["DocChecksum"]!).Value, ((PdfName)reread.Trailer["DocChecksum"]!).Value); // LibreOffice's own key
        var (idBefore, idAfter) = ((PdfArray)source.Trailer["ID"]!, (PdfArray)reread.Trailer["ID"]!);
        Assert.Equal(((PdfString)idBefore[0]).Bytes.ToArray(), ((PdfString)idAfter[0]).Bytes.ToArray());
        Assert.NotEqual(((PdfString)idBefore[1]).Bytes.ToArray(), ((PdfString)idAfter[1]).Bytes.ToArray());
    }

    [Fact]
    public void Numbers_without_objects_form_a_free_list_and_generations_stay()
    {
        // page-tree.pdf has no objects 17 to 19; odd-table.pdf has an object of generation 2.
        string table = Encoding.Latin1.GetString(Save(PdfDocument.Open(Path.Combine(Fixtures, "pages", "page-tree.pdf"))));
        var entries = TableEntry().Matches(table).Select(m => (Field: long.Parse(m.Groups[1].Value), Generation: int.Parse(m.Groups[2].Value), Free: m.Groups[3].Value == "f")).ToList();

        var chain = new List<long>();
        for (long next = entries[0].Field; next != 0; next = entries[(int)next].Field)
        {
            Assert.True(entries[(int)next].Free, $"object {next} in the free list is in use");
            chain.Add(next);
        }

        Assert.Equal([17L, 18, 19], chain);
        Assert.Equal(65535, entries[0].Generation);

        byte[] odd = Save(PdfDocument.Open(Path.Combine(Fixtures, "xref", "odd-table.pdf")));
        Assert.Contains("\n4 2 obj\n", Encoding.Latin1.GetString(odd), StringComparison.Ordinal);
        Assert.Equal("Generation two", PdfDocument.Open(odd, new PdfOpenOptions { Strict = true }).Info.Title); // /Info 4 2 R
    }

    [Fact]
    public void An_encrypted_file_is_saved_decrypted()
    {
        byte[] saved = Save(PdfDocument.Open(Path.Combine(Fixtures, "encrypted", "r6-aes-256.pdf"), new PdfOpenOptions { Password = "owner" }));
        string text = Encoding.Latin1.GetString(saved);

        Assert.DoesNotContain("/Encrypt", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/Filter /Standard", text, StringComparison.Ordinal);
        Assert.Equal("PdfLib parser fixture", PdfDocument.Open(saved).Info.Title);
    }

    [Fact]
    public void Xmp_stays_as_it_was_until_info_changes()
    {
        string path = Path.Combine(Fixtures, "producers", "word.pdf");
        PdfDocument document = PdfDocument.Open(path);
        var metadataRef = (PdfReference)document.Catalog["Metadata"]!;
        byte[] wordXmp = ((PdfStream)document.Objects.Resolve(metadataRef)).GetDecodedData();

        PdfDocument unchanged = PdfDocument.Open(Save(document));
        Assert.Equal(wordXmp, ((PdfStream)unchanged.Objects.Resolve(metadataRef)).GetDecodedData()); // Word's own XMP, untouched

        document.Info.Title = "Retitled";
        PdfDocument retitled = PdfDocument.Open(Save(document));
        Assert.Equal(metadataRef, retitled.Catalog["Metadata"]); // the same object, rewritten
        Assert.Contains("Retitled", Encoding.UTF8.GetString(((PdfStream)retitled.Objects.Resolve(metadataRef)).GetDecodedData()), StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_without_info_gets_one_only_when_info_is_set()
    {
        string objects = "%PDF-1.7\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n";
        int pages = objects.Length;
        objects += "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n";
        int page = objects.Length;
        objects += "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 10 10] >>\nendobj\n";
        byte[] file = Encoding.Latin1.GetBytes(objects + $"xref\n0 4\n0000000000 65535 f\r\n0000000009 00000 n\r\n{pages:D10} 00000 n\r\n{page:D10} 00000 n\r\n"
            + $"trailer\n<< /Size 4 /Root 1 0 R >>\nstartxref\n{objects.Length}\n%%EOF\n");

        PdfDocument document = PdfDocument.Open(file);
        Assert.Null(CrossReference.Read(Save(document)).Trailer["Info"]);

        document.Info.Title = "Now with a title";
        Assert.Equal("Now with a title", PdfDocument.Open(Save(document)).Info.Title);
    }

    [Fact]
    public void Unused_objects_can_be_left_out()
    {
        // LibreOffice gives every stream an indirect /Length; written out, the lengths are direct, so those
        // objects are no longer used.
        PdfDocument document = PdfDocument.Open(Path.Combine(Fixtures, "producers", "libreoffice.pdf"));
        int all = CrossReference.Read(Save(document)).Entries.Count(e => e.Value.Kind == XrefKind.Offset);
        document.RemoveUnusedObjects = true;
        byte[] lean = Save(document);
        int used = CrossReference.Read(lean).Entries.Count(e => e.Value.Kind == XrefKind.Offset);

        Assert.True(used < all, $"{used} objects with unused ones left out, {all} without");
        Assert.Equal(2, PdfDocument.Open(lean, new PdfOpenOptions { Strict = true }).Pages.Count);
    }

    [Fact]
    public void Edits_to_an_opened_file_are_saved()
    {
        PdfDocument document = PdfDocument.Open(Path.Combine(Fixtures, "producers", "chromium.pdf"));
        document.Info.Title = "Edited";
        document.Pages[0].Rotation = 90;
        PdfPage added = document.AddPage(PageSize.A5);
        added.Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 500).ShowText("Added page").EndText();
        document.Outline.Add("Added", Destination.Fit(added));

        PdfDocument reopened = PdfDocument.Open(Save(document), new PdfOpenOptions { Strict = true });

        Assert.Equal(("Edited", 3, 90), (reopened.Info.Title, reopened.Pages.Count, reopened.Pages[0].Rotation));
        Assert.Equal((419.528, 595.276), (Math.Round(reopened.Pages[2].Width, 3), Math.Round(reopened.Pages[2].Height, 3)));
        Assert.Equal("Added", Assert.Single(reopened.Outline.Items).Title);
    }

    [Fact]
    public void A_page_tree_repaired_while_reading_is_saved_rebuilt()
    {
        // A loop back to the root, a page listed twice, an inline page, and a node whose size and rotation its
        // page inherits. Readers that don't repair trees (pypdf, qpdf) refuse such files.
        PdfDocument document = PdfDocument.Open(OpenTests.Pdf(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 3 0 R 2 0 R << /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >> 4 0 R] /Count 4 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] >>",
            "<< /Type /Pages /Parent 2 0 R /Kids [5 0 R] /MediaBox [0 0 70 80] /Rotate 90 >>",
            "<< /Type /Page /Parent 4 0 R >>"));
        var pages = document.Pages.Select(p => (p.Width, p.Height, p.Rotation)).ToList();

        PdfDocument reopened = PdfDocument.Open(Save(document), new PdfOpenOptions { Strict = true });

        Assert.Equal([(300.0, 400.0, 0), (100.0, 100.0, 0), (70.0, 80.0, 90)], pages);
        Assert.Equal(pages, reopened.Pages.Select(p => (p.Width, p.Height, p.Rotation)));
        var root = (PdfDictionary)reopened.Objects.Resolve((PdfReference)reopened.Catalog["Pages"]!);
        Assert.Equal(3, ((PdfArray)root["Kids"]!).Count);
        Assert.Equal(3, ((PdfInteger)root["Count"]!).Value);
        Assert.All(reopened.Pages, page => Assert.Equal(reopened.Catalog["Pages"], page.Dictionary["Parent"]));
        Assert.Equal(new PdfName("Rotate"), reopened.Pages[2].Dictionary.Select(e => e.Key).Single(k => k.Value == "Rotate")); // copied down
    }

    [Fact]
    public void A_sound_page_tree_keeps_its_shape()
    {
        // page-tree.pdf has three levels and inherited attributes: saved, they stay where they were.
        PdfDocument document = PdfDocument.Open(Path.Combine(Fixtures, "pages", "page-tree.pdf"));
        string saved = Encoding.Latin1.GetString(Save(document));

        Assert.Contains("/Kids [3 0 R 4 0 R]", saved, StringComparison.Ordinal);
        Assert.Contains("4 0 obj\n<< /Type /Pages /Parent 2 0 R /Kids [8 0 R 9 0 R 11 0 R] /Count 3 /Rotate -90 >>", saved, StringComparison.Ordinal);
    }
}
