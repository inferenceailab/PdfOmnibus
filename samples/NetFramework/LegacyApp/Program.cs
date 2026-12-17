// A .NET Framework 4.8 program that makes PDFs with PdfOmnibus through PdfWorker: an invoice from HTML with
// text outside ASCII, the invoice twice in one file, and a request that fails, to show what the application gets.
//   LegacyApp.exe [PdfWorker.exe [output folder]]
// PdfWorker.exe is looked for next to LegacyApp.exe unless given; the PDFs go to the current directory unless given.
using System;
using System.IO;

namespace LegacyApp
{
    internal static class Program
    {
        private const string Invoice = @"<!DOCTYPE html>
<html>
<head>
  <title>Invoice 2026-0117</title>
  <style>
    @page { size: A4; margin: 20mm }
    body { font-family: sans-serif; font-size: 10pt }
    td { padding: 3pt 12pt 3pt 0 }
    .total { font-weight: bold }
  </style>
</head>
<body>
  <h1>Invoice 2026-0117</h1>
  <p>Café Lumière, Rue de l'Église 4, Genève</p>
  <table>
    <tr><td>Espresso beans, 1 kg</td><td>3</td><td>EUR 54.00</td></tr>
    <tr><td>Cups, 12 pieces</td><td>1</td><td>EUR 18.50</td></tr>
    <tr class=""total""><td>Total</td><td></td><td>EUR 72.50</td></tr>
  </table>
</body>
</html>";

        private static int Main(string[] args)
        {
            string worker = args.Length > 0 ? args[0] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PdfWorker.exe");
            string folder = args.Length > 1 ? args[1] : Environment.CurrentDirectory;

            #region use
            var client = new PdfWorkerClient(worker, TimeSpan.FromMinutes(2));

            var request = new WorkerRequest
            {
                Documents = new[]
                {
                    new DocumentRequest { Kind = "html", Text = Invoice, Output = "legacy-invoice.pdf" },
                    new DocumentRequest { Kind = "merge", Inputs = new[] { "legacy-invoice.pdf", "legacy-invoice.pdf" }, Output = "legacy-twice.pdf" },
                },
            };

            try
            {
                WorkerAnswer answer = client.Run(request, folder);
                foreach (DocumentAnswer document in answer.Documents)
                {
                    Console.WriteLine($"Wrote {document.Output} ({document.Pages} page(s), {document.Warnings.Length} warning(s))");
                }
            }
            catch (PdfWorkerException e)
            {
                Console.Error.WriteLine($"The PDFs weren't written: {e.Message}");
                return 1;
            }

            // A failure is an exception with the worker's message.
            try
            {
                client.Run(new WorkerRequest { Documents = new[] { new DocumentRequest { Kind = "html", Input = "no such file.html", Output = "never.pdf" } } }, folder);
                Console.Error.WriteLine("A missing file wasn't reported.");
                return 1;
            }
            catch (PdfWorkerException e)
            {
                Console.WriteLine($"A missing file comes back as an exception: {e.Message} (exit code {e.ExitCode})");
            }
            #endregion

            return 0;
        }
    }
}
