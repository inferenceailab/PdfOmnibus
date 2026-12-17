// Opens every file of the parser test corpus with PdfOmnibus: the page count, every page's size, and
// every object reachable from the catalog, with each stream decoded. The files are pdf.js's test PDFs, listed
// in tools/corpus/corpus.json with their SHA-256 and what pypdf and qpdf read from them.
//
//   dotnet run --project tools/corpus/CorpusCheck -- <corpus folder> tools/corpus/corpus.json
//       [--download] [--update] [--roundtrip <folder>] [--jpeg <folder>] [--ccitt <folder>] [--jbig2 <folder>]
//       [--jpx <folder>]
//
// Every file PdfOmnibus opens also gets a watermark on each page and is saved; the result
// is opened again, strictly, and must have the same pages. The same changes are also saved as an incremental
// update, which must keep the original bytes. --roundtrip keeps the saved files (<name>, and
// <name>.incremental.pdf), for check_roundtrip.py to have pypdf and qpdf read them. Every form field gets a
// value first, which must read back after saving; --roundtrip also keeps <name>.fields.json, the
// values as pypdf should read them. Every signature is checked too: any exception is a bug.
//
// --download first fetches the files the folder lacks from the pdf.js release the list names (the files are
// never committed: their licenses vary). Fails when a file isn't the one listed, or when PdfOmnibus's result
// differs from the one recorded in the list ("pdfomnibus": the page count and the revisions the file splits into,
// or why it doesn't split; or the exception that is expected).
// --update records the current results instead.
// Every JPEG image (DCTDecode) is decoded to its samples and written again from its
// coefficients: the rewrite must decode to the same coefficients. --jpeg keeps each image (<name>-<object>.jpg) with the
// samples PdfOmnibus decoded (.raw) and the file it wrote again (.rewritten), for tools/corpus/compare_jpeg.py to compare
// with what Pillow decodes from them.
// Every CCITT fax image (CCITTFaxDecode) is decoded to its samples, all its rows and nothing viewers show
// differently (docs/research/ccitt-redaction.md, section 9.2), or the check fails;
// --ccitt keeps each image's data (<name>-<object>.bin), its parameters and /Height (.json) and the samples (.raw),
// for tools/corpus/compare_ccitt.py to compare with what libtiff decodes.
// Every JBIG2 image (JBIG2Decode) is decoded with its /JBIG2Globals, or the check fails;
// --jbig2 keeps each image's data (<name>-<object>.jb2), its globals (.globals.jb2), its size (.json) and the samples
// (.raw), for tools/corpus/compare_jbig2.py to compare with what pdfium decodes.
// Every JPEG 2000 image (JPXDecode) is decoded to its components' samples, or the check fails,
// and redacted across a band: cleared, or removed whole where viewers draw it differently, with the reason;
// --jpx keeps each image's data (<name>-<object>.jpx), its components (.json) and their samples (.raw), for
// tools/corpus/compare_jpx.py to compare with what OpenJPEG decodes.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Forms;
using PdfOmnibus.Objects;

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: CorpusCheck <corpus folder> <corpus.json> [--download] [--update]");
    return 2;
}

string folder = args[0];
string listPath = args[1];
bool update = args.Contains("--update");
int jpegAt = Array.IndexOf(args, "--jpeg");
Jpegs.Folder = jpegAt >= 0 && jpegAt + 1 < args.Length ? args[jpegAt + 1] : null;
if (Jpegs.Folder is not null)
{
    Directory.CreateDirectory(Jpegs.Folder);
}

int ccittAt = Array.IndexOf(args, "--ccitt");
Faxes.Folder = ccittAt >= 0 && ccittAt + 1 < args.Length ? args[ccittAt + 1] : null;
if (Faxes.Folder is not null)
{
    Directory.CreateDirectory(Faxes.Folder);
}

int jbig2At = Array.IndexOf(args, "--jbig2");
Jbig2s.Folder = jbig2At >= 0 && jbig2At + 1 < args.Length ? args[jbig2At + 1] : null;
if (Jbig2s.Folder is not null)
{
    Directory.CreateDirectory(Jbig2s.Folder);
}

int jpxAt = Array.IndexOf(args, "--jpx");
Jpxs.Folder = jpxAt >= 0 && jpxAt + 1 < args.Length ? args[jpxAt + 1] : null;
if (Jpxs.Folder is not null)
{
    Directory.CreateDirectory(Jpxs.Folder);
}

