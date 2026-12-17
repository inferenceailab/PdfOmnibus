# Factur-X and ZUGFeRD in PDF/A-3

What a PDF must contain to be a Factur-X / ZUGFeRD hybrid invoice, and what PDF/A-3 requires of the files it embeds.
It informs attachments, PDF/A-3 and Factur-X in PdfOmnibus, which writes PDF/A-2 today (`PdfAConformance.cs`,
`XmpMetadata.cs`). Researched on 2026-12-02; each claim names its source in brackets, listed at the end.

## Versions

- **The specification read:** Factur-X 1.07.2 (ZUGFeRD 2.3.2), 15 November 2024, German edition [FX, p. 1], the joint text of FNFE-MPE and FeRD. Factur-X 1.0.07 is ZUGFeRD 2.3, and the two are technically identical [FX, change log p. 4, 5.3; FX-PR 1.08].
- **Why that copy:** both official download pages hand the package out only after an e-mail form [FNFE; FERD]. The copy read is the specification PDF itself, mirrored by a third party [FX].
- **Newer releases:** 1.07.3 / 2.3.3 (May 2025), 1.08 / 2.4 (in force 15 January 2026), 1.09 / 2.5 (June 2026), 1.09.2 / 2.5.2 (August 2026) [FNFE; FERD; FX-PR 1.08]. The 1.08 and 1.09 press releases name only XML changes (sub-lines, code lists, EXTENDED elements) [FX-PR]. Nothing found changes the PDF side.
- **The PDF side is versioned apart:** `fx:Version` stays 1.0 while Factur-X stays compatible [FX 6.6, p. 34].

## 1. PDF/A-3: embedded and associated files

ISO 19005-3:2012 is sold by ISO. Its clause 6.8 is quoted here as veraPDF's rules quote it [VERA-WIKI, rules 6.8-1 to 6.8-5].

| veraPDF rule | Requirement (quoted) | veraPDF test | Applies to |
|---|---|---|---|
| 6.8-1 | "The MIME type of an embedded file, or a subset of a file, shall be specified using the Subtype key of the file specification dictionary. If the MIME type is not known, the "application/octet-stream" shall be used." | on the embedded file stream: `Subtype != null && /^[-\w+\.]+\/[-\w+\.]+$/.test(Subtype)` | PDF/A-3 |
| 6.8-2 | "The file specification dictionary for an embedded file shall contain the F and UF keys." | `containsEF == false \|\| (F != null && UF != null)` | PDF/A-2 and -3 |
| 6.8-3 | "The file specification dictionary shall contain key AFRelationship of type Name identifying the relationship between the embedded file and the content of the document" | `AFRelationship != null` | PDF/A-3 |
| 6.8-4 | "...indicate the relationship between the embedded file and the PDF document or the part of the PDF document with which it is associated." | `isAssociatedFile == true` | PDF/A-3 |
| 6.8-5 | An embedded file is allowed "provided that the embedded file is compliant with either ISO 19005-1 or this part of ISO 19005." | `isValidPDFA12 == true` | PDF/A-2 only |

- **Where the association lives (6.8-4):** each embedded file's file specification must be in an `AF` array: the catalog's (the whole document), a page's, a marked-content property list's, an XObject's, a structure element's or an annotation's [VERA-WIKI, 6.8-4]. A file only in the `EmbeddedFiles` name tree fails.
- **AFRelationship values:** Source, Data, Alternative, Supplement, Unspecified for PDF/A-3 on PDF 1.7; PDF 2.0 adds EncryptedPayload, FormData and Schema; the default is Unspecified [ARL, FileSpecification.tsv]. veraPDF checks only that the key is there and is a name, not its value [VERA-WIKI, 6.8-3].
- **The MIME type is on the stream:** rule 6.8-1 says "file specification dictionary", but veraPDF tests the embedded file stream (object `EmbeddedFile`), where ISO 32000-1 puts `Subtype` [VERA-WIKI, 6.8-1; ISO32000, Table 45]. The regex rejects parameters such as `text/xml; charset=UTF-8`.
- **Nothing else changes from part 2:** the veraPDF profiles for 3a, 3b and 3u differ from 2a, 2b and 2u only in 6.6.4-2 (`pdfaid:part` must be 3) and in 6.8: rules 1, 3 and 4 added, rule 5 dropped [VERA-PROF, compared rule by rule]. Fonts, color, tagging (A), Unicode (U), metadata and extension schemas are as in PDF/A-2.
- **Custom XMP needs a schema:** every XMP property must be predefined or described by an extension schema (6.6.2.3.1-1). The schema uses `pdfaExtension:schemas` (a Bag), `pdfaSchema:schema`, `namespaceURI`, `prefix` and `property` (a Seq), and per property `pdfaProperty:name`, `valueType`, `category` (external or internal) and `description` (6.6.2.3.3-1 to -10) [VERA-PROF].

