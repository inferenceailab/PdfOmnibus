using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using PdfOmnibus.Forms;
using PdfOmnibus.IO;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;

namespace PdfOmnibus.Signatures;

/// <summary>
/// Checks the signatures of an opened file (ISO 32000-1, 12.8; ETSI EN 319 142-1), as
/// docs/research/pdf-signature-validation.md sets out: the file split into revisions by its structure, each
/// signature's byte range and gap, its CMS, its timestamp, and its certificate chain to the caller's roots. It
/// reports facts; what changed after a signature is for the caller to look at.
/// </summary>
internal static class SignatureVerifier
{
    private const string MessageDigestOid = "1.2.840.113549.1.9.4";
    private const string ContentTypeOid = "1.2.840.113549.1.9.3";
    private const string DataOid = "1.2.840.113549.1.7.1";
    private const string SigningTimeOid = "1.2.840.113549.1.9.5";
    private const string SigningCertificateOid = "1.2.840.113549.1.9.16.2.12";
    private const string RevocationArchivalOid = "1.2.840.113583.1.1.8";

    public static List<PdfSignatureReport> Verify(PdfDocument document, ReadOnlyMemory<byte> data, PdfSignatureVerificationOptions options)
    {
        Revisions revisions = Revisions.Read(data);
        List<string> fileProblems = [.. revisions.Problems.Select(p => $"File: {p}"), .. document.Warnings.Select(w => $"File, repaired when read: {w}")];
        var (dssCrls, dssOcsps) = DssCounts(document);
        var fields = document.Form.Fields.OfType<PdfSignatureField>().Where(f => f.IsSigned).ToList();
        var reports = new List<PdfSignatureReport>();
        foreach (PdfSignatureField field in fields)
        {
            var report = new PdfSignatureReport(field.Name) { Revisions = revisions.All.Count };
            report._problems.AddRange(fileProblems);
            try
            {
                Check(document, data, revisions, field, fields, report, options);
            }
            catch (Exception e) when (e is PdfParseException or CryptographicException or AsnContentException or FormatException)
            {
                report._problems.Add($"The signature can't be read: {e.Message}");
            }

            report.EmbeddedCrls += dssCrls;
            report.EmbeddedOcspResponses += dssOcsps;
            reports.Add(report);
        }

        // A certification signature is the document's first (12.8.2.2.1).
        foreach (PdfSignatureReport certification in reports.Where(r => r.CertificationLevel is not null && r.SignedRevision > 0))
        {
            if (reports.Any(r => r.SignedRevision > 0 && r.SignedRevision < certification.SignedRevision))
            {
                certification._problems.Add("The certification signature isn't the document's first signature.");
            }
        }

        return reports;
    }

    // What changed after the signature, and whether the signer allowed it: freed and re-pointed objects (the shadow
    // attacks), annotations without a subtype, and for a certification signature what its level doesn't allow.
    private static void Judge(PdfSignatureReport report)
    {
        HashSet<PdfChangeKind> allowed = report.CertificationLevel switch
        {
            1 => [PdfChangeKind.SecurityStore, PdfChangeKind.Metadata],
            2 => [PdfChangeKind.SecurityStore, PdfChangeKind.Metadata, PdfChangeKind.Signature, PdfChangeKind.FormFilling],
            _ => [PdfChangeKind.SecurityStore, PdfChangeKind.Metadata, PdfChangeKind.Signature, PdfChangeKind.FormFilling, PdfChangeKind.Annotation],
        };
        foreach (PdfRevisionChanges revision in report.ChangesAfterSigning)
        {
            foreach (PdfObjectChange change in revision.Objects)
            {
                string? problem = change switch
                {
                    { Change: PdfChange.Freed } => $"Revision {revision.Revision} frees object {change.ObjectNumber} ({change.Description}) of the signed revision: what it held is gone.",
                    { Change: PdfChange.Repointed } => $"Revision {revision.Revision} reads object {change.ObjectNumber} ({change.Description}) from other bytes of the signed revision, which it didn't use (hide and replace).",
                    { Change: PdfChange.Added, Description: "annotation without a /Subtype" } => $"Revision {revision.Revision} adds an annotation without a /Subtype, object {change.ObjectNumber}.",
                    { Change: PdfChange.Added, Description: "visible signature field" } when report.CertificationLevel is not null =>
                        $"Revision {revision.Revision} adds a visible signature field after the certification, object {change.ObjectNumber}: it can show anything, signed or not (sneaky signature). Signature fields are prepared before certifying.",
                    _ => null,
                };
                if (problem is not null)
                {
                    report._problems.Add(problem);
                }
            }

            if (report.CertificationLevel is int level && revision.Objects.Select(o => o.Kind).Except(allowed).ToList() is { Count: > 0 } forbidden)
            {
                report._problems.Add($"The certification (level {level}) doesn't allow what revision {revision.Revision} changed: {string.Join(", ", forbidden)} " +
                    $"({string.Join("; ", revision.Objects.Where(o => forbidden.Contains(o.Kind)).Select(o => $"{o.ObjectNumber} {o.Description}").Take(5))}).");
            }
        }
    }

