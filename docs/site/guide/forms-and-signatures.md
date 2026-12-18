# Forms, signatures and encryption

## Forms

`document.Form` is the document's AcroForm: its fields, by full name. Fields can be created on a page, and filled
in, whether PdfOmnibus or another program made the form.

[!code-csharp[](../../snippets/FormsAndSignatures.cs#create-form)]

[!code-csharp[](../../snippets/FormsAndSignatures.cs#fill-form)]

- **Field types:** text (single line, multi-line, password, comb), check boxes, radio groups, combo and list
  boxes, push buttons and signature fields.
- **Appearances:** setting a value draws the field's appearance, in the field's font where it can show the text,
  so every viewer shows the value; where no font can, PdfOmnibus asks viewers to draw it (NeedAppearances).
- **Other scripts:** for text the field's font and Helvetica can't show, such as Chinese, Japanese, Korean, Greek or
  Cyrillic, add fallback fonts. The first one with every character draws the value, and only the glyphs used are
  embedded. Text that runs right to left or needs shaping (Arabic, Hebrew, Devanagari, Thai) is still left to
  viewers. Fallback fonts aren't saved with the document: add them again after opening it, before setting values or
  flattening.

[!code-csharp[](../../snippets/FormsAndSignatures.cs#fallback-fonts)]
- **Style:** `PdfFieldStyle` sets a new field's font size, colors and border.

## Signatures

`Sign` saves the document with a signature, as an incremental update so earlier signatures stay valid. The
signature is PAdES (B-B, or B-T with a timestamp), or PKCS #7 for older readers.

[!code-csharp[](../../snippets/FormsAndSignatures.cs#sign)]

- **The signer:** `CertificateSigner` signs with a certificate's private key. Implement `ISigner` to sign with a
  key elsewhere: a hardware token, a cloud key vault, a remote signing service.
- **Timestamps:** `PdfSignatureOptions.Timestamper` adds an RFC 3161 timestamp (`HttpTimestamper` asks a
  timestamp authority), which makes the signature PAdES B-T.
- **Certification:** `PdfSignatureOptions.Certification` makes the first signature a certification, saying what
  later changes are allowed: none, filling in the form, or also annotating.

## Verifying signatures

`VerifySignatures` checks every signature the way a careful reader does, and reports rather than judges:

[!code-csharp[](../../snippets/FormsAndSignatures.cs#verify)]

- **Intact:** whether the signed bytes hash to what was signed, and the signature over them verifies.
- **Coverage:** whether the signature covers the whole file, or its revision with updates after it, and what
  each later revision changed (form fields, annotations, signatures, or more), judged against a certification.
- **Trust:** the certificate chain, built to the roots you trust, at the timestamp's time when there is one.
- **Problems:** the attacks the signature research of the past years describes (signature wrapping, incremental
  saving, shadow attacks), each named when found.

Revocation (CRLs and OCSP responses) isn't checked; the report counts what the document carries.

## Encryption

`Encryption` encrypts the document when it is saved: AES-256 (or AES-128), with a password to open it, an owner
password, and what the user may do without it.

[!code-csharp[](../../snippets/FormsAndSignatures.cs#encrypt)]
