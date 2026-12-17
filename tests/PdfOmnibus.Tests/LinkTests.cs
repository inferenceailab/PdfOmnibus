using PdfOmnibus.Annotations;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>Links: annotations with URI actions, explicit and named destinations (ISO 32000-1, 12.3.2, 12.5.6.5, 12.6.4.7).</summary>
public class LinkTests
{
    private static PdfDocument Document(int pages = 2)
    {
        var document = new PdfDocument { CompressContent = false };
        for (int i = 0; i < pages; i++)
        {
            document.AddPage();
        }

        return document;
    }

    [Fact]
    public void A_web_link_is_a_link_annotation_with_a_uri_action()
    {
        PdfDocument document = Document(1);
        PdfPage page = document.Pages[0];
        LinkAnnotation link = page.AddLink(72, 700, 100, 14, "https://example.com/spec");

        Assert.Equal(new Uri("https://example.com/spec"), link.Uri);
        Assert.Single((PdfArray)page.Dictionary["Annots"]!);
        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Contains("<< /Type /Annot /Subtype /Link /Rect [72 700 172 714] /Border [0 0 0] /F 4 /A << /S /URI /URI (https://example.com/spec) >> >>", pdf);
    }

    [Fact]
    public void Addresses_are_written_in_ascii()
    {
        PdfPage page = Document(1).Pages[0];
        LinkAnnotation link = page.AddLink(0, 0, 10, 10, "https://b\x00FCcher.example/stra\x00DFe?q=\x00E4");

        var address = (PdfString)((PdfDictionary)link.Dictionary["A"]!)["URI"]!;
        Assert.Equal("https://xn--bcher-kva.example/stra%C3%9Fe?q=%C3%A4", address.ToText()); // punycode host, percent-encoded path
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, -1)]
    [InlineData(double.NaN, 10)]
    public void A_link_needs_a_real_rectangle(double width, double height) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Document(1).Pages[0].AddLink(0, 0, width, height, "https://example.com/"));

    [Fact]
    public void A_relative_address_is_refused() =>
        Assert.Throws<ArgumentException>(() => Document(1).Pages[0].AddLink(0, 0, 10, 10, new Uri("/spec", UriKind.Relative)));

    [Fact]
    public void Explicit_destinations_name_the_page_and_the_view()
    {
        PdfDocument document = Document();
        PdfPage first = document.Pages[0], second = document.Pages[1];
        first.AddLink(0, 0, 10, 10, Destination.Fit(second));
        first.AddLink(0, 20, 10, 10, Destination.At(second, left: 0, top: 500));
        first.AddLink(0, 40, 10, 10, Destination.FitWidth(second, 400));
        first.AddLink(0, 60, 10, 10, Destination.FitRectangle(second, 10, 20, 300, 400));

        string pdf = PdfAssert.SaveAndCheck(document);
        string page = $"{second.Reference.ObjectNumber} 0 R";
        Assert.Contains($"/Dest [{page} /Fit]", pdf);
        Assert.Contains($"/Dest [{page} /XYZ 0 500 null]", pdf); // null: keep the zoom
        Assert.Contains($"/Dest [{page} /FitH 400]", pdf);
        Assert.Contains($"/Dest [{page} /FitR 10 20 300 400]", pdf);
    }

    [Fact]
    public void Named_destinations_are_kept_sorted_in_the_name_tree()
    {
        PdfDocument document = Document();
        PdfPage second = document.Pages[1];
        document.SetNamedDestination("b", Destination.Fit(second));
        document.SetNamedDestination("a", Destination.At(second, top: 100));
        document.SetNamedDestination("c", Destination.Fit(second));
        document.SetNamedDestination("b", Destination.At(second, top: 300)); // moves "b"
        document.Pages[0].AddLink(0, 0, 10, 10, Destination.Named("b"));

        var names = (PdfArray)((PdfDictionary)((PdfDictionary)document.Catalog["Names"]!)["Dests"]!)["Names"]!;
        Assert.Equal(["a", "b", "c"], names.Where((_, i) => i % 2 == 0).Select(key => ((PdfString)key).ToText()));
        Assert.Equal("300", ((PdfArray)names[3])[3].ToString());

        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Contains("/Dest (b)", pdf);
    }

    [Fact]
    public void Destinations_must_belong_to_the_document()
    {
        PdfDocument document = Document(1), other = Document(1);
        Assert.Throws<ArgumentException>(() => document.Pages[0].AddLink(0, 0, 10, 10, Destination.Fit(other.Pages[0])));
        Assert.Throws<ArgumentException>(() => document.SetNamedDestination("x", Destination.Fit(other.Pages[0])));
        Assert.Throws<ArgumentException>(() => document.SetNamedDestination("x", Destination.Named("y"))); // names point to pages
    }

    [Fact]
    public void A_zoom_must_be_positive() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Destination.At(Document(1).Pages[0], zoom: 0));
}
