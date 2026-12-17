"""Creates the GitHub release for a version tag, with that version's section of CHANGELOG.md as its notes and the
packages and their symbols attached. Runs in the tag's workflow, with the job's token:

    python tools/package/create_release.py v1.0.0 packages

Run again for the same tag, it updates the release and replaces its files.
"""
import json
import os
import re
import sys
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path


def notes(changelog: str, version: str) -> str:
    """The changelog's section for the version, without its heading."""
    match = re.search(rf"^## \[{re.escape(version)}\][^\n]*\n(.*?)(?=^## \[|^\[[^\]]+\]: )", changelog, re.MULTILINE | re.DOTALL)
    if match is None:
        sys.exit(f"CHANGELOG.md has no section for {version}")
    return match.group(1).strip()


def call(method: str, url: str, body: bytes | None = None, content_type: str = "application/json"):
    request = urllib.request.Request(url, data=body, method=method, headers={
        "Authorization": f"Bearer {os.environ['GITHUB_TOKEN']}",
        "Accept": "application/vnd.github+json",
        "X-GitHub-Api-Version": "2022-11-28",
        "Content-Type": content_type,
    })
    with urllib.request.urlopen(request, timeout=120) as response:
        text = response.read()
        return json.loads(text) if text else None


def main(tag: str, packages: Path) -> None:
    version = tag.removeprefix("v")
    changelog = (Path(__file__).resolve().parents[2] / "CHANGELOG.md").read_text(encoding="utf-8")
    api = f"{os.environ.get('GITHUB_API_URL', 'https://api.github.com')}/repos/{os.environ['GITHUB_REPOSITORY']}"
    release = {
        "name": f"PdfOmnibus {version}",
        "tag_name": tag,
        "body": notes(changelog, version)
        + f"\n\nInstall: `dotnet add package PdfOmnibus --version {version}`",
    }
    try:
        created = call("GET", f"{api}/releases/tags/{tag}")
        created = call("PATCH", f"{api}/releases/{created['id']}", json.dumps(release).encode())
    except urllib.error.HTTPError as error:
        if error.code != 404:
            raise
        created = call("POST", f"{api}/releases", json.dumps(release).encode())
    existing = {asset["name"]: asset["id"] for asset in created["assets"]}
    upload = created["upload_url"].split("{", 1)[0]
    for file in sorted(packages.glob("*.*nupkg")):
        if file.name in existing:
            call("DELETE", f"{api}/releases/assets/{existing[file.name]}")
        call("POST", f"{upload}?name={urllib.parse.quote(file.name)}", file.read_bytes(), "application/octet-stream")
        print(f"  attached {file.name}")
    print(f"Release {created['name']} for {created['tag_name']}: {created['html_url']}")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit("usage: create_release.py <tag> <packages folder>")
    main(sys.argv[1], Path(sys.argv[2]))
