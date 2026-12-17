using System.Text;
using PdfOmnibus.Forms;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;
using PdfOmnibus.Signatures;
using static PdfOmnibus.Tests.SignatureVerificationTests;

namespace PdfOmnibus.Tests;

/// <summary>
/// What updates after a signature changed (docs/research/pdf-signature-validation.md, checks 14 to 18): each object
/// an update lists, compared with the signed revision and sorted into kinds, and a certification signature's level
/// (DocMDP) applied to them. The fixtures stand for the incremental saving, shadow and certification attacks
/// (section 8: 8, 13 to 17, 19).
/// </summary>
public class ChangesAfterSigningTests
{
    private static PdfSignatureOptions Certified(PdfCertification level) => new() { Certification = level };

    private static byte[] SavedIncrementally(byte[] file, Action<PdfDocument> change)
    {
        PdfDocument document = PdfDocument.Open(file);
        change(document);
        using var stream = new MemoryStream();
        document.SaveIncremental(stream);
        return stream.ToArray();
    }

    private static PdfObjectChange Change(PdfSignatureReport report, PdfChange change, string description) =>
        Assert.Single(report.ChangesAfterSigning.SelectMany(r => r.Objects), o => o.Change == change && o.Description == description);

    [Fact]
    public void A_signature_of_the_whole_file_has_no_changes_after_it()
    {
        PdfSignatureReport report = Report(Signed());

        Assert.Empty(report.ChangesAfterSigning);
        Assert.Null(report.CertificationLevel);
    }

    [Fact]
    public void A_second_signature_counts_as_signing_and_nothing_else()
    {
        byte[] twice = Signed(PdfDocument.Open(Signed()), new PdfSignatureOptions
        {
            FieldName = "Second",
            Page = null,
        });

        PdfRevisionChanges update = Assert.Single(Report(twice).ChangesAfterSigning);

        Assert.Equal(2, update.Revision);
        Assert.Equal([PdfChangeKind.Signature], update.Kinds);
        Assert.Contains(update.Objects, o => o is { Change: PdfChange.Added, Description: "signature dictionary" });
        Assert.Contains(update.Objects, o => o is { Change: PdfChange.Added, Description: "signature field" });
        Assert.Contains(update.Objects, o => o is { Change: PdfChange.Changed, Description: "form dictionary, a signature field added" });
        Assert.Contains(update.Objects, o => o is { Change: PdfChange.Changed, Description: "page, its annotation list" });
    }

    [Fact]
    public void A_changed_page_content_is_other_than_signing() // incremental saving attack
    {
        byte[] file = Signed();
        PdfSignatureReport report = Report(Update(file, [(ContentObject(file), Evil)]));

        PdfObjectChange content = Change(report, PdfChange.Changed, "page content");
        Assert.Equal(PdfChangeKind.Other, content.Kind);
        Assert.Equal(ContentObject(file), content.ObjectNumber);
    }

    [Fact]
    public void A_freed_object_of_the_signed_revision_is_a_problem() // shadow attack, hide (freeing an overlay)
    {
        byte[] file = Signed();
        int content = ContentObject(file);
        byte[] update = Encoding.Latin1.GetBytes(
            $"xref\n0 1\n0000000000 65535 f \n{content} 1\n0000000000 00001 f \ntrailer\n<< /Size {new ObjectResolver(file).Trailer["Size"]} /Root {new ObjectResolver(file).Trailer["Root"]} /Prev {Startxref(file)} >>\nstartxref\n{file.Length}\n%%EOF\n");

        PdfSignatureReport report = Report([.. file, .. update]);

        Assert.Equal(PdfChangeKind.Other, Change(report, PdfChange.Freed, "page content").Kind);
        Assert.Contains(report.Problems, p => p.Contains("frees object", StringComparison.Ordinal));
    }

