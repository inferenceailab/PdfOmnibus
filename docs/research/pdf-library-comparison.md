# .NET PDF libraries: comparison for PdfOmnibus

**As of 2026-11-29.** Every claim links to a primary source: an official repo, docs, NuGet metadata or a pricing page.
Claims I could not confirm are marked **(unverified)**. Claims I worked out from source code but that no doc states are marked **(inference)**.

Purpose: decide what PdfOmnibus should copy, what it should avoid, and how much scope is realistic. See [ROADMAP.md](../../ROADMAP.md).

---

## Top 5 findings

1. **Permissive licenses are disappearing.**
   - PDFsharp moved to **AGPL** with 6.5.0 and 7.0.0-preview-2, both released 2026-10-14. The last MIT releases are **6.2.4** (stable) and **7.0.0-preview-1** ([NuGet][nuget-psh], [LICENSE history][psh-lic-hist]).
   - QuestPDF left MIT in 2023, starting with 2023.4.0 ([NuGet][nuget-qp]).
   - iText has been AGPL since 5.x. MuPDF.NET is free for non-commercial use only.
   - The only **active, permissive** options left are **PdfPig** (Apache-2.0) and the **PDFium** wrappers.
2. **No permissive library does everything.**
   - The most complete open-source libraries (iText, and PDFsharp since 6.5) are AGPL.
   - Each permissive one covers one slice: PdfPig reads, PDFium renders, PDFsharp ≤ 6.2.4 (MIT, frozen) creates and edits.
   - A permissive, fully managed, spec-based library would fill a real gap.
3. **There are two families.**
   - **Managed libraries own the COS layer:** PDFsharp, iText, PdfPig, Syncfusion, Aspose.
   - **Wrappers drive a native engine:** QuestPDF (Skia writes the PDF bytes, HarfBuzz shapes text, qpdf merges and encrypts), PDFium, MuPDF, and IronPDF (Chromium).
   - PdfOmnibus belongs to the first family and should stay there.
4. **Everyone layers typed wrappers over COS objects.**
   - PDFsharp's `PdfPage` *is a* `PdfDictionary` with spec `Keys` metadata. iText's `PdfPage` *wraps* a `PdfDictionary` (`PdfObjectWrapper<T>`).
   - PdfOmnibus builds COS objects only at save time (`PdfDocument.BuildObjects`). That design cannot round-trip a parsed file for editing in Stage 2.
   - Decide on a wrapper model **before Phase 6**.
5. **The hardest parts get outsourced or skipped.**
   - Complex-script shaping: iText ships it as a closed-source add-on, QuestPDF uses native HarfBuzz, and PDFsharp does none.
   - Rendering pages to images: only native engines (PDFium, MuPDF, Chromium) and the commercial libraries do it.
   - PDF/A in PDFsharp is described as being in a "very early state".
   - Keep these as late, bounded phases, and leave rendering off the roadmap.

---

## 1. License and cost

| Library | Latest version (date) | License | Free for closed-source commercial use? | Published price |
|---|---|---|---|---|
| **PDFsharp + MigraDoc** | 6.5.0 (2026-10-14); 7.0.0-preview-2 (2026-10-14) ([NuGet][nuget-psh]) | AGPL-3.0 or commercial ([LICENSE][psh-lic]) | No (≥ 6.5.0). Yes for ≤ 6.2.4 (MIT) | €750 excl. VAT, B2B only, perpetual, unlimited devs and servers ([pricing][psh-price]) |
| **QuestPDF** | 2026.9.2 (2026-11-12) ([NuGet][nuget-qp]) | Custom dual license: Community, Professional, Enterprise ([LICENSE.md][qp-lic]) | Yes if annual gross revenue is **< USD 1M**. Also free for OSI open source, charities and academia. Not free for government or publicly traded companies ([LICENSE.md][qp-lic]) | Professional $1,999, Enterprise $4,999, perpetual, plus annual update renewal ([pricing][qp-price]) |
| **iText Core** | 9.8.1.1 (2026-11-17) ([NuGet][nuget-itext]) | AGPL-3.0-or-later or commercial ([LICENSE.md][it-lic]) | No | No public prices. Annual subscription by PDF volume, or custom OEM terms ([how to buy][it-buy]) |
| **PdfPig** | 0.1.16 (2026-08-22) ([NuGet][nuget-pig]) | Apache-2.0 ([LICENSE][pig-lic]) | Yes | Free |
| **PDFium wrappers** | PDFiumCore 157.0.8100 (2026-10-15); PDFtoImage 5.4.0 (2026-08-16) | PDFium: BSD-3 + Apache-2.0 ([LICENSE][pdfium-lic]); PDFiumCore: Apache-2.0; PDFtoImage: MIT | Yes | Free |
| **MuPDF.NET** | 4.1.2 (2026-11-27) ([NuGet][nuget-mupdf]) | Artifex Community License v1: **non-commercial only** ([LICENSE.md][mu-lic]). The MuPDF C library is AGPL ([COPYING][mupdf-copying]) | No | Contact sales ([README][mu-readme]) |
| Syncfusion PDF | 35.2.13 (2026-11-23) ([NuGet][nuget-sf]) | Commercial | Only through the Community License: **< $1M revenue AND ≤ 5 devs AND ≤ 10 employees AND never > $3M outside capital**; government excluded ([community][sf-comm]) | Document SDK **$1,199 per dev per year**, subscription ([pricing][sf-price]) |
| Aspose.PDF | 26.11.0 (2026-11-13) ([NuGet][nuget-aspose]) | Commercial EULA | No. The evaluation watermarks pages and processes only the first 4 ([licensing][as-lic]) | From **$1,199** perpetual (1 dev, 1 location) up to $59,950 ([pricing][as-price]) |
| IronPDF | 2026.11.1 (2026-10-30) ([NuGet][nuget-iron]) | Commercial EULA | No. Free 30-day trial ([licensing][iron-lic]) | Lite **$999** (1 dev) up to Unlimited $5,999, perpetual ([licensing][iron-lic]) |

**Runtime license gates.** Two libraries make your code declare a license:
- PDFsharp ≥ 6.5 requires `PdfSharpLicense.SetAgplLicense()` or `LoadLicense(key)`. "Without loading a license, you will get exceptions" ([docs][psh-loading]).
- QuestPDF has `QuestPDF.Settings.License` ([Settings.cs][qp-settings], [README][qp-readme]).

### PDFsharp license history (verified from the repo and NuGet)

| Version(s) | NuGet date | License | Source |
|---|---|---|---|
| 1.50.x – 1.51.x | 2017-12 – 2019-03 | License URL `pdfsharp.net/PDFsharp_License.ashx`; the text is no longer served **(unverified)** | [NuGet registration][nuget-psh-reg] |
| 6.0.0-preview-1 – **6.2.4** | 2023-04-03 – **2026-01-06** | **MIT** | [NuGet][nuget-psh-624], [LICENSE @ v6.2.4][psh-lic-624] |
| **7.0.0-preview-1** | 2026-03-24 | **MIT** (the last MIT build) | [NuGet][nuget-psh-7p1], [LICENSE @ v7.0.0-preview-1][psh-lic-7p1] |
| 6.3.x / 6.4.x | never published | Not on NuGet; the change log exists only as a draft | [gn-v6.3.0-log.md][psh-log63] |
| **6.5.0** | 2026-10-14 | **AGPL** (NuGet: `AGPL-3.0-only`) | [NuGet][nuget-psh-650], [LICENSE @ v6.5.0][psh-lic-650], [commit 96d5ef81d3][psh-commit-650] |
| **7.0.0-preview-2** | 2026-10-14 | **AGPL** (NuGet: `AGPL-3.0-only`) | [NuGet][nuget-psh-7p2], [commit 110751d6cc][psh-commit-7p2], [change log][psh-log7p2] |

