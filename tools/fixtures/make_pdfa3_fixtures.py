"""Makes the PDF/A-3 fixtures in tests/PdfOmnibus.Tests/Fixtures/pdfa from LibreOffice's PDF/A-2b file there, so that
tools/validate/verapdf.sh --self-test proves veraPDF checks attachments (ISO 19005-3, 6.8):

good-pypdf-pdfa-3b.pdf    the PDF/A-2b file as PDF/A-3b, with an XML file attached as PDF/A-3 wants it: a media type,
                          /Params /ModDate, /AFRelationship, and in the catalog's /AF
bad-attachment-pdfa-3b.pdf the same with an XML file attached as PDF/A-3 doesn't allow: no media type, no relationship,
                          not associated with the document

Run from the repository root, after make_pdfa_fixtures.py:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_pdfa3_fixtures.py
"""
from pathlib import Path

from pypdf import PdfReader, PdfWriter
from pypdf.generic import ArrayObject, DecodedStreamObject, DictionaryObject, NameObject, NumberObject, TextStringObject

FOLDER = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "pdfa"
XML = b'<?xml version="1.0" encoding="UTF-8"?>\n<data><value>42</value></data>\n'


def make(target, good):
    writer = PdfWriter(clone_from=PdfReader(FOLDER / "good-libreoffice-pdfa-2b.pdf"))
    root = writer._root_object

    # The XMP says part 3 instead of 2; it is otherwise LibreOffice's.
    metadata = root["/Metadata"].get_object()
    xmp = metadata.get_data()
    for old, new in ((b"pdfaid:part>2<", b"pdfaid:part>3<"), (b'pdfaid:part="2"', b'pdfaid:part="3"')):
        xmp = xmp.replace(old, new)
    assert b"pdfaid:part>3<" in xmp or b'pdfaid:part="3"' in xmp, "no PDF/A part in the XMP"
    metadata.set_data(xmp)

    stream = DecodedStreamObject()
    stream.set_data(XML)
    stream[NameObject("/Type")] = NameObject("/EmbeddedFile")
    specification = DictionaryObject({
        NameObject("/Type"): NameObject("/Filespec"),
        NameObject("/F"): TextStringObject("data.xml"),
        NameObject("/UF"): TextStringObject("data.xml"),
        NameObject("/Desc"): TextStringObject("The document's data"),
    })
    if good:
        stream[NameObject("/Subtype")] = NameObject("/text/xml")  # pypdf escapes the slash itself
        stream[NameObject("/Params")] = DictionaryObject({
            NameObject("/Size"): NumberObject(len(XML)),
            NameObject("/ModDate"): TextStringObject("D:20260101000000Z"),
        })
        specification[NameObject("/AFRelationship")] = NameObject("/Data")
    reference = writer._add_object(stream)
    specification[NameObject("/EF")] = DictionaryObject({NameObject("/F"): reference, NameObject("/UF"): reference})
    specification_reference = writer._add_object(specification)
    root[NameObject("/Names")] = DictionaryObject({NameObject("/EmbeddedFiles"): DictionaryObject({
        NameObject("/Names"): ArrayObject([TextStringObject("data.xml"), specification_reference])})})
    if good:
        root[NameObject("/AF")] = ArrayObject([specification_reference])
    with open(FOLDER / target, "wb") as f:
        writer.write(f)
    print(target)


make("good-pypdf-pdfa-3b.pdf", good=True)
make("bad-attachment-pdfa-3b.pdf", good=False)
