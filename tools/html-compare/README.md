# html-compare

Measures PdfOmnibus's HTML rendering against WeasyPrint 70.0: the same document through both, then page by page the share
of pixels that differ and how far each word is from where WeasyPrint put it, as [fo-compare](../fo-compare/README.md)
does against Antenna House. What it found, and what was changed to match:
[docs/research/html-to-pdf.md](../../docs/research/html-to-pdf.md), "Measured against WeasyPrint".

## Run it

You need Docker, .NET 10 and Python 3.12.

```sh
docker build -t pdfomnibus-html-ref tools/html-compare
pip install -r tools/html-compare/requirements.txt
dotnet build tools/html-compare/HtmlRender --configuration Release
python tools/html-compare/compare.py --out output/html-compare tools/html-compare/documents/*.html
```

- **Arguments:**
  - Any number of HTML documents, inside the repository: its root is mounted into the container.
  - `--out`: the report folder, inside the repository too (`output/` is ignored by git).
  - `--image` (default `pdfomnibus-html-ref`) names the WeasyPrint image the Dockerfile here builds.
  - `--dpi` (default 100) and `--tolerance` (default 0.002, the share of a page's pixels that may differ).
  - `--fonts <folder>` gives PdfOmnibus the fonts in a folder before the installed ones.
  - `--wsl-paths` gives Docker WSL paths (`/mnt/d/...`), for a Docker engine in WSL without Docker Desktop.
- **The documents:** `documents/` holds one per part of the HTML package and two templates, an invoice and a report.
  They take Noto Sans from the test fixtures through `@font-face` (`documents/fonts.css`), so both engines draw the same
  glyphs.
- **Output:** `report.md` in the report folder sums it up, and an image shows each page beyond the tolerance
  (WeasyPrint's page, PdfOmnibus's, and the difference in red).
- **Exit code:** 1 when a page differs beyond the tolerance, or the page counts differ.
- **Keep it outside:** documents that aren't yours stay out of this repository (ADR 0004).
