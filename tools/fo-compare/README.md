# fo-compare

Measures PdfOmnibus's XSL-FO formatter against Antenna House Formatter: the same XML and stylesheet through both, then
page by page the share of pixels that differ and how far each word is from where Antenna House put it. What it found,
and what was changed to match: [docs/research/xsl-fo-antenna-house.md](../../docs/research/xsl-fo-antenna-house.md).

## Run it

You need Antenna House Formatter (`AHFCmd`) with a license, .NET 10 and Python 3.12.

```sh
pip install -r tools/fo-compare/requirements.txt
dotnet build tools/fo-compare/FoRender --configuration Release
python tools/fo-compare/compare.py \
    --ahfcmd "C:/Program Files/Antenna House/AHFormatterV70/AHFCmd.exe" \
    --base <folder relative image paths resolve against> \
    --out <report folder> \
    <document.xml>::<stylesheet.xsl> [<document.xml>::<stylesheet.xsl> ...]
```

- **Arguments:**
  - Any number of documents, each with its stylesheet.
  - `--dpi` (default 100) sets the rasterizing resolution.
  - `--tolerance` (default 0.002) is the share of a page's pixels that may differ.
  - `--fonts <folder>` gives both formatters the fonts in a folder before the installed ones, so fonts a stylesheet names
    needn't be installed: PdfOmnibus through a `SystemFontResolver` over it, Antenna House through a font configuration
    file in the report folder, which `AHF70_64_FONT_CONFIGFILE` points it to.
- **Output:** `report.md` in the report folder sums it up, and an image shows each page beyond the tolerance (Antenna House's page, PdfOmnibus's, and the difference in red).
- **Exit code:** 1 when a page differs beyond the tolerance, or the page counts differ.
- **Settings:** Antenna House runs with the options `FoRenderOptions.AntennaHouseService` stands for: PDF 1.4, every font embedded, colors as gray. PdfOmnibus finds installed fonts by family, and those in `--fonts` first.
- **Keep it outside:** the documents, stylesheets and report folder can be anywhere. Keep them out of this repository when they aren't yours (ADR 0004).
