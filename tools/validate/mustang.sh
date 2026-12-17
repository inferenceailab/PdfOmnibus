#!/bin/sh
# Runs Mustang's validator (https://www.mustangproject.org, Apache-2.0), the free ZUGFeRD / Factur-X validator, on
# every e-invoice: each PDF whose XMP names the Factur-X namespace. Mustang checks the PDF side (PDF/A-3 through
# veraPDF, the Factur-X XMP, the attachment) and the invoice's XML (its schema and the EN 16931 and XRechnung
# schematrons). A file it doesn't find valid fails the run: any part of its report marked invalid, as Mustang 2.26.0
# can report a PDF part invalid, with its errors, and still say valid overall and exit 0.
#
# The jar comes from Maven Central, pinned to one release and checked against its SHA-256, so a changed download fails.
#
# Usage, in a Java 11 or later image with curl (or wget):
#   tools/validate/mustang.sh <folder-or-file>...
set -eu
version=2.26.0
sha256=42d7868cb68264874a7b8cab4c3587b03b23ccc7cd72373da917f66758bb9736
jar=${MUSTANG_JAR:-/tmp/Mustang-CLI-$version.jar}

if [ ! -f "$jar" ]; then
  url="https://repo1.maven.org/maven2/org/mustangproject/Mustang-CLI/$version/Mustang-CLI-$version.jar"
  # Retried: a connection reset by Maven Central failed a pipeline once.
  if command -v curl > /dev/null; then curl -sSfL --retry 4 --retry-all-errors --retry-delay 5 -o "$jar" "$url"; else wget -q --tries=5 -O "$jar" "$url"; fi
fi
echo "$sha256  $jar" | sha256sum -c - > /dev/null || { echo "Mustang-CLI-$version.jar doesn't match its SHA-256: not running it."; exit 1; }

files=$(find "$@" -type f -name '*.pdf' -exec grep -l -a 'urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#' {} + 2>/dev/null | sort || true)
if [ -z "$files" ]; then
  echo "No PDF is a ZUGFeRD or Factur-X invoice."
  exit 0
fi

status=0
for file in $files; do
  report=$(java -Xmx1G -Dfile.encoding=UTF-8 -jar "$jar" --no-notices --action validate --source "$file" 2>&1) && code=0 || code=$?
  if [ "$code" -eq 0 ] && ! echo "$report" | grep -q 'status="invalid"'; then
    echo "OK   $file: valid for Mustang $version"
  else
    echo "FAIL $file: Mustang $version says it isn't valid (exit $code):"
    echo "$report" | grep -E '<(error|summary)' | head -n 20
    status=1
  fi
done
exit "$status"
