# Security

## Reporting a vulnerability

Please don't open a public issue. Report it privately on GitHub: on the repository's **Security** tab, choose
**Report a vulnerability**, or go to https://github.com/inferenceailab/PdfOmnibus/security/advisories/new. The
report and the answer stay private until a fix is released.

Useful to include: the version, a file or code that shows the problem, and what happens.

## What counts

For example:

- a PDF, font, image, HTML or XSL-FO file that makes PdfOmnibus crash, hang or use unbounded memory or disk;
- redaction that leaves removed text, images or metadata readable in the saved file;
- signature validation that reports a changed or wrongly signed file as valid;
- encryption that writes weaker protection than was asked for, or leaks the content.

## Supported versions

Fixes go into the latest release.
