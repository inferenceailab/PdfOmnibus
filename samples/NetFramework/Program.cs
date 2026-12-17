// PdfWorker: makes PDFs for an application that can't load PdfOmnibus, such as one on .NET Framework 4.8.
// The application starts it with "-", writes a JSON request to its standard input and reads the answer, also JSON, from
// its standard output; LegacyApp/PdfWorkerClient.cs does that from .NET Framework. Exit codes: 0 every document was
// written, 1 a document failed (earlier ones stay written), 2 the request is wrong (nothing written). The message is
// on standard error. `dotnet run --project samples/NetFramework` runs example-request.json: an HTML delivery note, an
// XSL-FO letter and the two merged. Published self-contained, the server needs no .NET:
//   dotnet publish samples/NetFramework -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
using System.Text;
using System.Text.Json;
using PdfWorker;

var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
using var error = new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true }; // UTF-8, whatever the console's code page

if (args is not ([] or [_]) || args is ["-h" or "--help" or "/?"])
{
    error.WriteLine("Usage: PdfWorker [- | request.json]. With -, the request is read from standard input; with no argument, the example request is run.");
    return 2;
}

string json;
try
{
    json = args switch
    {
        [] => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "example-request.json")),
        ["-"] => new StreamReader(Console.OpenStandardInput(), utf8, detectEncodingFromByteOrderMarks: true).ReadToEnd(),
        _ => File.ReadAllText(args[0]),
    };
}
catch (IOException e)
{
    error.WriteLine($"The request can't be read: {e.Message}");
    return 2;
}

WorkerRequest request;
try
{
    request = WorkerRequest.Parse(json);
}
catch (RequestException e)
{
    error.WriteLine(e.Message);
    return 2;
}

var written = new List<DocumentResult>();
for (int i = 0; i < request.Documents.Count; i++)
{
    try
    {
        written.Add(Documents.Make(request.Documents[i]));
    }
    catch (Exception e) // whatever PdfOmnibus, the file system or XSLT threw: the application gets the message
    {
        error.WriteLine($"Document {i + 1} ({request.Documents[i].Output}): {e.Message}");
        return 1;
    }
}

// The answer in ASCII: the serializer escapes anything else, so no code page can change it on the way.
using (Stream output = Console.OpenStandardOutput())
{
    JsonSerializer.Serialize(output, new WorkerResponse(written), WorkerRequest.Json);
}

if (args is [])
{
    // What tools/validate checks the example's PDFs for.
    File.WriteAllLines("worker-note.expected-text.txt", ["Delivery note", "No. 2026-117"]);
    File.WriteAllLines("worker-letter.expected-text.txt", ["Order confirmation"]);
    File.WriteAllLines("worker-both.expected-text.txt", ["Delivery note", "Order confirmation"]);
}

return 0;