Notes:
- **Mismatch:** NuGet says `AGPL-3.0-only`, but the LICENSE text says "version 3 of the License, or (at your option) any later version" ([LICENSE][psh-lic]).
- Both empira change logs call the switch a **breaking change** ([6.5.0][psh-log650], [7.0.0-preview-2][psh-log7p2]).
- Docs: as of 2026-11-29, the [License page][psh-docs-lic] and [License FAQ][psh-docs-faq] both say "Version 6.5.0 and later • Version 7.0.0 Preview 2 and later" are AGPL. They also say the samples stay MIT. (You saw MIT there on 2026-11-26, so these pages were updated in the last few days.)
- `www.pdfsharp.net/Licensing.ashx` now opens a "we have reorganized our websites" landing page.
- The pricing page says the commercial license covers "the 6.5.x and 7.0.x release lines" ([pricing][psh-price]).

### QuestPDF license history

| Version(s) | License | Source |
|---|---|---|
| 2021 – 2022.12.15 (2024-02-07) | MIT | [NuGet][nuget-qp], [original LICENSE][qp-lic-mit] |
| 2023.4.0 (2023-05-04) onward | QuestPDF License (custom dual license). License Selection Guide v3.0, effective 6 July 2026 | [NuGet 2023.4.0][nuget-qp-2023], [LICENSE.md][qp-lic], [history][qp-lic-hist] |

### iText license history

- iTextSharp on NuGet was already AGPL at 5.0.5 (2011-01-12) ([NuGet][nuget-itextsharp-505]).
- The claim that 4.1.6 was the last LGPL/MPL version comes only from a community mirror ([schourode/iTextSharp-LGPL][itsharp-lgpl]) **(unverified)**.
- iTextSharp 5 is end-of-life and gets "only security fixes" ([README][itsharp-readme]). The latest build is 5.5.13.7 (2026-11-17) ([NuGet][nuget-itextsharp]).

---

## 2. Feature matrix

**Yes** = in the product. **Partial** = limited or early. **Add-on** = separate package. **–** = not offered or not documented. Each cell links to its source in section 3.

| | Create | Parse | Edit / merge | Text extract | Forms | Encrypt | Sign | PDF/A | PDF/UA | HTML→PDF | Render→image |
|---|---|---|---|---|---|---|---|---|---|---|---|
| **PDFsharp 6.5** | Yes | Yes | Yes | Partial (low-level lexer only) | Partial | Yes (RC4, AES-256) | Yes (6.2+) | Partial ("very early") | Yes | – | – |
| **MigraDoc** | Yes (layout) | – | – | – | – | via PDFsharp | via PDFsharp | via PDFsharp | via PDFsharp | – | – |
| **QuestPDF** | Yes (layout) | Load only, for operations | Yes (merge, overlay, page extract, via qpdf) | – | – | Yes (via qpdf) | – | Yes (2a/b/u, 3a/b/u) | Yes (UA-1) | – | Own docs only (PNG, JPEG, WebP) |
| **iText Core 9** | Yes | Yes | Yes | Yes | Yes (XFA flattening: add-on) | Yes | Yes | Yes | Yes | Add-on (pdfHTML) | – (no module found) |
| **PdfPig** | Partial (builder) | **Yes (core strength)** | Partial (merge, incremental update) | **Yes + layout analysis** | Read only | Decrypt only | – | Yes (A-1a/b to A-3a/b) | – | – | – |
| **PDFium wrappers** | Partial (`fpdf_edit.h`) | Yes | Yes (`fpdf_ppo.h`) | Yes | Fill | Open protected files | Read only | – | Read the structure tree | – | **Yes** |
| **MuPDF.NET** | Yes | Yes | Yes | Yes | Yes | Yes | – | – | – | – | **Yes** |
| Syncfusion | Yes | Yes | Yes | Yes | Yes (AcroForm + XFA) | Yes | Yes (sign + validate) | Yes (up to A-4F) | Yes | Add-on (Blink) | Add-on |
| Aspose.PDF | Yes | Yes | Yes | Yes | Yes (incl. XFA) | Yes | Yes (PAdES) | Yes | Yes | Yes | Yes |
| IronPDF | Yes (HTML-first) | Yes | Yes | Yes | Yes | Yes | Yes (PFX, HSM, RFC 3161) | Yes (A-1 to A-3) | Yes (UA-1) | **Yes (Chromium)** | Yes |

---

## 3. Library notes

### 3.1 PDFsharp + MigraDoc (empira)

**What it is:** a managed C# PDF library (PDFsharp) with a document layout layer on top (MigraDoc). The copyright lines run from 2005 (PDFsharp) and 2001 (MigraDoc) ([README][psh-readme]).

- **.NET targets (6.5.0):** netstandard2.0, net8.0, net9.0, net10.0 ([NuGet][nuget-psh-650]).
- **Activity:** 2 commits on `master` in the last 90 days; last commit 2026-10-19 ([commits][psh-commits]).
  - Commit messages are a single zero-width space ([LICENSE history][psh-lic-hist]).
  - The docs' "Edit this page" links point to an internal Azure DevOps repo, so development probably happens off GitHub **(inference)**.
- **Features:**
  - Creates, modifies, merges and splits files.
  - Encryption: 40/128-bit and AES-256.
  - Signatures (CMS) since 6.2.0 ([features][psh-features], [signatures][psh-sig]).
  - Limited AcroForms ([FAQ][psh-faq]).
  - PDF/UA through `UAManager` ([UA][psh-ua]).
  - PDF/A: "under construction … very early state" ([PDF/A][psh-pdfa]).
- **Not included:**
  - High-level text extraction. The FAQ says "look at the CLexer class".
  - HTML→PDF.
  - Rendering PDF files ([FAQ][psh-faq]).
- **Writer:** it does not write object streams ([FAQ][psh-faq]).

**Architecture (from the source):**
- **COS layer:**
  - `PdfItem` is "the base class of all PDF objects and primitive PDF types" ([PdfItem.cs][psh-pdfitem]).
  - `PdfObject : PdfItem` is the base of objects "that can be used indirectly" ([PdfObject.cs][psh-pdfobject]).
  - So primitives exist twice: `PdfInteger` / `PdfIntegerObject`, `PdfName` / `PdfNameObject`, and so on ([Pdf/ folder][psh-pdf-folder]).
- **Typed document model:** `PdfPage` derives from `PdfDictionary` (through `PdfPageTreeBase`). Its nested `Keys` class documents each key with attributes such as `[KeyInfo("1.3", KeyType.Rectangle | KeyType.Optional)]` ([PdfPage.cs][psh-pdfpage]).
- **I/O:** `Pdf.IO/Lexer.cs`, `Parser.cs`, `PdfReader.cs` and `PdfWriter.cs`. Content streams are lexed with `Pdf.Content/CLexer.cs` ([Pdf.IO][psh-io], [Pdf.Content][psh-content]).
- **Drawing:**
  - `XGraphics` mirrors System.Drawing.
  - Three build flavors are switched with `#if CORE / GDI / WPF` ([XGraphics.cs][psh-xgraphics], [features][psh-features]).
  - PNG decoding in the Core build uses BigGustave, a public-domain library ([README][psh-readme]).
- **Fonts:**
  - OpenType only. Subsetting uses `OpenTypeFontFace.CreateFontSubset` ([OpenTypeFontFace.cs][psh-otff]).
  - Text is glyph-index encoded through cmap formats 4 and 12 ([glyph mapping][psh-glyph]).
  - The Core build needs an `IFontResolver` ([IFontResolver.cs][psh-ifontresolver], [first PDF][psh-first]).
  - There are no GSUB/GPOS table classes in `PdfSharp.OpenType`, so it does **no shaping** **(inference)** ([PdfSharp.OpenType][psh-opentype]).
