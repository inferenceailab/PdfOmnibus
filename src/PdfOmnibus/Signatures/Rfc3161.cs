using System.Diagnostics.CodeAnalysis;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;

namespace PdfOmnibus.Signatures;

/// <summary>
/// An RFC 3161 timestamp token, read and checked as .NET's own token class does: the netstandard2.0 build uses this
/// one, as .NET Framework's Pkcs package has none. Read with AsnReader and checked with SignedCms: the
/// token's signature, its message imprint, the ESS signing certificate attribute that names the authority's
/// certificate, and that certificate's critical timeStamping key usage (RFC 3161, 2.3). It is built on every
/// target, so the tests check it against .NET's.
/// </summary>
internal sealed class Rfc3161Token
{
    private const string TstInfoOid = "1.2.840.113549.1.9.16.1.4";
    private const string SigningCertificateOid = "1.2.840.113549.1.9.16.2.12";
    private const string SigningCertificateV2Oid = "1.2.840.113549.1.9.16.2.47";
    private const string TimeStampingOid = "1.3.6.1.5.5.7.3.8";

    private readonly SignedCms _cms;

    private Rfc3161Token(SignedCms cms, Rfc3161TokenInfo info)
    {
        _cms = cms;
        TokenInfo = info;
    }

    public Rfc3161TokenInfo TokenInfo { get; }

    public SignedCms AsSignedCms() => _cms;

    public static bool TryDecode(ReadOnlyMemory<byte> encodedBytes, [NotNullWhen(true)] out Rfc3161Token? token, out int bytesConsumed)
    {
        (token, bytesConsumed) = (null, 0);
        try
        {
            int length = new AsnReader(encodedBytes, AsnEncodingRules.BER).ReadEncodedValue().Length;
            var cms = new SignedCms();
            cms.Decode(encodedBytes.Slice(0, length).ToArray());
            if (cms.ContentInfo.ContentType.Value != TstInfoOid || cms.SignerInfos.Count != 1
                || !Rfc3161TokenInfo.TryDecode(cms.ContentInfo.Content, out Rfc3161TokenInfo? info))
            {
                return false;
            }

            // As .NET's: a certificate in the token must be the one it names, and a timestamping one.
            SignerInfo signer = cms.SignerInfos[0];
            if (signer.Certificate is { } certificate && (!NamedBySigningCertificate(signer, certificate) || !ForTimeStamping(certificate)))
            {
                return false;
            }

            (token, bytesConsumed) = (new Rfc3161Token(cms, info), length);
            return true;
        }
        catch (Exception e) when (e is CryptographicException or AsnContentException)
        {
            return false;
        }
    }

    /// <summary>Whether this is a valid timestamp of <paramref name="data"/>, hashed with the token's algorithm.</summary>
    public bool VerifySignatureForData(ReadOnlySpan<byte> data, [NotNullWhen(true)] out X509Certificate2? signerCertificate, X509Certificate2Collection? extraCandidates = null)
    {
        signerCertificate = null;
        return Rfc3161TokenInfo.HashName(TokenInfo.HashAlgorithmId.Value) is { } algorithm
            && VerifySignatureForHash(CryptographicOperations.HashData(algorithm, data.ToArray()), algorithm, out signerCertificate, extraCandidates);
    }

    /// <summary>Whether this is a valid timestamp of a hash: the imprint matches, and the authority's certificate signed the token.</summary>
    public bool VerifySignatureForHash(ReadOnlySpan<byte> hash, HashAlgorithmName hashAlgorithm, [NotNullWhen(true)] out X509Certificate2? signerCertificate,
        X509Certificate2Collection? extraCandidates = null)
    {
        signerCertificate = null;
        if (Rfc3161TokenInfo.HashName(TokenInfo.HashAlgorithmId.Value) != hashAlgorithm || !hash.SequenceEqual(TokenInfo.GetMessageHash().Span))
        {
            return false;
        }

        SignerInfo signer = _cms.SignerInfos[0];
        X509Certificate2? certificate = signer.Certificate ?? Find(signer, extraCandidates);
        if (certificate is null || !NamedBySigningCertificate(signer, certificate) || !ForTimeStamping(certificate))
        {
            return false;
        }

        try
        {
            signer.CheckSignature(new X509Certificate2Collection(certificate), verifySignatureOnly: true);
        }
        catch (CryptographicException)
        {
            return false;
        }

        signerCertificate = certificate;
        return true;
    }

