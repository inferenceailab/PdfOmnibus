"""Damaged copies of the producer fixtures, for the repair tests: tests/PdfOmnibus.Tests/Fixtures/damaged.

Each file is a sound fixture with one kind of damage real files have. expected.json holds what qpdf and pypdf
(not strict) make of each, since both repair files the way viewers do:
    qpdf    pages and title after its repair, its warnings, or the error when it gives up. The pages are
            the ones its page list holds (--json pages), not --show-npages, which reports the root's /Count
            even when a page was dropped.
    pypdf   pages, or the error

Run from the repository root, where qpdf is installed (the CI's validate image has it):
    pip install pypdf==7.2.0
    python tools/fixtures/make_damaged_fixtures.py
"""
import io
import json
import re
import subprocess
from pathlib import Path

from pypdf import PdfReader

FIXTURES = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures"
OUT = FIXTURES / "damaged"


def source(name):
    return (FIXTURES / "producers" / name).read_bytes()


def shifted_offsets():
    """A line inserted in the middle of the body, as a text editor would: every object after it is 31 bytes
    later than the table says. startxref is corrected, so the table itself is found."""
    data = source("libreoffice.pdf")
    headers = [m.start() for m in re.finditer(rb"(?m)^\d+ 0 obj", data)]
    at = headers[len(headers) // 2]
    line = b"% a line added by a text editor\n"
    data = data[:at] + line + data[at:]
    xref = re.search(rb"startxref\s+(\d+)", data[-64:])
    old = xref.group(1)
    return data[:-64] + data[-64:].replace(b"startxref\n" + old, b"startxref\n" + str(int(old) + len(line)).encode())


def no_startxref():
    """The file ends before startxref, as a download cut short at the very end would."""
    data = source("chromium.pdf")
    return data[:data.rindex(b"startxref")]


def no_xref():
    """No table, no trailer, no startxref: only the objects are left. The catalog has to be found by its /Type."""
    data = source("chromium.pdf")
    return data[:data.rindex(b"\nxref\n") + 1]


def wrong_startxref():
    """A file with a cross-reference stream and object streams whose startxref is 7 bytes off."""
    data = source("ghostscript.pdf")
    match = list(re.finditer(rb"startxref\s+(\d+)", data))[-1]
    return data[:match.start(1)] + str(int(match.group(1)) - 7).encode() + data[match.end(1):]


def broken_page():
    """The table is right, but the second page's dictionary can't be parsed."""
    data = source("chromium.pdf")
    pages = [m for m in re.finditer(rb"(?m)^(\d+) 0 obj\s*<<\s*/Type /Page\b", data)]
    at = data.index(b"<<", pages[1].start())
    return data[:at] + b"))" + data[at + 2:]


DAMAGE = {
    "shifted-offsets.pdf": (shifted_offsets, "libreoffice.pdf"),
    "no-startxref.pdf": (no_startxref, "chromium.pdf"),
    "no-xref.pdf": (no_xref, "chromium.pdf"),
    "wrong-startxref.pdf": (wrong_startxref, "ghostscript.pdf"),
    "broken-page.pdf": (broken_page, "chromium.pdf"),
}


def qpdf(path):
    def run(*arguments):
        return subprocess.run(["qpdf", "--warning-exit-0", *arguments, str(path)], capture_output=True, text=True)
    check = run("--check")
    pages = run("--json=2", "--json-key=pages")
    if pages.returncode != 0:
        return {"pages": None, "title": None, "warnings": [], "error": (pages.stderr or check.stderr).strip().splitlines()[-1]}
    objects = json.loads(run("--json=2", "--json-key=qpdf").stdout)["qpdf"][1]
    info = objects["trailer"]["value"].get("/Info")
    title = objects.get(f"obj:{info}", {}).get("value", {}).get("/Title") if info else None
    warnings = [line.split(": ", 2)[-1] for line in (check.stdout + check.stderr).splitlines() if line.startswith("WARNING")]
    return {"pages": len(json.loads(pages.stdout)["pages"]), "title": title.removeprefix("u:") if title else None, "warnings": warnings, "error": None}


def pypdf(data):
    try:
        return {"pages": len(PdfReader(io.BytesIO(data), strict=False).pages), "error": None}
    except Exception as e:  # pypdf raises many kinds of errors on damaged files
        return {"pages": None, "error": f"{type(e).__name__}: {e}"}


OUT.mkdir(parents=True, exist_ok=True)
expected = {}
for name, (damage, original) in DAMAGE.items():
    data = damage()
    (OUT / name).write_bytes(data)
    expected[name] = {"from": f"producers/{original}", "damage": damage.__doc__.strip().replace("\n", " ").replace("    ", " "),
                      "qpdf": qpdf(OUT / name), "pypdf": pypdf(data)}
    print(name, json.dumps({k: v for k, v in expected[name].items() if k != "damage"})[:300])
(OUT / "expected.json").write_text(json.dumps(expected, indent=1) + "\n", encoding="utf-8", newline="\n")