- **Layout:**
  - PDFsharp itself has only `TextFormatter` ("simple text layout") ([features][psh-features]).
  - MigraDoc has a DOM (`Document → Section → Paragraph`) and separate renderers for PDF and RTF ([DOM][md-structure], [rendering][md-render], [MigraDoc source][md-src]).

**PDFsharp example** ([docs][psh-first]):
```csharp
PdfSharpLicense.SetAgplLicense();               // required since 6.5.0 / 7.0.0-preview-2
var document = new PdfDocument();
var page = document.AddPage();
var gfx = XGraphics.FromPdfPage(page);
var font = new XFont("Times New Roman", 20, XFontStyleEx.BoldItalic);
gfx.DrawString("Hello, PDFsharp!", font, XBrushes.Black,
    new XRect(0, 0, page.Width.Point, page.Height.Point), XStringFormats.Center);
document.Save(filename);
```

**MigraDoc example** ([structure][md-structure], [rendering][md-render]):
```csharp
var document = new Document();
var section = document.AddSection();
var paragraph = section.AddParagraph("Some text.");
var pdfRenderer = new PdfDocumentRenderer();
pdfRenderer.Document = document;
pdfRenderer.RenderDocument();
pdfRenderer.Save(Filename);
```

### 3.2 QuestPDF

**What it is:** a fluent C# layout engine for generating PDFs. The PDF bytes themselves are written by a custom native build of Skia.

- **.NET targets:** netstandard2.0, net5.0, net6.0, net8.0, net10.0 ([QuestPDF.csproj][qp-csproj]).
- **Native runtimes:** win-x86/x64/arm64, linux-x64/arm64/musl-x64, osx-x64/arm64 ([Runtimes][qp-runtimes]).
- **Activity:** 66 commits in the last 90 days; last commit 2026-11-28 ([commits][qp-commits]).
- **Features ([README][qp-readme], [features][qp-features]):**
  - Layout: tables, columns, headers and footers, page-break control, SVG, RTL, bidirectional text, "advanced text shaping", font fallback.
  - Document operations: merge, attachments, page extraction, encryption, overlay and underlay.
  - PDF/A-2a/b/u and 3a/b/u, PDF/UA-1, ZUGFeRD and Factur-X.
  - "Every build is automatically validated using … veraPDF and Mustang" ([README][qp-readme]).
- **Not in the docs:** signatures, forms, text extraction, rendering existing PDFs, HTML→PDF ([features][qp-features]).

**Architecture (from the source):**
- **Layout contract:**
  - `Element` has `abstract SpacePlan Measure(Size availableSpace)` and `abstract void Draw(Size availableSpace)` ([Element.cs][qp-element]).
  - A `SpacePlanType` is `Empty`, `Wrap`, `PartialRender` or `FullRender` ([SpacePlanType.cs][qp-spaceplan]).
- **PDF output:** `PdfDocumentCanvas` calls `SkPdfDocument.Create(...)` ([PdfDocumentCanvas.cs][qp-pdfcanvas]). That function P/Invokes `questpdf_skia_pdf_document_create` in the native `questpdf_skia` library ([SkPdfDocument.cs][qp-skpdf], [SkiaAPI.cs][qp-skiaapi]).
  - QuestPDF exposes **no COS object model** **(inference)**.
- **Text:** Skia's paragraph module (`questpdf_skia_paragraph_plan_layout`) ([SkParagraph.cs][qp-skpara]).
- **Bundled native libraries:** HarfBuzz, FreeType, libgrapheme, libpng, libjpeg-turbo, libwebp, zlib, qpdf ([ExternalDependencyLicenses][qp-deplic]).
- **Merge and encrypt:** a native qpdf job is driven by JSON (`qpdfjob_initialize_from_json`) ([QpdfAPI.cs][qp-qpdf]).

**Example** ([README][qp-readme]):
```csharp
Document.Create(container =>
{
    container.Page(page =>
    {
        page.Size(PageSizes.A4);
        page.Margin(2, Unit.Centimetre);
        page.Header().Text("Hello PDF!").SemiBold().FontSize(36);
        page.Content().Column(x => { x.Spacing(20); x.Item().Text(Placeholders.LoremIpsum()); });
        page.Footer().AlignCenter().Text(x => { x.Span("Page "); x.CurrentPageNumber(); });
    });
})
.GeneratePdf("hello.pdf");
```

### 3.3 iText Core for .NET (formerly iTextSharp)

**What it is:** the most complete open-source PDF SDK. iText writes the Java version first and ports it to .NET.

- **Owner:** Apryse Group NV holds the copyright ([PdfObject.cs][it-pdfobject]).
- **Java first:** "We develop in Java first, and then port to .NET" ([CONTRIBUTING.md][it-contrib]). The repo has a `port-hash` file ([port-hash][it-porthash]).
- **Packages:**
  - `itext` (since 8.0.1) plus `itext.bouncy-castle-adapter`. `itext7` is the old package ID; its last version is 9.8.0 ([NuGet itext][nuget-itext], [itext7][nuget-itext7], [README][it-readme]).
  - **.NET targets:** net461 and netstandard2.0.
- **Activity:** 80 commits in the last 90 days.
  - 9.8.1.1 is a security fix for two **signature-validation bypasses** ([release][it-rel]).
  - The 7.1, 7.2 and 8.0 lines got patches on the same day ([releases][it-releases]).
- **Core modules:** kernel, io, layout, forms, sign, pdfa, pdfua, barcodes, svg, styledxmlparser, hyph, font-asian, Bouncy Castle (including FIPS) ([itext/ folder][it-modules]).
- **Add-ons:**
  - pdfHTML (AGPL or commercial) ([NuGet][nuget-pdfhtml]).
  - pdfOCR, pdfSweep, pdfOptimizer, pdfXFA and RUPS ([README][it-readme]).
  - **pdfCalligraph** handles Arabic, Hebrew, Indic and Thai scripts and is a "Close-source addon" ([iTextSharp README][itsharp-readme]).

**Architecture (from the source):**
- **COS:** a single `PdfObject` hierarchy with type constants `ARRAY … STRING` ([PdfObject.cs][it-pdfobject]). There are no duplicate "direct" and "indirect" classes.
- **Typed model:** `PdfPage : PdfObjectWrapper<PdfDictionary>` ([PdfPage.cs][it-pdfpage], [PdfObjectWrapper.cs][it-wrapper]).
- **Parser:**
  - `PdfTokenizer` lives in `itext.io` ([PdfTokenizer.cs][it-tokenizer]).
  - `PdfReader` has a `StrictnessLevel` (default `LENIENT`) and an opt-in `SetUnethicalReading` that ignores permission flags ([PdfReader.cs][it-reader]).
- **Two drawing levels:**
  - Low level: `PdfCanvas`, one method per operator ([PdfCanvas.cs][it-canvas]).
  - High level: layout renderers. `IRenderer.Layout(LayoutContext)` returns a `LayoutResult` of `FULL`, `PARTIAL` or `NOTHING`, followed by `Draw(DrawContext)` ([IRenderer.cs][it-irenderer], [LayoutResult.cs][it-layoutresult]).
- **Text extraction:** `PdfCanvasProcessor` sends events to listeners such as `LocationTextExtractionStrategy` ([processor][it-processor], [strategy][it-strategy]).
- **Fonts:**
  - Subsetting: `TrueTypeFontSubsetter` and `CFFFontSubset` ([subsetter][it-ttsubset], [CFF][it-cffsubset]).
  - OpenType GSUB/GPOS readers ([GSUB][it-gsub]).
  - Shaping is a plug-in. `TypographyUtils` loads `iText.Typography` (pdfCalligraph) by reflection and otherwise falls back to `DefaultTypographyApplier` ([TypographyUtils.cs][it-typo]).
- **Other modules:** `PdfMerger` ([PdfMerger.cs][it-merger]), `PdfAcroForm` ([forms][it-acroform]), `PdfSigner` ([sign][it-signer]), `PdfADocument` and `PdfUADocument` ([pdfa][it-pdfa], [pdfua][it-pdfua]).

