"""Compares the samples PdfOmnibus decoded the corpus's JPEG images to with Pillow's (libjpeg's).

    dotnet run --project tools/corpus/CorpusCheck --configuration Release -- corpus tools/corpus/corpus.json --jpeg <folder>
    python tools/corpus/compare_jpeg.py <folder>

For each <name>.jpg CorpusCheck kept, <name>.raw holds PdfOmnibus's samples as DCTDecode gives them (ISO 32000-1, 7.4.8);
Pillow's are compared with them, CMYK turned round as Pillow reads Adobe's (inverted). Prints the worst and mean
difference of each image, and exits 1 when an image's worst is more than 3 levels (libjpeg's inverse DCT is an
integer approximation, within a level of the exact one, which YCbCr to RGB stretches up to 1.772 times), or when
<name>.rewritten, the file PdfOmnibus wrote again from the coefficients, doesn't decode to exactly Pillow's samples.
"""
import sys
from pathlib import Path

from PIL import Image

folder = Path(sys.argv[1])
failed = 0
for path in sorted(folder.glob("*.jpg")):
    raw = path.with_suffix(".raw")
    if not raw.exists():
        continue
    image = Image.open(path)
    expected = image.tobytes()
    if image.mode == "CMYK":
        expected = bytes(255 - b for b in expected)
    ours = raw.read_bytes()
    if len(ours) != len(expected):
        print(f"{path.stem}: {len(ours)} samples, Pillow {len(expected)} ({image.mode} {image.size})")
        failed += 1
        continue
    rewritten = path.with_suffix(".rewritten")
    if rewritten.exists() and Image.open(rewritten).tobytes() != image.tobytes():
        print(f"{path.stem}: written again, it decodes to other samples")
        failed += 1
    differences = [abs(a - b) for a, b in zip(ours, expected)]
    worst, mean = max(differences, default=0), sum(differences) / max(1, len(differences))
    failed += worst > 3
    print(f"{path.stem}: {image.mode} {image.size[0]}x{image.size[1]}, worst {worst}, mean {mean:.3f}{'  <-- beyond 3' if worst > 3 else ''}")
print(f"{failed} image(s) beyond the tolerance")
sys.exit(1 if failed else 0)
