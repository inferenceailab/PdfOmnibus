"""Check PDF files with independent tools: qpdf --check and pypdf in strict mode, and for embedded
fonts fontTools and OTS (the OpenType Sanitizer browsers use). An embedded CFF program (FontFile3 /CIDFontType0C)
must load in fontTools, every glyph must draw, and /W must give each glyph its charstring's width.

Any error or warning fails the check. None of the tools shares code with PdfOmnibus, so they catch
mistakes our own tests (PdfAssert) might share with the writer.

An encrypted <name>.pdf is opened with the password in <name>.password.txt next to it, if there is one (else
the empty user password, which qpdf and pypdf try by themselves).

If <name>.expected-text.txt sits next to <name>.pdf, every line in it must come out of the PDF exactly,
through pypdf or poppler's pdftotext (which also reads /ActualText): proof that the text can be
copied and searched.

If <name>.expected-outline.txt sits next to <name>.pdf, pypdf must read that outline (titles indented two spaces a
level); if <name>.expected-links.txt does, a link must lead to each web address it lists. Every link and bookmark
must lead somewhere: a page of the file, a name it defines, a web address, or a page or name of another PDF that sits
where its relative file specification says (remote go-to actions, 12.6.4.3).

If <name>.expected-fields.json sits next to <name>.pdf, pypdf must read those form field values, and viewers
must show the texts it lists: poppler once qpdf has flattened the widgets onto the page, and MuPDF's mutool
(if installed) as it draws the page. MuPDF must also find a widget for each field, to fill it in as a viewer does.

If <name>.expected-structure.txt sits next to <name>.pdf, poppler's pdfinfo must read the same structure tree:
the element types, indented by depth (tagged PDF, ISO 32000-1, 14.7).

Every signature in a file must check out in poppler's pdfsig (the signed bytes match the signature) and in pyHanko
(intact and valid, and trusted when <name>.trust.pem next to it holds the root to trust); the newest one must cover
the whole file. A PAdES signature (/ETSI.CAdES.detached) must also be a PAdES baseline one: the ESS
signing-certificate-v2 attribute and /M, no signing-time attribute; and pass pyHanko's AdES validation (ETSI EN
319 102-1) at its level: the basic process for B-B, the one with time for B-T (a signature timestamp). Revocation
isn't checked: the samples' test certificates have no revocation service. The self-test also changes a signed byte
and expects both to notice.

If <name>.expected-barcodes.txt sits next to <name>.pdf, zxing-cpp must decode every line of it from the pages as
poppler's pdftoppm renders them at 400 dpi: the barcodes PdfOmnibus drew hold what they should, read by a decoder and a
renderer that share no code with it. zxing-cpp reports a UPC-A as the EAN-13 it also is, with a leading 0; either
counts. The self-test expects a text that isn't on the page and must miss it.

If <name>.expected-annotations.txt sits next to <name>.pdf, pypdf must read the annotations it lists ("page type" per
line), each but popups and links with a normal appearance that poppler draws: inside its rectangle, the page rendered
with annotations differs from the page rendered without. If <name>.renders-like.txt names another PDF of the folder,
every page must render in poppler like that file's: a flattened copy looks as the original did. The self-test takes
the appearance off an annotation and must notice.

If <name>.redacted-text.txt sits next to <name>.pdf, none of its lines may come out of the PDF: not through pypdf,
poppler's pdftotext or MuPDF, nor stand in the file once qpdf has decompressed it (as text, UTF-16BE or hex). If
<name>.redacted-areas.txt lists areas ("page left bottom right top" in points, then "text" for an overlay with text),
poppler must render them dark, and renders-like compares the rest of the page. The self-test lists text the file still
shows, and an area that isn't dark, and must catch both.

A ZUGFeRD / Factur-X e-invoice (its XMP names the Factur-X namespace) must follow Factur-X 1.07's hybrid rules
(BR-HYBRID): the fx properties and their extension schema, the attachment their DocumentFileName names, text/xml, the
relationship its profile allows, the catalog's /AF, and XML whose guideline ID names the same profile.

Usage:
  python validate.py <folder-or-file>...          check every PDF; exit 1 on any problem
  python validate.py --self-test <folder-or-file>  corrupt copies of a valid PDF; exit 1 unless
                                                    every corrupted copy is rejected

Needs qpdf on PATH and pypdf (see requirements.txt).
"""
import datetime
import io
import json
import logging
import re
import subprocess
import sys
import tempfile
import warnings
from pathlib import Path

import ots
import pypdf
from fontTools.cffLib import CFFFontSet
from fontTools.pens.boundsPen import BoundsPen
from fontTools.ttLib import TTFont
from pypdf.generic import ArrayObject, DictionaryObject, IndirectObject, StreamObject


class WarningCollector(logging.Handler):
    """Collects pypdf's log warnings; pypdf reports many recoverable problems only this way."""

    def __init__(self):
        super().__init__(logging.WARNING)
        self.messages = []

    def emit(self, record):
        self.messages.append(record.getMessage())


def password(path):
    """The password in <name>.password.txt next to an encrypted file, or None."""
    file = path.with_name(path.stem + ".password.txt")
    return file.read_text(encoding="utf-8").strip() if file.exists() else None


def check_qpdf(path):
    secret = password(path)
    options = [f"--password={secret}"] if secret is not None else []
    result = subprocess.run(["qpdf", "--check", *options, str(path)], capture_output=True, text=True)
    # Exit code 0: no problems. 2: errors. 3: warnings only. Both fail the check.
    if result.returncode == 0:
        return []
    lines = (result.stderr + result.stdout).strip().splitlines()
    return [f"qpdf --check exited {result.returncode}: " + " | ".join(lines[:5])]


def walk(obj, seen):
    """Resolve every object reachable from obj and decode every stream on the way, but JBIG2 images: pypdf hands those
    to an external jbig2dec, whose absence says nothing about the file."""
    if isinstance(obj, IndirectObject):
        key = (obj.idnum, obj.generation)
        if key in seen:
            return
        seen.add(key)
        obj = obj.get_object()
        if obj is None:
            raise ValueError(f"reference {key[0]} {key[1]} R points at no object")
    if isinstance(obj, StreamObject) and "/JBIG2Decode" not in str(obj.get("/Filter", "")):
        obj.get_data()
    # Iterate the raw values so references stay references: that's what stops cycles like /Parent.
    if isinstance(obj, DictionaryObject):
        for value in dict.values(obj):
            walk(value, seen)
    elif isinstance(obj, ArrayObject):
        for item in list.__iter__(obj):
            walk(item, seen)


def check_pypdf(path):
    """Returns (problems, summary)."""
    collector = WarningCollector()
    logger = logging.getLogger("pypdf")
    logger.addHandler(collector)
    problems, summary = [], "unreadable by pypdf"
    try:
        with warnings.catch_warnings():
            warnings.simplefilter("error")
            reader = pypdf.PdfReader(path, strict=True, password=password(path))
            seen = set()
            walk(reader.trailer, seen)
            for page in reader.pages:
                page.extract_text()
            summary = f"{len(reader.pages)} page(s), {len(seen)} objects"
    except Exception as error:  # noqa: BLE001 - any failure is a finding
        problems.append(f"pypdf: {type(error).__name__}: {error}")
    finally:
        logger.removeHandler(collector)
    problems += [f"pypdf warning: {message}" for message in collector.messages]
    return problems, summary


def check_embedded_fonts(path):
    """Every embedded TrueType program (FontFile2) must load in fontTools and pass OTS; every CFF one (FontFile3
    /CIDFontType0C) must load in fontTools, draw every glyph and agree with /W.

    Returns (problems, number of fonts checked).
    """
    problems, count = [], 0
    try:
        reader = pypdf.PdfReader(path, password=password(path))
        descriptors = []
        collect(reader.trailer, set(), descriptors)
    except Exception as error:  # noqa: BLE001 - check_pypdf reports unreadable files
        return [f"fonts: can't read the file: {error}"], 0

    for cid_font, descriptor in descriptors:
        name = descriptor.get("/FontName", "?")
        count += 1
        if "/FontFile3" in descriptor:
            problems += [f"font {name}: {problem}" for problem in check_cff(cid_font, descriptor["/FontFile3"].get_object())]
            continue
        data = descriptor["/FontFile2"].get_object().get_data()
        try:
            font = TTFont(io.BytesIO(data))
            for tag in font.keys():
                if tag != "GlyphOrder":
                    font[tag]  # decompile every table
        except Exception as error:  # noqa: BLE001 - any failure is a finding
            problems.append(f"font {name}: fontTools can't read it: {type(error).__name__}: {error}")
            continue
        with tempfile.TemporaryDirectory() as folder:
            source, target = Path(folder) / "font.ttf", Path(folder) / "sanitized.ttf"
            source.write_bytes(data)
            result = ots.sanitize(str(source), str(target), capture_output=True, text=True)
            if result.returncode != 0:
                problems.append(f"font {name}: OTS rejects it: {(result.stderr or result.stdout).strip()[:200]}")
    return problems, count