**Example** ([README][it-readme]):
```csharp
using var document = new Document(new PdfDocument(new PdfWriter("helloworld-pdf.pdf")));
document.Add(new Paragraph("Hello World!"));
```

### 3.4 PdfPig (UglyToad)

**What it is:** the strongest permissive library for **reading** PDFs. It "started as an effort to port PDFBox to C#" ([README][pig-readme]).

- **API stability:** the README warns it is pre-1.0: "minor versions will change the public API without warning" ([README][pig-readme]).
- **.NET targets:** net462, net471, netstandard2.0/2.1, net6.0, net8.0, net9.0 ([csproj][pig-csproj]).
- **Activity:** **99 commits in the last 90 days**, the most of any library here. Nightly alphas ship every few days ([commits][pig-commits], [NuGet][nuget-pig]).
- **Features:**
  - Text extraction, with layout analysis to get words and reading order ([README][pig-readme], [DocumentLayoutAnalysis][pig-dla]).
  - Opens encrypted files ([Encryption][pig-enc]).
  - Reads AcroForm fields ([AcroForms][pig-acro]).
- **Writer:**
  - `PdfDocumentBuilder` supports Standard 14 and TrueType fonts. The README says `AddText` supports "only ASCII text", which may be outdated because a `CompositeTrueTypeWritingFont` exists **(unverified)** ([README][pig-readme], [Writer][pig-writer]).
  - Also `PdfMerger`, `PdfIncrementalUpdateBuilder`, `XmpWriter`, and PDF/A A1B, A1A, A2B, A2A, A3B, A3A ([PdfAStandard.cs][pig-pdfa]).
  - Not supported: "Editing forms", copying annotations, "Adding or removing text with existing fonts" ([README][pig-readme]).
  - There is no encryption on write, because the Writer folder has no encryption code **(inference)**.
  - There is no rasterizer.

**Architecture (from the source):**
- **Separate assemblies:** `PdfPig.Core`, `.Tokens`, `.Tokenization`, `.Fonts`, `.DocumentLayoutAnalysis`, plus the main assembly ([src][pig-src]).
- **Lexer:** one tokenizer per token type (`ArrayTokenizer`, `DictionaryTokenizer`, `HexTokenizer`, …) and a `CoreTokenScanner` ([Tokenization][pig-tokenization]). A `PdfTokenScanner` resolves objects ([PdfTokenScanner.cs][pig-scanner]).
- **Broken-file recovery:** `XrefBruteForcer` and `BruteForceSearcher` ([XrefBruteForcer.cs][pig-xrefbf], [BruteForceSearcher.cs][pig-bfs]).
- **Fonts:** parsers for Type 1, CFF and TrueType, plus AFM and Standard 14 data ([Fonts][pig-fonts]). The writer subsets with `TrueTypeSubsetter` and builds a ToUnicode CMap ([TrueTypeWritingFont.cs][pig-ttwf]).

**Example** ([README][pig-readme]):
```csharp
using (PdfDocument document = PdfDocument.Open(@"C:\Documents\document.pdf"))
    foreach (Page page in document.GetPages())
    {
        string text = ContentOrderTextExtractor.GetText(page);
        IEnumerable<Word> words = page.GetWords(NearestNeighbourWordExtractor.Instance);
    }

var builder = new PdfDocumentBuilder();
PdfPageBuilder page = builder.AddPage(PageSize.A4);
PdfDocumentBuilder.AddedFont font = builder.AddStandard14Font(Standard14Font.Helvetica);
page.AddText("Hello World!", 12, new PdfPoint(25, 700), font);
File.WriteAllBytes("newPdf.pdf", builder.Build());
```

### 3.5 PDFium wrappers (PDFiumCore, PDFtoImage, Docnet.Core)

**What they are:** .NET bindings to PDFium, Google's C++ PDF engine. Its public C API is a set of headers: `fpdfview`, `fpdf_text`, `fpdf_edit`, `fpdf_ppo` (import pages), `fpdf_save`, `fpdf_formfill`, `fpdf_annot`, `fpdf_signature`, `fpdf_structtree`, … ([public/][pdfium-public]). The signature API is **getters only**, such as `FPDF_GetSignatureObject` and `FPDFSignatureObj_GetContents` ([fpdf_signature.h][pdfium-sig]).

| Wrapper | License | Latest | Activity | Notes |
|---|---|---|---|---|
| [PDFiumCore][pdfiumcore] | Apache-2.0 | NuGet 157.0.8100 (2026-10-15); GitHub release v159.0.8152.0 (2026-11-10) | 7 commits in 90 days | Raw P/Invoke bindings **generated with CppSharp** from the headers in [pdfium-binaries][pdfium-bin]. netstandard2.1, net5/6/8 ([README][pdfiumcore]) |
| [PDFtoImage][pdftoimage] | MIT | 5.4.0 (2026-08-16); 6.0.0-preview.2 (2026-10-26) | 9 commits in 90 days | "uses PDFium for rendering and SkiaSharp for images". Targets include browser, Android and iOS ([README][pdftoimage], [NuGet][nuget-pdftoimage]) |
| [Docnet.Core][docnet] | MIT | 2.6.0 (2023-09-04) | **0 commits; last one 2023-09-27** | Effectively unmaintained ([NuGet][nuget-docnet]) |

**Example** ([PDFtoImage README][pdftoimage]):
```csharp
using var pdf = File.OpenRead("document.pdf");
PDFtoImage.Conversion.SavePng(imageFilename: "page1.png", pdfStream: pdf, page: 0);
```

### 3.6 MuPDF.NET (Artifex)

**What it is:** a .NET port of the PyMuPDF API on top of the native MuPDF engine ([README][mu-readme]).
- **Bindings:** generated with SWIG (`_wrap_swig40.py`) ([MuPDF/][mu-swig]).
- **Dependencies:** `MuPDF.NativeAssets`, SkiaSharp, Newtonsoft.Json and SharpZipLib ([nuspec][nuget-mupdf]).
- **Features ([README][mu-readme]):**
  - Text extraction (text, JSON, HTML), rendering to PNG/JPEG/TIFF, annotations and redaction.
  - Merge and split, encryption, forms, OCR through Tesseract, Markdown/JSON output for LLMs.
- **License:** non-commercial only. You may not "distribute modified versions of the source code" ([LICENSE.md][mu-lic]).
- **Activity:** 46 commits in the last 90 days.

**Example** ([README][mu-readme]):
```csharp
Document doc = new Document("document.pdf");
TextPage tpage = doc[0].GetTextPage();
Console.WriteLine(tpage.ExtractText());
```

### 3.7 Commercial libraries (short)

