using System.Text;
using PdfOmnibus.Fonts;
using PdfOmnibus.IO;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;

namespace PdfOmnibus.Tests;

/// <summary>
/// <see cref="PdfDocument.CompressStructure"/>: object streams and a cross-reference stream (ISO 32000-1, 7.5.7,
/// 7.5.8). PdfOmnibus's own parser reads them here; CI's validate job has qpdf and pypdf (strict) read the
/// Document sample's compact copy.
/// </summary>
public class CompressStructureTests
{
    // A document with a bit of everything: text, an embedded-free font, links, bookmarks, labels, metadata.
    private static PdfDocument Sample(int bookmarks = 3)
    {
        var document = new PdfDocument { PageLayout = PageLayout.TwoColumnLeft, PageMode = PageMode.UseOutlines };
        PdfPage first = document.AddPage(PageSize.A4);
        first.Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("Compressed structure").EndText();
        first.AddLink(72, 690, 100, 20, "https://example.com/");
        PdfPage second = document.AddPage(PageSize.Letter);
        second.Rotation = 90;
        for (int i = 0; i < bookmarks; i++)
        {
            document.Outline.Add($"Bookmark {i}", Destination.Fit(i % 2 == 0 ? first : second));
        }

        document.Info.Title = "Object streams – Ω";
        document.SetPageLabel(0, PageNumberStyle.UpperRoman);
        document.SetNamedDestination("second", Destination.Fit(second));
        document.OpenAction = Destination.Named("second");
        document.ViewerPreferences.FitWindow = true;
        return document;
    }

    private static byte[] Save(PdfDocument document, bool compressStructure)
    {
        document.CompressStructure = compressStructure;
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    // How a value reads, for comparing two files: references by number, streams by their decoded data.
    internal static string Canonical(PdfObject? value, PdfObjectTable objects) => value switch
    {
        PdfStream stream => $"stream {Canonical(stream.Dictionary, objects)} {Convert.ToHexString(stream.GetDecodedData())}",
        PdfDictionary dictionary => "<<" + string.Concat(dictionary.Where(e => e.Key.Value != "Length").OrderBy(e => e.Key.Value, StringComparer.Ordinal)
            .Select(e => $" /{e.Key.Value} {Canonical(e.Value, objects)}")) + " >>",
        PdfArray array => "[" + string.Join(" ", array.Select(item => Canonical(item, objects))) + "]",
        null => "null",
        _ => Written(value),
    };

    private static string Written(PdfObject value)
    {
        using var buffer = new MemoryStream();
        value.WriteTo(new PdfOutput(buffer));
        return Encoding.Latin1.GetString(buffer.ToArray());
    }

    [Fact]
    public void Both_forms_read_the_same_object_by_object()
    {
        PdfDocument document = Sample();
        byte[] table = Save(document, compressStructure: false);
        byte[] compact = Save(document, compressStructure: true);

        PdfDocument plain = PdfDocument.Open(table, new PdfOpenOptions { Strict = true });
        PdfDocument compressed = PdfDocument.Open(compact, new PdfOpenOptions { Strict = true });

        Assert.True(compact.Length < table.Length, $"{compact.Length} bytes compressed, {table.Length} not");
        for (int number = 1; number < document.Objects.Count; number++)
        {
            var reference = new PdfReference(number, 0);
            Assert.Equal(Canonical(plain.Objects.Resolve(reference), plain.Objects), Canonical(compressed.Objects.Resolve(reference), compressed.Objects));
        }

        Assert.Equal(plain.Pages.Select(p => (p.Width, p.Height, p.Rotation)), compressed.Pages.Select(p => (p.Width, p.Height, p.Rotation)));
        Assert.Equal(("Object streams – Ω", PageLayout.TwoColumnLeft, "I"), (compressed.Info.Title, compressed.PageLayout!.Value, compressed.GetPageLabel(0)));
        Assert.Equal(["Bookmark 0", "Bookmark 1", "Bookmark 2"], compressed.Outline.Items.Select(i => i.Title));
        Assert.True(compressed.ViewerPreferences.FitWindow);
        Assert.Empty(compressed.Warnings);
    }

    [Fact]
    public void Objects_go_into_object_streams_and_the_cross_reference_into_a_stream()
    {
        PdfDocument document = Sample();
        byte[] file = Save(document, compressStructure: true);

        CrossReference xref = CrossReference.Read(file);
        string text = Encoding.Latin1.GetString(file);

        Assert.StartsWith("%PDF-1.7", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\nxref\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("trailer", text, StringComparison.Ordinal);
        Assert.Empty(xref.Misplaced(file));
        foreach (var (reference, value) in document.Objects.Entries)
        {
            XrefKind expected = value is PdfStream ? XrefKind.Offset : XrefKind.InObjectStream; // streams can't be packed
            Assert.True(expected == xref.Entries[reference.ObjectNumber].Kind, $"object {reference.ObjectNumber}: {xref.Entries[reference.ObjectNumber].Kind}");
        }

        Assert.Equal(["ID", "Info", "Root", "Size"], xref.Trailer.Select(e => e.Key.Value).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_hundred_objects_fill_an_object_stream()
    {
        PdfDocument document = Sample(bookmarks: 250);
        byte[] file = Save(document, compressStructure: true);

        CrossReference xref = CrossReference.Read(file);
        var streams = xref.Entries.Values.Where(e => e.Kind == XrefKind.InObjectStream).GroupBy(e => e.Value).ToList();

        Assert.Equal(3, streams.Count); // 250 bookmarks and the rest: more than 200 objects to pack
        Assert.All(streams, s => Assert.True(s.Count() <= 100));
        Assert.Equal(250, PdfDocument.Open(file).Outline.Items.Count);
    }

    [Fact]
    public void Saving_again_without_it_gives_a_table_again()
    {
        PdfDocument document = Sample();
        Save(document, compressStructure: true);

        string text = Encoding.Latin1.GetString(Save(document, compressStructure: false));

        Assert.Contains("\nxref\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/ObjStm", text, StringComparison.Ordinal);
    }
}
