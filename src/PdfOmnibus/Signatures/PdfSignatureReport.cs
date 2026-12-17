using System.Security.Cryptography.X509Certificates;

namespace PdfOmnibus.Signatures;

/// <summary>How <see cref="PdfDocument.VerifySignatures"/> checks signatures.</summary>
public sealed record PdfSignatureVerificationOptions
{
    /// <summary>
    /// The root certificates to trust. The signer's certificate chain (and a timestamp authority's) is built to
    /// them, and only to them; null builds no chain, and the report says nothing about trust.
    /// </summary>
    public X509Certificate2Collection? TrustedRoots { get; init; }

    /// <summary>The time to check certificates at when a signature has no verified timestamp; now when null.</summary>
    public DateTimeOffset? Now { get; init; }
}

/// <summary>How much of the file a signature covers (ISO 32000-1, 12.8.1; ETSI EN 319 142-1, 4.1).</summary>
public enum PdfSignatureCoverage
{
    /// <summary>The signed bytes don't end where a revision of the file ends, or the file's revisions can't be told apart.</summary>
    Unclear,

    /// <summary>
    /// The whole revision the signature belongs to, with later updates after it: what they changed is in
    /// <see cref="PdfSignatureReport.RevisionsAfter"/>, and no signature vouches for it.
    /// </summary>
    WholeRevision,

    /// <summary>The whole file, but for the signature itself.</summary>
    WholeFile,
}

/// <summary>Where the time certificates were checked at came from.</summary>
public enum PdfValidationTimeSource
{
    /// <summary>A verified signature timestamp: proof the signature existed then.</summary>
    Timestamp,

    /// <summary>The current time (or <see cref="PdfSignatureVerificationOptions.Now"/>): the signature has no verified timestamp.</summary>
    Now,
}

/// <summary>
/// What checking one signature found (ISO 32000-1, 12.8; ETSI EN 319 142-1): facts about its integrity, what it
/// covers, who signed and when, rather than one verdict. Read <see cref="Problems"/> first: every check that failed
/// is there in words.
/// </summary>
/// <remarks>
/// <para><b>Integrity:</b> <see cref="ByteRangeWellFormed"/>, <see cref="GapIsOwnContents"/>, <see cref="DigestMatches"/>
/// and <see cref="SignatureVerifies"/>. If any is false, the signature is broken.</para>
/// <para><b>Coverage:</b> a signature with updates after it (<see cref="PdfSignatureCoverage.WholeRevision"/>) still
/// verifies; what the updates changed is not covered by it. Look at them before trusting what the file shows.</para>
/// <para><b>Trust:</b> only with <see cref="PdfSignatureVerificationOptions.TrustedRoots"/>; revocation isn't checked
/// (<see cref="RevocationChecked"/>).</para>
/// </remarks>
public sealed class PdfSignatureReport
{
    internal PdfSignatureReport(string fieldName) => FieldName = fieldName;

    /// <summary>The signature field's full name.</summary>
    public string FieldName { get; }

    /// <summary>/SubFilter: ETSI.CAdES.detached (PAdES), adbe.pkcs7.detached, or ETSI.RFC3161 (a document timestamp).</summary>
    public string? SubFilter { get; internal set; }

    /// <summary>
    /// Whether /ByteRange is [0 b c d] with b and d above 0, c after b, and everything in the file: two parts, from
    /// the start, around a gap.
    /// </summary>
    public bool ByteRangeWellFormed { get; internal set; }

    /// <summary>
    /// Whether the gap between the two signed parts is exactly this signature dictionary's own /Contents: a
    /// hexadecimal string, where the parser finds the dictionary's /Contents. Signature wrapping moves the gap.
    /// </summary>
    public bool GapIsOwnContents { get; internal set; }

    /// <summary>Whether the signed bytes hash to the digest the signature holds.</summary>
    public bool DigestMatches { get; internal set; }

    /// <summary>Whether the signature value verifies with the signer's public key, over the digest and the signed attributes.</summary>
    public bool SignatureVerifies { get; internal set; }

