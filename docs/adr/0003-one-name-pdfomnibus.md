# One name for packages, assemblies and namespaces: PdfOmnibus

The packages are **PdfOmnibus**, **PdfOmnibus.Fo**, **PdfOmnibus.Html** and **PdfOmnibus.Shaping.HarfBuzz**. Their
assemblies and namespaces have the same names. Decided on 2026-12-17, before the first public release.

Until then the library was called PdfLib, and its packages, in a private registry, had a prefix: nuget.org has an
unrelated package of that name, and NuGet IDs ignore case. Another company's commercial PDF library has that name too.

## Considered

- **Keep the old name with the prefix:** nothing to change, but the package, the namespace and what people call the
  library differ, and the name stays easy to confuse with other products.
- **Rename only the packages:** existing code compiles unchanged, but `using` lines would still carry the old name.

## Consequences

- **A major version:** every `using` line of existing code changes, so the first release under the new name is 2.0.0.
- **The name stays:** nuget.org unlists packages but doesn't delete them.
- **The old name remains in test files:** PDFs and fonts under `tests` that were made before, whose bytes the tests rely
  on, still say PdfLib.
