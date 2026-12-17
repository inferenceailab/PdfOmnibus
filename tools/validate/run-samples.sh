#!/usr/bin/env bash
# Builds and runs every project under samples/. Each sample runs in its own folder
# under <output-dir>, so the PDFs it writes land there.
#
# Usage: tools/validate/run-samples.sh <output-dir>
set -euo pipefail

mkdir -p "${1:?usage: run-samples.sh <output-dir>}"
out="$(cd "$1" && pwd)"
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

count=0
for project in "$root"/samples/*/*.csproj; do
  name="$(basename "$(dirname "$project")")"
  echo "== $name"
  mkdir -p "$out/$name"
  (cd "$out/$name" && dotnet run --project "$project" --configuration Release)
  count=$((count + 1))
done

if [ "$count" -eq 0 ]; then
  echo "No samples found under $root/samples" >&2
  exit 1
fi
echo "Ran $count sample(s). Output: $out"
