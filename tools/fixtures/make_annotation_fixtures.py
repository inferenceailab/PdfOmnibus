"""Generates a PDF with annotations written by pypdf, for PdfOmnibus's annotation reader.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_annotation_fixtures.py

Writes tests/PdfOmnibus.Tests/Fixtures/annotations/pypdf.pdf, three pages of 400 x 400 points:
    page 1  a note (author, subject, name, dates, color, flags) with its popup, and a reply to it; a highlight over
            two lines (eight quad points each, half opaque); free text; a line; a square; a circle; a polygon; a
            link; an ink annotation and a strikeout written as plain dictionaries; a hidden stamp
    page 2  no annotations
    page 3  an /Annots array that is itself an indirect object, holding a null and a reference to nothing

The text is made up here. Dates are fixed.
"""
from pathlib import Path

from pypdf import PdfWriter
from pypdf.annotations import Ellipse, FreeText, Highlight, Line, Link, Polygon, Popup, Rectangle, Text
from pypdf.generic import (ArrayObject, DictionaryObject, FloatObject, IndirectObject, NameObject, NullObject,
                           NumberObject, TextStringObject)

OUT = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "annotations"
OUT.mkdir(parents=True, exist_ok=True)


def numbers(*values):
    return ArrayObject([FloatObject(v) for v in values])


def extra(annotation, **entries):
    """Sets entries on an annotation pypdf added: names, numbers and text as PDF objects."""
    for key, value in entries.items():
        if isinstance(value, str) and value.startswith("/"):
            annotation[NameObject("/" + key)] = NameObject(value)
        elif isinstance(value, str):
            annotation[NameObject("/" + key)] = TextStringObject(value)
        elif isinstance(value, (int,)):
            annotation[NameObject("/" + key)] = NumberObject(value)
        else:
            annotation[NameObject("/" + key)] = value
    return annotation


writer = PdfWriter()
for _ in range(3):
    writer.add_blank_page(400, 400)

note = writer.add_annotation(0, Text(rect=(20, 340, 40, 360), text="Check this figure", open=False))
extra(note, T="Reviewer A", Subj="Question", NM="note-1", M="D:20261201103000+01'00'", CreationDate="D:20261201100000Z",
      C=numbers(1, 0.8, 0), F=4, Name="/Comment")
popup = writer.add_annotation(0, Popup(rect=(50, 300, 200, 360), parent=note, open=False))
note[NameObject("/Popup")] = popup.indirect_reference
reply = writer.add_annotation(0, Text(rect=(20, 340, 40, 360), text="Fixed in the next draft"))
extra(reply, T="Author B", IRT=note.indirect_reference, RT="/R", M="D:20261202090000Z", F=4)

highlight = writer.add_annotation(0, Highlight(
    rect=(60, 250, 260, 290),
    quad_points=numbers(60, 290, 260, 290, 60, 275, 260, 275, 60, 268, 180, 268, 60, 252, 180, 252),
    highlight_color="ffff00"))
extra(highlight, T="Reviewer A", CA=FloatObject(0.5), F=4)

writer.add_annotation(0, FreeText(text="Draft", rect=(280, 340, 380, 370), font="Helvetica", font_size="14pt"))
writer.add_annotation(0, Line(p1=(20, 200), p2=(180, 220), rect=(20, 195, 180, 225)))
writer.add_annotation(0, Rectangle(rect=(200, 180, 260, 230), interior_color="ff0000"))
writer.add_annotation(0, Ellipse(rect=(280, 180, 340, 230)))
writer.add_annotation(0, Polygon(vertices=[(20, 120), (60, 160), (100, 120)]))
writer.add_annotation(0, Link(rect=(120, 120, 220, 140), url="https://example.org/annotations"))

page = writer.pages[0]
for subtype, entries in [
    ("/Ink", {"Rect": numbers(240, 100, 300, 160), "InkList": ArrayObject([numbers(240, 100, 270, 160, 300, 100)]), "C": numbers(0, 0, 1)}),
    ("/StrikeOut", {"Rect": numbers(60, 60, 200, 80), "QuadPoints": numbers(60, 80, 200, 80, 60, 60, 200, 60), "C": numbers(1, 0, 0), "T": "Reviewer A"}),
    ("/Stamp", {"Rect": numbers(300, 20, 380, 60), "Name": "/Draft", "F": 2}),
]:
    annotation = DictionaryObject({NameObject("/Type"): NameObject("/Annot"), NameObject("/Subtype"): NameObject(subtype)})
    extra(annotation, **entries)
    page["/Annots"].append(writer._add_object(annotation))

# Page 3: an indirect /Annots array with a null and a dangling reference, which readers skip.
broken = writer._add_object(ArrayObject([NullObject(), IndirectObject(9999, 0, writer)]))
writer.pages[2][NameObject("/Annots")] = broken

writer.add_metadata({"/Producer": "pypdf fixture", "/CreationDate": "D:20261201000000Z"})
with open(OUT / "pypdf.pdf", "wb") as stream:
    writer.write(stream)
print(f"wrote {OUT / 'pypdf.pdf'}")
