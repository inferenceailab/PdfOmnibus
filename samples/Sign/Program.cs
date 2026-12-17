// Signs a document twice, as two people would: PAdES signatures, each in an incremental update, so the first
// stays valid.
//
//     dotnet run --project samples/Sign
//
// The certificates are made on the spot: a test root, two signers it issues (one with an RSA key, one with an ECDSA
// key) and a timestamp authority. Real signing uses a certificate from a certificate authority, in a .pfx file, a
// smart card or a signing service (any of them through ISigner), and a real timestamp authority (HttpTimestamper).
// Writes:
//   contract.pdf              the document, with its two signature fields, unsigned
//   contract-signed.pdf       certified by Ada Lovelace, visibly, on the page: PAdES B-T, timestamped; it may
//                             still be filled in and signed
//   contract-signed-twice.pdf signed again by Charles Babbage, in an update: PAdES B-B
//   *.trust.pem               the test root, for tools/validate/validate.py to trust when it checks the signatures
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using PdfOmnibus;
using PdfOmnibus.Fonts;
using PdfOmnibus.Signatures;

// 1. The certificates: a root, and two signers it issues.
using RSA rootKey = RSA.Create(3072);
var rootRequest = new CertificateRequest("CN=PdfOmnibus Sample Root CA, O=PdfOmnibus", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
rootRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey, critical: false));
using X509Certificate2 root = rootRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));

X509Certificate2 Issue(string subject, AsymmetricAlgorithm key, byte serial, string? extendedUsage = null)
{
    CertificateRequest request = key is RSA rsa
        ? new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
        : new CertificateRequest(subject, (ECDsa)key, HashAlgorithmName.SHA256);
    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, critical: true));
    request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, critical: true));
    if (extendedUsage is not null)
    {
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(extendedUsage)], critical: true));
    }

    request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(root, includeKeyIdentifier: true, includeIssuerAndSerial: false));
    request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
    // Signed with the root's RSA key, whatever the signer's own key is.
    using X509Certificate2 issued = request.Create(root.SubjectName, X509SignatureGenerator.CreateForRSA(rootKey, RSASignaturePadding.Pkcs1),
        DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddYears(1), [0x10, serial]);
    return key is RSA withRsa ? issued.CopyWithPrivateKey(withRsa) : issued.CopyWithPrivateKey((ECDsa)key);
}

using RSA adaKey = RSA.Create(2048);
using ECDsa charlesKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using X509Certificate2 ada = Issue("CN=Ada Lovelace, O=PdfOmnibus", adaKey, 1);
using X509Certificate2 charles = Issue("CN=Charles Babbage, O=PdfOmnibus", charlesKey, 2);
using RSA tsaKey = RSA.Create(2048);
using X509Certificate2 tsa = Issue("CN=PdfOmnibus Sample Timestamp Authority, O=PdfOmnibus", tsaKey, 3, extendedUsage: "1.3.6.1.5.5.7.3.8"); // id-kp-timeStamping

// 2. The document.
var document = new PdfDocument();
document.Info.Title = "Service agreement";
PdfPage page = document.AddPage(PageSize.A4);
page.Content.BeginText().SetFont(StandardFont.HelveticaBold, 18).MoveTextPosition(72, page.Height - 90).ShowText("Service agreement").EndText()
    .BeginText().SetFont(StandardFont.Helvetica, 11).MoveTextPosition(72, page.Height - 130)
    .ShowText("The parties agree on the terms below. Each signs with a digital signature,")
    .MoveTextPosition(0, -16).ShowText("which shows who signed and that nothing changed after they did.").EndText()
    .BeginText().SetFont(StandardFont.Helvetica, 10).MoveTextPosition(72, 172).ShowText("Signed for the client").EndText()
    .BeginText().SetFont(StandardFont.Helvetica, 10).MoveTextPosition(320, 172).ShowText("Signed for the provider").EndText();

// The signature fields, prepared before anyone signs: a certified document may then still be signed into them,
// while a signature field added after a certification is suspect (it could show anything).
document.Form.AddSignatureField("Client", page, 72, 100, 220, 60);
document.Form.AddSignatureField("Provider", page, 320, 100, 220, 60);
string contract = Path.GetFullPath("contract.pdf");
document.Save(contract);
Console.WriteLine($"Wrote {contract}");

