"""Writes the expected decode result for every PngSuite file, using pypng as the reference decoder.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_png_reference.py

For each file, one line: name, width, height and the SHA-256 of its pixels as 8-bit RGBA
(rows top to bottom), or "error" for files a decoder must reject. PdfOmnibus's tests decode the same
files, convert them the same way and compare.

Conversion to 8 bits, the same in pypng and PdfOmnibus:
- 1, 2 and 4-bit samples scale exactly: value * 255 / (2^depth - 1)
- 16-bit samples round: value * 255 / 65535
- tRNS becomes alpha 0 or 255; gamma, background and sBIT are ignored
"""
import hashlib
from pathlib import Path

import png

ROOT = Path(__file__).resolve().parents[2]
SUITE = ROOT / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "pngsuite"

# pypng shifts pixel values by the sBIT chunk; PdfOmnibus keeps the stored values, which the PNG
# spec allows. Skip sBIT so both decoders produce the same numbers.
png.Reader._process_sBIT = lambda self, data: None

lines = []
for path in sorted(SUITE.glob("*.png")):
    try:
        width, height, rows, _ = png.Reader(filename=str(path)).asRGBA8()
        digest = hashlib.sha256(b"".join(bytes(row) for row in rows)).hexdigest()
        lines.append(f"{path.name} {width} {height} {digest}")
    except Exception as error:  # noqa: BLE001 - any failure means "must be rejected"
        lines.append(f"{path.name} error {type(error).__name__}")

(SUITE / "expected-rgba8.txt").write_text("\n".join(lines) + "\n", encoding="ascii", newline="\n")
print(f"{len(lines)} files, {sum('error' in line for line in lines)} rejected")
