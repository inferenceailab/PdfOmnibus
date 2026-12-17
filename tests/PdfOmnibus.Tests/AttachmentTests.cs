using System.Text;
using System.Text.Json;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// Files attached to a document (issue #111; ISO 32000-1, 7.11.3 and 7.11.4): written as file specifications in the
/// catalog's /EmbeddedFiles name tree, read back from PdfOmnibus's files and from other tools' (pypdf's, and a name tree
/// two levels deep), kept by incremental saves.
/// </summary>
public class AttachmentTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "attachments");
    private static readonly DateTimeOffset When = new(2026, 12, 1, 10, 30, 0, TimeSpan.FromHours(1));

    private static PdfDocument Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray());
    }

    private static PdfDocument WithTwoFiles()
    {
        var document = new PdfDocument();
        document.AddPage();
        document.Attachments.Add("invoice.xml", Encoding.UTF8.GetBytes("<invoice/>"), "text/xml", "The invoice as XML", When, PdfAttachmentRelationship.Alternative);
        document.Attachments.Add("data.csv", Encoding.UTF8.GetBytes("a;b\n1;2\n"), "text/csv", modified: When);
        return document;
    }

    [Fact]
    public void Attached_files_read_back_with_everything_said_about_them()
    {
        PdfAttachments attachments = Reopened(WithTwoFiles()).Attachments;

        Assert.Equal(["data.csv", "invoice.xml"], attachments.Select(a => a.Name)); // the name tree's order: by name
        PdfAttachment invoice = attachments["invoice.xml"]!;
        Assert.Equal("<invoice/>", Encoding.UTF8.GetString(invoice.GetData()));
        Assert.Equal(("invoice.xml", "text/xml", "The invoice as XML", 10L), (invoice.FileName, invoice.MimeType, invoice.Description, invoice.Size));
        Assert.Equal(PdfAttachmentRelationship.Alternative, invoice.Relationship);
        Assert.Equal(When, invoice.Modified);
        Assert.Equal(When, invoice.Created);
        Assert.Equal(PdfAttachmentRelationship.Unspecified, attachments["data.csv"]!.Relationship);
        Assert.Null(attachments["missing.txt"]);
    }

    [Fact]
    public void The_file_specification_and_stream_are_as_iso_32000_says()
    {
        PdfDocument document = WithTwoFiles();
        string pdf = PdfAssert.SaveAndCheck(document);

        Assert.Contains("/Type /Filespec", pdf);
        Assert.Contains("/Type /EmbeddedFile", pdf);
        Assert.Contains("/Subtype /text#2Fxml", pdf);
        Assert.Contains("/AFRelationship /Alternative", pdf);
        Assert.Matches(@"/Params << /Size 10 /CreationDate \(D:20261201103000\+01'00'?\) /ModDate \(D:20261201103000\+01'00'?\) /CheckSum <[0-9A-F]{32}> >>", pdf);
        Assert.Matches(@"/EmbeddedFiles \d+ 0 R", pdf);
        Assert.Matches(@"/Names \[\(data\.csv\) \d+ 0 R \(invoice\.xml\) \d+ 0 R\]", pdf);
    }

    [Fact]
    public void Names_outside_ascii_survive()
    {
        var document = new PdfDocument();
        document.AddPage();
        document.Attachments.Add("Übersicht – 2026.csv", [1, 2, 3]);

        PdfAttachment read = Assert.Single(Reopened(document).Attachments);
        Assert.Equal("Übersicht – 2026.csv", read.Name);
        Assert.Equal([1, 2, 3], read.GetData());
    }

    [Fact]
    public void A_name_can_be_attached_once()
    {
        PdfDocument document = WithTwoFiles();
        Assert.Throws<ArgumentException>(() => document.Attachments.Add("data.csv", [0]));
    }

    [Fact]
    public void Removed_files_are_left_out_and_the_last_takes_the_tree_with_it()
    {
        PdfDocument document = WithTwoFiles();
        Assert.True(document.Attachments.Remove("data.csv"));
        Assert.False(document.Attachments.Remove("data.csv"));
        Assert.Equal(["invoice.xml"], Reopened(document).Attachments.Select(a => a.Name));

        document.Attachments.Remove("invoice.xml");
        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.DoesNotContain("/EmbeddedFiles", pdf);
        Assert.DoesNotContain("/Names", pdf);
        Assert.DoesNotContain("EmbeddedFile", pdf);
    }

    [Fact]
    public void A_file_attached_in_an_incremental_update_joins_those_there()
    {
        using var first = new MemoryStream();
        WithTwoFiles().Save(first);
        PdfDocument opened = PdfDocument.Open(first.ToArray());
        opened.Attachments.Add("notes.txt", Encoding.UTF8.GetBytes("Added later"), "text/plain", modified: When);
        using var updated = new MemoryStream();
        opened.SaveIncremental(updated);

        byte[] bytes = updated.ToArray();
        Assert.Equal(first.ToArray(), bytes[..(int)first.Length]); // an update appends
        PdfAttachments read = PdfDocument.Open(bytes).Attachments;
        Assert.Equal(["data.csv", "invoice.xml", "notes.txt"], read.Select(a => a.Name));
        Assert.Equal("<invoice/>", Encoding.UTF8.GetString(read["invoice.xml"]!.GetData()));
    }

    [Theory]
    [InlineData("pypdf.pdf")]
    [InlineData("deep.pdf")]
    public void Other_tools_attachments_read_back(string file)
    {
        JsonElement expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures, "expected.json"))).RootElement.GetProperty(file);
        PdfAttachments attachments = PdfDocument.Open(Path.Combine(Fixtures, file)).Attachments;

        Assert.Equal(expected.EnumerateArray().Select(e => e.GetProperty("name").GetString()).Order(), attachments.Select(a => a.Name).Order());
        foreach (JsonElement entry in expected.EnumerateArray())
        {
            PdfAttachment attachment = attachments[entry.GetProperty("name").GetString()!]!;
            if (entry.GetProperty("data").ValueKind == JsonValueKind.Null)
            {
                Assert.Throws<InvalidOperationException>(attachment.GetData); // a file outside the PDF
            }
            else
            {
                Assert.Equal(entry.GetProperty("data").GetString(), Encoding.UTF8.GetString(attachment.GetData()));
            }
        }
    }

    [Fact]
    public void Adding_to_a_deep_tree_writes_it_again_as_one_leaf_keeping_the_others()
    {
        PdfDocument opened = PdfDocument.Open(Path.Combine(Fixtures, "deep.pdf"));
        opened.Attachments.Add("c.txt", Encoding.UTF8.GetBytes("Third"));

        PdfAttachments read = Reopened(opened).Attachments;
        Assert.Equal(["a.txt", "b.txt", "c.txt", "outside.dat"], read.Select(a => a.Name));
        Assert.Equal("The second", read["b.txt"]!.Description);
        Assert.Equal("Third", Encoding.UTF8.GetString(read["c.txt"]!.GetData()));
    }

    [Fact]
    public void Removing_one_pdfa3_attachment_keeps_only_the_other_file_associated()
    {
        PdfDocument source = WithTwoFiles();
        source.PdfA = PdfAConformance.PdfA3b;
        PdfDocument document = Reopened(source);
        Assert.True(document.Attachments.Remove("invoice.xml"));

        PdfDocument read = Reopened(document);
        PdfObject specification = Assert.Single(read.Objects.Resolve<PdfArray>(read.Catalog["AF"])!);
        var file = read.Objects.Resolve<PdfDictionary>(specification)!;
        Assert.Equal("data.csv", read.Objects.Resolve<PdfString>(file["F"])!.ToText());
        Assert.Equal("data.csv", Assert.Single(read.Attachments).Name);
    }
}