def check_cff(cid_font, stream):
    """A CIDFontType0C program: CID-keyed, every glyph draws, and /W matches the charstring widths."""
    if stream.get("/Subtype") != "/CIDFontType0C" or cid_font is None or cid_font.get("/Subtype") != "/CIDFontType0":
        return [f"FontFile3 {stream.get('/Subtype')} in a {cid_font and cid_font.get('/Subtype')}: PdfOmnibus writes CIDFontType0C in CIDFontType0"]
    try:
        cff = CFFFontSet()
        cff.decompile(io.BytesIO(stream.get_data()), None)
        top = cff.topDictIndex[0]
        if not hasattr(top, "ROS"):
            return ["the CFF program isn't CID-keyed"]
        glyph_of_cid = {0 if name == ".notdef" else int(name[3:]): name for name in top.charset}
        widths = {}
        for name in top.charset:
            charstring = top.CharStrings[name]
            charstring.draw(BoundsPen(None))  # runs the charstring and the subroutines it calls
            fd = top.FDArray[top.FDSelect[top.charset.index(name)]]
            # FreeType's and pdf.js's rule: the Font DICT's matrix, times the Top DICT's when both are written.
            fd_matrix, top_matrix = fd.rawDict.get("FontMatrix"), top.rawDict.get("FontMatrix")
            scale = (fd_matrix[0] if fd_matrix else 1) * (top_matrix[0] if top_matrix else 1 if fd_matrix else 0.001)
            widths[name] = charstring.width * scale * 1000
    except Exception as error:  # noqa: BLE001 - any failure is a finding
        return [f"fontTools can't read the CFF program: {type(error).__name__}: {error}"]
    problems = []
    w = list(cid_font.get("/W", []))
    for i in range(0, len(w), 2):
        for k, width in enumerate(w[i + 1]):
            cid = int(w[i]) + k
            if cid not in glyph_of_cid:
                problems.append(f"/W lists CID {cid}, which the CFF program doesn't have")
            elif abs(widths[glyph_of_cid[cid]] - float(width)) > 0.01:
                problems.append(f"CID {cid}: /W {float(width)}, the charstring {widths[glyph_of_cid[cid]]:.3f}")
    return problems


def is_cff(font_file):
    """Whether a FontFile3 holds a CID-keyed CFF program, as PdfOmnibus writes; other producers' Type1C and OpenType
    programs (in merged or edited files) aren't checked."""
    return font_file is not None and font_file.get_object().get("/Subtype") == "/CIDFontType0C"


def collect(obj, seen, descriptors, cid_font=None):
    """Finds every font descriptor with an embedded TrueType or CFF program, with the CIDFont that holds it."""
    if isinstance(obj, IndirectObject):
        key = (obj.idnum, obj.generation)
        if key in seen:
            return
        seen.add(key)
        obj = obj.get_object()
    if isinstance(obj, DictionaryObject):
        if obj.get("/Type") == "/FontDescriptor" and ("/FontFile2" in obj or is_cff(obj.get("/FontFile3"))):
            descriptors.append((cid_font, obj))
        holder = obj if obj.get("/Subtype") in ("/CIDFontType0", "/CIDFontType2") else cid_font
        for value in dict.values(obj):
            collect(value, seen, descriptors, holder)
    elif isinstance(obj, ArrayObject):
        for item in list.__iter__(obj):
            collect(item, seen, descriptors, cid_font)


def check_expected_text(path):
    """If <name>.expected-text.txt sits next to <name>.pdf, each of its lines must come out of the PDF
    exactly, from pypdf or from poppler's pdftotext.

    pypdf reads the ToUnicode maps. pdftotext also reads /ActualText, which complex scripts need:
    a Devanagari vowel sign drawn before its consonant, or right-to-left text drawn in visual order,
    only copies in reading order through it. Returns (problems, lines, found by pypdf, found by poppler).
    """
    expected_file = path.with_name(path.stem + ".expected-text.txt")
    if not expected_file.exists():
        return [], 0, 0, 0
    try:
        reader = pypdf.PdfReader(path, password=password(path))
        from_pypdf = collapse("\n".join(page.extract_text() for page in reader.pages))
    except Exception as error:  # noqa: BLE001 - check_pypdf reports unreadable files
        return [f"text: can't extract: {error}"], 0, 0, 0
    from_poppler = collapse(poppler_text(path))
    lines = [collapse(line) for line in expected_file.read_text(encoding="utf-8").splitlines() if line]
    missing = [line for line in lines if line not in from_pypdf and line not in from_poppler]
    return ([f"text not extracted: {line!r}" for line in missing], len(lines),
            sum(line in from_pypdf for line in lines), sum(line in from_poppler for line in lines))


def check_barcodes(path):
    """If <name>.expected-barcodes.txt sits next to <name>.pdf, zxing-cpp must decode each of its lines from the
    pages, rendered in gray by pdftoppm at 400 dpi. Returns (problems, codes expected)."""
    expected_file = path.with_name(path.stem + ".expected-barcodes.txt")
    if not expected_file.exists():
        return [], 0
    expected = [line for line in expected_file.read_text(encoding="utf-8").splitlines() if line]
    try:
        import zxingcpp
        from PIL import Image
    except ImportError as error:
        return [f"barcodes: can't decode without {error.name}"], 0
    decoded = set()
    with tempfile.TemporaryDirectory() as folder:
        try:
            subprocess.run(["pdftoppm", "-r", "400", "-gray", str(path), str(Path(folder) / "page")], capture_output=True, check=True)
        except (OSError, subprocess.CalledProcessError) as error:
            return [f"barcodes: pdftoppm can't render the pages: {error}"], 0
        for image in sorted(Path(folder).glob("page*.pgm")):
            with Image.open(image) as page:
                for result in zxingcpp.read_barcodes(page):
                    decoded.add(result.text)
                    if result.format == zxingcpp.BarcodeFormat.EAN13 and result.text.startswith("0"):
                        decoded.add(result.text[1:])  # a UPC-A
    return [f"barcode not decoded: {line!r}" for line in expected if line not in decoded], len(expected)


def poppler_page(path, page, hide_annotations=False, dpi=72):
    """Page `page` (1-based) as poppler's pdftoppm renders it, in gray, or None without poppler."""
    with tempfile.TemporaryDirectory() as folder:
        options = ["-hide-annotations"] if hide_annotations else []
        try:
            subprocess.run(["pdftoppm", "-r", str(dpi), "-gray", "-f", str(page), "-l", str(page), *options, str(path),
                            str(Path(folder) / "page")], capture_output=True, check=True)
        except (OSError, subprocess.CalledProcessError):
            return None
        from PIL import Image
        image = next(Path(folder).glob("page*.pgm"))
        with Image.open(image) as rendered:
            return rendered.copy()


