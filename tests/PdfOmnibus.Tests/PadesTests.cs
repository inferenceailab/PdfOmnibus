using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using PdfOmnibus.Objects;
using PdfOmnibus.Signatures;

namespace PdfOmnibus.Tests;

/// <summary>
/// PAdES baseline signatures (ETSI EN 319 142-1): B-B, with /SubFilter /ETSI.CAdES.detached and the ESS
/// signing-certificate-v2 attribute instead of a signing time; B-T, with an RFC 3161 timestamp of the signature
/// value. A test timestamp authority signs the tokens here; pyHanko validates the Sign sample's signatures as
/// PAdES in CI.
/// </summary>
public class PadesTests
{
    private static readonly X509Certificate2 Signer = Certificate("CN=PdfOmnibus PAdES Signer", X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, null);

    private static X509Certificate2 Certificate(string subject, X509KeyUsageFlags usage, string? extendedUsage)
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, critical: true));
        if (extendedUsage is not null)
        {
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(extendedUsage)], critical: true));
        }

        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    /// <summary>A timestamp authority in the test: it signs a TSTInfo for each hash, as RFC 3161 says.</summary>
    internal sealed class TestTimestampAuthority : ITimestamper
    {
        public X509Certificate2 Certificate { get; } = Certificate("CN=PdfLib Test TSA", X509KeyUsageFlags.DigitalSignature, "1.3.6.1.5.5.7.3.8"); // id-kp-timeStamping

        public int Calls { get; private set; }

        public byte[]? Hash { get; set; } // a hash to timestamp instead of the one asked for

        public byte[] GetToken(byte[] hash, HashAlgorithmName hashAlgorithm)
        {
            Calls++;
            return Token(Hash ?? hash, hashAlgorithm, nonce: null);
        }

        public byte[] Token(byte[] hash, HashAlgorithmName hashAlgorithm, ReadOnlyMemory<byte>? nonce)
        {
            byte[] serial = RandomNumberGenerator.GetBytes(8);
            serial[0] = (byte)((serial[0] & 0x7F) | 0x40); // positive, and no leading zero: DER integers are minimal
            var info = new Rfc3161TimestampTokenInfo(new Oid("1.3.6.1.4.1.99999.1"), Oid.FromFriendlyName(hashAlgorithm.Name!, OidGroup.HashAlgorithm),
                hash, serial, DateTimeOffset.UtcNow, nonce: nonce);
            var cms = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), info.Encode()));
            var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, Certificate) { IncludeOption = X509IncludeOption.EndCertOnly };
            signer.SignedAttributes.Add(CmsAttributes.SigningCertificateV2(Certificate));
            cms.ComputeSignature(signer);
            return cms.Encode();
        }
    }

    private static PdfDocument Document()
    {
        var document = new PdfDocument();
        document.AddPage().Content.BeginText().SetFont(Fonts.StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("Agreement").EndText();
        return document;
    }

    // The signature's CMS, checked against the bytes it covers.
    private static (SignedCms Cms, PdfDictionary Signature) Signature(PdfDocument document, ISigner signer, PdfSignatureOptions? options = null)
    {
        using var stream = new MemoryStream();
        document.Sign(stream, signer, options);
        byte[] file = stream.ToArray();
        PdfDocument opened = PdfDocument.Open(file, new PdfOpenOptions { Strict = true });
        var signature = opened.Objects.Resolve<PdfDictionary>(opened.Form["Signature1"]!.Dictionary["V"])!;
        int[] range = [.. ((PdfArray)signature["ByteRange"]!).Select(n => (int)((PdfInteger)n).Value)];
        byte[] contents = ((PdfString)signature["Contents"]!).Bytes.ToArray();
        AsnDecoder.ReadEncodedValue(contents, AsnEncodingRules.BER, out _, out _, out int length);
        var cms = new SignedCms(new ContentInfo([.. file.AsSpan(range[0], range[1]), .. file.AsSpan(range[2], range[3])]), detached: true);
        cms.Decode(contents.AsSpan(0, length));
        cms.CheckSignature(verifySignatureOnly: true);
        return (cms, signature);
    }

    private static IEnumerable<string> SignedAttributes(SignedCms cms) =>
        cms.SignerInfos[0].SignedAttributes.Cast<CryptographicAttributeObject>().Select(a => a.Oid.Value!);

    [Fact]
    public void PAdES_is_the_default_and_signs_the_certificates_hash_instead_of_a_time()
    {
        var (cms, signature) = Signature(Document(), new CertificateSigner(Signer));

        Assert.Equal("ETSI.CAdES.detached", ((PdfName)signature["SubFilter"]!).Value);
        Assert.True(signature.ContainsKey("M")); // the signing time, for PAdES
        Assert.Equal(
            ["1.2.840.113549.1.9.16.2.47", "1.2.840.113549.1.9.3", "1.2.840.113549.1.9.4"], // signing-certificate-v2, content type, message digest
            SignedAttributes(cms).Order());
        Assert.Empty(cms.SignerInfos[0].UnsignedAttributes); // B-B: no timestamp
    }

    [Fact]
    public void The_signing_certificate_attribute_holds_the_certificates_hash_issuer_and_serial()
    {
        var (cms, _) = Signature(Document(), new CertificateSigner(Signer));
        byte[] value = cms.SignerInfos[0].SignedAttributes.Cast<CryptographicAttributeObject>()
            .Single(a => a.Oid.Value == "1.2.840.113549.1.9.16.2.47").Values[0].RawData;

        var reader = new AsnReader(value, AsnEncodingRules.DER).ReadSequence().ReadSequence().ReadSequence(); // SigningCertificateV2, certs, ESSCertIDv2
        Assert.Equal(SHA256.HashData(Signer.RawData), reader.ReadOctetString()); // SHA-256, the default: no algorithm named
        AsnReader issuerSerial = reader.ReadSequence();
        AsnReader names = issuerSerial.ReadSequence();
        Assert.Equal(Signer.IssuerName.RawData, names.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 4, isConstructed: true)).ReadEncodedValue().ToArray());
        Assert.Equal(Signer.SerialNumberBytes.ToArray(), issuerSerial.ReadIntegerBytes().ToArray());
        Assert.False(reader.HasData);
    }

    [Fact]
    public void The_PKCS7_kind_signs_a_time_and_no_certificate_hash()
    {
        var (cms, signature) = Signature(Document(), new CertificateSigner(Signer), new PdfSignatureOptions { Format = PdfSignatureFormat.Pkcs7 });

        Assert.Equal("adbe.pkcs7.detached", ((PdfName)signature["SubFilter"]!).Value);
        Assert.Contains("1.2.840.113549.1.9.5", SignedAttributes(cms)); // signing time
        Assert.DoesNotContain("1.2.840.113549.1.9.16.2.47", SignedAttributes(cms));
    }

    [Fact]
    public void A_timestamp_authority_makes_it_B_T_with_a_token_over_the_signature()
    {
        var authority = new TestTimestampAuthority();
        var (cms, _) = Signature(Document(), new CertificateSigner(Signer), new PdfSignatureOptions { Timestamper = authority });
        SignerInfo info = cms.SignerInfos[0];

        CryptographicAttributeObject attribute = Assert.Single(info.UnsignedAttributes.Cast<CryptographicAttributeObject>());
        Assert.Equal("1.2.840.113549.1.9.16.2.14", attribute.Oid.Value); // signature-time-stamp-token
        Assert.True(Rfc3161TimestampToken.TryDecode(attribute.Values[0].RawData, out Rfc3161TimestampToken? token, out _));
        Assert.True(token.VerifySignatureForSignerInfo(info, out X509Certificate2? tsa));
        Assert.Equal(authority.Certificate.Thumbprint, tsa!.Thumbprint);
        Assert.InRange(token.TokenInfo.Timestamp, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.Equal(1, authority.Calls);
    }

    [Fact]
    public void A_token_that_does_not_timestamp_the_signature_is_refused()
    {
        var authority = new TestTimestampAuthority { Hash = SHA256.HashData("something else"u8) };

        Assert.Throws<CryptographicException>(() => Signature(Document(), new CertificateSigner(Signer), new PdfSignatureOptions { Timestamper = authority }));
    }

    /// <summary>A timestamp authority behind HTTP: it answers queries as RFC 3161, 3.4, says.</summary>
    private sealed class AuthorityHandler(TestTimestampAuthority authority, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? ContentType { get; private set; }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ContentType = request.Content!.Headers.ContentType?.MediaType;
            byte[] query = request.Content.ReadAsByteArrayAsync(cancellationToken).GetAwaiter().GetResult();
            Assert.True(Rfc3161TimestampRequest.TryDecode(query, out Rfc3161TimestampRequest? parsed, out _));
            byte[] token = authority.Token(parsed.GetMessageHash().ToArray(), HashAlgorithmName.SHA256, parsed.GetNonce());

            // TimeStampResp: a granted status (0), then the token.
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                using (writer.PushSequence())
                {
                    writer.WriteInteger(0);
                }

                writer.WriteEncodedValue(token);
            }

            return new HttpResponseMessage(status) { Content = new ByteArrayContent(writer.Encode()) };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Send(request, cancellationToken));
    }

    [Fact]
    public void An_HTTP_timestamp_authority_is_asked_with_a_query_and_its_answer_checked()
    {
        var handler = new AuthorityHandler(new TestTimestampAuthority());
        var timestamper = new HttpTimestamper(new Uri("http://tsa.test/"), new HttpClient(handler));

        var (cms, _) = Signature(Document(), new CertificateSigner(Signer), new PdfSignatureOptions { Timestamper = timestamper });

        Assert.Equal("application/timestamp-query", handler.ContentType);
        Assert.Single(cms.SignerInfos[0].UnsignedAttributes);
    }

    [Fact]
    public void An_HTTP_error_from_the_authority_fails_the_signing()
    {
        var timestamper = new HttpTimestamper(new Uri("http://tsa.test/"), new HttpClient(new AuthorityHandler(new TestTimestampAuthority(), HttpStatusCode.ServiceUnavailable)));

        Assert.Throws<HttpRequestException>(() => Signature(Document(), new CertificateSigner(Signer), new PdfSignatureOptions { Timestamper = timestamper }));
    }
}