What ISO 32000-1 asks of the dictionaries themselves [ISO32000, 7.11.3 Table 44, p. 103-104; 7.11.4 Tables 45-46, p. 105]:

- **File specification:** `Type /Filespec` is required when `EF` is present, and the dictionary must then be indirect. `F` is a string; `UF` a text string (PDFDocEncoding or UTF-16BE with BOM), "recommended if the F entry exists". `EF` maps `F` and `UF` to the embedded file stream. `Desc` is optional, yet "shall be used for files in the EmbeddedFiles name tree".
- **Embedded file stream:** `Type /EmbeddedFile` (optional). `Subtype` is a name holding an RFC 2046 MIME type, and "characters not allowed in names shall use the 2-character hexadecimal code format": `text/xml` is written `/text#2Fxml`. `Params` holds `Size`, `CreationDate`, `ModDate` and `CheckSum` (MD5, 16 bytes), all optional.
- **Name tree:** the catalog's `Names` dictionary maps `EmbeddedFiles` to a name tree of file specifications [7.7.4]; its keys "shall be sorted in lexical order" [7.9.6, Table 36].
- **`AF` in the catalog** is an array, a PDF 2.0 key that PDF/A-3 adds to PDF 1.7 [ARL, Catalog.tsv].
- **A stream dictionary** "shall not contain the F, FFilter, or FDecodeParms keys" (6.1.7.1-3) [VERA-PROF]: the file name belongs in the file specification, not the stream.

## 2. Factur-X 1.0 / ZUGFeRD 2.3 in the PDF

- **The container:** PDF/A-3 at any level; 3a is recommended, for accessibility [FX 6, p. 26]. PDF/A-4f is allowed as an option [FX, BR-HYBRID-02]. Since 1 January 2025 the XML is the invoice in Germany, and PDF/A errors there are only warnings [FX, BR-FX-DE-03].
- **One invoice per PDF:** only one invoice XML may be referenced [FX 6, p. 25]. Other files may come with it (PDF, TXT, GIF, TIFF, JPG, CSV, XML, JSON, XLSX, ODS), with no XMP of their own [FX 6.4, p. 33-34].
- **Document level:** the XML is associated with the whole document, through `AF` in the catalog [FX 6.2.1, p. 27; p. 29], and must also be in the `Names` tree [FX 6.2, p. 27]. One or two `Kids` levels in that tree are allowed [FX, p. 30].
- **MIME type:** "Der MIME-Typ für Factur-X ist grundsätzlich immer text/xml" (always text/xml) [FX 6.2, p. 27].
- **Params:** the stream dictionary "should" have `Params` with at least `ModDate` [FX 6.2, p. 27].
- **File name:** always `factur-x.xml`; the XRECHNUNG reference profile uses `xrechnung.xml` and must not also embed a `factur-x.xml` [FX 6.2, p. 27; 7.7, p. 68].

| Format | XML attachment | XMP namespace URI | Prefix | Version value |
|---|---|---|---|---|
| Factur-X 1.0 = ZUGFeRD 2.1 to 2.5 | `factur-x.xml` | `urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#` | `fx` | `1.0` [FX 6.3.1, p. 30-31] |
| XRECHNUNG profile | `xrechnung.xml` | the same | `fx` | the XRechnung version, example `2p1` [FX 7.7, p. 70] |
| ZUGFeRD 2.0 (legacy) | `zugferd-invoice.xml` | `urn:zugferd:pdfa:CrossIndustryDocument:invoice:1p0#` [FX 6.3.2, p. 31]; Mustang writes `...:2p0#` [MUSTANG, ZUGFeRDExporterFromA3] | `zf` | `2p0` |
| ZUGFeRD 1.0 (legacy) | `ZUGFeRD-invoice.xml` | `urn:ferd:pdfa:CrossIndustryDocument:invoice:1p0#` [MUSTANG] | `zf` | `1.0` [MUSTANG] |

