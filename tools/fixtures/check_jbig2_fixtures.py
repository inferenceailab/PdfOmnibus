"""Checks the JBIG2 fixtures against pdfium: each case's PDF (make_jbig2_fixtures.py --pdfs <folder>) decoded by
pdfium (through pypdfium2), its image object's bitmap, not a rendering, must be the case's samples.

    pip install pypdfium2
    python tools/fixtures/make_jbig2_fixtures.py --pdfs output/jbig2-pdfs
    python tools/fixtures/check_jbig2_fixtures.py output/jbig2-pdfs

Exit code 1 when any case differs.
"""
import json
import sys
from pathlib import Path

import pypdfium2 as pdfium
import pypdfium2.raw as raw

ROOT = Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "jbig2"


def decoded(path):
    """The image's pixels as pdfium decodes them: True where black."""
    document = pdfium.PdfDocument(str(path))
    page = document[0]
    image = next(obj for obj in page.get_objects() if obj.type == raw.FPDF_PAGEOBJ_IMAGE)
    bitmap = image.get_bitmap(render=False).to_pil().convert("L")
    return [[bitmap.getpixel((x, y)) < 128 for x in range(bitmap.width)] for y in range(bitmap.height)]


def expected(name, width, height):
    data = (FIXTURES / f"{name}.raw").read_bytes()
    stride = (width + 7) // 8
    return [[not (data[y * stride + x // 8] >> (7 - x % 8)) & 1 for x in range(width)] for y in range(height)]


def main(folder):
    wrong = 0
    for case in json.loads((FIXTURES / "manifest.json").read_text(encoding="utf-8")):
        name = case["Name"]
        try:
            theirs = decoded(Path(folder) / f"{name}.pdf")
        except Exception as error:  # noqa: BLE001 - any failure is a finding
            print(f"{name}: pdfium fails ({error})")
            wrong += 1
            continue
        ours = expected(name, case["Width"], case["Height"])
        if theirs != ours:
            rows = sum(1 for a, b in zip(theirs, ours) if a != b) if len(theirs) == len(ours) else "all"
            print(f"{name}: pdfium decodes it differently ({rows} rows differ; {len(theirs)} rows)")
            wrong += 1
        else:
            print(f"{name}: same")
    return 1 if wrong else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