    // The DocMDP level of a certification signature: /Reference's DocMDP transform, /P (2 when missing).
    private static int? CertificationLevel(PdfObjectTable objects, PdfDictionary signature)
    {
        foreach (PdfObject item in objects.Resolve<PdfArray>(signature["Reference"]) ?? [])
        {
            if (objects.Resolve<PdfDictionary>(item) is { } reference && objects.Resolve<PdfName>(reference["TransformMethod"])?.Value == "DocMDP")
            {
                long p = objects.Resolve<PdfInteger>(objects.Resolve<PdfDictionary>(reference["TransformParams"])?["P"])?.Value ?? 2;
                return p is >= 1 and <= 3 ? (int)p : 2;
            }
        }

        return null;
    }

    private static void Check(PdfDocument document, ReadOnlyMemory<byte> data, Revisions revisions, PdfSignatureField field,
        List<PdfSignatureField> fields, PdfSignatureReport report, PdfSignatureVerificationOptions options)
    {
        PdfObjectTable objects = document.Objects;
        List<string> problems = report._problems;
        PdfObject? v = field.Dictionary["V"];
        if (v is not PdfReference reference || objects.Resolve<PdfDictionary>(v) is not { } signature)
        {
            problems.Add("The field's /V isn't a reference to a signature dictionary, so its bytes can't be checked.");
            return;
        }

        if (fields.Count(f => f.Dictionary["V"] is PdfReference other && other.ObjectNumber == reference.ObjectNumber) > 1)
        {
            problems.Add("Another signature field has the same signature dictionary.");
        }

        report.SubFilter = objects.Resolve<PdfName>(signature["SubFilter"])?.Value;
        if (signature["Type"] is PdfName { Value: not ("Sig" or "DocTimeStamp") } type)
        {
            problems.Add($"The signature dictionary's /Type is /{type.Value}.");
        }

        if (report.SubFilter is not ("ETSI.CAdES.detached" or "adbe.pkcs7.detached" or "ETSI.RFC3161"))
        {
            problems.Add($"/SubFilter /{report.SubFilter} isn't one PdfOmnibus checks.");
            return;
        }

        // /ByteRange [0 b c d]: direct, four integers, two parts around a gap, inside the file.
        int[]? range = signature["ByteRange"] is PdfArray { Count: 4 } array && array.All(n => n is PdfInteger { Value: >= 0 and <= int.MaxValue })
            ? [.. array.Select(n => (int)((PdfInteger)n).Value)]
            : null;
        if (range is not [0, var b, var c, var d] || b <= 0 || c <= b || d <= 0 || (long)c + d > data.Length)
        {
            problems.Add("/ByteRange isn't [0 b c d], direct, with two parts around a gap inside the file.");
            return;
        }

        report.ByteRangeWellFormed = true;
        if (signature["Contents"] is not PdfString contents)
        {
            problems.Add("/Contents isn't a direct string.");
            return;
        }

        int signedEnd = c + d;
        int signedRevision = FindRevision(revisions, signedEnd);
        report.SignedRevision = signedRevision + 1;
        report.Coverage = signedRevision < 0 || !revisions.Complete ? PdfSignatureCoverage.Unclear
            : signedRevision == revisions.All.Count - 1 ? PdfSignatureCoverage.WholeFile
            : PdfSignatureCoverage.WholeRevision;
        if (signedRevision < 0)
        {
            problems.Add($"The signed bytes end at {signedEnd}, which isn't where a revision of the file ends.");
        }

        // An update after the signature whose hybrid /XRefStm stream lies in the signed bytes brings entries from them
        // into force: content hidden there before signing can be shown that way (Hide-and-Replace).
        if (signedRevision >= 0)
        {
            int signedBytesEnd = revisions.All[signedRevision].End;
            foreach (int stream in revisions.All.Skip(signedRevision + 1).SelectMany(later => later.Earlier).Where(stream => stream < signedBytesEnd))
            {
                problems.Add($"An update after the signature takes cross-reference entries from a stream in the signed bytes (at {stream}): content hidden there before signing can be brought in that way, as a shadow attack does.");
            }
        }

        report.GapIsOwnContents = GapIsOwnContents(data, revisions, reference, signedRevision, b, c, contents, problems);
        report.CertificationLevel = CertificationLevel(objects, signature);
        if (signedRevision >= 0 && revisions.Complete && signedRevision < revisions.All.Count - 1)
        {
            report.ChangesAfterSigning = ChangeAnalysis.Analyze(data, revisions, signedRevision, document.Password);
            Judge(report);
        }

        byte[] signed = [.. data.Span[..b], .. data.Span.Slice(c, d)];
        report.ClaimedSigningTime = objects.Resolve<PdfString>(signature["M"]) is { } m ? PdfFormat.ParseDate(m.ToText()) : null;
        if (DerLength(contents.Bytes, problems) is not int length)
        {
            return;
        }

        byte[] der = contents.Bytes[..length].ToArray();
        if (report.SubFilter == "ETSI.RFC3161")
        {
            CheckDocumentTimestamp(der, signed, report, options);
            return;
        }

        CheckCms(der, signed, report, options);
    }

