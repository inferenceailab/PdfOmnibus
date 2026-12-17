using PdfOmnibus.Annotations;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// Links and bookmarks that open another PDF file: remote go-to actions (ISO 32000-1, 12.6.4.3), their file
/// specifications (7.11.2, 7.11.3) and their destinations, a page index or a name (12.3.2.2, 12.3.2.3).
/// </summary>
public class FileDestinationTests
{
    private static PdfDocument Document()
    {
        var document = new PdfDocument { CompressContent = false };
        document.AddPage();
        return document;
    }

    private static PdfDocument SaveAndOpen(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
    }

    [Fact]
    public void A_link_to_a_page_of_another_file_is_a_GoToR_action_with_a_page_index()
    {
        PdfDocument document = Document();
        LinkAnnotation link = document.Pages[0].AddLink(72, 700, 100, 14, FileDestination.Fit("chapters/weather.pdf", 2));

        string pdf = PdfAssert.SaveAndCheck(document);

        Assert.Contains("/A << /S /GoToR /F (chapters/weather.pdf) /D [2 /Fit] >>", pdf, StringComparison.Ordinal);
        Assert.Equal(("chapters/weather.pdf", 2, null), (link.FileDestination!.File, link.FileDestination.PageIndex, link.FileDestination.Name));
        Assert.Null(link.Uri);
        Assert.Null(link.Destination);
        Assert.Null(link.NewWindow);
    }

    [Fact]
    public void A_link_to_a_name_writes_it_as_a_string_as_SetNamedDestination_stores_names()
    {
        PdfDocument document = Document();
        LinkAnnotation link = document.Pages[0].AddLink(72, 700, 100, 14, FileDestination.Named("weather.pdf", "section-2"), newWindow: true);

        string pdf = PdfAssert.SaveAndCheck(document);

        Assert.Contains("/A << /S /GoToR /F (weather.pdf) /D (section-2) /NewWindow true >>", pdf, StringComparison.Ordinal);
        Assert.Equal(("section-2", null), (link.FileDestination!.Name, link.FileDestination.PageIndex));
        Assert.True(link.NewWindow);
    }

