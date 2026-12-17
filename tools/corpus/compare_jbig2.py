"""Compares the JBIG2 images PdfOmnibus decoded from the corpus with what pdfium decodes from them.

    dotnet run --project tools/corpus/CorpusCheck -- corpus tools/corpus/corpus.json --jbig2 output/jbig2
    pip install pypdfium2
    python tools/corpus/compare_jbig2.py output/jbig2

CorpusCheck --jbig2 keeps each image's data (<name>.jb2), its /JBIG2Globals (.globals.jb2), its /Width and /Height
(.json) and the samples PdfOmnibus decoded (.raw, 1 white). Each is put in a one-image PDF (the same way
tools/fixtures/make_jbig2_fixtures.py does), which pdfium (through pypdfium2) decodes: its image object's bitmap, not a
rendering. Images PdfOmnibus didn't decode are listed. A stream that starts with a JBIG2 file header, which PDF leaves
out, pdfium shows blank and PdfOmnibus reads past: it's listed apart.

With PyMuPDF installed, jbig2dec (MuPDF's decoder) decodes each image too (docs/research/jbig2-redaction.md, section
9.5): where it shows another picture than pdfium, PdfOmnibus must have found something viewers read differently (the
Differences CorpusCheck writes), so that redaction removes the image whole rather than change some viewer's picture;
where they agree and PdfOmnibus still found something, the image is listed as refused needlessly.

Exit code 1 when a decoded image differs from pdfium's, or viewers differ on one PdfOmnibus found nothing in.
"""
import json
import sys
from pathlib import Path

import pypdfium2 as pdfium
import pypdfium2.raw as raw

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "fixtures"))
from make_jbig2_fixtures import pdf  # noqa: E402


def pdfium_pixels(document_bytes):
    """The image's pixels as pdfium decodes them: True where black; None if it doesn't."""
    try:
        page = pdfium.PdfDocument(document_bytes)[0]
        image = next(obj for obj in page.get_objects() if obj.type == raw.FPDF_PAGEOBJ_IMAGE)
        bitmap = image.get_bitmap(render=False).to_pil().convert("L")
    except Exception:  # noqa: BLE001 - pdfium failing is a finding
        return None
    return bitmap.width, bitmap.height, bytes(bitmap.tobytes())


FILE_HEADER = bytes([0x97, 0x4A, 0x42, 0x32, 0x0D, 0x0A, 0x1A, 0x0A])


def jbig2dec_pixels(document_bytes):
    """The image's pixels as jbig2dec (through PyMuPDF) decodes them; None without PyMuPDF or when it fails."""
    try:
        import pymupdf
    except ImportError:
        return None
    try:
        pymupdf.TOOLS.mupdf_display_errors(False)
        document = pymupdf.open(stream=document_bytes, filetype="pdf")
        pixmap = pymupdf.Pixmap(document, document[0].get_images(full=True)[0][0])
        if pixmap.n != 1 or pixmap.alpha:
            pixmap = pymupdf.Pixmap(pymupdf.csGRAY, pixmap)
        rows = [pixmap.samples[y * pixmap.stride:y * pixmap.stride + pixmap.width] for y in range(pixmap.height)]
        return pixmap.width, pixmap.height, b"".join(rows)
    except Exception:  # noqa: BLE001 - jbig2dec failing is a finding
        return "fails"


def main(folder):
    same, different, skipped, headers = 0, [], [], []
    unrefused, needless, refused = [], [], 0
    for meta in sorted(Path(folder).glob("*.json")):
        name = meta.stem
        size = json.loads(meta.read_text(encoding="utf-8"))
        width, height = size["Width"], size["Height"]
        ours = meta.with_suffix(".raw")
        if not ours.exists():
            skipped.append(name)
            continue
        globals_file = Path(folder) / f"{name}.globals.jb2"
        data = (Path(folder) / f"{name}.jb2").read_bytes()
        if data.startswith(FILE_HEADER):
            headers.append(name)
            continue
        document = pdf(data, globals_file.read_bytes() if globals_file.exists() else None, width, height)
        theirs = pdfium_pixels(document)
        others = jbig2dec_pixels(document)
        if others is not None:
            agree = theirs is not None and others != "fails" and others[:2] == theirs[:2] and all(
                (a >= 128) == (b >= 128) for a, b in zip(others[2], theirs[2]))
            flagged = bool(size.get("Differences"))
            refused += flagged
            if not agree and not flagged:
                unrefused.append(name)
            elif agree and flagged:
                needless.append(f"{name} ({'; '.join(size['Differences'])})")
        if theirs is None:
            different.append(f"{name}: pdfium can't decode it")
            continue
        w, h, gray = theirs
        samples, stride = ours.read_bytes(), (width + 7) // 8
        rows = len(samples) // stride
        if (w, h) != (width, rows):
            different.append(f"{name}: pdfium gives {w} by {h} pixels, PdfOmnibus {width} by {rows}")
            continue
        wrong = sum(1 for y in range(h) if any(
            (gray[y * w + x] >= 128) != bool((samples[y * stride + x // 8] >> (7 - x % 8)) & 1) for x in range(w)))
        if wrong:
            different.append(f"{name}: {wrong} of {h} rows differ from pdfium's")
        else:
            same += 1
    for line in different:
        print(line)
    for name in unrefused:
        print(f"{name}: jbig2dec and pdfium show it differently, and PdfOmnibus found nothing to refuse it for")
    if needless:
        print(f"Refused though jbig2dec and pdfium agree: {', '.join(needless)}")
    print(f"{refused} images PdfOmnibus found viewers read differently; {len(unrefused)} where they do and PdfOmnibus found nothing")
    print(f"{same + len(different)} compared with pdfium, {same} the same; {len(skipped)} not decoded by PdfOmnibus; "
          f"{len(headers)} starting with a file header, which pdfium shows blank: {', '.join(headers) or '-'}")
    return 1 if different or unrefused else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
