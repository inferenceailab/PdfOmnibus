using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PdfOmnibus.Annotations;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// Redaction beyond the page content: annotations and form fields in the areas, thumbnails, private data
/// and the structure tree; saving whole, without unused objects or earlier revisions; the cleanup options; and the
/// search for removed text left elsewhere. Pages are written by hand, 300 by 300 points; "Dear Ada Lovelace" is at
/// (20, 200) in Helvetica 10pt, where MarkForRedaction finds the name from x 44.5 to 103.4.
/// </summary>
public class RedactionDocumentTests
{
    private const string Letter = "BT /F1 10 Tf 20 200 Td (Dear Ada Lovelace) Tj 0 -100 Td (Kind regards) Tj ET";

    // A one-page file: page keys and catalog keys to add, its content, and objects 5 on.
    private static byte[] File(string pageKeys, string content, string catalogKeys = "", params string[] more) => OpenTests.Pdf(
        [
            $"<< /Type /Catalog /Pages 2 0 R {catalogKeys} >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents 4 0 R /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> {pageKeys} >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            .. more,
        ]);

    private static byte[] Saved(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    // Every string and every decoded stream the file holds, whatever refers to it: where removed text would linger.
    private static string Everything(byte[] file)
    {
        PdfDocument document = PdfDocument.Open(file);
        var text = new StringBuilder();
        void Add(PdfObject? value)
        {
            switch (value)
            {
                case PdfString s:
                    text.Append(s.ToText()).Append('\n');
                    break;
                case PdfArray array:
                    foreach (PdfObject item in array)
                    {
                        Add(item);
                    }

                    break;
                case PdfDictionary dictionary:
                    foreach (var (_, item) in dictionary)
                    {
                        Add(item);
                    }

                    break;
                case PdfStream stream:
                    Add(stream.Dictionary);
                    try
                    {
                        text.Append(Encoding.Latin1.GetString(stream.GetDecodedData())).Append('\n');
                    }
                    catch (Exception e) when (e is FormatException or NotSupportedException)
                    {
                        text.Append(Encoding.Latin1.GetString(stream.Data)).Append('\n');
                    }

                    break;
            }
        }

        foreach (var (_, value) in document.Objects.Entries)
        {
            Add(value);
        }

        return text.ToString() + Encoding.Latin1.GetString(file);
    }

    [Fact]
    public void Annotations_in_an_area_go_with_their_popups_and_replies_and_the_others_stay()
    {
        PdfDocument document = PdfDocument.Open(File(
            "/Annots [5 0 R 6 0 R 7 0 R 8 0 R]",
            Letter,
            "",
            "<< /Type /Annot /Subtype /Text /Rect [60 195 80 215] /Contents (Who is she?) /Popup 6 0 R >>",
            "<< /Type /Annot /Subtype /Popup /Rect [200 200 280 260] /Parent 5 0 R >>",
            "<< /Type /Annot /Subtype /Text /Rect [250 250 270 270] /Contents (A reply) /IRT 5 0 R >>",
            "<< /Type /Annot /Subtype /Link /Rect [20 95 80 110] /A << /S /URI /URI (https://example.org/) >> >>"));
        PdfPage page = document.Pages[0];

        page.MarkForRedaction("Ada Lovelace");
        RedactionReport report = document.ApplyRedactions();

        PdfDocument read = PdfDocument.Open(Saved(document));
        Assert.Equal(["Link"], read.Pages[0].Annotations.Select(a => a.Subtype));
        Assert.Equal(2, report.AnnotationsRemoved); // the note and the reply; its popup with it
        Assert.DoesNotContain("Who is she?", Everything(Saved(document)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_field_with_a_widget_in_an_area_goes_whole_with_its_value()
    {
        PdfDocument document = PdfDocument.Open(File(
            "/Annots [6 0 R 7 0 R]",
            Letter,
            "/AcroForm << /Fields [5 0 R] >>",
            "<< /FT /Tx /T (name) /V (Ada Lovelace) /Kids [6 0 R 7 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Parent 5 0 R /Rect [40 195 110 212] >>",
            "<< /Type /Annot /Subtype /Widget /Parent 5 0 R /Rect [20 20 90 37] >>"));

        document.Pages[0].MarkForRedaction("Ada Lovelace");
        RedactionReport report = document.ApplyRedactions();

        byte[] file = Saved(document);
        PdfDocument read = PdfDocument.Open(file);
        Assert.Equal(1, report.FieldsRemoved);
        Assert.Contains(report.Warnings, w => w.Contains("\"name\"", StringComparison.Ordinal));
        Assert.Empty(read.Pages[0].Annotations);
        Assert.Empty(read.Form.Fields);
        Assert.DoesNotContain("Lovelace", Everything(file), StringComparison.Ordinal);
    }

    [Fact]
    public void The_thumbnail_and_a_creators_private_data_go_from_a_redacted_page()
    {
        PdfDocument document = PdfDocument.Open(File(
            "/Thumb 5 0 R /PieceInfo << /Illustrator << /Private 6 0 R >> >>",
            Letter,
            "",
            "<< /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Length 1 >>\nstream\n\x80\nendstream",
            "<< /Length 31 >>\nstream\nthe page as drawn: Ada Lovelace\nendstream"));

        document.Pages[0].MarkForRedaction("Ada Lovelace");
        document.ApplyRedactions();

        byte[] file = Saved(document);
        PdfDictionary page = PdfDocument.Open(file).Pages[0].Dictionary;
        Assert.False(page.ContainsKey("Thumb"));
        Assert.False(page.ContainsKey("PieceInfo"));
        Assert.DoesNotContain("Lovelace", Everything(file), StringComparison.Ordinal);
    }

    [Fact]
    public void Structure_elements_around_removed_content_no_longer_say_what_it_was()
    {
        string content = "/P << /MCID 0 >> BDC BT /F1 10 Tf 20 200 Td (Dear Ada Lovelace) Tj ET EMC /P << /MCID 1 >> BDC BT /F1 10 Tf 20 100 Td (Kind regards) Tj ET EMC";
        PdfDocument document = PdfDocument.Open(File(
            "/Annots [9 0 R] /StructParents 0",
            content,
            "/StructTreeRoot 5 0 R /MarkInfo << /Marked true >>",
            "<< /Type /StructTreeRoot /K 6 0 R >>",
            "<< /Type /StructElem /S /Document /P 5 0 R /K [7 0 R 8 0 R 10 0 R] /Alt (A letter to Ada Lovelace) >>",
            "<< /Type /StructElem /S /P /P 6 0 R /Pg 3 0 R /K 0 /ActualText (Dear Ada Lovelace) /E (Ada) /Alt (the greeting) >>",
            "<< /Type /StructElem /S /P /P 6 0 R /Pg 3 0 R /K 1 /ActualText (Kind regards) >>",
            "<< /Type /Annot /Subtype /Link /Rect [60 195 100 210] /StructParent 1 /A << /S /URI /URI (https://example.org/ada) >> >>",
            "<< /Type /StructElem /S /Link /P 6 0 R /Pg 3 0 R /K [<< /Type /OBJR /Obj 9 0 R >>] >>"));
        PdfDictionary Element(PdfDocument d, int number) => d.Objects.Resolve<PdfDictionary>(new PdfReference(number, 0))!;

        document.Pages[0].MarkForRedaction("Ada Lovelace");
        document.ApplyRedactions();

        Assert.False(Element(document, 7).ContainsKey("ActualText"));
        Assert.False(Element(document, 7).ContainsKey("E"));
        Assert.Equal("Redacted", ((PdfString)Element(document, 7)["Alt"]!).ToText());
        Assert.Equal("Redacted", ((PdfString)Element(document, 6)["Alt"]!).ToText()); // up to the root
        Assert.Equal("Kind regards", ((PdfString)Element(document, 8)["ActualText"]!).ToText()); // untouched
        Assert.Empty((PdfArray)Element(document, 10)["K"]!); // the link went, so does the tree's reference to it
        Assert.DoesNotContain("Lovelace", Everything(Saved(document)), StringComparison.Ordinal);
    }

    [Fact]
    public void Saving_leaves_out_objects_nothing_uses_and_appending_is_refused()
    {
        // Object 5 is an orphan, as editors leave them: an old Info dictionary, say, naming her.
        PdfDocument document = PdfDocument.Open(File("", Letter, "", "<< /Title (Letter to Ada Lovelace) >>"));

        document.Pages[0].MarkForRedaction("Ada Lovelace");
        document.ApplyRedactions();

        Assert.False(document.RemoveUnusedObjects);
        Assert.DoesNotContain("Lovelace", Everything(Saved(document)), StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => document.SaveIncremental(new MemoryStream()));
    }

    [Fact]
    public void An_earlier_revision_of_the_file_doesnt_survive()
    {
        // The file's first revision says "Ada Lovelace"; an update replaced the content with "Ada Lovelace again".
        byte[] first = File("", "BT /F1 10 Tf 20 200 Td (Ada Lovelace, first draft) Tj ET");
        string original = Encoding.Latin1.GetString(first);
        int previous = int.Parse(Regex.Match(original, @"startxref\n(\d+)").Groups[1].Value, CultureInfo.InvariantCulture);
        string content = "BT /F1 10 Tf 20 200 Td (Ada Lovelace again) Tj ET";
        string update = $"4 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n";
        int xref = first.Length + update.Length;
        string tail = $"xref\n0 1\n0000000000 65535 f\r\n4 1\n{first.Length:D10} 00000 n\r\ntrailer\n<< /Size 5 /Root 1 0 R /Prev {previous} >>\nstartxref\n{xref}\n%%EOF\n";
        PdfDocument document = PdfDocument.Open([.. first, .. Encoding.Latin1.GetBytes(update + tail)]);

        document.Pages[0].MarkForRedaction("Ada Lovelace");
        document.ApplyRedactions();

        byte[] file = Saved(document);
        Assert.Equal("again", PdfDocument.Open(file).Pages[0].ExtractText().Trim());
        Assert.DoesNotContain("Lovelace", Everything(file), StringComparison.Ordinal);
        Assert.Single(Regex.Matches(Encoding.Latin1.GetString(file), "startxref"));
    }

    [Fact]
    public void The_cleanup_removes_metadata_scripts_and_attachments_and_retitles_bookmarks()
    {
        PdfDocument document = PdfDocument.Open(File(
            "",
            Letter,
            "/Outlines 5 0 R /OpenAction << /S /JavaScript /JS (app.alert('Ada Lovelace')) >>",
            "<< /Type /Outlines /First 6 0 R /Last 6 0 R /Count 1 >>",
            "<< /Title (About Ada Lovelace) /Parent 5 0 R /Dest [3 0 R /Fit] >>"));
        document.Info.Title = "Letter to Ada Lovelace";
        document.Attachments.Add("notes.txt", Encoding.UTF8.GetBytes("Notes on Ada Lovelace"));

        document.Pages[0].MarkForRedaction("Ada Lovelace");
        document.ApplyRedactions(new RedactionCleanup { RemoveMetadata = true, RemoveJavaScript = true, RemoveAttachments = true });

        byte[] file = Saved(document);
        PdfDocument read = PdfDocument.Open(file);
        Assert.Null(read.Info.Title);
        Assert.Empty(read.Attachments);
        Assert.False(read.Catalog.ContainsKey("OpenAction"));
        Assert.DoesNotContain("Lovelace", Everything(file), StringComparison.Ordinal);
    }

    [Fact]
    public void The_cleanup_runs_when_no_page_has_marks()
    {
        PdfDocument document = PdfDocument.Open(File("", Letter, "/OpenAction << /S /JavaScript /JS (app.alert('hello')) >>"));
        document.Info.Title = "Letter to Ada Lovelace";

        RedactionReport report = document.ApplyRedactions(new RedactionCleanup { RemoveMetadata = true, RemoveJavaScript = true });

        PdfDocument read = PdfDocument.Open(Saved(document));
        Assert.Equal(0, report.Applied);
        Assert.Null(read.Info.Title);
        Assert.False(read.Catalog.ContainsKey("OpenAction"));
    }

    [Fact]
    public void Sanitize_removes_metadata_scripts_and_attachments_and_leaves_redaction_marks_unapplied()
    {
        PdfDocument document = PdfDocument.Open(File("", Letter, "/OpenAction << /S /JavaScript /JS (app.alert('hello')) >>"));
        document.Info.Title = "Letter to Ada Lovelace";
        document.Attachments.Add("notes.txt", Encoding.UTF8.GetBytes("Private notes"));
        document.Pages[0].MarkForRedaction("Ada Lovelace");

        document.Sanitize(new RedactionCleanup { RemoveMetadata = true, RemoveJavaScript = true, RemoveAttachments = true });

        byte[] file = Saved(document);
        PdfDocument read = PdfDocument.Open(file);
        Assert.Null(read.Info.Title);
        Assert.Empty(read.Attachments);
        Assert.False(read.Catalog.ContainsKey("OpenAction"));
        Assert.DoesNotContain("Private notes", Everything(file), StringComparison.Ordinal); // not even in an unused object
        Assert.DoesNotContain("app.alert", Everything(file), StringComparison.Ordinal);
        Assert.Contains("Ada Lovelace", read.Pages[0].ExtractText(), StringComparison.Ordinal); // the mark is still only a mark
        Assert.Contains(read.Pages[0].Annotations, annotation => annotation.Subtype == "Redact");
        Assert.Throws<InvalidOperationException>(() => document.SaveIncremental(new MemoryStream())); // it would keep the old revision
    }

    [Fact]
    public void Sanitize_that_removes_nothing_leaves_incremental_saving_open()
    {
        PdfDocument document = PdfDocument.Open(File("", Letter));

        document.Sanitize(new RedactionCleanup());

        using var stream = new MemoryStream();
        document.SaveIncremental(stream);
        Assert.True(stream.Length > 0);
    }

    [Fact]
    public void Removed_text_left_elsewhere_is_reported_where_it_is()
    {
        PdfDocument document = PdfDocument.Open(File(
            "/Annots [5 0 R]",
            "BT /F1 10 Tf 20 200 Td (Dear Ada Lovelace) Tj 0 -100 Td (Lovelace again, unmarked) Tj ET",
            "/OpenAction << /S /JavaScript /JS (app.alert('Ada Lovelace')) >>",
            "<< /Type /Annot /Subtype /Text /Rect [250 250 270 270] /Contents (Call Ada Lovelace) >>"));
        document.Info.Title = "Letter to Ada Lovelace";

        document.Pages[0].MarkForRedaction("Ada Lovelace", new RedactionOptions { WholeLines = false });
        document.Pages[0].AddRedaction(15, 190, 10, 5); // a second mark, by area, so the first's text is all that went
        RedactionReport report = document.ApplyRedactions(new RedactionCleanup { RedactBookmarkTitles = false });

        string warnings = string.Join("\n", report.Warnings);
        Assert.Contains("the text of page 1", warnings, StringComparison.Ordinal); // "Lovelace again"
        Assert.Contains("page 1 › /Annots › /Contents", warnings, StringComparison.Ordinal);
        Assert.Contains("the document information › /Title", warnings, StringComparison.Ordinal);
        Assert.Contains("/OpenAction › /JS", warnings, StringComparison.Ordinal);
        Assert.Contains("Bland et al.", warnings, StringComparison.Ordinal);
    }

    [Fact]
    public void Whole_lines_can_be_marked_so_no_width_is_left_to_measure()
    {
        PdfDocument document = PdfDocument.Open(File("", Letter));
        PdfPage page = document.Pages[0];

        IReadOnlyList<PdfAnnotation> marks = page.MarkForRedaction("Lovelace", new RedactionOptions { WholeLines = true });
        document.ApplyRedactions();

        Assert.Single(marks);
        Assert.Equal("Kind regards", PdfDocument.Open(Saved(document)).Pages[0].ExtractText().Trim());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Redaction_decodes_indirect_filters_in_page_streams(bool array)
    {
        PdfDocument document = PdfDocument.Open(File("", Letter));
        var stream = document.Objects.Resolve<PdfStream>(document.Pages[0].Dictionary["Contents"])!;
        stream.CompressFlate();
        PdfReference filter = document.Objects.Add(stream.Dictionary["Filter"]!);
        stream.Dictionary["Filter"] = array ? document.Objects.Add(new PdfArray(filter)) : filter;
        document = PdfDocument.Open(Saved(document));
        document.Pages[0].AddRedaction(10, 180, 200, 40);

        RedactionReport report = document.ApplyRedactions();

        Assert.True(report.GlyphsRemoved > 0);
        byte[] bytes = Saved(document);
        Assert.DoesNotContain("Lovelace", Everything(bytes), StringComparison.Ordinal);
        Assert.Equal("Kind regards", PdfDocument.Open(bytes).Pages[0].ExtractText().Trim());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_unreadable_page_or_form_cannot_be_reported_as_redacted(bool form)
    {
        PdfDocument document = PdfDocument.Open(File("", Letter));
        PdfPage page = document.Pages[0];
        var stream = document.Objects.Resolve<PdfStream>(page.Dictionary["Contents"])!;
        stream.Dictionary["Filter"] = new PdfName("UnknownFilter");
        if (form)
        {
            stream.Dictionary["Subtype"] = new PdfName("Form");
            stream.Dictionary["BBox"] = PdfArray.FromNumbers(0, 0, 300, 300);
            document.Objects.Resolve<PdfDictionary>(page.Dictionary["Resources"])!["XObject"] =
                new PdfDictionary { ["Fm"] = page.Dictionary["Contents"] };
            page.Dictionary["Contents"] = document.Objects.Add(new PdfStream("/Fm Do"u8.ToArray()));
        }

        page.AddRedaction(10, 180, 200, 40);
        Assert.Throws<NotSupportedException>(() => document.ApplyRedactions());
        Assert.Equal("Redact", Assert.Single(page.Annotations).Subtype);
    }

    [Fact]
    public void A_broken_content_array_stops_redaction_instead_of_hiding_a_partial_read()
    {
        PdfDocument document = PdfDocument.Open(File("", "[ (unfinished"));
        document.Pages[0].AddRedaction(10, 180, 200, 40);
        Assert.ThrowsAny<FormatException>(() => document.ApplyRedactions());
        Assert.Single(document.Pages[0].Annotations);
    }

    [Fact]
    public void Cleanup_removes_associated_files_from_reopened_pdfa3()
    {
        var original = new PdfDocument { PdfA = PdfAConformance.PdfA3b };
        original.AddPage();
        original.Attachments.Add("invoice.xml", "<data>PRIVATE_XML</data>"u8.ToArray(), "text/xml");
        PdfDocument document = PdfDocument.Open(Saved(original));
        Assert.NotNull(document.Catalog["AF"]);
        document.Pages[0].Dictionary["AF"] = document.Catalog["AF"];
        document.Pages[0].AddRedaction(10, 10, 100, 20);

        document.ApplyRedactions(new RedactionCleanup { RemoveAttachments = true });

        byte[] bytes = Saved(document);
        PdfDocument read = PdfDocument.Open(bytes);
        Assert.Empty(read.Attachments);
        Assert.Null(read.Catalog["AF"]);
        Assert.Null(read.Pages[0].Dictionary["AF"]);
        Assert.DoesNotContain("PRIVATE_XML", Everything(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void Script_cleanup_filters_chained_action_arrays_and_preserves_other_actions()
    {
        PdfDocument document = PdfDocument.Open(File("", Letter,
            "/OpenAction << /S /Named /N /FirstPage /Next 5 0 R >>",
            "[6 0 R << /S /Named /N /LastPage /Next [6 0 R] >>]",
            "<< /S /JavaScript /JS (/* removed script */) >>"));
        document.Pages[0].AddRedaction(10, 10, 50, 20);
        document.ApplyRedactions(new RedactionCleanup { RemoveJavaScript = true });

        byte[] bytes = Saved(document);
        PdfDocument read = PdfDocument.Open(bytes);
        var open = read.Objects.Resolve<PdfDictionary>(read.Catalog["OpenAction"])!;
        var next = Assert.IsType<PdfDictionary>(Assert.Single(read.Objects.Resolve<PdfArray>(open["Next"])!));
        Assert.Equal("LastPage", Assert.IsType<PdfName>(next["N"]).Value);
        Assert.Null(next["Next"]);
        Assert.DoesNotContain("removed script", Everything(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void Redaction_refuses_a_corrupt_flate_stream_even_when_extraction_recovers_text()
    {
        PdfDocument document = PdfDocument.Open(File("", Letter));
        var stream = document.Objects.Resolve<PdfStream>(document.Pages[0].Dictionary["Contents"])!;
        stream.CompressFlate();
        stream.Data[^1] ^= 1;
        Assert.Contains("Lovelace", document.Pages[0].ExtractText(), StringComparison.Ordinal);
        document.Pages[0].AddRedaction(10, 180, 200, 40);

        Assert.Throws<FormatException>(() => document.ApplyRedactions());
        Assert.Single(document.Pages[0].Annotations);
    }

    [Theory]
    [InlineData("ASCIIHexDecode", "3731")]
    [InlineData("ASCII85Decode", "453C")]
    [InlineData("LZWDecode", "3880")]
    [InlineData("RunLengthDecode", "0071")]
    public void Redaction_rejects_incomplete_filter_data_even_when_part_of_it_decodes(string filter, string hex)
    {
        PdfDocument document = PdfDocument.Open(File("", Letter));
        var stream = new PdfStream(Convert.FromHexString(hex), new PdfDictionary { ["Filter"] = new PdfName(filter) });
        document.Pages[0].Dictionary["Contents"] = document.Objects.Add(stream);
        Assert.Equal("q", Encoding.ASCII.GetString(stream.GetDecodedData()));
        document.Pages[0].AddRedaction(10, 180, 200, 40);

        Assert.Throws<FormatException>(() => document.ApplyRedactions());
        Assert.Single(document.Pages[0].Annotations);
    }

    [Fact]
    public void Cleanup_finds_associated_files_outside_the_name_tree_and_keeps_unrelated_resources()
    {
        PdfDocument document = PdfDocument.Open(File("/AF [5 0 R]", Letter,
            "/OtherFile 5 0 R /Resources << /Font << /EF << /Type /Font /BaseFont /Helvetica >> >> /ColorSpace << /AF [/CalGray << >>] >> >>",
            "<< /Type /Filespec /F (data.txt) /EF << /F 6 0 R >> >>",
            "<< /Type /EmbeddedFile /Length 7 >>\nstream\nPRIVATE\nendstream"));
        Assert.Empty(document.Attachments);
        document.Pages[0].AddRedaction(10, 10, 100, 20);
        document.ApplyRedactions(new RedactionCleanup { RemoveAttachments = true });

        byte[] bytes = Saved(document);
        PdfDocument read = PdfDocument.Open(bytes);
        Assert.Null(read.Pages[0].Dictionary["AF"]);
        Assert.Null(read.Objects.Resolve<PdfDictionary>(read.Catalog["OtherFile"])!["EF"]);
        Assert.DoesNotContain("PRIVATE", Everything(bytes), StringComparison.Ordinal);
        var resources = read.Objects.Resolve<PdfDictionary>(read.Catalog["Resources"])!;
        Assert.NotNull(read.Objects.Resolve<PdfDictionary>(resources["Font"])!["EF"]);
        Assert.NotNull(read.Objects.Resolve<PdfDictionary>(resources["ColorSpace"])!["AF"]);
    }

    // Slips viewers read past. Read in another way than theirs, the text would be somewhere else than it shows, and stay.
    [Theory]
    [InlineData("BT /F1 10 Tf - 200 Td (Lovelace) Tj ET")]
    [InlineData("BT /F1 10 Tf 1 0 0 1 . 200 Tm (Lovelace) Tj ET")]
    [InlineData("1 0 0 1 -. 200 cm BT /F1 10 Tf (Lovelace) Tj ET")]
    [InlineData("BT /F1 10 Tf 20 200 Td [(Love) - (lace)] TJ ET")]
    [InlineData("BT /F1 10 Tf 20 200 Td (Lovelace) Tj ) ET")]
    [InlineData("BT /F1 10 Tf 20 200 Td (Lovelace) Tj ET 0 /Name")]
    public void Redaction_reads_small_slips_in_content_as_viewers_do(string content)
    {
        PdfDocument document = PdfDocument.Open(File("", content));
        document.Pages[0].AddRedaction(0, 190, 200, 30);

        Assert.Equal(8, document.ApplyRedactions().GlyphsRemoved);
        Assert.DoesNotContain("Love", Everything(Saved(document)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("BT /F1 10 Tf 20 200 Td (Dear) Tj (Lovelace)")]
    [InlineData("BT /F1 10 Tf 20 200 Td (Lovelace")]
    public void Redaction_stops_when_text_is_cut_off(string content)
    {
        PdfDocument document = PdfDocument.Open(File("", content));
        document.Pages[0].AddRedaction(0, 190, 200, 30);
        Assert.ThrowsAny<FormatException>(() => document.ApplyRedactions());
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Redaction_accepts_an_end_of_line_counted_in_a_Flate_streams_length(string end)
    {
        PdfDocument document = PdfDocument.Open(File("", Letter));
        var stream = document.Objects.Resolve<PdfStream>(document.Pages[0].Dictionary["Contents"])!;
        stream.CompressFlate();
        stream.ReplaceEncodedData([.. stream.Data, .. Encoding.ASCII.GetBytes(end)]);
        document.Pages[0].AddRedaction(10, 180, 200, 40);

        Assert.True(document.ApplyRedactions().GlyphsRemoved > 0);
        Assert.DoesNotContain("Lovelace", Everything(Saved(document)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[4 0 R null]", true)]
    [InlineData("[4 0 R 99 0 R]", true)] // an object the file doesn't have means null
    [InlineData("[4 0 R 5 0 R]", false)] // one that can't be read may hold text
    [InlineData("[4 0 R 5 1 R]", false)] // and so may another generation, which some viewers show
    [InlineData("[4 0 R 12]", false)]
    public void Redaction_skips_only_content_entries_that_are_null(string contents, bool redacts)
    {
        byte[] file = OpenTests.Pdf(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents {contents} /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> >>",
            $"<< /Length {Letter.Length} >>\nstream\n{Letter}\nendstream",
            "<< /Length ] >>",
        ]);
        PdfDocument document = PdfDocument.Open(file);
        document.Pages[0].AddRedaction(10, 180, 200, 40);

        if (redacts)
        {
            Assert.True(document.ApplyRedactions().GlyphsRemoved > 0);
        }
        else
        {
            Assert.Throws<FormatException>(() => document.ApplyRedactions());
        }
    }
}