int roundtripAt = Array.IndexOf(args, "--roundtrip");
string? roundtrip = roundtripAt >= 0 && roundtripAt + 1 < args.Length ? args[roundtripAt + 1] : null;
if (roundtrip is not null)
{
    Directory.CreateDirectory(roundtrip);
}
JsonNode list = JsonNode.Parse(File.ReadAllText(listPath))!;
JsonArray files = list["files"]!.AsArray();
if (args.Contains("--download"))
{
    await Download(list["tag"]!.GetValue<string>(), files, folder);
}

int differences = 0, opened = 0, samePypdf = 0, sameQpdf = 0, pypdfCounts = 0, qpdfCounts = 0;
var errors = new Dictionary<string, int>();
var timer = Stopwatch.StartNew();
foreach (JsonNode? entry in files)
{
    string name = entry!["name"]!.GetValue<string>();
    string path = Path.Combine(folder, name);
    if (!File.Exists(path) || Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) != entry["sha256"]!.GetValue<string>())
    {
        Console.WriteLine($"MISSING  {name}: not in the folder, or not the listed file");
        differences++;
        continue;
    }

    Result result = Check(path, entry["password"]?.GetValue<string>(), roundtrip is null ? null : Path.Combine(roundtrip, name));
    int? pypdf = entry["pypdf"]?.GetValue<int>(), qpdf = entry["qpdf"]?.GetValue<int>();
    if (result.Pages is { } pages)
    {
        opened++;
        samePypdf += pypdf == pages ? 1 : 0;
        sameQpdf += qpdf == pages ? 1 : 0;
    }
    else
    {
        errors[result.Error!] = errors.GetValueOrDefault(result.Error!) + 1;
    }

    pypdfCounts += pypdf is null ? 0 : 1;
    qpdfCounts += qpdf is null ? 0 : 1;

    // Opened: the page count, and the revisions the file splits into, or why it doesn't split.
    JsonObject observed = result.Pages is { } count
        ? new JsonObject { ["pages"] = count, [result.Split is JsonValue v && v.TryGetValue(out int _) ? "revisions" : "unsplit"] = result.Split?.DeepClone() }
        : new JsonObject { ["error"] = result.Error };
    JsonNode? recorded = entry["pdfomnibus"];
    bool differs = recorded is null || !JsonNode.DeepEquals(recorded, observed);
    if (update)
    {
        entry.AsObject()["pdfomnibus"] = observed;
    }
    else if (differs)
    {
        differences++;
        Console.WriteLine($"CHANGED  {name}: recorded {recorded?.ToJsonString() ?? "nothing"}, now {observed.ToJsonString()}{(result.Detail is { } d ? $" ({d})" : "")}");
    }

    if (result.Pages is { } p && (pypdf ?? qpdf) is { } other && p != other)
    {
        Console.WriteLine($"PAGES    {name}: PdfOmnibus {p}, pypdf {pypdf?.ToString() ?? "-"}, qpdf {qpdf?.ToString() ?? "-"}");
    }
}

Console.WriteLine();
Console.WriteLine($"{files.Count} files in {timer.Elapsed.TotalSeconds:F0} s. PdfOmnibus opened {opened}; pypdf {pypdfCounts}, qpdf {qpdfCounts}.");
Console.WriteLine($"Same page count as pypdf: {samePypdf}; as qpdf: {sameQpdf}.");
Console.WriteLine($"Revisions: {Signatures.SplitFiles} files split into revisions by their structure. Signatures: {Signatures.Found} found, {Signatures.Intact} intact, {Signatures.WholeFile} intact and covering the whole file.");
Console.WriteLine($"Forms: {Forms.Files} files, {Forms.Fields} fields filled, read back after saving; in {Forms.LeftToViewers} PdfOmnibus couldn't draw some and asks viewers to (NeedAppearances).");
Console.WriteLine($"JPEG: {Jpegs.Images} images, {Jpegs.Decoded} decoded and written again with the same coefficients; {Jpegs.Damaged} damaged; refused: {string.Join(", ", Jpegs.Refused.Select(r => $"{r.Value} {r.Key}"))}.");
Console.WriteLine($"CCITT fax: {Faxes.Images} images, {Faxes.Decoded} decoded ({Faxes.Short} that viewers show differently, which redaction would remove whole); {Faxes.Damaged} damaged; refused: {string.Join(", ", Faxes.Refused.Select(r => $"{r.Value} {r.Key}"))}.");
Console.WriteLine($"JBIG2: {Jbig2s.Images} images, {Jbig2s.Decoded} decoded ({Jbig2s.Differing} that viewers show differently, which redaction would remove whole); {Jbig2s.Damaged} damaged; refused: {string.Join(", ", Jbig2s.Refused.Select(r => $"{r.Value} x {r.Key}"))}.");
Console.WriteLine($"JPEG 2000: {Jpxs.Images} images, {Jpxs.Decoded} decoded ({Jpxs.Differing} with something read past); {Jpxs.Damaged} damaged; refused: {string.Join(", ", Jpxs.Refused.Select(r => $"{r.Value} x {r.Key}"))}.");
Console.WriteLine($"JPEG 2000 redacted across a band: {Jpxs.Cleared} cleared ({Jpxs.Lossy} lossy, with a margin); removed whole as viewers draw them differently: {string.Join("; ", Jpxs.Removed.OrderByDescending(r => r.Value).Select(r => $"{r.Value} x {r.Key.TrimEnd('.')}"))}.");
differences += Jpegs.Rewritten.Count;
differences += Jpxs.Damaged + Jpxs.Refused.Values.Sum(); // every JPEG 2000 image decodes
differences += Faxes.Damaged + Faxes.Short + Faxes.Refused.Values.Sum(); // every corpus CCITT image decodes whole
differences += Jbig2s.Damaged + Jbig2s.Refused.Values.Sum(); // and every JBIG2 image
foreach (string problem in Jpegs.Rewritten)
{
    Console.WriteLine($"JPEG     {problem}");
}
foreach (var (error, count) in errors.OrderByDescending(e => e.Value))
{
    Console.WriteLine($"  {count,4} x {error}");
}