    /// <summary>
    /// Whether the signed signing-certificate attribute (ESS, which PAdES requires) names the signer's certificate;
    /// null when there is none.
    /// </summary>
    public bool? SigningCertificateMatches { get; internal set; }

    /// <summary>How much of the file the signature covers.</summary>
    public PdfSignatureCoverage Coverage { get; internal set; }

    /// <summary>The revision the signature ends, counted from 1 (the original); 0 when unclear.</summary>
    public int SignedRevision { get; internal set; }

    /// <summary>How many revisions the file has.</summary>
    public int Revisions { get; internal set; }

    /// <summary>How many incremental updates came after the signed revision: none for a signature of the whole file.</summary>
    public int RevisionsAfter => SignedRevision > 0 ? Revisions - SignedRevision : 0;

    /// <summary>The signer's certificate, from the signature, or null.</summary>
    public X509Certificate2? Signer { get; internal set; }

    /// <summary>The hash algorithm of the signed bytes, as "SHA256".</summary>
    public string? DigestAlgorithm { get; internal set; }

    /// <summary>When the signer says they signed (/M, or the signing-time attribute): a claim, not proof. See <see cref="Timestamp"/>.</summary>
    public DateTimeOffset? ClaimedSigningTime { get; internal set; }

    /// <summary>The signature timestamp (PAdES B-T), or null without one.</summary>
    public PdfTimestampReport? Timestamp { get; internal set; }

    /// <summary>The signer's certificate chain, built to <see cref="PdfSignatureVerificationOptions.TrustedRoots"/>; null without them.</summary>
    public PdfChainReport? Chain { get; internal set; }

    /// <summary>Whether revocation was checked: never, yet. The CRLs and OCSP responses the file holds are counted, not checked.</summary>
    public bool RevocationChecked => false;

    /// <summary>CRLs embedded in the signature (adbe-revocationInfoArchival) and in the document security store (/DSS).</summary>
    public int EmbeddedCrls { get; internal set; }

    /// <summary>OCSP responses embedded in the signature and in the document security store.</summary>
    public int EmbeddedOcspResponses { get; internal set; }

    /// <summary>
    /// The certification level, for a certification signature (DocMDP, ISO 32000-1, 12.8.2.2): 1 no changes, 2 form
    /// filling and signing, 3 also annotations. Null for an approval signature.
    /// </summary>
    public int? CertificationLevel { get; internal set; }

    /// <summary>
    /// What each update after the signed revision changed, object by object, oldest first: empty for a signature of
    /// the whole file. No signature covers these changes; whether they are acceptable is for the reader to judge
    /// (a certification signature's level is applied: see <see cref="Problems"/>).
    /// </summary>
    public IReadOnlyList<PdfRevisionChanges> ChangesAfterSigning { get; internal set; } = [];

    /// <summary>Every check that failed, and every problem with the file's structure, in words.</summary>
    public IReadOnlyList<string> Problems => _problems;

    internal readonly List<string> _problems = [];

    /// <summary>
    /// Whether the signature is intact and the file hasn't changed since: every integrity check passed, it covers
    /// the whole file, and nothing went wrong. It says nothing about who signed: see <see cref="Chain"/>.
    /// </summary>
    public bool IntactAndUnchangedSinceSigning =>
        ByteRangeWellFormed && GapIsOwnContents && DigestMatches && SignatureVerifies && SigningCertificateMatches != false
        && Coverage == PdfSignatureCoverage.WholeFile && _problems.Count == 0;

    /// <inheritdoc/>
    public override string ToString() =>
        $"{FieldName}: {(IntactAndUnchangedSinceSigning ? "intact, file unchanged since" : string.Join("; ", _problems.DefaultIfEmpty(Coverage.ToString())))}";
}

/// <summary>A signature timestamp (RFC 3161), checked against the signature it timestamps.</summary>
public sealed class PdfTimestampReport
{
    /// <summary>Whether the token is a valid timestamp of the signature value, signed by a timestamp authority's certificate.</summary>
    public bool Verified { get; internal set; }

    /// <summary>When the authority says the signature existed.</summary>
    public DateTimeOffset? Time { get; internal set; }

