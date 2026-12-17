using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PdfOmnibus.Forms;
using PdfOmnibus.IO;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Signatures;

/// <summary>
/// Signing a document (ISO 32000-1, 12.8): a signature dictionary in a signature field, its /Contents left as
/// room for the signature, the file written, then the signature made over every byte but that room and put in it.
/// </summary>
/// <remarks>
/// <para><b>Byte range:</b> /ByteRange [0 a b c] names the two parts of the file the signature covers: from the
/// start to the "&lt;" of /Contents, and from after its "&gt;" to the end. Both entries are written as placeholders
/// of fixed width and filled in once the file is written, so no offset moves.</para>
/// <para><b>Signature:</b> a detached CMS SignedData (RFC 5652) over those bytes, with the signer's certificate and
/// chain. For PAdES (/SubFilter /ETSI.CAdES.detached, ETSI EN 319 142-1) the signed attributes are the content type,
/// the hash of the bytes and the signing certificate's hash (ESS signing-certificate-v2); the time is the dictionary's
/// /M. For /adbe.pkcs7.detached (12.8.3.3) the signing time is a signed attribute instead.</para>
/// <para><b>Timestamp:</b> with a timestamp authority, the signature value's hash is timestamped and the token added
/// as an unsigned attribute (RFC 3161, Appendix A): PAdES B-T.</para>
/// <para><b>Updates:</b> a document opened from a file is signed in an incremental update, so the bytes signed
/// before, and their signatures, stay as they were (12.8.2.2).</para>
/// </remarks>
internal static class DocumentSigner
{
    private const int Digits = 10; // each /ByteRange number: files up to 9,999,999,999 bytes
    private static readonly string ByteRangeText = $"[0 {new string('0', Digits)} {new string('0', Digits)} {new string('0', Digits)}]";

    public static void Sign(PdfDocument document, Stream stream, ISigner signer, PdfSignatureOptions options)
    {
        DateTimeOffset time = options.SigningTime ?? DateTimeOffset.Now;
        int size = options.SignatureSize > 0 ? options.SignatureSize : EstimatedSize(signer, options.Timestamper is not null);
        string signerName = signer.Certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        var signature = new PdfDictionary
        {
            ["Type"] = new PdfName("Sig"),
            ["Filter"] = new PdfName("Adobe.PPKLite"),
            ["SubFilter"] = new PdfName(options.Format == PdfSignatureFormat.Pkcs7 ? "adbe.pkcs7.detached" : "ETSI.CAdES.detached"),
            ["ByteRange"] = new Placeholder(ByteRangeText),
            ["Contents"] = new Placeholder($"<{new string('0', 2 * size)}>"),
            ["M"] = PdfString.FromText(PdfFormat.Date(time)),
            ["Name"] = PdfString.FromText(signerName),
        };
        AddText(signature, "Reason", options.Reason);
        AddText(signature, "Location", options.Location);
        AddText(signature, "ContactInfo", options.ContactInfo);
        if (options.Certification is { } certification)
        {
            if (document.Form.Fields.OfType<PdfSignatureField>().Any(f => f.IsSigned))
            {
                throw new InvalidOperationException("Only the document's first signature can certify it: this one is signed already.");
            }

            // /Reference with the DocMDP transform, and the catalog's /Perms pointing at the signature (12.8.2.2).
            signature["Reference"] = new PdfArray(
            [
                new PdfDictionary
                {
                    ["Type"] = new PdfName("SigRef"),
                    ["TransformMethod"] = new PdfName("DocMDP"),
                    ["TransformParams"] = new PdfDictionary
                    {
                        ["Type"] = new PdfName("TransformParams"),
                        ["P"] = new PdfInteger((int)certification),
                        ["V"] = new PdfName("1.2"),
                    },
                },
            ]);
        }

        PdfReference signatureReference = document.Objects.Add(signature);
        if (options.Certification is not null)
        {
            document.Catalog["Perms"] = new PdfDictionary { ["DocMDP"] = signatureReference };
        }

        document.Form.AddSignature(options, signatureReference, SignatureAppearance(signerName, time, options));

        // The file, as an update of the one opened when it can be: what is new starts after the original bytes.
        using var buffer = new MemoryStream();
        long start = 0;
        try
        {
            document.SaveIncremental(buffer);
            start = document.OpenedLength;
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException)
        {
            buffer.SetLength(0);
            document.Save(buffer);
        }

        byte[] file = buffer.ToArray();
        int contents = Find(file, start, $"<{new string('0', 2 * size)}>");
        int byteRange = Find(file, start, ByteRangeText);
        int afterContents = contents + (2 * size) + 2;
        string ranges = $"[0 {contents} {afterContents} {file.Length - afterContents}"; // padded with spaces to the placeholder's width, then "]"
        Encoding.ASCII.GetBytes(ranges.PadRight(ByteRangeText.Length - 1) + "]").CopyTo(file, byteRange);

        byte[] signed = [.. file.AsSpan(0, contents), .. file.AsSpan(afterContents)];
        byte[] cms = Cms(signed, signer, options, time);
        if (cms.Length > size)
        {
            throw new InvalidOperationException(
                $"The signature takes {cms.Length} bytes, more than the {size} set aside: set PdfSignatureOptions.SignatureSize to {cms.Length} or more.");
        }

        Encoding.ASCII.GetBytes(Convert.ToHexString(cms)).CopyTo(file, contents + 1);
        stream.Write(file);
    }