    // The revision whose end the signed bytes reach, or -1.
    private static int FindRevision(Revisions revisions, int end)
    {
        for (int i = 0; i < revisions.All.Count; i++)
        {
            if (revisions.All[i].End == end || revisions.All[i].EndOfLine == end)
            {
                return i;
            }
        }

        return -1;
    }

    // The gap [b, c) must be exactly the hexadecimal string the signature dictionary's /Contents is: where the parser
    // reads that key's value in the dictionary's own bytes, with nothing but hex digits inside, decoding to the value.
    // The dictionary must be defined in the signed revision, and not again after it.
    private static bool GapIsOwnContents(ReadOnlyMemory<byte> data, Revisions revisions, PdfReference reference, int signedRevision,
        int b, int c, PdfString contents, List<string> problems)
    {
        int defined = -1;
        XrefEntry entry = default;
        for (int i = revisions.All.Count - 1; i >= 0; i--)
        {
            if (revisions.All[i].Entries.TryGetValue(reference.ObjectNumber, out entry))
            {
                defined = i;
                break;
            }
        }

        if (defined < 0 || entry.Kind != XrefKind.Offset)
        {
            problems.Add("The signature dictionary isn't an object of its own in the file's revisions, so its bytes can't be checked.");
            return false;
        }

        if (signedRevision >= 0 && defined > signedRevision)
        {
            problems.Add($"The signature dictionary was redefined in revision {defined + 1}, after the signed revision {signedRevision + 1}.");
            return false;
        }

        // Some writers leave the "<" and ">" in the signed bytes: the gap is then the hex digits alone. It is still
        // exactly the signature's own /Contents, but not as 12.8.3.3.1 says, which is a problem of its own.
        if (ContentsToken(data, (int)entry.Value, problems) is not var (position, end)
            || !((position == b && end == c) || (position + 1 == b && end - 1 == c)))
        {
            problems.Add("The gap in /ByteRange isn't where the signature dictionary's /Contents is: the signed parts have been moved (signature wrapping).");
            return false;
        }

        bool delimited = position == b;
        if (!delimited)
        {
            problems.Add("The gap in /ByteRange leaves out only the hex digits of /Contents: its \"<\" and \">\" are signed, where ISO 32000-1 (12.8.3.3.1) puts the whole string in the gap.");
        }

        ReadOnlySpan<byte> gap = data.Span[position..end];
        if (gap[0] != '<' || gap[^1] != '>' || gap[1..^1].ContainsAnyExcept("0123456789abcdefABCDEF"u8) || gap.Length % 2 != 0)
        {
            problems.Add("The gap isn't a hexadecimal string of digits only.");
            return false;
        }

        if (!Convert.FromHexString(gap[1..^1]).AsSpan().SequenceEqual(contents.Bytes))
        {
            problems.Add("The gap's bytes aren't the /Contents the parser reads.");
            return false;
        }

        return true;
    }

