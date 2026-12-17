# From .NET Framework

A .NET Framework application makes PDFs with PdfOmnibus in one of two ways:

1. **It references PdfOmnibus.** Each package holds a netstandard2.0 build next to the .NET 10 one, and .NET Framework
   4.6.2 and later load it. The sample `samples/NetFramework/DirectApp` does this.
2. **It runs PdfOmnibus in a program of its own**, a worker, and starts it for each batch of documents. This suits an
   application that can't reference PdfOmnibus: one older than .NET Framework 4.6.2, or one whose other libraries need
   other versions of PdfOmnibus's dependencies. The sample `samples/NetFramework` is both halves: **PdfWorker**, a .NET 10
   program that writes PDFs from HTML, XSL-FO or other PDFs, and **LegacyApp**, a .NET Framework 4.8 program that uses
   it, in C# 7.3 and with no packages.

## Referencing PdfOmnibus

The application adds the packages as a .NET 10 one does (`dotnet add package PdfOmnibus`, or Visual Studio's
package manager) and calls the same API:

[!code-csharp[](../../../samples/NetFramework/DirectApp/Program.cs#use)]

- **C# 9 or later:** the options' properties are init-only (`new HtmlRenderOptions { BaseUri = ... }`), which C# 7.3,
  a .NET Framework project's default, can't set. `<LangVersion>latest</LangVersion>` in the project file takes the
  compiler's newest.
- **Dependencies:** the build brings System.Memory, System.Buffers, System.Runtime.CompilerServices.Unsafe,
  Microsoft.Bcl.HashCode and System.Security.Cryptography.Pkcs with it. An SDK-style project writes the binding
  redirects they need into `App.exe.config`; an older project does with
  `<AutoGenerateBindingRedirects>true</AutoGenerateBindingRedirects>`, and a web application keeps them in
  `web.config`. Without them a build warns about conflicts between versions (MSB3277).
- **The same content:** a document holds the same objects as from the .NET 10 build, apart from its dates and its ID,
  and the same stream data once decoded. The compressed bytes come from the runtime's Deflate and differ: on .NET
  Framework 4.8, files came out between 2 bytes and about 1 KB larger or smaller.

What the netstandard2.0 build does differently:

| .NET 10 | netstandard2.0 |
|---|---|
| `Font.GetWidth(Rune)`, `Font.GetKerning(Rune, Rune)` | `GetWidth(int)` and `GetKerning(int, int)`, with code points; both builds have them |
| An `IContentListener` implements the members it needs | It implements all three: .NET Framework has no default interface members |
| `PdfSignatureReport.Kinds` | `report.Objects.Select(o => o.Kind).Distinct()` |
| Signatures and timestamps through .NET's `SignedCms` and `Rfc3161TimestampToken` | PdfOmnibus's own CMS and RFC 3161 code, with the same results; .NET Framework's chain builder may download an issuer the signature doesn't carry |

On .NET Framework, a document takes about 1.5 to 2 times as long as on .NET 10. Times per document on a Windows 11
PC, after the first, over two runs:

| Document | .NET 10 build | netstandard2.0 on .NET 10 | netstandard2.0 on .NET Framework 4.8 |
|---|---|---|---|
| XSL-FO, a two-page table | 70–100 ms | 90–140 ms | 130–160 ms |
| HTML, a three-page table | 160–270 ms | 210–250 ms | 340–380 ms |

## The worker

The application starts `PdfWorker.exe -`, writes a request to its standard input and reads the answer from its
standard output. Both are JSON:

```json
{
  "documents": [
    { "kind": "html", "input": "templates/invoice.html", "output": "out/invoice.pdf" },
    { "kind": "fo", "input": "data/order.xml", "stylesheet": "xsl/order.xsl", "output": "out/order.pdf" },
    { "kind": "merge", "inputs": [ "out/invoice.pdf", "out/order.pdf" ], "output": "out/both.pdf" }
  ]
}
```

| Kind | Takes | Writes |
|---|---|---|
| `html` | `input` (a file) or `text`; `baseDirectory` | HTML and CSS laid out as the [HTML guide](html.md) says |
| `fo` | `input` or `text`, XSL-FO; or XML with an XSLT `stylesheet`; `baseDirectory` | XSL-FO formatted as the [XSL-FO guide](xsl-fo.md) says |
| `merge` | `inputs`, PDF files | their pages one after the other |

- **Paths:** relative ones resolve against the worker's current directory, which the application sets. Images,
  stylesheets and fonts a document names resolve against its file's folder, or against `baseDirectory` for `text`.
- **Fonts:** the ones installed on the machine, as the libraries use by default.
- **The answer:** each document's full path, its page count and the formatter's warnings, in ASCII:
  `{"documents":[{"output":"C:\\out\\invoice.pdf","pages":1,"warnings":[]}]}`.
- **Exit codes:** 0, every document is written; 1, a document failed, and the ones before it stay written; 2, the
  request is wrong (not JSON, a property misspelled, a kind missing), and nothing is written. The message is on
  standard error.

The worker is a sample: an application whose PDFs are drawn with code rather than from HTML or XSL-FO moves that code
into the worker as a kind of its own (`Documents.cs`) and sends it the data.

## Publishing it

```shell
dotnet publish samples/NetFramework -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:PublishReadyToRun=true -o publish
```

`PdfWorker.exe` is the one file the server needs, next to the application or anywhere it can find it. It carries
.NET 10 with it, so nothing has to be installed. `-r win-x86` makes one for a 32-bit Windows. ReadyToRun compiles the
code ahead of time: it halves the time of a first call.

## Calling it from .NET Framework

`LegacyApp/PdfWorkerClient.cs` is one file to copy into the application. It needs .NET Framework 4.5 or later.

[!code-csharp[](../../../samples/NetFramework/LegacyApp/Program.cs#use)]

It takes care of what goes wrong with `Process` on .NET Framework:

- **Encoding:** .NET Framework has no `StandardInputEncoding`; text written to a process goes out in the console's
  code page, and "Genève" arrives as something else. The client writes the request as UTF-8 bytes, and reads both
  outputs as UTF-8.
- **Blocking:** it reads standard output and standard error while the worker runs. Reading one to its end first can
  leave the worker waiting for room in the other, and both programs waiting for each other.
- **Time:** past the timeout it stops the worker and throws.
- **Failure:** a `PdfWorkerException` with the worker's message and exit code (-1 when it didn't start or took too
  long).

## What a call costs

Starting the worker costs more than a small document, so send many documents in one request. On a Windows 11 PC, a
request with one one-page HTML invoice takes 0.45 s with ReadyToRun (1.0 s without), and each further document in the
same request about 55 ms.