if (update)
{
    var options = new JsonSerializerOptions { WriteIndented = true, IndentSize = 1, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    File.WriteAllText(listPath, list.ToJsonString(options) + "\n");
    Console.WriteLine($"Recorded PdfOmnibus's results in {listPath}.");
    return 0;
}

Console.WriteLine(differences == 0 ? "Every file gives the recorded result." : $"{differences} files differ from the recorded results.");
return differences == 0 ? 0 : 1;

// Opens a file, with the password pdf.js's test manifest gives it if any, and reads all of it within 30 seconds.
static Result Check(string path, string? password, string? keepSaved)
{
    var work = Task.Run(() =>
    {
        try
        {
            PdfDocument document = PdfDocument.Open(path, new PdfOpenOptions { Password = password });
            var pages = document.Pages.Select(page => (page.Width, page.Height, page.Rotation)).ToList();
            Walk(document, Path.GetFileNameWithoutExtension(path));

            // Every page's text in reading order: the interpreter runs its content, forms and
            // inline images included, decodes and places each glyph, and the letters are put in order. Running it
            // is the check: anything thrown is a bug.
            foreach (PdfPage page in document.Pages)
            {
                _ = page.ExtractText();
            }

            // Every signature checked, and the file split into its revisions: how many, or the first
            // problem that stops the split, which the list records as the reason.
            var revisions = PdfOmnibus.Parsing.Revisions.Read(File.ReadAllBytes(path));
            JsonNode split = revisions.Complete ? JsonValue.Create(revisions.All.Count) : JsonValue.Create(revisions.Problems[0]);
            if (revisions.Complete)
            {
                Interlocked.Increment(ref Signatures.SplitFiles);
            }

            foreach (PdfOmnibus.Signatures.PdfSignatureReport report in document.VerifySignatures())
            {
                Interlocked.Increment(ref Signatures.Found);
                Interlocked.Add(ref Signatures.Intact, report.DigestMatches && report.SignatureVerifies && report.GapIsOwnContents ? 1 : 0);
                Interlocked.Add(ref Signatures.WholeFile, report.IntactAndUnchangedSinceSigning ? 1 : 0);
            }

            // A watermark on every page: the stamp must leave everything the file had intact.
            foreach (PdfPage page in document.Pages)
            {
                Watermark(page);
            }

            // Every form field filled.
            Dictionary<string, JsonNode?> filled = Fill(document.Form);

            // Saved and opened again, strictly: a sound file with the same pages, and the values filled in.
            using var saved = new MemoryStream();
            document.Save(saved);
            PdfDocument reopened = PdfDocument.Open(saved.ToArray(), new PdfOpenOptions { Strict = true });
            if (!reopened.Pages.Select(page => (page.Width, page.Height, page.Rotation)).SequenceEqual(pages))
            {
                return new Result(null, "RoundTrip", $"{reopened.Pages.Count} pages after saving, {pages.Count} before, or other sizes");
            }

            if (filled.FirstOrDefault(entry => !JsonNode.DeepEquals(Value(reopened.Form[entry.Key]), entry.Value)) is { Key: { } wrong })
            {
                return new Result(null, "Form", $"{wrong} is {Value(reopened.Form[wrong])?.ToJsonString()} after saving, not {filled[wrong]?.ToJsonString()}");
            }

            if (keepSaved is not null)
            {
                File.WriteAllBytes(keepSaved, saved.ToArray());
                if (filled.Count > 0)
                {
                    File.WriteAllText(keepSaved + ".fields.json", new JsonObject(filled.Select(e => KeyValuePair.Create(e.Key, e.Value?.DeepClone()))).ToJsonString());
                }
            }

            // The same changes as an incremental update, for files that can take one (not encrypted,
            // cross-reference not repaired): the original bytes must stay as they were, and the update must be sound.
            using var updated = new MemoryStream();
            try
            {
                document.SaveIncremental(updated);
            }
            catch (NotSupportedException)
            {
                return new Result(document.Pages.Count, null, null, split);
            }

            byte[] original = File.ReadAllBytes(path);
            byte[] update = updated.ToArray();
            PdfDocument reread = PdfDocument.Open(update, new PdfOpenOptions { Password = password });
            if (!update.AsSpan().StartsWith(original) || reread.Warnings.Any(w => w.Contains("cross-reference", StringComparison.Ordinal))
                || !reread.Pages.Select(page => (page.Width, page.Height, page.Rotation)).SequenceEqual(pages))
            {
                return new Result(null, "Incremental", "the original bytes changed, the update's cross-reference needed repair, or the pages differ");
            }

            if (keepSaved is not null)
            {
                File.WriteAllBytes(keepSaved + ".incremental.pdf", update);
            }

            return new Result(document.Pages.Count, null, null, split);
        }
        catch (Exception e)
        {
            // Lenient opening turns damage into warnings; what's left is a file PdfOmnibus can't open (a password,
            // no catalog at all) or a bug, which the type and first frame show.
            string? frame = e.StackTrace?.Split('\n').FirstOrDefault()?.Trim();
            return new Result(null, e.GetType().Name, e is FormatException or PdfOmnibus.Security.PdfPasswordException ? e.Message : $"{e.Message} {frame}");
        }
    });
    return work.Wait(TimeSpan.FromSeconds(30)) ? work.Result : new Result(null, "Timeout", "more than 30 seconds");
}

// A value in every field that takes one: "PdfOmnibus" (as much as fits) in text fields, check boxes checked, the
// last option of radio groups and choice fields, "PdfOmnibus" in an editable combo box without options. Returns the
// values as pypdf reads /V: text, a list, or a state name with its slash. Fields with the same full name as
// another are left alone, as pypdf reads only one of them.
static Dictionary<string, JsonNode?> Fill(PdfForm form)
{
    var filled = new Dictionary<string, JsonNode?>();
    bool neededAppearances = form.NeedAppearances;
    var names = form.Fields.GroupBy(f => f.Name).Where(g => g.Count() == 1 && g.Key.Length > 0).Select(g => g.Key).ToHashSet();
    foreach (PdfField field in form.Fields.Where(f => names.Contains(f.Name)))
    {
        switch (field)
        {
            case PdfTextField text:
                text.Value = text.MaxLength is int max ? "PdfOmnibus"[..Math.Min(6, max)] : "PdfOmnibus";
                break;
            case PdfCheckBox box:
                box.IsChecked = true;
                break;
            case PdfRadioGroup { Options.Count: > 0 } radio:
                radio.Value = radio.Options[^1];
                break;
            case PdfChoiceField { Options.Count: > 0 } choice:
                choice.Value = choice.Options[^1].Value;
                break;
            case PdfChoiceField { IsEditable: true } choice:
                choice.Value = "PdfOmnibus";
                break;
            default:
                continue;
        }

        filled[field.Name] = Value(field);
    }

    if (filled.Count > 0)
    {
        Interlocked.Increment(ref Forms.Files);
        Interlocked.Add(ref Forms.Fields, filled.Count);
        Interlocked.Add(ref Forms.LeftToViewers, form.NeedAppearances && !neededAppearances ? 1 : 0);
    }

    return filled;
}

// A field's /V as pypdf gives it.
static JsonNode? Value(PdfField? field) => field?.Dictionary["V"] switch
{
    PdfString text => text.ToText(),
    PdfName name => "/" + name.Value,
    PdfArray array => new JsonArray([.. array.OfType<PdfString>().Select(s => (JsonNode)s.ToText())]),
    _ => null,
};

// "PdfOmnibus" across the middle of the page, half transparent, whatever the page's box and content.
static void Watermark(PdfPage page) => page.Content.SaveState()
    .Translate(page.Left + (page.Width / 2), page.Bottom + (page.Height / 2)).Rotate(45)
    .SetFillColor(Color.Rgb(0.8, 0.1, 0.1)).SetFillOpacity(0.25)
    .BeginText().SetFont(StandardFont.HelveticaBold, 36).MoveTextPosition(-65, -12).ShowText("PdfOmnibus").EndText()
    .RestoreState();

// Every object reachable from the catalog and the document information, each stream decoded. Streams that
// are too damaged to decode are expected in this corpus; anything else that throws is a bug.
static void Walk(PdfDocument document, string name = "")
{
    var seen = new HashSet<(int, int)>();
    var stack = new Stack<PdfObject>([document.Catalog, document.Info.Dictionary]);
    while (stack.TryPop(out PdfObject? value))
    {
        switch (value)
        {
            case PdfReference reference when seen.Add((reference.ObjectNumber, reference.Generation)):
                stack.Push(document.Objects.Resolve(reference));
                break;
            case PdfDictionary dictionary:
                foreach (var (_, item) in dictionary)
                {
                    stack.Push(item);
                }

                break;
            case PdfArray array:
                foreach (PdfObject item in array)
                {
                    stack.Push(item);
                }

                break;
            case PdfStream stream:
                try
                {
                    byte[] decoded = stream.GetDecodedData();
                    if (Jpegs.IsJpeg(stream, document))
                    {
                        Jpegs.Check(decoded, $"{name}-{seen.Count}");
                    }

                    Faxes.Parameters(stream, document, out bool fax);
                    if (fax)
                    {
                        Faxes.Check(decoded, stream, document, $"{name}-{seen.Count}");
                    }

                    if (Jbig2s.IsJbig2(stream, document, out byte[]? globals))
                    {
                        Jbig2s.Check(decoded, globals, stream, document, $"{name}-{seen.Count}");
                    }

                    if (Jpxs.IsJpx(stream, document))
                    {
                        Jpxs.Check(decoded, stream, document, $"{name}-{seen.Count}");
                    }
                }
                catch (Exception e) when (e is FormatException or NotSupportedException)
                {
                }

                stack.Push(stream.Dictionary);
                break;
        }
    }
}

// Fetches every listed file the folder doesn't have yet (or has in another version), eight at a time,
// retrying a few times: GitHub sometimes answers 5xx under load.
static async Task Download(string tag, JsonArray files, string folder)
{
    Directory.CreateDirectory(folder);
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("pdfomnibus-corpus");
    var missing = files.Select(f => (Name: f!["name"]!.GetValue<string>(), Sha256: f["sha256"]!.GetValue<string>()))
        .Where(f => !File.Exists(Path.Combine(folder, f.Name)) || Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, f.Name)))) != f.Sha256)
        .ToList();
    Console.WriteLine($"Downloading {missing.Count} of {files.Count} files from pdf.js {tag}.");
    await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (file, cancel) =>
    {
        string url = $"https://raw.githubusercontent.com/mozilla/pdf.js/{tag}/test/pdfs/{Uri.EscapeDataString(file.Name)}";
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await File.WriteAllBytesAsync(Path.Combine(folder, file.Name), await http.GetByteArrayAsync(url, cancel), cancel);
                return;
            }
            catch (HttpRequestException e) when (attempt < 4 && e.StatusCode is null or >= System.Net.HttpStatusCode.InternalServerError)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2), cancel);
            }
        }
    });
}

