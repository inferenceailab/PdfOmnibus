"""Encrypted copies of the producer fixtures, one per kind of encryption, for the decryption tests:
tests/PdfOmnibus.Tests/Fixtures/encrypted. qpdf encrypts them, then says what is in each once decrypted:

    <name>.json   passwords; qpdf --show-encryption; every object as qpdf reads it with the user password
                  (--json=2: strings decrypted); the SHA-256 of every stream it can decode; the page count

Run from the repository root, where qpdf 11 or later is installed:
    python tools/fixtures/make_encrypted_fixtures.py
"""
import hashlib
import json
import re
import subprocess
from pathlib import Path

FIXTURES = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures"
OUT = FIXTURES / "encrypted"

# name: (source, user password, owner password, qpdf options). RC4 and revision 5 count as weak in qpdf.
WEAK = ["--allow-weak-crypto"]
VARIANTS = {
    "r2-rc4-40.pdf": ("chromium.pdf", "user", "owner", WEAK + ["--encrypt", "user", "owner", "40", "--"]),
    "r3-rc4-128.pdf": ("chromium.pdf", "user", "owner", WEAK + ["--encrypt", "user", "owner", "128", "--use-aes=n", "--"]),
    "r4-rc4-128.pdf": ("chromium.pdf", "user", "owner", WEAK + ["--encrypt", "user", "owner", "128", "--use-aes=n", "--force-V4", "--"]),
    "r4-aes-128.pdf": ("chromium.pdf", "user", "owner", ["--encrypt", "user", "owner", "128", "--use-aes=y", "--"]),
    "r4-aes-128-clear-metadata.pdf": ("word.pdf", "user", "owner", ["--encrypt", "user", "owner", "128", "--use-aes=y", "--cleartext-metadata", "--"]),
    "r5-aes-256.pdf": ("chromium.pdf", "user", "owner", WEAK + ["--encrypt", "user", "owner", "256", "--force-R5", "--"]),
    "r6-aes-256.pdf": ("chromium.pdf", "user", "owner", ["--encrypt", "user", "owner", "256", "--"]),
    "r6-aes-256-object-streams.pdf": ("word.pdf", "user", "owner", ["--object-streams=generate", "--encrypt", "user", "owner", "256", "--"]),
    "r6-unicode-password.pdf": ("chromium.pdf", "Grüße", "owner", ["--encrypt", "Grüße", "owner", "256", "--"]),
    # Opens without a password, but forbids printing and copying.
    "r3-empty-user-password.pdf": ("chromium.pdf", "", "owner", WEAK + ["--encrypt", "", "owner", "128", "--use-aes=n", "--print=none", "--extract=n", "--"]),
}


def qpdf(*arguments):
    return subprocess.run(["qpdf", "--warning-exit-0", *arguments], capture_output=True, check=True).stdout


OUT.mkdir(parents=True, exist_ok=True)
for name, (source, user, owner, options) in VARIANTS.items():
    path = OUT / name
    subprocess.run(["qpdf", "--static-id", *options, str(FIXTURES / "producers" / source), str(path)], check=True, capture_output=True)
    password = f"--password={user}"
    encryption = qpdf(f"--password={owner}", "--show-encryption", str(path)).decode().splitlines()
    objects = json.loads(qpdf(password, "--json=2", "--json-key=qpdf", str(path)))["qpdf"][1]
    streams = {}
    for key, value in objects.items():
        if key.startswith("obj:") and "stream" in value:
            number, generation = key[4:].split()[:2]
            decoded = subprocess.run(["qpdf", password, f"--show-object={number},{generation}", "--filtered-stream-data",
                                      "--decode-level=specialized", str(path)], capture_output=True)
            if decoded.returncode == 0 and not decoded.stderr:
                streams[number] = hashlib.sha256(decoded.stdout).hexdigest()
    p = int(re.search(r"P = (-?\d+)", "\n".join(encryption)).group(1))
    expected = {"from": f"producers/{source}", "user": user, "owner": owner, "P": p, "encryption": encryption,
                "pages": int(qpdf(password, "--show-npages", str(path))), "streams": streams, "objects": objects}
    (OUT / f"{path.stem}.json").write_text(json.dumps(expected, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
    print(f"{name}: {path.stat().st_size} bytes, {expected['pages']} pages, {len(streams)} streams, "
          + "; ".join(line.strip() for line in encryption if re.match(r"\s*(R|V|P|stream encryption method|string encryption method) ", line)))