    // Where the dictionary at offset ("N G obj << ... >>") has its /Contents value, and where that token ends:
    // read token by token, keys only at the dictionary's own level. A second /Contents key is a problem.
    private static (int Position, int End)? ContentsToken(ReadOnlyMemory<byte> data, int offset, List<string> problems)
    {
        var lexer = new PdfLexer(data) { Position = offset };
        if (lexer.Next().Kind != TokenKind.Integer || lexer.Next().Kind != TokenKind.Integer || lexer.Next() is not { Kind: TokenKind.Keyword, Text: "obj" }
            || lexer.Next().Kind != TokenKind.DictionaryStart)
        {
            return null;
        }

        (int, int)? found = null;
        while (true)
        {
            Token key = lexer.Next();
            if (key.Kind is TokenKind.DictionaryEnd or TokenKind.EndOfFile)
            {
                return found;
            }

            if (key.Kind != TokenKind.Name)
            {
                return null;
            }

            Token value = lexer.Next();
            if (key.Text == "Contents")
            {
                if (found is not null)
                {
                    problems.Add("The signature dictionary has /Contents twice.");
                    return null;
                }

                found = value.Kind == TokenKind.HexString ? (value.Position, lexer.Position) : (-1, -1);
            }

            Skip(lexer, value);
        }
    }

    // Past the rest of a value whose first token was read: an array or dictionary to its end, or a reference's "G R".
    private static void Skip(PdfLexer lexer, Token first)
    {
        if (first.Kind is TokenKind.ArrayStart or TokenKind.DictionaryStart)
        {
            for (int depth = 1; depth > 0;)
            {
                Token token = lexer.Next();
                depth += token.Kind switch
                {
                    TokenKind.ArrayStart or TokenKind.DictionaryStart => 1,
                    TokenKind.ArrayEnd or TokenKind.DictionaryEnd => -1,
                    TokenKind.EndOfFile => -depth,
                    _ => 0,
                };
            }
        }
        else if (first.Kind == TokenKind.Integer)
        {
            int back = lexer.Position;
            if (!(lexer.Next().Kind == TokenKind.Integer && lexer.Next() is { Kind: TokenKind.Keyword, Text: "R" }))
            {
                lexer.Position = back;
            }
        }
    }

    // The length of the DER structure at the start of /Contents. Only zeros may follow: padding.
    private static int? DerLength(ReadOnlySpan<byte> contents, List<string> problems)
    {
        try
        {
            AsnDecoder.ReadEncodedValue(contents, AsnEncodingRules.BER, out _, out _, out int length);
            if (contents[length..].ContainsAnyExcept((byte)0))
            {
                problems.Add("/Contents has bytes after the signature that aren't zero padding.");
                return null;
            }

            return length;
        }
        catch (AsnContentException)
        {
            problems.Add("/Contents isn't a DER-encoded signature.");
            return null;
        }
    }