def check_annotations(path):
    """If <name>.expected-annotations.txt sits next to <name>.pdf, pypdf must read the annotations it lists, one per
    line as "page type" (e.g. "1 Highlight"), in the pages' order; every one but popups and links must have a normal
    appearance, and poppler must draw it: inside its rectangle, the page rendered with annotations differs from the
    page rendered without. An empty file means no annotations at all. Returns (problems, annotations checked)."""
    expected_file = path.with_name(path.stem + ".expected-annotations.txt")
    if not expected_file.exists():
        return [], 0
    expected = [line.strip() for line in expected_file.read_text(encoding="utf-8").splitlines() if line.strip()]
    try:
        reader = pypdf.PdfReader(path, strict=True, password=password(path))
    except Exception as error:  # noqa: BLE001 - check_pypdf reports unreadable files
        return [f"annotations: can't read: {error}"], 0
    found, problems, rendered = [], [], {}
    for number, page in enumerate(reader.pages, start=1):
        for entry in page.get("/Annots") or []:
            annotation = entry.get_object()
            subtype = str(annotation.get("/Subtype", "")).lstrip("/")
            found.append(f"{number} {subtype}")
            if subtype in ("Popup", "Link"):
                continue
            appearance = annotation.get("/AP")
            if appearance is None or "/N" not in appearance.get_object():
                problems.append(f"annotation {number} {subtype} has no normal appearance")
                continue
            if number not in rendered:
                rendered[number] = (poppler_page(path, number), poppler_page(path, number, hide_annotations=True))
            shown, hidden = rendered[number]
            if shown is None or hidden is None:
                continue  # without poppler, pypdf's part still counts
            height = float(page.mediabox.top)
            x0, y0, x1, y1 = (float(v) for v in annotation["/Rect"])
            box = (int(min(x0, x1)), int(height - max(y0, y1)), int(max(x0, x1)) + 1, int(height - min(y0, y1)) + 1)
            from PIL import ImageChops
            if ImageChops.difference(shown.crop(box), hidden.crop(box)).getbbox() is None:
                problems.append(f"annotation {number} {subtype} draws nothing in poppler")
    if found != expected:
        problems.append(f"annotations: expected {expected}, pypdf read {found}")
    return problems, len(found)


def check_renders_like(path):
    """If <name>.renders-like.txt sits next to <name>.pdf, naming another PDF in the same folder, every page must render
    in poppler like that file's, annotations and all: no more than 0.1% of the pixels differ by more than 64 levels.
    A flattened file must look as the original did. Returns (problems, pages compared)."""
    like_file = path.with_name(path.stem + ".renders-like.txt")
    if not like_file.exists():
        return [], 0
    original = path.with_name(like_file.read_text(encoding="utf-8").strip())
    pages = len(pypdf.PdfReader(path, password=password(path)).pages)
    if not original.exists() or len(pypdf.PdfReader(original).pages) != pages:
        return [f"renders like: {original.name} is missing or has another number of pages"], 0
    from PIL import ImageChops, ImageDraw
    problems = []
    areas = redacted_areas(path)
    for number in range(1, pages + 1):
        mine, theirs = poppler_page(path, number, dpi=100), poppler_page(original, number, dpi=100)
        if mine is None or theirs is None:
            return [], 0
        # A redacted file renders like its original outside the redacted areas (and two pixels around them).
        for page, left, top, right, bottom, _ in pixel_areas(path, areas, dpi=100):
            if page == number:
                for image in (mine, theirs):
                    ImageDraw.Draw(image).rectangle([left - 2, top - 2, right + 2, bottom + 2], fill=0)
        changed = ImageChops.difference(mine, theirs).point(lambda v: 255 if v > 64 else 0).histogram()[255]
        if changed > mine.width * mine.height / 1000:
            problems.append(f"page {number} renders unlike {original.name}: {changed} pixels differ")
    return problems, pages


def redacted_areas(path):
    """The areas <name>.redacted-areas.txt lists, one per line as "page left bottom right top" in points, then "text"
    for an overlay that shows text: (page, left, bottom, right, top, shows text)."""
    areas_file = path.with_name(path.stem + ".redacted-areas.txt")
    if not areas_file.exists():
        return []
    areas = []
    for line in areas_file.read_text(encoding="utf-8").splitlines():
        if line.strip():
            page, left, bottom, right, top, *text = line.split()
            areas.append((int(page), float(left), float(bottom), float(right), float(top), text == ["text"]))
    return areas


def pixel_areas(path, areas, dpi):
    """The areas in pixels of the pages poppler renders at dpi: (page, left, top, right, bottom, shows text), from each
    page's media box."""
    reader = pypdf.PdfReader(path, password=password(path))
    scale = dpi / 72
    result = []
    for page, left, bottom, right, top, text in areas:
        box = reader.pages[page - 1].mediabox
        result.append((page, (left - float(box.left)) * scale, (float(box.top) - top) * scale,
                       (right - float(box.left)) * scale, (float(box.top) - bottom) * scale, text))
    return result


def check_redacted(path):
    """If <name>.redacted-text.txt sits next to <name>.pdf, none of its lines may come out of the PDF, in any case:
    not through pypdf, poppler's pdftotext or MuPDF's mutool (if installed), nor stand in the file once qpdf has
    decompressed every stream, as PDFDocEncoding, UTF-16BE or hex. If <name>.redacted-areas.txt sits next to it, poppler
    must render every pixel inside each area dark: the overlay, and nothing that shows through it; at least 60% of
    them in an area whose overlay shows text.
    Returns (problems, lines, areas)."""
    lines_file = path.with_name(path.stem + ".redacted-text.txt")
    if not lines_file.exists():
        return [], 0, 0
    lines = [collapse(line).strip() for line in lines_file.read_text(encoding="utf-8").splitlines() if line.strip()]
    secret = password(path)
    reader = pypdf.PdfReader(path, password=secret)
    texts = {"pypdf": "\n".join(page.extract_text() for page in reader.pages), "poppler": poppler_text(path)}
    try:
        options = ["-p", secret] if secret is not None else []
        texts["MuPDF"] = subprocess.run(["mutool", "draw", "-q", "-F", "txt", *options, str(path)],
                                        capture_output=True, check=True).stdout.decode("utf-8")
    except (OSError, subprocess.CalledProcessError):
        pass
    problems = []
    for line in lines:
        for tool, text in texts.items():
            if line.lower() in collapse(" ".join(text.split())).lower():
                problems.append(f"redacted: {tool} still extracts {line!r}")
    with tempfile.TemporaryDirectory() as folder:
        expanded = Path(folder) / "expanded.pdf"
        options = [f"--password={secret}"] if secret is not None else []
        result = subprocess.run(["qpdf", *options, "--qdf", "--object-streams=disable", "--decode-level=all", str(path), str(expanded)],
                                capture_output=True)
        data = expanded.read_bytes().lower() if expanded.exists() else b""
        if result.returncode not in (0, 3) or not data:
            problems.append("redacted: qpdf can't decompress the file to search it")
        for line in lines:
            for form, encoded in (("as text", line.encode("latin-1", "replace")), ("in UTF-16BE", line.encode("utf-16-be")),
                                  ("in hex", line.encode("latin-1", "replace").hex().encode())):
                if encoded.lower() in data:
                    problems.append(f"redacted: the decompressed file still holds {line!r} {form}")
    areas = redacted_areas(path)
    for page, left, top, right, bottom, text in pixel_areas(path, areas, dpi=100):
        image = poppler_page(path, page, dpi=100)
        if image is None:
            break
        inside = image.crop((int(left) + 2, int(top) + 2, int(right) - 1, int(bottom) - 1))
        light = sum(inside.point(lambda v: 255 if v > 64 else 0).histogram()[255:])
        if light > (0.4 * inside.width * inside.height if text else 0):
            problems.append(f"redacted: page {page}'s area at ({left:.0f}, {top:.0f}) px shows {light} light pixel(s) through its overlay")
    return problems, len(lines), len(areas)


def collapse(text):
    return re.sub(r"[ \t]+", " ", text)


def poppler_text(path, layout=False):
    """The text pdftotext extracts, in reading order; "" without poppler. With layout, as the page lays it out:
    spaced-out letters, as in a comb field, stay on their line.

    pdftotext prints a right-to-left run in visual order between the marks RLE (U+202B) and PDF
    (U+202C); reversing the run's characters gives back the order it is read in.
    """
    try:
        secret = password(path)
        options = ["-upw", secret] if secret is not None else []
        options += ["-layout"] if layout else []
        result = subprocess.run(["pdftotext", "-enc", "UTF-8", *options, str(path), "-"], capture_output=True, check=True)
    except (OSError, subprocess.CalledProcessError):
        return ""
    text = result.stdout.decode("utf-8")
    return re.sub("‫([^‫‬]*)‬", lambda run: run.group(1)[::-1], text)