// 3. Ada certifies the contract, signing into her field.
PdfDocument first = PdfDocument.Open(contract);
string signed = Path.GetFullPath("contract-signed.pdf");
first.Sign(signed, new CertificateSigner(ada, [root]), new PdfSignatureOptions
{
    FieldName = "Client",
    Reason = "Approved",
    Location = "London",
    Timestamper = new SampleTimestampAuthority(tsa, root),
    Certification = PdfCertification.FormFilling, // a certification: the document may still be filled in and signed
});
Console.WriteLine($"Wrote {signed}: signed by {ada.GetNameInfo(X509NameType.SimpleName, false)}, timestamped by the sample authority");

// 4. Charles signs the signed file, into his field: an update after Ada's, which her certification allows.
PdfDocument second = PdfDocument.Open(signed);
string twice = Path.GetFullPath("contract-signed-twice.pdf");
second.Sign(twice, new CertificateSigner(charles, [root]), new PdfSignatureOptions
{
    FieldName = "Provider",
    Reason = "Agreed",
    Location = "London",
});
Console.WriteLine($"Wrote {twice}: signed again by {charles.GetNameInfo(X509NameType.SimpleName, false)}");

// 5. The root, for the validator to trust.
foreach (string name in new[] { "contract-signed", "contract-signed-twice" })
{
    File.WriteAllText(Path.GetFullPath($"{name}.trust.pem"), root.ExportCertificatePem());
}

// 6. The signatures checked, as a reader would check them: Ada's covers the revision she signed, with Charles's
// update after it, which only signs; Charles's covers the whole file. Both chain to the root, Ada's at her
// timestamp's time.
foreach (PdfSignatureReport report in PdfDocument.Open(twice).VerifySignatures(new PdfSignatureVerificationOptions { TrustedRoots = [root] }))
{
    Console.WriteLine($"  {report.FieldName}: {report.Signer?.GetNameInfo(X509NameType.SimpleName, false)}, {report.SubFilter}, " +
        $"{(report.DigestMatches && report.SignatureVerifies ? "intact" : "BROKEN")}, covers {report.Coverage} " +
        $"({report.RevisionsAfter} update(s) after), {(report.Chain?.Trusted == true ? "trusted" : "NOT trusted")} " +
        $"at {report.Chain?.Time:u} ({report.Chain?.TimeSource})" +
        (report.CertificationLevel is int level ? $", certification level {level}" : "") +
        string.Concat(report.ChangesAfterSigning.Select(r => $", revision {r.Revision} changed: {string.Join(", ", r.Kinds)}")) +
        (report.Problems.Count > 0 ? $"; {string.Join("; ", report.Problems)}" : ""));
}

/// <summary>
/// A timestamp authority in the program, standing in for a real one (which HttpTimestamper asks over the network):
/// it signs a TSTInfo for each hash with its certificate, as RFC 3161 says, with the ESS signing-certificate-v2
/// attribute every token needs.
/// </summary>
internal sealed class SampleTimestampAuthority(X509Certificate2 certificate, X509Certificate2 root) : ITimestamper
{
    public byte[] GetToken(byte[] hash, HashAlgorithmName hashAlgorithm)
    {
        byte[] serial = RandomNumberGenerator.GetBytes(8);
        serial[0] = (byte)((serial[0] & 0x7F) | 0x40); // positive, and no leading zero: DER integers are minimal
        var info = new Rfc3161TimestampTokenInfo(new Oid("1.3.6.1.4.1.99999.1"), Oid.FromFriendlyName(hashAlgorithm.Name!, OidGroup.HashAlgorithm),
            hash, serial, DateTimeOffset.UtcNow);
        var cms = new SignedCms(new ContentInfo(new Oid("1.2.840.113549.1.9.16.1.4"), info.Encode())); // id-ct-TSTInfo
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, certificate) { IncludeOption = X509IncludeOption.EndCertOnly };
        signer.Certificates.Add(root);
        signer.SignedAttributes.Add(SigningCertificateV2());
        cms.ComputeSignature(signer);
        return cms.Encode();
    }

    // SigningCertificateV2 (RFC 5035): the certificate's SHA-256 hash, its issuer and its serial number.
    private AsnEncodedData SigningCertificateV2()
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
        {
            writer.WriteOctetString(SHA256.HashData(certificate.RawData));
            using (writer.PushSequence())
            {
                using (writer.PushSequence())
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4, isConstructed: true)))
                {
                    writer.WriteEncodedValue(certificate.IssuerName.RawData);
                }

                writer.WriteInteger(certificate.SerialNumberBytes.Span);
            }
        }

        return new AsnEncodedData(new Oid("1.2.840.113549.1.9.16.2.47"), writer.Encode());
    }
}