// Split: the number of revisions, or why the file doesn't split into them.
internal sealed record Result(int? Pages, string? Error, string? Detail, JsonNode? Split = null);

internal static class Signatures
{
    public static int SplitFiles;
    public static int Found;
    public static int Intact;
    public static int WholeFile;
}

// JPEG images: decoded, and written again from their coefficients, which must survive.
internal static class Jpegs
{
    public static string? Folder;
    public static int Images, Decoded, Damaged;
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Refused = new();
    public static readonly System.Collections.Concurrent.ConcurrentBag<string> Rewritten = [];

    // An image whose last filter is DCTDecode: its decoded data is the JPEG file.
    public static bool IsJpeg(PdfStream stream, PdfDocument document) =>
        document.Objects.Resolve<PdfName>(stream.Dictionary["Subtype"])?.Value == "Image"
        && document.Objects.Resolve<PdfObject>(stream.Dictionary["Filter"]) switch
        {
            PdfName filter => filter.Value is "DCTDecode" or "DCT",
            PdfArray filters => filters.Count > 0 && document.Objects.Resolve<PdfName>(filters[^1])?.Value is "DCTDecode" or "DCT",
            _ => false,
        };

    public static void Check(byte[] data, string name)
    {
        Interlocked.Increment(ref Images);
        PdfOmnibus.Images.Jpeg.JpegImage image;
        byte[] samples;
        try
        {
            image = PdfOmnibus.Images.Jpeg.JpegImage.Read(data);
            samples = image.ToSamples();
        }
        catch (NotSupportedException e)
        {
            Refused.AddOrUpdate(e.Message.Split(' ')[0], 1, (_, n) => n + 1);
            return;
        }
        catch (FormatException e)
        {
            Interlocked.Increment(ref Damaged);
            Console.WriteLine($"JPEG     {name}: damaged ({e.Message})");
            if (Folder is not null)
            {
                File.WriteAllBytes(Path.Combine(Folder, name + ".damaged.jpg"), data);
            }

            return;
        }

        byte[] written = PdfOmnibus.Images.Jpeg.JpegWriter.Write(image);
        var again = PdfOmnibus.Images.Jpeg.JpegImage.Read(written);
        for (int c = 0; c < image.Components.Count; c++)
        {
            if (!image.Components[c].Coefficients.AsSpan().SequenceEqual(again.Components[c].Coefficients))
            {
                Rewritten.Add($"{name}: component {c}'s coefficients differ once written again");
                if (Folder is not null)
                {
                    File.WriteAllBytes(Path.Combine(Folder, name + ".differs.jpg"), data);
                }

                return;
            }
        }

        Interlocked.Increment(ref Decoded);
        if (Folder is not null)
        {
            File.WriteAllBytes(Path.Combine(Folder, name + ".jpg"), data);
            File.WriteAllBytes(Path.Combine(Folder, name + ".raw"), samples);
            File.WriteAllBytes(Path.Combine(Folder, name + ".rewritten"), written);
        }
    }
}

