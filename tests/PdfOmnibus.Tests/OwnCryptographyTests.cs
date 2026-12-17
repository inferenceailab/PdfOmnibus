using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using PdfOmnibus.Signatures;

namespace PdfOmnibus.Tests;

/// <summary>
/// The CMS and RFC 3161 code the netstandard2.0 build uses where .NET Framework lacks .NET's, checked
/// here against .NET's own: CI runs .NET 10 only, so this is where it sees that code work.
/// </summary>
public class OwnCryptographyTests
{
    private static readonly byte[] Data = [.. Enumerable.Range(0, 1000).Select(i => (byte)(i * 7))];
    private static readonly DateTimeOffset Time = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static readonly X509Certificate2 Rsa = SelfSigned(RSA.Create(2048), "CN=PdfOmnibus RSA Signer");
    private static readonly X509Certificate2 Ec = SelfSigned(ECDsa.Create(ECCurve.NamedCurves.nistP256), "CN=PdfOmnibus EC Signer");

    private static X509Certificate2 SelfSigned(AsymmetricAlgorithm key, string subject)
    {
        using (key)
        {
            CertificateRequest request = key is RSA rsa
                ? new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                : new CertificateRequest(subject, (ECDsa)key, HashAlgorithmName.SHA256);
            return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        }
    }

    /// <summary>The test authority, giving the same token for the same hash: RSA signatures are deterministic, so two signings match to the byte.</summary>
    private sealed class RepeatingAuthority : ITimestamper
    {
        private readonly Dictionary<string, byte[]> _tokens = [];

        public PadesTests.TestTimestampAuthority Authority { get; } = new();

        public byte[] GetToken(byte[] hash, HashAlgorithmName hashAlgorithm)
        {
            string key = Convert.ToHexString(hash);
            if (!_tokens.TryGetValue(key, out byte[]? token))
            {
                _tokens[key] = token = Authority.GetToken(hash, hashAlgorithm);
            }

            return token;
        }
    }

    public static TheoryData<PdfSignatureFormat, string, bool> RsaCases() => new()
    {
        { PdfSignatureFormat.Pades, "SHA256", false },
        { PdfSignatureFormat.Pades, "SHA384", false },
        { PdfSignatureFormat.Pkcs7, "SHA256", false },
        { PdfSignatureFormat.Pades, "SHA512", true },
    };

    [Theory]
    [MemberData(nameof(RsaCases))]
    public void An_RSA_CMS_written_by_PdfOmnibus_is_the_one_SignedCms_writes(PdfSignatureFormat format, string hash, bool timestamped)
    {
        var options = new PdfSignatureOptions
        {
            Format = format,
            HashAlgorithm = new HashAlgorithmName(hash),
            Timestamper = timestamped ? new RepeatingAuthority() : null,
        };
        var signer = new CertificateSigner(Rsa);

        Assert.Equal(DocumentSigner.Cms(Data, signer, options, Time), CmsWriter.Sign(Data, signer, options, Time));
    }

    [Fact]
    public void An_ECDSA_CMS_written_by_PdfOmnibus_checks_out_with_SignedCms()
    {
        var authority = new PadesTests.TestTimestampAuthority();
        var options = new PdfSignatureOptions { Timestamper = authority };
        byte[] own = CmsWriter.Sign(Data, new CertificateSigner(Ec), options, Time);
        byte[] net = DocumentSigner.Cms(Data, new CertificateSigner(Ec), options, Time);

        SignerInfo ours = Decoded(own).SignerInfos[0];
        SignerInfo theirs = Decoded(net).SignerInfos[0];
        Assert.Equal(theirs.SignatureAlgorithm.Value, ours.SignatureAlgorithm.Value);
        Assert.Equal(theirs.DigestAlgorithm.Value, ours.DigestAlgorithm.Value);
        Assert.Equal(Oids(theirs.SignedAttributes), Oids(ours.SignedAttributes));
        Assert.Equal(Oids(theirs.UnsignedAttributes), Oids(ours.UnsignedAttributes));
        Assert.True(Rfc3161TimestampToken.TryDecode(ours.UnsignedAttributes[0].Values[0].RawData, out Rfc3161TimestampToken? token, out _));
        Assert.True(token.VerifySignatureForSignerInfo(ours, out _));
    }

