using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace PdfOmnibus.Signatures;

/// <summary>
/// The detached CMS SignedData of a PDF signature (RFC 5652, 5), written with AsnWriter: what the netstandard2.0
/// build signs with. .NET Framework's CmsSigner takes no key of its own, so it can't sign through an
/// <see cref="ISigner"/>. The same structure as .NET's SignedCms gives on .NET 10: the signer's certificate and
/// chain, the content type, message digest and the format's attribute signed, and the timestamp unsigned. It is
/// built on every target, so the tests check it against SignedCms.
/// </summary>
internal static class CmsWriter
{
    private const string DataOid = "1.2.840.113549.1.7.1";
    private const string SignedDataOid = "1.2.840.113549.1.7.2";
    private const string ContentTypeOid = "1.2.840.113549.1.9.3";
    private const string MessageDigestOid = "1.2.840.113549.1.9.4";
    private const string RsaOid = "1.2.840.113549.1.1.1";

    /// <exception cref="CryptographicException">The signer's signature or the timestamp doesn't check out.</exception>
    public static byte[] Sign(byte[] data, ISigner signer, PdfSignatureOptions options, DateTimeOffset time)
    {
        HashAlgorithmName hash = options.HashAlgorithm;
        string digest = DocumentSigner.DigestOid(hash).Value!;
        X509Certificate2 certificate = signer.Certificate;

        var attributes = new AsnWriter(AsnEncodingRules.DER);
        using (attributes.PushSetOf())
        {
            WriteAttribute(attributes, ContentTypeOid, Encoded(w => w.WriteObjectIdentifier(DataOid)));
            WriteAttribute(attributes, MessageDigestOid, Encoded(w => w.WriteOctetString(CryptographicOperations.HashData(hash, data))));
            AsnEncodedData attribute = options.Format == PdfSignatureFormat.Pkcs7
                ? new Pkcs9SigningTime(time.UtcDateTime)
                : CmsAttributes.SigningCertificateV2(certificate);
            WriteAttribute(attributes, attribute.Oid!.Value!, attribute.RawData);
        }

        byte[] signedAttributes = attributes.Encode();
        (string algorithm, byte[] signature) = SignatureValue(signer, CryptographicOperations.HashData(hash, signedAttributes), hash);
        byte[]? token = null;
        if (options.Timestamper is { } timestamper)
        {
            token = timestamper.GetToken(CryptographicOperations.HashData(hash, signature), hash);
            if (!Rfc3161Token.TryDecode(token, out Rfc3161Token? timestamp, out _) || !timestamp.VerifySignatureForData(signature, out _))
            {
                throw new CryptographicException("The timestamp authority's token is not a valid timestamp of this signature.");
            }
        }

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence()) // ContentInfo
        {
            writer.WriteObjectIdentifier(SignedDataOid);
            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
            using (writer.PushSequence()) // SignedData
            {
                writer.WriteInteger(1);
                using (writer.PushSetOf())
                {
                    WriteAlgorithm(writer, digest);
                }

                using (writer.PushSequence()) // encapContentInfo: detached, no content
                {
                    writer.WriteObjectIdentifier(DataOid);
                }

                using (writer.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 0)))
                {
                    foreach (X509Certificate2 each in signer.Chain.Prepend(certificate).DistinctBy(c => Convert.ToBase64String(c.RawData)))
                    {
                        writer.WriteEncodedValue(each.RawData);
                    }
                }

                using (writer.PushSetOf())
                using (writer.PushSequence()) // SignerInfo
                {
                    writer.WriteInteger(1);
                    using (writer.PushSequence()) // IssuerAndSerialNumber
                    {
                        writer.WriteEncodedValue(certificate.IssuerName.RawData);
                        writer.WriteInteger(certificate.SerialNumberBytes.Span);
                    }

                    WriteAlgorithm(writer, digest);
                    byte[] implicitAttributes = (byte[])signedAttributes.Clone();
                    implicitAttributes[0] = 0xA0; // [0] IMPLICIT in the SignerInfo, signed as a SET OF (RFC 5652, 5.4)
                    writer.WriteEncodedValue(implicitAttributes);
                    WriteAlgorithm(writer, algorithm);
                    writer.WriteOctetString(signature);
                    if (token is not null)
                    {
                        using (writer.PushSetOf(new Asn1Tag(TagClass.ContextSpecific, 1)))
                        {
                            WriteAttribute(writer, CmsAttributes.SignatureTimestampOid, token);
                        }
                    }
                }
            }
        }

        return writer.Encode();
    }

    // The signer's signature over the attributes' hash, checked with the certificate's public key: RSA with PKCS #1
    // v1.5 padding, or ECDSA, given as P1363 and written as DER.
    private static (string Algorithm, byte[] Signature) SignatureValue(ISigner signer, byte[] hash, HashAlgorithmName hashAlgorithm)
    {
        if (signer.Certificate.GetRSAPublicKey() is { } rsa)
        {
            using (rsa)
            {
                byte[] signature = signer.Sign(hash, hashAlgorithm);
                return rsa.VerifyHash(hash, signature, hashAlgorithm, RSASignaturePadding.Pkcs1)
                    ? (RsaOid, signature)
                    : throw new CryptographicException("The signer's signature doesn't verify with its certificate's public key.");
            }
        }

        if (signer.Certificate.GetECDsaPublicKey() is { } ecdsa)
        {
            using (ecdsa)
            {
                byte[] signature = signer.Sign(hash, hashAlgorithm);
                string algorithm = hashAlgorithm.Name switch
                {
                    "SHA256" => "1.2.840.10045.4.3.2",
                    "SHA384" => "1.2.840.10045.4.3.3",
                    _ => "1.2.840.10045.4.3.4",
                };
                return ecdsa.VerifyHash(hash, signature)
                    ? (algorithm, EcdsaSignature.ToDer(signature))
                    : throw new CryptographicException("The signer's signature doesn't verify with its certificate's public key.");
            }
        }

        throw new NotSupportedException("The signer's certificate has neither an RSA nor an ECDSA key.");
    }

    private static byte[] Encoded(Action<AsnWriter> write)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        write(writer);
        return writer.Encode();
    }

    private static void WriteAttribute(AsnWriter writer, string oid, byte[] value)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(oid);
            using (writer.PushSetOf())
            {
                writer.WriteEncodedValue(value);
            }
        }
    }

    // Without parameters, as SignedCms writes them: RFC 5754 for the hashes and RFC 5758 for ECDSA say so, and
    // rsaEncryption goes without the NULL RFC 3370 asks for as .NET's does, which readers take.
    private static void WriteAlgorithm(AsnWriter writer, string oid)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(oid);
        }
    }
}
