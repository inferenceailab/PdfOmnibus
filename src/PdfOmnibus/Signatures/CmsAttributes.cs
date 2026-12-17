using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PdfOmnibus.Signatures;

/// <summary>The CMS attributes PAdES needs beyond what <see cref="System.Security.Cryptography.Pkcs.SignedCms"/> adds itself.</summary>
internal static class CmsAttributes
{
    /// <summary>id-aa-signingCertificateV2 (RFC 5035): which certificate signed, by its hash, signed with the rest.</summary>
    public const string SigningCertificateV2Oid = "1.2.840.113549.1.9.16.2.47";

    /// <summary>id-aa-signatureTimeStampToken (RFC 3161, Appendix A): a timestamp of the signature value, unsigned.</summary>
    public const string SignatureTimestampOid = "1.2.840.113549.1.9.16.2.14";

    /// <summary>
    /// The ESS signing-certificate-v2 attribute for the certificate: its SHA-256 hash (the default algorithm, so not
    /// named) and its issuer and serial number. PAdES requires it (ETSI EN 319 122-1, 5.2.2.3): it binds the
    /// signature to the certificate, so another certificate with the same key can't stand in for it.
    /// </summary>
    public static AsnEncodedData SigningCertificateV2(X509Certificate2 certificate)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence()) // SigningCertificateV2
        {
            using (writer.PushSequence()) // certs
            {
                using (writer.PushSequence()) // ESSCertIDv2
                {
                    writer.WriteOctetString(SHA256.HashData(certificate.RawData));
                    using (writer.PushSequence()) // IssuerSerial
                    {
                        using (writer.PushSequence()) // GeneralNames
                        {
                            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 4, isConstructed: true))) // directoryName
                            {
                                writer.WriteEncodedValue(certificate.IssuerName.RawData);
                            }
                        }

                        writer.WriteInteger(certificate.SerialNumberBytes.Span);
                    }
                }
            }
        }

        return new AsnEncodedData(new Oid(SigningCertificateV2Oid), writer.Encode());
    }
}