    /// <summary>The timestamp authority's certificate.</summary>
    public X509Certificate2? Authority { get; internal set; }

    /// <summary>The authority's certificate chain, built to the trusted roots; null without them.</summary>
    public PdfChainReport? Chain { get; internal set; }
}

/// <summary>A certificate chain built to the caller's trusted roots, without revocation checking.</summary>
public sealed class PdfChainReport
{
    /// <summary>Whether the chain leads to one of the trusted roots, every certificate valid at <see cref="Time"/>.</summary>
    public bool Trusted { get; internal set; }

    /// <summary>The time the certificates were checked at.</summary>
    public DateTimeOffset Time { get; internal set; }

    /// <summary>Where that time came from.</summary>
    public PdfValidationTimeSource TimeSource { get; internal set; }

    /// <summary>The certificates from the signer's to the root.</summary>
    public IReadOnlyList<X509Certificate2> Certificates { get; internal set; } = [];

    /// <summary>What is wrong with the chain, per certificate, in words; empty for a trusted chain.</summary>
    public IReadOnlyList<string> Problems { get; internal set; } = [];
}

/// <summary>What an update after a signature changed (ISO 32000-1, 7.5.6): the objects it lists, compared with the signed revision.</summary>
public sealed class PdfRevisionChanges
{
    internal PdfRevisionChanges(int revision, IReadOnlyList<PdfObjectChange> objects)
    {
        Revision = revision;
        Objects = objects;
    }

    /// <summary>The revision, counted from 1 (the original).</summary>
    public int Revision { get; }

    /// <summary>The objects it adds, changes or frees; objects it lists unchanged are left out unless they were re-pointed.</summary>
    public IReadOnlyList<PdfObjectChange> Objects { get; }

#if NET
    /// <summary>The kinds of change, each once.</summary>
    /// <remarks>Not in the netstandard2.0 build, which has no <c>IReadOnlySet</c>: there, <c>Objects.Select(o =&gt; o.Kind).Distinct()</c>.</remarks>
    public IReadOnlySet<PdfChangeKind> Kinds => Objects.Select(o => o.Kind).ToHashSet();
#endif

    /// <inheritdoc/>
    public override string ToString() => $"revision {Revision}: {string.Join(", ", Objects)}";
}

/// <summary>How an object changed in an update after a signature.</summary>
public enum PdfChange
{
    /// <summary>A new object.</summary>
    Added,

    /// <summary>An object of the signed revision, with another value now.</summary>
    Changed,

    /// <summary>An object of the signed revision, now free: what it was (an overlay, say) is gone from the document.</summary>
    Freed,

    /// <summary>
    /// An object of the signed revision, now read from other bytes that were already there when it was signed: a
    /// body the signed revision didn't use, as the shadow attack "hide and replace" plants and later points to.
    /// </summary>
    Repointed,
}

/// <summary>What a changed object is, in coarse kinds (from what may change after signing, to what may not).</summary>
public enum PdfChangeKind
{
    /// <summary>The document security store (/DSS, validation data) or a document timestamp: changes that add proof, not content.</summary>
    SecurityStore,

    /// <summary>The document information or XMP metadata.</summary>
    Metadata,

    /// <summary>A signature, a signature field or its widget, or what adding one changes (the page's annotation list, /SigFlags).</summary>
    Signature,

    /// <summary>Another form field's value or appearance, or the form dictionary.</summary>
    FormFilling,

    /// <summary>An annotation other than a field's widget, or its appearance.</summary>
    Annotation,

    /// <summary>Anything else: page content, pages, fonts, images, the catalog. What a signature is meant to protect.</summary>
    Other,
}

/// <summary>One object an update changed.</summary>
/// <param name="ObjectNumber">The object's number.</param>
/// <param name="Change">How it changed.</param>
/// <param name="Kind">What kind of change it is.</param>
/// <param name="Description">What the object is, in words: "page content", "annotation /FreeText", "signature field".</param>
public sealed record PdfObjectChange(int ObjectNumber, PdfChange Change, PdfChangeKind Kind, string Description)
{
    /// <inheritdoc/>
    public override string ToString() => $"{ObjectNumber} {Change} {Description}";
}