    [Theory]
    [InlineData(false, "/NewWindow false")]
    [InlineData(null, "")]
    public void NewWindow_is_written_only_when_asked_for_either_way(bool? newWindow, string expected)
    {
        PdfDocument document = Document();
        document.Pages[0].AddLink(0, 0, 10, 10, FileDestination.Fit("a.pdf", 0), newWindow);

        string pdf = PdfAssert.SaveAndCheck(document);

        Assert.Contains($"/D [0 /Fit]{(expected.Length > 0 ? " " + expected : "")} >>", pdf, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_fit_type_of_Destination_takes_a_page_index()
    {
        Assert.Equal("[1 /XYZ 0 500 null]", Written(FileDestination.At("a.pdf", 1, left: 0, top: 500)));
        Assert.Equal("[0 /FitH 700]", Written(FileDestination.FitWidth("a.pdf", 0, top: 700)));
        Assert.Equal("[3 /FitR 10 20 30 40]", Written(FileDestination.FitRectangle("a.pdf", 3, 10, 20, 30, 40)));
        Assert.Throws<ArgumentOutOfRangeException>(() => FileDestination.At("a.pdf", 0, zoom: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => FileDestination.Fit("a.pdf", -1));

        static string Written(FileDestination destination)
        {
            PdfDocument document = Document();
            document.Pages[0].AddLink(0, 0, 10, 10, destination);
            string pdf = PdfAssert.SaveAndCheck(document);
            int start = pdf.IndexOf("/D [", StringComparison.Ordinal) + 3;
            return pdf[start..(pdf.IndexOf(']', start) + 1)];
        }
    }

    [Theory]
    [InlineData(@"chapters\weather.pdf", "chapters/weather.pdf")] // Windows separators
    [InlineData(@"..\shared\terms.pdf", "../shared/terms.pdf")]
    [InlineData(@"C:\docs\a.pdf", "/C/docs/a.pdf")] // 7.11.2: an absolute DOS path
    [InlineData("D:/docs/a.pdf", "/D/docs/a.pdf")]
    [InlineData("/home/docs/a.pdf", "/home/docs/a.pdf")]
    public void Paths_become_file_specification_strings(string path, string expected) =>
        Assert.Equal(expected, FileDestination.Fit(path, 0).File);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://example.com/a.pdf")] // a web address: AddLink(Uri)
    [InlineData(@"\\server\share\a.pdf")] // a network path
    [InlineData("C:a.pdf")] // relative to a drive's current folder
    [InlineData("a\u0001.pdf")]
    public void Paths_a_file_specification_cant_name_are_refused(string path) =>
        Assert.ThrowsAny<ArgumentException>(() => FileDestination.Fit(path, 0));

    [Fact]
    public void A_name_outside_ASCII_gets_a_file_specification_dictionary_with_UF()
    {
        PdfDocument document = Document();
        document.Pages[0].AddLink(0, 0, 10, 10, FileDestination.Fit("Kapitel/Übersicht.pdf", 0));

        PdfDocument reopened = SaveAndOpen(document);
        var link = reopened.Objects.Resolve<PdfDictionary>(((PdfArray)reopened.Pages[0].Dictionary["Annots"]!)[0])!;
        var specification = (PdfDictionary)((PdfDictionary)link["A"]!)["F"]!;

        Assert.Equal("Filespec", ((PdfName)specification["Type"]!).Value);
        Assert.Equal("Kapitel/Übersicht.pdf", ((PdfString)specification["UF"]!).ToText());
        Assert.Equal("Kapitel/Übersicht.pdf", ((PdfString)specification["F"]!).ToText());
        Assert.Equal("Kapitel/Übersicht.pdf", FileDestination.FromAction(link["A"], reopened.Objects)!.File);
    }

    [Fact]
    public void A_PDF_A_3_document_names_the_file_by_a_text_string()
    {
        // PDF/A-3 takes a file specification dictionary only for an associated file (ISO 19005-3, 6.8; veraPDF 6.8-3, 6.8-4).
        var document = new PdfDocument { PdfA = PdfAConformance.PdfA3b };
        document.AddPage().AddLink(0, 0, 10, 10, FileDestination.Fit("Übersicht.pdf", 0));
        document.Outline.Add("Other file", FileDestination.Fit("Übersicht.pdf", 0));

        PdfDocument reopened = SaveAndOpen(document);
        var link = reopened.Objects.Resolve<PdfDictionary>(((PdfArray)reopened.Pages[0].Dictionary["Annots"]!)[0])!;
        var bookmark = reopened.Objects.Resolve<PdfDictionary>(reopened.Outline.Items[0].Dictionary["A"])!;

        Assert.Equal("Übersicht.pdf", ((PdfString)((PdfDictionary)link["A"]!)["F"]!).ToText());
        Assert.Equal("Übersicht.pdf", ((PdfString)bookmark["F"]!).ToText());
    }

    [Fact]
    public void Bookmarks_open_other_files_too()
    {
        PdfDocument document = Document();
        OutlineItem appendix = document.Outline.Add("Appendix", FileDestination.Fit("appendix.pdf", 0));
        appendix.Add("Glossary", FileDestination.Named("appendix.pdf", "glossary"), newWindow: false);

        PdfDocument reopened = SaveAndOpen(document);
        OutlineItem item = reopened.Outline.Items[0];

        Assert.Null(item.Dictionary["Dest"]);
        Assert.Equal(("appendix.pdf", 0), (item.FileDestination!.File, item.FileDestination.PageIndex));
        Assert.Equal("glossary", item.Children[0].FileDestination!.Name);
        Assert.False(((PdfBoolean)reopened.Objects.Resolve<PdfDictionary>(item.Children[0].Dictionary["A"])!["NewWindow"]!).Value);
    }

    [Fact]
    public void A_bookmark_into_this_document_has_no_file_destination()
    {
        PdfDocument document = Document();
        OutlineItem item = document.Outline.Add("Start", Destination.Fit(document.Pages[0]));

        Assert.Null(item.FileDestination);
    }

    [Fact]
    public void Imported_pages_keep_their_links_to_other_files_as_they_are()
    {
        PdfDocument source = Document();
        source.Pages[0].AddLink(72, 700, 100, 14, FileDestination.Named("weather.pdf", "section-2"), newWindow: true);
        PdfDocument opened = SaveAndOpen(source);

        var merged = new PdfDocument();
        merged.ImportPage(opened.Pages[0]);
        PdfDocument reopened = SaveAndOpen(merged);
        var link = reopened.Objects.Resolve<PdfDictionary>(((PdfArray)reopened.Pages[0].Dictionary["Annots"]!)[0])!;
        FileDestination? destination = FileDestination.FromAction(link["A"], reopened.Objects);

        Assert.Equal(("weather.pdf", "section-2"), (destination!.File, destination.Name));
        Assert.True(((PdfBoolean)reopened.Objects.Resolve<PdfDictionary>(link["A"])!["NewWindow"]!).Value);
    }

    [Fact]
    public void Only_remote_go_to_actions_are_read_as_file_destinations()
    {
        PdfDocument document = Document();
        LinkAnnotation web = document.Pages[0].AddLink(0, 0, 10, 10, "https://example.com/");
        LinkAnnotation local = document.Pages[0].AddLink(0, 0, 10, 10, Destination.Fit(document.Pages[0]));

        Assert.Null(web.FileDestination);
        Assert.Null(local.FileDestination);
        Assert.Null(web.NewWindow);
    }
}
