using System.Text;
using PdfOmnibus.Annotations;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Redaction;

/// <summary>
/// The document around redacted pages: the cleanup the caller asked for (<see cref="RedactionCleanup"/>), then a
/// search of everything that stays (page text, strings, XMP and scripts) for the text that was removed, and the
/// warnings that tell what may still give it away.
/// </summary>
internal static class DocumentRedaction
{
    private const int MaxMatches = 50;
    private static readonly PdfString Redacted = PdfString.FromText("Redacted");

    public static void Clean(PdfDocument document, RedactionCleanup cleanup, RedactionReport report)
    {
        PdfObjectTable objects = document.Objects;
        if (cleanup.RemoveMetadata)
        {
            DocumentInfo info = document.Info;
            (info.Title, info.Author, info.Subject, info.Keywords, info.Creator, info.Producer) = (null, null, null, null, null, null);
            (info.CreationDate, info.ModificationDate) = (null, null);
            foreach (PdfName key in info.Dictionary.Select(entry => entry.Key).ToList())
            {
                info.Dictionary.Remove(key);
            }

            // The XMP packet goes now; a PDF/A file gets a new one at saving, built from the emptied information.
            document.Discard(document.Catalog["Metadata"]);
            document.Catalog.Remove("Metadata");
            if (document.PdfA == PdfAConformance.None)
            {
                document.IncludeXmpMetadata = false;
            }
        }

        if (cleanup.RemoveAttachments)
        {
            while (document.Attachments.Count > 0)
            {
                document.Attachments.Remove(document.Attachments[0].Name);
            }

            foreach (PdfPage page in document.Pages)
            {
                page.RemoveAnnotations(new HashSet<PdfDictionary>(page.Annotations.Where(a => a.Subtype == "FileAttachment").Select(a => a.Dictionary), ReferenceEqualityComparer.Instance));
            }

            // Associated files (ISO 32000-2, 14.13) need not appear in the name tree. An independently
            // referenced file specification can also keep its embedded streams reachable (7.11.4).
            foreach (PdfDictionary dictionary in Reachable(document).OfType<PdfDictionary>().ToList())
            {
                // Resource names are arbitrary. /AF may also name a color space, and /EF a font.
                if (objects.Resolve<PdfArray>(dictionary["AF"]) is { } files
                    && (files.Count == 0 || files.Any(item => objects.Resolve<PdfDictionary>(item) is { } spec && IsFileSpec(spec))))
                {
                    dictionary.Remove("AF");
                }

                if (objects.Resolve<PdfDictionary>(dictionary["EF"]) is not null && IsFileSpec(dictionary))
                {
                    dictionary.Remove("EF");
                    dictionary.Remove("RF");
                }
            }

            bool IsFileSpec(PdfDictionary spec) => objects.Resolve<PdfName>(spec["Type"])?.Value == "Filespec"
                || objects.Resolve<PdfString>(spec["F"]) is not null || objects.Resolve<PdfString>(spec["UF"]) is not null;
        }

        if (cleanup.RemoveJavaScript)
        {
            RemoveJavaScript(document);
        }

        if (cleanup.RedactBookmarkTitles && objects.Resolve<PdfDictionary>(document.Catalog["Outlines"]) is { } outlines)
        {
            List<string> terms = Terms(report);
            var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            for (var stack = new Stack<PdfDictionary?>([objects.Resolve<PdfDictionary>(outlines["First"])]); stack.Count > 0;)
            {
                if (stack.Pop() is not { } item || !visited.Add(item))
                {
                    continue;
                }

                if (objects.Resolve<PdfString>(item["Title"])?.ToText() is { } title && terms.Any(term => Holds(title, term)))
                {
                    item["Title"] = Redacted;
                    report.Warn("A bookmark whose title held removed text was retitled \"Redacted\".");
                }

                stack.Push(objects.Resolve<PdfDictionary>(item["Next"]));
                stack.Push(objects.Resolve<PdfDictionary>(item["First"]));
            }
        }
    }