internal static class Forms
{
    public static int Files;
    public static int Fields;
    public static int LeftToViewers;
}

internal static class Faxes
{
    public static string? Folder;
    public static int Images, Decoded, Damaged, Short;
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Refused = new();

    // An image whose last filter is CCITTFaxDecode: its decoded data is the fax data; its parameters those of that filter.
    public static PdfDictionary? Parameters(PdfStream stream, PdfDocument document, out bool fax)
    {
        fax = false;
        if (document.Objects.Resolve<PdfName>(stream.Dictionary["Subtype"])?.Value != "Image")
        {
            return null;
        }

        PdfObject? filter = document.Objects.Resolve<PdfObject>(stream.Dictionary["Filter"]);
        int last = filter is PdfArray array ? array.Count - 1 : 0;
        PdfName? name = filter switch
        {
            PdfName single => single,
            PdfArray filters when filters.Count > 0 => document.Objects.Resolve<PdfName>(filters[^1]),
            _ => null,
        };
        fax = name?.Value is "CCITTFaxDecode" or "CCF";
        return document.Objects.Resolve<PdfObject>(stream.Dictionary["DecodeParms"]) switch
        {
            PdfDictionary single => single,
            PdfArray parameters when last < parameters.Count => document.Objects.Resolve<PdfDictionary>(parameters[last]),
            _ => null,
        };
    }

