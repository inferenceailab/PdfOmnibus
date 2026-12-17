# PdfOmnibus

A PDF library for .NET, written from the PDF specification. See [ROADMAP.md](ROADMAP.md) for what it does, phase by
phase, and the [guides](docs/site/guide) for how to use it.

## Run it

```
dotnet test
cd samples/HelloWorld
dotnet run
```

## Samples

Each sample writes its PDF to the folder you run it from. Their content is not compressed,
so you can open the PDFs in a text editor and read every object. The one exception is `document-compact.pdf`,
which shows how small the same document gets compressed.

| Sample | Writes | Shows |
|---|---|---|
| [HelloWorld](samples/HelloWorld/Program.cs) | `hello.pdf` | The smallest useful program: text in the standard fonts, Western European characters, page sizes, and text state (leading, spacing, scaling, rise, outlined text) |
| [Shapes](samples/Shapes/Program.cs) | `shapes.pdf` | Everything PdfOmnibus can draw, one labelled cell per feature on three pages: paths, shapes, fill rules and clipping; colors and line styles; transforms and opacity |
| [Accessible](samples/Accessible/Program.cs) | `accessible.pdf` | An accessible document, PDF/UA-1 and PDF/A-2a: a structure tree with headings, paragraphs, a list (labels and bodies), a table (header cells scoped to their columns) and a figure with a description, a described link that is part of its Link element, every piece of page content tied to its element, and the rules and page number marked as artifacts; a title, a language and embedded Liberation fonts. poppler reads the same tree; veraPDF passes it as both PDF/UA-1 and PDF/A-2a |
| [CreateForm](samples/CreateForm/Program.cs) | `form.pdf`, `form-filled.pdf` | A form made from scratch for readers to fill in: text fields under a parent ("person.name", "person.email"), a comb field, a radio group, a combo box, a multi-select list box, a multi-line field and a check box, styled with a background and border color. The second file is the same form filled in by the program |
| [Document](samples/Document/Program.cs) | `document.pdf`, `document-compact.pdf`, `document-encrypted.pdf`, `document-restricted.pdf`, `document-pdfa-2u.pdf` | Document features: a contents page whose entries link to the chapters through named destinations, a web link, a link back to the contents on every chapter page, bookmarks for every chapter and section (one folded away), metadata written both as the information dictionary and as XMP, page labels (i, then 1, 2, 3), and how it opens (bookmarks shown, title in the title bar). The compact copy also compresses its content and its file structure (object streams and a cross-reference stream): about 60% of the size. Two encrypted copies: one needs the password `open` and may only be printed (AES-256), the other opens without a password but can't be changed or copied from (AES-128); `owner secret` lifts the restrictions of both. The PDF/A-2u copy embeds Liberation fonts in place of the standard fonts, with the same widths and each character's Unicode, and has an sRGB output intent; veraPDF passes it |
| [Edit](samples/Edit/Program.cs) | `edited.pdf`, `edited-incremental.pdf` | Editing a file another program wrote: a page Chromium printed (a parser fixture) gets new metadata, a page of its own, bookmarks and page labels, and is saved with everything else kept as Chromium wrote it. The incremental copy keeps Chromium's bytes as they were and appends only the changes, as signed documents need |
| [ExtractText](samples/ExtractText/Program.cs) | text, not a PDF | Text extraction on the command line: one file's text to the console in reading order, pages separated by form feeds, or many files (and folders) to `.txt` files with a summary; without arguments, Word's printout of a parser fixture |
| [FillForm](samples/FillForm/Program.cs) | `filled.pdf` | Filling in a form another program made (reportlab's, from the fixtures): it lists the fields and their values, then sets one of each kind (text on one line and several, a password, comb cells, a check box, a radio group, combo boxes and a multi-select list box) and saves; the appearances PdfOmnibus draws show the values in any viewer. With a file as argument, it fills that form's text fields |
| [Annotations](samples/Annotations/Program.cs) | `annotations.pdf`, `annotations-flattened.pdf`, `annotations-pdfa.pdf` | A reviewed document: text marked up where it shows (highlight, strikeout, underline, squiggly), notes with a reply, free text, shapes, an arrow, ink and a stamp, and a filled form; the same document flattened; a PDF/A-2b copy. CI checks that pypdf reads every annotation, poppler draws each one, the flattened file renders like the original, and veraPDF passes the copy |
| [Redaction](samples/Redaction/Program.cs) | `letter.pdf`, `letter-marked.pdf`, `letter-redacted.pdf` | A letter with a name, an account number and a signature; the same letter with redaction marks, for review; and redacted, what was marked removed from the file, not covered, the rest of each line where it was. CI checks that pypdf, poppler and MuPDF extract none of it and the decompressed file doesn't hold it, that the areas render black, and that the rest of the page renders as before |
| [Html](samples/Html/Program.cs) | `invoice-html.pdf`, `report-html.pdf` | HTML and CSS templates to PDF in one call, as WeasyPrint or a browser's print would render them: an invoice (tables, a page footer with page x of y) and a report with a cover page, running section titles from named strings, bookmarks from its headings and a link; their fonts come with them through `@font-face`. Both are within 0.2% of WeasyPrint's pixels (`tools/html-compare`) |
| [XslFo](samples/XslFo/Program.cs) | `invoice-fo.pdf`, `report-fo.pdf` | XML through XSLT stylesheets to PDF with the XSL-FO formatter, as Antenna House or Apache FOP would format them: an invoice (page masters, a header table, page x of y, a table whose header repeats) and a report with bookmarks, a linked table of contents, running headers from markers, footnotes, lists, and a table whose groups span rows, with a footer of totals. The report matches Antenna House within 0.25pt |
| [NetFramework](samples/NetFramework/Program.cs) | `worker-note.pdf`, `worker-letter.pdf`, `worker-both.pdf`; DirectApp: `direct-invoice.pdf`, `direct-page.pdf` | PdfOmnibus from a .NET Framework 4.8 application, two ways. DirectApp references the libraries, which load their netstandard2.0 build, and makes an invoice from HTML and an encrypted page with the layout API. For an application that can't reference them, PdfWorker, a .NET 10 program, reads a JSON request on standard input and writes the PDFs it lists, from HTML, XSL-FO or other PDFs, then answers in JSON; LegacyApp, in C# 7.3 with no packages, starts it with `PdfWorkerClient` (one file to copy: the request as UTF-8, both outputs read while it runs, a timeout, the worker's message as an exception). Without arguments, the worker runs its example request ([guide](docs/site/guide/net-framework.md)) |
| [Barcodes](samples/Barcodes/Program.cs) | `barcodes.pdf` | Every barcode PdfOmnibus draws, on one page of the layout API: Code 128, GS1-128, Code 39, EAN-13, EAN-8, UPC-A, ITF-14, QR codes (one in UTF-8 at level H) and DataMatrix codes, square and rectangular, all as vectors. CI renders the page with poppler and zxing-cpp decodes every code back to its text |
| [EInvoice](samples/EInvoice/Program.cs) | `einvoice.pdf` | A ZUGFeRD / Factur-X e-invoice: a PDF/A-3b invoice drawn with the layout API, with the same invoice as CII XML (EN 16931 profile) built from the same lines and attached as `factur-x.xml`, related as Alternative, with the Factur-X XMP. veraPDF passes it as PDF/A-3b, and validate.py checks it as Factur-X's hybrid rules say |
| [Fonts](samples/Fonts/Program.cs) | `fonts.pdf` | Embedded TrueType fonts (Noto Sans Regular and Bold): Latin, Greek and Cyrillic text, subset to the glyphs used, copyable through a ToUnicode map |
| [Merge](samples/Merge/Program.cs) | `merged.pdf` | Merging: a cover page, then the pages of the same document printed by Word and by Chromium (parser fixtures), each bringing its fonts, images and links, with a bookmark and a label range per part |
| [Report](samples/Report/Program.cs) | `report.pdf` | A multi-page report in the fluent layout API: a title page, chapters that each start on a new page, and an appendix whose table of paper sizes (ISO 216 and 269, computed) breaks across pages by itself, its header row repeated. Every page after the title has a running header, and every page "Page X of Y" in its footer |
| [Shaping](samples/Shaping/Program.cs) | `shaping.pdf` | The optional HarfBuzz package: Latin ligatures and kerning, Arabic joined and set right to left, Devanagari vowel signs and conjuncts, each next to the same words without shaping; mixed directions (Arabic with numbers, Hebrew with the default shaper) ordered by the bidirectional algorithm; font fallback for Hebrew and Arabic words in English text; the text still copies in reading order |
| [Sign](samples/Sign/Program.cs) | `contract.pdf`, `contract-signed.pdf`, `contract-signed-twice.pdf` | Digital signatures, PAdES baseline (the EU's eIDAS format): a test certificate authority, two signers (RSA and ECDSA keys) and a timestamp authority made on the spot; a contract with two signature fields prepared before anyone signs; the first signer certifies it (form filling and signing still allowed) in an incremental update, timestamped (PAdES B-T), the second signs into the other field in another (B-B), which keeps the first signature valid. Then `VerifySignatures` checks both: the first covers its revision, and the update after it only signs, as the certification allows; the second covers the whole file; both are trusted to the test root |
| [TextLayout](samples/TextLayout/Program.cs) | `textlayout.pdf` | Paragraphs broken into lines by Unicode's line breaking rules: left, right, centered and justified (word spacing for a standard font, TJ adjustments for an embedded one), line and paragraph spacing, kerning, a word too long for its column |
| [Watermark](samples/Watermark/Program.cs) | `watermarked.pdf` | Stamping pages another program wrote: DRAFT across each page of a Chromium printout (packed into object streams by qpdf) and a footer under it, on top of the page's own content and with resource names of its own |
| [Invoice](samples/Invoice/Program.cs) | `invoice.pdf` | An invoice in 49 lines of the fluent layout API, its table of 48 made-up items over two pages: a column sized to its numbers, a description column taking the rest, fixed columns for amounts; the header row drawn again at the top of the second page; shaded rows; subtotal, VAT and total in cells spanning four columns; "page X of Y" in the footer |
| [Layout](samples/Layout/Program.cs) | `layout.pdf` | The layout engine's elements, put together by hand rather than through the fluent API: paragraphs whose words change font, size and color, one underlined, justified and sharing each line's baseline; a note in padding on a background inside a border; two columns side by side in a row. The engine measures each element and flows them onto the page |
| [Images](samples/Images/Program.cs) | `images.pdf` | Images built from raw pixels in gray, RGB and CMYK, drawn at any size, reused, mirrored and rotated; JPEG files (baseline, progressive, gray, Adobe CMYK) embedded unchanged; PNG files (RGB, palette, 16-bit gray, interlaced, and transparent ones as soft masks) |

Each Shapes label names the methods it uses, so you can find the code for any picture.

## Third-party and generated files

- **Standard font metrics:** Adobe's Core 14 AFM files in `src/PdfOmnibus/Fonts/Afm`, embedded in the library
  unmodified together with Adobe's `MustRead.html`, as its license requires.
- **Symbol and ZapfDingbats glyph names:** `src/PdfOmnibus/Fonts/SymbolicGlyphNames.txt`, generated from the
  Adobe Glyph List (BSD-3-Clause, license in the file) by `tools/generate/make_symbolic_glyph_names.py`.
- **Glyph names to Unicode** for reading text: `src/PdfOmnibus/Reading/GlyphList.txt`, the whole Adobe Glyph List and
  Zapf Dingbats' names (BSD-3-Clause, license in the file), generated by `tools/generate/make_glyph_list.py`.
- **HTML's named character references** (`src/PdfOmnibus.Html/Parsing/NamedCharacters.txt`), the 2,231 names of
  WHATWG HTML's `entities.json` (CC BY 4.0, notice in the file and in THIRD-PARTY-NOTICES.md), one per line.
- **html5lib-tests** (`tests/PdfOmnibus.Tests/Fixtures/html5lib`, MIT, license included): the tokenizer and
  tree-construction cases browsers' HTML parsers are checked against, the last commit before the tree-construction
  cases moved to web-platform-tests (9329e64), without the named-entity and fragment cases.
- **css-parsing-tests** (`tests/PdfOmnibus.Tests/Fixtures/css-parsing-tests`, CC0, license included): Simon Sapin's
  cases for CSS Syntax 3 (tokens, component values, declarations, rules, stylesheets, An+B) and CSS colors, as
  tinycss2 reads them.
- **Unicode data** for line breaking and bidirectional text: `src/PdfOmnibus/Text/LineBreakData.txt` and
  `BidiData.txt`, generated from the Unicode Character Database (Unicode License v3, license in each file) by
  `tools/generate/make_line_break_data.py` and `make_bidi_data.py`, which also copy Unicode's conformance
  tests (LineBreakTest, BidiTest, BidiCharacterTest) to `tests/PdfOmnibus.Tests/Fixtures/unicode`, gzipped.
- **JPEG fixtures and sample images** are generated, not downloaded: `tools/fixtures/make_images.py`
  draws them with Pillow and pypng (`pip install -r tools/fixtures/requirements.txt`), so they carry no
  third-party license.
- **Test fonts** (`tests/PdfOmnibus.Tests/Fixtures/fonts`, about 1 KB each) are drawn by `tools/fixtures/make_fonts.py`
  with fontTools: a few known glyphs, a composite glyph and a character outside the Basic Multilingual Plane.
- **Noto Sans** Regular and Bold (`tests/PdfOmnibus.Tests/Fixtures/fonts/noto`, SIL Open Font License 1.1, license
  included) is the real-world font for the TrueType tests. Expected values come from fontTools:
  `tools/fixtures/make_font_reference.py`.
- **Noto Sans Arabic, Devanagari and Hebrew** (`samples/Shaping/assets`, SIL Open Font License 1.1, one license
  file per font) for the Shaping sample and the shaping and bidi tests.
- **HarfBuzzSharp** (MIT), the .NET binding of the HarfBuzz shaping engine, is a NuGet dependency of the
  optional `PdfOmnibus.Shaping.HarfBuzz` package only. PdfOmnibus itself depends only on Microsoft's
  `System.Security.Cryptography.Pkcs` (MIT), which signs and checks signatures.
- **The sRGB ICC profile** of PDF/A's output intent (`src/PdfOmnibus/Color/sRGB-v2-magic.icc`, embedded in the library) is
  from Clinton Ingram's [Compact-ICC-Profiles](https://github.com/saucecontrol/Compact-ICC-Profiles), released to the
  public domain (CC0 1.0).
- **Liberation Sans and Serif** 2.1.5 (`samples/Document/assets/liberation`, SIL Open Font License 1.1, license
  included) stand in for Helvetica and Times in the Document sample's PDF/A copy and the PDF/A tests: they have the
  same widths.
- **Filter fixtures** (`tests/PdfOmnibus.Tests/Fixtures/filters/filters.json`) are encoded by
  `tools/fixtures/make_filter_fixtures.py` and confirmed by decoding them with pypdf, or with Pillow and small
  spec-based decoders where pypdf can't (LZW with EarlyChange 0, predictors on samples other than 8 bits).
- **Cross-reference fixtures** (`tests/PdfOmnibus.Tests/Fixtures/xref`): an incrementally updated file written by pypdf,
  a hybrid file and an oddly formatted table, from `tools/fixtures/make_xref_fixtures.py`, with what qpdf reads from them.
- **Producer fixtures** (`tests/PdfOmnibus.Tests/Fixtures/producers`): one small document printed to PDF by Word,
  Chromium, LibreOffice, Ghostscript and qpdf, by `tools/fixtures/make_producer_fixtures.py` and
  `make_word_fixture.ps1`. Each `.json` holds what qpdf reads from its PDF: every object, the cross-reference and
  the decoded streams' hashes. The fonts embedded in them are DejaVu (Bitstream Vera license) and Word's own, as
  subsets the way these producers always embed them.
- **Page fixtures** (`tests/PdfOmnibus.Tests/Fixtures/pages`): `page-tree.pdf`, whose pages inherit sizes and rotations
  through a three-level page tree and whose values are indirect objects wherever allowed, and `pages.json`, what
  pypdf reads from every parser fixture (page sizes, rotations, labels, title, layout, outline), from
  `tools/fixtures/make_page_fixtures.py`.
- **Damaged fixtures** (`tests/PdfOmnibus.Tests/Fixtures/damaged`): producer fixtures with one kind of damage each
  (shifted offsets, no startxref, no cross-reference, a wrong startxref, an unreadable page), from
  `tools/fixtures/make_damaged_fixtures.py`, with what qpdf and pypdf make of them.
- **Encrypted fixtures** (`tests/PdfOmnibus.Tests/Fixtures/encrypted`): producer fixtures qpdf encrypted at every
  revision of the standard security handler (RC4 40 and 128-bit, AES-128, AES-256), from
  `tools/fixtures/make_encrypted_fixtures.py`, each with what qpdf reads from it once decrypted.
- **Text fixtures** (`tests/PdfOmnibus.Tests/Fixtures/text`): `encodings.pdf`, one page per way a font maps codes to
  text, and `text.json`, what pypdf extracts from it and the producer fixtures, from `tools/fixtures/make_text_fixtures.py`.
- **PDF/A and PDF/UA fixtures** (`tests/PdfOmnibus.Tests/Fixtures/pdfa`): LibreOffice's PDF/A-2b and PDF/UA-1 exports
  of one short document, which veraPDF passes, and two files that claim PDF/A-2b and PDF/UA-1 without meeting them,
  which it fails: `tools/fixtures/make_pdfa_fixtures.py`, run in a container with LibreOffice. From the PDF/A-2b
  export, `tools/fixtures/make_pdfa3_fixtures.py` makes a PDF/A-3b file with an attachment as PDF/A-3 wants it, which
  veraPDF passes, and one with an attachment it doesn't allow, which veraPDF fails.
- **Annotation fixtures** (`tests/PdfOmnibus.Tests/Fixtures/annotations`): `pypdf.pdf`, a note with its popup and a
  reply, a highlight over two lines, free text, shapes, a link, ink, a strikeout and a hidden stamp written by pypdf,
  and a page whose `/Annots` holds a null and a reference to nothing: `tools/fixtures/make_annotation_fixtures.py`.
- **PNG tests** use [PngSuite](http://www.schaik.com/pngsuite/) by Willem van Schaik
  (`tests/PdfOmnibus.Tests/Fixtures/pngsuite`, permissive license included). The expected pixels come from
  pypng, a separate decoder: `tools/fixtures/make_png_reference.py`.

## Validate the PDFs

CI runs every sample and checks the PDFs with tools that share no code with PdfOmnibus: `qpdf --check`
and pypdf in strict mode, and for embedded fonts fontTools and OTS (the OpenType Sanitizer browsers use).
Every link and bookmark must lead to a page, a defined name or an ASCII web address; the bookmark tree
must be well linked with the right counts; XMP metadata must match the information dictionary; page
labels, page layout and mode, the open action and viewer preferences must be valid.
Any warning fails the pipeline. A sample can also write `<name>.expected-text.txt`; every line in it
must then come out of the PDF exactly, through pypdf or poppler's `pdftotext`. `<name>.expected-outline.txt` gives
the bookmarks pypdf must read (titles indented by level), and `<name>.expected-links.txt` web addresses links must
lead to. pdftotext also reads
`/ActualText`, which shaped Arabic and Devanagari need to copy in reading order. Encrypted files open with
the password in `<name>.password.txt`. A form sample writes `<name>.expected-fields.json`: pypdf must read the
values, poppler (once qpdf flattens the widgets) and MuPDF must show them, and MuPDF must find a widget for
every field. Every signature must check out in poppler's `pdfsig` and in pyHanko (trusted, with the root in
`<name>.trust.pem`), the newest covering the whole file; a PAdES signature must also have the PAdES baseline
attributes and pass pyHanko's AdES validation at its level (B-B or, timestamped, B-T). A tagged sample writes
`<name>.expected-structure.txt`: poppler's `pdfinfo -struct-text` must read the same structure tree. A sample with
barcodes writes `<name>.expected-barcodes.txt`: zxing-cpp must decode every line of it from the pages poppler's
`pdftoppm` renders at 400 dpi. A sample with annotations writes `<name>.expected-annotations.txt`: pypdf must read
them, and poppler must draw each one; `<name>.renders-like.txt` names a file every page must render like. To run it locally (needs Bash, qpdf, poppler-utils,
mupdf-tools and Python):

```
tools/validate/run-samples.sh output
pip install -r tools/validate/requirements.txt
python tools/validate/validate.py output
```

`validate.py --self-test output` corrupts copies of a valid file and fails unless both tools reject them; it
also changes a signed byte of a signed file and fails unless pdfsig and pyHanko notice, and expects a barcode that
isn't on the page and fails unless zxing-cpp misses it, and takes an annotation's appearance away and fails unless
the annotation check notices.

Every output that claims PDF/A or PDF/UA in its XMP metadata also goes through [veraPDF](https://verapdf.org),
the reference validator for both, in its official Docker image: any failed rule fails the pipeline. Its self-test
runs veraPDF on LibreOffice's PDF/A-2b and PDF/UA-1 exports, which must pass, and on files that only claim
conformance, which must fail:

```
docker run --rm --entrypoint sh -v "$PWD:/repo" -w /repo verapdf/cli:v1.30.4 -c \
  "sh tools/validate/verapdf.sh output && sh tools/validate/verapdf.sh --self-test tests/PdfOmnibus.Tests/Fixtures/pdfa"
```

Every e-invoice (a PDF whose XMP names the Factur-X namespace) also goes through [Mustang](https://www.mustangproject.org),
the free ZUGFeRD / Factur-X validator, which checks both the PDF and the invoice's XML. Its jar is pinned to one
release and checked against its SHA-256 before it runs:

```
docker run --rm --entrypoint sh -v "$PWD:/repo" -w /repo eclipse-temurin:21-jre -c "sh tools/validate/mustang.sh output"
```

## The parser on real files

CI also opens 889 real-world PDFs: every file of at most 100 KB in [pdf.js's test suite](https://github.com/mozilla/pdf.js/tree/v6.5.438/test/pdfs),
many of them deliberately broken. They are downloaded, never committed, since their licenses vary.
[tools/corpus/corpus.json](tools/corpus/corpus.json) lists each with its SHA-256, the password pdf.js's tests use,
the page count pypdf and qpdf find, and PdfOmnibus's result. PdfOmnibus opens 880 of them, with qpdf's page count for all
869 qpdf can read. qpdf can't open the other 9 either (passwords nobody published, files with no catalog or page
tree left), and pypdf only one of them, a fuzzed file whose page tree is gone.
Every object reachable from each catalog is loaded and every stream decoded, and each file must give the recorded
result. Each file PdfOmnibus opens also gets a watermark on every page, a value in every form field (94 files have a form:
294 fields) and is saved again, then reopened in strict
mode with the same pages; the same changes are also saved as an incremental update, which must keep the
original bytes (828 files can take one: the rest are encrypted or had their cross-reference repaired). A second
job has pypdf and qpdf read all the saved files: each must have the page count PdfOmnibus found, and pypdf the form
values PdfOmnibus set. The ExtractText
sample also extracts the text of every file, which must have the same characters as pypdf's (whitespace aside)
for at least 751 of the 851 files both read. Most of the rest use fonts whose glyphs map to no text, where the two
fall back differently (pypdf to raw codes or glyph names, PdfOmnibus to the codes or to nothing). To run it locally (about 15 MB to download, then 2 seconds):

```
dotnet run --project tools/corpus/CorpusCheck -- corpus tools/corpus/corpus.json --download
```

`--update` records new results after a parser change; `tools/corpus/make_corpus.py` rebuilds the list.

## API reference

Every public type and member is documented in the source; the build fails when one isn't. docfx turns that into a
site (`docs/site`), which CI's `docs` job builds on every run and keeps as the run's `docs-site` artifact: download
it from the latest run on `main` and open `index.html`. (GitHub Pages would need a public repository or a paid plan.)
To build and serve it locally:

```
dotnet build src/PdfOmnibus.Shaping.HarfBuzz --configuration Release
dotnet tool restore
dotnet docfx docs/site/docfx.json --serve
```

## Read the code in this order

1. `src/PdfOmnibus/Objects/`: the object model. Start with `PdfObject.cs`, then `PdfName.cs`
   and `PdfString.cs` for the escaping rules, then `PdfDictionary.cs`, `PdfStream.cs`, `PdfReference.cs`.
2. `src/PdfOmnibus/IO/PdfFileWriter.cs`: the four parts of a file (header, body, xref, trailer).
3. `src/PdfOmnibus/Content/ContentBuilder.cs`: the content stream and the rules for where each operator
   is allowed. The operators themselves are in one file per category: `ContentBuilder.Paths.cs`,
   `ContentBuilder.Color.cs`, `ContentBuilder.Text.cs` and so on.
4. `src/PdfOmnibus/PdfDocument.cs` and `PdfPage.cs`: the wrappers around the catalog, page tree and pages.
5. `samples/HelloWorld/hello.pdf` in a text editor: the result, byte by byte.

Every class comments the ISO 32000-1 section it implements. Terms are defined in [GLOSSARY.md](GLOSSARY.md).
[docs/reference/pdf-keys.md](docs/reference/pdf-keys.md) lists the keys of each dictionary PdfOmnibus wraps (catalog, page,
information, outline, links, viewer preferences): required or not, since which PDF version, and which member handles them.

## Design decisions

- [0001: High-level classes wrap PDF objects](docs/adr/0001-high-level-classes-wrap-pdf-objects.md)
- [0002: MIT license, and code is only borrowed from permissive sources](docs/adr/0002-mit-license-and-permissive-borrowing.md)
- [0003: One name for packages, assemblies and namespaces: PdfOmnibus](docs/adr/0003-one-name-pdfomnibus.md)
- [0004: XSL-FO: a package of its own, its scope following use, Antenna House as the reference](docs/adr/0004-xsl-fo-scope-follows-use.md)
- [0005: HTML: a package of its own on the XSL-FO formatter, print templates first, WeasyPrint as the reference](docs/adr/0005-html-on-the-fo-formatter.md)
- Research: [comparison of .NET PDF libraries](docs/research/pdf-library-comparison.md)

## Changes

What each release added, changed and fixed: [CHANGELOG.md](CHANGELOG.md).

## License

MIT, see [LICENSE](LICENSE). The data the library embeds (Adobe's font metrics and glyph list, Unicode's line
breaking and bidi data, the sRGB profile) comes with its own notices, collected in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md), which both NuGet packages include.

## Packages

The packages are **PdfOmnibus**, **PdfOmnibus.Shaping.HarfBuzz**, **PdfOmnibus.Fo** (XSL-FO) and
**PdfOmnibus.Html** (HTML and CSS), on nuget.org; each has the namespace of its name
([ADR 0003](docs/adr/0003-one-name-pdfomnibus.md)). Each holds two builds: one for .NET 10, and one
for netstandard2.0, which .NET Framework 4.6.2 and later and the .NET versions before 10 load
([guide](docs/site/guide/net-framework.md)).

```
dotnet add package PdfOmnibus
```

`tools/package/check-packages.sh` packs the four (version, authors and repository in
[Directory.Build.props](Directory.Build.props)), checks that each package has its README, notices, XML
documentation, license and Source Link commit for both builds, and a symbol package, then installs PdfOmnibus into
new projects that write a PDF and read it back: a .NET 10 one, which takes the .NET 10 build, a .NET 8 one, and on
Windows a .NET Framework 4.8 one, which take the netstandard2.0 build. A version tag (`v2.0.0`) runs the whole workflow, then publishes the packages to nuget.org,
creates the GitHub release from [CHANGELOG.md](CHANGELOG.md) with the packages and their symbols attached, and installs
the published package the same way.