    private static X509Certificate2? Find(SignerInfo signer, X509Certificate2Collection? candidates) =>
        signer.SignerIdentifier.Value is X509IssuerSerial id && candidates is not null
            ? candidates.Cast<X509Certificate2>().FirstOrDefault(c => c.IssuerName.Name == id.IssuerName && string.Equals(c.SerialNumber, id.SerialNumber, StringComparison.OrdinalIgnoreCase))
            : null;

    // The ESS signing certificate attribute, v1 (SHA-1) or v2 (SHA-256 unless it says otherwise), names this certificate.
    private static bool NamedBySigningCertificate(SignerInfo signer, X509Certificate2 certificate)
    {
        foreach (CryptographicAttributeObject attribute in signer.SignedAttributes)
        {
            if (attribute.Oid.Value is not (SigningCertificateOid or SigningCertificateV2Oid))
            {
                continue;
            }

            AsnReader certificates = new AsnReader(attribute.Values[0].RawData, AsnEncodingRules.BER).ReadSequence().ReadSequence();
            AsnReader first = certificates.ReadSequence();
            HashAlgorithmName? algorithm = HashAlgorithmName.SHA1;
            if (attribute.Oid.Value == SigningCertificateV2Oid)
            {
                algorithm = first.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence)
                    ? Rfc3161TokenInfo.HashName(first.ReadSequence().ReadObjectIdentifier())
                    : HashAlgorithmName.SHA256;
            }

            return algorithm is { } name && first.ReadOctetString().AsSpan().SequenceEqual(CryptographicOperations.HashData(name, certificate.RawData));
        }

        return false; // RFC 3161, 2.4.1: the token must name its certificate
    }

    // RFC 3161, 2.3: one extended key usage, timeStamping, in a critical extension.
    private static bool ForTimeStamping(X509Certificate2 certificate) =>
        certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault() is { Critical: true } usage
        && usage.EnhancedKeyUsages.Count == 1 && usage.EnhancedKeyUsages[0].Value == TimeStampingOid;
}

/// <summary>The TSTInfo of a timestamp token (RFC 3161, 2.4.2): what was timestamped, when, and the nonce.</summary>
internal sealed class Rfc3161TokenInfo
{
    private readonly byte[] _messageHash;
    private readonly byte[]? _nonce;

    private Rfc3161TokenInfo(Oid policyId, Oid hashAlgorithmId, byte[] messageHash, byte[] serialNumber, DateTimeOffset timestamp, byte[]? nonce)
    {
        PolicyId = policyId;
        HashAlgorithmId = hashAlgorithmId;
        _messageHash = messageHash;
        SerialNumber = serialNumber;
        Timestamp = timestamp;
        _nonce = nonce;
    }

    public Oid PolicyId { get; }

    public Oid HashAlgorithmId { get; }

    public byte[] SerialNumber { get; }

    public DateTimeOffset Timestamp { get; }

    public ReadOnlyMemory<byte> GetMessageHash() => _messageHash;

    public ReadOnlyMemory<byte>? GetNonce() => _nonce;

    internal static bool TryDecode(byte[] encoded, [NotNullWhen(true)] out Rfc3161TokenInfo? info)
    {
        info = null;
        try
        {
            AsnReader tst = new AsnReader(encoded, AsnEncodingRules.DER).ReadSequence();
            if (!tst.TryReadInt32(out int version) || version != 1)
            {
                return false;
            }

            string policy = tst.ReadObjectIdentifier();
            AsnReader imprint = tst.ReadSequence();
            string algorithm = imprint.ReadSequence().ReadObjectIdentifier();
            byte[] hash = imprint.ReadOctetString();
            byte[] serial = tst.ReadIntegerBytes().ToArray();
            DateTimeOffset time = tst.ReadGeneralizedTime();
            byte[]? nonce = null;
            while (tst.HasData)
            {
                if (tst.PeekTag().HasSameClassAndValue(Asn1Tag.Integer))
                {
                    nonce = tst.ReadIntegerBytes().ToArray();
                }
                else
                {
                    tst.ReadEncodedValue(); // accuracy, ordering, tsa, extensions
                }
            }

            info = new Rfc3161TokenInfo(new Oid(policy), new Oid(algorithm), hash, serial, time, nonce);
            return true;
        }
        catch (AsnContentException)
        {
            return false;
        }
    }

    internal static HashAlgorithmName? HashName(string? oid) => oid switch
    {
        "2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256,
        "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
        "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
        "1.3.14.3.2.26" => HashAlgorithmName.SHA1,
        "1.2.840.113549.2.5" => HashAlgorithmName.MD5,
        _ => null,
    };