    public static void Check(byte[] data, PdfStream stream, PdfDocument document, string name)
    {
        PdfDictionary? dictionary = Parameters(stream, document, out _);
        Interlocked.Increment(ref Images);
        var parameters = PdfOmnibus.Images.Ccitt.CcittFaxParameters.From(dictionary, document.Objects);
        int height = document.Objects.Resolve<PdfNumber>(stream.Dictionary["Height"]) is { } h ? (int)h.ToDouble() : 0;
        byte[] samples;
        PdfOmnibus.Images.Ccitt.CcittFaxDecoding decoding;
        try
        {
            samples = PdfOmnibus.Images.Ccitt.CcittFaxDecoder.Decode(data, parameters with { DamagedRowsBeforeError = 0 }, out decoding, height > 0 ? height : int.MaxValue);
        }
        catch (NotSupportedException e)
        {
            Refused.AddOrUpdate(e.Message, 1, (_, n) => n + 1);
            Console.WriteLine($"CCITT    {name}: refused ({e.Message}) {parameters}");
            return;
        }
        catch (FormatException e)
        {
            Interlocked.Increment(ref Damaged);
            Console.WriteLine($"CCITT    {name}: damaged ({e.Message}) {parameters}");
            Keep(name, data, parameters, height, null);
            return;
        }

        Interlocked.Increment(ref Decoded);
        // What redaction refuses, as viewers show it differently (docs/research/ccitt-redaction.md, section 9.2).
        if (decoding.Rows < height || decoding.RowsWithoutEndOfLine > 0 || decoding.EndsOfLineOffByte > 0)
        {
            Interlocked.Increment(ref Short);
            Console.WriteLine($"CCITT    {name}: {decoding} with /Height {height}, which viewers show differently {parameters}");
        }

        Keep(name, data, parameters, height, samples);
    }