    [Fact]
    public void The_CMS_reader_gives_the_signature_SignedCms_gives()
    {
        foreach (X509Certificate2 certificate in new[] { Rsa, Ec })
        {
            byte[] der = DocumentSigner.Cms(Data, new CertificateSigner(certificate), new PdfSignatureOptions(), Time);
            SignerInfo info = Decoded(der).SignerInfos[0];

            var structure = CmsStructure.Read(der);

            Assert.Equal(info.GetSignature(), structure.Signature);
            Assert.Equal(info.SignatureAlgorithm.Value, structure.SignatureAlgorithm);
            Assert.False(structure.HasContent);
        }
    }

    [Fact]
    public void A_signer_whose_signature_doesnt_verify_is_refused()
    {
        var wrong = new WrongKeySigner(Rsa);

        Assert.Throws<CryptographicException>(() => CmsWriter.Sign(Data, wrong, new PdfSignatureOptions(), Time));
    }

    private sealed class WrongKeySigner(X509Certificate2 certificate) : ISigner
    {
        public X509Certificate2 Certificate => certificate;

        public IReadOnlyList<X509Certificate2> Chain => [];

        public byte[] Sign(byte[] hash, HashAlgorithmName hashAlgorithm)
        {
            using RSA other = RSA.Create(2048);
            return other.SignHash(hash, hashAlgorithm, RSASignaturePadding.Pkcs1);
        }
    }

