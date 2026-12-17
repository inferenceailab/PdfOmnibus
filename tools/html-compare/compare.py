"""Compares PdfOmnibus's HTML rendering with WeasyPrint's, page by page.

    docker build -t pdfomnibus-html-ref tools/html-compare
    pip install -r tools/html-compare/requirements.txt
    dotnet build tools/html-compare/HtmlRender --configuration Release
    python tools/html-compare/compare.py --out <report folder> <document.html> [<document.html> ...]

WeasyPrint 70.0 runs in the Docker image the Dockerfile here pins; PdfOmnibus through HtmlRender. The repository's root
is mounted into the container, so documents must be inside it, and their fonts with them: the documents here use the
Noto Sans of the test fixtures through @font-face, so both render the same fonts. With --wsl-paths, paths given to
Docker are WSL's (/mnt/c/...), for a Docker engine running in WSL without Docker Desktop.

Then, page by page, as tools/fo-compare does against Antenna House: the share of pixels that differ, the pages
rendered in gray at --dpi; and the words of both pages matched by text: how far apart they are, which are on one side
only. report.md sums it up; for every page beyond --tolerance an image shows WeasyPrint's page, PdfOmnibus's, and their
difference in red. The exit code is 1 when a page differs beyond the tolerance or the page counts differ.
"""
import argparse
import importlib.util
import subprocess
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
HTML_RENDER = HERE / "HtmlRender"

# The page and word comparison of tools/fo-compare, the same for both references.
_spec = importlib.util.spec_from_file_location("fo_compare", ROOT / "tools" / "fo-compare" / "compare.py")
fo_compare = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(fo_compare)


def container_path(path, wsl):
    """A path under the repository's root as the container sees it, under /work."""
    return "/work/" + Path(path).resolve().relative_to(ROOT).as_posix()


def host_path(path, wsl):
    """A host path as Docker's -v option needs it."""
    resolved = Path(path).resolve()
    if wsl and resolved.drive:
        return f"/mnt/{resolved.drive[0].lower()}{resolved.as_posix()[2:]}"
    return str(resolved)


def render_weasyprint(image, document, output, wsl):
    command = ["docker", "run", "--rm", "-v", f"{host_path(ROOT, wsl)}:/work", image,
               "weasyprint", container_path(document, wsl), container_path(output, wsl)]
    result = subprocess.run(command, capture_output=True, text=True, errors="replace",
                            env={**__import__("os").environ, "MSYS_NO_PATHCONV": "1"})
    if result.returncode != 0 or not Path(output).exists():
        raise RuntimeError(f"WeasyPrint failed ({result.returncode}): {result.stderr.strip()[:500]}")
    return [line for line in result.stderr.splitlines() if "WARNING" in line or "ERROR" in line]


def render_pdfomnibus(document, output, fonts=None):
    dll = HTML_RENDER / "bin" / "Release" / "net10.0" / "HtmlRender.dll"
    command = ["dotnet", str(dll)] if dll.exists() else ["dotnet", "run", "--project", str(HTML_RENDER), "--configuration", "Release", "--"]
    extra = ["--fonts", str(fonts)] if fonts else []
    result = subprocess.run(command + [str(document), str(output)] + extra, capture_output=True, text=True, encoding="utf-8")
    if result.returncode != 0:
        raise RuntimeError(f"PdfOmnibus failed ({result.returncode}): {result.stderr.strip()[:500]}")
    return [line for line in result.stderr.splitlines() if line.strip()]


def main():
    parser = argparse.ArgumentParser(description="Compare PdfOmnibus's HTML output with WeasyPrint's.")
    parser.add_argument("documents", nargs="+", help="HTML files inside the repository")
    parser.add_argument("--out", required=True, help="the report folder, inside the repository")
    parser.add_argument("--image", default="pdfomnibus-html-ref", help="the WeasyPrint image the Dockerfile here builds")
    parser.add_argument("--dpi", type=int, default=100)
    parser.add_argument("--tolerance", type=float, default=0.002, help="the share of a page's pixels that may differ")
    parser.add_argument("--fonts", help="a folder of fonts PdfOmnibus uses before the installed ones")
    parser.add_argument("--wsl-paths", action="store_true", help="give Docker WSL paths (/mnt/c/...)")
    options = parser.parse_args()
    out = Path(options.out).resolve()
    out.mkdir(parents=True, exist_ok=True)

    report, failed = ["# PdfOmnibus against WeasyPrint 70.0", ""], False
    for document in (Path(d).resolve() for d in options.documents):
        name = document.stem
        reference, ours = out / f"{name}.weasyprint.pdf", out / f"{name}.pdfomnibus.pdf"
        report += [f"## {name}", ""]
        try:
            started = time.perf_counter()
            reference_warnings = render_weasyprint(options.image, document, reference, options.wsl_paths)
            reference_seconds = time.perf_counter() - started
            started = time.perf_counter()
            warnings = render_pdfomnibus(document, ours, options.fonts)
            seconds = time.perf_counter() - started
        except RuntimeError as error:
            report += [f"- **Not rendered:** {error}", ""]
            failed = True
            continue

        reference_pages, pages = fo_compare.rendered(reference, options.dpi), fo_compare.rendered(ours, options.dpi)
        if len(reference_pages) != len(pages):
            failed = True
        report += [f"- Pages: WeasyPrint {len(reference_pages)}, PdfOmnibus {len(pages)}",
                   f"- Time: WeasyPrint {reference_seconds:.1f} s (a container's start included), PdfOmnibus {seconds:.1f} s (a process start included)"]
        report += [f"- WeasyPrint warns: {w}" for w in reference_warnings[:5]]
        report += [f"- PdfOmnibus warns: {w}" for w in warnings[:10]]
        report += ["", "| Page | Pixels differing | Words matched | Word offset max / median (pt) | Only in WeasyPrint | Only in PdfOmnibus |",
                   "|---|---|---|---|---|---|"]
        for number, (theirs, mine) in enumerate(zip(reference_pages, pages), start=1):
            result = fo_compare.compare_page(theirs, mine)
            over = result["share"] > options.tolerance
            failed |= over
            if over:
                fo_compare.picture(theirs[1], mine[1], result["mask"], out / f"{name}-page{number}.png")
            report.append(
                f"| {number}{' (see image)' if over else ''} | {result['share']:.3%} | {result['matched']}/{result['words']} | "
                f"{result['max']:.2f} / {result['median']:.2f} | {' '.join(result['only_ah'][:8])} | {' '.join(result['only_lib'][:8])} |")
        report.append("")

    (out / "report.md").write_text("\n".join(report) + "\n", encoding="utf-8")
    print("\n".join(report))
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