def check_links(path):
    """Every link annotation needs a rectangle and a target that exists: a page of this document, a
    named destination the document defines, a web address in printable ASCII (12.6.4.7), or a page or
    named destination of another PDF next to this one (12.6.4.3).

    Returns (problems, number of links).
    """
    try:
        reader = pypdf.PdfReader(path, password=password(path))
        pages = {page.indirect_reference.idnum for page in reader.pages}
        named = reader.named_destinations
    except Exception as error:  # noqa: BLE001 - check_pypdf reports unreadable files
        return [f"links: can't read the file: {error}"], 0

    problems, count = [], 0
    for number, page in enumerate(reader.pages, 1):
        for annotation in page.get("/Annots") or []:
            annotation = annotation.get_object()
            if annotation.get("/Subtype") != "/Link":
                continue
            count += 1
            where = f"page {number}, link {count}"
            rect = annotation.get("/Rect")
            if rect is None or len(rect) != 4:
                problems.append(f"{where}: no /Rect [x1 y1 x2 y2]")
            target, action = annotation.get("/Dest"), annotation.get("/A")
            if action is not None:
                action = action.get_object()
                if action.get("/S") == "/URI":
                    uri = action.get("/URI")
                    raw = bytes(uri) if isinstance(uri, bytes) else getattr(uri, "original_bytes", str(uri).encode("utf-8"))
                    if not raw or any(byte < 0x21 or byte > 0x7E for byte in raw):
                        problems.append(f"{where}: /URI is not printable ASCII: {raw!r}")
                    continue
                if action.get("/S") == "/GoToR":
                    if problem := remote_problem(path, action):
                        problems.append(f"{where}: {problem}")
                    continue
                if action.get("/S") != "/GoTo":
                    problems.append(f"{where}: action {action.get('/S')} is not checked")
                    continue
                target = action.get("/D")
            if target is None:
                problems.append(f"{where}: neither /Dest nor /A")
            elif problem := destination_problem(target, pages, named):
                problems.append(f"{where}: {problem}")
    return problems, count


def remote_problem(path, action):
    """None when a remote go-to action (12.6.4.3) leads somewhere: /F a file specification (7.11.2; in a dictionary,
    /UF or /F, 7.11.3) of a PDF relative to this file's folder, /D a page index of that file (12.3.2.2) or a name it
    defines (12.3.2.3)."""
    specification = action.get("/F")
    specification = specification.get_object() if specification is not None else None
    if isinstance(specification, DictionaryObject):
        specification = specification.get("/UF") or specification.get("/F")
    if not isinstance(specification, str) or not specification:
        return "GoToR has no file specification in /F"
    if "\\" in specification:
        return f"GoToR file {specification!r} uses a backslash; a file specification separates its parts with '/' (7.11.2)"
    if specification.startswith("/"):
        return f"GoToR file {specification!r} is absolute; only files next to this one are checked"
    other = path.parent / specification
    if not other.is_file():
        return f"GoToR file {specification!r} is not where the link says, relative to this file"
    destination = action.get("/D")
    if destination is None:
        return f"GoToR to {specification!r} has no /D"
    destination = destination.get_object()
    try:
        reader = pypdf.PdfReader(other, password=password(other))
        pages, named = len(reader.pages), reader.named_destinations
    except Exception as error:  # noqa: BLE001 - any failure to read the other file is the problem
        return f"GoToR file {specification!r} can't be read: {error}"
    if isinstance(destination, ArrayObject):
        page = destination[0] if destination else None
        if not isinstance(page, int) or isinstance(page, bool):
            return f"GoToR destination in {specification!r} doesn't start with a page index (12.3.2.2)"
        return None if 0 <= page < pages else f"GoToR page index {page} is not a page of {specification!r} ({pages} pages)"
    name = str(destination).removeprefix("/")
    return None if name in named else f"named destination {name!r} is not defined in {specification!r}"


def destination_problem(target, pages, named):
    """None when the destination exists: an array starting with a page of this document, or a defined name."""
    if isinstance(target.get_object(), ArrayObject):
        page_reference = target.get_object()[0]
        if not isinstance(page_reference, IndirectObject) or page_reference.idnum not in pages:
            return "the destination is not a page of this document"
        return None
    return None if str(target) in named else f"named destination {str(target)!r} is not defined"


def check_outline(path):
    """The outline (bookmarks, 12.3.3) must be a well-linked tree: each item's /Parent, /Prev and /Next
    agree with its parent's /First and /Last, each /Count is the number of items visible below
    (negative when closed), and every bookmark leads somewhere.

    Returns (problems, number of bookmarks).
    """
    try:
        reader = pypdf.PdfReader(path, password=password(path))
        root_reference = dict.get(reader.trailer["/Root"].get_object(), "/Outlines")
        if root_reference is None:
            return [], 0
        pages = {page.indirect_reference.idnum for page in reader.pages}
        named = reader.named_destinations
    except Exception as error:  # noqa: BLE001 - check_pypdf reports unreadable files
        return [f"outline: can't read the file: {error}"], 0

    problems, count, seen = [], 0, set()

    def visible_below(reference, node, path_name):
        """Walks the children of node; returns how many items show below it when it is open."""
        nonlocal count
        total, previous, child_reference = 0, None, dict.get(node, "/First")
        while child_reference is not None:
            if child_reference.idnum in seen:
                problems.append(f"{path_name}: the outline has a loop")
                return total
            seen.add(child_reference.idnum)
            child = child_reference.get_object()
            count += 1
            title = str(child.get("/Title", "?"))
            where = f"bookmark {title!r}"
            if getattr(dict.get(child, "/Parent"), "idnum", None) != reference.idnum:
                problems.append(f"{where}: /Parent is not the item above it")
            if getattr(dict.get(child, "/Prev"), "idnum", None) != getattr(previous, "idnum", None):
                problems.append(f"{where}: /Prev is not the item before it")
            action = child.get("/A")
            action = action.get_object() if action is not None else None
            target = child.get("/Dest") or (action or {}).get("/D")
            if child.get("/Dest") is None and action is not None and action.get("/S") == "/GoToR":
                if problem := remote_problem(path, action):
                    problems.append(f"{where}: {problem}")
            elif target is None:
                problems.append(f"{where}: no destination")
            elif problem := destination_problem(target, pages, named):
                problems.append(f"{where}: {problem}")
            below = visible_below(child_reference, child, where)
            child_count = child.get("/Count")
            if dict.get(child, "/First") is not None and (child_count is None or abs(child_count) != below):
                problems.append(f"{where}: /Count is {child_count}, but {below} items are below it")
            total += 1 + (below if child_count is not None and child_count > 0 else 0)
            previous, child_reference = child_reference, dict.get(child, "/Next")
        if getattr(dict.get(node, "/Last"), "idnum", None) != getattr(previous, "idnum", None):
            problems.append(f"{path_name}: /Last is not the last item")
        return total

    root = root_reference.get_object()
    visible = visible_below(root_reference, root, "outline")
    if root.get("/Count", 0) != visible:
        problems.append(f"outline: /Count is {root.get('/Count')}, but {visible} items are visible")
    return problems, count


def check_expected_outline(path):
    """If <name>.expected-outline.txt sits next to <name>.pdf, pypdf must read that outline: one title per line, indented
    by two spaces a level, in order.

    Returns (problems, number of titles checked).
    """
    expected_file = path.with_name(path.stem + ".expected-outline.txt")
    if not expected_file.exists():
        return [], 0
    expected = [line.rstrip() for line in expected_file.read_text(encoding="utf-8").splitlines() if line.strip()]
    try:
        reader = pypdf.PdfReader(path, password=password(path))
        read = []

        def walk(items, depth):
            for item in items:
                if isinstance(item, list):
                    walk(item, depth + 1)
                else:
                    read.append("  " * depth + str(item.title))

        walk(reader.outline, 0)
    except Exception as error:  # noqa: BLE001 - check_pypdf reports unreadable files
        return [f"expected outline: can't read the outline: {error}"], 0
    if read != expected:
        return [f"expected outline: pypdf reads {read}, not {expected}"], 0
    return [], len(expected)


def check_expected_links(path):
    """If <name>.expected-links.txt sits next to <name>.pdf, a link on some page must lead to each web address in it.

    Returns (problems, number of addresses found).
    """
    expected_file = path.with_name(path.stem + ".expected-links.txt")
    if not expected_file.exists():
        return [], 0
    expected = [line.strip() for line in expected_file.read_text(encoding="utf-8").splitlines() if line.strip()]
    try:
        reader = pypdf.PdfReader(path, password=password(path))
        uris = {str(annotation.get_object()["/A"].get_object().get("/URI"))
                for page in reader.pages for annotation in page.get("/Annots") or []
                if annotation.get_object().get("/Subtype") == "/Link" and annotation.get_object().get("/A") is not None}
    except Exception as error:  # noqa: BLE001 - check_pypdf reports unreadable files
        return [f"expected links: can't read the links: {error}"], 0
    missing = [uri for uri in expected if uri not in uris]
    return [f"expected links: no link leads to {uri}" for uri in missing], len(expected) - len(missing)


