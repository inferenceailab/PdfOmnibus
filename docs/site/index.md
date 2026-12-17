# PdfOmnibus

A PDF library for .NET, written from ISO 32000: create documents and lay them out, open and edit existing files,
extract text, fill and create forms, sign and verify signatures, encrypt, and write PDF/A and PDF/UA. MIT licensed,
with no native dependencies.

```
dotnet add package PdfOmnibus
```

The packages are `PdfOmnibus`, `PdfOmnibus.Shaping.HarfBuzz`, `PdfOmnibus.Fo` (XSL-FO) and `PdfOmnibus.Html` (HTML and
CSS), each with the namespace of its name.

## Where to start

- **[Getting started](guide/getting-started.md):** from installing the package to a first PDF, and the ideas the rest builds on.
- **Guides for each area:** [text and fonts](guide/text-and-fonts.md), [images](guide/images.md),
  [the layout engine](guide/layout.md), [opening, editing and merging](guide/editing.md),
  [text extraction](guide/text-extraction.md), [forms, signatures and encryption](guide/forms-and-signatures.md),
  [PDF/A and PDF/UA](guide/standards.md).
- **[API reference](api/PdfOmnibus.yml):** every public type and member, from the source's documentation.
- **[`PdfDocument`](api/PdfOmnibus.PdfDocument.yml):** the document, new or opened: pages, metadata, saving, signing.
- **[`ComposeExtensions.Compose`](api/PdfOmnibus.Layout.ComposeExtensions.yml):** lay out pages with the fluent API.

The samples in the repository show each area in a program that runs.
