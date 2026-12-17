using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// <see cref="PdfDocument.ImportPages"/>: pages copied between documents with everything they use, shared
/// resources copied once, links remapped (ISO 32000-1, 7.7.3).
/// </summary>
public class MergeTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private static PdfDocument Open(string file, string? password = null) =>
        PdfDocument.Open(Path.Combine(Fixtures, file), new PdfOpenOptions { Password = password });

    private static PdfDocument SaveAndOpen(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
    }

    // A value with every reference followed, whatever the numbers: streams by their decoded data, pages and
    // the page tree left out (/Parent, /P), loops cut.
    private static string Deep(PdfObject? value, PdfObjectTable objects, HashSet<PdfObject>? seen = null)
    {
        seen ??= new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        PdfObject? resolved = objects.Resolve<PdfObject>(value);
        if (resolved is PdfDictionary or PdfArray or PdfStream && !seen.Add(resolved))
        {
            return "(seen)";
        }

        return resolved switch
        {
            PdfStream stream => $"stream {Deep(stream.Dictionary, objects, seen)} {Convert.ToHexString(SHA256.HashData(stream.GetDecodedData()))}",
            PdfDictionary dictionary => "<<" + string.Concat(dictionary
                .Where(e => e.Key.Value is not ("Length" or "Parent" or "P"))
                .OrderBy(e => e.Key.Value, StringComparer.Ordinal)
                .Select(e => $" /{e.Key.Value} {Deep(e.Value, objects, seen)}")) + " >>",
            PdfArray array => "[" + string.Join(" ", array.Select(item => Deep(item, objects, seen))) + "]",
            null or PdfNull => "null",
            _ => CompressStructureTests.Canonical(resolved, objects),
        };
    }

    // What a page shows: its content and resources, inherited ones included, and its size.
    private static string Appearance(PdfPage page, PdfDocument document)
    {
        PdfObject? Inherited(string key) => page.Dictionary[key] ?? page.InheritedEntry(key);
        return $"{Math.Round(page.Width, 3)} {Math.Round(page.Height, 3)} {page.Rotation} " // PdfOmnibus writes 5 decimals
            + $"{Deep(page.Dictionary["Contents"], document.Objects)} {Deep(Inherited("Resources"), document.Objects)}";
    }

    private static int Count(PdfDocument document, Func<PdfObject, bool> match) =>
        document.Objects.Entries.Count(e => match(e.Value));

    private static bool IsFontFile(PdfObject value) => value is PdfStream && value is PdfStream { Dictionary: var d } && (d["Length1"] is not null || d["Subtype"] is PdfName { Value: "OpenType" or "Type1C" or "CIDFontType0C" });

    [Fact]
    public void Merged_pages_look_as_they_did_with_their_fonts_and_images()
    {
        PdfDocument word = Open("producers/word.pdf"), chromium = Open("producers/chromium.pdf");
        var merged = new PdfDocument();
        merged.AddPage(PageSize.A4).Content.BeginText().SetFont(StandardFont.Helvetica, 20).MoveTextPosition(72, 770).ShowText("Cover").EndText();
        merged.ImportPages(word.Pages);
        merged.ImportPages(chromium.Pages);

        PdfDocument reopened = SaveAndOpen(merged);

        Assert.Equal(5, reopened.Pages.Count);
        PdfPage[] sources = [.. word.Pages, .. chromium.Pages];
        for (int i = 0; i < sources.Length; i++)
        {
            PdfDocument from = i < 2 ? word : chromium;
            Assert.True(Appearance(sources[i], from) == Appearance(reopened.Pages[i + 1], reopened), $"page {i + 1} differs");
        }

        // Each document's fonts and images went over: each has its own copy of the gradient.
        static bool IsImage(PdfObject value) => value is PdfStream { Dictionary: var d } && d["Subtype"] is PdfName { Value: "Image" };
        Assert.Equal(Count(word, IsFontFile) + Count(chromium, IsFontFile), Count(reopened, IsFontFile));
        Assert.Equal(Count(word, IsImage) + Count(chromium, IsImage), Count(reopened, IsImage));
        Assert.True(Count(reopened, IsImage) >= 2);
    }

    [Fact]
    public void Shared_resources_are_copied_once_over_several_imports()
    {
        PdfDocument chromium = Open("producers/chromium.pdf");
        var merged = new PdfDocument();

        merged.ImportPage(chromium.Pages[0]);
        merged.ImportPage(chromium.Pages[1]); // a second call, the same fonts
        merged.ImportPage(chromium.Pages[0]); // the same page again: a second page, nothing more copied

        Assert.Equal(3, merged.Pages.Count);
        Assert.Equal(Count(chromium, IsFontFile), Count(merged, IsFontFile));
        Assert.Equal(Count(chromium, v => v is PdfDictionary { } d && d["Type"] is PdfName { Value: "Font" }), Count(merged, v => v is PdfDictionary { } d && d["Type"] is PdfName { Value: "Font" }));
        Assert.NotSame(merged.Pages[0].Dictionary, merged.Pages[2].Dictionary);
    }

    // Three pages: the first links to the third directly, to the second by name, and to a web page.
    private static PdfDocument Linked()
    {
        var document = new PdfDocument();
        PdfPage first = document.AddPage(), second = document.AddPage(), third = document.AddPage(PageSize.A5);
        document.SetNamedDestination("second", Destination.Fit(second));
        first.AddLink(0, 0, 10, 10, Destination.At(third, top: 100));
        first.AddLink(0, 20, 10, 10, Destination.Named("second"));
        first.AddLink(0, 40, 10, 10, "https://example.com/");
        return document;
    }

    private static List<PdfObject?> LinkTargets(PdfPage page, PdfDocument document) =>
        [.. (document.Objects.Resolve<PdfArray>(page.Dictionary["Annots"]) ?? [])
            .Select(a => document.Objects.Resolve<PdfDictionary>(a)!)
            .Select(a => a["Dest"] is PdfArray d ? d[0] : document.Objects.Resolve<PdfDictionary>(a["A"])?["URI"])];

    [Fact]
    public void Links_follow_imported_pages_and_drop_the_others()
    {
        PdfDocument source = Linked();
        var merged = new PdfDocument();
        IReadOnlyList<PdfPage> pages = merged.ImportPages([source.Pages[0], source.Pages[2]]);

        PdfDocument reopened = SaveAndOpen(merged);
        var targets = LinkTargets(reopened.Pages[0], reopened);

        Assert.Equal(2, targets.Count); // the link to the second page, not imported, is gone
        Assert.Equal(pages[1].Reference, targets[0]);
        Assert.Equal("https://example.com/", ((PdfString)targets[1]!).ToText());
    }

    [Fact]
    public void Named_destinations_become_explicit_when_their_page_comes_along()
    {
        PdfDocument source = Linked();
        var merged = new PdfDocument();
        IReadOnlyList<PdfPage> pages = merged.ImportPages(source.Pages);

        var targets = LinkTargets(SaveAndOpen(merged).Pages[0], merged);

        Assert.Equal([pages[2].Reference, pages[1].Reference], targets.Take(2));
    }

    [Fact]
    public void Inherited_sizes_and_rotations_come_along()
    {
        PdfDocument tree = Open("pages/page-tree.pdf");
        var merged = new PdfDocument();
        merged.ImportPages(tree.Pages);

        Assert.Equal(tree.Pages.Select(p => (p.Width, p.Height, p.Rotation)), SaveAndOpen(merged).Pages.Select(p => (p.Width, p.Height, p.Rotation)));
    }

    [Fact]
    public void Pages_of_a_document_being_built_bring_their_embedded_fonts()
    {
        byte[] noto = File.ReadAllBytes(Path.Combine(Fixtures, "fonts", "noto", "NotoSans-Regular.ttf"));
        var source = new PdfDocument();
        PdfFont font = source.EmbedFont(noto);
        source.AddPage().Content.BeginText().SetFont(font, 14).MoveTextPosition(72, 700).ShowText("Κείμενο σε άλλο έγγραφο").EndText();

        var merged = new PdfDocument();
        merged.ImportPages(source.Pages); // the source isn't saved: importing completes its content and font first
        PdfDocument reopened = SaveAndOpen(merged);

        Assert.Equal(1, Count(reopened, IsFontFile));
        Assert.Equal(Appearance(source.Pages[0], source), Appearance(reopened.Pages[0], reopened));
    }

    [Fact]
    public void Pages_of_an_encrypted_file_come_decrypted()
    {
        PdfDocument encrypted = Open("encrypted/r6-aes-256.pdf", password: "user");
        var merged = new PdfDocument();
        merged.ImportPages(encrypted.Pages);

        PdfDocument reopened = SaveAndOpen(merged);

        Assert.False(reopened.IsEncrypted);
        Assert.Equal(encrypted.Pages.Select(p => Appearance(p, encrypted)), reopened.Pages.Select(p => Appearance(p, reopened)));
    }

    [Fact]
    public void Pages_of_this_document_or_of_two_at_once_are_refused()
    {
        var document = new PdfDocument();
        document.AddPage();
        PdfDocument other = Linked(), another = Linked();

        Assert.Throws<ArgumentException>(() => document.ImportPage(document.Pages[0]));
        Assert.Throws<ArgumentException>(() => document.ImportPages([other.Pages[0], another.Pages[0]]));
        Assert.Empty(document.ImportPages([]));
    }

    [Fact]
    public void Importing_an_edited_page_keeps_both_versions_of_content_and_embedded_fonts()
    {
        var source = new PdfDocument();
        PdfPage page = source.AddPage();
        PdfFont font = source.EmbedFont(File.ReadAllBytes(Path.Combine(Fixtures, "fonts", "noto", "NotoSans-Regular.ttf")));
        page.Content.BeginText().SetFont(font, 12).MoveTextPosition(72, 600).ShowText("First").EndText();
        var target = new PdfDocument();
        target.ImportPage(page);
        page.Content.BeginText().SetFont(font, 12).MoveTextPosition(72, 500).ShowText("Ωμέγα").EndText();
        target.ImportPage(page);

        PdfDocument read = SaveAndOpen(target);
        Assert.Equal("First", read.Pages[0].ExtractText().Trim());
        Assert.Contains("Ωμέγα", read.Pages[1].ExtractText(), StringComparison.Ordinal);
        Assert.Equal(Appearance(page, source), Appearance(read.Pages[1], read));
    }
}