def check_xmp(path):
    """If the catalog has /Metadata, it must be an uncompressed XML stream whose XMP parses and
    says what the information dictionary says (14.3.2; the mapping PDF/A uses).

    Returns (problems, number of values compared).
    """
    try:
        reader = pypdf.PdfReader(path, password=password(path))
        reference = dict.get(reader.trailer["/Root"].get_object(), "/Metadata")
        if reference is None:
            return [], 0
        stream = reference.get_object()
        info = reader.metadata or {}
        xmp = reader.xmp_metadata
    except Exception as error:  # noqa: BLE001 - any failure is a finding
        return [f"xmp: can't read it: {error}"], 0

    problems = []
    if stream.get("/Type") != "/Metadata" or stream.get("/Subtype") != "/XML":
        problems.append("xmp: /Metadata is not /Type /Metadata /Subtype /XML")
    if "/Filter" in stream:
        problems.append("xmp: the metadata stream is compressed")
    if xmp is None:
        return problems + ["xmp: the packet doesn't parse"], 0

    def text(key):
        value = info.get(key)
        return None if value is None else str(value)

    def utc(moment):
        return None if moment is None else (moment if moment.tzinfo else moment.replace(tzinfo=datetime.timezone.utc)).timestamp()

    pairs = [
        ("Title", text("/Title"), (xmp.dc_title or {}).get("x-default")),
        ("Author", text("/Author"), (xmp.dc_creator or [None])[0]),
        ("Subject", text("/Subject"), (xmp.dc_description or {}).get("x-default")),
        ("Keywords", text("/Keywords"), xmp.pdf_keywords),
        ("Creator", text("/Creator"), xmp.xmp_creator_tool),
        ("Producer", text("/Producer"), xmp.pdf_producer),
        ("CreationDate", utc(reader.metadata.creation_date) if reader.metadata else None, utc(xmp.xmp_create_date)),
        ("ModDate", utc(reader.metadata.modification_date) if reader.metadata else None, utc(xmp.xmp_modify_date)),
    ]
    for name, in_info, in_xmp in pairs:
        if in_info != in_xmp:
            problems.append(f"xmp: {name} is {in_info!r} in Info but {in_xmp!r} in XMP")
    return problems, sum(1 for _, in_info, _ in pairs if in_info is not None)


PAGE_LAYOUTS = {"/SinglePage", "/OneColumn", "/TwoColumnLeft", "/TwoColumnRight", "/TwoPageLeft", "/TwoPageRight"}
PAGE_MODES = {"/UseNone", "/UseOutlines", "/UseThumbs", "/FullScreen", "/UseOC", "/UseAttachments"}
VIEWER_FLAGS = {"/HideToolbar", "/HideMenubar", "/HideWindowUI", "/FitWindow", "/CenterWindow", "/DisplayDocTitle"}


def check_catalog(path):
    """How the document opens and numbers its pages: /PageLabels must be a number tree with keys in
    ascending order starting at 0 and valid styles (12.4.2, 7.9.7); /PageLayout and /PageMode must be
    names the spec defines; /OpenAction must lead to a page or a defined name; /ViewerPreferences flags
    must be booleans (7.7.2, 12.2).

    Returns (problems, the page labels pypdf reads, or None without /PageLabels).
    """
    try:
        reader = pypdf.PdfReader(path, password=password(path))
        catalog = reader.trailer["/Root"].get_object()
        pages = {page.indirect_reference.idnum for page in reader.pages}
        named = reader.named_destinations
    except Exception as error:  # noqa: BLE001 - check_pypdf reports unreadable files
        return [f"catalog: can't read the file: {error}"], None

    problems, labels = [], None
    if (tree := catalog.get("/PageLabels")) is not None:
        nums = tree.get_object().get("/Nums")
        if nums is None:
            problems.append("page labels: only a /Nums leaf is checked")
        else:
            keys = [int(nums[i]) for i in range(0, len(nums), 2)]
            if not keys or keys[0] != 0:
                problems.append("page labels: the number tree has no range for page 0")
            if keys != sorted(set(keys)):
                problems.append(f"page labels: keys are not in ascending order: {keys}")
            for i in range(1, len(nums), 2):
                label = nums[i].get_object()
                if label.get("/S") not in (None, "/D", "/R", "/r", "/A", "/a"):
                    problems.append(f"page labels: unknown style {label.get('/S')}")
                if "/St" in label and int(label["/St"]) < 1:
                    problems.append(f"page labels: /St {label['/St']} is below 1")
            labels = list(reader.page_labels)

    if (layout := catalog.get("/PageLayout")) is not None and layout not in PAGE_LAYOUTS:
        problems.append(f"catalog: /PageLayout {layout} is not defined")
    if (mode := catalog.get("/PageMode")) is not None and mode not in PAGE_MODES:
        problems.append(f"catalog: /PageMode {mode} is not defined")
    if (action := catalog.get("/OpenAction")) is not None:
        action = action.get_object()
        target = action.get("/D") if isinstance(action, DictionaryObject) and action.get("/S") == "/GoTo" else action
        if target is None or (problem := destination_problem(target, pages, named)):
            problems.append(f"catalog: /OpenAction: {problem if target is not None else 'not a destination or GoTo action'}")
    if (preferences := catalog.get("/ViewerPreferences")) is not None:
        preferences = preferences.get_object()
        for key in VIEWER_FLAGS & set(preferences.keys()):
            if not isinstance(preferences[key], pypdf.generic.BooleanObject):
                problems.append(f"viewer preferences: {key} is not a boolean")
        if preferences.get("/Direction") not in (None, "/L2R", "/R2L"):
            problems.append(f"viewer preferences: /Direction {preferences.get('/Direction')} is not L2R or R2L")
    return problems, labels


def check_form(path):
    """If <name>.expected-fields.json sits next to <name>.pdf, the form must hold those values and show them.

    pypdf must read each field's value (/V: text, a list, or a button state like "/Yes"), and each button's
    widgets must show that state (/AS). The texts under "shown" must be what viewers show: each widget's appearance,
    flattened onto the page by qpdf and read by poppler, and as MuPDF draws the page (if mutool is there).
    Returns (problems, values checked, shown texts found by poppler, by MuPDF).
    """
    expected_file = path.with_name(path.stem + ".expected-fields.json")
    if not expected_file.exists():
        return [], 0, 0, 0
    expected = json.loads(expected_file.read_text(encoding="utf-8"))
    problems = []
    try:
        reader = pypdf.PdfReader(path, password=password(path))
        fields = reader.get_fields() or {}
        states = {}
        for page in reader.pages:
            for annotation in page.get("/Annots") or []:
                widget = annotation.get_object()
                if widget.get("/Subtype") != "/Widget" or "/AS" not in widget:
                    continue
                names, node = [], widget
                while node is not None:
                    if "/T" in node:
                        names.insert(0, str(node["/T"]))
                    node = node["/Parent"].get_object() if "/Parent" in node else None
                states.setdefault(".".join(names), []).append(str(widget["/AS"]))
    except Exception as error:  # noqa: BLE001 - check_pypdf reports unreadable files
        return [f"form: pypdf can't read the fields: {error}"], 0, 0, 0
    for name, value in expected["fields"].items():
        if name not in fields:
            problems.append(f"form: pypdf finds no field {name!r}")
            continue
        actual = fields[name].get("/V")
        actual = [str(v) for v in actual] if isinstance(actual, list) else None if actual is None else str(actual)
        if actual != value:
            problems.append(f"form: {name!r} is {actual!r} in pypdf, not {value!r}")
        if name in states and set(states[name]) - {"/Off"} != ({value} - {"/Off"}):
            problems.append(f"form: the widgets of {name!r} show {states[name]}, not {value!r}")
    bare = lambda text: re.sub(r"\s+", "", text)  # noqa: E731
    shown = [bare(text) for text in expected["shown"]]
    with tempfile.TemporaryDirectory() as folder:
        flat = Path(folder) / "flat.pdf"
        secret = password(path)
        options = [f"--password={secret}"] if secret is not None else []
        subprocess.run(["qpdf", *options, "--flatten-annotations=all", str(path), str(flat)], capture_output=True)
        by_poppler = bare(poppler_text(flat, layout=True)) if flat.exists() else ""
    try:
        options = ["-p", secret] if secret is not None else []
        by_mupdf = bare(subprocess.run(["mutool", "draw", "-q", "-F", "txt", *options, str(path)], capture_output=True, check=True).stdout.decode("utf-8"))
    except (OSError, subprocess.CalledProcessError):
        by_mupdf = None
    for text in shown:
        if text not in by_poppler:
            problems.append(f"form: poppler doesn't show {text!r} once the widgets are flattened")
        if by_mupdf is not None and text not in by_mupdf:
            problems.append(f"form: MuPDF doesn't show {text!r}")
    widgets = mupdf_widgets(path, secret)
    if widgets is not None:
        problems += [f"form: MuPDF finds no widget for {name!r} to fill in" for name in expected["fields"] if name not in widgets]
    found_mupdf = 0 if by_mupdf is None else sum(text in by_mupdf for text in shown)
    return problems, len(expected["fields"]), sum(text in by_poppler for text in shown), found_mupdf


