"""Compares PdfOmnibus's XSL-FO formatting with Antenna House Formatter's, page by page.

    pip install -r tools/fo-compare/requirements.txt
    dotnet build tools/fo-compare/FoRender --configuration Release
    python tools/fo-compare/compare.py --ahfcmd "C:/Program Files/Antenna House/AHFormatterV70/AHFCmd.exe" \\
        --base <folder relative images resolve against> --out <report folder> <xml>::<xsl> [<xml>::<xsl> ...]

Nothing here is kept in this repository: the documents, the stylesheets and the report are wherever the arguments
say (ADR 0004).

For each document, both formatters render it: Antenna House with the options FoRenderOptions.AntennaHouseService
stands for (PDF 1.4, every font embedded, RGB as gray), PdfOmnibus through FoRender. Then, page by page:
- the share of pixels that differ, the pages rendered in gray at --dpi; a pixel differs when nothing within one
  pixel of it on the other page comes close, so a one-pixel shift of an edge doesn't count
- the words of both pages matched in reading order: how far apart they are, and which are on one side only

With --fonts, both formatters take the fonts in that folder before the installed ones: PdfOmnibus through FoRender, Antenna
House through a font configuration written to the report folder (AHF70_64_FONT_CONFIGFILE).

report.md sums it up; for every page that differs beyond --tolerance, an image shows Antenna House's page, PdfOmnibus's
and their difference in red. The exit code is 1 when a page differs beyond the tolerance or the page counts differ.
"""
import argparse
import os
import statistics
import subprocess
import sys
import time
from pathlib import Path

import pypdfium2 as pdfium
from PIL import Image, ImageChops, ImageFilter

FO_RENDER = Path(__file__).resolve().parent / "FoRender"
THRESHOLD = 64  # gray levels: closer than this is the same


def font_config(fonts, out):
    """An Antenna House font configuration with the folder before the installed fonts, so neither formatter needs the
    fonts installed; Antenna House reads it from AHF70_64_FONT_CONFIGFILE."""
    config = out / "font-config.xml"
    windows_fonts = Path(os.environ.get("WINDIR", "C:/Windows")) / "Fonts"
    lines = ['<?xml version="1.0" encoding="UTF-8"?>', "<font-config>", f'  <font-folder path="{Path(fonts).resolve()}"/>',
             '  <font-folder path="@@USERWINFONTS@@"/>', f'  <font-folder path="{windows_fonts}"/>', "</font-config>"]
    config.write_text("\n".join(lines) + "\n", encoding="utf-8")
    return config


def render_antenna_house(ahfcmd, xml, xsl, output, base, config=None):
    # Relative paths resolve against the base folder, as they do against the current one when Antenna House gets streams.
    base_uri = Path(base).resolve().as_uri() + "/"
    command = [ahfcmd, "-d", str(xml), "-s", str(xsl), "-o", str(output), "-base", base_uri,
               "-pdfver", "PDF1.4", "-peb", "2", "-prc", "3", "-silent"]
    environment = dict(os.environ)
    if config is not None:
        environment["AHF70_64_FONT_CONFIGFILE"] = environment["AHF70_FONT_CONFIGFILE"] = str(config)
    result = subprocess.run(command, cwd=base, capture_output=True, text=True, errors="replace", env=environment)
    if result.returncode != 0 or not output.exists():
        raise RuntimeError(f"Antenna House failed ({result.returncode}): {result.stdout.strip()} {result.stderr.strip()}")


def render_pdfomnibus(xml, xsl, output, base, fonts=None):
    dll = FO_RENDER / "bin" / "Release" / "net10.0" / "FoRender.dll"
    command = ["dotnet", str(dll)] if dll.exists() else ["dotnet", "run", "--project", str(FO_RENDER), "--configuration", "Release", "--"]
    extra = ["--fonts", str(fonts)] if fonts else []
    result = subprocess.run(command + [str(xml), str(xsl), str(output), "--base", str(base)] + extra, capture_output=True, text=True, encoding="utf-8")
    if result.returncode != 0:
        raise RuntimeError(f"PdfOmnibus failed ({result.returncode}): {result.stderr.strip()}")
    return [line for line in result.stderr.splitlines() if line.strip()]


def words(page):
    """The page's words in reading order: (text, left, baseline-ish bottom) in points."""
    text = page.get_textpage()
    found, current, box = [], "", None
    for i in range(text.count_chars()):
        char = text.get_text_range(i, 1)
        if not char or char.isspace():
            if current:
                found.append((current, box[0], box[1]))
            current, box = "", None
            continue
        left, bottom, right, top = text.get_charbox(i)
        current += char
        box = (left, bottom) if box is None else (min(box[0], left), min(box[1], bottom))
    if current:
        found.append((current, box[0], box[1]))
    return found


def rendered(pdf_path, dpi):
    pdf = pdfium.PdfDocument(str(pdf_path))
    return [(page.get_size(), page.render(scale=dpi / 72, grayscale=True).to_pil().convert("L"), words(page)) for page in pdf]


def differing(a, b):
    """A mask of the pixels of a that nothing within one pixel of them in b comes close to."""
    darker = ImageChops.subtract(b.filter(ImageFilter.MinFilter(3)), a)
    lighter = ImageChops.subtract(a, b.filter(ImageFilter.MaxFilter(3)))
    return ImageChops.lighter(darker, lighter).point(lambda v: 255 if v > THRESHOLD else 0)


