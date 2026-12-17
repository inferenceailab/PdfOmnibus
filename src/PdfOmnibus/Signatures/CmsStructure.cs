using System.Formats.Asn1;

namespace PdfOmnibus.Signatures;

/// <summary>
/// What .NET's SignedCms doesn't say about a SignedData, read from its encoding: whether it encapsulates content,
/// and its one signer's signed attributes as signed, signature algorithm and signature value. .NET Framework's
/// SignerInfo has no GetSignature or SignatureAlgorithm, so the verifier reads them here on every target.
/// </summary>
internal sealed record CmsStructure(bool HasContent, byte[]? SignedAttributes, string SignatureAlgorithm, byte[] Signature)
{
    public static CmsStructure Read(byte[] der)
    {
        // ContentInfo { contentType, [0] SignedData { version, digestAlgorithms, encapContentInfo, [0] certificates,
        // [1] crls, signerInfos { SignerInfo { version, sid, digestAlgorithm, [0] signedAttrs, signatureAlgorithm,
        // signature, [1] unsignedAttrs } } } }
        AsnReader signedData = new AsnReader(der, AsnEncodingRules.BER).ReadSequence();
        signedData.ReadObjectIdentifier();
        signedData = signedData.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence();
        signedData.ReadInteger();
        signedData.ReadSetOf();
        AsnReader encapsulated = signedData.ReadSequence();
        encapsulated.ReadObjectIdentifier();
        bool hasContent = encapsulated.HasData;
        while (signedData.HasData && signedData.PeekTag().TagClass == TagClass.ContextSpecific)
        {
            signedData.ReadEncodedValue();
        }

        AsnReader signerInfos = signedData.ReadSetOf();
        AsnReader signerInfo = signerInfos.ReadSequence();
        signerInfo.ReadInteger();
        signerInfo.ReadEncodedValue(); // sid
        signerInfo.ReadSequence(); // digestAlgorithm
        byte[]? attributes = null;
        if (signerInfo.HasData && signerInfo.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)))
        {
            attributes = signerInfo.ReadEncodedValue().ToArray();
            attributes[0] = 0x31; // signed as a SET OF, not as [0] (RFC 5652, 5.4)
        }

        string algorithm = signerInfo.ReadSequence().ReadObjectIdentifier();
        byte[] signature = signerInfo.ReadOctetString();
        return new CmsStructure(hasContent, attributes, algorithm, signature);
    }
}
