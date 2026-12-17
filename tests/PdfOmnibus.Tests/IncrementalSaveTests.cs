using System.Text;
using System.Text.RegularExpressions;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;

namespace PdfOmnibus.Tests;

/// <summary>
/// <see cref="PdfDocument.SaveIncremental(Stream)"/>: the original bytes untouched, the changes appended with a
/// cross-reference section and a trailer pointing back with /Prev (ISO 32000-1, 7.5.6). CI has pypdf, qpdf and
/// poppler read the Edit sample's incremental copy.
/// </summary>
public partial class IncrementalSaveTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    [GeneratedRegex(@"(?m)^(\d+) (\d+) obj\b")]
    private static partial Regex ObjectHeader();

    private static byte[] Original(string file) => File.ReadAllBytes(Path.Combine(Fixtures, file));

    private static byte[] Incremental(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.SaveIncremental(stream);
        return stream.ToArray();
    }

    // The objects the update appended, as "number generation".
    private static string[] Appended(byte[] original, byte[] updated) =>
        [.. ObjectHeader().Matches(Encoding.Latin1.GetString(updated, original.Length, updated.Length - original.Length)).Select(m => $"{m.Groups[1].Value} {m.Groups[2].Value}")];

    [Fact]
    public void Only_what_changed_is_appended_after_the_untouched_original()
    {
        byte[] original = Original("producers/chromium.pdf");
        PdfDocument document = PdfDocument.Open(original);
        document.Info.Title = "Updated";

        byte[] updated = Incremental(document);
        PdfDocument reopened = PdfDocument.Open(updated, new PdfOpenOptions { Strict = true });

        Assert.Equal(original, updated.AsSpan(0, original.Length).ToArray()); // byte for byte
        Assert.Equal("Updated", reopened.Info.Title);
        // Info (1), the catalog (42), which now points to new XMP (51): nothing else.
        Assert.Equal(["1 0", "42 0", "51 0"], Appended(original, updated));
        Assert.Equal(CrossReference.Read(original).Sections + 1, CrossReference.Read(updated).Sections);
        Assert.Empty(reopened.Warnings);
    }

    [Fact]
    public void A_file_with_cross_reference_streams_gets_one_more()
    {
        byte[] original = Original("producers/ghostscript.pdf");
        PdfDocument document = PdfDocument.Open(original);
        document.Pages[1].Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 72).ShowText("Stamped later").EndText();

        byte[] updated = Incremental(document);
        PdfDocument reopened = PdfDocument.Open(updated, new PdfOpenOptions { Strict = true });

        Assert.Equal(original, updated.AsSpan(0, original.Length).ToArray());
        Assert.True(CrossReference.Read(updated).NewestIsStream);
        Assert.DoesNotContain("trailer", Encoding.Latin1.GetString(updated, original.Length, updated.Length - original.Length), StringComparison.Ordinal);
        var contents = (PdfArray)reopened.Pages[1].Dictionary["Contents"]!;
        Assert.Contains("(Stamped later) Tj", Encoding.Latin1.GetString(((PdfStream)reopened.Objects.Resolve((PdfReference)contents[^1])).GetDecodedData()), StringComparison.Ordinal);
    }

    [Fact]
    public void Updates_stack_up()
    {
        byte[] original = Original("producers/libreoffice.pdf");
        PdfDocument first = PdfDocument.Open(original);
        first.Info.Title = "First update";
        byte[] once = Incremental(first);

        PdfDocument second = PdfDocument.Open(once);
        second.RemovePage(1);
        byte[] twice = Incremental(second);
        PdfDocument reopened = PdfDocument.Open(twice, new PdfOpenOptions { Strict = true });

        Assert.Equal(once, twice.AsSpan(0, once.Length).ToArray());
        Assert.Equal(original, twice.AsSpan(0, original.Length).ToArray());
        Assert.Equal(("First update", 1), (reopened.Info.Title, reopened.Pages.Count));
        Assert.Equal(CrossReference.Read(original).Sections + 2, CrossReference.Read(twice).Sections);
    }

    [Fact]
    public void Without_changes_the_file_is_written_as_it_was()
    {
        byte[] original = Original("producers/word.pdf");
        PdfDocument document = PdfDocument.Open(original);
        _ = (document.Pages[0].Width, document.Info.Title, document.Outline.Items.Count); // reading changes nothing

        Assert.Equal(original, Incremental(document));
    }

    [Fact]
    public void Generations_stay_in_the_update()
    {
        byte[] original = Original("xref/odd-table.pdf");
        PdfDocument document = PdfDocument.Open(original);
        document.Info.Title = "Still generation two";

        byte[] updated = Incremental(document);

        Assert.Equal(["1 0", "4 2", "5 0"], Appended(original, updated)); // the catalog, Info (generation 2), new XMP
        Assert.Contains(" 00002 n\r\n", Encoding.Latin1.GetString(updated, original.Length, updated.Length - original.Length), StringComparison.Ordinal);
        Assert.Equal("Still generation two", PdfDocument.Open(updated, new PdfOpenOptions { Strict = true }).Info.Title);
    }

    [Fact]
    public void Saving_over_the_opened_file_works()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pdfomnibus-incremental-{Guid.NewGuid():N}.pdf");
        File.Copy(Path.Combine(Fixtures, "producers", "chromium.pdf"), path);
        try
        {
            PdfDocument document = PdfDocument.Open(path);
            document.Info.Author = "In place";
            document.SaveIncremental(path);

            Assert.Equal("In place", PdfDocument.Open(path, new PdfOpenOptions { Strict = true }).Info.Author);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void New_encrypted_and_repaired_documents_are_refused()
    {
        var created = new PdfDocument();
        created.AddPage();
        PdfDocument encrypted = PdfDocument.Open(Path.Combine(Fixtures, "encrypted", "r4-aes-128.pdf"), new PdfOpenOptions { Password = "user" });
        PdfDocument repaired = PdfDocument.Open(Path.Combine(Fixtures, "damaged", "shifted-offsets.pdf"));

        Assert.Throws<InvalidOperationException>(() => Incremental(created));
        Assert.Throws<NotSupportedException>(() => Incremental(encrypted));
        Assert.Throws<NotSupportedException>(() => Incremental(repaired));
    }
}
