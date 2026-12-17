#!/bin/sh
# Runs veraPDF, the reference validator for PDF/A (ISO 19005) and PDF/UA (ISO 14289), on every PDF that claims
# either: its XMP metadata names a pdfaid or pdfuaid part. veraPDF checks each against the flavour it claims; any
# failed rule fails the run. A conforming file's XMP is unfiltered (ISO 19005-2, 6.6.2.1), so the claim is in its
# bytes; validate.py fails a file that claims conformance in compressed XMP, which this search would miss.
#
# Usage, in the verapdf/cli image or with VERAPDF pointing at the veraPDF command:
#   tools/validate/verapdf.sh <folder-or-file>...             validate every claiming PDF; exit 1 if any fails
#   tools/validate/verapdf.sh --self-test <folder-or-file>... good-*.pdf must pass and bad-*.pdf must fail
set -eu
verapdf=${VERAPDF:-/opt/verapdf/verapdf}

if [ "${1:-}" = "--self-test" ]; then
  shift
  status=0
  for file in $(find "$@" -type f \( -name 'good-*.pdf' -o -name 'bad-*.pdf' \) | sort); do
    case "$(basename "$file")" in
      good-*) expected=PASS ;;
      *) expected=FAIL ;;
    esac
    result=$("$verapdf" --format text --flavour 0 "$file" 2>/dev/null | head -n 1 | cut -d ' ' -f 1 || true)
    if [ "$result" = "$expected" ]; then
      echo "OK   $file: $expected, as it should"
    else
      echo "FAIL $file: ${result:-no result}, where $expected was expected"
      status=1
    fi
  done
  [ "$status" -eq 0 ] && echo "veraPDF passes the conforming files and fails the others."
  exit "$status"
fi

files=$(find "$@" -type f -name '*.pdf' -exec grep -l -a -E 'pdfaid:part|pdfuaid:part' {} + 2>/dev/null | sort || true)
if [ -z "$files" ]; then
  echo "No PDF claims PDF/A or PDF/UA."
  exit 0
fi

echo "$files" | wc -l | xargs printf "%s file(s) claim PDF/A or PDF/UA:\n"
# -v lists each failed rule under its file; veraPDF exits 1 when any file fails.
echo "$files" | tr '\n' '\0' | xargs -0 "$verapdf" --format text -v --flavour 0 || {
  echo "veraPDF finds files that don't conform to what they claim."
  exit 1
}
