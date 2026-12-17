using System.Security.Cryptography;
using PdfOmnibus.Objects;

namespace PdfOmnibus.NetStandard.Tests;

/// <summary>The fixtures, and what .NET Framework lacks to look at them: hex and SHA-256 helpers.</summary>
internal static class Files
{
    public static string Path(params string[] parts) => System.IO.Path.Combine([AppContext.BaseDirectory, "Fixtures", .. parts]);

    public static byte[] Bytes(params string[] parts) => File.ReadAllBytes(Path(parts));

    public static string Sha256(byte[] data)
    {
        using var sha = SHA256.Create();
        return string.Concat(sha.ComputeHash(data).Select(b => b.ToString("x2")));
    }

    public static byte[] Saved(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    public static PdfDocument Reopened(PdfDocument document) => PdfDocument.Open(Saved(document), new PdfOpenOptions { Strict = true });

    /// <summary>The streams the pages reach, by object number: their contents, resources, fonts and images.</summary>
    public static Dictionary<int, PdfStream> Streams(PdfDocument document)
    {
        var streams = new Dictionary<int, PdfStream>();
        var seen = new HashSet<int>();
        void Walk(PdfObject? value)
        {
            switch (value)
            {
                case PdfReference reference when seen.Add(reference.ObjectNumber):
                    PdfObject resolved = document.Objects.Resolve(reference);
                    if (resolved is PdfStream found)
                    {
                        streams[reference.ObjectNumber] = found;
                    }

                    Walk(resolved);
                    break;
                case PdfStream stream:
                    Walk(stream.Dictionary);
                    break;
                case PdfDictionary dictionary:
                    foreach (KeyValuePair<PdfName, PdfObject> entry in dictionary.Where(e => e.Key.Value != "Parent"))
                    {
                        Walk(entry.Value);
                    }

                    break;
                case PdfArray array:
                    foreach (PdfObject item in array)
                    {
                        Walk(item);
                    }

                    break;
            }
        }

        foreach (PdfPage page in document.Pages)
        {
            Walk(page.Dictionary);
        }

        return streams;
    }
}
