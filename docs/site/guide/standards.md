# PDF/A and PDF/UA

PdfOmnibus writes PDF/A-2 and PDF/A-3 (archiving), PDF/UA-1 (accessibility) and ZUGFeRD / Factur-X e-invoices for the documents it creates. Set the level on the
document; saving checks what the standard needs and writes what it asks for. veraPDF, the reference validator,
passes the examples on this page.

## PDF/A

A PDF/A file must stand on its own for decades: every font embedded, colors defined, metadata in XMP, nothing
encrypted or fetched from outside.

[!code-csharp[](../../snippets/Standards.cs#pdfa)]

- **Levels:** `PdfA2b` (the file looks the same anywhere), `PdfA2u` (and its text is Unicode), `PdfA2a` (and
  tagged, as for PDF/UA).
- **PDF/A-3:** `PdfA3b`, `PdfA3u` and `PdfA3a` are the same levels with attachments of any kind
  (`document.Attachments`): an invoice's XML, a drawing's source. Each needs a media type, and PdfOmnibus associates each
  with the document (the catalog's `/AF`); its relationship says how it relates (data, source, alternative). PDF/A-2
  takes only attachments that are PDF/A files themselves.
- **Fonts:** the standard fonts can't be embedded, so PdfOmnibus puts fonts from `FontResolver` in their place, with
  the same widths, so the text stays where it was laid out. Liberation Sans and Serif fit Helvetica and Times.
  PdfOmnibus also checks the fonts that imported pages and form XObjects use. If it cannot safely substitute a missing font,
  for example one with a custom encoding, saving fails. Embed that font in the source before importing the page.
- **Colors:** an sRGB output intent is added.

## Attachments

A PDF can carry files: a table's data, a drawing's source, the XML of an invoice. `Attachments` lists them, and
adds, reads and removes them; a viewer shows them in its attachments panel.

[!code-csharp[](../../snippets/Standards.cs#attachments)]

- **Each file** gets a name, its media type, a description, its dates and a relationship to the document (data,
  source, alternative, supplement).
- **Opened files** keep their attachments, and an incremental save adds only what changed.
- **In PDF/A**, PDF/A-3 takes files of any kind; PDF/A-2 only PDF/A files.

## E-invoices: ZUGFeRD and Factur-X

A hybrid e-invoice is a PDF/A-3 document people read, with the same invoice as XML inside for software to read.
ZUGFeRD (Germany) and Factur-X (France) are the same format; German businesses must receive e-invoices from 2025
and send them by 2028.

[!code-csharp[](../../snippets/Standards.cs#einvoice)]

- **The XML is yours:** PdfOmnibus attaches it, it doesn't write it. It must be UN/CEFACT Cross Industry Invoice (CII)
  XML; its guideline ID (BT-24) names the profile: MINIMUM, BASIC WL, BASIC, EN 16931, EXTENDED or XRECHNUNG.
- **What PdfOmnibus does with it,** as Factur-X 1.07 says:
  - attaches it as `factur-x.xml` (`xrechnung.xml` for XRECHNUNG), text/xml;
  - relates it as Data for MINIMUM and BASIC WL and as Alternative otherwise (France also allows Source or Data);
  - writes the Factur-X properties into the XMP, with the extension schema PDF/A needs to describe them.
- **One invoice per PDF,** and the document must be PDF/A-3 (`PdfA3b`, `PdfA3u` or `PdfA3a`).
- **Reading:** `Invoice` gives an e-invoice's XML and profile back, older ZUGFeRD files included.
- **Validate the XML** with a ZUGFeRD validator, such as Mustang's: PdfOmnibus doesn't check what it says.

## PDF/UA

An accessible file says what its content is (headings, paragraphs, lists, tables, figures), in what order to read
it, and what isn't content at all. Assistive technology reads that structure, not the page.

[!code-csharp[](../../snippets/Standards.cs#pdfua)]

- **The structure tree:** `document.Structure.Root` and the elements you add under it, with standard types (`H1`
  to `H6`, `P`, `L` and `LI`, `Table`, `TR`, `TH`, `TD`, `Figure`, `Link`).
- **Tagging content:** `BeginTag(element)` and `EndTag()` mark what is drawn between them as that element's;
  `BeginArtifact()` marks what isn't content (rules, page numbers, backgrounds).
- **Figures** need `AlternateText`; table header cells can set their scope.
- **The document** needs a title and a language; with `PdfUA` set, saving refuses a document that misses
  something PDF/UA requires, and says what.
