"""What pypdf reads from the parser fixtures, for PdfDocument.Open's tests: tests/PdfOmnibus.Tests/Fixtures/pages.

Also writes pages/page-tree.pdf, a file whose pages lean on what the page tree lets them inherit (7.7.3.4)
and whose values are indirect objects wherever the spec allows: a three-level page tree; /MediaBox and
/Rotate inherited from two levels up, overridden, given as -90 or 450, with corners in reverse order, as an
indirect array or with indirect numbers; page labels in a number tree with /Kids; an indirect title, page
layout, viewer preference and outline title.

Run from the repository root:
    pip install pypdf==7.2.0
    python tools/fixtures/make_page_fixtures.py

pages.json has, for each file: the page count, each page's width, height and rotation, the page labels, the
title, the page layout and the outline's top-level titles. Widths and heights are absolute values (pypdf
keeps the sign of reversed corners) and rotations are normalized to 0, 90, 180 or 270 (pypdf gives the
stored value, such as -90).

incremental.pdf is left out: pypdf can't read it (its two update streams are both object 7) and finds 2
pages where qpdf and the spec find 3.
"""
import io
import json
from pathlib import Path

from pypdf import PdfReader

FIXTURES = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures"
OUT = FIXTURES / "pages"

OBJECTS = {
    1: b"<< /Type /Catalog /Pages 2 0 R /PageLabels 20 0 R /PageLayout 21 0 R /ViewerPreferences 22 0 R"
       b" /Outlines 27 0 R /OpenAction << /S /GoTo /D 30 0 R >> >>",
    # The root: every page inherits Letter size and a quarter turn unless a closer node or the page says otherwise.
    2: b"<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 6 /MediaBox [0 0 612 792] /Rotate 90 >>",
    3: b"<< /Type /Pages /Parent 2 0 R /Kids [5 0 R 6 0 R 7 0 R] /Count 3 /MediaBox 10 0 R >>",
    4: b"<< /Type /Pages /Parent 2 0 R /Kids [8 0 R 9 0 R 11 0 R] /Count 3 /Rotate -90 >>",
    5: b"<< /Type /Page /Parent 3 0 R >>",                                          # A5 from 3, 90 from 2
    6: b"<< /Type /Page /Parent 3 0 R /MediaBox [0 0 200 300] /Rotate 0 >>",      # its own size, no turn
    7: b"<< /Type /Page /Parent 3 0 R /MediaBox [0 0 12 0 R 13 0 R] /Rotate 450 >>",  # indirect numbers
    8: b"<< /Type /Page /Parent 4 0 R >>",                                          # Letter from 2, -90 from 4
    9: b"<< /Type /Page /Parent 4 0 R /MediaBox [612 792 0 0] >>",                 # corners reversed
    10: b"[0 0 420 595]",
    11: b"<< /Type /Page /Parent 4 0 R /Rotate 14 0 R >>",                          # an indirect angle
    12: b"500",
    13: b"700",
    14: b"-180",
    15: b"<< /Title 16 0 R /Author (PdfLib) >>",
    16: b"(Inherited and indirect)",
    # Page labels split over two leaves: i, ii, A-1, A-2, C, D.
    20: b"<< /Kids [23 0 R 24 0 R] >>",
    21: b"/TwoColumnLeft",
    22: b"<< /HideToolbar 26 0 R /Direction /R2L >>",
    23: b"<< /Limits [0 2] /Nums [0 << /S /r >> 2 << /S /D /P (A-) >>] >>",
    24: b"<< /Limits [4 4] /Nums [4 25 0 R] >>",
    25: b"<< /S /A /St 3 >>",
    26: b"true",
    27: b"<< /Type /Outlines /First 28 0 R /Last 29 0 R /Count 2 >>",
    28: b"<< /Title 31 0 R /Parent 27 0 R /Next 29 0 R /Dest [5 0 R /Fit] >>",
    29: b"<< /Title (Second) /Parent 27 0 R /Prev 28 0 R /Dest [8 0 R /Fit] >>",
    30: b"[8 0 R /Fit]",
    31: b"(First)",
}


def page_tree():
    out, offsets = bytearray(b"%PDF-1.7\n%\xe2\xe3\xcf\xd3\n"), {}
    for number, body in sorted(OBJECTS.items()):
        offsets[number] = len(out)
        out += f"{number} 0 obj\n".encode() + body + b"\nendobj\n"
    size = max(OBJECTS) + 1
    xref = len(out)
    out += f"xref\n0 {size}\n".encode()
    for number in range(size):
        out += f"{offsets[number]:010d} 00000 n\r\n".encode() if number in offsets else b"0000000000 65535 f\r\n"
    out += f"trailer\n<< /Size {size} /Root 1 0 R /Info 15 0 R >>\nstartxref\n{xref}\n%%EOF\n".encode()
    return bytes(out)


def read(path):
    reader = PdfReader(io.BytesIO(path.read_bytes()), strict=False)
    return {
        "pages": len(reader.pages),
        "sizes": [[abs(float(p.mediabox.width)), abs(float(p.mediabox.height)), p.rotation % 360] for p in reader.pages],
        "labels": list(reader.page_labels),
        "title": reader.metadata.title if reader.metadata else None,
        "layout": reader.page_layout.removeprefix("/") if reader.page_layout else None,
        "outline": [item.title for item in reader.outline if not isinstance(item, list)],
    }


OUT.mkdir(parents=True, exist_ok=True)
(OUT / "page-tree.pdf").write_bytes(page_tree())
expected = {}
for path in sorted([*FIXTURES.glob("producers/*.pdf"), *FIXTURES.glob("xref/*.pdf"), *OUT.glob("*.pdf")]):
    if path.name == "incremental.pdf":
        continue
    expected[f"{path.parent.name}/{path.name}"] = read(path)
    print(path.parent.name, path.name, json.dumps(expected[f"{path.parent.name}/{path.name}"], ensure_ascii=False)[:200])
(OUT / "pages.json").write_text(json.dumps(expected, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