| | Syncfusion PDF | Aspose.PDF | IronPDF |
|---|---|---|---|
| **Engine** | "100% managed C#" ([overview][sf-overview]). HTML→PDF is a separate package that "uses the advanced Blink rendering engine" ([NuGet][nuget-sf-html]) | "written in managed C#" ([nuspec][nuget-aspose]). Depends on `System.Drawing.Common`, which is Windows-only since .NET 6 ([MS Learn][ms-sdc]) | Embedded Chromium: "IronPDF leverages an embedded Google Chromium rendering engine" ([tutorial][iron-tut]). Uses the native packages `IronPdf.Native.Chrome.*` and `IronSoftware.Native.PdfModel` ([nuspec][nuget-iron]) |
| **.NET targets** | netstandard2.0, net8/9/10/11 ([NuGet][nuget-sf]) | net48, netstandard2.0, net8/9/10 ([NuGet][nuget-aspose]) | netstandard2.0 on NuGet. The site lists .NET 10 down to .NET Framework 4.6.2 ([features][iron-features]) |
| **Forms, signatures, standards** | AcroForm + XFA, sign and validate, PDF/A up to A-4F, tagged PDF/UA ([overview][sf-overview]) | AcroForms + XFA, PAdES signatures, PDF/A and PDF/UA ([docs][as-docs]) | Forms, PDF/A-1 to A-3, PDF/UA-1 ([features][iron-features]) |
| **Rendering to images** | `Syncfusion.PdfToImageConverter.Net` (uses SkiaSharp; the docs don't name the engine) ([NuGet][nuget-sf-img]) | `PngDevice`, `JpegDevice`, `TiffDevice`, … ([docs][as-img]) | ([how-to][iron-raster]) |
| **Other** | Depends on the `Syncfusion.Licensing` and `Syncfusion.Telemetry` packages ([nuspec][nuget-sf]). OCR uses Tesseract ([overview][sf-overview]) | Merge ([docs][as-merge]), text extraction ([docs][as-text]), signing ([docs][as-sign]) | Signing with PFX, HSM (PKCS#11) and RFC 3161 timestamps ([features][iron-features]) |
| **Example** | `graphics.DrawString("Hello World!!!", font, PdfBrushes.Black, new PointF(0, 0));` ([docs][sf-hello]) | `page.Paragraphs.Add(new Aspose.Pdf.Text.TextFragment("Hello World!"));` ([docs][as-hello]) | `IronPdf.ChromePdfRenderer.StaticRenderHtmlAsPdf("<p>Hello World</p>").SaveAs("pixelperfect.pdf");` ([tutorial][iron-tut]) |

---

## 4. Architecture comparison

| Library | Object model layers | Who writes the PDF bytes | Drawing / render backend | Fonts: embed, subset, shape | Layout engine | API style |
|---|---|---|---|---|---|---|
| **PdfOmnibus (today)** | COS (`PdfObject` and 9 classes), built at save time from `PdfDocument`/`PdfPage` | C# (`PdfFileWriter`) | Content-stream operators (`ContentBuilder`) | Standard 14 only (WinAnsi) | – | Fluent, operator-level |
| PDFsharp | `PdfItem` → `PdfObject` → typed dictionaries (`PdfPage : PdfDictionary`) | C# | `XGraphics` (System.Drawing-like) in Core, GDI and WPF builds | OpenType; subset yes; shaping no **(inference)** | `TextFormatter`; MigraDoc DOM + renderers | Imperative drawing + DOM (MigraDoc) |
| QuestPDF | None exposed | **Native Skia** (SkPDF) | Skia canvas | HarfBuzz, FreeType (native); subset yes | **Measure → SpacePlan → Draw** | Fluent declarative |
| iText | `PdfObject` → `PdfObjectWrapper<PdfDictionary>` | C# | `PdfCanvas` (operators) | TrueType and CFF subset; GSUB/GPOS readers; full shaping only in the closed add-on | **Renderer.Layout → FULL / PARTIAL / NOTHING → Draw** | DOM-ish (`Document.Add`) + low-level canvas |
| PdfPig | Tokens (`DictionaryToken`, …) → `Page` and `Letter` read model | C# (builder) | None (no rasterizer) | Reads Type 1, CFF, TrueType; writer subsets TrueType | – | Read API + builder |
| PDFium | Opaque handles (C API) | Native C++ | Native rasterizer | Native | – | Raw P/Invoke |
| MuPDF.NET | PyMuPDF-style objects (SWIG) | Native C | Native rasterizer | Native | – | Object API |
| Syncfusion | Not checked | C# | `PdfGraphics` | Not checked | Grid/table elements | Imperative drawing |
| Aspose | Not checked | C# | Not checked | Not checked | Paragraph model | DOM |
| IronPDF | Not checked | Native (Chromium + PdfModel) | Chromium | Chromium | HTML/CSS | HTML-first |

**Rough size** (non-test `.cs` files counted from the GitHub tree API on 2026-11-29):

| Library | Files |
|---|---|
| PdfOmnibus | 22 |
| QuestPDF | ~251 (plus native Skia, HarfBuzz, qpdf) |
| PdfPig | ~946 |
| PDFsharp + MigraDoc | ~1,013 |
| iText Core | ~2,382 (plus add-ons) |

**Maintenance snapshot** (GitHub API, commits on the default branch since 2026-08-31):

| Repo | Commits in 90 days | Last commit | Stars |
|---|---|---|---|
| [UglyToad/PdfPig][pig-commits] | 99 | 2026-11-29 | 2.6k |
| [itext/itext-dotnet][it-commits] | 80 | 2026-11-27 | 1.9k |
| [QuestPDF/QuestPDF][qp-commits] | 66 | 2026-11-28 | 14.2k |
| [ArtifexSoftware/MuPDF.NET][mu-commits] | 46 | 2026-11-27 | 114 |
| [sungaila/PDFtoImage][pdftoimage] | 9 | 2026-11-08 | 381 |
| [Dtronix/PDFiumCore][pdfiumcore] | 7 | 2026-11-10 | 197 |
| [empira/PDFsharp][psh-commits] | 2 | 2026-10-19 | 1.0k |
| [GowenGit/docnet][docnet] | 0 | 2023-09-27 | 592 |

---

## 5. Lessons for PdfOmnibus

### Decide now, before Phase 2

- **Pick a license and add a `LICENSE` file.** The repo has none yet.
  - The gap in the market is a *permissive*, managed, full-stack library (see finding 2).
  - MIT or Apache-2.0 keeps that option open.
- **Only borrow code from permissive sources.**
  - Fine, with attribution: PdfPig (Apache-2.0), PDFsharp **≤ 6.2.4** (MIT), QuestPDF **≤ 2022.12.15** (MIT), PDFium (BSD/Apache).
  - Not fine if PdfOmnibus stays permissive: PDFsharp ≥ 6.5, iText, QuestPDF ≥ 2023.4, MuPDF. Read them to learn, but don't copy their code. (This is a design rule, not legal advice.)
- **Back the high-level model with COS objects.**
  - Today `PdfDocument.BuildObjects` creates the catalog, pages and fonts only at save time.
  - Stage 2 (parse, then edit, then save) needs `PdfPage` to *be* or *wrap* a `PdfDictionary`, the way PDFsharp and iText do ([PdfPage.cs][psh-pdfpage], [PdfObjectWrapper.cs][it-wrapper]).
  - Prefer iText's wrapper (composition). It keeps the COS classes simple.
- **Keep one COS hierarchy.** PdfOmnibus's `PdfObject` + `PdfReference` is already closer to iText than to PDFsharp's `PdfInteger` / `PdfIntegerObject` duplication. Keep it that way.

### Per phase

| Phase | Copy | Avoid | Realistic scope |
|---|---|---|---|
| **1. File writer** (done) | Add xref streams and object streams later as a writer option. PDFsharp still doesn't write object streams ([FAQ][psh-faq]) | Building COS objects only at save time (see above) | Done. Add the wrapper model next |
| **2. Graphics** | iText's split: one method per operator (`PdfCanvas`) under a higher layer. `ContentBuilder` already follows this, so keep the spec operator names | PDFsharp's System.Drawing mirror with `#if GDI/WPF/CORE` build flavors ([XGraphics.cs][psh-xgraphics]) | Paths, colors, `cm`, `q`/`Q` with state checks (like the existing `_inTextObject` guard) |
| **3. Images** | Copy JPEG unchanged as `DCTDecode`. Decode PNG in managed code; PDFsharp Core uses public-domain BigGustave ([README][psh-readme]) | `System.Drawing.Common`, which is Windows-only since .NET 6 ([MS Learn][ms-sdc]) and which Aspose still depends on | JPEG + PNG (alpha → SMask). Skip TIFF, GIF and BMP |
| **4. Fonts** | Glyph-index encoding with Identity-H + ToUnicode + subsetting. Every managed library does this ([PDFsharp][psh-glyph], [iText][it-ttsubset], [PdfPig][pig-ttwf]). Add a font-resolver seam instead of OS font lookup ([IFontResolver][psh-ifontresolver]). Use PdfPig's Standard 14 / AFM code as a reference ([Fonts][pig-fonts]) | Subsetting CFF/PostScript-outline fonts early: iText needs a whole separate `CFFFontSubset` ([CFF][it-cffsubset]) | TrueType (`glyf`) fonts only first |
| **5. Text layout** | Put shaping behind an interface with a "no shaping" default, like iText's `TypographyUtils` / `DefaultTypographyApplier` ([source][it-typo]). QuestPDF shows that HarfBuzz handles RTL and bidi ([README][qp-readme]) | Making HarfBuzzSharp (native) a hard dependency of the core package | Latin text + kerning + UAX #14 first. HarfBuzz and UAX #9 in an optional package |
| **6. Document features** | PDFsharp's `Keys` classes with `[KeyInfo(version, required/optional)]` put the spec into the code, which fits a learning library ([PdfPage.cs][psh-pdfpage]) | – | Fine as planned |
| **7. Parser** | PdfPig's layout: separate Tokens and Tokenization projects, one tokenizer per token type, **brute-force xref recovery** ([Tokenization][pig-tokenization], [XrefBruteForcer][pig-xrefbf]). iText's `StrictnessLevel`, lenient by default ([PdfReader.cs][it-reader]) | A strict-only parser | Xref tables + streams, object streams, standard filters, recovery. **Move decryption (RC4/AES read side) here from Phase 10.** PdfPig reads encrypted files without writing them ([Encryption][pig-enc]) |
| **8. Editing** | iText `PdfMerger` ([source][it-merger]) and PdfPig `PdfIncrementalUpdateBuilder` ([Writer][pig-writer]) | Calling native qpdf as QuestPDF does ([QpdfAPI.cs][qp-qpdf]): it defeats the "from the spec" goal | Merge, split, stamp, incremental append |
| **9. Text extraction** | iText's interpreter-plus-listener split ([processor][it-processor], [strategy][it-strategy]). PdfPig's letters → words → reading order, and its warning that raw content order "is rarely ever the text in the order you want" ([README][pig-readme]) | Returning content-stream order as "the text" | Letters with positions + simple reading order. Layout analysis is optional |
| **10. Forms and security** | PDFsharp's split of `PdfEncryptionV1To4` and `PdfEncryptionV5` (AES-256) ([Pdf.Security.Encryption][psh-enc]). A pluggable signer ([PDFsharp signatures][psh-sig]) on top of .NET's [`SignedCms`][ms-signedcms] | Signature **validation** early. iText just shipped fixes for two validation bypasses ([9.8.1.1][it-rel]) | Encrypt → sign (CMS) → fill forms. Validation comes last, if at all |
| **11. PDF/A and PDF/UA** | Run **veraPDF in CI on every build**, as QuestPDF does ([README][qp-readme]). Do level B (visual) before level A (tagged), as PdfPig's enum documents ([PdfAStandard.cs][pig-pdfa]) | PDFsharp's coupling, where PDF/A currently requires creating a `UAManager` ([PDF/A][psh-pdfa]) | PDF/A-2b first, then PDF/UA-1 |
| **12. Layout engine** | QuestPDF's small contract: `Measure(Size) → SpacePlan {Empty, Wrap, PartialRender, FullRender}`, then `Draw` ([Element.cs][qp-element], [SpacePlanType.cs][qp-spaceplan]). iText's FULL/PARTIAL/NOTHING is the same idea ([LayoutResult.cs][it-layoutresult]) | Depending on Skia | Text, column, row, table, page breaks, header and footer |

### Scope reality check

- PdfOmnibus has 22 files. PdfPig has about 946 and iText Core about 2,382, and both have years of work and paid teams or many contributors behind them (section 4).
- **Rendering pages to images** is not on the roadmap. Keep it that way: every library that renders uses a browser-grade native engine (PDFium, MuPDF, Chromium) or is commercial.
  - Suggestion: use PDFtoImage (MIT) in **tests only**, for visual regression checks of PdfOmnibus's own output.
- **HTML→PDF** is out of scope. PDFsharp also refuses it ([FAQ][psh-faq]), iText sells it as an add-on, and IronPDF and Syncfusion embed Chromium or Blink.
- **Targets:** PdfOmnibus targets only `net10.0`. Most libraries here also target `netstandard2.0` for reach. Keeping net10.0 is fine for learning; revisit only if you publish to NuGet.
- **Realistic order:** finish Stage 1 (Phases 2 to 6), then Phase 7 with decryption, then Phase 9. That gives a creator plus a reader comparable to PDFsharp ≤ 6.2 combined with PdfPig. Phases 10 to 12 are each roughly a project of their own.

---

## 6. Unverified or open items

1. That iTextSharp **4.1.6** was the last LGPL/MPL version: only a community mirror says so ([schourode/iTextSharp-LGPL][itsharp-lgpl]).
2. **PDFsharp 1.5x license:** NuGet has only a URL, and that page no longer serves the old text. Historically it was MIT, but I couldn't confirm it.
3. **PDFsharp `AGPL-3.0-only` (NuGet) vs "v3 or any later version" (LICENSE):** which one governs is a legal question.
4. That **PDFsharp development happens off GitHub:** inferred from zero-width-space commit messages and the docs' "Edit this page" links to Azure DevOps.
5. That **PDFsharp does no OpenType shaping:** inferred from the absence of GSUB/GPOS classes. No doc states it.
6. That **QuestPDF has no signatures, forms or text extraction:** they are "not mentioned" on its features page, not explicitly denied. "No COS object model" is inferred from the source.
7. That **iText Core can't render pages to images:** I found no module for it, but no doc says so.
8. **PdfPig:** the README's "only ASCII text" may be outdated, and "no encryption on write" is inferred from the Writer folder.
9. **Syncfusion:** the docs page doesn't name the rendering engine behind PdfToImageConverter.
10. **Aspose:** the HTML→PDF engine isn't stated. The feature list on the docs overview page was thin, so merge, text extraction and signing come from their own doc pages.
11. **IronPDF:** the licensing page doesn't say whether the trial adds a watermark. The remote "IronPDF Engine" appears in the docs navigation and the gRPC dependencies, but I didn't fetch its details.
12. **MuPDF.NET:** I didn't check the license of versions before December 2024. Signatures and PDF/A are not mentioned in its README.
13. **PDFiumCore:** GitHub has v159 (2026-11-10), but the newest on NuGet is 157.0.8100. It may not be published yet, or the NuGet index may be behind.

---

## 7. Method

- **Repos:** GitHub REST API for LICENSE contents at each tag and commit, file trees, releases, tags and commit counts (using `gh api`).
- **NuGet:** `api.nuget.org/v3/registration5-gz-semver2/{id}/index.json` for version, date, license expression and target frameworks per release. Also the `.nuspec` files from `v3-flatcontainer` for dependencies and descriptions.
- **Docs and pricing:** fetched from the vendors' own sites. No comparison blogs or "top 10" lists were used.

<!-- Link definitions -->
[psh-lic]: https://github.com/empira/PDFsharp/blob/master/LICENSE
[psh-lic-hist]: https://github.com/empira/PDFsharp/commits/master/LICENSE
[psh-lic-624]: https://github.com/empira/PDFsharp/blob/v6.2.4/LICENSE
[psh-lic-7p1]: https://github.com/empira/PDFsharp/blob/v7.0.0-preview-1/LICENSE
[psh-lic-650]: https://github.com/empira/PDFsharp/blob/v6.5.0/LICENSE
[psh-commit-650]: https://github.com/empira/PDFsharp/commit/96d5ef81d3
[psh-commit-7p2]: https://github.com/empira/PDFsharp/commit/110751d6cc
[psh-log650]: https://github.com/empira/PDFsharp/blob/release/6.5.0/docs/change-log/gn-v6.5.0-log.md
[psh-log7p2]: https://github.com/empira/PDFsharp/blob/master/docs/change-log/gn-v7.0.0-preview-2-log.md
[psh-log63]: https://github.com/empira/PDFsharp/blob/master/docs/change-log/gn-v6.3.0-log.md
[psh-readme]: https://github.com/empira/PDFsharp/blob/master/README.md
[psh-commits]: https://github.com/empira/PDFsharp/commits/master
[psh-price]: https://pdfsharp.com/Pricing
[psh-docs-lic]: https://docs.pdfsharp.net/General/License/License.html
[psh-docs-faq]: https://docs.pdfsharp.net/General/License/License-FAQ.html
[psh-loading]: https://docs.pdfsharp.net/General/License/License-loading.html
[psh-features]: https://docs.pdfsharp.net/PDFsharp/Overview/Features.html
[psh-faq]: https://docs.pdfsharp.net/PDFsharp/Overview/FAQ.html
[psh-pdfa]: https://docs.pdfsharp.net/PDFsharp/Topics/PDF-Features/Archiving.html
[psh-ua]: https://docs.pdfsharp.net/PDFsharp/Topics/PDF-Features/Accessibility.html
[psh-sig]: https://docs.pdfsharp.net/PDFsharp/Topics/PDF-Features/Signatures.html
[psh-glyph]: https://docs.pdfsharp.net/PDFsharp/Topics/Fonts/Glyph-Mapping.html
[psh-first]: https://docs.pdfsharp.net/PDFsharp/Topics/Start/First-PDF.html
[psh-pdfitem]: https://github.com/empira/PDFsharp/blob/master/src/foundation/src/PDFsharp/src/PdfSharp/Pdf/PdfItem.cs
[psh-pdfobject]: https://github.com/empira/PDFsharp/blob/master/src/foundation/src/PDFsharp/src/PdfSharp/Pdf/PdfObject.cs
[psh-pdf-folder]: https://github.com/empira/PDFsharp/tree/master/src/foundation/src/PDFsharp/src/PdfSharp/Pdf
[psh-pdfpage]: https://github.com/empira/PDFsharp/blob/master/src/foundation/src/PDFsharp/src/PdfSharp/Pdf/PdfPage.cs
[psh-io]: https://github.com/empira/PDFsharp/tree/master/src/foundation/src/PDFsharp/src/PdfSharp/Pdf.IO
[psh-content]: https://github.com/empira/PDFsharp/tree/master/src/foundation/src/PDFsharp/src/PdfSharp/Pdf.Content
[psh-xgraphics]: https://github.com/empira/PDFsharp/blob/master/src/foundation/src/PDFsharp/src/PdfSharp/Drawing/XGraphics.cs
[psh-otff]: https://github.com/empira/PDFsharp/blob/master/src/foundation/src/shared/src/PdfSharp.OpenType/OpenTypeFontFace.cs
[psh-opentype]: https://github.com/empira/PDFsharp/tree/master/src/foundation/src/shared/src/PdfSharp.OpenType
[psh-ifontresolver]: https://github.com/empira/PDFsharp/blob/master/src/foundation/src/PDFsharp/src/PdfSharp/Fonts/IFontResolver.cs
[psh-enc]: https://github.com/empira/PDFsharp/tree/master/src/foundation/src/PDFsharp/src/PdfSharp/Pdf.Security.Encryption
[md-structure]: https://docs.pdfsharp.net/MigraDoc/DOM/Document/DocumentStructure.html
[md-render]: https://docs.pdfsharp.net/MigraDoc/DOM/Document/Rendering.html
[md-src]: https://github.com/empira/PDFsharp/tree/master/src/foundation/src/MigraDoc/src
[nuget-psh]: https://www.nuget.org/packages/PDFsharp#versions-body-tab
[nuget-psh-reg]: https://api.nuget.org/v3/registration5-gz-semver2/pdfsharp/index.json
[nuget-psh-624]: https://www.nuget.org/packages/PDFsharp/6.2.4
[nuget-psh-7p1]: https://www.nuget.org/packages/PDFsharp/7.0.0-preview-1
[nuget-psh-650]: https://www.nuget.org/packages/PDFsharp/6.5.0
[nuget-psh-7p2]: https://www.nuget.org/packages/PDFsharp/7.0.0-preview-2
[qp-lic]: https://github.com/QuestPDF/QuestPDF/blob/main/LICENSE.md
[qp-lic-mit]: https://github.com/QuestPDF/QuestPDF/blob/356dbb020d/LICENSE.md
[qp-lic-hist]: https://github.com/QuestPDF/QuestPDF/commits/main/LICENSE.md
[qp-price]: https://www.questpdf.com/pricing
[qp-readme]: https://github.com/QuestPDF/QuestPDF/blob/main/README.md
[qp-features]: https://www.questpdf.com/features-overview.html
[qp-commits]: https://github.com/QuestPDF/QuestPDF/commits/main
[qp-csproj]: https://github.com/QuestPDF/QuestPDF/blob/main/src/dotnet/library/QuestPDF/QuestPDF.csproj
[qp-runtimes]: https://github.com/QuestPDF/QuestPDF/tree/main/src/dotnet/library/QuestPDF/Runtimes
[qp-settings]: https://github.com/QuestPDF/QuestPDF/blob/main/src/dotnet/library/QuestPDF/Settings.cs
[qp-element]: https://github.com/QuestPDF/QuestPDF/blob/main/src/dotnet/library/QuestPDF/Infrastructure/Element.cs
[qp-spaceplan]: https://github.com/QuestPDF/QuestPDF/blob/main/src/dotnet/library/QuestPDF/Drawing/SpacePlanType.cs
[qp-pdfcanvas]: https://github.com/QuestPDF/QuestPDF/blob/main/src/dotnet/library/QuestPDF/Drawing/DocumentCanvases/PdfDocumentCanvas.cs
[qp-skpdf]: https://github.com/QuestPDF/QuestPDF/blob/main/src/dotnet/library/QuestPDF/Skia/SkPdfDocument.cs
[qp-skiaapi]: https://github.com/QuestPDF/QuestPDF/blob/main/src/dotnet/library/QuestPDF/Skia/SkiaAPI.cs
[qp-skpara]: https://github.com/QuestPDF/QuestPDF/blob/main/src/dotnet/library/QuestPDF/Skia/Text/SkParagraph.cs
[qp-deplic]: https://github.com/QuestPDF/QuestPDF/tree/main/src/dotnet/library/QuestPDF/Resources/ExternalDependencyLicenses
[qp-qpdf]: https://github.com/QuestPDF/QuestPDF/blob/main/src/dotnet/library/QuestPDF/Qpdf/QpdfAPI.cs
[nuget-qp]: https://www.nuget.org/packages/QuestPDF#versions-body-tab
[nuget-qp-2023]: https://www.nuget.org/packages/QuestPDF/2023.4.0
[it-lic]: https://github.com/itext/itext-dotnet/blob/develop/LICENSE.md
[it-readme]: https://github.com/itext/itext-dotnet/blob/develop/README.md
[it-contrib]: https://github.com/itext/itext-dotnet/blob/develop/CONTRIBUTING.md
[it-porthash]: https://github.com/itext/itext-dotnet/blob/develop/port-hash
[it-rel]: https://github.com/itext/itext-dotnet/releases/tag/9.8.1.1
[it-releases]: https://github.com/itext/itext-dotnet/releases
[it-commits]: https://github.com/itext/itext-dotnet/commits/develop
[it-buy]: https://itextpdf.com/how-buy
[it-modules]: https://github.com/itext/itext-dotnet/tree/develop/itext
[it-pdfobject]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.kernel/itext/kernel/pdf/PdfObject.cs
[it-pdfpage]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.kernel/itext/kernel/pdf/PdfPage.cs
[it-wrapper]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.kernel/itext/kernel/pdf/PdfObjectWrapper.cs
[it-tokenizer]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.io/itext/io/source/PdfTokenizer.cs
[it-reader]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.kernel/itext/kernel/pdf/PdfReader.cs
[it-canvas]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.kernel/itext/kernel/pdf/canvas/PdfCanvas.cs
[it-irenderer]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.layout/itext/layout/renderer/IRenderer.cs
[it-layoutresult]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.layout/itext/layout/layout/LayoutResult.cs
[it-processor]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.kernel/itext/kernel/pdf/canvas/parser/PdfCanvasProcessor.cs
[it-strategy]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.kernel/itext/kernel/pdf/canvas/parser/listener/LocationTextExtractionStrategy.cs
[it-ttsubset]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.io/itext/io/font/TrueTypeFontSubsetter.cs
[it-cffsubset]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.io/itext/io/font/CFFFontSubset.cs
[it-gsub]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.io/itext/io/font/otf/GlyphSubstitutionTableReader.cs
[it-typo]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.layout/itext/layout/renderer/TypographyUtils.cs
[it-merger]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.kernel/itext/kernel/utils/PdfMerger.cs
[it-acroform]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.forms/itext/forms/PdfAcroForm.cs
[it-signer]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.sign/itext/signatures/PdfSigner.cs
[it-pdfa]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.pdfa/itext/pdfa/PdfADocument.cs
[it-pdfua]: https://github.com/itext/itext-dotnet/blob/develop/itext/itext.pdfua/itext/pdfua/PdfUADocument.cs
[nuget-itext]: https://www.nuget.org/packages/itext/9.8.1.1
[nuget-itext7]: https://www.nuget.org/packages/itext7
[nuget-pdfhtml]: https://www.nuget.org/packages/itext.pdfhtml/6.3.4
[itsharp-readme]: https://github.com/itext/itextsharp/blob/develop/README.md
[nuget-itextsharp]: https://www.nuget.org/packages/iTextSharp/5.5.13.7
[nuget-itextsharp-505]: https://www.nuget.org/packages/iTextSharp/5.0.5
[itsharp-lgpl]: https://github.com/schourode/iTextSharp-LGPL
[pig-lic]: https://github.com/UglyToad/PdfPig/blob/master/LICENSE
[pig-readme]: https://github.com/UglyToad/PdfPig/blob/master/README.md
[pig-commits]: https://github.com/UglyToad/PdfPig/commits/master
[pig-csproj]: https://github.com/UglyToad/PdfPig/blob/master/src/UglyToad.PdfPig/UglyToad.PdfPig.csproj
[pig-src]: https://github.com/UglyToad/PdfPig/tree/master/src
[pig-tokenization]: https://github.com/UglyToad/PdfPig/tree/master/src/UglyToad.PdfPig.Tokenization
[pig-scanner]: https://github.com/UglyToad/PdfPig/blob/master/src/UglyToad.PdfPig/Tokenization/Scanner/PdfTokenScanner.cs
[pig-xrefbf]: https://github.com/UglyToad/PdfPig/blob/master/src/UglyToad.PdfPig/Parser/FileStructure/XrefBruteForcer.cs
[pig-bfs]: https://github.com/UglyToad/PdfPig/blob/master/src/UglyToad.PdfPig/Parser/Parts/BruteForceSearcher.cs
[pig-fonts]: https://github.com/UglyToad/PdfPig/tree/master/src/UglyToad.PdfPig.Fonts
[pig-ttwf]: https://github.com/UglyToad/PdfPig/blob/master/src/UglyToad.PdfPig/Writer/Fonts/TrueTypeWritingFont.cs
[pig-writer]: https://github.com/UglyToad/PdfPig/tree/master/src/UglyToad.PdfPig/Writer
[pig-pdfa]: https://github.com/UglyToad/PdfPig/blob/master/src/UglyToad.PdfPig/Writer/PdfAStandard.cs
[pig-enc]: https://github.com/UglyToad/PdfPig/tree/master/src/UglyToad.PdfPig/Encryption
[pig-acro]: https://github.com/UglyToad/PdfPig/tree/master/src/UglyToad.PdfPig/AcroForms
[pig-dla]: https://github.com/UglyToad/PdfPig/tree/master/src/UglyToad.PdfPig.DocumentLayoutAnalysis
[nuget-pig]: https://www.nuget.org/packages/PdfPig#versions-body-tab
[pdfium-lic]: https://pdfium.googlesource.com/pdfium/+/refs/heads/main/LICENSE
[pdfium-public]: https://pdfium.googlesource.com/pdfium/+/refs/heads/main/public/
[pdfium-sig]: https://pdfium.googlesource.com/pdfium/+/refs/heads/main/public/fpdf_signature.h
[pdfium-bin]: https://github.com/bblanchon/pdfium-binaries
[pdfiumcore]: https://github.com/Dtronix/PDFiumCore
[pdftoimage]: https://github.com/sungaila/PDFtoImage
[nuget-pdftoimage]: https://www.nuget.org/packages/PDFtoImage#versions-body-tab
[docnet]: https://github.com/GowenGit/docnet
[nuget-docnet]: https://www.nuget.org/packages/Docnet.Core/2.6.0
[mu-lic]: https://github.com/ArtifexSoftware/MuPDF.NET/blob/main/LICENSE.md
[mu-readme]: https://github.com/ArtifexSoftware/MuPDF.NET/blob/main/README.md
[mu-swig]: https://github.com/ArtifexSoftware/MuPDF.NET/tree/main/MuPDF
[mu-commits]: https://github.com/ArtifexSoftware/MuPDF.NET/commits/main
[mupdf-copying]: https://github.com/ArtifexSoftware/mupdf/blob/master/COPYING
[nuget-mupdf]: https://www.nuget.org/packages/MuPDF.NET/4.1.2
[sf-comm]: https://www.syncfusion.com/products/communitylicense
[sf-price]: https://www.syncfusion.com/sales/teamlicense
[sf-overview]: https://help.syncfusion.com/document-processing/pdf/pdf-library/net/overview
[sf-hello]: https://help.syncfusion.com/document-processing/pdf/pdf-library/net/create-pdf-file-in-c-sharp-vb-net
[nuget-sf]: https://www.nuget.org/packages/Syncfusion.Pdf.Net.Core/35.2.13
[nuget-sf-html]: https://www.nuget.org/packages/Syncfusion.HtmlToPdfConverter.Net.Windows/35.2.13
[nuget-sf-img]: https://www.nuget.org/packages/Syncfusion.PdfToImageConverter.Net/35.2.13
[as-price]: https://purchase.aspose.com/pricing/pdf/net/
[as-lic]: https://docs.aspose.com/pdf/net/licensing/
[as-docs]: https://docs.aspose.com/pdf/net/
[as-hello]: https://docs.aspose.com/pdf/net/hello-world-example/
[as-img]: https://docs.aspose.com/pdf/net/convert-pdf-to-images-format/
[as-merge]: https://docs.aspose.com/pdf/net/merge-pdf-documents/
[as-text]: https://docs.aspose.com/pdf/net/extract-text-from-pdf/
[as-sign]: https://docs.aspose.com/pdf/net/digitally-sign-pdf-file/
[nuget-aspose]: https://www.nuget.org/packages/Aspose.PDF/26.11.0
[iron-lic]: https://ironpdf.com/licensing/
[iron-features]: https://ironpdf.com/features/
[iron-tut]: https://ironpdf.com/tutorials/html-to-pdf/
[iron-raster]: https://ironpdf.com/how-to/rasterize-pdf-to-images/
[nuget-iron]: https://www.nuget.org/packages/IronPdf/2026.11.1
[ms-sdc]: https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/6.0/system-drawing-common-windows-only
[ms-signedcms]: https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.pkcs.signedcms
