"""Picks the parser test corpus from pdf.js's test files and records what pypdf and qpdf read from each.

The files themselves are never committed (their licenses vary); CI downloads them by name from the pinned
pdf.js release and checks each against the SHA-256 recorded here. Run where qpdf is installed:
    pip install "pypdf[crypto]==7.2.0"
    python tools/corpus/make_corpus.py <download folder>

Writes tools/corpus/corpus.json: every PDF of at most 100 KB in pdf.js's test/pdfs at the release below,
with its SHA-256, its password when pdf.js's test manifest gives one, and the page count pypdf (not strict)
and qpdf find, or their error. Many of these files are deliberately broken: they are regression tests for
bugs pdf.js fixed. CorpusCheck adds what PdfOmnibus finds ("pdfomnibus") with --update.
"""
import hashlib
import json
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

TAG = "v6.5.438"
MAX_SIZE = 100_000
OUT = Path(__file__).resolve().parent / "corpus.json"
RAW = f"https://raw.githubusercontent.com/mozilla/pdf.js/{TAG}/test/"


def get(url):
    """The body, retrying a few times: GitHub sometimes answers 5xx under load."""
    request = urllib.request.Request(url, headers={"User-Agent": "pdfomnibus-corpus", "Accept": "application/vnd.github+json"})
    for attempt in range(4):
        try:
            with urllib.request.urlopen(request, timeout=60) as response:
                return response.read()
        except urllib.error.HTTPError as e:
            if e.code < 500 or attempt == 3:
                raise
        except urllib.error.URLError:
            if attempt == 3:
                raise
        time.sleep(2 ** attempt)


def files():
    test = json.loads(get(f"https://api.github.com/repos/mozilla/pdf.js/contents/test?ref={TAG}"))
    tree = json.loads(get(f"https://api.github.com/repos/mozilla/pdf.js/git/trees/{next(e['sha'] for e in test if e['name'] == 'pdfs')}"))
    return sorted(e["path"] for e in tree["tree"] if e["type"] == "blob" and e["path"].lower().endswith(".pdf") and e["size"] <= MAX_SIZE)


def passwords():
    """The passwords pdf.js's test manifest gives its encrypted test files."""
    manifest = json.loads(get(RAW + "test_manifest.json"))
    return {e["file"].rsplit("/", 1)[-1]: e["password"] for e in manifest if e.get("password")}


PYPDF = """
import sys
from pypdf import PdfReader
reader = PdfReader(sys.argv[1], strict=False)
if reader.is_encrypted and len(sys.argv) > 2:
    reader.decrypt(sys.argv[2])
print(len(reader.pages))
"""


def count(command):
    """A page count, or the last line of the error. Each file gets 30 seconds."""
    try:
        result = subprocess.run(command, capture_output=True, encoding="utf-8", errors="replace", timeout=30)
    except subprocess.TimeoutExpired:
        return None, "timed out"
    if result.returncode == 0:
        try:
            return int(result.stdout.strip().splitlines()[-1]), None
        except (ValueError, IndexError):
            pass
    return None, ((result.stderr or result.stdout).strip().splitlines() or ["no output"])[-1][:200]


def qpdf_pages(path, password):
    command = ["qpdf", "--warning-exit-0", *([f"--password={password}"] if password else []), "--json=2", "--json-key=pages", str(path)]
    try:
        result = subprocess.run(command, capture_output=True, encoding="utf-8", errors="replace", timeout=30)
    except subprocess.TimeoutExpired:
        return None, "timed out"
    if result.returncode == 0:
        return len(json.loads(result.stdout)["pages"]), None
    return None, ((result.stderr or "").strip().splitlines() or ["no output"])[-1][:200]


def record(name, folder, password):
    path = folder / name
    if not path.exists():
        path.write_bytes(get(RAW + "pdfs/" + urllib.parse.quote(name)))
    pypdf, pypdf_error = count([sys.executable, "-c", PYPDF, str(path), *([password] if password else [])])
    qpdf, qpdf_error = qpdf_pages(path, password)
    entry = {"name": name, "sha256": hashlib.sha256(path.read_bytes()).hexdigest()}
    if password:
        entry["password"] = password
    entry |= {"pypdf": pypdf, "qpdf": qpdf}
    if pypdf_error:
        entry["pypdfError"] = pypdf_error
    if qpdf_error:
        entry["qpdfError"] = qpdf_error
    return entry


folder = Path(sys.argv[1])
folder.mkdir(parents=True, exist_ok=True)
names = files()
known = passwords()
with ThreadPoolExecutor(8) as pool:
    entries = list(pool.map(lambda name: record(name, folder, known.get(name)), names))
corpus = {"source": f"https://github.com/mozilla/pdf.js/tree/{TAG}/test/pdfs", "tag": TAG, "files": entries}
OUT.write_text(json.dumps(corpus, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
both = sum(1 for e in entries if e["pypdf"] is not None and e["pypdf"] == e["qpdf"])
print(f"{len(entries)} files, {len(known.keys() & set(names))} with a password; pypdf reads "
      f"{sum(e['pypdf'] is not None for e in entries)}, qpdf {sum(e['qpdf'] is not None for e in entries)}, agreeing on {both}")