    // The detached CMS signature over the bytes. It is checked against the certificate before it goes in: a
    // signer that signs with the wrong key fails here, not in the reader's viewer. So is the timestamp: it must
    // be a valid token over this signature.
    internal static byte[] Cms(byte[] data, ISigner signer, PdfSignatureOptions options, DateTimeOffset time)
    {
#if !NET
        // .NET Framework's CmsSigner can't sign through an ISigner: PdfOmnibus writes the CMS itself.
        return CmsWriter.Sign(data, signer, options, time);
#else
        var cms = new SignedCms(new ContentInfo(data), detached: true);
        using AsymmetricAlgorithm key = SignerKeys.For(signer, options.HashAlgorithm);
        var cmsSigner = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, signer.Certificate, key)
        {
            DigestAlgorithm = DigestOid(options.HashAlgorithm),
            IncludeOption = X509IncludeOption.EndCertOnly,
        };
        cmsSigner.Certificates.AddRange(signer.Chain.ToArray());
        cmsSigner.SignedAttributes.Add(options.Format == PdfSignatureFormat.Pkcs7
            ? new Pkcs9SigningTime(time.UtcDateTime)
            : CmsAttributes.SigningCertificateV2(signer.Certificate));
        cms.ComputeSignature(cmsSigner, silent: true);
        cms.CheckSignature(verifySignatureOnly: true);

        if (options.Timestamper is { } timestamper)
        {
            SignerInfo info = cms.SignerInfos[0];
            byte[] imprint = CryptographicOperations.HashData(options.HashAlgorithm, info.GetSignature());
            byte[] token = timestamper.GetToken(imprint, options.HashAlgorithm);
            if (!Rfc3161TimestampToken.TryDecode(token, out Rfc3161TimestampToken? timestamp, out _) || !timestamp.VerifySignatureForSignerInfo(info, out _))
            {
                throw new CryptographicException("The timestamp authority's token is not a valid timestamp of this signature.");
            }

            info.AddUnsignedAttribute(new AsnEncodedData(new Oid(CmsAttributes.SignatureTimestampOid), token));
        }

        return cms.Encode();
#endif
    }

    internal static Oid DigestOid(HashAlgorithmName hash) => hash.Name switch
    {
        "SHA256" => new Oid("2.16.840.1.101.3.4.2.1"),
        "SHA384" => new Oid("2.16.840.1.101.3.4.2.2"),
        "SHA512" => new Oid("2.16.840.1.101.3.4.2.3"),
        _ => throw new NotSupportedException($"PdfOmnibus signs with SHA-256, SHA-384 or SHA-512, not {hash.Name}."),
    };

    // Room for the CMS: the certificates, the signature value, and the structure and attributes around them; and
    // for a timestamp token, which carries its authority's certificates.
    private static int EstimatedSize(ISigner signer, bool timestamped)
    {
        int certificates = signer.Certificate.RawData.Length + signer.Chain.Sum(c => c.RawData.Length);
        return ((certificates + 4096 + (timestamped ? 8192 : 0) + 1023) / 1024) * 1024;
    }

    private static void AddText(PdfDictionary dictionary, PdfName key, string? text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            dictionary[key] = PdfString.FromText(text);
        }
    }

    // The lines a visible signature shows.
    private static IReadOnlyList<string> SignatureAppearance(string signer, DateTimeOffset time, PdfSignatureOptions options) =>
        [
            $"Digitally signed by {signer}",
            $"Date: {time.ToString("yyyy-MM-dd HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture)}",
            .. options.Reason is { Length: > 0 } reason ? [$"Reason: {reason}"] : Array.Empty<string>(),
            .. options.Location is { Length: > 0 } location ? [$"Location: {location}"] : Array.Empty<string>(),
        ];

    // Where the placeholder was written: once, in the part of the file this save wrote.
    private static int Find(byte[] file, long start, string text)
    {
        byte[] pattern = Encoding.ASCII.GetBytes(text);
        int first = file.AsSpan((int)start).IndexOf(pattern), last = file.AsSpan((int)start).LastIndexOf(pattern);
        return first >= 0 && first == last
            ? first + (int)start
            : throw new InvalidOperationException("The signature's placeholders aren't in the written file exactly once.");
    }

    /// <summary>Text written as it is, which signing fills in once the file is written.</summary>
    private sealed class Placeholder(string text) : PdfObject
    {
        internal override void WriteTo(PdfOutput output) => output.Write(text);
    }
}