AFRelationship per profile [FX 6.2.2, table p. 29]:

| Profile | France | Germany |
|---|---|---|
| MINIMUM, BASIC WL | Data | Data |
| BASIC, EN 16931, EXTENDED | Alternative, Source or Data | Alternative |
| XRECHNUNG | not used | Alternative |

- **What they mean** [FX 6.2.2, p. 28]: Data when the PDF holds more than the XML (MINIMUM, BASIC WL); Source when the PDF was made from the XML; Alternative when both hold the same invoice. Germany allows only Alternative with BASIC, EN 16931, EXTENDED and XRECHNUNG, and treats MINIMUM and BASIC WL as no invoice [FX 5.3, p. 24-25].
- **What Mustang and ZUGFeRD-csharp write:** Data for MINIMUM and BASIC WL, Alternative otherwise [MUSTANG; ZFCS].

The XMP properties [FX 6.3.1, p. 30-31]:

- **`fx:DocumentType`:** always `INVOICE`.
- **`fx:DocumentFileName`:** the embedded file's name, which "muss mit dem Wert des F-Tags im Wörterbuch der Dateispezifikation übereinstimmen" (must match `/F`): `factur-x.xml`.
- **`fx:Version`:** the version of the XML schema, `1.0`. It should be 1.0 [FX, BR-HYBRID-10].
- **`fx:ConformanceLevel`:** `MINIMUM`, `BASIC WL`, `BASIC`, `EN 16931`, `EXTENDED`, `XRECHNUNG`, with the spaces (BASIC WL without "_" since V1.2 [FX, change log p. 2]). Mustang also accepts `EXTENDED-CTC-FR` [MUSTANG, PDFValidator].
- **The URI:** "Die URN ... des Erweiterungsschemas muss mit dem #-Zeichen enden" (must end with #) [FX, p. 31]. BR-HYBRID-04 prints it without `:invoice`; the table in 6.3.1 and every implementation read have `:invoice` [FX; MUSTANG; ZFCS].
- **Two forms:** child elements, or attributes on `rdf:Description`, are both allowed [FX, p. 31].
- **The schema,** as the sample XMP that comes with the specification gives it [FX, annex 1, "eine beispielhafte xmp Datei"; FX-XMP], with comments left out and indentation normalised. Mustang and ZUGFeRD-csharp write the same structure with other description texts, which are free text [MUSTANG, XMPSchemaPDFAExtensions; ZFCS, PdfMetadataTemplate-2.3.xml]:

```xml
<rdf:Description rdf:about="" xmlns:fx="urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#">
  <fx:ConformanceLevel>BASIC</fx:ConformanceLevel>
  <fx:DocumentFileName>factur-x.xml</fx:DocumentFileName>
  <fx:DocumentType>INVOICE</fx:DocumentType>
  <fx:Version>1.0</fx:Version>
</rdf:Description>
<rdf:Description rdf:about=""
    xmlns:pdfaExtension="http://www.aiim.org/pdfa/ns/extension/"
    xmlns:pdfaSchema="http://www.aiim.org/pdfa/ns/schema#"
    xmlns:pdfaProperty="http://www.aiim.org/pdfa/ns/property#">
  <pdfaExtension:schemas>
    <rdf:Bag>
      <rdf:li rdf:parseType="Resource">
        <pdfaSchema:schema>Factur-X PDFA Extension Schema</pdfaSchema:schema>
        <pdfaSchema:namespaceURI>urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#</pdfaSchema:namespaceURI>
        <pdfaSchema:prefix>fx</pdfaSchema:prefix>
        <pdfaSchema:property>
          <rdf:Seq>
            <rdf:li rdf:parseType="Resource">
              <pdfaProperty:name>DocumentFileName</pdfaProperty:name>
              <pdfaProperty:valueType>Text</pdfaProperty:valueType>
              <pdfaProperty:category>external</pdfaProperty:category>
              <pdfaProperty:description>name of the embedded XML invoice file</pdfaProperty:description>
            </rdf:li>
            <rdf:li rdf:parseType="Resource">
              <pdfaProperty:name>DocumentType</pdfaProperty:name>
              <pdfaProperty:valueType>Text</pdfaProperty:valueType>
              <pdfaProperty:category>external</pdfaProperty:category>
              <pdfaProperty:description>INVOICE</pdfaProperty:description>
            </rdf:li>
            <rdf:li rdf:parseType="Resource">
              <pdfaProperty:name>Version</pdfaProperty:name>
              <pdfaProperty:valueType>Text</pdfaProperty:valueType>
              <pdfaProperty:category>external</pdfaProperty:category>
              <pdfaProperty:description>The actual version of the Factur-X XML schema</pdfaProperty:description>
            </rdf:li>
            <rdf:li rdf:parseType="Resource">
              <pdfaProperty:name>ConformanceLevel</pdfaProperty:name>
              <pdfaProperty:valueType>Text</pdfaProperty:valueType>
              <pdfaProperty:category>external</pdfaProperty:category>
              <pdfaProperty:description>The conformance level of the embedded Factur-X data</pdfaProperty:description>
            </rdf:li>
          </rdf:Seq>
        </pdfaSchema:property>
      </rdf:li>
    </rdf:Bag>
  </pdfaExtension:schemas>
</rdf:Description>
```

- **The hybrid rules** [FX, annex 3.d, BR-HYBRID-01 to -15]: fatal if the extension schema, the URI or the `fx` prefix is wrong, if DocumentType, ConformanceLevel, DocumentFileName or Version is not from its code list, or if the embedded file's name is not. Warnings: a Version other than 1.0, a relationship other than the table's, an attachment name other than `fx:DocumentFileName`, a ConformanceLevel other than the XML's profile.

## 3. The profile in the XML

- **Root element:** `rsm:CrossIndustryInvoice`, namespace `urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100`, with `ram` (`...:ReusableAggregateBusinessInformationEntity:100`), `udt` (`...:UnqualifiedDataType:100`) and `qdt` (`...:QualifiedDataType:100`) [FX 7.2.2, p. 44]. The syntax is UN/CEFACT CII D22B since 1.0.07 [FX, change log p. 4].
- **The profile:** BT-24, `/rsm:CrossIndustryInvoice/rsm:ExchangedDocumentContext/ram:GuidelineSpecifiedDocumentContextParameter/ram:ID` [FX 7.3.1, p. 52]:

| Profile | `ram:ID` (BT-24) | `fx:ConformanceLevel` |
|---|---|---|
| MINIMUM | `urn:factur-x.eu:1p0:minimum` | `MINIMUM` |
| BASIC WL | `urn:factur-x.eu:1p0:basicwl` | `BASIC WL` |
| BASIC | `urn:cen.eu:en16931:2017#compliant#urn:factur-x.eu:1p0:basic` | `BASIC` |
| EN 16931 | `urn:cen.eu:en16931:2017` | `EN 16931` |
| EXTENDED | `urn:cen.eu:en16931:2017#conformant#urn:factur-x.eu:1p0:extended` [FX, change log 1.0.3, p. 2] | `EXTENDED` |
| XRECHNUNG 3.0 | `urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0` [KOSIT] | `XRECHNUNG` |
| XRechnung extension | `...xrechnung_3.0#conformant#urn:xeinkauf.de:kosit:extension:xrechnung_3.0` [KOSIT] | `XRECHNUNG` |

- **XRechnung's version:** 3.0 in KoSIT's schematron, release v2.6.0 of 2 September 2026 [KOSIT, common.sch]. A wrong BT-24 is only a warning there (BR-DE-21).
- **EXTENDED-CTC-FR:** `urn:cen.eu:en16931:2017#conformant#urn.cpro.gouv.fr:1p0:extended-ctc-fr` [MUSTANG, Profiles.java; AKR].
- **ZUGFeRD 1.0 (legacy):** root `rsm:CrossIndustryDocument`, the ID under `rsm:SpecifiedExchangedDocumentContext`, values such as `urn:ferd:CrossIndustryDocument:invoice:1p0:basic` [AKR, get_flavor and get_level; MUSTANG, Profiles.java].

## 4. Validators

- **veraPDF** checks the PDF/A side: rules 6.8 and the extension schema (6.6.2.3) [VERA-PROF]. It is free, GPLv3+ or MPLv2+ [VERA-LIB], with the image `ghcr.io/verapdf/cli` [VERA-APPS]. PdfOmnibus's CI already runs `verapdf/cli:v1.30.4` (`.gitlab-ci.yml`, `tools/validate/verapdf.sh`). It knows nothing of Factur-X: not the file name, the fx values or the relationship's value.
- **Mustang** (Apache-2.0) is the free Factur-X validator [MUSTANG, README].
  - **Getting it:** a self-contained jar, `Mustang-CLI-2.26.0.jar` (25 August 2026, about 59 MB), on the GitHub releases and at `https://www.mustangproject.org/deploy/` [MUSTANG, releases; MUSTANG-CLI]. It needs Java 11 or later (`maven.compiler.release` 11 in the pom).
  - **No Docker image:** the repository has no Dockerfile [MUSTANG, tree], and none was found published. The jar runs in any Java image.
  - **Running it:** `java -Xmx1G -Dfile.encoding=UTF-8 -jar Mustang-CLI-2.26.0.jar --no-notices --action validate --source invoice.pdf`. It exits 0 for a valid file and not 0 otherwise, and writes an XML report to standard output [MUSTANG-CLI].
  - **What it checks** [MUSTANG, PDFValidator.java, ZUGFeRDInvoiceImporter.java]:
    - It runs veraPDF on the PDF, then requires PDF/A-3 (A, B or U); anything else fails with code 23, PDF/A-4f included.
    - It reads `ConformanceLevel`, `DocumentType`, `DocumentFileName` and `Version` from the XMP by local name, in either form, and checks each against a fixed list.
    - It takes the XML from `/Names/EmbeddedFiles` (the root, or one level of `Kids`) by its file name, PDFBox's `getFilename()`, which prefers `UF` and falls back to `F` [PDFBOX]. An XML attachment with another name gives a notice.
    - It validates the XML against the XSD, the EN 16931 schematron and the XRechnung schematron.
    - It does not check the namespace URI (veraPDF checks the extension schema), the `AF` array or the AFRelationship value.
    - **Its exit code isn't enough** (measured with 2.26.0 on 2 December 2026): with a wrong `fx:ConformanceLevel`, the report's PDF part says `invalid` and names the error, yet the overall summary says `valid` and the exit code is 0. PdfOmnibus's CI (`tools/validate/mustang.sh`) fails a file when any part of the report says `invalid`.
- **FNFE-MPE** offers a free online validator for Factur-X, CII and UBL; its page doesn't say what it checks in the PDF [FNFE-VAL]. Uploading a real invoice sends it to a third party.

## 5. What other libraries offer

- **Mustang (Java):** `new ZUGFeRDExporterFromPDFA().load(pdf).setProfile(Profiles.getByName("EN16931")).setXML(bytes)`, then `export(file)`; `setTransaction(invoice)` generates the XML instead, and `attachFile(name, data, mimetype, relation)` adds files. The name, `text/xml`, the relationship and the XMP follow from the profile [MUSTANG, IZUGFeRDExporter, ZUGFeRDExporterFromA3].
- **iText Core (AGPL or commercial):**
  - `PdfFileSpec.createEmbeddedFileSpec(doc, bytes, description, fileDisplay, PdfName mimeType, PdfDictionary params, PdfName afRelationship)` builds the file specification [ITEXT, PdfFileSpec].
  - `PdfDocument.addFileAttachment(key, fs)` adds it to the name tree; `addAssociatedFile(description, fs)` also adds it to the catalog's `AF`, keys the tree by the description, and logs an error without `AFRelationship` [ITEXT, PdfDocument].
  - The pdfInvoice add-on covered ZUGFeRD 1.0; its repository was archived in January 2020 [ITEXT-INV]. iText's 2024 article writes the fx XMP by hand, with `application/xml` and the ZUGFeRD 1.0 namespace under the `fx` prefix, which is not what the specification says [ITEXT-BLOG].
- **PDFBox (Java):** `PDComplexFileSpecification` (`setFile`, `setFileUnicode`, `setFileDescription`), `PDEmbeddedFile` (`setSubtype`) and `PDEmbeddedFilesNameTreeNode`; there is no helper for `AF`, which is set on the COS dictionary [PDFBOX, EmbeddedFiles.java].
- **Aspose.PDF (.NET):** `new FileSpecification(path, description) { MIMEType = "text/xml", Name = "factur-x.xml" }`, `document.EmbeddedFiles.Add(...)`, `document.Convert(..., PdfFormat.ZUGFeRD, ...)`. `FileSpecification.AFRelationship` exists, but the .NET sample leaves it unset [ASPOSE].
- **ZUGFeRD-csharp (.NET, Apache-2.0, on PDFsharp):** `InvoicePdfProcessor.SaveToPdf(target, ZUGFeRDVersion, Profile, ZUGFeRDFormats, sourcePdf, descriptor)`. It writes `Params` (`CheckSum`, `ModDate`, `Size`), `F` and `UF` in `EF`, and `fx:Version` 3.0 for XRechnung, from an XMP template [ZFCS, InvoiceDescriptorPdfSaver.cs].
- **factur-x (Python, BSD):** `generate_from_file(pdf, xml, ..., afrelationship="data", attachments=...)`, with Data as the default relationship [AKR, facturx.py].
- **What they share:** a general call that embeds bytes under a name, MIME type, description and relationship, and a one-call "make this a Factur-X invoice" that derives the name, the relationship and the XMP from the profile.

## For PdfOmnibus

**(a) A general attachment**
- An indirect file specification: `/Type /Filespec`, `/F` and `/UF` (the same name, `UF` as a text string), `/Desc`, `/EF << /F stream /UF stream >>`.
- The stream: `/Type /EmbeddedFile`, `/Subtype` the MIME type as a name (`application/octet-stream` when unknown), `/Params << /Size /CreationDate /ModDate /CheckSum >>`; Flate is fine.
- An entry in `/Names /EmbeddedFiles`, keyed by the file name, keys unique and sorted.
- In a PDF/A-2 document only PDF/A-1 or PDF/A-2 files may be embedded (6.8-5): refuse anything else, or ask for PDF/A-3.

**(b) A PDF/A-3 associated file**
- All of (a), with `/AFRelationship` on every file specification that has `EF`, file attachment annotations included.
- Each one in an `AF` array: the catalog's for the document, or a page's, an annotation's or a structure element's.
- `pdfaid:part` 3; the rest as for 2a, 2b and 2u.

**(c) A Factur-X / ZUGFeRD invoice**
- PDF/A-3 (a, b or u) with exactly one invoice XML as in (b), at the document level.
- The XML as `factur-x.xml` (`xrechnung.xml` for XRECHNUNG), `/Subtype /text#2Fxml`, `Params` with `ModDate`.
- The relationship from the profile: Data for MINIMUM and BASIC WL, Alternative otherwise; France also allows Source or Data.
- The four fx properties and their extension schema in the document's XMP.
- BT-24 in the XML gives the profile, so `fx:ConformanceLevel` and the file name need not be asked of the caller.

**Easy to get wrong**
- **The MIME type is a name:** `/text/xml` written raw is two names; it must be `/text#2Fxml`, with no parameters.
- **`UF` missing** fails 6.8-2, even in PDF/A-2.
- **The name tree alone is not enough:** without the `AF` array, 6.8-4 fails.
- **The namespace URI is exact:** `CrossIndustryDocument` in that case, `:invoice:1p0`, and the trailing `#`. Samples in the specification's package once spelled it in lowercase [FX-XMP, header note].
- **`fx:Version` is `1.0`,** not the specification's 1.07 or 2.3. XRECHNUNG is the exception: the specification asks for the XRechnung version without fixing its form (`2p1` in its example; Mustang accepts `3p0` and `3.0`; ZUGFeRD-csharp writes `3.0`).
- **`EN 16931` and `BASIC WL` have spaces** in `fx:ConformanceLevel`; the URNs have none.
- **One name everywhere:** `fx:DocumentFileName`, `/F`, `/UF` and the name-tree key. iText keys the tree by the description; Mustang reads `UF`, then `F`.
- **One `pdfaExtension:schemas` Bag:** `XmpMetadata.cs` already writes one for `pdfuaid`. The fx schema belongs in it as a second `rdf:li`, not in a second `schemas` property.
- **A flat name tree:** Mustang reads only one level of `Kids`.
- **PDF/A-4f** is allowed by BR-HYBRID-02, but Mustang fails it.

## Sources

- [ISO32000] ISO 32000-1:2008, Adobe's copy, 7.7.4, 7.9.6, 7.11.3-7.11.4: https://opensource.adobe.com/dc-acrobat-sdk-docs/pdfstandards/PDF32000_2008.pdf
- [ARL] PDF Association, Arlington PDF Model, `tsv/latest/FileSpecification.tsv`, `EmbeddedFileStream.tsv`, `Catalog.tsv`: https://github.com/pdf-association/arlington-pdf-model
- [VERA-WIKI] veraPDF, "PDFA Parts 2 and 3 rules": https://github.com/veraPDF/veraPDF-validation-profiles/wiki/PDFA-Parts-2-and-3-rules
- [VERA-PROF] veraPDF validation profiles, `PDF_A/PDFA-2A/2B/2U/3A/3B/3U.xml`, branch integration at fc5a92f (2026-10-29): https://github.com/veraPDF/veraPDF-validation-profiles
- [VERA-LIB] https://github.com/veraPDF/veraPDF-library (README, licensing); [VERA-APPS] https://github.com/veraPDF/veraPDF-apps (README, Docker)
- [FX] Factur-X 1.07.2 / ZUGFeRD 2.3.2, German edition, FNFE-MPE and FeRD, 15 November 2024: https://easyfirma.net/wp-content/uploads/2024/12/1.-FACTUR-X-1.07.2-DE.pdf
- [FX-XMP] The PDFlib GmbH sample "FACTUR-X XMP", `src/facturx/xmp/Factur-X_extension_schema.xmp` in https://github.com/akretion/factur-x
- [FX-PR] Press releases. 1.08 / 2.4: https://fnfe-mpe.org/wp-content/uploads/2025/12/2025-12-04_Factur-X_1.08_ZUGFeRD_2.4_Press_Release_EN.pdf ; 1.09 / 2.5: https://fnfe-mpe.org/wp-content/uploads/2026/06/2026-06-10_Factur-X_1.09_ZUGFeRD_2.5_Press_Release_EN.pdf
- [FNFE] https://fnfe-mpe.org/factur-x/factur-x_en/ ; [FERD] https://www.ferd-net.de/en/standards/zugferd/factur-x/zugferd-version-archive ; [FNFE-VAL] https://services.fnfe-mpe.org/
- [KOSIT] itplr-kosit/xrechnung-schematron, master, `src/validation/schematron/common.sch`, `cii/XRechnung-CII-validation.sch`: https://github.com/itplr-kosit/xrechnung-schematron
- [MUSTANG] ZUGFeRD/mustangproject, master after core-2.26.0: `ZUGFeRDExporterFromA3.java`, `XMPSchemaZugferd.java`, `XMPSchemaPDFAExtensions.java`, `Profiles.java`, `ZUGFeRDInvoiceImporter.java`, `validator/.../PDFValidator.java`, `Mustang-CLI/.../Main.java`, `pom.xml`: https://github.com/ZUGFeRD/mustangproject ; [MUSTANG-CLI] https://www.mustangproject.org/commandline/
- [ITEXT] itext/itext-java, develop, `PdfFileSpec.java`, `PdfDocument.java`: https://github.com/itext/itext-java ; [ITEXT-INV] https://github.com/itext/i7n-pdfinvoice ; [ITEXT-BLOG] https://itextpdf.com/blog/technical-notes/creating-zugferd-itext
- [PDFBOX] apache/pdfbox, trunk, `examples/.../pdmodel/EmbeddedFiles.java`, `PDComplexFileSpecification.java`: https://github.com/apache/pdfbox
- [ASPOSE] https://docs.aspose.com/pdf/net/attach-zugferd/
- [ZFCS] stephanstapel/ZUGFeRD-csharp, master, `ZUGFeRD.PDF/InvoiceDescriptorPdfSaver.cs`, `Resources/PdfMetadataTemplate-2.3.xml`: https://github.com/stephanstapel/ZUGFeRD-csharp
- [AKR] akretion/factur-x, `src/facturx/facturx.py`: https://github.com/akretion/factur-x
