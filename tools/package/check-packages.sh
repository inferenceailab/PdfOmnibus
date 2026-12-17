#!/usr/bin/env bash
# Packs PdfOmnibus, PdfOmnibus.Shaping.HarfBuzz, PdfOmnibus.Fo and PdfOmnibus.Html, checks what the packages hold, then installs PdfOmnibus's package into a new
# project that writes a PDF and reads it back.
#
#     tools/package/check-packages.sh [output folder, default "packages"]
#
# Needs the .NET SDK, Perl (which the SDK's image has), and nuget.org for the packages' dependencies.
set -euo pipefail

root="$(cd "$(dirname "$0")/../.." && pwd)"
mkdir -p "${1:-packages}"
out="$(cd "${1:-packages}" && pwd)"
# NuGet on Windows wants Windows paths; elsewhere this is the path as it is.
native() { if command -v cygpath > /dev/null; then cygpath -m "$1"; else echo "$1"; fi; }
fail() { echo "FAIL: $*" >&2; exit 1; }
# A zip's entries, one per line, and one entry's content: with Perl's core IO::Uncompress::Unzip, so nothing needs
# installing.
zip_list() {
    perl -MIO::Uncompress::Unzip -e 'my $z = IO::Uncompress::Unzip->new($ARGV[0]) or die $IO::Uncompress::Unzip::UnzipError;
        for (my $more = 1; $more > 0; $more = $z->nextStream) { print $z->getHeaderInfo->{Name}, "\n" }' "$1"
}
zip_show() {
    perl -MIO::Uncompress::Unzip -e 'my $z = IO::Uncompress::Unzip->new($ARGV[0], Name => $ARGV[1]) or die $IO::Uncompress::Unzip::UnzipError;
        local $/; print <$z>' "$1" "$2"
}

version="$(dotnet msbuild "$root/src/PdfOmnibus/PdfOmnibus.csproj" -getProperty:Version)"
for project in PdfOmnibus PdfOmnibus.Shaping.HarfBuzz PdfOmnibus.Fo PdfOmnibus.Html; do
    dotnet pack "$root/src/$project/$project.csproj" --configuration Release --output "$(native "$out")" --nologo --verbosity quiet
done

# Each package: the assembly with its documentation for .NET 10 and for netstandard2.0, the README and
# notices, the license, the repository and commit Source Link points at, and a symbol package with the PDBs.
for project in PdfOmnibus PdfOmnibus.Shaping.HarfBuzz PdfOmnibus.Fo PdfOmnibus.Html; do
    id="$(dotnet msbuild "$root/src/$project/$project.csproj" -getProperty:PackageId)"
    package="$out/$id.$version.nupkg"
    [ -f "$package" ] || fail "no $id.$version.nupkg in $out"
    files="$(zip_list "$package")"
    for file in README.md THIRD-PARTY-NOTICES.md "lib/net10.0/$project.dll" "lib/net10.0/$project.xml" \
        "lib/netstandard2.0/$project.dll" "lib/netstandard2.0/$project.xml"; do
        grep -qxF "$file" <<< "$files" || fail "$id.$version.nupkg has no $file"
    done
    symbols="$(zip_list "$out/$id.$version.snupkg")"
    for framework in net10.0 netstandard2.0; do
        grep -qxF "lib/$framework/$project.pdb" <<< "$symbols" || fail "$id.$version.snupkg has no $framework PDB"
    done
    nuspec="$(zip_show "$package" "$id.nuspec")"
    grep -qF '<group targetFramework=".NETStandard2.0"' <<< "$nuspec" || fail "$id: no netstandard2.0 dependency group"
    grep -qF '<license type="expression">MIT</license>' <<< "$nuspec" || fail "$id: no MIT license expression"
    grep -qF '<readme>README.md</readme>' <<< "$nuspec" || fail "$id: no readme"
    grep -qE '<repository type="git" url="https://github.com/inferenceailab/PdfOmnibus.git"( branch="[^"]*")? commit="[0-9a-f]{40}"' <<< "$nuspec" \
        || fail "$id: no repository with its commit"
    echo "$id $version: package and symbols complete"
done

bash "$root/tools/package/smoke-test.sh" "$out" "$version"
