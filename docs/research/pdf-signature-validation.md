# PDF signature validation: attacks and defences

**As of 2026-11-30.** Every claim links to a primary source: a paper, a standard, a vendor release note or advisory, or the validator's source code.
Claims I worked out from code or tests but that no source states are marked **(inference)**. Points I could not confirm are listed in section 9. One .NET behaviour was checked with a small program and is marked **(tested)**.

Purpose: what to know before validating signatures: byte range and digest checks, certificate chain and revocation, tampered files. See [ROADMAP.md](../../ROADMAP.md) and the [library comparison](pdf-library-comparison.md).

---

## Top 5 findings

1. **The recent bypasses are in revision handling, not in the cryptography.**
   - Both iText fixes of 2026-11-16 are in the code that splits a file into revisions: a fake `/Linearized` marker, and a fake `%%EOF` inside a trailer ([9.8.1.1][it-rel-net]).
   - pyHanko published three advisories of the same kind in 2026: a duplicate xref entry, a `/Contents` rewritten as a literal string, and a second field reusing an existing `/V` ([GHSA-2gpw][ph-ghsa-2gpw], [GHSA-639c][ph-ghsa-639c], [GHSA-pgw3][ph-ghsa-pgw3]).
   - In none of these cases was the CMS signature check itself the weak point.
2. **The byte range rules are well known and cheap to enforce.** Together they stop Universal Signature Forgery and Signature Wrapping:
   - `/ByteRange` is `[0 b c d]`.
   - The gap `[b, c)` is exactly this dictionary's own `/Contents` hex string.
   - `c + d` is the end of a revision.

   pyHanko and EU DSS check all three. poppler's `pdfsig` only checks that each range lies inside the file (section 4.1).
3. **Byte checks cannot judge changes made after signing.**
   - The Incremental Saving, Shadow and certification attacks all use incremental updates appended after the signed bytes.
   - The only defence is to compare objects between the signed revision and each later one. Which changes to allow is a policy decision.
   - pyHanko calls this "inherently somewhat risky and ill-defined" ([docs][ph-diff-doc]). EU DSS's default policy only *warns* on DocMDP violations and unexplained changes ([constraint.xml][dss-policy]).
