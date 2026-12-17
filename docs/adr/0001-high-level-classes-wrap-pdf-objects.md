# High-level classes wrap PDF objects

`PdfPage` and `DocumentInfo` hold the `PdfDictionary` that stores their data, and their properties read and write that dictionary directly. They keep no copy of the data. We chose this so PdfOmnibus can later open, edit and save existing files without losing anything: the parser finds a dictionary, PdfOmnibus wraps it, and keys PdfOmnibus doesn't understand are saved unchanged.

## Considered options

- **Build PDF objects at save time** (the first version of phase 1). `PdfPage` kept its own fields, and `BuildObjects` copied them into new dictionaries on save.
  - Simple, but it only works one way. A parsed page dictionary has nowhere to go, and any key without a matching field would be dropped on save.
  - Rejected because Stage 2 of the roadmap (read and edit) depends on round-tripping files.
- **Inheritance: `PdfPage : PdfDictionary`** (PDFsharp's approach). It works, but it has three costs:
  - The parser reads a plain dictionary before it knows it's a page, so it has to swap that object for a `PdfPage` afterwards.
  - An object has one class, but the spec lets one dictionary play two roles: a form field and its widget annotation can share a dictionary (ISO 32000-1, 12.5.6.19).
  - It mixes page logic into the object-model classes.
- **Wrapper: `PdfPage` holds a `PdfDictionary`** (iText's `PdfObjectWrapper<T>`). **Chosen.**
  - The parser can wrap a parsed dictionary as it is.
  - Two wrappers can share one dictionary.
  - The classes in `Objects/` stay generic.

Research behind this decision: [pdf-library-comparison.md](../research/pdf-library-comparison.md), finding 4.

## Consequences

- **The dictionary is the source of truth.** A property is just a translation: `page.Rotation = 90` writes `/Rotate 90`, and changing `/Rotate` directly changes `page.Rotation`.
- **`Dictionary` is public on purpose.** `PdfPage.Dictionary`, `DocumentInfo.Dictionary` and `PdfDocument.Catalog` are the way to reach entries that have no property yet.
- **Page content is the one exception.** `ContentBuilder` collects operators in memory, and `Save` copies them into the page's `/Contents` stream.
- **Objects get their numbers when they're created,** not at save time, so `PdfDocument` owns its `PdfObjectTable` from the start. Saving twice writes the same file.
- **Getters only read the page's own dictionary.** That covers files PdfOmnibus writes. Parsed files can:
  - inherit `/MediaBox`, `/Resources` and `/Rotate` from the page tree (7.7.3.4)
  - store values as references (`5 0 R`)

  The parser (phase 7) must teach the getters both.
