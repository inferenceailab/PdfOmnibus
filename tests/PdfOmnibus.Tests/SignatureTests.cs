using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PdfOmnibus.Forms;
using PdfOmnibus.Objects;
using PdfOmnibus.Security;
using PdfOmnibus.Signatures;

namespace PdfOmnibus.Tests;

/// <summary>
/// Signing (ISO 32000-1, 12.8): the signature field and dictionary, /ByteRange covering every byte but /Contents,
/// a detached CMS signature that checks against those bytes, signers that keep their key elsewhere, and updates
/// that keep earlier signatures valid. poppler's pdfsig and pyHanko check the Sign sample's files in CI.
/// </summary>
public class SignatureTests
{
    private static readonly X509Certificate2 Rsa = SelfSigned(RSA.Create(2048), "CN=PdfLib Test Signer, O=PdfOmnibus");
    private static readonly X509Certificate2 Ec = SelfSigned(ECDsa.Create(ECCurve.NamedCurves.nistP256), "CN=PdfOmnibus EC Signer");

    private static X509Certificate2 SelfSigned(AsymmetricAlgorithm key, string subject)
    {
        CertificateRequest request = key switch
        {
            RSA rsa => new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
            ECDsa ecdsa => new CertificateRequest(subject, ecdsa, HashAlgorithmName.SHA256),
            _ => throw new ArgumentException("RSA or ECDSA", nameof(key)),
        };
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, critical: true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    private static PdfDocument Document(string text = "Contract")
    {
        var document = new PdfDocument();
        document.AddPage().Content.BeginText().SetFont(Fonts.StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText(text).EndText();
        return document;
    }

    private static byte[] Saved(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    private static byte[] Signed(PdfDocument document, ISigner signer, PdfSignatureOptions? options = null)
    {
        using var stream = new MemoryStream();
        document.Sign(stream, signer, options);
        return stream.ToArray();
    }

    /// <summary>A signature as a reader checks it: what it covers, and whether the CMS signature matches those bytes.</summary>
    private sealed record Checked(int[] ByteRange, SignedCms Cms, PdfDictionary Dictionary, bool CoversWholeFile);

    private static List<Checked> Verify(byte[] file, string? password = null)
    {
        PdfDocument document = PdfDocument.Open(file, new PdfOpenOptions { Password = password, Strict = true });
        var results = new List<Checked>();
        foreach (PdfSignatureField field in document.Form.Fields.OfType<PdfSignatureField>().Where(f => f.IsSigned))
        {
            var signature = document.Objects.Resolve<PdfDictionary>(field.Dictionary["V"])!;
            int[] range = [.. ((PdfArray)signature["ByteRange"]!).Select(n => (int)((PdfInteger)n).Value)];
            Assert.Equal(0, range[0]);
            Assert.Equal((byte)'<', file[range[1]]);
            Assert.Equal((byte)'>', file[range[2] - 1]);

            byte[] contents = ((PdfString)signature["Contents"]!).Bytes.ToArray();
            AsnDecoder.ReadEncodedValue(contents, AsnEncodingRules.BER, out _, out _, out int length); // the rest is padding
            byte[] signed = [.. file.AsSpan(range[0], range[1]), .. file.AsSpan(range[2], range[3])];
            var cms = new SignedCms(new ContentInfo(signed), detached: true);
            cms.Decode(contents.AsSpan(0, length));
            cms.CheckSignature(verifySignatureOnly: true); // throws when the bytes or the signature don't match
            results.Add(new Checked(range, cms, signature, range[2] + range[3] == file.Length));
        }

        return results;
    }

    [Fact]
    public void A_new_document_is_signed_over_every_byte_but_the_signature()
    {
        byte[] file = Signed(Document(), new CertificateSigner(Rsa), new PdfSignatureOptions { Reason = "Approved", Location = "Brussels", Format = PdfSignatureFormat.Pkcs7 });

        Checked signature = Assert.Single(Verify(file));
        Assert.True(signature.CoversWholeFile);
        Assert.Equal(Rsa.Thumbprint, signature.Cms.SignerInfos[0].Certificate!.Thumbprint);
        Assert.Equal("2.16.840.1.101.3.4.2.1", signature.Cms.SignerInfos[0].DigestAlgorithm.Value); // SHA-256
        Assert.Equal("adbe.pkcs7.detached", ((PdfName)signature.Dictionary["SubFilter"]!).Value);
        Assert.Equal("Approved", ((PdfString)signature.Dictionary["Reason"]!).ToText());
        Assert.Equal("PdfLib Test Signer", ((PdfString)signature.Dictionary["Name"]!).ToText());
        Assert.Contains(signature.Cms.SignerInfos[0].SignedAttributes.Cast<CryptographicAttributeObject>(), a => a.Oid.Value == "1.2.840.113549.1.9.5"); // signing time
    }

    [Fact]
    public void Changing_a_signed_byte_breaks_the_signature()
    {
        PdfDocument document = Document();
        document.CompressContent = false; // so the page's text is in the file as it is
        byte[] file = Signed(document, new CertificateSigner(Rsa));
        int at = Encoding.Latin1.GetString(file).IndexOf("(Contract)", StringComparison.Ordinal);
        Assert.True(at > 0);
        file[at + 1] = (byte)'K';

        Assert.ThrowsAny<CryptographicException>(() => Verify(file));
    }

    [Fact]
    public void ECDSA_keys_sign_too()
    {
        Checked signature = Assert.Single(Verify(Signed(Document(), new CertificateSigner(Ec))));

        Assert.Equal(Ec.Thumbprint, signature.Cms.SignerInfos[0].Certificate!.Thumbprint);
    }

    // A signer whose key PdfOmnibus never sees, as a hardware module or a remote service would be.
    private sealed class RemoteSigner(X509Certificate2 certificate) : ISigner
    {
        public int Calls { get; private set; }

        public X509Certificate2 Certificate { get; } = X509CertificateLoader.LoadCertificate(certificate.RawData); // the public part only

        public IReadOnlyList<X509Certificate2> Chain => [];

        public byte[] Sign(byte[] hash, HashAlgorithmName hashAlgorithm)
        {
            Calls++;
            using RSA key = certificate.GetRSAPrivateKey()!;
            return key.SignHash(hash, hashAlgorithm, RSASignaturePadding.Pkcs1);
        }
    }

    [Fact]
    public void A_signer_that_keeps_its_key_elsewhere_is_asked_once()
    {
        var signer = new RemoteSigner(Rsa);
        Assert.False(signer.Certificate.HasPrivateKey);

        Assert.Single(Verify(Signed(Document(), signer)));
        Assert.Equal(1, signer.Calls);
    }

    private sealed class WrongKeySigner : ISigner
    {
        public X509Certificate2 Certificate => Rsa;

        public IReadOnlyList<X509Certificate2> Chain => [];

        public byte[] Sign(byte[] hash, HashAlgorithmName hashAlgorithm)
        {
            using RSA other = RSA.Create(2048);
            return other.SignHash(hash, hashAlgorithm, RSASignaturePadding.Pkcs1);
        }
    }

    [Fact]
    public void A_signature_made_with_another_key_than_the_certificates_is_refused()
    {
        Assert.ThrowsAny<CryptographicException>(() => Signed(Document(), new WrongKeySigner()));
    }

    [Fact]
    public void An_opened_document_is_signed_in_an_update_and_a_second_signature_keeps_the_first()
    {
        byte[] original = Saved(Document());
        byte[] once = Signed(PdfDocument.Open(original), new CertificateSigner(Rsa));
        byte[] twice = Signed(PdfDocument.Open(once), new CertificateSigner(Ec), new PdfSignatureOptions { FieldName = "Second" });

        Assert.Equal(original, once[..original.Length]);
        Assert.Equal(once, twice[..once.Length]);
        List<Checked> signatures = Verify(twice);
        Assert.Equal(2, signatures.Count);
        Assert.Equal(once.Length, signatures.Single(s => s.Cms.SignerInfos[0].Certificate!.Thumbprint == Rsa.Thumbprint).ByteRange is var r ? r[2] + r[3] : 0);
        Assert.True(signatures.Single(s => s.Cms.SignerInfos[0].Certificate!.Thumbprint == Ec.Thumbprint).CoversWholeFile);
    }

    [Fact]
    public void A_visible_signature_shows_who_signed_and_when()
    {
        PdfDocument document = Document();
        byte[] file = Signed(document, new CertificateSigner(Rsa), new PdfSignatureOptions
        {
            Page = document.Pages[0],
            X = 72,
            Y = 100,
            Width = 220,
            Height = 50,
            Reason = "Approved",
            SigningTime = new DateTimeOffset(2026, 11, 30, 14, 5, 0, TimeSpan.FromHours(1)),
        });
        PdfDocument opened = PdfDocument.Open(file);
        PdfField field = opened.Form["Signature1"]!;

        Assert.Equal([72, 100, 292, 150], ((PdfArray)field.Dictionary["Rect"]!).Select(n => ((PdfNumber)n).ToDouble()));
        var appearance = (PdfStream)opened.Objects.Resolve((PdfReference)((PdfDictionary)field.Dictionary["AP"]!)["N"]!);
        string drawn = Encoding.Latin1.GetString(appearance.GetDecodedData());
        Assert.Contains(Convert.ToHexString(Encoding.Latin1.GetBytes("Digitally signed by PdfLib Test Signer")), drawn, StringComparison.Ordinal);
        Assert.Contains(Convert.ToHexString(Encoding.Latin1.GetBytes("Date: 2026-11-30 14:05:00 +01:00")), drawn, StringComparison.Ordinal);
        Assert.Contains(Convert.ToHexString(Encoding.Latin1.GetBytes("Reason: Approved")), drawn, StringComparison.Ordinal);
        Assert.Equal("D:20261130140500+01'00'", ((PdfString)opened.Objects.Resolve<PdfDictionary>(field.Dictionary["V"])!["M"]!).ToText());
    }

    [Fact]
    public void An_invisible_signature_has_no_area_and_the_form_says_it_is_signed()
    {
        PdfDocument opened = PdfDocument.Open(Signed(Document(), new CertificateSigner(Rsa)));
        PdfField field = opened.Form["Signature1"]!;

        Assert.True(Assert.IsType<PdfSignatureField>(field).IsSigned);
        Assert.Equal([0, 0, 0, 0], ((PdfArray)field.Dictionary["Rect"]!).Select(n => ((PdfNumber)n).ToDouble()));
        Assert.Equal(132, ((PdfInteger)field.Dictionary["F"]!).Value); // printed, locked
        Assert.Equal(3, ((PdfInteger)opened.Form.Dictionary!["SigFlags"]!).Value);
        Assert.Contains(((PdfArray)opened.Objects.Resolve<PdfArray>(opened.Pages[0].Dictionary["Annots"])!), a => opened.Objects.Resolve<PdfDictionary>(a) == field.Dictionary);
    }

    [Fact]
    public void An_empty_signature_field_of_the_form_is_used_and_a_signed_one_refused()
    {
        PdfDocument document = Document();
        document.Form.AddTextField("name", document.Pages[0], 72, 600, 100, 20);
        byte[] once = Signed(document, new CertificateSigner(Rsa), new PdfSignatureOptions { FieldName = "approval" });

        Assert.Throws<ArgumentException>(() => Signed(PdfDocument.Open(once), new CertificateSigner(Rsa), new PdfSignatureOptions { FieldName = "approval" }));
        Assert.Throws<ArgumentException>(() => Signed(PdfDocument.Open(once), new CertificateSigner(Rsa), new PdfSignatureOptions { FieldName = "name" }));
        Assert.Single(PdfDocument.Open(once).Form.Fields.OfType<PdfSignatureField>());
    }

    [Fact]
    public void A_compressed_or_encrypted_file_is_signed_too()
    {
        PdfDocument compressed = Document();
        compressed.CompressStructure = true;
        Assert.True(Assert.Single(Verify(Signed(compressed, new CertificateSigner(Rsa)))).CoversWholeFile);

        PdfDocument encrypted = Document();
        encrypted.Encryption = new PdfEncryption("user", "owner");
        Assert.True(Assert.Single(Verify(Signed(encrypted, new CertificateSigner(Rsa)), "user")).CoversWholeFile);
    }

    [Fact]
    public void A_signature_too_large_for_its_room_is_refused_with_the_size_it_needs()
    {
        var e = Assert.Throws<InvalidOperationException>(() => Signed(Document(), new CertificateSigner(Rsa), new PdfSignatureOptions { SignatureSize = 200 }));

        Assert.Contains("SignatureSize", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_signed_document_is_not_saved_again()
    {
        PdfDocument document = Document();
        Signed(document, new CertificateSigner(Rsa));

        Assert.Throws<InvalidOperationException>(() => Saved(document));
        Assert.Throws<InvalidOperationException>(() => Signed(document, new CertificateSigner(Rsa)));
    }

    [Fact]
    public void A_certificate_without_its_private_key_is_not_a_signer()
    {
        Assert.Throws<ArgumentException>(() => new CertificateSigner(X509CertificateLoader.LoadCertificate(Rsa.RawData)));
    }
}