    // With --ccitt, each image's data (<name>.bin), parameters and height (.json) and the samples PdfOmnibus decoded (.raw),
    // for tools/corpus/compare_ccitt.py.
    private static void Keep(string name, byte[] data, PdfOmnibus.Images.Ccitt.CcittFaxParameters parameters, int height, byte[]? samples)
    {
        if (Folder is null)
        {
            return;
        }

        File.WriteAllBytes(Path.Combine(Folder, name + ".bin"), data);
        File.WriteAllText(Path.Combine(Folder, name + ".json"), JsonSerializer.Serialize(new
        {
            parameters.K,
            parameters.EndOfLine,
            parameters.EncodedByteAlign,
            parameters.Columns,
            parameters.Rows,
            parameters.EndOfBlock,
            parameters.BlackIs1,
            parameters.DamagedRowsBeforeError,
            Height = height,
        }));
        if (samples is not null)
        {
            File.WriteAllBytes(Path.Combine(Folder, name + ".raw"), samples);
        }
    }
}

internal static class Jbig2s
{
    public static string? Folder;
    public static int Images, Decoded, Damaged, Differing;
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Refused = new();

    // An image whose last filter is JBIG2Decode; its /JBIG2Globals, decoded.
    public static bool IsJbig2(PdfStream stream, PdfDocument document, out byte[]? globals)
    {
        globals = null;
        if (document.Objects.Resolve<PdfName>(stream.Dictionary["Subtype"])?.Value != "Image")
        {
            return false;
        }

        PdfObject? filter = document.Objects.Resolve<PdfObject>(stream.Dictionary["Filter"]);
        int last = filter is PdfArray array ? array.Count - 1 : 0;
        string? name = filter switch
        {
            PdfName single => single.Value,
            PdfArray filters when filters.Count > 0 => document.Objects.Resolve<PdfName>(filters[^1])?.Value,
            _ => null,
        };
        if (name != "JBIG2Decode")
        {
            return false;
        }

        PdfDictionary? parameters = document.Objects.Resolve<PdfObject>(stream.Dictionary["DecodeParms"]) switch
        {
            PdfDictionary single => single,
            PdfArray all when last < all.Count => document.Objects.Resolve<PdfDictionary>(all[last]),
            _ => null,
        };
        globals = document.Objects.Resolve<PdfStream>(parameters?["JBIG2Globals"])?.GetDecodedData();
        return true;
    }

    public static void Check(byte[] data, byte[]? globals, PdfStream stream, PdfDocument document, string name)
    {
        Interlocked.Increment(ref Images);
        int width = document.Objects.Resolve<PdfNumber>(stream.Dictionary["Width"]) is { } w ? (int)w.ToDouble() : 0;
        int height = document.Objects.Resolve<PdfNumber>(stream.Dictionary["Height"]) is { } h ? (int)h.ToDouble() : 0;
        PdfOmnibus.Images.Jbig2.Jbig2Bitmap page;
        PdfOmnibus.Images.Jbig2.Jbig2Decoding decoding;
        try
        {
            page = PdfOmnibus.Images.Jbig2.Jbig2Decoder.Decode(globals, data, out decoding);
        }
        catch (NotSupportedException e)
        {
            Refused.AddOrUpdate(e.Message, 1, (_, n) => n + 1);
            Keep(name, data, globals, width, height, null, []);
            return;
        }
        catch (FormatException e)
        {
            Interlocked.Increment(ref Damaged);
            Console.WriteLine($"JBIG2    {name}: damaged ({e.Message})");
            Keep(name, data, globals, width, height, null, []);
            return;
        }

        Interlocked.Increment(ref Decoded);
        if (decoding.Differences.Count > 0 || page.Width != width || page.Height != height)
        {
            Interlocked.Increment(ref Differing); // what redaction refuses, as viewers show it differently
        }

        if (page.Width != width || page.Height != height)
        {
            Console.WriteLine($"JBIG2    {name}: the page is {page.Width} by {page.Height}, the image {width} by {height}");
        }

        Keep(name, data, globals, width, height, PdfOmnibus.Images.Jbig2.Jbig2Decoder.Samples(page), decoding.Differences);
    }

