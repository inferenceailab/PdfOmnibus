"""PDF files from real producers, for the parser tests: tests/PdfOmnibus.Tests/Fixtures/producers.

Each producer prints the same small document (a heading, a link, a table, an image, two pages). Then qpdf
says what is in each file, in <name>.json next to it:
    pages     the page count
    xref      every object in use: ["offset", byte offset, generation] or ["stream", object stream, index]
    streams   the SHA-256 of every stream's decoded data, for the streams qpdf can decode
    objects   every object's value, from qpdf --json=2 (strings "u:text" or "b:hex", names "/Name",
              references "1 0 R"), and the trailer

Three steps, because Word only runs on Windows:
1. Write the source document, on Windows, with Word installed (Pillow not needed):
       python tools/fixtures/make_producer_fixtures.py source <folder>
       powershell -File tools/fixtures/make_word_fixture.ps1 <folder>      writes word.pdf
2. In Debian with libreoffice-writer-nogui, chromium, ghostscript, qpdf and fonts-dejavu-core:
       python tools/fixtures/make_producer_fixtures.py produce <folder>    writes the other PDFs
3. Where qpdf is installed:
       python tools/fixtures/make_producer_fixtures.py reference <folder>  copies the PDFs to the fixtures with their JSON

The fonts are DejaVu (Chromium, LibreOffice, Ghostscript, qpdf) and Word's own fonts, embedded as subsets
the way every PDF from these producers embeds them.
"""
import hashlib
import json
import re
import shutil
import struct
import subprocess
import sys
import zlib
from pathlib import Path

OUT = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "producers"

HTML = """<!doctype html>
<html lang="en"><head><meta charset="utf-8"><title>PdfLib parser fixture</title></head>
<body>
<h1>Reading real files</h1>
<p>A small document for testing how PdfLib reads PDF files from other producers: a heading, a paragraph
with <a href="https://example.com/">a link</a>, a table, an image and a second page.</p>
<table border="1"><tr><th>Producer</th><th>Text</th></tr><tr><td>Caf&eacute;</td><td>&Omega;&mu;&epsilon;&gamma;&alpha;</td></tr></table>
<p><img src="fixture.png" width="96" height="64" alt="A gradient"></p>
<p style="page-break-before: always">Second page.</p>
</body></html>
"""


def png(width=24, height=16):
    """An RGB gradient, written with zlib alone."""
    rows = b"".join(b"\0" + bytes(c for x in range(width) for c in (x * 255 // width, y * 255 // height, 128))
                    for y in range(height))
    chunk = lambda kind, data: struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))


def source(folder):
    folder.mkdir(parents=True, exist_ok=True)
    (folder / "fixture.html").write_text(HTML, encoding="utf-8", newline="\n")
    (folder / "fixture.png").write_bytes(png())


def run(*command, cwd=None):
    subprocess.run(command, cwd=cwd, check=True, capture_output=True)


def produce(folder):
    source(folder)
    run("soffice", "--headless", "--convert-to", "pdf:writer_pdf_Export", "--outdir", str(folder / "lo"), "fixture.html", cwd=folder)
    shutil.move(folder / "lo" / "fixture.pdf", folder / "libreoffice.pdf")
    run("chromium", "--headless", "--no-sandbox", "--disable-gpu", "--no-pdf-header-footer",
        f"--print-to-pdf={folder / 'chromium.pdf'}", "fixture.html", cwd=folder)
    # Ghostscript rewrites LibreOffice's file with a cross-reference stream and object streams.
    run("gs", "-q", "-sDEVICE=pdfwrite", "-dCompatibilityLevel=1.7", "-o", str(folder / "ghostscript.pdf"), str(folder / "libreoffice.pdf"))
    # qpdf packs Chromium's objects into object streams.
    run("qpdf", "--object-streams=generate", str(folder / "chromium.pdf"), str(folder / "qpdf-objstm.pdf"))


def qpdf(*arguments):
    return subprocess.run(["qpdf", "--warning-exit-0", *arguments], capture_output=True, check=True).stdout


def reference(folder):
    OUT.mkdir(parents=True, exist_ok=True)
    for pdf in sorted(folder.glob("*.pdf")):
        path = str(pdf)
        xref = {}
        for line in qpdf("--show-xref", path).decode().splitlines():
            if m := re.match(r"(\d+)/(\d+): uncompressed; offset = (\d+)", line):
                xref[m[1]] = ["offset", int(m[3]), int(m[2])]
            elif m := re.match(r"(\d+)/0: compressed; stream = (\d+), index = (\d+)", line):
                xref[m[1]] = ["stream", int(m[2]), int(m[3])]
        objects = json.loads(qpdf("--json=2", "--json-key=qpdf", path))["qpdf"][1]
        streams = {}
        for key, value in objects.items():
            if key.startswith("obj:") and "stream" in value:
                number, generation = key[4:].split()[:2]
                # Only what qpdf decodes without loss; it refuses DCT and other image filters at this level.
                decoded = subprocess.run(["qpdf", f"--show-object={number},{generation}", "--filtered-stream-data",
                                          "--decode-level=specialized", path], capture_output=True)
                if decoded.returncode == 0 and not decoded.stderr:
                    streams[number] = hashlib.sha256(decoded.stdout).hexdigest()
        pages = int(qpdf("--show-npages", path))
        shutil.copyfile(pdf, OUT / pdf.name)
        expected = {"pages": pages, "xref": xref, "streams": streams, "objects": objects}
        (OUT / f"{pdf.stem}.json").write_text(json.dumps(expected, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
        compressed = sum(1 for entry in xref.values() if entry[0] == "stream")
        print(f"{pdf.name}: {pdf.stat().st_size} bytes, {pages} pages, {len(xref)} objects ({compressed} in object streams), "
              f"{len(streams)} of {sum(1 for v in objects.values() if 'stream' in v)} streams decoded by qpdf")


steps = {"source": source, "produce": produce, "reference": reference}
if len(sys.argv) != 3 or sys.argv[1] not in steps:
    sys.exit(__doc__)
steps[sys.argv[1]](Path(sys.argv[2]).resolve())