    internal static string HashOid(HashAlgorithmName name) => name.Name switch
    {
        "SHA256" => "2.16.840.1.101.3.4.2.1",
        "SHA384" => "2.16.840.1.101.3.4.2.2",
        "SHA512" => "2.16.840.1.101.3.4.2.3",
        "SHA1" => "1.3.14.3.2.26",
        "MD5" => "1.2.840.113549.2.5",
        _ => throw new CryptographicException($"{name.Name} isn't a hash algorithm PdfOmnibus timestamps with."),
    };
}

/// <summary>A timestamp query (RFC 3161, 2.4.1), and the reading of the authority's response to it (2.4.2), as .NET's own request class does.</summary>
internal sealed class Rfc3161Request
{
    private readonly byte[] _hash;
    private readonly HashAlgorithmName _algorithm;
    private readonly byte[]? _nonce;
    private readonly bool _certificates;

    private Rfc3161Request(byte[] hash, HashAlgorithmName algorithm, byte[]? nonce, bool certificates) =>
        (_hash, _algorithm, _nonce, _certificates) = (hash, algorithm, nonce, certificates);

    public static Rfc3161Request CreateFromHash(ReadOnlyMemory<byte> hash, HashAlgorithmName hashAlgorithm, Oid? requestedPolicyId = null,
        ReadOnlyMemory<byte>? nonce = null, bool requestSignerCertificates = false)
    {
        if (requestedPolicyId is not null)
        {
            throw new NotSupportedException("PdfOmnibus's timestamp queries ask for no policy.");
        }

        return new Rfc3161Request(hash.ToArray(), hashAlgorithm, nonce?.ToArray(), requestSignerCertificates);
    }

    public byte[] Encode()
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(1);
            using (writer.PushSequence()) // messageImprint
            {
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(Rfc3161TokenInfo.HashOid(_algorithm));
                    writer.WriteNull();
                }

                writer.WriteOctetString(_hash);
            }

            if (_nonce is not null)
            {
                writer.WriteInteger(_nonce);
            }

            if (_certificates)
            {
                writer.WriteBoolean(true);
            }
        }

        return writer.Encode();
    }

    /// <summary>The token of a granted response for this query: its hash, and its nonce if the query had one.</summary>
    /// <exception cref="CryptographicException">The authority refused, or the token isn't for this query.</exception>
    public Rfc3161Token ProcessResponse(ReadOnlyMemory<byte> responseBytes, out int bytesConsumed)
    {
        try
        {
            var reader = new AsnReader(responseBytes, AsnEncodingRules.BER);
            ReadOnlyMemory<byte> whole = reader.PeekEncodedValue();
            AsnReader response = reader.ReadSequence();
            AsnReader status = response.ReadSequence();
            int granted = status.TryReadInt32(out int value) ? value : -1;
            if (granted is not (0 or 1))
            {
                string text = status.HasData && status.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence)
                    ? string.Join(" ", ReadFreeText(status.ReadSequence()))
                    : "";
                throw new CryptographicException($"The timestamp authority refused (status {granted}){(text.Length > 0 ? $": {text}" : "")}.");
            }

            if (!response.HasData || !Rfc3161Token.TryDecode(response.ReadEncodedValue(), out Rfc3161Token? token, out _))
            {
                throw new CryptographicException("The timestamp authority's response has no token PdfOmnibus can read.");
            }

            Rfc3161TokenInfo info = token.TokenInfo;
            if (Rfc3161TokenInfo.HashName(info.HashAlgorithmId.Value) != _algorithm || !info.GetMessageHash().Span.SequenceEqual(_hash))
            {
                throw new CryptographicException("The timestamp is of another hash than the one asked for.");
            }

            if (_nonce is not null && (info.GetNonce() is not { } nonce || !Trimmed(nonce.Span).SequenceEqual(Trimmed(_nonce))))
            {
                throw new CryptographicException("The timestamp's nonce isn't the query's.");
            }

            if (_certificates && token.AsSignedCms().SignerInfos[0].Certificate is null)
            {
                throw new CryptographicException("The timestamp doesn't carry the authority's certificate, which the query asked for.");
            }

            bytesConsumed = whole.Length;
            return token;
        }
        catch (AsnContentException e)
        {
            throw new CryptographicException("The timestamp authority's response isn't a timestamp response.", e);
        }
    }

    private static IEnumerable<string> ReadFreeText(AsnReader text)
    {
        while (text.HasData)
        {
            yield return text.ReadCharacterString(UniversalTagNumber.UTF8String);
        }
    }

    // An integer's bytes without the leading zeros that keep it positive.
    private static ReadOnlySpan<byte> Trimmed(ReadOnlySpan<byte> integer)
    {
        int start = 0;
        while (start < integer.Length - 1 && integer[start] == 0)
        {
            start++;
        }

        return integer.Slice(start);
    }
}
