using System.Security.Cryptography;

namespace PdfOmnibus.Signatures;

/// <summary>
/// How <see cref="PdfDocument.Sign(Stream, ISigner, PdfSignatureOptions?)"/> signs: into which field, shown where,
/// and with what the signature dictionary says about it (ISO 32000-1, 12.8.1, Table 252).
/// </summary>
/// <example><code>
/// document.Sign("signed.pdf", signer, new PdfSignatureOptions
/// {
///     Page = document.Pages[0], X = 72, Y = 72, Width = 200, Height = 50,
///     Reason = "Approved", Location = "Brussels",
/// });
/// </code></example>
public sealed record PdfSignatureOptions
{
    /// <summary>
    /// The signature field: an empty one of that name if the form has it, else a new one. A field can hold one
    /// signature; to sign again, use another name.
    /// </summary>
    public string FieldName { get; init; } = "Signature1";

    /// <summary>The page that shows the signature; null for an invisible signature (or an existing field's own place).</summary>
    public PdfPage? Page { get; init; }

    /// <summary>Where the signature shows on <see cref="Page"/>: its left edge.</summary>
    public double X { get; init; }

    /// <summary>Its bottom edge.</summary>
    public double Y { get; init; }

    /// <summary>Its width.</summary>
    public double Width { get; init; } = 200;

    /// <summary>Its height.</summary>
    public double Height { get; init; } = 50;

    /// <summary>Why the document is signed (/Reason), as "Approved", or null.</summary>
    public string? Reason { get; init; }

    /// <summary>Where it is signed (/Location), or null.</summary>
    public string? Location { get; init; }

    /// <summary>How to reach the signer (/ContactInfo), or null.</summary>
    public string? ContactInfo { get; init; }

    /// <summary>When it is signed (/M, and the CMS signing time); now when null.</summary>
    public DateTimeOffset? SigningTime { get; init; }

    /// <summary>The hash of the signed bytes: SHA-256 unless the signer needs another.</summary>
    public HashAlgorithmName HashAlgorithm { get; init; } = HashAlgorithmName.SHA256;

    /// <summary>
    /// The room for the CMS signature in bytes (written as twice as many hexadecimal digits); 0 sizes it from
    /// the certificates and the timestamp. Signing fails, saying what it needs, when the signature doesn't fit.
    /// </summary>
    public int SignatureSize { get; init; }

    /// <summary>The kind of signature: PAdES (the default), or the older PKCS #7 kind.</summary>
    public PdfSignatureFormat Format { get; init; } = PdfSignatureFormat.Pades;

    /// <summary>
    /// A timestamp authority to timestamp the signature, making a PAdES signature B-T: proof of when it was made.
    /// Null for none (B-B).
    /// </summary>
    public ITimestamper? Timestamper { get; init; }

    /// <summary>
    /// Makes this a certification signature (DocMDP, ISO 32000-1, 12.8.2.2), saying which changes the document still
    /// allows; null for an ordinary (approval) signature. Only the document's first signature can certify it.
    /// </summary>
    public PdfCertification? Certification { get; init; }
}

/// <summary>What a certified document allows after its certification signature (/P of the DocMDP transform, Table 254).</summary>
public enum PdfCertification
{
    /// <summary>No changes: any update invalidates the certification.</summary>
    NoChanges = 1,

    /// <summary>Filling in form fields, and signing.</summary>
    FormFilling = 2,

    /// <summary>Filling in form fields, signing, and adding, changing or removing annotations.</summary>
    Annotations = 3,
}

/// <summary>What kind of signature <see cref="PdfDocument.Sign(Stream, ISigner, PdfSignatureOptions?)"/> makes (ISO 32000-2, 12.8.3).</summary>
public enum PdfSignatureFormat
{
    /// <summary>
    /// PAdES baseline (ETSI EN 319 142-1), /SubFilter /ETSI.CAdES.detached: the signing certificate's hash is signed
    /// with the document (ESS signing-certificate-v2), and the signing time is the dictionary's /M. B-B, or B-T with
    /// a <see cref="PdfSignatureOptions.Timestamper"/>. What the EU's eIDAS rules ask for, and what Acrobat validates.
    /// </summary>
    Pades,

    /// <summary>/SubFilter /adbe.pkcs7.detached (ISO 32000-1, 12.8.3.3): the signing time is a signed attribute. For readers older than PAdES.</summary>
    Pkcs7,
}