    private static void CheckCms(byte[] der, byte[] signed, PdfSignatureReport report, PdfSignatureVerificationOptions options)
    {
        List<string> problems = report._problems;
        var structure = CmsStructure.Read(der);
        var cms = new SignedCms(new ContentInfo(signed), detached: true);
        cms.Decode(der);
        if (structure.HasContent)
        {
            problems.Add("The signature encapsulates content; a PDF signature must be detached (12.8.3.3.1).");
        }

        if (cms.SignerInfos.Count != 1)
        {
            problems.Add($"The signature has {cms.SignerInfos.Count} signers; it must have one.");
            return;
        }

        SignerInfo info = cms.SignerInfos[0];
        report.Signer = info.Certificate;
        if (info.Certificate is null)
        {
            problems.Add("The signer's certificate isn't in the signature.");
            return;
        }

        HashAlgorithmName? hash = HashName(info.DigestAlgorithm.Value);
        report.DigestAlgorithm = hash?.Name ?? info.DigestAlgorithm.Value;
        if (hash is not { } algorithm)
        {
            problems.Add($"The digest algorithm {info.DigestAlgorithm.Value} isn't one PdfOmnibus checks.");
            return;
        }

        if (algorithm == HashAlgorithmName.MD5 || algorithm == HashAlgorithmName.SHA1)
        {
            problems.Add($"The digest algorithm {algorithm.Name} is too weak for new signatures (ETSI EN 319 142-1, 4.1).");
        }

        // The digest, against the signed attribute; the signature, over the signed attributes.
        var attributes = info.SignedAttributes.Cast<CryptographicAttributeObject>().ToDictionary(a => a.Oid.Value!, a => a.Values);
        byte[] digest = CryptographicOperations.HashData(algorithm, signed);
        if (attributes.TryGetValue(MessageDigestOid, out AsnEncodedDataCollection? messageDigest))
        {
            report.DigestMatches = AsnDecoder.ReadOctetString(messageDigest[0].RawData, AsnEncodingRules.BER, out _).AsSpan().SequenceEqual(digest);
            report.SignatureVerifies = structure.SignedAttributes is { } signedAttributes && VerifySignature(info, structure, signedAttributes, algorithm);
        }
        else
        {
            // Without signed attributes the signature is over the bytes' digest: one check for both.
            report.DigestMatches = report.SignatureVerifies = Verifies(info);
        }

        if (!report.DigestMatches)
        {
            problems.Add("The signed bytes don't hash to the signature's digest: the file changed after signing.");
        }

        if (!report.SignatureVerifies)
        {
            problems.Add("The signature value doesn't verify with the signer's key.");
        }

        report.SigningCertificateMatches = SigningCertificateMatches(attributes, info.Certificate);
        if (report.SigningCertificateMatches == false)
        {
            problems.Add("The signing-certificate attribute names another certificate than the signer's.");
        }

        if (report.SubFilter == "ETSI.CAdES.detached")
        {
            if (!attributes.TryGetValue(ContentTypeOid, out AsnEncodedDataCollection? contentType) || AsnDecoder.ReadObjectIdentifier(contentType[0].RawData, AsnEncodingRules.BER, out _) != DataOid)
            {
                problems.Add("PAdES needs the content-type attribute, id-data.");
            }

            if (!attributes.ContainsKey(MessageDigestOid))
            {
                problems.Add("PAdES needs the message-digest attribute.");
            }

            if (report.SigningCertificateMatches is null)
            {
                problems.Add("PAdES needs the ESS signing-certificate-v2 attribute.");
            }
        }

        if (attributes.TryGetValue(SigningTimeOid, out AsnEncodedDataCollection? time))
        {
            report.ClaimedSigningTime ??= new Pkcs9SigningTime(time[0].RawData).SigningTime;
        }

        if (info.Certificate.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault() is { } usage
            && (usage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) == 0)
        {
            problems.Add("The signer's certificate isn't for digital signatures (key usage).");
        }

        if (attributes.TryGetValue(RevocationArchivalOid, out AsnEncodedDataCollection? archival))
        {
            var (crls, ocsps) = RevocationCounts(archival[0].RawData);
            report.EmbeddedCrls += crls;
            report.EmbeddedOcspResponses += ocsps;
        }

        CheckTimestamp(info, structure, cms.Certificates, report, options);
        if (options.TrustedRoots is { } roots)
        {
            bool timestamped = report.Timestamp is { Verified: true, Time: not null } stamp && stamp.Chain?.Trusted != false;
            report.Chain = BuildChain(info.Certificate, cms.Certificates, roots,
                timestamped ? report.Timestamp!.Time!.Value : options.Now ?? DateTimeOffset.Now,
                timestamped ? PdfValidationTimeSource.Timestamp : PdfValidationTimeSource.Now);
            if (!report.Chain.Trusted)
            {
                problems.Add("The signer's certificate doesn't chain to a trusted root: " + string.Join("; ", report.Chain.Problems));
            }
        }
    }

