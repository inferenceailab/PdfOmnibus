using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;
using PdfOmnibus.Signatures;

namespace PdfOmnibus.Tests;

/// <summary>
/// Checking signatures (ISO 32000-1, 12.8; ETSI EN 319 142-1) against tampered files, each made from a file PdfOmnibus
/// signed and tied to an attack in docs/research/pdf-signature-validation.md (section 8): universal signature
/// forgery, signature wrapping, incremental saving, the two iText bypasses of 2026 and pyHanko's advisories.
/// The reports state facts; these tests check that each tampering shows in them.
/// </summary>
public class SignatureVerificationTests
{
    private static readonly X509Certificate2 Signer = Certificate("CN=PdfOmnibus Verified Signer");
    private static readonly PadesTests.TestTimestampAuthority Authority = new();

    private static X509Certificate2 Certificate(string subject)
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, critical: true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    internal static PdfDocument Document()
    {
        var document = new PdfDocument { CompressContent = false };
        document.AddPage().Content.BeginText().SetFont(Fonts.StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("Pay 100 euros").EndText();
        return document;
    }

    internal static byte[] Signed(PdfDocument? document = null, PdfSignatureOptions? options = null)
    {
        using var stream = new MemoryStream();
        (document ?? Document()).Sign(stream, new CertificateSigner(Signer), options ?? new PdfSignatureOptions { Timestamper = Authority });
        return stream.ToArray();
    }

    private static readonly X509Certificate2Collection Roots = [Signer, Authority.Certificate];

    internal static PdfSignatureReport Report(byte[] file, string field = "Signature1") =>
        PdfDocument.Open(file).VerifySignatures(new PdfSignatureVerificationOptions { TrustedRoots = Roots }).Single(r => r.FieldName == field);

    // Replaces text with text of the same length, so no offset moves.
    private static byte[] Patch(byte[] file, string find, string replace, int occurrence = 0)
    {
        Assert.Equal(find.Length, replace.Length);
        string text = Encoding.Latin1.GetString(file);
        int at = -1;
        for (int i = 0; i <= occurrence; i++)
        {
            at = text.IndexOf(find, at + 1, StringComparison.Ordinal);
            Assert.True(at >= 0, $"\"{find}\" not found");
        }

        byte[] copy = [.. file];
        Encoding.Latin1.GetBytes(replace).CopyTo(copy, at);
        return copy;
    }

    private static int[] ByteRange(byte[] file)
    {
        string text = Encoding.Latin1.GetString(file);
        int at = text.LastIndexOf("/ByteRange [", StringComparison.Ordinal) + "/ByteRange [".Length;
        return [.. text[at..text.IndexOf(']', at)].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(n => int.Parse(n, CultureInfo.InvariantCulture))];
    }

    // A hand-written incremental update: the objects as given, a cross-reference table for them (each listed once,
    // or as the entries say), and a trailer pointing back to the file's own.
    internal static byte[] Update(byte[] file, IReadOnlyList<(int Number, string Body)> objects, string trailerExtra = "", IReadOnlyList<(int Number, int Index)>? entries = null)
    {
        var resolver = new ObjectResolver(file);
        int size = (int)((PdfInteger)resolver.Trailer["Size"]!).Value;
        string text = Encoding.Latin1.GetString(file);
        int previous = int.Parse(text[(text.LastIndexOf("startxref", StringComparison.Ordinal) + 9)..].Trim().Split('\n')[0].Trim(), CultureInfo.InvariantCulture);
        var update = new StringBuilder();
        var offsets = new List<int>();
        foreach (var (number, body) in objects)
        {
            offsets.Add(file.Length + update.Length);
            update.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{body}\nendobj\n");
        }

        int xref = file.Length + update.Length;
        entries ??= [.. objects.Select((o, i) => (o.Number, i))];
        update.Append("xref\n0 1\n0000000000 65535 f \n");
        foreach (var (number, index) in entries)
        {
            update.Append(CultureInfo.InvariantCulture, $"{number} 1\n{offsets[index]:D10} 00000 n \n");
        }

        update.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {Math.Max(size, objects.Max(o => o.Number) + 1)} /Root {resolver.Trailer["Root"]} /Prev {previous}{trailerExtra} >>\nstartxref\n{xref}\n%%EOF\n");
        return [.. file, .. Encoding.Latin1.GetBytes(update.ToString())];
    }

    // The page's content stream: what an attacker changes to change what the page says.
    internal static int ContentObject(byte[] file)
    {
        PdfObject contents = PdfDocument.Open(file).Pages[0].Dictionary["Contents"]!;
        return ((PdfReference)(contents is PdfArray array ? array[0] : contents)).ObjectNumber;
    }

    internal const string Evil = "<< /Length 45 >>\nstream\nBT /F1 12 Tf 72 700 Td (Pay 9999 euros) Tj ET\nendstream";

    [Fact]
    public void An_untouched_signature_is_intact_trusted_and_timestamped()
    {
        PdfSignatureReport report = Report(Signed());

        Assert.True(report.IntactAndUnchangedSinceSigning, report.ToString());
        Assert.Empty(report.Problems);
        Assert.Equal("ETSI.CAdES.detached", report.SubFilter);
        Assert.True(report.ByteRangeWellFormed && report.GapIsOwnContents && report.DigestMatches && report.SignatureVerifies);
        Assert.True(report.SigningCertificateMatches);
        Assert.Equal(PdfSignatureCoverage.WholeFile, report.Coverage);
        Assert.Equal((1, 1, 0), (report.SignedRevision, report.Revisions, report.RevisionsAfter));
        Assert.Equal(Signer.Thumbprint, report.Signer!.Thumbprint);
        Assert.Equal("SHA256", report.DigestAlgorithm);
        Assert.True(report.Timestamp!.Verified);
        Assert.Equal(Authority.Certificate.Thumbprint, report.Timestamp.Authority!.Thumbprint);
        Assert.True(report.Timestamp.Chain!.Trusted);
        Assert.True(report.Chain!.Trusted);
        Assert.Equal(PdfValidationTimeSource.Timestamp, report.Chain.TimeSource);
        Assert.False(report.RevocationChecked);
    }

    [Fact]
    public void Two_signatures_in_updates_the_first_covering_its_revision()
    {
        byte[] original = Signed(PdfDocument.Open(Signed()), new PdfSignatureOptions { FieldName = "Second", Format = PdfSignatureFormat.Pkcs7 });

        PdfSignatureReport first = Report(original), second = Report(original, "Second");

        Assert.Equal(PdfSignatureCoverage.WholeRevision, first.Coverage);
        Assert.Equal((1, 2, 1), (first.SignedRevision, first.Revisions, first.RevisionsAfter));
        Assert.False(first.IntactAndUnchangedSinceSigning);
        Assert.True(first.DigestMatches && first.SignatureVerifies && first.GapIsOwnContents);
        Assert.True(second.IntactAndUnchangedSinceSigning, second.ToString());
        Assert.Null(second.SigningCertificateMatches); // the PKCS #7 kind has none
        Assert.NotNull(second.ClaimedSigningTime);
    }

    [Fact]
    public void Without_trusted_roots_nothing_is_said_about_trust_and_a_stranger_is_untrusted()
    {
        byte[] file = Signed();
        PdfSignatureReport report = PdfDocument.Open(file).VerifySignatures().Single();
        Assert.Null(report.Chain);
        Assert.True(report.IntactAndUnchangedSinceSigning);

        PdfSignatureReport stranger = PdfDocument.Open(file).VerifySignatures(new PdfSignatureVerificationOptions { TrustedRoots = [Certificate("CN=Someone Else")] }).Single();
        Assert.False(stranger.Chain!.Trusted);
        Assert.Contains(stranger.Problems, p => p.Contains("trusted root", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/ByteRange [0 ", "/ByteRange [1 ")] // not from the start
    [InlineData("/ByteRange [0 ", "/ByteRange [  ")] // three numbers
    [InlineData("/ByteRange [0 ", "/ByteRange   0")] // not an array
    [InlineData("/ByteRange [0 ", "/ByteRangX [0 ")] // none
    public void A_malformed_byte_range_is_not_verified(string find, string replace) // universal signature forgery
    {
        PdfSignatureReport report = Report(Patch(Signed(), find, replace));

        Assert.False(report.ByteRangeWellFormed);
        Assert.False(report.DigestMatches || report.SignatureVerifies);
        Assert.False(report.IntactAndUnchangedSinceSigning);
    }

    [Fact]
    public void Contents_as_a_literal_string_is_not_the_signature() // universal signature forgery, pyHanko GHSA-639c
    {
        byte[] file = Signed();
        int[] range = ByteRange(file);
        file[range[1]] = (byte)'(';
        file[range[2] - 1] = (byte)')';

        PdfSignatureReport report = Report(file);

        Assert.False(report.IntactAndUnchangedSinceSigning);
        Assert.False(report.GapIsOwnContents && report.SignatureVerifies);
    }

    [Fact]
    public void A_changed_signed_byte_breaks_the_digest_but_not_the_signature_over_the_attributes()
    {
        PdfSignatureReport report = Report(Patch(Signed(), "(Pay 100 euros)", "(Pay 900 euros)"));

        Assert.False(report.DigestMatches);
        Assert.True(report.SignatureVerifies); // the signed attributes are as signed: the bytes are what changed
        Assert.Contains(report.Problems, p => p.Contains("changed after signing", StringComparison.Ordinal));
    }

    [Fact]
    public void A_gap_larger_than_the_signature_is_signature_wrapping()
    {
        byte[] file = Signed();
        int[] range = ByteRange(file);
        string old = $"[0 {range[1]} {range[2]} {range[3]}";
        string moved = $"[0 {range[1]} {range[2] + 10} {range[3] - 10}";
        byte[] wrapped = Patch(file, old + new string(' ', Math.Max(0, moved.Length - old.Length)), moved.PadRight(Math.Max(old.Length, moved.Length)));

        PdfSignatureReport report = Report(wrapped);

        Assert.True(report.ByteRangeWellFormed);
        Assert.False(report.GapIsOwnContents);
        Assert.Contains(report.Problems, p => p.Contains("signature wrapping", StringComparison.Ordinal));
    }

    [Fact]
    public void A_gap_of_the_hex_digits_alone_is_the_signatures_own_but_not_as_the_standard_says()
    {
        // As some writers do (pdf.js's signed_verified.pdf): "<" and ">" in the signed parts. Here the signature was
        // made over the standard gap, so the digest no longer matches; the gap check is what this is about.
        byte[] file = Signed();
        int[] range = ByteRange(file);
        string old = $"[0 {range[1]} {range[2]} {range[3]}";
        string inner = $"[0 {range[1] + 1} {range[2] - 1} {range[3] + 1}";
        byte[] patched = Patch(file, old + new string(' ', Math.Max(0, inner.Length - old.Length)), inner.PadRight(Math.Max(old.Length, inner.Length)));

        PdfSignatureReport report = Report(patched);

        Assert.True(report.GapIsOwnContents);
        Assert.Contains(report.Problems, p => p.Contains("only the hex digits", StringComparison.Ordinal));
        Assert.False(report.IntactAndUnchangedSinceSigning);
    }

    [Fact]
    public void Bytes_other_than_zeros_after_the_signature_are_refused()
    {
        byte[] file = Signed();
        int[] range = ByteRange(file);
        Encoding.ASCII.GetBytes("4142").CopyTo(file, range[2] - 5); // the last padding bytes, still in the unsigned gap

        PdfSignatureReport report = Report(file);

        Assert.True(report.GapIsOwnContents);
        Assert.Contains(report.Problems, p => p.Contains("zero padding", StringComparison.Ordinal));
        Assert.False(report.SignatureVerifies);
    }

    [Fact]
    public void An_update_after_signing_leaves_the_signature_covering_only_its_revision() // incremental saving attack
    {
        byte[] file = Signed();
        byte[] attacked = Update(file, [(ContentObject(file), Evil)]);

        PdfSignatureReport report = Report(attacked);

        Assert.True(report.DigestMatches && report.SignatureVerifies && report.GapIsOwnContents);
        Assert.Equal(PdfSignatureCoverage.WholeRevision, report.Coverage);
        Assert.Equal(1, report.RevisionsAfter);
        Assert.False(report.IntactAndUnchangedSinceSigning);
        Assert.Contains("9999", PdfDocument.Open(attacked).Pages[0].ExtractText(), StringComparison.Ordinal); // what a viewer shows
    }

    [Fact]
    public void Objects_appended_without_a_cross_reference_section_are_data_after_the_end() // incremental saving attack, variants 2 and 3
    {
        byte[] file = Signed();
        byte[] attacked = [.. file, .. Encoding.Latin1.GetBytes($"{ContentObject(file)} 0 obj\n{Evil}\nendobj\n")];

        PdfSignatureReport report = Report(attacked);

        Assert.Equal(PdfSignatureCoverage.Unclear, report.Coverage);
        Assert.Contains(report.Problems, p => p.Contains("after the last \"%%EOF\"", StringComparison.Ordinal));
    }

    [Fact]
    public void An_EOF_inside_the_updates_trailer_ends_no_revision() // iText DEVSIX-10338
    {
        byte[] file = Signed();
        byte[] attacked = Update(file, [(ContentObject(file), Evil)], " /Note (\n%%EOF\n)");

        PdfSignatureReport report = Report(attacked);

        Assert.Equal(2, report.Revisions);
        Assert.Equal(1, report.RevisionsAfter);
        Assert.Equal(PdfSignatureCoverage.WholeRevision, report.Coverage);
    }

    [Fact]
    public void A_linearization_marker_in_an_update_merges_nothing() // iText DEVSIX-10280
    {
        byte[] file = Signed();
        byte[] attacked = Update(file, [(ContentObject(file), Evil), (900, "<< /Linearized 1 >>")]);

        PdfSignatureReport report = Report(attacked);

        Assert.Equal(2, report.Revisions);
        Assert.Equal(1, report.RevisionsAfter);
    }

    [Fact]
    public void An_update_listing_an_object_twice_is_a_structure_problem() // pyHanko GHSA-2gpw
    {
        byte[] file = Signed();
        int content = ContentObject(file);
        byte[] attacked = Update(file, [(content, Evil), (content, "<< /Length 0 >>\nstream\n\nendstream")], entries: [(content, 0), (content, 1)]);

        PdfSignatureReport report = Report(attacked);

        Assert.Equal(PdfSignatureCoverage.Unclear, report.Coverage);
        Assert.Contains(report.Problems, p => p.Contains("more than once", StringComparison.Ordinal));
    }

    [Fact]
    public void A_second_field_with_the_signatures_dictionary_is_flagged() // pyHanko GHSA-pgw3
    {
        byte[] file = Signed();
        PdfDocument document = PdfDocument.Open(file);
        var signature = (PdfReference)document.Form["Signature1"]!.Dictionary["V"]!;
        var copy = new PdfDictionary
        {
            ["FT"] = new PdfName("Sig"),
            ["T"] = PdfString.FromText("Copy"),
            ["V"] = signature,
            ["Type"] = new PdfName("Annot"),
            ["Subtype"] = new PdfName("Widget"),
            ["Rect"] = PdfArray.FromNumbers(0, 0, 0, 0),
        };
        ((PdfArray)document.Objects.Resolve<PdfArray>(document.Form.Dictionary!["Fields"])!).Add(document.Objects.Add(copy));
        using var stream = new MemoryStream();
        document.SaveIncremental(stream);

        IReadOnlyList<PdfSignatureReport> reports = PdfDocument.Open(stream.ToArray()).VerifySignatures();

        Assert.Equal(2, reports.Count);
        Assert.All(reports, r => Assert.Contains(r.Problems, p => p.Contains("same signature dictionary", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_redefined_signature_dictionary_is_not_the_signed_one()
    {
        byte[] file = Signed();
        PdfDocument document = PdfDocument.Open(file);
        var signature = (PdfReference)document.Form["Signature1"]!.Dictionary["V"]!;
        var dictionary = document.Objects.Resolve<PdfDictionary>(signature)!;
        dictionary["Reason"] = PdfString.FromText("Changed later");
        using var stream = new MemoryStream();
        document.SaveIncremental(stream);

        PdfSignatureReport report = Report(stream.ToArray());

        Assert.False(report.GapIsOwnContents);
        Assert.Contains(report.Problems, p => p.Contains("redefined", StringComparison.Ordinal));
    }

    [Fact]
    public void A_timestamp_over_something_else_is_not_verified_and_the_time_is_now()
    {
        // A B-B signature with room to spare; then a timestamp of another hash added as an unsigned attribute,
        // which the signature value doesn't cover.
        byte[] file = Signed(options: new PdfSignatureOptions { SignatureSize = 16384 });
        int[] range = ByteRange(file);
        string hex = Encoding.ASCII.GetString(file, range[1] + 1, range[2] - range[1] - 2);
        byte[] contents = Convert.FromHexString(hex);
        System.Formats.Asn1.AsnDecoder.ReadEncodedValue(contents, System.Formats.Asn1.AsnEncodingRules.BER, out _, out _, out int length);
        var cms = new SignedCms();
        cms.Decode(contents.AsSpan(0, length));
        cms.SignerInfos[0].AddUnsignedAttribute(new AsnEncodedData(new Oid("1.2.840.113549.1.9.16.2.14"), Authority.Token(SHA256.HashData("other"u8), HashAlgorithmName.SHA256, null)));
        Encoding.ASCII.GetBytes(Convert.ToHexString(cms.Encode()).PadRight(hex.Length, '0')).CopyTo(file, range[1] + 1);

        PdfSignatureReport report = Report(file);

        Assert.True(report.SignatureVerifies && report.DigestMatches);
        Assert.False(report.Timestamp!.Verified);
        Assert.Equal(PdfValidationTimeSource.Now, report.Chain!.TimeSource);
        Assert.Contains(report.Problems, p => p.Contains("timestamp", StringComparison.Ordinal));
    }

    [Fact]
    public void Revocation_data_in_the_document_security_store_is_counted_not_checked()
    {
        byte[] file = Signed();
        var catalog = (PdfReference)new ObjectResolver(file).Trailer["Root"]!;
        PdfDocument document = PdfDocument.Open(file);
        string catalogBody = document.Catalog.ToString().TrimEnd('>', ' ') + " /DSS 901 0 R >>";
        byte[] updated = Update(file, [(catalog.ObjectNumber, catalogBody), (901, "<< /CRLs [902 0 R] /OCSPs [] >>"), (902, "<< /Length 0 >>\nstream\n\nendstream")]);

        PdfSignatureReport report = Report(updated);

        Assert.Equal((1, 0), (report.EmbeddedCrls, report.EmbeddedOcspResponses));
        Assert.False(report.RevocationChecked);
    }

    [Fact]
    public void Revisions_split_PdfOmnibuss_own_updates_and_report_trailing_data()
    {
        byte[] once = Signed(), twice = Signed(PdfDocument.Open(once), new PdfSignatureOptions { FieldName = "Second" });

        Revisions revisions = Revisions.Read(twice);

        Assert.True(revisions.Complete, string.Join("; ", revisions.Problems));
        Assert.Equal(2, revisions.All.Count);
        Assert.Equal(once.Length, revisions.All[0].EndOfLine);
        Assert.Equal(twice.Length, revisions.All[1].EndOfLine);
        Assert.False(Revisions.Read((byte[])[.. twice, .. "junk"u8]).Complete);
        Assert.True(Revisions.Read((byte[])[.. twice, .. "\r\n  \n"u8]).Complete);
    }

    // Where the newest cross-reference section starts.
    private static int NewestSection(byte[] file)
    {
        string text = Encoding.Latin1.GetString(file);
        return int.Parse(text[(text.LastIndexOf("startxref", StringComparison.Ordinal) + 9)..].Trim().Split('\n')[0].Trim(), CultureInfo.InvariantCulture);
    }

    // What Microsoft Word writes: an update of an empty table whose hybrid /XRefStm is a stream in the original.
    private static byte[] WordStyleUpdate(byte[] file)
    {
        int stream = NewestSection(file);
        var resolver = new ObjectResolver(file);
        string update = $"xref\n0 0\ntrailer\n<< /Size {resolver.Trailer["Size"]} /Root {resolver.Trailer["Root"]} /Prev {stream} /XRefStm {stream} >>\nstartxref\n{file.Length}\n%%EOF\n";
        return [.. file, .. Encoding.Latin1.GetBytes(update)];
    }

    [Fact]
    public void An_update_whose_hybrid_stream_is_in_the_original_splits_as_Words_files_do()
    {
        var document = new PdfDocument { CompressStructure = true };
        document.AddPage();
        using var stream = new MemoryStream();
        document.Save(stream);
        byte[] original = stream.ToArray(), file = WordStyleUpdate(original);

        Revisions revisions = Revisions.Read(file);

        Assert.True(revisions.Complete, string.Join("; ", revisions.Problems));
        Assert.Equal(2, revisions.All.Count);
        Assert.Empty(revisions.All[0].Earlier);
        Assert.Equal([NewestSection(original)], revisions.All[1].Earlier);
        Assert.Single(PdfDocument.Open(file).Pages);
    }

    [Fact]
    public void An_update_after_signing_that_brings_in_entries_from_the_signed_bytes_is_flagged() // Hide-and-Replace
    {
        PdfDocument document = Document();
        document.CompressStructure = true;
        byte[] file = Signed(document);
        byte[] attacked = Update(file, [(ContentObject(file), Evil)], $" /XRefStm {NewestSection(file)}");

        PdfSignatureReport report = Report(attacked);

        Assert.Equal(PdfSignatureCoverage.WholeRevision, report.Coverage); // the structure is sound
        Assert.Contains(report.Problems, p => p.Contains("shadow attack", StringComparison.Ordinal));
        Assert.DoesNotContain(Report(Update(file, [(ContentObject(file), Evil)])).Problems, p => p.Contains("shadow attack", StringComparison.Ordinal));
    }

    [Fact]
    public void A_document_PdfOmnibus_made_has_no_signatures_to_check()
    {
        Assert.Empty(Document().VerifySignatures());
    }
}