    [Fact]
    public void An_object_pointed_at_a_hidden_body_of_the_signed_bytes_is_a_problem() // shadow attack, hide and replace
    {
        // Before signing: an update that holds a second body for the page content, which its table doesn't list.
        byte[] unsigned;
        using (var stream = new MemoryStream())
        {
            Document().Save(stream);
            unsigned = stream.ToArray();
        }

        int content = ContentObject(unsigned);
        byte[] withHidden = Update(unsigned, [(content, Evil), (950, "(harmless)")], entries: [(950, 1)]);
        int hidden = Encoding.Latin1.GetString(withHidden).LastIndexOf($"\n{content} 0 obj", StringComparison.Ordinal) + 1;
        byte[] signed = Signed(PdfDocument.Open(withHidden));

        // After signing: an update of a table alone, pointing the content at the hidden body.
        byte[] update = Encoding.Latin1.GetBytes(
            $"xref\n0 1\n0000000000 65535 f \n{content} 1\n{hidden:D10} 00000 n \ntrailer\n<< /Size 951 /Root {new ObjectResolver(signed).Trailer["Root"]} /Prev {Startxref(signed)} >>\nstartxref\n{signed.Length}\n%%EOF\n");
        PdfSignatureReport report = Report([.. signed, .. update]);

        Assert.Equal(content, Change(report, PdfChange.Repointed, "page content").ObjectNumber);
        Assert.Contains(report.Problems, p => p.Contains("hide and replace", StringComparison.Ordinal));
        Assert.Contains("9999", PdfDocument.Open([.. signed, .. update]).Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_replaced_font_is_other_than_signing() // shadow attack, replace via overwrite
    {
        byte[] file = Signed();
        PdfDocument document = PdfDocument.Open(file);
        var font = (PdfReference)((PdfDictionary)document.Objects.Resolve<PdfDictionary>(document.Pages[0].Dictionary["Resources"])!["Font"]!).Single().Value;

        PdfSignatureReport report = Report(Update(file, [(font.ObjectNumber, "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>")]));

        Assert.Equal(PdfChangeKind.Other, Change(report, PdfChange.Changed, "font").Kind);
    }

    [Theory]
    [InlineData(PdfCertification.NoChanges, true)]
    [InlineData(PdfCertification.FormFilling, false)]
    [InlineData(PdfCertification.Annotations, false)]
    public void A_signature_after_a_certification_is_allowed_from_level_2(PdfCertification level, bool problem) // DocMDP
    {
        byte[] certified = Signed(options: Certified(level));
        byte[] twice = Signed(PdfDocument.Open(certified), new PdfSignatureOptions { FieldName = "Second" });

        PdfSignatureReport report = Report(twice);

        Assert.Equal((int)level, report.CertificationLevel);
        Assert.Equal(problem, report.Problems.Any(p => p.Contains("certification", StringComparison.Ordinal)));
    }

    [Fact]
    public void Validation_data_added_after_a_no_changes_certification_is_allowed()
    {
        byte[] file = Signed(options: Certified(PdfCertification.NoChanges));
        var catalog = (PdfReference)new ObjectResolver(file).Trailer["Root"]!;
        string body = PdfDocument.Open(file).Catalog.ToString().TrimEnd('>', ' ') + " /DSS 960 0 R >>";

        PdfSignatureReport report = Report(Update(file, [(catalog.ObjectNumber, body), (960, "<< /Certs [] >>")]));

        Assert.Equal([PdfChangeKind.SecurityStore], Assert.Single(report.ChangesAfterSigning).Kinds);
        Assert.DoesNotContain(report.Problems, p => p.Contains("certification", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(PdfCertification.FormFilling, true)]
    [InlineData(PdfCertification.Annotations, false)]
    public void An_annotation_added_after_a_certification_is_allowed_only_at_level_3(PdfCertification level, bool problem) // evil annotation attack
    {
        byte[] file = Signed(options: Certified(level));
        byte[] annotated = SavedIncrementally(file, document => document.Pages[0].AddLink(72, 650, 100, 20, "https://example.org/"));

        PdfSignatureReport report = Report(annotated);

        Assert.Contains(PdfChangeKind.Annotation, Assert.Single(report.ChangesAfterSigning).Kinds);
        Assert.Contains(report.ChangesAfterSigning[0].Objects, o => o is { Change: PdfChange.Added, Description: "annotation /Link" });
        Assert.Equal(problem, report.Problems.Any(p => p.Contains("certification", StringComparison.Ordinal)));
    }

    [Fact]
    public void An_annotation_without_a_subtype_is_a_problem() // evil annotation attack, hidden from the annotation list
    {
        byte[] file = Signed(options: Certified(PdfCertification.Annotations));
        byte[] annotated = SavedIncrementally(file, document =>
        {
            var annotation = new PdfDictionary { ["Type"] = new PdfName("Annot"), ["Rect"] = PdfArray.FromNumbers(72, 600, 300, 640), ["Contents"] = PdfString.FromText("Pay 9999") };
            document.Pages[0].AddAnnotation(document.Objects.Add(annotation));
        });

        PdfSignatureReport report = Report(annotated);

        Assert.Contains(report.Problems, p => p.Contains("without a /Subtype", StringComparison.Ordinal));
    }

    [Fact]
    public void An_unsigned_signature_field_added_after_signing_is_listed() // sneaky signature attack
    {
        byte[] file = Signed(options: Certified(PdfCertification.FormFilling));
        byte[] sneaky = SavedIncrementally(file, document =>
        {
            PdfPage page = document.Pages[0];
            var field = new PdfDictionary
            {
                ["Type"] = new PdfName("Annot"),
                ["Subtype"] = new PdfName("Widget"),
                ["FT"] = new PdfName("Sig"),
                ["T"] = PdfString.FromText("Sneaky"),
                ["Rect"] = PdfArray.FromNumbers(72, 600, 300, 640),
                ["P"] = page.Reference,
            };
            PdfReference reference = document.Objects.Add(field);
            page.AddAnnotation(reference);
            ((PdfArray)document.Objects.Resolve<PdfArray>(document.Form.Dictionary!["Fields"])!).Add(reference);
        });

        PdfSignatureReport report = Report(sneaky);

        Assert.Equal(PdfChangeKind.Signature, Change(report, PdfChange.Added, "visible signature field").Kind);
        Assert.Contains(report.Problems, p => p.Contains("sneaky signature", StringComparison.Ordinal));
        Assert.Single(PdfDocument.Open(sneaky).VerifySignatures()); // it isn't a signature: nothing to verify
    }

    [Fact]
    public void Signing_a_field_prepared_before_the_certification_is_allowed_and_a_new_visible_one_is_not()
    {
        PdfDocument document = Document();
        document.Form.AddSignatureField("Provider", document.Pages[0], 320, 100, 200, 50);
        byte[] certified = Signed(document, Certified(PdfCertification.FormFilling));

        byte[] prepared = Signed(PdfDocument.Open(certified), new PdfSignatureOptions { FieldName = "Provider" });
        PdfDocument other = PdfDocument.Open(certified);
        byte[] added = Signed(other, new PdfSignatureOptions { FieldName = "Other", Page = other.Pages[0], X = 72, Y = 100 });
        PdfDocument approved = PdfDocument.Open(Signed());
        byte[] afterApproval = Signed(approved, new PdfSignatureOptions { FieldName = "Other", Page = approved.Pages[0] });

        PdfSignatureReport intoPrepared = Report(prepared);
        Assert.Empty(intoPrepared.Problems);
        Assert.Contains(intoPrepared.ChangesAfterSigning[0].Objects, o => o is { Change: PdfChange.Changed, Description: "visible signature field, signed" });
        Assert.Contains(Report(added).Problems, p => p.Contains("sneaky signature", StringComparison.Ordinal));
        Assert.DoesNotContain(Report(afterApproval).Problems, p => p.Contains("sneaky", StringComparison.Ordinal)); // after an approval signature, only listed
    }

    [Fact]
    public void A_prepared_signature_field_is_an_empty_box_until_signed()
    {
        PdfDocument document = Document();
        PdfSignatureField field = document.Form.AddSignatureField("Approval", document.Pages[0], 72, 100, 200, 50);

        Assert.False(field.IsSigned);
        Assert.Equal("Sig", ((PdfName)field.Dictionary["FT"]!).Value);
        PdfDocument signed = PdfDocument.Open(Signed(document, new PdfSignatureOptions { FieldName = "Approval" }));
        Assert.True(((PdfSignatureField)signed.Form["Approval"]!).IsSigned);
        Assert.Single(signed.Form.Fields);
    }

    [Theory]
    [InlineData(PdfCertification.NoChanges, true)]
    [InlineData(PdfCertification.FormFilling, false)]
    public void Filling_in_a_field_after_a_certification_is_allowed_from_level_2(PdfCertification level, bool problem)
    {
        PdfDocument document = Document();
        document.Form.AddTextField("name", document.Pages[0], 72, 600, 200, 20);
        byte[] file = Signed(document, Certified(level));
        byte[] filled = SavedIncrementally(file, opened => ((PdfTextField)opened.Form["name"]!).Value = "Ada");

        PdfSignatureReport report = Report(filled);

        Assert.Equal([PdfChangeKind.FormFilling], Assert.Single(report.ChangesAfterSigning).Kinds);
        Assert.Equal(problem, report.Problems.Any(p => p.Contains("certification", StringComparison.Ordinal)));
    }

    [Fact]
    public void Only_the_first_signature_can_certify()
    {
        byte[] file = Signed();

        Assert.Throws<InvalidOperationException>(() => Signed(PdfDocument.Open(file), new PdfSignatureOptions { FieldName = "Second", Certification = PdfCertification.NoChanges }));
    }

    [Fact]
    public void A_certification_signature_names_its_level_and_the_catalog_points_at_it()
    {
        byte[] file = Signed(options: Certified(PdfCertification.FormFilling));
        PdfDocument document = PdfDocument.Open(file);
        var signature = (PdfReference)document.Form["Signature1"]!.Dictionary["V"]!;

        Assert.Equal(signature, ((PdfDictionary)document.Catalog["Perms"]!)["DocMDP"]);
        Assert.Equal(2, Report(file).CertificationLevel);
        Assert.True(Report(file).IntactAndUnchangedSinceSigning);
    }

    private static int Startxref(byte[] file)
    {
        string text = Encoding.Latin1.GetString(file);
        return int.Parse(text[(text.LastIndexOf("startxref", StringComparison.Ordinal) + 9)..].Trim().Split('\n')[0].Trim(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
