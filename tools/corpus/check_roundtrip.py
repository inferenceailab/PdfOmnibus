"""Has pypdf and qpdf read the corpus files PdfOmnibus opened and saved again (CorpusCheck --roundtrip <folder>).

Each saved file, and each incremental update of an original (<name>.incremental.pdf), must open in pypdf (not
strict: the content inside is still the original's, damage included) and in qpdf, both with the page count
PdfOmnibus recorded in corpus.json. Where CorpusCheck filled in a form (<name>.fields.json), pypdf must read the
values it set, in both. Run where qpdf is installed:
    pip install pypdf==7.2.0
    python tools/corpus/check_roundtrip.py <folder>
"""
import json
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

PYPDF = "import sys; from pypdf import PdfReader; print(len(PdfReader(sys.argv[1], strict=False).pages))"

# Each field's /V as text, a list, or a state name with its slash: what fields.json holds.
FIELDS = """
import json, sys
from pypdf import PdfReader
fields = PdfReader(sys.argv[1], strict=False).get_fields() or {}
value = lambda v: [str(x) for x in v] if isinstance(v, list) else None if v is None else str(v)
print(json.dumps({name: value(field.get("/V")) for name, field in fields.items()}))
"""


def form_problems(saved, expected):
    """The fields whose value pypdf reads differently from the one CorpusCheck set."""
    try:
        result = subprocess.run([sys.executable, "-c", FIELDS, str(saved)], capture_output=True, encoding="utf-8", timeout=30)
        actual = json.loads(result.stdout)
    except (subprocess.TimeoutExpired, ValueError):
        return [f"pypdf ({saved.name}): can't read the form"]
    return [f"pypdf ({saved.name}): field {name!r} is {actual.get(name)!r}, not {value!r}"
            for name, value in expected.items() if actual.get(name) != value][:3]


def pages(command):
    """A page count, or the last line of the error. Each file gets 30 seconds."""
    try:
        result = subprocess.run(command, capture_output=True, encoding="utf-8", errors="replace", timeout=30)
    except subprocess.TimeoutExpired:
        return None, "timed out"
    if result.returncode in (0, 3):  # qpdf: 3 is success with warnings
        try:
            out = result.stdout.strip()
            return (len(json.loads(out)["pages"]) if out.startswith("{") else int(out.splitlines()[-1])), None
        except (ValueError, IndexError, KeyError):
            pass
    return None, ((result.stderr or result.stdout).strip().splitlines() or ["no output"])[-1][:200]


def check(entry, folder):
    path = folder / entry["name"]
    if not path.exists():
        return entry["name"], ["not saved"]
    expected = entry["pdfomnibus"]["pages"]
    problems = []
    # The file saved in full, and the incremental update of the original, when the file could take one.
    incremental = folder / (entry["name"] + ".incremental.pdf")
    for saved in [path] + ([incremental] if incremental.exists() else []):
        password = ([f"--password={entry['password']}"] if "password" in entry and saved == incremental else [])
        for tool, command in (("pypdf", [sys.executable, "-c", PYPDF, str(saved)]),
                              ("qpdf", ["qpdf", "--warning-exit-0", *password, "--json=2", "--json-key=pages", str(saved)])):
            # An incremental update keeps the original's bytes, flaws included: a tool that couldn't read the
            # original won't read the update either.
            if saved == incremental and entry[tool] is None:
                continue
            count, error = pages(command)
            if count != expected:
                problems.append(f"{tool} ({saved.name}): {error or f'{count} pages'}, PdfOmnibus {expected}")
        fields = folder / (entry["name"] + ".fields.json")
        if fields.exists():
            problems += form_problems(saved, json.loads(fields.read_text(encoding="utf-8")))
    return entry["name"], problems


folder = Path(sys.argv[1])
corpus = json.loads((Path(__file__).resolve().parent / "corpus.json").read_text(encoding="utf-8"))
opened = [e for e in corpus["files"] if "pages" in e.get("pdfomnibus", {})]
with ThreadPoolExecutor(8) as pool:
    results = list(pool.map(lambda e: check(e, folder), opened))
failed = [(name, problems) for name, problems in results if problems]
for name, problems in failed:
    print(f"FAIL {name}: {'; '.join(problems)}")
updates = sum(1 for e in opened if (folder / (e["name"] + ".incremental.pdf")).exists())
forms = sum(1 for e in opened if (folder / (e["name"] + ".fields.json")).exists())
print(f"{len(opened) - len(failed)} of {len(opened)} files, saved in full and ({updates} of them) as incremental updates, "
      f"read by pypdf and qpdf with PdfOmnibus's page count; pypdf reads the values filled into {forms} forms.")
sys.exit(1 if failed else 0)
