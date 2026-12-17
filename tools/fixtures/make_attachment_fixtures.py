"""Generates PDFs with attached files, written by other tools, for PdfOmnibus's attachment reader.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_attachment_fixtures.py

Writes to tests/PdfOmnibus.Tests/Fixtures/attachments:
    pypdf.pdf     two files attached by pypdf, one of them with a name outside ASCII
    deep.pdf      three files in a name tree of two levels (a root with /Kids, leaves with /Limits), one of them a
                  file specification that refers to a file outside the PDF (no /EF), as the name tree spec allows
    expected.json each file's name, description and bytes (as text), for the tests

The files' contents are made up here. Dates are fixed, so the output is the same on every run.
"""
import json
from pathlib import Path

from pypdf import PdfWriter
from pypdf.generic import ArrayObject, DecodedStreamObject, DictionaryObject, NameObject, NumberObject, TextStringObject

OUT = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "attachments"
OUT.mkdir(parents=True, exist_ok=True)
expected = {}

writer = PdfWriter()
writer.add_blank_page(200, 200)
files = {"notes.txt": b"Notes attached by pypdf.\n", "Übersicht.csv": "Spalte;Wert\nä;1\n".encode("utf-8")}
for name, data in files.items():
    writer.add_attachment(name, data)
writer.add_metadata({"/Producer": "pypdf fixture", "/CreationDate": "D:20260101000000Z"})
with open(OUT / "pypdf.pdf", "wb") as f:
    writer.write(f)
expected["pypdf.pdf"] = [{"name": name, "data": data.decode("utf-8")} for name, data in sorted(files.items(), key=lambda item: item[0].encode("utf-16-be"))]

# deep.pdf: the name tree written by hand, two levels deep.
writer = PdfWriter()
writer.add_blank_page(200, 200)


def specification(name, data, description):
    stream = DecodedStreamObject()
    stream.set_data(data)
    stream[NameObject("/Type")] = NameObject("/EmbeddedFile")
    stream[NameObject("/Params")] = DictionaryObject({NameObject("/Size"): NumberObject(len(data))})
    spec = DictionaryObject({
        NameObject("/Type"): NameObject("/Filespec"),
        NameObject("/F"): TextStringObject(name),
        NameObject("/UF"): TextStringObject(name),
        NameObject("/Desc"): TextStringObject(description),
        NameObject("/EF"): DictionaryObject({NameObject("/F"): writer._add_object(stream)}),
    })
    return writer._add_object(spec)


external = writer._add_object(DictionaryObject({
    NameObject("/Type"): NameObject("/Filespec"), NameObject("/F"): TextStringObject("outside.dat")}))
left = DictionaryObject({
    NameObject("/Limits"): ArrayObject([TextStringObject("a.txt"), TextStringObject("b.txt")]),
    NameObject("/Names"): ArrayObject([TextStringObject("a.txt"), specification("a.txt", b"First", "The first"),
                                       TextStringObject("b.txt"), specification("b.txt", b"Second", "The second")]),
})
right = DictionaryObject({
    NameObject("/Limits"): ArrayObject([TextStringObject("outside.dat"), TextStringObject("outside.dat")]),
    NameObject("/Names"): ArrayObject([TextStringObject("outside.dat"), external]),
})
root = DictionaryObject({NameObject("/Kids"): ArrayObject([writer._add_object(left), writer._add_object(right)])})
writer._root_object[NameObject("/Names")] = DictionaryObject({NameObject("/EmbeddedFiles"): writer._add_object(root)})
writer.add_metadata({"/Producer": "pypdf fixture", "/CreationDate": "D:20260101000000Z"})
with open(OUT / "deep.pdf", "wb") as f:
    writer.write(f)
expected["deep.pdf"] = [{"name": "a.txt", "data": "First"}, {"name": "b.txt", "data": "Second"}, {"name": "outside.dat", "data": None}]

(OUT / "expected.json").write_text(json.dumps(expected, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
print("written:", sorted(p.name for p in OUT.iterdir()))
