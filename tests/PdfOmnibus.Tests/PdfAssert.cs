using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PdfOmnibus.Tests;

/// <summary>
/// Saves documents and checks the structure every PDF file must have (ISO 32000-1, 7.5):
/// header, objects at the offsets the xref table claims, stream lengths, trailer, startxref,
/// and references that point at existing objects. Every test that saves a PDF goes through here.
/// </summary>
internal static class PdfAssert
{
    /// <summary>Saves the document, checks its structure and returns the file as text (one char per byte).</summary>
    public static string SaveAndCheck(PdfDocument document)
    {
        using var buffer = new MemoryStream();
        document.Save(buffer);
        return CheckStructure(buffer.ToArray());
    }

    /// <summary>Checks a PDF file on disk and returns it as text.</summary>
    public static string CheckFile(string path) => CheckStructure(File.ReadAllBytes(path));

    /// <summary>Checks the file structure and returns the file as text (Latin-1: one char per byte).</summary>
    public static string CheckStructure(byte[] bytes)
    {
        string pdf = Encoding.Latin1.GetString(bytes);
        Check(pdf.StartsWith("%PDF-1.", StringComparison.Ordinal), "The file must start with a %PDF-1.x header (7.5.2).");
        Check(pdf.EndsWith("%%EOF\n", StringComparison.Ordinal), "The file must end with %%EOF (7.5.5).");

        int xrefOffset = ReadStartxref(pdf);
        Check(At(pdf, xrefOffset, "xref\n"), $"startxref says {xrefOffset}, but the xref keyword isn't there (7.5.5).");

        Dictionary<int, int> offsets = ReadXrefTable(pdf, xrefOffset, out int trailerOffset);
        var starts = offsets.Values.Order().Append(xrefOffset).ToList();
        foreach (var (number, offset) in offsets)
        {
            Check(At(pdf, offset, $"{number} 0 obj\n"),
                $"xref entry {number} points at byte {offset}, but object {number} doesn't start there (7.5.4).");
            int end = starts[starts.IndexOf(offset) + 1];
            CheckStreamLength(pdf[offset..end], number);
        }

        CheckTrailer(pdf[trailerOffset..], offsets);
        CheckReferences(pdf, offsets);
        return pdf;
    }

    private static int ReadStartxref(string pdf)
    {
        Match match = Regex.Match(pdf, @"startxref\n(\d+)\n%%EOF\n$");
        Check(match.Success, "The file must end with startxref, a byte offset and %%EOF (7.5.5).");
        return int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    // Returns object number -> byte offset for every in-use entry.
    private static Dictionary<int, int> ReadXrefTable(string pdf, int xrefOffset, out int trailerOffset)
    {
        var offsets = new Dictionary<int, int>();
        int position = xrefOffset + "xref\n".Length;
        while (!At(pdf, position, "trailer"))
        {
            // Subsection header: first object number and entry count.
            int lineEnd = pdf.IndexOf('\n', position);
            string[] header = pdf[position..lineEnd].Split(' ');
            int first = int.Parse(header[0], CultureInfo.InvariantCulture);
            int count = int.Parse(header[1], CultureInfo.InvariantCulture);
            position = lineEnd + 1;

            for (int i = 0; i < count; i++, position += 20)
            {
                int number = first + i;
                string entry = pdf.Substring(position, 20);
                Check(entry[18..] is "\r\n" or " \n" or " \r", $"xref entry {number} must be exactly 20 bytes (7.5.4).");
                if (number == 0)
                {
                    // The head of the free list: it points to the first free object, or to 0 when there is none.
                    Check(entry[10..18] == " 65535 f" && entry[..10].All(char.IsAsciiDigit),
                        "xref entry 0 must be the head of the free list: nnnnnnnnnn 65535 f (7.5.4).");
                }
                else if (entry[17] == 'n')
                {
                    offsets[number] = int.Parse(entry[..10], CultureInfo.InvariantCulture);
                }
            }
        }

        trailerOffset = position;
        return offsets;
    }

    // /Length must equal the bytes between "stream\n" and "\nendstream" (7.3.8.2).
    private static void CheckStreamLength(string obj, int number)
    {
        int keyword = obj.IndexOf(">>\nstream\n", StringComparison.Ordinal);
        if (keyword < 0)
        {
            return;
        }

        Match length = Regex.Match(obj[..keyword], @"/Length (\d+)");
        Check(length.Success, $"Stream object {number} has no direct /Length (7.3.8.2).");

        int dataStart = keyword + ">>\nstream\n".Length;
        int dataEnd = obj.LastIndexOf("\nendstream", StringComparison.Ordinal);
        int declared = int.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture);
        Check(declared == dataEnd - dataStart,
            $"Stream object {number} says /Length {declared}, but holds {dataEnd - dataStart} bytes (7.3.8.2).");
    }

    private static void CheckTrailer(string trailer, Dictionary<int, int> offsets)
    {
        int size = offsets.Keys.DefaultIfEmpty(0).Max() + 1;
        Check(trailer.Contains($"/Size {size}", StringComparison.Ordinal),
            $"The trailer's /Size must be {size}, one more than the highest object number (7.5.5).");

        Match root = Regex.Match(trailer, @"/Root (\d+) 0 R");
        Check(root.Success && offsets.ContainsKey(int.Parse(root.Groups[1].Value, CultureInfo.InvariantCulture)),
            "The trailer's /Root must point at an object in the xref table (7.5.5).");
    }

    // Every "N G R" outside stream data must point at an object in the xref table.
    private static void CheckReferences(string pdf, Dictionary<int, int> offsets)
    {
        string withoutStreamData = Regex.Replace(pdf, @"\nstream\n.*?\nendstream", "", RegexOptions.Singleline);
        foreach (Match reference in Regex.Matches(withoutStreamData, @"\b(\d+) 0 R\b"))
        {
            int number = int.Parse(reference.Groups[1].Value, CultureInfo.InvariantCulture);
            Check(offsets.ContainsKey(number), $"Reference {number} 0 R points at an object that isn't in the xref table.");
        }
    }

    private static bool At(string pdf, int offset, string expected) =>
        offset >= 0 && offset <= pdf.Length && pdf.AsSpan(offset).StartsWith(expected, StringComparison.Ordinal);

    private static void Check(bool condition, string message) => Assert.True(condition, message);
}
