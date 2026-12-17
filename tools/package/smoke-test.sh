#!/usr/bin/env bash
# Installs PdfOmnibus from a package source into a new project that lays out a page with a "Page X of Y" footer,
# saves it, opens it again and checks its text. The layout exercises the embedded Unicode data
# and font metrics too. A .NET 10 project takes the .NET 10 build; a .NET 8 one takes the netstandard2.0 build and runs
# on the .NET that is here; on Windows, a .NET Framework 4.8 one takes that build as well.
#
#     tools/package/smoke-test.sh <folder or NuGet feed URL> <version>
#
# From a folder, PdfOmnibus comes from there only and its dependencies from nuget.org; from a feed, everything does.
set -euo pipefail

[ $# -eq 2 ] || { echo "usage: $0 <folder or feed URL> <version>" >&2; exit 2; }
source="$1"
version="$2"
# NuGet on Windows wants Windows paths; elsewhere this is the path as it is.
native() { if command -v cygpath > /dev/null; then cygpath -m "$1"; else echo "$1"; fi; }
fail() { echo "FAIL: $*" >&2; exit 1; }
[ -d "$source" ] && source="$(native "$(cd "$source" && pwd)")"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
# The project in a folder of its own: the SDK would take the DLLs of a packages folder inside it for references.
project="$work/project"
mkdir -p "$project"
if [ -d "$source" ]; then
    cat > "$project/nuget.config" << EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="pdfomnibus" value="$source" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="pdfomnibus">
      <package pattern="PdfOmnibus" />
      <package pattern="PdfOmnibus.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
EOF
else
    cat > "$project/nuget.config" << EOF
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="feed" value="$source" />
  </packageSources>
</configuration>
EOF
fi
frameworks="net10.0 net8.0"
command -v cygpath > /dev/null && frameworks="$frameworks net48"
cat > "$project/Smoke.csproj" << EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFrameworks>${frameworks// /;}</TargetFrameworks>
    <LangVersion>latest</LangVersion>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <RollForward>Major</RollForward>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="PdfOmnibus" Version="[$version]" />
    <Using Remove="System.Net.Http" />
  </ItemGroup>
</Project>
EOF
cat > "$project/Program.cs" << 'EOF'
using System.Reflection;
using System.Runtime.Versioning;
using PdfOmnibus;
using PdfOmnibus.Layout;

Console.WriteLine(typeof(PdfDocument).Assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName);
var document = new PdfDocument();
document.Compose(PageSize.A4, page =>
{
    page.Footer().Text(p => $"Page {p.PageNumber} of {p.PageCount}").AlignCenter();
    page.Content().Text("Installed from the package.").Bold();
});
using var stream = new MemoryStream();
document.Save(stream);
string text = PdfDocument.Open(stream.ToArray()).Pages[0].ExtractText();
Console.WriteLine(text.Contains("Installed from the package.") && text.Contains("Page 1 of 1") ? "smoke test: ok" : $"smoke test: unexpected text {text}");
EOF
# A packages folder of its own, so an older build of the same version in the global cache can't stand in.
for framework in $frameworks; do
    result="$(cd "$project" && NUGET_PACKAGES="$(native "$work/nuget-packages")" dotnet run --configuration Release --framework "$framework" 2>&1)" \
        || fail "the $framework smoke test didn't build or run: $result"
    build=".NETStandard,Version=v2.0"
    [ "$framework" = net10.0 ] && build=".NETCoreApp,Version=v10.0"
    grep -qxF "$build" <<< "$result" || fail "the $framework project didn't take the $build build: $result"
    grep -qx "smoke test: ok" <<< "$result" || fail "$framework: $result"
    echo "PdfOmnibus $version installs from $1 into a $framework project, its $build build, and writes a PDF that reads back"
done