    // Named scripts, JavaScript actions wherever they are, and additional actions, which run scripts at events.
    private static void RemoveJavaScript(PdfDocument document)
    {
        PdfObjectTable objects = document.Objects;
        bool IsScript(PdfObject? entry) => objects.Resolve<PdfDictionary>(entry) is { } action
            && objects.Resolve<PdfName>(action["S"])?.Value == "JavaScript";

        if (objects.Resolve<PdfDictionary>(document.Catalog["Names"]) is { } names)
        {
            document.Discard(names["JavaScript"]);
            names.Remove("JavaScript");
        }

        foreach (PdfDictionary dictionary in Reachable(document).OfType<PdfDictionary>().ToList())
        {
            if (dictionary.ContainsKey("AA"))
            {
                document.Discard(dictionary["AA"]);
                dictionary.Remove("AA");
            }

            foreach (string key in new[] { "A", "OpenAction", "Next" })
            {
                if (IsScript(dictionary[key]))
                {
                    document.Discard(dictionary[key]);
                    dictionary.Remove(key);
                }
                else if (key == "Next" && objects.Resolve<PdfArray>(dictionary[key]) is { } next)
                {
                    // An action's successors may be an ordered array (12.6.2, Table 193).
                    for (int i = next.Count - 1; i >= 0; i--)
                    {
                        if (IsScript(next[i]))
                        {
                            next.RemoveAt(i);
                        }
                    }

                    if (next.Count == 0)
                    {
                        dictionary.Remove(key);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Searches what stays for the removed text: each page's text, every string of every object the file keeps
    /// (titles, contents, values, names), XMP and scripts. Reports where it still is, and what else may give it away.
    /// </summary>
    public static void Search(PdfDocument document, RedactionReport report)
    {
        PdfObjectTable objects = document.Objects;
        List<string> terms = Terms(report);
        int matches = 0;

        // Each place once, with the longest of the terms it holds: "Ada Lovelace", not "Lovelace" too.
        void Look(string value, string where)
        {
            List<string> found = [.. terms.Where(term => Holds(value, term))];
            foreach (string term in found.Where(term => !found.Any(other => other.Length > term.Length && other.Contains(term, StringComparison.OrdinalIgnoreCase))))
            {
                if (++matches <= MaxMatches)
                {
                    report.Warn($"Removed text \"{term}\" is still in the document: {where}.");
                }
            }
        }

        for (int i = 0; i < document.Pages.Count && terms.Count > 0; i++)
        {
            Look(document.Pages[i].ExtractText(), $"the text of page {i + 1}");
        }

        var pages = new Dictionary<PdfDictionary, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < document.Pages.Count; i++)
        {
            pages[document.Pages[i].Dictionary] = i + 1;
        }

        foreach (var (value, where) in Strings(document, pages))
        {
            Look(value, where);
        }

        if (matches > MaxMatches)
        {
            report.Warn($"Removed text is still in the document in {matches - MaxMatches} more places.");
        }

        // Fonts that keep the shapes of removed glyphs because other text still uses them (9.9): re-subsetting isn't done.
        var reachable = new HashSet<PdfObject>(Reachable(document), ReferenceEqualityComparer.Instance);
        foreach (PdfDictionary font in report.FontsTouched.Where(reachable.Contains).Where(font => Embedded(font, objects)))
        {
            string name = objects.Resolve<PdfName>(font["BaseFont"])?.Value ?? "a Type 3 font";
            report.Warn($"The font {name} still holds the shapes of glyphs that were removed, as other text uses it.");
        }

        int signed = document.Form.Fields.OfType<Forms.PdfSignatureField>().Count(field => field.IsSigned);
        if (signed > 0)
        {
            report.Warn($"{signed} signature(s) no longer match the document: what they signed was changed.");
        }

        if (report.GlyphsRemoved > 0)
        {
            report.Warn("Each gap left in the text keeps the width of what was removed, as the overlay does: a width can tell one name from another (Bland et al., PoPETs 2023). Mark whole lines where that matters.");
        }
    }

    // The removed runs to look for: whole, and their words of four letters or more, without case.
    private static List<string> Terms(RedactionReport report) =>
        [.. report.RemovedText.Select(Normalized)
            .SelectMany(run => run.Split(' ').Where(word => word.Count(char.IsLetterOrDigit) >= 4).Append(run))
            .Where(term => term.Count(char.IsLetterOrDigit) >= 3)
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    private static bool Holds(string text, string term) => Normalized(text).Contains(term, StringComparison.OrdinalIgnoreCase);

    private static string Normalized(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // Every string the file keeps, with where it is; XMP and scripts, decoded. Page content, fonts and images are
    // left out: the text is searched in what the pages show instead.
    private static IEnumerable<(string Value, string Where)> Strings(PdfDocument document, Dictionary<PdfDictionary, int> pages)
    {
        PdfObjectTable objects = document.Objects;
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(PdfObject? Value, string Where, string Key)>();
        stack.Push((document.Catalog, "the catalog", ""));
        stack.Push((document.Info.Dictionary, "the document information", ""));
        while (stack.Count > 0)
        {
            var (item, where, key) = stack.Pop();
            PdfObject? value = objects.Resolve<PdfObject>(item);
            if (value is null || !visited.Add(value))
            {
                continue;
            }

            switch (value)
            {
                case PdfString text:
                    yield return (text.ToText(), where);
                    break;
                case PdfArray array:
                    for (int i = 0; i < array.Count; i++)
                    {
                        stack.Push((array[i], where, key));
                    }

                    break;
                case PdfStream stream when key == "JS" || objects.Resolve<PdfName>(stream.Dictionary["Type"])?.Value == "Metadata":
                    string? decoded = null;
                    try
                    {
                        decoded = Encoding.UTF8.GetString(stream.GetDecodedData());
                    }
                    catch (Exception e) when (e is FormatException or NotSupportedException)
                    {
                        // a stream that can't be decoded can't be searched
                    }

                    if (decoded is not null)
                    {
                        yield return (decoded, where);
                    }

                    break;
                case PdfStream:
                    break; // content, fonts, images, attachments: not text to search here
                case PdfDictionary dictionary:
                    string here = pages.TryGetValue(dictionary, out int number) ? $"page {number}" : where;
                    foreach (var (name, entry) in dictionary)
                    {
                        if (name.Value is not ("Parent" or "P" or "Prev" or "Last" or "Contents" or "Resources" or "Font" or "FontFile" or "FontFile2" or "FontFile3")
                            || (name.Value == "Contents" && objects.Resolve<PdfObject>(entry) is PdfString))
                        {
                            stack.Push((entry, $"{here} › /{name.Value}", name.Value));
                        }
                    }

                    break;
            }
        }
    }

    // A font that carries glyph shapes: an embedded program, or Type 3 procedures.
    private static bool Embedded(PdfDictionary font, PdfObjectTable objects)
    {
        if (objects.Resolve<PdfName>(font["Subtype"])?.Value == "Type3")
        {
            return true;
        }

        PdfDictionary? descendant = objects.Resolve<PdfDictionary>(objects.Resolve<PdfArray>(font["DescendantFonts"]) is { Count: > 0 } kids ? kids[0] : null);
        PdfDictionary? descriptor = objects.Resolve<PdfDictionary>((descendant ?? font)["FontDescriptor"]);
        return descriptor is not null && (descriptor.ContainsKey("FontFile") || descriptor.ContainsKey("FontFile2") || descriptor.ContainsKey("FontFile3"));
    }

    // Every object reachable from the catalog and the document information.
    private static IEnumerable<PdfObject> Reachable(PdfDocument document) =>
        document.Objects.Reachable(document.Catalog, document.Info.Dictionary);
}
