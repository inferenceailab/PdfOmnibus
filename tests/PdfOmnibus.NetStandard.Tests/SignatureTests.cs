using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using PdfOmnibus.Signatures;

namespace PdfOmnibus.NetStandard.Tests;

/// <summary>
/// Signatures by the netstandard2.0 build, which writes the CMS and reads RFC 3161 timestamps itself and checks the
/// chain without .NET's custom root trust: RSA and ECDSA, PAdES and PKCS #7, with and without a timestamp.
/// </summary>
public class SignatureTests
{
    private static readonly X509Certificate2 Rsa = Certificates.Make("CN=PdfOmnibus RSA Signer", ecdsa: false);
    private static readonly X509Certificate2 Ec = Certificates.Make("CN=PdfOmnibus EC Signer", ecdsa: true);
    private static readonly TestAuthority Authority = new();

    private static PdfDocument Document()
    {
        var document = new PdfDocument();
        document.AddPage().Content.BeginText().SetFont(Fonts.StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("Agreement").EndText();
        return document;
    }

    private static byte[] Signed(X509Certificate2 certificate, PdfSignatureOptions options)
    {
        using var stream = new MemoryStream();
        Document().Sign(stream, new CertificateSigner(certificate), options);
        return stream.ToArray();
    }

    private static PdfSignatureReport Verified(byte[] file, params X509Certificate2[] roots) =>
        PdfDocument.Open(file).VerifySignatures(new PdfSignatureVerificationOptions { TrustedRoots = [.. roots] }).Single();

    [Theory]
    [InlineData(false, PdfSignatureFormat.Pades, "SHA256", false)]
    [InlineData(false, PdfSignatureFormat.Pkcs7, "SHA384", false)]
    [InlineData(false, PdfSignatureFormat.Pades, "SHA512", true)]
    [InlineData(true, PdfSignatureFormat.Pades, "SHA256", false)]
    [InlineData(true, PdfSignatureFormat.Pades, "SHA384", true)]
    public void A_signature_made_here_verifies(bool ecdsa, PdfSignatureFormat format, string hash, bool timestamped)
    {
        X509Certificate2 certificate = ecdsa ? Ec : Rsa;
        var options = new PdfSignatureOptions { Format = format, HashAlgorithm = new HashAlgorithmName(hash), Timestamper = timestamped ? Authority : null };

        PdfSignatureReport report = Verified(Signed(certificate, options), certificate, Authority.Certificate);

        Assert.True(report.IntactAndUnchangedSinceSigning, report.ToString());
        Assert.True(report.Chain!.Trusted, string.Join("; ", report.Chain.Problems));
        Assert.Equal(certificate.Thumbprint, report.Signer!.Thumbprint);
        Assert.Equal(timestamped, report.Timestamp is { Verified: true });
    }

    [Fact]
    public void A_signer_outside_the_trusted_roots_isnt_trusted()
    {
        PdfSignatureReport report = Verified(Signed(Rsa, new PdfSignatureOptions()), Ec);

        Assert.True(report.SignatureVerifies);
        Assert.False(report.Chain!.Trusted);
    }

    [Fact]
    public void A_signed_file_changed_afterwards_fails()
    {
        byte[] file = Signed(Rsa, new PdfSignatureOptions());
        file[10]++; // in the header's comment of binary bytes, which the signature covers

        PdfSignatureReport report = Verified(file, Rsa);

        Assert.False(report.DigestMatches);
        Assert.False(report.IntactAndUnchangedSinceSigning);
    }

    [Fact]
    public void A_timestamp_of_another_hash_is_refused_when_signing()
    {
        var liar = new TestAuthority { Hash = new byte[32] };

        Assert.ThrowsAny<CryptographicException>(() => Signed(Rsa, new PdfSignatureOptions { Timestamper = liar }));
    }
}

internal static class Certificates
{
    public static X509Certificate2 Make(string subject, bool ecdsa, string? extendedUsage = null)
    {
        using AsymmetricAlgorithm key = ecdsa ? ECDsa.Create(ECCurve.NamedCurves.nistP256) : Rsa2048();
        CertificateRequest request = key is RSA rsa
            ? new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            : new CertificateRequest(subject, (ECDsa)key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, critical: true));
        if (extendedUsage is not null)
        {
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(extendedUsage) }, critical: true));
        }

        X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));

        // Through PKCS #12, so the key is in a key container: .NET Framework's SignedCms signs only with such a key.
#pragma warning disable SYSLIB0057 // X509CertificateLoader isn't in .NET Framework
        return new X509Certificate2(certificate.Export(X509ContentType.Pfx, "pdfomnibus"), "pdfomnibus", X509KeyStorageFlags.Exportable);
#pragma warning restore SYSLIB0057
    }

    private static RSA Rsa2048()
    {
        RSA rsa = RSA.Create();
        rsa.KeySize = 2048;
        return rsa;
    }
}

/// <summary>A timestamp authority in the test, as RFC 3161 has one sign: a TSTInfo, signed with the ESS signing-certificate-v2 attribute.</summary>
internal sealed class TestAuthority : ITimestamper
{
    private int _serial;

    public X509Certificate2 Certificate { get; } = Certificates.Make("CN=PdfLib Test TSA", ecdsa: false, "1.3.6.1.5.5.7.3.8");

    public byte[]? Hash { get; init; } // a hash to timestamp instead of the one asked for

    public byte[] GetToken(byte[] hash, HashAlgorithmName hashAlgorithm)
    {
        var tst = new AsnWriter(AsnEncodingRules.DER);
        using (tst.PushSequence())
        {
            tst.WriteInteger(1);
            tst.WriteObjectIdentifier("1.3.6.1.4.1.99999.1");
            using (tst.PushSequence())
            {
                using (tst.PushSequence())
                {
                    tst.WriteObjectIdentifier(hashAlgorithm.Name switch
                    {
                        "SHA256" => "2.16.840.1.101.3.4.2.1",
                        "SHA384" => "2.16.840.1.101.3.4.2.2",
                        _ => "2.16.840.1.101.3.4.2.3",
                    });
                }

                tst.WriteOctetString(Hash ?? hash);
            }

            tst.WriteInteger(++_serial);
            tst.WriteGeneralizedTime(DateTimeOffset.UtcNow, omitFractionalSeconds: true);
        }

        var cms = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), tst.Encode()));
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, Certificate) { IncludeOption = X509IncludeOption.EndCertOnly };
        signer.SignedAttributes.Add(new AsnEncodedData(new Oid("1.2.840.113549.1.9.16.2.47"), SigningCertificateV2()));
        cms.ComputeSignature(signer);
        return cms.Encode();
    }

    // SigningCertificateV2 { certs { ESSCertIDv2 { certHash: SHA-256 } } } (RFC 5035)
    private byte[] SigningCertificateV2()
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
        {
            using var sha = SHA256.Create();
            writer.WriteOctetString(sha.ComputeHash(Certificate.RawData));
        }

        return writer.Encode();
    }
}