4. **.NET covers the CMS check and chain building, but not revocation.**
   - `SignedCms.CheckSignature(true)` verifies the signature and the message digest.
   - `CheckSignature(false)` hard-codes system roots, online revocation and the current time ([SignerInfo.cs][rt-signerinfo]).
   - `X509Chain` supports custom roots and a verification time. It has no API that takes CRLs or OCSP responses from the PDF. An API proposal is open ([dotnet/runtime#122337][rt-122337]).
   - `SignedCms.Decode` also accepts junk bytes after the DER structure **(tested)**.
5. **Recommendation: report facts.** Separate integrity, coverage, changes after signing, and trust. PdfOmnibus should not return one "valid" flag that hides later revisions (section 7).

---

## 1. Background: what a PDF signature covers

- **The byte range.** ISO 32000-1 §12.8.1 ([ISO 32000-1][iso32000-1]):
  - "This range should be the entire file, including the signature dictionary but excluding the signature value itself (the Contents entry). Other ranges may be used but since they do not check for all changes to the document, their use is not recommended."
  - "When a byte range digest is present, all values in the signature dictionary shall be direct objects."
- **The signature value.** §12.8.3.3.1: "For byte range signatures, Contents shall be a hexadecimal string with '<' and '>' delimiters. It shall fit precisely in the space between the ranges specified by ByteRange." Unused space is "padded with zeros at the end of the string".
- **PAdES is stricter.** "The byte-range covered by the signature shall comprise exactly the entire PDF revision being signed except for the Contents space itself, leaving no unmapped bytes outside the ByteRange definition" ([EN 319 142-1 V1.3.1][etsi-142-1] §4.1 a). §6.3 repeats this as requirement k).
- **Revisions.** "Each trailer shall be terminated by its own end-of-file (%%EOF) marker." An update's xref section lists "only … objects that have been changed, replaced, or deleted" ([ISO 32000-1][iso32000-1] §7.5.6).
  - Anything appended after `c + d` is outside the signature. The signature stays cryptographically valid.
  - Each later update may change any object, and the viewer shows the latest version.
- **DocMDP.** A certification signature carries a `P` value ([ISO 32000-1][iso32000-1] Table 254):
  - 1: no changes.
  - 2: "filling in forms, instantiating page templates, and signing".
  - 3: the same, plus "annotation creation, deletion, and modification".
  - Default: 2.

  A validator "first shall verify the byte range digest. Next, it shall verify that any modifications that have been made to the document are permitted by the transform parameters" (§12.8.2.2.2).
- **Exempt updates.** The document security store (DSS) and document timestamps don't count as changes: "MDP restrictions … shall not apply to incremental updates to a PDF document containing a DSS dictionary and associated VRI, Certs, CRLs and OCSPs" ([EN 319 142-1][etsi-142-1] §5.4.2.3). pyHanko also exempts document timestamps ([MDPPerm docstring][ph-fields]).
- **ISO 32000-2.** I did not have the text. Statements about it in this note come from ETSI EN 319 142-1 and pyHanko.

---

## 2. Attack classes from Ruhr University Bochum

### 2.1 "1 Trillion Dollar Refund: How To Spoof PDF Signatures" (CCS 2019)

Mladenov, Mainka, Meyer zu Selhausen, Grothe, Schwenk ([paper][ccs19], [DOI][ccs19-doi], [site][pi-sig]).
- **Results:** 21 of 22 desktop viewers were vulnerable, and so were some online validators, including the EU DSS demo WebApp 5.2 (to ISA) and DocuSign.
- **CVEs listed in the paper:** CVE-2018-16042 (USF), CVE-2018-18688 (ISA), CVE-2018-18689 (SWA).
- **Root causes given in the paper:**
  - "The specification does not provide any information with a concrete procedure on how to validate signatures."
  - "The error tolerance of the PDF viewer is abused to create non-valid documents bypassing the validation."

**Universal Signature Forgery (USF).** The attacker edits the signature dictionary so that validation cannot run, and the viewer still reports "valid".
- **What changes:** 24 vectors ([paper][ccs19] §4.1, Fig. 7):
  - `/Contents` or `/ByteRange` removed.
  - The entry present but empty, `null`, or `0x00`.
  - Negative or overlapping ranges.
- **Example:** Adobe Reader DC and XI fell to removing `/ByteRange` or setting it to `null`. They showed "Signed and all signatures are valid" (§5).
- **What stops it:** treat a missing or malformed `/ByteRange` or `/Contents` as a failure, never as "nothing to check".

**Incremental Saving Attack (ISA).** The attacker appends an update that changes the content ([paper][ccs19] §4.2, [site][pi-isa]).
- **Variant 1:** a normal update with xref and trailer. Two tricks hid it from validators:
  - an empty xref table;
  - an xref with one bad offset pointing into the signature's transform parameters.
- **Variant 2:** no xref and no trailer. Tolerant viewers rebuild them.
- **Variant 3:** only a trailer, whose `startxref` may point anywhere.
- **Variant 4:** variant 2 plus a copy of the signature object in the update. This fooled validators that only check that each update "contains a signature".
- **What stops it:**
  - Compare `c + d` with the file length.
  - When they differ, require every later byte to belong to a well-formed revision.
  - Compare objects between revisions.
  - Never let parser repair hide an update.
  - A signature object counts only for the bytes its own byte range covers.

**Signature Wrapping Attack (SWA).** The attacker enlarges the unsigned gap ([paper][ccs19] §4.3, [site][pi-swa]).
- **Variant 1:**
  - Change `c` and move the signed second part to the end of the file, optionally wrapped in a stream.
  - Put new objects and a new xref in the enlarged gap. The new xref sits at the offset the signed trailer already points to.
  - Drop the zero padding in `/Contents` to make room.
- **Variant 2:** use `[0 0 c b+d]`. This concatenates both signed parts at offset `c`. The paper notes "no viewer verified whether b > 0".
- **Results:** SWA was the most successful class, with 17 applications attacked (§5).
- **What stops it:**
  - `a = 0`, `b > 0`, `c > b`, `d > 0`.
  - The gap holds exactly `<` + hex digits + `>` and nothing else.
  - The second range ends at a revision's `startxref … %%EOF`.

**The paper's own algorithm** (Listing 2) checks:
- four integers;
- `0 = a < b < c < c + d`;
- `c + d` equals the file length;
- only hex characters in the gap.

Its stated drawback: when a file has several signatures, only the last one covers the whole file. The authors suggest telling the user which revision each signature covers, "Adobe uses a similar approach" (§6).

### 2.2 Shadow attacks (NDSS 2021)

Mainka, Mladenov, Rohlmann ([paper][ndss21], [DOI][ndss21-doi], [site][pi-shadow]).
- **Attacker model:** the attacker prepares the document *before* it is signed. Afterwards they append a **standard-compliant** incremental update.
- **Results:** 16 of 29 viewers were vulnerable. The paper's disclosure letter cites CVE-2020-9592 and CVE-2020-9596.

| Variant | Before signing | After signing |
|---|---|---|
| **Hide** via referenced object | Overlay (image or form field) placed over the real content | Overlay object number redefined as a different type (e.g. Metadata), or pointed at an empty object. Freeing it in the xref also works, but Adobe flagged that, so the authors used the type change |
| **Hide** via object order | Shadow form fields declared before the real ones at the same position | Update re-declares both sets in the reverse order. No object content changes |
| **Replace** via overlay | Text field whose `/V` holds the attacker's value, while the visible appearance shows a harmless one | Update replaces only the appearance; `/V` is unchanged |
| **Replace** via overwrite | Font embedded | Update appends a new font that remaps glyphs ("US90 5628…" shows as "US01 2345…") |
| **Hide-and-Replace** v1 | Two bodies with the same object number in the file; the xref points at the harmless one | Update has only a new xref and trailer that point the object number at the hidden body. "The content of the entire document can be exchanged" |
| **Hide-and-Replace** v2 | Malicious objects present but marked free | New xref frees the original objects and enables the hidden ones |

What the paper says about defences:
- **Deny-lists don't help.** Vendors had reacted to ISA by forbidding `/Pages`, `/Page` and `/Contents` objects in updates. "The Hide and Hide-and-Replace variants are always applicable as long as the viewers allow Incremental Update" (§V).
- **Comparing the parsed document works.** Adobe and PDF Architect described their fix as "we compare the parsed document with and without this Incremental Update". Foxit checks whether each change "can be modified within the scope of permission" (§VII).
- **Detection tool (PDF-Detector):** compare the document with all updates after the first signature removed, and scan updates for new `FontFile` objects. Before signing, look for hidden content and unused objects (§VIII).
- **For a validator (inference):** an object-level diff of *resolved* objects catches all of these:
  - Hide-and-Replace changes what object 4 resolves to, even though no new object bytes were added.
  - Freeing shows up as a freed object.
  - Replace via overlay is a changed appearance with an unchanged value.

### 2.3 Certification attacks (IEEE S&P 2021)

Rohlmann, Mladenov, Mainka, Schwenk, "Breaking the Specification: PDF Certification" ([paper][sp21]). These attacks abuse what DocMDP *permits*.

- **Evil Annotation Attack (EAA), breaks P=3:**
  - Annotations are allowed at P=3, so the attacker adds one whose appearance looks like page content.
  - FreeText, Stamp and Redact are rated "high" danger. Eleven other annotation types can hide content.
  - **Stealth trick:** "If the value of /Subtype is either missing or set to an unspecified value", the viewer does not list the annotation.
  - **Result:** 15 of 26 viewers vulnerable.
- **Sneaky Signature Attack (SSA), breaks P=2:**
  - Adding a signature is allowed at P=2. A new signature field can have any position and appearance, so it can overlay text.
  - A self-signed key is enough.
  - **Stealth tricks:** an invalid `/P` page reference hides it from the signature panel; an invalid `/V` "the signature validation is skipped"; `/Ff 1` makes it read-only.
  - **Result:** 8 viewers vulnerable.
- **Permission mismatch:** some viewers allowed annotations or signatures whatever the P level. A related trick: set P to 3, add an annotation, set P back. The certification is valid again because the signed bytes are restored.
- **CVEs listed in the paper:** CVE-2020-35931, CVE-2021-28545, CVE-2021-28546 (and CVE-2020-24432 for a JavaScript issue).
- **Countermeasures proposed (§VIII):**
  - Forbid FreeText, Stamp and Redact in certified documents.
  - Check that annotations don't overlap content.
  - Treat an "empty or undefined value for the /Subtype element" as invalid.
  - Require signature fields to exist before certification: "A subsequent addition of signature fields must be penalized with an invalid certification status".
  - Make `/V` mandatory, and list unvalidatable signatures as invalid.
- **A 2026 variant:** pyHanko's [GHSA-pgw3][ph-ghsa-pgw3] (CVE-2026-104097, fixed in 0.36.2). A *new* field reuses the `/V` of an existing signature with its own `/Rect` and `/AP`. No key is needed, and "every signature is still reported as valid".

### 2.4 Summary: attack → what changes → what stops it

| Attack | Attacker changes | Check that stops it |
|---|---|---|
| USF | `/ByteRange` or `/Contents` missing, empty, null, `0x00`, negative | Both entries required and well-formed; any failure = signature not verified |
| ISA v1 | Well-formed update (or empty xref, or bad offset) | `c + d` < file length is reported; later revisions diffed object by object |
| ISA v2–v4 | Update without xref/trailer, trailer only, copied signature object | Every byte after `c + d` must belong to a well-formed revision reached from the last `startxref`; repair needed = structure not intact |
| SWA v1/v2 | `c` moved, gap enlarged and filled with objects and an xref | Gap = exactly this dictionary's `<hex>` `/Contents`; `a = 0`, `b > 0`, `c > b`; `c + d` ends a revision |
| Shadow Hide | Overlay redefined, freed, or re-ordered | Object-level diff; freed objects reported; re-declared objects reported even if identical in content |
| Shadow Replace | Appearance-only field change; new font | Diff reports changed appearance streams and fonts |
| Shadow Hide-and-Replace | Only xref/trailer; object number points at a body already in the signed bytes | Diff of *resolved* objects; report unreferenced object bodies inside the signed revision |
| EAA | Annotation added to a P=3 document | Report added annotations with subtype, page, rect; missing/unknown `/Subtype` flagged |
| SSA | Signature field added after certification | Report new signature fields; `/V` missing or not a valid signature flagged |
| Duplicate `/V` | Second field pointing at an existing signature dictionary | Each signature dictionary referenced by exactly one field |

---

## 3. The two iText bypasses (November 2026)

**What was released.** All on 2026-11-16 ([.NET releases][it-rel-list]):
- iText Core 9.8.1.1 for .NET and 9.8.1 for Java: "a security patch release for iText Core to address two digital signature revision validation vulnerabilities" ([9.8.1.1][it-rel-net], [9.8.1][it-rel-java]).
- 8.0.6 got the same two fixes ([8.0.6][it-rel-806]).
- 7.2.7 and 7.1.20 got only unrelated randomness and stack-overflow fixes.
- The two fixes:
  - "DEVSIX-10280 – Fix signature validation bypass when appending a linearization parameter dictionary"
  - "DEVSIX-10338 – Fix signature revision validation bypass caused by `%%EOF` markers inside incremental update trailers"

**No CVE or GHSA exists for either.** Where I looked:
- The release notes, which give only DEVSIX ticket IDs.
- The security advisory pages of [itext-java][it-adv] and itext-dotnet: none published.
- The GitHub Advisory Database for Maven `com.itextpdf:sign` and NuGet `itext` / `itext.sign`: none.
- The NVD keyword search "itext" for CVEs published 2026-09-01 to 2026-11-30: 0 results.

Both bugs are in `DocumentRevisionsValidator`. It splits the file into revisions, finds the revision each signature fully covers, then compares each later revision with the one before it against the DocMDP/FieldMDP permissions ([source @ 9.8.0][it-drv-980]).

### 3.1 DEVSIX-10280: fake linearization marker

- **Why iText merges revisions.** A linearized file has a first-page xref near the start of the file. ISO 32000-1 Annex F says a reader "interprets the first-page cross-reference table as an update to an original document" ([ISO 32000-1][iso32000-1]). So iText merges the first two "revisions" of a linearized file into one (`mergeRevisionsInLinearizedDocument`).
- **The bug.** Before the fix, `isLinearizedPdf(document)` looked at **every object of the final file** for a `/Linearized` key. It should have looked only at the first revision.
- **The fix** ([commit d607f5a][it-fix-lin]):
  - Test the first revision only.
  - Treat it as linearized only if it contains no signatures: "The first revision … must not contain any signatures, not linearized otherwise".
- **The attack, from the new test `fakeLinearizedMarkerInjectedAfterSigningTest`:**
  1. Take a signed file.
  2. Append an update that adds `<< /Linearized 1 >>` as an indirect object, plus a paragraph of new page content.
  3. After the fix the report is INVALID with `PAGE_MODIFIED`.

  A second test covers a marker injected *before* signing.
- **How the bypass worked (inference).** Merging folds the attacker's revision into the signed one, and the merged revision keeps the first revision's end offset. So the attacker's revision was never compared with anything.
- **Affected versions.** The merge code exists at tags 8.0.5 and 9.8.0. It is absent at 8.0.4 ([8.0.5][it-drv-805]).

### 3.2 DEVSIX-10338: `%%EOF` inside a trailer

- **The bug.** `PdfRevisionsReader` recorded where each revision ends with `PdfTokenizer.getNextEof()`. That method returned the position after the **first `%%EOF` byte sequence found after the xref section**, wherever it was ([commit 19b0484][it-fix-eof]).
- **The fix:**
  - `%%EOF` must start a line ("according to PDF spec 7.5.5").
  - It must come after the `startxref` keyword and a number.
  - A new check rejects non-whitespace bytes after the last revision: "This data is not covered by any known revision and may represent hidden modifications." The status is INVALID.
- **New test files:** `eofTrailer.pdf`, `eofComment.pdf`, `startxrefTrailer.pdf` (expect `PAGE_MODIFIED`); `noStartxref.pdf` (expects the new data-after-last-revision failure); `validEofInTrailer.pdf` and `whitespacesAfterEof.pdf` (expect VALID).
- **How the bypass worked (inference).** A `%%EOF` placed in the attacker's trailer, or in a comment, cut the attacker's revision short. Read back, the truncated prefix ended before the update's real `startxref`, so it looked like the previous revision, and the comparison saw no change.
- **Affected versions.** The same `getNextEof()` call is in `PdfRevisionsReader` at 8.0.4 and 9.8.0 ([8.0.4][it-rr-804]).

### 3.3 Lessons for PdfOmnibus

- **Find revision boundaries by structure.** Follow `startxref`, the xref, `/Prev`, and the next `startxref N %%EOF` at the start of a line. A text search for `%%EOF` can match inside strings, comments or streams.
- **Don't change how revisions are counted based on content an attacker can append.** If linearization needs special handling, decide it from the first revision alone. Better: avoid special handling by taking the signed revision to be exactly `[0, c + d)`, as DSS and pyHanko do (section 4.1).
- **Reject or report bytes that belong to no revision.**
- **Reproduce iText's test files** as PdfOmnibus fixtures (section 8).

### 3.4 Related: pyHanko's 2026 signature advisories

CI uses pyHanko 0.38.2, which includes all three fixes below.

| Advisory | Affected → fixed | What went wrong |
|---|---|---|
| [GHSA-639c-rx63-qgmx][ph-ghsa-639c] (high) | ≤ 0.38.1 → 0.38.2 | `ENTIRE_FILE` was computed from the *decoded* `/Contents` length, without checking the gap's position or encoding. Rewriting the hole as a literal string of the same width (padded with NULs) changed the decoded length, leaving room for an appended update that was then not reviewed. Also: "asn1crypto … tolerates trailing bytes after the DER structure" |
| [GHSA-2gpw-4g6f-fwm2][ph-ghsa-2gpw] (high) | ≤ 0.38.0 → 0.38.1 | An update's xref listed the page content object twice: changed stream first, signed stream second. pyHanko kept the last entry and diffed the unchanged stream, while pdftotext, MuPDF and pypdf showed the first. ISO 32000-1 §7.5.4: "A given object number shall not have an entry in more than one subsection within a single section." |
| [GHSA-pgw3-hgpw-27xc][ph-ghsa-pgw3] / CVE-2026-104097 (medium) | ≤ 0.36.1 → 0.36.2 | New signature field sharing an existing `/V`, with its own appearance (see 2.3) |

---

## 4. What pdfsig, pyHanko and EU DSS check

Sources: poppler `master`, pyHanko `master` and EU DSS `master`, all read on 2026-11-30.

### 4.1 Byte range rules

| Rule | pdfsig / poppler | pyHanko | EU DSS |
|---|---|---|---|
| Starts at 0 (`a = 0`) | **No** | Yes, otherwise coverage `UNCLEAR` | Yes: "The ByteRange must cover start of file" |
| Exactly two ranges | Yes: `getCheckedSignature` needs 4 integers | Yes | Yes: "Incorrect ByteRange size" |
| Ranges ordered, non-empty, inside file | Each range must lie inside the file. Order and overlap are not checked | Implied by the gap check | `b ≥ 0`, `d ≥ 0`, `c ≥ a + b` (not strict) |
| Gap is exactly this dictionary's `/Contents` | **No** | Yes: `start2 == len1 + 2·len(contents) + 2`, and the hole is `<`, hex digits, `>`, decoding to the same bytes (`_hole_is_hex_contents`). Since 0.38.2 this runs before the `ENTIRE_FILE` shortcut | Yes: decodes the hex between `b+1` and `c−1` and compares it with `/Contents` ("SIWA detected!") |
| Signature dictionary inside signed bytes | **No** | Indirectly: the signed revision is the one that last changed the `/V` object, and that revision's xref and `startxref` must lie inside `c + d`. The comment says "shenanigans with updating signature objects will be detected even before the diff checker runs" | Gap compare, plus `PdfSignatureDictionary` "consistent across PDF revisions" (FAIL by default) |
| Second range ends at the end of a revision | **No** | Yes: reads `startxref`/`%%EOF` backwards from `c + d` and compares the result with that revision's `startxref`; otherwise `CONTIGUOUS_BLOCK_FROM_START` | The signed revision is the prefix `[0, c + d)`; earlier revisions are found by scanning for `%%EOF` at the start of a line |
| Covers whole file | "Total document signed" if the second range ends at the file length | `ENTIRE_FILE` | `isSignatureCoversWholeDocument`: `c + d` equals the file length |
| Overlap with other signatures | No | – | `ByteRangeCollision` (WARN by default) |

Sources:
- pdfsig: [pdfsig.cc][pop-pdfsig], [Form.cc][pop-form].
- pyHanko: [pdf_embedded.py][ph-embedded].
- DSS: [ByteRange.java][dss-br], [AbstractPDFSignatureService.java][dss-svc], [PAdESUtils.java][dss-utils], [PdfBoxDocumentReader.java][dss-pdfbox], [ByteRangeCollisionCheck.java][dss-collision].

### 4.2 pdfsig: "Total document signed"

- **What it prints.** `pdfsig` prints "Total document signed" when the CMS parses and `checked_file_size == ranges[3]`, that is, when the second range ends at the end of the file. Otherwise it prints "Not total document signed" ([pdfsig.cc][pop-pdfsig]).
- **What it does not do.** There is no revision analysis and no DocMDP evaluation. A later update only changes that one line.
- **Certificate checks.** It validates the certificate at the current time ("special value 0 means now") with online OCSP unless `-no-ocsp` is given ([NSSCryptoSignBackend.cc][pop-nss]).
- **Padding.** `getCheckedSignature` trims `/Contents` to the outer DER length, so zero padding, or any other trailing bytes, is ignored ([Form.cc][pop-form]).
- **A gap it leaves (inference, not tested).** pdfsig checks neither `a = 0` nor the gap contents. A Signature Wrapping file whose relocated second range ends at the end of the file would still print "Total document signed".
- **Use in CI.** `pdfsig` confirms that the CMS verifies and that nothing was appended. It does not show that the file was untampered.

### 4.3 pyHanko: coverage, difference analysis, modification levels

**Coverage** (`SignatureCoverageLevel`, [status.py][ph-status]). The docstring says coverage "does *not* pass judgment on whether uncovered updates are legitimate".
- `UNCLEAR`: "unclear and/or disconnected … usually a bad sign".
- `CONTIGUOUS_BLOCK_FROM_START`: the byte range is fine, but it does not end at a revision boundary.
- `ENTIRE_REVISION`: "covers the entire revision in which it occurs, but incremental updates may have been added later … caution is required".
- `ENTIRE_FILE`.

**Modification levels** (`ModificationLevel`, [policy_api.py][ph-policy-api]): "the empirical judgment", as opposed to the signer's DocMDP policy.
- `NONE`: "byte-for-byte unchanged".
- `LTA_UPDATES`: DSS updates and document timestamps. "Adding form fields is permissible at this level, but only if they are signature fields."
- `FORM_FILLING`: "extra signatures and updates to form field values or their appearance streams".
- `ANNOTATIONS`: "currently unused by the default diff policy, and modifications to annotations other than those permitted to fill in forms are treated as suspicious".
- `OTHER`: "This always invalidates the corresponding signature, irrespective of cryptographical integrity or /DocMDP settings."

**How the diff works** (`StandardDiffPolicy`, [policies.py][ph-policies]):
- **Reject by default.** Every object number in the new revision's xref must be "explained" by a rule. Unexplained entries raise `SuspiciousModification`, which counts as `OTHER`.
- **Freeing is rejected.** Freeing any object that existed before signing is rejected by default (`reject_object_freeing=True`). This covers Shadow Hide via freeing and Hide-and-Replace v2.
- **Overridden objects must be cleared on every path.** For an object that existed in the signed revision, every path from the trailer to it in the old revision must be approved by a rule (`old_usages_to_clear`). This covers Hide-and-Replace v1, where an existing object number is redirected.
- **Harmless leftovers are ignored.** New orphaned objects and byte-identical overrides are ignored by default.
- **Each later revision is diffed separately against the signed revision.** The reason given: "The effect of intermediate updates may not be detectable anymore in the most recent version".
- **Default rules:**
  - Catalog changes (only `/AcroForm`, `/DSS`, `/Extensions`, `/Metadata`, `/MarkInfo` and `/Version` may change).
  - Info dictionary, xref streams, object streams, DSS, XMP metadata.
  - Form updates: signature field creation, signature field fill, generic field value changes.
- **Hybrid-reference files** are rejected in strict mode ([pdf_embedded.py][ph-embedded]).

**How the result is judged against DocMDP and FieldMDP** ([pdf_embedded.py][ph-embedded]):
- **Where P comes from:** the signature's `/Reference` DocMDP `TransformParams`. If that is missing, the field's `/Lock /P` (PDF 2.0 SigFieldLock).
- **The rule:** `docmdp_ok = not (level == OTHER or level.value > P)`. With `MDPPerm` NO_CHANGES=1, FILL_FORMS=2, ANNOTATE=3 ([fields.py][ph-fields]), this means:
  - P=1 allows only `LTA_UPDATES`;
  - P=2 also allows `FORM_FILLING`;
  - P=3 is "not supported" by the default policy (a warning is logged).
- **FieldMDP:** a change to a locked field raises `SuspiciousModification`. Updates that are only valid after an approval signature are rejected under a certification signature.
- **The single verdict.** `bottom_line` includes `docmdp_ok`. But when the diff is skipped and coverage is `ENTIRE_REVISION`, the modification level is `None` and `bottom_line` can still be `True` ([status.py][ph-status]). A single verdict hides later updates in that case.
- **The summary string keeps the facts:** `UNTOUCHED`, `EXTENDED_WITH_FORM_FILLING`, `ACCEPTABLE_MODIFICATIONS`, `ILLEGAL_MODIFICATIONS`, `NONSTANDARD_COVERAGE`.

### 4.4 EU DSS

- **Object modification detection** (since DSS 5.10). Changes after a signature's revision fall into four categories ([cookbook][dss-cookbook], [PdfObjectModifications.java][dss-mods]):
  - "Extension change" (DSS, document timestamp);
  - "Signature or Form fill";
  - "Annotation creation change";
  - "Undefined change … It is recommended to investigate the modification in details".

  Matching policy constraints: `DocMDP`, `FieldMDP`, `SigFieldLock`, `FormFillChanges`, `AnnotationChanges`, `UndefinedChanges`.
- **"Shadow attack detection".** The cookbook says: "There is no known algorithm to detect the malicious change with 100% guarantee." DSS adds three checks:
  - a page-count difference;
  - annotation overlap;
  - a "visual difference" between the signed revision and the final document, excluding new annotations (this one renders pages).
- **Default policy levels** ([constraint.xml][dss-policy]):
  - FAIL: `ByteRange`, `PdfSignatureDictionary`, `PdfPageDifference`.
  - WARN only: `ByteRangeCollision`, `PdfAnnotationOverlap`, `PdfVisualDifference`, `DocMDP`, `FieldMDP`, `SigFieldLock`, `UndefinedChanges`.
- **So with default settings,** DSS reports a DocMDP violation as a warning next to a passing signature. The judgment is left to the policy.

### 4.5 iText (for comparison)

`DocumentRevisionsValidator` ([source @ 9.8.0][it-drv-980]):
- **Order of checks:** after the first signed revision, it diffs each revision against the previous one.
- **Default level:** without DocMDP, the permission level is `ANNOTATION_MODIFICATION`. With DocMDP, P=1/2/3 maps to `NO_CHANGES_PERMITTED` / `FORM_FIELDS_MODIFICATION` / `ANNOTATION_MODIFICATION`.
- **Certification after approval:** a certification signature after an approval signature is `INDETERMINATE`.
- **Violations** are reported as INVALID items such as `PAGE_MODIFIED`.

### 4.6 Summary: how later updates are judged

| | pdfsig | pyHanko (default) | EU DSS (default) | iText |
|---|---|---|---|---|
| Diffs later revisions | No | Each one vs the signed revision | Changes after the signature's revision | Each one vs the previous one |
| No DocMDP (approval only) | – | Form filling and new signatures allowed; annotations → `OTHER` | Categorised; undefined changes WARN | Annotations allowed |
| P=1 | – | Only DSS / document timestamps | DocMDP check, WARN | No changes |
| P=2 | – | + form filling, signing | WARN | Form fields |
| P=3 | – | Not supported (annotations → `OTHER`) | WARN | Annotations |
| Result of a violation | – | `docmdp_ok = False`, `bottom_line = False` | Warning | INVALID item |

The four tools disagree on most rows. That supports reporting facts and leaving the verdict to the caller.

---

## 5. Certificate chain, validation time and revocation

### 5.1 Where validation data lives

- **Inside the CMS:**
  - The `certificates` set.
  - The **adbe-revocationInfoArchival** signed attribute (OID 1.2.840.113583.1.1.8). It is a `SEQUENCE { crl [0] …, ocsp [1] …, otherRevInfo [2] … }` ([ISO 32000-1][iso32000-1] §12.8.3.3.2). "Since revocation information is a signed attribute, it must be obtained before the computation of the digital signature."
  - [EN 319 142-1 V1.3.1][etsi-142-1] does not mention this attribute (I searched for "revocation", "adbe" and "archival"). PAdES puts validation data in the DSS instead.
- **In the document: the DSS dictionary** in the catalog ([EN 319 142-1][etsi-142-1] §5.4.2):
  - `/Certs`, `/CRLs` and `/OCSPs`: arrays of streams with DER certificates, CRLs and OCSP responses.
  - `/VRI`: per-signature dictionaries. For ISO 32000-1 documents the key is "the base-16-encoded (uppercase) SHA1 digest of the signature".
  - The new V1.3.1 says: "For ISO 32000-1 extensions, the VRI dictionary should not be used" (§6.3 requirement v).
  - DSS updates come in later revisions, and they are the exempt updates from section 1.
- **Timestamps:** a `signature-time-stamp` unsigned attribute (an RFC 3161 token over the signature value), or a later `/DocTimeStamp` revision (B-LTA).
- **PDF 2.0 signatures:** EN 319 142-1 §5.4.4 says ISO 32000-2's generic validation rules (§12.8.3.4.5–12.8.3.4.8) "shall not be used". "The requirements of ETSI EN 319 102-1 shall take precedence."

### 5.2 Which validation time

- **ETSI EN 319 102-1 V1.4.1** ([EN 319 102-1][etsi-102-1]):
  - The basic process returns "the validity of the signature at current time" (§5.3.3).
  - The process for signatures with time (§5.5.4) starts with *best-signature-time* = the current time, or a time the caller supplies.
  - It then lowers best-signature-time to the generation time of each valid signature timestamp.
  - A revocation after best-signature-time does not, by itself, fail the signature. A revocation before it leaves the result INDETERMINATE (`REVOKED_NO_POE`).
  - The claimed signing time "is (in general) not coming from a trusted source and therefore has only prima facie value as date of signing".
- **pyHanko:** "By default, pyHanko's point-in-time validation requires OCSP responses and CRLs to be valid at the time of signing." `--retroactive-revinfo` emulates Acrobat by treating revocation data "as valid infinitely far back into the past" ([CLI docs][ph-cli-doc]).
- **EU DSS:** revocation freshness is "not checked … by default", because ETSI's freshness of 0 would fail every signature without a timestamp ([cookbook][dss-cookbook]).
- **pdfsig:** validates at the current time (4.2).
- **For PdfOmnibus:**
  - Use the timestamp's generation time when a signature timestamp verifies and its TSA chains to a trusted root.
  - Otherwise use the current time.
  - Report `/M` and the CMS `signingTime` attribute as claims only. PAdES B-B requires at least one of them, and both must agree if present ([EN 319 142-1][etsi-142-1] §6.3 g).

### 5.3 What .NET can and can't do

**CMS** (System.Security.Cryptography.Pkcs):
- **`CheckSignature(true)`.** On a detached `SignedCms` built over the byte-range bytes, it verifies the signature and the signed attributes, including the message digest ([docs][ms-checksig]).
- **`CheckSignature(false)` is not usable for PDF.** It builds a chain with **system** roots, `RevocationMode.Online`, `ExcludeRoot` and the current time, and accepts any certificate whose key usage allows digital signature or non-repudiation ([SignerInfo.cs][rt-signerinfo]). None of these choices can be configured.
- **Trailing bytes. (tested)** `SignedCms.Decode` accepted a DER SignedData followed by 64 zero bytes, and also one followed by `0x41 0x42`. Both then passed `CheckSignature(true)`. Tested with System.Security.Cryptography.Pkcs 10.0.15 on Windows. The validator must therefore check that only `0x00` follows the outer DER length.
- **No signed attributes. (tested)** A `CmsSigner` with no attributes produced a SignerInfo with no signed attributes, and it verified. PAdES requires content-type `id-data`, message-digest and ESS signing-certificate(-v2) ([EN 319 142-1][etsi-142-1] §6.3 c, e). The validator must check that they are present.
- **ESS signing-certificate-v2 is not checked (inference).** `SignerInfo.cs` never refers to ESS signing-certificate attributes, so it does not check that the ESSCertIDv2 hash matches the signer certificate ([SignerInfo.cs][rt-signerinfo]). The validator must compare the hash itself.

**Timestamps:**
- **What `Rfc3161TimestampToken.VerifySignatureForSignerInfo` checks:**
  - the message imprint against the signer's signature value;
  - the TSA's ESS certificate ID;
  - the TSA certificate's validity at the token's time;
  - a single critical `id-kp-timeStamping` EKU.
- **What it doesn't check:** it builds no chain; the file has no `X509Chain` ([Rfc3161TimestampToken.cs][rt-tst]). Build the TSA chain separately.

**Chain building (`X509Chain`):**
- **Custom roots.** `TrustMode = X509ChainTrustMode.CustomRootTrust`: "the CustomTrustStore will be used instead of the default root trust" (.NET 5+) ([X509ChainTrustMode][ms-trustmode]).
- **Other useful settings.**
  - `ExtraStore`: for the CMS certificates and DSS `/Certs`.
  - `DisableCertificateDownloads`: stops AIA fetches.
  - `VerificationTime` ([X509ChainPolicy][ms-chainpolicy]).
- **`VerificationTime` and revocation.** The time is used for certificate validity. "On Windows, this property may also be used to determine the revocation status" ([VerificationTime][ms-vtime]). The underlying Windows API says: "the time does not affect trust list, revocation, or root store checking … a certificate revocation list (CRL), itself, must be valid at the current time" ([CertGetCertificateChain][ms-certgetchain]).
- **Revocation modes.** `RevocationMode.Offline`: "Revocation checks can only be performed with cached revocation data" ([X509RevocationMode][ms-revmode]).
- **No way to pass the PDF's CRLs or OCSP responses.**
  - No public API takes CRL or OCSP objects.
  - On Linux the cache is .NET's own disk cache, keyed by distribution point ([OpenSslCrlCache.cs][rt-crlcache]). On Windows it is the CryptoAPI URL cache.
  - An API proposal for CRL parsing and validation is open with milestone "Future". Its own example uses `RevocationMode.NoCheck` and Bouncy Castle for the CRL ([dotnet/runtime#122337][rt-122337]).
  - **Conclusion (inference from the API surface):** offline revocation from embedded data is not possible through `X509Chain`.

**What revocation would need:**
- Parse CRLs and `BasicOCSPResponse` with `System.Formats.Asn1`.
- Verify their signatures, OCSP responder authorisation, `thisUpdate`/`nextUpdate` and serial numbers.
- Apply the ETSI time rules.

That is a project of its own.

---

## 6. Checks a conservative validator must make

**Hard** marks the checks that are hard to get right, with the reason.

**A. File and revision structure**

1. **Split the file into revisions from the end:** `startxref` → xref section or stream → trailer `/Prev` → previous `startxref`. Each revision ends at `startxref`, a number, and `%%EOF` at the start of a line, followed only by EOL and whitespace.
   - **Hard:** xref streams, hybrid-reference files (`/XRefStm`) and linearized files (the first-page xref counts as an update, ISO Annex F) all complicate this. iText had two bypasses here in 2026 (section 3).
2. **Every byte of the file must belong to a revision.** Each update must be well-formed: an xref, a trailer whose `/Prev` points at the previous revision's xref, `startxref` and `%%EOF`. No non-whitespace data may follow the last `%%EOF`. If the parser had to repair anything, report that and treat later changes as unknown.
   - **Hard for PdfOmnibus:** its lenient parser repairs damaged files, and that repair is exactly what ISA variants 2–4 rely on. Validation must parse in strict mode, or at least record every repair.
3. **Reject duplicate object numbers within one xref section** (ISO 32000-1 §7.5.4) and overlapping `/Index` ranges in xref streams. Flag hybrid-reference files ([GHSA-2gpw][ph-ghsa-2gpw]).

**B. Signature dictionary and byte range**

4. **Check the signature dictionary.** The field's `/V` must be a dictionary with `/Type /Sig` (or `/DocTimeStamp`), a supported `/SubFilter`, and **direct** `/ByteRange` and `/Contents` ("all values in the signature dictionary shall be direct objects"). Anything missing or malformed means "not verified" (USF).
5. **Check the `/ByteRange` numbers.** It must be exactly four non-negative integers `[0 b c d]` with `b > 0`, `c > b`, `d > 0`, and `c + d ≤ file length` (USF, SWA).
6. **The gap `[b, c)` must be exactly this dictionary's `/Contents` token:**
   - byte `b` is `<`;
   - byte `c − 1` is `>`;
   - only hex digits in between, with no whitespace;
   - the decoded bytes equal the parsed `/Contents` value;
   - the parser's offset for that value token equals `b`.

   This stops SWA and [GHSA-639c][ph-ghsa-639c].
   - **Hard:** the parser must expose byte offsets of parsed tokens, and the dictionary must be the one found *in the signed revision*.
7. **`c + d` must equal the end of one of the revisions from check 1.** That is the signed revision. The `startxref` there must point at that revision's xref, and all xref data of that revision and earlier ones must lie inside `[0, c + d)` (ISA; pyHanko's coverage check).
8. **The signature dictionary and its field must be defined in the signed revision and not overridden later.** No other field may reference the same signature dictionary ([GHSA-pgw3][ph-ghsa-pgw3]; DSS `PdfSignatureDictionary`).
9. **Report coverage as one of:** whole file (`c + d` = file length); whole revision, with N later revisions; or unclear.

**C. CMS**

10. **Decode `/Contents` as DER `SignedData`.**
    - Only `0x00` may follow the outer DER length. `SignedCms.Decode` accepts junk there **(tested)**.
    - Exactly one `SignerInfo` (PAdES §4.1 a).
    - No encapsulated content ("No data shall be encapsulated", ISO 32000-1 §12.8.3.3.1).
11. **Verify the signature.** Hash `[0, b) ‖ [c, c + d)` with the SignerInfo's digest algorithm, check it against the message-digest attribute, and verify the signature with `CheckSignature(true)`.
12. **For `ETSI.CAdES.detached`, check the signed attributes:** content-type `id-data`, message-digest and ESS signing-certificate-v2 must be present. The ESSCertIDv2 hash must match the signer certificate. .NET does not check this (inference).
13. **Report the digest and signature algorithms.** Flag MD5 and SHA-1, which PAdES forbids for new signatures under ISO 32000-2 ([EN 319 142-1][etsi-142-1] §4.1 b).

**D. Changes after signing**

14. **Compare each later revision with the signed revision, one revision at a time.** List objects added, changed (by *resolved* value, not raw bytes) and freed.
    - **Hard:** you need to resolve objects inside object streams, compare objects deeply, and follow every path to a re-pointed object number (Hide-and-Replace). Identical re-definitions are harmless but must still be noticed. pyHanko's code shows how much work this is.
15. **Classify each change:** DSS/VRI or document timestamp; new signature field plus signature; form field value or appearance; annotation; page content, page tree, font, catalog or other.
    - **Hard, and policy:** the tools disagree (4.6). The certification attacks show that "allowed" categories can still change what the reader sees. Appearance-only changes to a field whose value stays the same are Shadow "Replace via overlay" (inference).
16. **Read the permissions:** DocMDP `P` from the certification signature's `/Reference` (the default is 2) and `/Perms /DocMDP`; FieldMDP locked fields; PDF 2.0 `/Lock /P`. The certification signature must be the first signature. Report whether the classified changes fit the permissions.
    - **Hard:** the interplay between several signatures and their locks.
17. **Report the structural signs of Shadow attacks as facts:**
    - objects freed after signing;
    - object numbers re-pointed to bodies that already sat in the signed bytes;
    - object bodies inside the signed revision that its xref doesn't reference;
    - new `FontFile` streams.
18. **For each annotation or signature field added after a certification signature, report:** subtype (flag a missing or unknown `/Subtype`), page, `/Rect`, and whether a new signature field's `/V` is missing or doesn't verify (EAA, SSA).

**E. Certificates, time and revocation**

19. **Build the chain** with `CustomRootTrust` against roots the caller supplies. Use the CMS certificates and DSS `/Certs` as `ExtraStore`, set `DisableCertificateDownloads = true`, and use `RevocationMode.NoCheck` until revocation is implemented. Report chain status per element.
20. **Choose the validation time.** If a signature timestamp is present, verify it (`VerifySignatureForSignerInfo` plus a TSA chain with the timestamping EKU) and use its generation time. Otherwise use the current time. Always report which source the time came from.
21. **Check key usage** (digital signature or non-repudiation, as .NET's own check does). Check EKU only if a policy asks for it.
22. **Revocation.** List what is embedded: CRLs and OCSP responses in adbe-revocationInfoArchival, in the DSS, and in VRI. Report "revocation not checked" until it is implemented.
    - **Hard:** there is no .NET API for this. It needs ASN.1 parsing, CRL and OCSP signature checks, responder authorisation, freshness rules, and the ETSI time rules. On Windows, CRL validity is always judged against the current time.

---

## 7. Recommended scope for PdfOmnibus

### Implement now

- **Signature enumeration:** read every signature field in the latest revision (`/FT /Sig` with `/V`), including `/DocTimeStamp`.
- **Checks 1–14, 17 and 19–21.** In short: structural revision splitting, byte range and gap checks, CMS verification with the padding and attribute checks, an object-level diff of each later revision, and a chain built to caller-supplied roots at a reported time.
- **Signature timestamps:** verify the timestamp token, because PdfOmnibus already writes B-T.
- **Classification (check 15):** put changes in coarse buckets (DSS/timestamp, signature field, form field, annotation, other) and list the object numbers and types. Do not try to rule on P=2 or P=3 beyond saying which buckets occurred.
- **DocMDP (check 16):** read and report `P`. The only rule worth evaluating now is "P=1 and any change other than DSS/document timestamp". It is unambiguous.

### Report as facts, not as one verdict

Per signature:
- `ByteRangeWellFormed` (+ reason), `GapIsOwnContents`, `DigestMatches`, `SignatureVerifies`. These are integrity facts. If any of them is false, the signature is broken, and saying so is a fact, not a judgment.
- `Coverage`: `WholeFile` | `WholeRevision` | `Unclear`, plus `SignedRevision` (k of n) and `RevisionsAfter` (N).
- For each later revision:
  - objects added, changed and freed, with type (page, content stream, annotation and its subtype, field and its `/FT`, font, DSS, metadata…);
  - structure issues (repaired, duplicate xref entry, trailing data).
- `Certification`: P and FieldMDP locks, if any. "Changes beyond P=1": yes/no.
- `Signer`: subject, SubFilter, digest algorithm, whether the ESS binding matches, signed attributes present.
- `Timestamp`: present, verified, generation time, TSA subject.
- `Chain`: only if the caller supplied roots. Status per element, the time used, and its source (timestamp or now).
- `Revocation`: `NotChecked`, plus counts of embedded CRLs and OCSP responses and where they sit.

If a convenience property is wanted, give it a narrow name that says what it means, for example `IntactAndUnchangedSinceSigning` (integrity facts true and coverage `WholeFile`). Avoid `IsValid`. pyHanko's `bottom_line` shows the risk: it can be `True` while later updates went unreviewed (4.3).

### Leave for later

- **Revocation checking:** CRL and OCSP parsing and verification (5.3).
- **LTV:** using the DSS and VRI as proof of existence, and PAdES-LTA chains.
- **Full DocMDP P=2 and P=3 policy,** FieldMDP enforcement on form field values, and seed values.
- **Visual difference and annotation-overlap checks** (DSS does these by rendering, which PdfOmnibus cannot do).
- **Encrypted documents, and PAdES profile conformance checks.**

---

## 8. Tampered fixtures

How to build them:
- **Byte patches:** build each fixture in the test from a PdfOmnibus-signed sample, using byte patches (the same length, so offsets stay valid) or a hand-written appended update.
- **Certification fixtures** (#13–14) need a DocMDP signature. PdfOmnibus's signer does not write one yet (`src/PdfOmnibus/Signatures` has no DocMDP code). Either add `/Reference` DocMDP to the signer, or check in files made with pyHanko.

| # | Fixture | Attack | Expected report |
|---|---|---|---|
| 0 | Untouched signed file (and one signed in an incremental update) | Control | All integrity facts true; coverage `WholeFile`; 0 revisions after |
| 1 | `/ByteRange` removed; `null`; `[]`; three ranges; negative value; `a ≠ 0` | USF | `ByteRangeWellFormed = false`, not verified |
| 2 | `/Contents` empty, `<00>`, or a literal string | USF | Not verified |
| 3 | One byte flipped inside `[0, b)` | Basic integrity | `DigestMatches = false` |
| 4 | `c` moved, with objects and an xref in the enlarged gap | SWA v1 | `GapIsOwnContents = false` |
| 5 | `[0 0 c b+d]` with both signed parts moved | SWA v2 | `ByteRangeWellFormed = false` |
| 6 | Hex hole rewritten as a same-width literal string, plus an appended update | pyHanko GHSA-639c | `GapIsOwnContents = false` |
| 7 | Junk bytes after the DER inside `/Contents` (not zeros) | CMS padding | Not verified (padding check) |
| 8 | Well-formed update replacing the page content stream | ISA v1 | `WholeRevision`, 1 revision after, changed content stream listed |
| 9 | Update with new objects and an empty xref; with no xref or trailer; with a trailer only | ISA v1–v3 | Structure issue: bytes outside any well-formed revision, or repair needed |
| 10 | `%%EOF` inside the attacker's trailer string or a comment; data with no `startxref` after the last `%%EOF` | iText DEVSIX-10338 | Revisions split correctly and the change listed; trailing data reported |
| 11 | Update adding `<< /Linearized 1 >>` plus a page change | iText DEVSIX-10280 | Change listed; revision count not merged |
| 12 | Update whose xref lists the content object twice, changed body first | pyHanko GHSA-2gpw | Duplicate-xref structure issue |
| 13 | Signed file with an overlay; update frees the overlay, or redefines it as `/Metadata` | Shadow Hide | Freed or changed object listed |
| 14 | Two bodies for object N in the signed bytes; update with only an xref pointing N at the hidden body | Shadow Hide-and-Replace | Object N listed as changed; unreferenced body in signed revision reported |
| 15 | Update with a new embedded font replacing the old one | Shadow Replace via overwrite | Font and font file listed as changed |
| 16 | P=3 certified; FreeText annotation added; and a copy with `/Subtype` removed | EAA | Annotation added; missing subtype flagged |
| 17 | P=2 certified; new signature field with an appearance; and a copy with `/V` pointing nowhere | SSA | New signature field listed; `/V` not verifiable flagged |
| 18 | New field whose `/V` points at the existing signature dictionary | pyHanko GHSA-pgw3 | Same `/V` on two fields flagged |
| 19 | P=1 certified, then any update (and a DSS-only update as control) | DocMDP | "Changes beyond P=1" = yes (no for DSS only) |
| 20 | Signature timestamp with a changed message imprint; signer outside the supplied roots | Time and trust | Timestamp not verified; chain status untrusted |

---

## 9. Unverified or open items

1. **How the two iText bypasses worked** (sections 3.1 and 3.2) is my reading of the fix commits and their tests. The release notes give one line each, and there is no advisory.
2. **ISO 32000-2:** I did not have the text. PDF 2.0 statements come from ETSI EN 319 142-1 V1.3.1 and pyHanko.
3. **ETSI EN 319 142-1 V1.3.1 is dated 2026-11,** so tools may still follow V1.2.1. I did not compare the versions.
4. **pdfsig and Signature Wrapping:** that pdfsig would print "Total document signed" for a SWA file is inferred from the code, not tested.
5. **Replace via overlay in pyHanko:** I did not check whether pyHanko's `FORM_FILLING` level accepts appearance-only changes to a field whose value is unchanged.
6. **DSS internals:** I read the categories and checks, not the code that finds object differences.
7. **CVE pages:** the 2018–2021 CVE IDs come from the papers' reference lists and disclosure letters. I did not open each CVE page.
8. **.NET behaviour:** `SignedCms.Decode` accepting trailing bytes was tested with 10.0.15 on Windows only. The cache-only behaviour of `RevocationMode.Offline` comes from the docs and the Linux source, not from a test.
9. **ESS signing-certificate check in .NET:** that `SignerInfo.CheckSignature` ignores ESS signing-certificate attributes is inferred from the absence of any reference in `SignerInfo.cs`.

---

## 10. Method

- **Papers:** downloaded from pdf-insecurity.org and read as text (`pdftotext`).
- **iText:** release notes and the two fix commits via the GitHub API. The vulnerable code was checked at tags 8.0.4, 8.0.5, 9.0.0 and 9.8.0.
- **pyHanko:** source at `master`, and advisories via the GitHub API.
- **poppler:** `pdfsig.cc`, `Form.cc` and `NSSCryptoSignBackend.cc` from GitLab `master`.
- **EU DSS:** source, cookbook and default policy from GitHub `master`.
- **Standards:** ISO 32000-1 (Adobe's free copy), ETSI EN 319 142-1 V1.3.1 and EN 319 102-1 V1.4.1 from etsi.org.
- **.NET:** Microsoft Learn API pages and dotnet/runtime source. One test program, a file-based `dotnet run app.cs` with System.Security.Cryptography.Pkcs 10.0.15, checked `SignedCms.Decode` with trailing bytes.
- **Advisory searches:** GitHub security advisories for itext-java, itext-dotnet and pyHanko; the GitHub Advisory Database; the NVD API.

<!-- Link definitions -->
[ccs19]: https://www.pdf-insecurity.org/download/paper-pdf-signatures-ccs2019.pdf
[ccs19-doi]: https://doi.org/10.1145/3319535.3339812
[pi-sig]: https://www.pdf-insecurity.org/signature/signature.html
[pi-isa]: https://www.pdf-insecurity.org/signature/isa.html
[pi-swa]: https://www.pdf-insecurity.org/signature/swa.html
[ndss21]: https://www.pdf-insecurity.org/download/Shadow_Attacks__Hiding_and_Replacing_Content_in_Signed_PDFs.pdf
[ndss21-doi]: https://dx.doi.org/10.14722/ndss.2021.24117
[pi-shadow]: https://www.pdf-insecurity.org/signature-shadow/shadow-attacks.html
[sp21]: https://www.pdf-insecurity.org/download/pdf-certification/paper.pdf
[it-rel-list]: https://github.com/itext/itext-dotnet/releases
[it-rel-net]: https://github.com/itext/itext-dotnet/releases/tag/9.8.1.1
[it-rel-java]: https://github.com/itext/itext-java/releases/tag/9.8.1
[it-rel-806]: https://github.com/itext/itext-java/releases/tag/8.0.6
[it-adv]: https://github.com/itext/itext-java/security/advisories
[it-fix-lin]: https://github.com/itext/itext-java/commit/d607f5aceff2e1b10faa50ee6092aa3c034428f5
[it-fix-eof]: https://github.com/itext/itext-java/commit/19b048407214a94f410624c1de20266b29739690
[it-drv-980]: https://github.com/itext/itext-java/blob/9.8.0/sign/src/main/java/com/itextpdf/signatures/validation/DocumentRevisionsValidator.java
[it-drv-805]: https://github.com/itext/itext-java/blob/8.0.5/sign/src/main/java/com/itextpdf/signatures/validation/v1/DocumentRevisionsValidator.java
[it-rr-804]: https://github.com/itext/itext-java/blob/8.0.4/kernel/src/main/java/com/itextpdf/kernel/pdf/PdfRevisionsReader.java
[ph-embedded]: https://github.com/MatthiasValvekens/pyHanko/blob/master/pkgs/pyhanko/src/pyhanko/sign/validation/pdf_embedded.py
[ph-policies]: https://github.com/MatthiasValvekens/pyHanko/blob/master/pkgs/pyhanko/src/pyhanko/sign/diff_analysis/policies.py
[ph-policy-api]: https://github.com/MatthiasValvekens/pyHanko/blob/master/pkgs/pyhanko/src/pyhanko/sign/diff_analysis/policy_api.py
[ph-status]: https://github.com/MatthiasValvekens/pyHanko/blob/master/pkgs/pyhanko/src/pyhanko/sign/validation/status.py
[ph-fields]: https://github.com/MatthiasValvekens/pyHanko/blob/master/pkgs/pyhanko/src/pyhanko/sign/fields.py
[ph-diff-doc]: https://docs.pyhanko.eu/en/latest/lib-guide/validation/diff-analysis.html
[ph-cli-doc]: https://docs.pyhanko.eu/en/latest/cli-guide/validation.html
[ph-ghsa-639c]: https://github.com/MatthiasValvekens/pyHanko/security/advisories/GHSA-639c-rx63-qgmx
[ph-ghsa-2gpw]: https://github.com/MatthiasValvekens/pyHanko/security/advisories/GHSA-2gpw-4g6f-fwm2
[ph-ghsa-pgw3]: https://github.com/MatthiasValvekens/pyHanko/security/advisories/GHSA-pgw3-hgpw-27xc
[pop-pdfsig]: https://gitlab.freedesktop.org/poppler/poppler/-/blob/master/utils/pdfsig.cc
[pop-form]: https://gitlab.freedesktop.org/poppler/poppler/-/blob/master/poppler/Form.cc
[pop-nss]: https://gitlab.freedesktop.org/poppler/poppler/-/blob/master/poppler/NSSCryptoSignBackend.cc
[dss-br]: https://github.com/esig/dss/blob/master/dss-pades/src/main/java/eu/europa/esig/dss/pades/validation/ByteRange.java
[dss-svc]: https://github.com/esig/dss/blob/master/dss-pades/src/main/java/eu/europa/esig/dss/pdf/AbstractPDFSignatureService.java
[dss-utils]: https://github.com/esig/dss/blob/master/dss-pades/src/main/java/eu/europa/esig/dss/pades/PAdESUtils.java
[dss-pdfbox]: https://github.com/esig/dss/blob/master/dss-pades-pdfbox/src/main/java/eu/europa/esig/dss/pdf/pdfbox/PdfBoxDocumentReader.java
[dss-collision]: https://github.com/esig/dss/blob/master/dss-validation/src/main/java/eu/europa/esig/dss/validation/process/bbb/fc/checks/ByteRangeCollisionCheck.java
[dss-mods]: https://github.com/esig/dss/blob/master/dss-pades/src/main/java/eu/europa/esig/dss/pdf/modifications/PdfObjectModifications.java
[dss-cookbook]: https://github.com/esig/dss/blob/master/dss-cookbook/src/main/asciidoc/_chapters/signature-validation.adoc
[dss-policy]: https://github.com/esig/dss/blob/master/dss-cookbook/src/main/resources/constraint.xml
[iso32000-1]: https://opensource.adobe.com/dc-acrobat-sdk-docs/pdfstandards/PDF32000_2008.pdf
[etsi-142-1]: https://www.etsi.org/deliver/etsi_en/319100_319199/31914201/01.03.01_60/en_31914201v010301p.pdf
[etsi-102-1]: https://www.etsi.org/deliver/etsi_en/319100_319199/31910201/01.04.01_60/en_31910201v010401p.pdf
[ms-checksig]: https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.pkcs.signedcms.checksignature
[ms-chainpolicy]: https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509chainpolicy
[ms-trustmode]: https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509chaintrustmode
[ms-revmode]: https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509revocationmode
[ms-vtime]: https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509chainpolicy.verificationtime
[ms-certgetchain]: https://learn.microsoft.com/en-us/windows/win32/api/wincrypt/nf-wincrypt-certgetcertificatechain
[rt-signerinfo]: https://github.com/dotnet/runtime/blob/main/src/libraries/System.Security.Cryptography.Pkcs/src/System/Security/Cryptography/Pkcs/SignerInfo.cs
[rt-tst]: https://github.com/dotnet/runtime/blob/main/src/libraries/System.Security.Cryptography.Pkcs/src/System/Security/Cryptography/Pkcs/Rfc3161TimestampToken.cs
[rt-crlcache]: https://github.com/dotnet/runtime/blob/main/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/OpenSslCrlCache.cs
[rt-122337]: https://github.com/dotnet/runtime/issues/122337