    // A signature timestamp (RFC 3161, Appendix A): a token over this signature's value.
    private static void CheckTimestamp(SignerInfo info, CmsStructure structure, X509Certificate2Collection certificates, PdfSignatureReport report, PdfSignatureVerificationOptions options)
    {
        CryptographicAttributeObject? attribute = info.UnsignedAttributes.Cast<CryptographicAttributeObject>().FirstOrDefault(a => a.Oid.Value == CmsAttributes.SignatureTimestampOid);
        if (attribute is null)
        {
            return;
        }

        var timestamp = new PdfTimestampReport();
        report.Timestamp = timestamp;
        if (!Rfc3161TimestampToken.TryDecode(attribute.Values[0].RawData, out Rfc3161TimestampToken? token, out _))
        {
            report._problems.Add("The signature timestamp can't be read.");
            return;
        }

        timestamp.Time = token.TokenInfo.Timestamp;
        timestamp.Verified = token.VerifySignatureForData(structure.Signature, out X509Certificate2? authority, certificates);
        timestamp.Authority = authority;
        if (!timestamp.Verified)
        {
            report._problems.Add("The signature timestamp isn't a valid timestamp of this signature.");
            return;
        }

        if (options.TrustedRoots is { } roots && authority is not null)
        {
            timestamp.Chain = BuildChain(authority, [.. certificates, .. token.AsSignedCms().Certificates], roots, token.TokenInfo.Timestamp, PdfValidationTimeSource.Timestamp);
            if (!timestamp.Chain.Trusted)
            {
                report._problems.Add("The timestamp authority's certificate doesn't chain to a trusted root: " + string.Join("; ", timestamp.Chain.Problems));
            }
        }
    }

    // A document timestamp (/DocTimeStamp, ETSI.RFC3161): /Contents is a timestamp token over the signed bytes.
    private static void CheckDocumentTimestamp(byte[] der, byte[] signed, PdfSignatureReport report, PdfSignatureVerificationOptions options)
    {
        if (!Rfc3161TimestampToken.TryDecode(der, out Rfc3161TimestampToken? token, out _))
        {
            report._problems.Add("The document timestamp can't be read.");
            return;
        }

        bool verified = token.VerifySignatureForData(signed, out X509Certificate2? authority);
        report.DigestMatches = report.SignatureVerifies = verified;
        report.Signer = authority;
        report.ClaimedSigningTime = token.TokenInfo.Timestamp;
        report.Timestamp = new PdfTimestampReport { Verified = verified, Time = token.TokenInfo.Timestamp, Authority = authority };
        if (!verified)
        {
            report._problems.Add("The document timestamp doesn't match the signed bytes.");
        }
        else if (options.TrustedRoots is { } roots && authority is not null)
        {
            report.Chain = report.Timestamp.Chain = BuildChain(authority, token.AsSignedCms().Certificates, roots, token.TokenInfo.Timestamp, PdfValidationTimeSource.Timestamp);
            if (!report.Chain.Trusted)
            {
                report._problems.Add("The timestamp authority's certificate doesn't chain to a trusted root: " + string.Join("; ", report.Chain.Problems));
            }
        }
    }