# Lists the widgets MuPDF finds on every page, as a viewer that fills forms sees them: "name<TAB>type".
MUPDF_WIDGETS = """
var doc = new PDFDocument(scriptArgs[0]);
if (scriptArgs.length > 1) doc.authenticatePassword(scriptArgs[1]);
for (var p = 0; p < doc.countPages(); p++) {
    var widgets = doc.loadPage(p).getWidgets();
    for (var i = 0; i < widgets.length; i++) print(widgets[i].getName() + "\\t" + widgets[i].getFieldType());
}
"""


def mupdf_widgets(path, secret):
    """The names of the fields MuPDF finds widgets for, or None without mutool."""
    with tempfile.TemporaryDirectory() as folder:
        script = Path(folder) / "widgets.js"
        script.write_text(MUPDF_WIDGETS, encoding="utf-8")
        try:
            result = subprocess.run(["mutool", "run", str(script), str(path), *([secret] if secret is not None else [])],
                                    capture_output=True, check=True)
        except (OSError, subprocess.CalledProcessError):
            return None
    return {line.split("\t")[0] for line in result.stdout.decode("utf-8").splitlines() if "\t" in line}


def check_structure(path):
    """If <name>.expected-structure.txt sits next to <name>.pdf, poppler must read that structure tree.

    `pdfinfo -struct-text` prints the tree with each element's text; its element lines, without poppler's
    "(block)" and "(inline)" notes, must be the expected ones. Returns (problems, elements compared).
    """
    expected_file = path.with_name(path.stem + ".expected-structure.txt")
    if not expected_file.exists():
        return [], 0
    expected = [line.rstrip() for line in expected_file.read_text(encoding="utf-8").splitlines() if line.strip()]
    secret = password(path)
    options = ["-upw", secret] if secret is not None else []
    try:
        result = subprocess.run(["pdfinfo", "-struct-text", *options, str(path)], capture_output=True, check=True)
    except (OSError, subprocess.CalledProcessError) as error:
        return [f"structure: pdfinfo can't read it: {error}"], 0
    # Element lines only: not text ("..."), attributes ("/Scope /Column") or annotation references ("Object 41 0");
    # an element with attributes ends with ":".
    actual = [re.sub(r"(:| \((block|inline)\))$", "", line.rstrip()) for line in result.stdout.decode("utf-8").splitlines()
              if line.strip() and not line.strip().startswith(('"', "/")) and not re.fullmatch(r"Object \d+ \d+", line.strip())]
    if actual != expected:
        first = next((i for i, (a, e) in enumerate(zip(actual, expected)) if a != e), min(len(actual), len(expected)))
        return [f"structure: poppler reads {len(actual)} elements, {len(expected)} expected; first difference at {first + 1}: "
                f"{actual[first] if first < len(actual) else 'nothing'!r} for {expected[first] if first < len(expected) else 'nothing'!r}"], len(expected)
    return [], len(expected)


def check_signatures(path):
    """Every signature must check out in pdfsig and pyHanko; returns (problems, each signature's kind)."""
    try:
        reader = pypdf.PdfReader(path, password=password(path))
        fields = reader.get_fields() or {}
    except Exception:  # noqa: BLE001 - check_pypdf reports unreadable files
        return [], []
    signed = [name for name, field in fields.items() if field.get("/FT") == "/Sig" and field.get("/V") is not None]
    if not signed:
        return [], []
    problems = []
    try:
        result = subprocess.run(["pdfsig", str(path)], capture_output=True, encoding="utf-8", errors="replace")
        valid = result.stdout.count("Signature Validation: Signature is Valid.")
        if valid != len(signed):
            problems.append(f"signatures: pdfsig finds {valid} valid of {len(signed)}: "
                            + " | ".join(line.strip() for line in result.stdout.splitlines() if "Validation" in line)[:300])
        if "Total document signed" not in result.stdout:
            problems.append("signatures: pdfsig finds no signature covering the whole file")
    except OSError:
        pass
    pyhanko, levels = pyhanko_problems(path)
    return problems + pyhanko, levels or ["?"] * len(signed)


def pyhanko_problems(path):
    """pyHanko's verdict on each signature: intact, valid, trusted if a root is given, the newest covering the file;
    PAdES ones also as PAdES. Returns (problems, each signature's kind: "PKCS #7", "PAdES B-B" or "PAdES B-T")."""
    try:
        from pyhanko.keys import load_cert_from_pemder
        from pyhanko.pdf_utils.reader import PdfFileReader
        from pyhanko.sign.validation import validate_pdf_signature
        from pyhanko_certvalidator import ValidationContext
    except ImportError:
        return [], []
    trust = path.with_name(path.stem + ".trust.pem")
    roots = [load_cert_from_pemder(str(trust))] if trust.exists() else []
    problems, levels = [], []
    try:
        with open(path, "rb") as file:
            reader = PdfFileReader(file)
            signatures = reader.embedded_signatures
            for signature in signatures:
                status = validate_pdf_signature(signature, ValidationContext(trust_roots=roots))
                if not (status.intact and status.valid) or (roots and not status.trusted):
                    problems.append(f"signatures: pyHanko finds {signature.field_name!r} intact {status.intact}, "
                                    f"valid {status.valid}, trusted {status.trusted}")
                # A certification (DocMDP): the later updates must be ones its level allows (pyHanko's difference analysis).
                if getattr(status, "docmdp_ok", None) is False:
                    problems.append(f"signatures: pyHanko finds updates after {signature.field_name!r} that its certification "
                                    f"doesn't allow: {status.modification_level}")
                if signature.sig_object.get("/SubFilter") == "/ETSI.CAdES.detached":
                    level, pades = pades_problems(signature, roots)
                    levels.append(level)
                    problems += pades
                else:
                    levels.append("PKCS #7")
            if signatures and signatures[-1].coverage.name != "ENTIRE_FILE":
                problems.append(f"signatures: pyHanko finds the newest covers {signatures[-1].coverage.name}, not the whole file")
    except Exception as error:  # noqa: BLE001 - any failure is a finding
        problems.append(f"signatures: pyHanko can't check them: {type(error).__name__}: {error}")
    return problems, levels


