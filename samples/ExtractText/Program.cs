using System.Diagnostics;
using System.Text;
using PdfOmnibus;
using PdfOmnibus.Parsing;
using PdfOmnibus.Security;

// Extracts the text of PDF files in reading order, page by page: what PdfPage.ExtractText gives, built on the
// content interpreter, font decoding, letter positions and reading order of PdfOmnibus.Reading.
//
//   dotnet run --project samples/ExtractText                         a bundled document, to the console
//   dotnet run --project samples/ExtractText -- report.pdf           one file to the console, pages separated by form feeds
//   dotnet run --project samples/ExtractText -- a.pdf folder --output texts
//                                                                    each PDF to texts/<name>.txt, and a summary
//   --password <password>                                            for encrypted files
//
// Damaged files are repaired as viewers repair them. A file PdfOmnibus can't open (a password it wasn't given, no
// page tree left) is reported and skipped; any other error is a bug, and the run ends with exit code 1.

string? password = null, output = null;
var inputs = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--password" when i + 1 < args.Length:
            password = args[++i];
            break;
        case "--output" when i + 1 < args.Length:
            output = args[++i];
            break;
        default:
            inputs.Add(args[i]);
            break;
    }
}

if (inputs.Count == 0)
{
    inputs.Add(Path.Combine(AppContext.BaseDirectory, "assets", "document.pdf"));
}

List<string> files = [.. inputs.SelectMany(input => Directory.Exists(input) ? Directory.EnumerateFiles(input, "*.pdf").Order() : (IEnumerable<string>)[input])];
if (output is null && files.Count == 1)
{
    Console.OutputEncoding = Encoding.UTF8;
    Console.Write(Extract(files[0], password));
    return 0;
}

output ??= "texts";
Directory.CreateDirectory(output);
int pages = 0, characters = 0, unreadable = 0, bugs = 0;
var timer = Stopwatch.StartNew();
foreach (string file in files)
{
    try
    {
        PdfDocument document = PdfDocument.Open(file, new PdfOpenOptions { Password = password });
        string text = string.Join('\f', document.Pages.Select(page => page.ExtractText()));
        File.WriteAllText(Path.Combine(output, Path.GetFileNameWithoutExtension(file) + ".txt"), text, Encoding.UTF8);
        pages += document.Pages.Count;
        characters += text.Count(c => !char.IsWhiteSpace(c));
    }
    catch (Exception e) when (e is PdfParseException or PdfPasswordException or NotSupportedException)
    {
        unreadable++;
        Console.WriteLine($"Can't open {Path.GetFileName(file)}: {e.Message}");
    }
    catch (Exception e)
    {
        bugs++;
        Console.WriteLine($"BUG reading {Path.GetFileName(file)}: {e.GetType().Name}: {e.Message}");
    }
}

Console.WriteLine($"{files.Count - unreadable - bugs} of {files.Count} files read in {timer.Elapsed.TotalSeconds:F1} s: {pages} pages, "
    + $"{characters} characters of text, in {Path.GetFullPath(output)}. {unreadable} couldn't be opened, {bugs} failed.");
return bugs == 0 ? 0 : 1;

// One file's text, pages separated by form feeds, as pdftotext separates them.
static string Extract(string file, string? password) =>
    string.Join('\f', PdfDocument.Open(file, new PdfOpenOptions { Password = password }).Pages.Select(page => page.ExtractText()));