def compare_page(ah, pdfomnibus):
    (ah_size, ah_image, ah_words), (lib_size, lib_image, lib_words) = ah, pdfomnibus
    if lib_image.size != ah_image.size:
        lib_image = lib_image.resize(ah_image.size)
    mask = ImageChops.lighter(differing(ah_image, lib_image), differing(lib_image, ah_image))
    share = mask.histogram()[255] / (mask.width * mask.height)

    # Each of Antenna House's words with the nearest of PdfOmnibus's that reads the same: content order differs between
    # the two, positions shouldn't.
    by_text, used = {}, set()
    for word in lib_words:
        by_text.setdefault(word[0], []).append(word)
    offsets, only_ah = [], []
    for word in ah_words:
        candidates = [c for c in by_text.get(word[0], []) if id(c) not in used]
        if not candidates:
            only_ah.append(word[0])
            continue
        nearest = min(candidates, key=lambda c: (c[1] - word[1]) ** 2 + (c[2] - word[2]) ** 2)
        used.add(id(nearest))
        offsets.append(((nearest[1] - word[1]) ** 2 + (nearest[2] - word[2]) ** 2) ** 0.5)
    only_lib = [word[0] for word in lib_words if id(word) not in used]
    return {
        "share": share, "mask": mask, "sizes": (ah_size, lib_size),
        "matched": len(offsets), "words": len(ah_words),
        "max": max(offsets, default=0), "median": statistics.median(offsets) if offsets else 0,
        "only_ah": only_ah, "only_lib": only_lib,
    }


def picture(ah_image, lib_image, mask, path):
    """Antenna House's page, PdfOmnibus's, and the difference in red over Antenna House's."""
    lib_image = lib_image.resize(ah_image.size)
    overlay = Image.merge("RGB", [ImageChops.lighter(ah_image, mask), ImageChops.subtract(ah_image, mask), ImageChops.subtract(ah_image, mask)])
    sheet = Image.new("RGB", (ah_image.width * 3 + 20, ah_image.height), "white")
    for i, image in enumerate([ah_image.convert("RGB"), lib_image.convert("RGB"), overlay]):
        sheet.paste(image, (i * (ah_image.width + 10), 0))
    sheet.save(path)


def main():
    parser = argparse.ArgumentParser(description="Compare PdfOmnibus's XSL-FO output with Antenna House's.")
    parser.add_argument("pairs", nargs="+", help="<xml>::<xsl>")
    parser.add_argument("--ahfcmd", required=True)
    parser.add_argument("--base", required=True, help="the folder relative image paths resolve against")
    parser.add_argument("--out", required=True)
    parser.add_argument("--dpi", type=int, default=100)
    parser.add_argument("--tolerance", type=float, default=0.002, help="the share of a page's pixels that may differ")
    parser.add_argument("--fonts", help="a folder of fonts both formatters use before the installed ones")
    options = parser.parse_args()
    out = Path(options.out)
    out.mkdir(parents=True, exist_ok=True)
    config = font_config(options.fonts, out) if options.fonts else None

    report, failed = ["# PdfOmnibus against Antenna House", ""], False
    for pair in options.pairs:
        xml, xsl = (Path(p).resolve() for p in pair.split("::"))
        name = f"{xsl.stem}-{xml.stem}"
        ah_pdf, lib_pdf = out / f"{name}.ah.pdf", out / f"{name}.pdfomnibus.pdf"
        report += [f"## {name}", ""]
        try:
            started = time.perf_counter()
            render_antenna_house(options.ahfcmd, xml, xsl, ah_pdf, options.base, config)
            ah_seconds = time.perf_counter() - started
            started = time.perf_counter()
            warnings = render_pdfomnibus(xml, xsl, lib_pdf, options.base, options.fonts)
            lib_seconds = time.perf_counter() - started
        except RuntimeError as error:
            report += [f"- **Not rendered:** {error}", ""]
            failed = True
            continue

        ah_pages, lib_pages = rendered(ah_pdf, options.dpi), rendered(lib_pdf, options.dpi)
        if len(ah_pages) != len(lib_pages):
            failed = True
        report += [f"- Pages: Antenna House {len(ah_pages)}, PdfOmnibus {len(lib_pages)}",
                   f"- Time: Antenna House {ah_seconds:.1f} s, PdfOmnibus {lib_seconds:.1f} s (each a process start included)"]
        report += [f"- PdfOmnibus warns: {w}" for w in warnings[:10]]
        report += ["", "| Page | Pixels differing | Words matched | Word offset max / median (pt) | Only in Antenna House | Only in PdfOmnibus |",
                   "|---|---|---|---|---|---|"]
        for number, (ah, lib) in enumerate(zip(ah_pages, lib_pages), start=1):
            result = compare_page(ah, lib)
            over = result["share"] > options.tolerance
            failed |= over
            if over:
                picture(ah[1], lib[1], result["mask"], out / f"{name}-page{number}.png")
            report.append(
                f"| {number}{' (see image)' if over else ''} | {result['share']:.3%} | {result['matched']}/{result['words']} | "
                f"{result['max']:.2f} / {result['median']:.2f} | {' '.join(result['only_ah'][:8])} | {' '.join(result['only_lib'][:8])} |")
        report.append("")

    (out / "report.md").write_text("\n".join(report) + "\n", encoding="utf-8")
    print("\n".join(report))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