    // With --jbig2, each image's data (<name>.jb2), its globals (.globals.jb2), its size and what PdfOmnibus found viewers
    // read differently (.json), and the samples PdfOmnibus decoded (.raw), for tools/corpus/compare_jbig2.py.
    private static void Keep(string name, byte[] data, byte[]? globals, int width, int height, byte[]? samples, IReadOnlyList<string> differences)
    {
        if (Folder is null)
        {
            return;
        }

        File.WriteAllBytes(Path.Combine(Folder, name + ".jb2"), data);
        if (globals is not null)
        {
            File.WriteAllBytes(Path.Combine(Folder, name + ".globals.jb2"), globals);
        }

        File.WriteAllText(Path.Combine(Folder, name + ".json"), JsonSerializer.Serialize(new { Width = width, Height = height, Differences = differences }));
        if (samples is not null)
        {
            File.WriteAllBytes(Path.Combine(Folder, name + ".raw"), samples);
        }
    }
}

internal static class Jpxs
{
    public static string? Folder;
    public static int Images, Decoded, Damaged, Differing, Cleared, Lossy;
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Refused = new(), Removed = new();

    // An image whose last filter is JPXDecode.
    public static bool IsJpx(PdfStream stream, PdfDocument document)
    {
        if (document.Objects.Resolve<PdfName>(stream.Dictionary["Subtype"])?.Value != "Image")
        {
            return false;
        }

        return document.Objects.Resolve<PdfObject>(stream.Dictionary["Filter"]) switch
        {
            PdfName single => single.Value == "JPXDecode",
            PdfArray filters when filters.Count > 0 => document.Objects.Resolve<PdfName>(filters[^1])?.Value == "JPXDecode",
            _ => false,
        };
    }

    public static void Check(byte[] data, PdfStream stream, PdfDocument document, string name)
    {
        Interlocked.Increment(ref Images);
        PdfOmnibus.Images.Jpx.JpxImage image;
        PdfOmnibus.Images.Jpx.JpxDecoding decoding;
        try
        {
            image = PdfOmnibus.Images.Jpx.JpxDecoder.Decode(data, out decoding);
        }
        catch (NotSupportedException e)
        {
            Refused.AddOrUpdate(e.Message, 1, (_, n) => n + 1);
            Keep(name, data, null, []);
            return;
        }
        catch (FormatException e)
        {
            Interlocked.Increment(ref Damaged);
            Console.WriteLine($"JPX      {name}: damaged ({e.Message})");
            Keep(name, data, null, []);
            return;
        }

        Interlocked.Increment(ref Decoded);
        if (decoding.Differences.Count > 0)
        {
            Interlocked.Increment(ref Differing);
            Console.WriteLine($"JPX      {name}: {string.Join("; ", decoding.Differences)}");
        }

        Keep(name, data, image, decoding.Differences);

        // A band across the middle of the image, a tenth of its height, redacted.
        var band = new PdfOmnibus.Redaction.RedactedArea([(0.0, 0.45), (1.0, 0.45), (1.0, 0.55), (0.0, 0.55)]);
        PdfStream? cleared = PdfOmnibus.Redaction.ImageRedaction.Clear(stream, document.Objects, PdfOmnibus.Reading.Matrix.Identity, [band],
            PdfOmnibus.Redaction.ImagePolicy.Default, out string? reason, out string? notice);
        if (cleared is null)
        {
            Removed.AddOrUpdate(reason ?? "no reason", 1, (_, n) => n + 1);
            Console.WriteLine($"JPX      {name}: removed whole, as {reason}");
            return;
        }

        Interlocked.Increment(ref Cleared);
        if (notice is not null)
        {
            Interlocked.Increment(ref Lossy);
        }
    }

    // With --jpx, each image's data (<name>.jpx), its components and what PdfOmnibus read past (.json), and each component's
    // samples in turn as 32-bit little-endian integers (.raw), for tools/corpus/compare_jpx.py.
    private static void Keep(string name, byte[] data, PdfOmnibus.Images.Jpx.JpxImage? image, IReadOnlyList<string> differences)
    {
        if (Folder is null)
        {
            return;
        }

        File.WriteAllBytes(Path.Combine(Folder, name + ".jpx"), data);
        File.WriteAllText(Path.Combine(Folder, name + ".json"), JsonSerializer.Serialize(new
        {
            Decoded = image is not null,
            Components = image?.Components.Select(c => new { c.Width, c.Height, c.Precision, c.Signed, c.Dx, c.Dy }),
            Differences = differences,
        }));
        if (image is not null)
        {
            using var raw = File.Create(Path.Combine(Folder, name + ".raw"));
            foreach (var component in image.Components)
            {
                raw.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(component.Samples.AsSpan()));
            }
        }
    }
}
