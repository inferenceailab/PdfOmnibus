# MIT license, and code is only borrowed from permissive sources

PdfOmnibus uses the MIT license. As of 2026-11-29, no actively developed .NET library is both permissively licensed and able to create, read and edit PDFs:

- PDFsharp moved to AGPL in 6.5.0 (2026-10-14).
- QuestPDF left MIT in 2023.4.0.
- iText is AGPL.

MIT keeps PdfOmnibus usable in closed-source projects, which is that gap. Sources: [pdf-library-comparison.md](../research/pdf-library-comparison.md), findings 1 and 2.

## Consequences

- **Code may be copied or adapted, with attribution, only from permissive sources:**
  - PdfPig (Apache-2.0)
  - PDFsharp 6.2.4 or earlier (MIT)
  - QuestPDF 2022.12.15 or earlier (MIT)
  - PDFium (BSD/Apache)
- **AGPL and non-commercial code may be read to learn how something works, but not copied:** PDFsharp 6.5 and later, iText, QuestPDF 2023.4 and later, MuPDF. This rule isn't visible in the code, which is why it's recorded here.
- **Effectively permanent:** a released version stays MIT even if the license changes later.