def pades_problems(signature, roots):
    """A PAdES signature's baseline structure (ETSI EN 319 142-1, 6.3) and its AdES validation at its level."""
    import asyncio

    from pyhanko.sign.validation import ades
    from pyhanko.sign.validation.policy_decl import SignatureValidationSpec
    from pyhanko_certvalidator.context import CertValidationPolicySpec
    from pyhanko_certvalidator.policy_decl import CertRevTrustPolicy, RevocationCheckingPolicy, RevocationCheckingRule
    from pyhanko_certvalidator.registry import SimpleTrustManager

    name = signature.field_name
    signer_info = signature.signed_data["signer_infos"][0]
    signed = {attribute["type"].dotted for attribute in signer_info["signed_attrs"]}
    unsigned = {attribute["type"].dotted for attribute in (signer_info["unsigned_attrs"].native and signer_info["unsigned_attrs"] or [])}
    problems = []
    if "1.2.840.113549.1.9.16.2.47" not in signed:
        problems.append(f"signatures: PAdES {name!r} lacks the ESS signing-certificate-v2 attribute")
    if "1.2.840.113549.1.9.5" in signed:
        problems.append(f"signatures: PAdES {name!r} has a signing-time attribute, which PAdES leaves to /M")
    if "/M" not in signature.sig_object:
        problems.append(f"signatures: PAdES {name!r} has no /M")
    timestamped = "1.2.840.113549.1.9.16.2.14" in unsigned
    no_revocation = RevocationCheckingPolicy(ee_certificate_rule=RevocationCheckingRule.NO_CHECK,
                                             intermediate_ca_cert_rule=RevocationCheckingRule.NO_CHECK)
    spec = SignatureValidationSpec(cert_validation_policy=CertValidationPolicySpec(
        trust_manager=SimpleTrustManager.build(trust_roots=roots), revinfo_policy=CertRevTrustPolicy(no_revocation)))
    process = ades.ades_with_time_validation if timestamped else ades.ades_basic_validation
    result = asyncio.run(process(signature.signed_data, spec, raw_digest=signature.compute_digest()))
    if type(result.ades_subindic).__name__ != "AdESPassed":
        problems.append(f"signatures: PAdES {name!r} fails pyHanko's AdES validation: {result.ades_subindic.name}")
    return ("PAdES B-T" if timestamped else "PAdES B-B"), problems


FACTURX = "urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#"
LEVELS = {"MINIMUM": "urn:factur-x.eu:1p0:minimum", "BASIC WL": "urn:factur-x.eu:1p0:basicwl",
          "BASIC": "urn:cen.eu:en16931:2017#compliant#urn:factur-x.eu:1p0:basic", "EN 16931": "urn:cen.eu:en16931:2017",
          "EXTENDED": "urn:cen.eu:en16931:2017#conformant#urn:factur-x.eu:1p0:extended", "XRECHNUNG": None}


def check_einvoice(path):
    """A ZUGFeRD / Factur-X invoice (its XMP names the Factur-X namespace) as Factur-X 1.07's hybrid rules say
    (BR-HYBRID, docs/research/factur-x-zugferd.md), read with pypdf alone: the fx prefix and its extension schema, the
    four properties' values, an attachment by DocumentFileName with that /F and /UF, text/xml, /Params /ModDate, the
    relationship its profile allows, in the catalog's /AF, and XML whose guideline ID names the same profile.

    Returns (problems, the profile), the profile None when the file isn't an e-invoice.
    """
    try:
        reader = pypdf.PdfReader(path, password=password(path))
        root = reader.trailer["/Root"]
        xmp = root["/Metadata"].get_object().get_data().decode("utf-8") if "/Metadata" in root else ""
    except Exception as error:  # noqa: BLE001 - check_pypdf reports unreadable files
        return [f"e-invoice: can't read the file: {error}"], None
    if FACTURX not in xmp:
        return [], None
    problems = []

    def value(name):
        match = re.search(rf"<fx:{name}>([^<]*)</fx:{name}>", xmp) or re.search(rf'fx:{name}="([^"]*)"', xmp)
        return match.group(1) if match else None

    if not re.search(rf'xmlns:fx="{re.escape(FACTURX)}"', xmp):
        problems.append("e-invoice: the Factur-X namespace isn't bound to the fx prefix (BR-HYBRID-04)")
    schema = re.search(rf"<pdfaSchema:namespaceURI>{re.escape(FACTURX)}</pdfaSchema:namespaceURI>\s*<pdfaSchema:prefix>fx</pdfaSchema:prefix>", xmp)
    if not schema:
        problems.append("e-invoice: no PDF/A extension schema describes the fx properties (BR-HYBRID-03)")
    level, file_name, version = value("ConformanceLevel"), value("DocumentFileName"), value("Version")
    if value("DocumentType") != "INVOICE":
        problems.append(f"e-invoice: fx:DocumentType is {value('DocumentType')!r}, not INVOICE")
    if level not in LEVELS:
        problems.append(f"e-invoice: fx:ConformanceLevel {level!r} isn't a Factur-X profile")
    expected_name = "xrechnung.xml" if level == "XRECHNUNG" else "factur-x.xml"
    if file_name != expected_name:
        problems.append(f"e-invoice: fx:DocumentFileName is {file_name!r}, where {expected_name} was expected")
    if version != "1.0" and not (level == "XRECHNUNG" and version and re.fullmatch(r"\d+[.p]\d+", version)):
        problems.append(f"e-invoice: fx:Version is {version!r}, not 1.0")

    names = root.get("/Names", {}).get("/EmbeddedFiles", {})
    leaves = list(names.get("/Names", []))
    for kid in names.get("/Kids", []):
        leaves += list(kid.get_object().get("/Names", []))
    files = {str(leaves[i]): leaves[i + 1] for i in range(0, len(leaves) - 1, 2)}
    if file_name not in files:
        return problems + [f"e-invoice: no attachment named {file_name!r} in /EmbeddedFiles"], level
    reference = files[file_name]
    specification = reference.get_object()
    if specification.get("/F") != file_name or specification.get("/UF") != file_name:
        problems.append(f"e-invoice: the file specification's /F and /UF aren't {file_name!r}")
    stream = specification["/EF"].get("/UF", specification["/EF"].get("/F")).get_object()
    if stream.get("/Subtype") != "/text/xml":
        problems.append(f"e-invoice: the invoice's media type is {stream.get('/Subtype')!r}, not text/xml")
    if "/ModDate" not in stream.get("/Params", {}):
        problems.append("e-invoice: the invoice's /Params has no /ModDate")
    relationship = specification.get("/AFRelationship")
    allowed = ["/Data"] if level in ("MINIMUM", "BASIC WL") else ["/Alternative", "/Source", "/Data"]
    if relationship not in allowed:
        problems.append(f"e-invoice: the relationship is {relationship}, where {level} allows {', '.join(allowed)}")
    associated = [entry.get_object() for entry in root.get("/AF", [])]
    if not any(entry is specification or entry == specification for entry in associated):
        problems.append("e-invoice: the invoice isn't in the catalog's /AF")
    match = re.search(rb"<ram:ID>([^<]*)</ram:ID>", stream.get_data())
    guideline = match.group(1).decode().strip() if match else None
    if level in LEVELS and LEVELS[level] is not None and guideline != LEVELS[level]:
        problems.append(f"e-invoice: the XML's guideline ID is {guideline!r}, not {level}'s {LEVELS[level]}")
    if level == "XRECHNUNG" and not (guideline or "").startswith("urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_"):
        problems.append(f"e-invoice: the XML's guideline ID {guideline!r} isn't an XRechnung one")
    return problems, level


def find_pdfs(arguments):
    files = []
    for argument in arguments:
        path = Path(argument)
        files += sorted(path.rglob("*.pdf")) if path.is_dir() else [path]
    return files


