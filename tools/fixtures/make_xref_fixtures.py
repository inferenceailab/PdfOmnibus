"""Writes PDF files with unusual cross-reference sections to tests/PdfOmnibus.Tests/Fixtures/xref, with what
qpdf reads from them in expected.json.

Run from the repository root, with qpdf installed (the CI's validate image has it):
    pip install pypdf==7.2.0
    python tools/fixtures/make_xref_fixtures.py

    incremental.pdf  a file pypdf updated twice in place: a classic table, then two incremental updates written
                     as cross-reference streams, linked by /Prev. Both streams are object 7, which pypdf's own
                     reader can't follow; qpdf reads the file as the spec says, so qpdf gives the expected values.
    hybrid.pdf       a classic table whose /XRefStm stream lists an object the table doesn't (7.5.8.4)
    odd-table.pdf    entry lines ending in a single LF (19 bytes), two subsections, an object of generation 2
"""
import io
import json
import re
import subprocess
from pathlib import Path

from pypdf import PdfWriter

OUT = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "xref"


def incremental():
    base = PdfWriter()
    base.add_blank_page(200, 300)
    base.add_blank_page(300, 200)
    base.add_metadata({"/Title": "Base"})
    data = io.BytesIO()
    base.write(data)
    for title, page in [("First update", (100, 100)), ("Second update", None)]:
        update = PdfWriter(io.BytesIO(data.getvalue()), incremental=True)
        if page:
            update.add_blank_page(*page)
        update.add_metadata({"/Title": title})
        data = io.BytesIO()
        update.write(data)
    return data.getvalue()


def assemble(objects, table, trailer_entries, stream_for=None):
    """Writes numbered objects, then a classic table; returns the file and each object's offset."""
    out, offsets = bytearray(b"%PDF-1.5\n%\xe2\xe3\xcf\xd3\n"), {}
    for number, generation, body in objects:
        offsets[number] = len(out)
        out += f"{number} {generation} obj\n".encode() + body + b"\nendobj\n"
    if stream_for:
        stream_for(out, offsets)
    xref = len(out)
    out += table(offsets)
    out += b"trailer\n<< " + trailer_entries(offsets) + b" >>\nstartxref\n" + str(xref).encode() + b"\n%%EOF\n"
    return bytes(out)


PAGES = [
    (1, 0, b"<< /Type /Catalog /Pages 2 0 R >>"),
    (2, 0, b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
    (3, 0, b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 500] >>"),
]


def hybrid():
    def add_stream(out, offsets):
        # Object 5: a cross-reference stream with one entry, for object 4: type 1, its offset, generation 0.
        row = bytes([1]) + offsets[4].to_bytes(4, "big") + (0).to_bytes(2, "big")
        offsets[5] = len(out)
        out += b"5 0 obj\n<< /Type /XRef /Size 6 /W [1 4 2] /Index [4 1] /Length 7 >>\nstream\n" + row + b"\nendstream\nendobj\n"

    def table(offsets):
        lines = [b"xref\n0 4\n", b"0000000000 65535 f\r\n"] + [f"{offsets[n]:010d} 00000 n\r\n".encode() for n in (1, 2, 3)]
        return b"".join(lines)

    return assemble(PAGES + [(4, 0, b"<< /Title (Hidden from old readers) >>")], table,
                    lambda offsets: f"/Size 6 /Root 1 0 R /Info 4 0 R /XRefStm {offsets[5]}".encode(), add_stream)


def odd_table():
    def table(offsets):
        entry = lambda n, g: f"{offsets[n]:010d} {g:05d} n\n".encode()  # 19 bytes: the spec wants 20, files don't always
        return b"xref\n0 3\n0000000000 65535 f\n" + entry(1, 0) + entry(2, 0) + b"3 2\n" + entry(3, 0) + entry(4, 2)

    return assemble(PAGES + [(4, 2, b"<< /Title (Generation two) >>")], table, lambda _: b"/Size 5 /Root 1 0 R /Info 4 2 R")


def qpdf(*arguments):
    return subprocess.run(["qpdf", "--warning-exit-0", *arguments], capture_output=True, text=True, check=True).stdout


def title(path):
    """The /Title of the trailer's /Info, from qpdf's JSON."""
    objects = json.loads(qpdf("--json=2", "--json-key=qpdf", str(path)))["qpdf"][1]
    info = objects["trailer"]["value"]["/Info"]
    return objects[f"obj:{info}"]["value"]["/Title"].removeprefix("u:")


OUT.mkdir(parents=True, exist_ok=True)
expected = []
for name, data in [("incremental.pdf", incremental()), ("hybrid.pdf", hybrid()), ("odd-table.pdf", odd_table())]:
    path = OUT / name
    path.write_bytes(data)
    # qpdf may warn (pypdf's updates say /Size 8 but list objects up to 6), but must not find errors.
    check = subprocess.run(["qpdf", "--check", str(path)], capture_output=True, text=True)
    assert check.returncode in (0, 3), check.stdout + check.stderr
    warnings = [line.split(": ", 2)[-1] for line in (check.stdout + check.stderr).splitlines() if line.startswith("WARNING")]
    # "1/0: uncompressed; offset = 974" for every object in use
    in_use = {number: [int(offset), int(generation)]
              for number, generation, offset in re.findall(r"^(\d+)/(\d+): uncompressed; offset = (\d+)", qpdf("--show-xref", str(path)), re.M)}
    pages = int(qpdf("--show-npages", str(path)))
    expected.append({"file": name, "pages": pages, "title": title(path), "inUse": in_use, "qpdfWarnings": warnings,
                     "sections": data.count(b"startxref") + (1 if b"/XRefStm" in data else 0)})
    print(f"{name}: {len(data)} bytes, {pages} page(s), {len(in_use)} objects in use, title {title(path)!r}")
(OUT / "expected.json").write_text(json.dumps(expected, indent=1) + "\n", encoding="utf-8", newline="\n")