    [Fact]
    public void ECDSA_signatures_convert_between_P1363_and_DER()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        for (int i = 0; i < 20; i++) // some r and s start with zeros or with the high bit set
        {
            byte[] p1363 = key.SignData(Data, HashAlgorithmName.SHA384);

            byte[] der = EcdsaSignature.ToDer(p1363);

            Assert.True(key.VerifyData(Data, der, HashAlgorithmName.SHA384, DSASignatureFormat.Rfc3279DerSequence));
            Assert.Equal(p1363, EcdsaSignature.ToP1363(der, key.KeySize));
        }
    }

    [Fact]
    public void A_timestamp_query_is_encoded_as_NET_encodes_it()
    {
        byte[] hash = SHA256.HashData(Data);
        byte[] nonce = [0x1F, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88];

        Assert.Equal(
            Rfc3161TimestampRequest.CreateFromHash(hash, HashAlgorithmName.SHA256, nonce: nonce, requestSignerCertificates: true).Encode(),
            Rfc3161Request.CreateFromHash(hash, HashAlgorithmName.SHA256, nonce: nonce, requestSignerCertificates: true).Encode());
        Assert.Equal(
            Rfc3161TimestampRequest.CreateFromHash(hash, HashAlgorithmName.SHA256).Encode(),
            Rfc3161Request.CreateFromHash(hash, HashAlgorithmName.SHA256).Encode());
    }

    [Fact]
    public void A_timestamp_token_reads_and_verifies_as_NETs_does()
    {
        var authority = new PadesTests.TestTimestampAuthority();
        byte[] nonce = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08];
        byte[] encoded = authority.Token(SHA256.HashData(Data), HashAlgorithmName.SHA256, nonce);

        Assert.True(Rfc3161TimestampToken.TryDecode(encoded, out Rfc3161TimestampToken? theirs, out int theirLength));
        Assert.True(Rfc3161Token.TryDecode(encoded, out Rfc3161Token? ours, out int ourLength));
        Assert.Equal(theirLength, ourLength);
        Assert.Equal(theirs.TokenInfo.Timestamp, ours.TokenInfo.Timestamp);
        Assert.Equal(theirs.TokenInfo.GetSerialNumber().ToArray(), ours.TokenInfo.SerialNumber);
        Assert.Equal(theirs.TokenInfo.GetMessageHash().ToArray(), ours.TokenInfo.GetMessageHash().ToArray());
        Assert.Equal(theirs.TokenInfo.HashAlgorithmId.Value, ours.TokenInfo.HashAlgorithmId.Value);
        Assert.Equal(theirs.TokenInfo.PolicyId.Value, ours.TokenInfo.PolicyId.Value);
        Assert.Equal(theirs.TokenInfo.GetNonce()!.Value.ToArray(), ours.TokenInfo.GetNonce()!.Value.ToArray());

        foreach (byte[] data in new[] { Data, [.. Data, 0] })
        {
            Assert.Equal(theirs.VerifySignatureForData(data, out X509Certificate2? their), ours.VerifySignatureForData(data, out X509Certificate2? our));
            Assert.Equal(their?.Thumbprint, our?.Thumbprint);
        }
    }

    [Fact]
    public void A_token_whose_authority_isnt_for_timestamping_fails_as_with_NET()
    {
        var authority = new LaxAuthority();
        byte[] encoded = authority.Token(SHA256.HashData(Data));

        Assert.False(Rfc3161TimestampToken.TryDecode(encoded, out _, out _));
        Assert.False(Rfc3161Token.TryDecode(encoded, out _, out _));
    }

    /// <summary>An authority whose certificate has no timeStamping key usage, which RFC 3161 (2.3) requires.</summary>
    private sealed class LaxAuthority
    {
        private readonly X509Certificate2 _certificate = SelfSigned(RSA.Create(2048), "CN=PdfOmnibus Lax TSA");

        public byte[] Token(byte[] hash)
        {
            var info = new Rfc3161TimestampTokenInfo(new Oid("1.3.6.1.4.1.99999.1"), new Oid("2.16.840.1.101.3.4.2.1"), hash, new byte[] { 0x42 }, DateTimeOffset.UtcNow);
            var cms = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), info.Encode()));
            var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, _certificate) { IncludeOption = X509IncludeOption.EndCertOnly };
            signer.SignedAttributes.Add(CmsAttributes.SigningCertificateV2(_certificate));
            cms.ComputeSignature(signer);
            return cms.Encode();
        }
    }

    [Fact]
    public void A_timestamp_response_is_processed_as_NET_processes_it()
    {
        var authority = new PadesTests.TestTimestampAuthority();
        byte[] hash = SHA256.HashData(Data);
        byte[] nonce = [0x11, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08];
        var theirs = Rfc3161TimestampRequest.CreateFromHash(hash, HashAlgorithmName.SHA256, nonce: nonce, requestSignerCertificates: true);
        var ours = Rfc3161Request.CreateFromHash(hash, HashAlgorithmName.SHA256, nonce: nonce, requestSignerCertificates: true);

        byte[] granted = Response(0, authority.Token(hash, HashAlgorithmName.SHA256, nonce));
        Assert.Equal(theirs.ProcessResponse(granted, out int theirLength).AsSignedCms().Encode(), ours.ProcessResponse(granted, out int ourLength).AsSignedCms().Encode());
        Assert.Equal(theirLength, ourLength);

        byte[] otherNonce = Response(0, authority.Token(hash, HashAlgorithmName.SHA256, new byte[] { 0x12, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 }));
        byte[] otherHash = Response(0, authority.Token(SHA256.HashData(hash), HashAlgorithmName.SHA256, nonce));
        byte[] refused = Response(2, null);
        foreach (byte[] response in new[] { otherNonce, otherHash, refused })
        {
            Assert.ThrowsAny<CryptographicException>(() => theirs.ProcessResponse(response, out _));
            Assert.ThrowsAny<CryptographicException>(() => ours.ProcessResponse(response, out _));
        }
    }

    // A TimeStampResp (RFC 3161, 2.4.2): the status, and the token when granted.
    private static byte[] Response(int status, byte[]? token)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteInteger(status);
            }

            if (token is not null)
            {
                writer.WriteEncodedValue(token);
            }
        }

        return writer.Encode();
    }

    private static SignedCms Decoded(byte[] der)
    {
        var cms = new SignedCms(new ContentInfo(Data), detached: true);
        cms.Decode(der);
        cms.CheckSignature(verifySignatureOnly: true);
        return cms;
    }

    private static string[] Oids(CryptographicAttributeObjectCollection attributes) =>
        [.. attributes.Cast<CryptographicAttributeObject>().Select(a => a.Oid.Value!).Order(StringComparer.Ordinal)];
}
