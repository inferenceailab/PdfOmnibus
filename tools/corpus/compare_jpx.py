"""Compares the JPEG 2000 images PdfOmnibus decoded from the corpus with what OpenJPEG decodes.

Run CorpusCheck with --jpx <folder> first, then, in the container tools/fixtures/jpx.Dockerfile builds (OpenJPEG's
library through glymur, numpy):
    docker run --rm -v "$PWD:/work" pdfomnibus-jpx-ref:test python tools/corpus/compare_jpx.py <folder>

For each image (<name>.jpx, .json, .raw) it takes the codestream out of the data (from a JP2 file's first contiguous
codestream box, or the data itself), has OpenJPEG decode it to each component's samples (the codestream alone, so
neither a palette nor a colour space changes them; the library, as viewers call it, rather than opj_decompress, which
takes three components with smaller second and third ones for YCbCr and turns them into RGB, and which crashes on
pdf.js's bug_jpx.pdf), and compares each component's samples with PdfOmnibus's. Prints one line for each image and a
summary; fails when any decoded image differs.
"""
import json
import struct
import subprocess
import sys
import tempfile
from pathlib import Path

import glymur
import numpy as np


def codestream(data):
    if data[:2] == b"\xff\x4f":
        return data
    at = 0
    while at + 8 <= len(data):
        length, kind = struct.unpack(">I4s", data[at:at + 8])
        start = at + 8
        if length == 1:
            length = struct.unpack(">Q", data[at + 8:at + 16])[0]
            start = at + 16
        elif length == 0:
            length = len(data) - at
        if kind == b"jp2c":
            return data[start:at + length]
        at += length
    raise ValueError("no codestream")


def main(folder):
    folder = Path(folder)
    same = differ = failed = skipped = 0
    with tempfile.TemporaryDirectory() as temp:
        temp = Path(temp)
        for info_path in sorted(folder.glob("*.json")):
            name = info_path.stem
            info = json.loads(info_path.read_text())
            if not info["Decoded"]:
                skipped += 1
                print(f"SKIPPED  {name}: PdfOmnibus didn't decode it")
                continue
            stream = temp / f"{name}.j2k"
            stream.write_bytes(codestream((folder / f"{name}.jpx").read_bytes()))
            # Each decode in a process of its own: OpenJPEG 2.5.3 corrupts its heap on bug_jpx.pdf's image.
            result = subprocess.run([sys.executable, __file__, "--decode", str(stream), str(temp / f"{name}.npz")],
                                    capture_output=True, text=True)
            if result.returncode != 0:
                failed += 1
                print(f"OPENJPEG {name}: {(result.stderr.strip().splitlines() or ['crashed'])[-1]}")
                continue
            saved = np.load(temp / f"{name}.npz")
            bands = [saved[f"c{c}"] for c in range(len(saved.files))]
            raw = np.frombuffer((folder / f"{name}.raw").read_bytes(), "<i4")
            at, problems = 0, []
            for c, component in enumerate(info["Components"]):
                size = component["Width"] * component["Height"]
                mine = raw[at:at + size].reshape(component["Height"], component["Width"])
                at += size
                theirs = np.asarray(bands[c]).astype(np.int64)
                if theirs.shape != mine.shape:
                    problems.append(f"component {c} is {mine.shape} here, {theirs.shape} in OpenJPEG")
                elif not np.array_equal(theirs, mine):
                    problems.append(f"component {c}: {int((theirs != mine).sum())} samples differ, by up to {int(np.abs(theirs - mine).max())}")
            if problems:
                differ += 1
                print(f"DIFFER   {name}: {'; '.join(problems)}")
            else:
                same += 1
                print(f"SAME     {name}")
    print(f"{same} the same as OpenJPEG, {differ} different, {failed} OpenJPEG didn't decode, {skipped} PdfOmnibus didn't decode.")
    return 1 if differ else 0


def decode(stream, out):
    bands = glymur.Jp2k(stream).read_bands()
    if isinstance(bands, np.ndarray):  # components of one size come as one array, the last axis theirs
        bands = [bands] if bands.ndim == 2 else [bands[:, :, c] for c in range(bands.shape[2])]
    np.savez(out, **{f"c{c}": np.asarray(band) for c, band in enumerate(bands)})


if __name__ == "__main__":
    if sys.argv[1] == "--decode":
        decode(sys.argv[2], sys.argv[3])
    else:
        sys.exit(main(sys.argv[1]))