    // The chain to the caller's roots only, at the given time, from the certificates in the signature: no downloads,
    // no revocation checking.
    private static PdfChainReport BuildChain(X509Certificate2 certificate, X509Certificate2Collection extra, X509Certificate2Collection roots,
        DateTimeOffset time, PdfValidationTimeSource source)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.ExtraStore.AddRange(extra);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationTime = time.UtcDateTime;
#if NET
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(roots);
        chain.ChainPolicy.DisableCertificateDownloads = true;
        bool trusted = chain.Build(certificate);
        const X509ChainStatusFlags accepted = X509ChainStatusFlags.NoError;
#else
        // .NET Framework has no custom root trust: the roots go in the extra store, an unknown root is allowed,
        // and the chain must end at one of them. Its chain builder may fetch missing issuers.
        chain.ChainPolicy.ExtraStore.AddRange(roots);
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;
        bool built = chain.Build(certificate);
        X509Certificate2 end = chain.ChainElements[chain.ChainElements.Count - 1].Certificate;
        bool anchored = roots.Cast<X509Certificate2>().Any(root => root.RawData.AsSpan().SequenceEqual(end.RawData));
        bool trusted = built && anchored;
        X509ChainStatusFlags accepted = anchored ? X509ChainStatusFlags.UntrustedRoot : X509ChainStatusFlags.NoError;
#endif
        return new PdfChainReport
        {
            Trusted = trusted,
            Time = time,
            TimeSource = source,
            Certificates = [.. chain.ChainElements.Cast<X509ChainElement>().Select(e => e.Certificate)],
            Problems = [.. chain.ChainElements.Cast<X509ChainElement>().SelectMany(e => e.ChainElementStatus.Where(s => (s.Status & ~accepted) != X509ChainStatusFlags.NoError)
                .Select(s => $"{e.Certificate.GetNameInfo(X509NameType.SimpleName, false)}: {s.Status}"))
                .DefaultIfEmpty(trusted ? null! : "no chain to a trusted root").Where(p => p is not null)],
        };
    }

    // The signature value over the signed attributes, DER-encoded as a SET (RFC 5652, 5.4), with the signer's key.
    private static bool VerifySignature(SignerInfo info, CmsStructure structure, byte[] signedAttributes, HashAlgorithmName hash)
    {
        byte[] signature = structure.Signature;
        try
        {
            if (info.Certificate!.GetRSAPublicKey() is { } rsa)
            {
                using (rsa)
                {
                    return structure.SignatureAlgorithm == "1.2.840.113549.1.1.10" // RSASSA-PSS: parameters PdfOmnibus doesn't read
                        ? Verifies(info)
                        : rsa.VerifyData(signedAttributes, signature, hash, RSASignaturePadding.Pkcs1);
                }
            }

            if (info.Certificate!.GetECDsaPublicKey() is { } ecdsa)
            {
                using (ecdsa)
                {
                    return ecdsa.VerifyData(signedAttributes, signature, hash, DSASignatureFormat.Rfc3279DerSequence);
                }
            }
        }
        catch (CryptographicException)
        {
            return false;
        }

        return Verifies(info);
    }

    private static bool Verifies(SignerInfo info)
    {
        try
        {
            info.CheckSignature(verifySignatureOnly: true);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    // The ESS signing-certificate attribute (v2, or v1 with SHA-1) against the signer's certificate; null without one.
    private static bool? SigningCertificateMatches(Dictionary<string, AsnEncodedDataCollection> attributes, X509Certificate2 certificate)
    {
        bool v2 = attributes.TryGetValue(CmsAttributes.SigningCertificateV2Oid, out AsnEncodedDataCollection? value);
        if (!v2 && !attributes.TryGetValue(SigningCertificateOid, out value))
        {
            return null;
        }

        try
        {
            AsnReader id = new AsnReader(value![0].RawData, AsnEncodingRules.DER).ReadSequence().ReadSequence().ReadSequence();
            HashAlgorithmName algorithm = HashAlgorithmName.SHA1;
            if (v2)
            {
                algorithm = HashAlgorithmName.SHA256;
                if (id.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
                {
                    algorithm = HashName(id.ReadSequence().ReadObjectIdentifier()) ?? default;
                }
            }

            return algorithm != default && id.ReadOctetString().AsSpan().SequenceEqual(CryptographicOperations.HashData(algorithm, certificate.RawData));
        }
        catch (AsnContentException)
        {
            return false;
        }
    }

    // RevocationInfoArchival (ISO 32000-1, 12.8.3.3.2): [0] CRLs, [1] OCSP responses, counted.
    private static (int Crls, int Ocsps) RevocationCounts(byte[] value)
    {
        int crls = 0, ocsps = 0;
        try
        {
            AsnReader archival = new AsnReader(value, AsnEncodingRules.BER).ReadSequence();
            while (archival.HasData)
            {
                Asn1Tag tag = archival.PeekTag();
                AsnReader items = archival.ReadSequence(tag).ReadSequence();
                int count = 0;
                while (items.HasData)
                {
                    items.ReadEncodedValue();
                    count++;
                }

                crls += tag.TagValue == 0 ? count : 0;
                ocsps += tag.TagValue == 1 ? count : 0;
            }
        }
        catch (AsnContentException)
        {
            // counted as far as it can be read
        }

        return (crls, ocsps);
    }

    // The document security store's /CRLs and /OCSPs (ETSI EN 319 142-1, 5.4.2).
    private static (int Crls, int Ocsps) DssCounts(PdfDocument document)
    {
        PdfDictionary? dss = document.Objects.Resolve<PdfDictionary>(document.Catalog["DSS"]);
        return (document.Objects.Resolve<PdfArray>(dss?["CRLs"])?.Count ?? 0, document.Objects.Resolve<PdfArray>(dss?["OCSPs"])?.Count ?? 0);
    }

    private static HashAlgorithmName? HashName(string? oid) => oid switch
    {
        "2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256,
        "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
        "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
        "1.3.14.3.2.26" => HashAlgorithmName.SHA1,
        "1.2.840.113549.2.5" => HashAlgorithmName.MD5,
        _ => null,
    };
}
