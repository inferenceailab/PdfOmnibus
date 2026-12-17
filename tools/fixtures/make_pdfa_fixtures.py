"""Makes the PDF/A and PDF/UA fixtures in tests/PdfOmnibus.Tests/Fixtures/pdfa: files veraPDF must pass, made by
LibreOffice, and files that claim conformance without it, which veraPDF must fail (tools/validate/verapdf.sh
--self-test proves the CI check bites with them).

Run in a container with LibreOffice and pypdf, from the repository root:

    docker run --rm -v "$PWD:/repo" -w /repo python:3.13-slim sh -c \\
        "apt-get update -qq && apt-get install -y -qq --no-install-recommends libreoffice-writer-nogui > /dev/null &&
         pip install --quiet pypdf==7.2.0 && python tools/fixtures/make_pdfa_fixtures.py"

good-libreoffice-pdfa-2b.pdf   LibreOffice's export as PDF/A-2b
good-libreoffice-pdfua-1.pdf   LibreOffice's export as PDF/UA-1 (tagged, with alternative text)
bad-claims-pdfa-2b.pdf         says PDF/A-2b in its XMP, but its font isn't embedded and it has no output intent
bad-claims-pdfua-1.pdf         says PDF/UA-1 in its XMP, but has no structure tree
"""
import json
import subprocess
import tempfile
from pathlib import Path

from pypdf import PdfWriter
from pypdf.generic import ContentStream, DecodedStreamObject, DictionaryObject, NameObject

OUT = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "pdfa"

HTML = """<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><title>Archive fixture</title><meta name="author" content="PdfLib"></head>
<body>
<p><b>Archive fixture</b></p>
<p>A short document LibreOffice exports as PDF/A and PDF/UA, for veraPDF to pass: real text in an embedded font,
a heading, a list and a table.</p>
<h1>A list</h1>
<ul><li>First item</li><li>Second item</li></ul>
<h1>A table</h1>
<table border="1"><tr><th>Name</th><th>Value</th></tr><tr><td>Alpha</td><td>1</td></tr></table>
</body></html>
"""


def libreoffice(source, target, options):
    """Exports source with LibreOffice's PDF filter and these options, as target."""
    with tempfile.TemporaryDirectory() as profile, tempfile.TemporaryDirectory() as out:
        subprocess.run(["soffice", f"-env:UserInstallation=file://{profile}", "--headless", "--convert-to",
                        f"pdf:writer_pdf_Export:{json.dumps(options)}", "--outdir", out, str(source)],
                       check=True, capture_output=True)
        (Path(out) / (source.stem + ".pdf")).replace(target)


def claiming(path, xmp_part):
    """A one-page file in unembedded Helvetica whose XMP claims what it isn't."""
    writer = PdfWriter()
    page = writer.add_blank_page(595, 842)
    font = writer._add_object(DictionaryObject({NameObject("/Type"): NameObject("/Font"), NameObject("/Subtype"): NameObject("/Type1"),
                                                NameObject("/BaseFont"): NameObject("/Helvetica")}))
    page[NameObject("/Resources")] = DictionaryObject({NameObject("/Font"): DictionaryObject({NameObject("/F1"): font})})
    content = ContentStream(None, None)
    content.set_data(b"BT /F1 24 Tf 72 760 Td (Not what it claims) Tj ET")
    page[NameObject("/Contents")] = writer._add_object(content)
    xmp = f"""<?xpacket begin="﻿" id="W5M0MpCehiHzreSzNTczkc9d"?>
<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
<rdf:Description rdf:about="" {xmp_part}/>
</rdf:RDF></x:xmpmeta>
<?xpacket end="w"?>""".encode("utf-8")
    metadata = DecodedStreamObject()
    metadata.set_data(xmp)
    metadata[NameObject("/Type")] = NameObject("/Metadata")
    metadata[NameObject("/Subtype")] = NameObject("/XML")
    writer._root_object[NameObject("/Metadata")] = writer._add_object(metadata)
    with open(path, "wb") as file:
        writer.write(file)


OUT.mkdir(parents=True, exist_ok=True)
with tempfile.TemporaryDirectory() as folder:
    source = Path(folder) / "fixture.html"
    source.write_text(HTML, encoding="utf-8")
    libreoffice(source, OUT / "good-libreoffice-pdfa-2b.pdf", {"SelectPdfVersion": {"type": "long", "value": "2"}})
    libreoffice(source, OUT / "good-libreoffice-pdfua-1.pdf", {"PDFUACompliance": {"type": "boolean", "value": "true"}})
claiming(OUT / "bad-claims-pdfa-2b.pdf", 'xmlns:pdfaid="http://www.aiim.org/pdfa/ns/id/" pdfaid:part="2" pdfaid:conformance="B"')
claiming(OUT / "bad-claims-pdfua-1.pdf", 'xmlns:pdfuaid="http://www.aiim.org/pdfua/ns/id/" pdfuaid:part="1"')
print("\n".join(sorted(p.name for p in OUT.glob("*.pdf"))))