def validate(files):
    failed = 0
    for path in files:
        pypdf_problems, summary = check_pypdf(path)
        font_problems, fonts = check_embedded_fonts(path)
        text_problems, lines, by_pypdf, by_poppler = check_expected_text(path)
        link_problems, links = check_links(path)
        outline_problems, bookmarks = check_outline(path)
        expected_outline_problems, titles = check_expected_outline(path)
        expected_link_problems, addresses = check_expected_links(path)
        xmp_problems, xmp_values = check_xmp(path)
        catalog_problems, labels = check_catalog(path)
        form_problems, form_values, shown_poppler, shown_mupdf = check_form(path)
        signature_problems, signature_levels = check_signatures(path)
        structure_problems, elements = check_structure(path)
        invoice_problems, profile = check_einvoice(path)
        barcode_problems, codes = check_barcodes(path)
        annotation_problems, annotations = check_annotations(path)
        likeness_problems, alike = check_renders_like(path)
        redaction_problems, redacted_lines, redacted_areas_count = check_redacted(path)
        problems = (check_qpdf(path) + pypdf_problems + font_problems + text_problems + link_problems + outline_problems
                    + expected_outline_problems + expected_link_problems
                    + xmp_problems + catalog_problems + form_problems + signature_problems + structure_problems + invoice_problems
                    + barcode_problems + annotation_problems + likeness_problems + redaction_problems)
        if fonts:
            summary += f", {fonts} embedded font(s) OK in fontTools and OTS"
        if links:
            summary += f", {links} link(s) lead somewhere"
        if labels:
            summary += f", page labels {', '.join(labels)}"
        if xmp_values:
            summary += f", XMP matches Info ({xmp_values} values)"
        if bookmarks:
            summary += f", {bookmarks} bookmark(s) in a well-linked outline"
        if titles:
            summary += f", the expected outline ({titles} titles)"
        if addresses:
            summary += f", {addresses} expected link target(s)"
        if lines:
            summary += f", {lines} expected text line(s) extracted (pypdf {by_pypdf}, poppler {by_poppler})"
        if elements:
            summary += f", {elements} structure elements read by poppler as tagged"
        if signature_levels:
            summary += f", {len(signature_levels)} signature(s) valid in pdfsig and pyHanko ({', '.join(signature_levels)})"
        if profile:
            summary += f", a Factur-X {profile} invoice as BR-HYBRID says"
        if codes and not barcode_problems:
            summary += f", {codes} barcode(s) decoded by zxing-cpp"
        if path.with_name(path.stem + ".expected-annotations.txt").exists() and not annotation_problems:
            summary += f", {annotations} annotation(s) read by pypdf and drawn by poppler"
        if alike and not likeness_problems:
            summary += f", {alike} page(s) rendering like the original"
        if redacted_lines and not redaction_problems:
            summary += (f", {redacted_lines} redacted line(s) extracted by no tool nor left in the decompressed file"
                        f", {redacted_areas_count} area(s) dark")
        if form_values:
            summary += f", {form_values} form value(s) read by pypdf, shown by poppler ({shown_poppler}) and MuPDF ({shown_mupdf})"
        if problems:
            failed += 1
            print(f"FAIL {path}")
            for problem in problems:
                print(f"     {problem}")
        else:
            print(f"OK   {path} ({summary})")
    return failed


def add(data, pattern, amount):
    """Adds amount to the number in the first match of pattern (bytes regex with one group)."""
    match = re.search(pattern, data)
    if not match:
        raise ValueError(f"self-test setup: {pattern!r} not found")
    number = str(int(match.group(1)) + amount).zfill(len(match.group(1))).encode()
    return data[: match.start(1)] + number + data[match.end(1):]


# A /Length that is only 1 too long is accepted by both tools: the extra byte is the newline
# before "endstream", which they skip. PdfAssert in the unit tests checks exact lengths instead.
CORRUPTIONS = {
    "wrong xref offset": lambda data: add(data, rb"\n(\d{10}) 00000 n\r\n", 1),
    "stream length past endstream": lambda data: add(data, rb"/Length (\d+)", 20),
    "wrong startxref": lambda data: add(data, rb"startxref\n(\d+)\n%%EOF", 1),
    "truncated file": lambda data: data[: len(data) // 2],
}


def self_test(files):
    """Proves the checks bite: every corrupted copy of a valid file must be rejected."""
    # The corruptions aim at a cross-reference table, so the file must have one, not a cross-reference stream; and
    # only one revision, as readers skip a corrupted table or startxref of an earlier one.
    source = next((f for f in files if re.search(rb"\n\d{10} 00000 n\r\n", data := f.read_bytes()) and data.count(b"%%EOF") == 1), None)
    if source is None:
        print("FAIL self-test needs a file with a cross-reference table")
        return 1
    if validate([source]):
        print(f"FAIL self-test needs a valid file, and {source} is not")
        return 1
    missed = 0
    with tempfile.TemporaryDirectory() as folder:
        for name, corrupt in CORRUPTIONS.items():
            path = Path(folder) / (name.replace(" ", "-") + ".pdf")
            path.write_bytes(corrupt(source.read_bytes()))
            problems = check_qpdf(path) + check_pypdf(path)[0]
            print(f"{'OK  ' if problems else 'FAIL'} {name}: {'rejected' if problems else 'NOT rejected'}")
            missed += not problems
        # A signed file with one signed byte changed: the signature checks must notice.
        signed = next((f for f in files if check_signatures(f)[1]), None)
        if signed is not None:
            data = bytearray(signed.read_bytes())
            data[data.index(b"\n%") + 2] ^= 0x01  # in the binary comment on line 2: still a readable file, a changed signed byte
            path = Path(folder) / signed.name
            path.write_bytes(bytes(data))
            trust = signed.with_name(signed.stem + ".trust.pem")
            if trust.exists():
                (Path(folder) / trust.name).write_bytes(trust.read_bytes())
            problems = check_signatures(path)[0]
            print(f"{'OK  ' if problems else 'FAIL'} a changed signed byte: {'rejected' if problems else 'NOT rejected'}")
            missed += not problems
        # A barcode the page doesn't hold: the decoding check must miss it.
        coded = next((f for f in files if f.with_name(f.stem + ".expected-barcodes.txt").exists()), None)
        if coded is not None:
            path = Path(folder) / coded.name
            path.write_bytes(coded.read_bytes())
            expected = coded.with_name(coded.stem + ".expected-barcodes.txt").read_text(encoding="utf-8")
            path.with_name(path.stem + ".expected-barcodes.txt").write_text(expected + "NOT ON THE PAGE 0042\n", encoding="utf-8")
            problems = check_barcodes(path)[0]
            print(f"{'OK  ' if problems else 'FAIL'} a barcode that isn't there: {'missed' if problems else 'NOT missed'}")
            missed += not problems
        # Text a redacted file still shows, and an area with text showing in it: the redaction check must notice.
        redacted = next((f for f in files if f.with_name(f.stem + ".redacted-text.txt").exists()), None)
        if redacted is not None:
            path = Path(folder) / redacted.name
            path.write_bytes(redacted.read_bytes())
            kept = collapse(" ".join(pypdf.PdfReader(redacted).pages[0].extract_text().split()[:2]))
            path.with_name(path.stem + ".redacted-text.txt").write_text(kept + "\n", encoding="utf-8")
            reader = pypdf.PdfReader(redacted)
            box = reader.pages[0].mediabox
            path.with_name(path.stem + ".redacted-areas.txt").write_text(
                f"1 {float(box.left)} {float(box.bottom)} {float(box.right)} {float(box.top)}\n", encoding="utf-8")
            problems = check_redacted(path)[0]
            caught = any("extracts" in p for p in problems) and any("light pixel" in p for p in problems)
            print(f"{'OK  ' if caught else 'FAIL'} redacted text that is still there: {'caught' if caught else 'NOT caught'}")
            missed += not caught
        # A link to another file, copied without that file: the link check must notice.
        linking = next((f for f in files if b"/GoToR" in f.read_bytes()), None)
        if linking is not None:
            path = Path(folder) / linking.name
            path.write_bytes(linking.read_bytes())
            problems = [p for p in check_links(path)[0] + check_outline(path)[0] if "GoToR" in p]
            print(f"{'OK  ' if problems else 'FAIL'} a link to a file that isn't there: {'rejected' if problems else 'NOT rejected'}")
            missed += not problems
        # An annotation without its appearance: the annotation check must notice.
        annotated = next((f for f in files if f.with_name(f.stem + ".expected-annotations.txt").exists()
                          and f.with_name(f.stem + ".expected-annotations.txt").read_text(encoding="utf-8").strip()), None)
        if annotated is not None:
            writer = pypdf.PdfWriter(clone_from=annotated)
            for entry in writer.pages[0].get("/Annots") or []:
                annotation = entry.get_object()
                if str(annotation.get("/Subtype")) not in ("/Popup", "/Link") and "/AP" in annotation:
                    del annotation["/AP"]
                    break
            path = Path(folder) / annotated.name
            with open(path, "wb") as stream:
                writer.write(stream)
            path.with_name(path.stem + ".expected-annotations.txt").write_text(
                annotated.with_name(annotated.stem + ".expected-annotations.txt").read_text(encoding="utf-8"), encoding="utf-8")
            problems = check_annotations(path)[0]
            print(f"{'OK  ' if problems else 'FAIL'} an annotation without its appearance: {'rejected' if problems else 'NOT rejected'}")
            missed += not problems
    return missed


def main(arguments):
    self_test_mode = "--self-test" in arguments
    files = find_pdfs([a for a in arguments if a != "--self-test"])
    if not files:
        print("FAIL no PDF files found")
        return 1
    if self_test_mode:
        return 1 if self_test(files) else 0
    failed = validate(files)
    print(f"{len(files) - failed} of {len(files)} file(s) passed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
