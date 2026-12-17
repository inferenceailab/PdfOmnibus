using System.Globalization;
using System.IO.Compression;
using System.Text;
using PdfOmnibus.Objects;

namespace PdfOmnibus.IO;

/// <summary>
/// Writes the four parts of a PDF file (ISO 32000-1, 7.5):
/// <list type="number">
/// <item>Header: <c>%PDF-1.7</c></item>
/// <item>Body: every indirect object, as <c>N 0 obj ... endobj</c></item>
/// <item>Cross-reference table: the byte offset of each object, so readers can jump straight to it</item>
/// <item>Trailer: where the document starts (/Root) and where the xref table is (startxref)</item>
/// </list>
/// A reader starts at the END of the file: it reads startxref, then the xref table, then /Root.
/// </summary>
/// <remarks>
/// With <c>compressStructure</c>, the file structure is compressed too (7.5.7, 7.5.8, PDF 1.5): every object
/// that isn't a stream goes into an object stream, and the cross-reference becomes a stream as well, whose
/// dictionary is the trailer. Files get smaller, especially ones with many small objects; text editors then
/// show little of them.
/// </remarks>
internal static class PdfFileWriter
{
    // A comment with 4 bytes above 127 right after the header (7.5.2). It tells
    // file transfer tools to treat the file as binary, so they don't change line endings.
    private static readonly byte[] BinaryMarker = [(byte)'%', 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n'];

    // Objects per object stream: readers decompress a whole stream to reach one object, so not too many.
    private const int ObjectsPerStream = 100;

    /// <param name="stream">Where the file goes.</param>
    /// <param name="objects">The objects, by number.</param>
    /// <param name="trailer">The trailer: /Root, /Info, /ID; /Size is set here.</param>
    /// <param name="compressStructure">Whether objects go into object streams, with a cross-reference stream (7.5.7, 7.5.8).</param>
    /// <param name="leaveOut">Object numbers not to write, such as the decrypted file's encryption dictionary.</param>
    /// <param name="encrypt">Turns an object into what is written for it: its encrypted copy, when the file is encrypted (7.6).</param>
    /// <param name="encryptionDictionary">The encryption dictionary's number: written plain, and never in an object stream.</param>
    /// <param name="version">The version the header declares.</param>
    public static void Write(Stream stream, PdfObjectTable objects, PdfDictionary trailer, bool compressStructure = false, ISet<int>? leaveOut = null,
        Func<PdfReference, PdfObject, PdfObject>? encrypt = null, int encryptionDictionary = -1, string version = "1.7")
    {
        var output = new PdfOutput(stream);

        // An opened file's object streams and cross-reference streams were structure, not content: their
        // objects are written on their own, and a new cross-reference follows.
        var entries = objects.Entries
            .Where(e => leaveOut?.Contains(e.Reference.ObjectNumber) != true)
            .Where(e => e.Value is not PdfStream { Dictionary: var dictionary } || dictionary["Type"] is not PdfName { Value: "ObjStm" or "XRef" })
            .ToList();

        // 1. Header: the version asked for, 1.7 by default, which already allows object and cross-reference streams
        // (they came with 1.5).
        output.Write($"%PDF-{version}\n");
        output.Write(BinaryMarker);
        if (compressStructure)
        {
            WriteCompressed(output, objects.Count, entries, trailer, encrypt, encryptionDictionary);
            return;
        }

        // 2. Body: remember where each object starts.
        var rows = new (int Type, long Field2, int Field3)[objects.Count];
        foreach (var (reference, value) in entries)
        {
            rows[reference.ObjectNumber] = (1, output.Position, reference.Generation);
            WriteIndirect(output, reference, reference.ObjectNumber == encryptionDictionary ? value : encrypt?.Invoke(reference, value) ?? value);
        }

        LinkFreeEntries(rows);

        // 3. Cross-reference table (7.5.4). Every entry is exactly 20 bytes,
        //    so a reader can find entry N at (start + N * 20) without parsing the others.
        long xrefOffset = output.Position;
        output.Write("xref\n");
        output.Write($"0 {PdfFormat.Integer(objects.Count)}\n");
        foreach (var (type, field2, field3) in rows)
        {
            output.Write($"{field2:D10} {field3:D5} {(type == 1 ? 'n' : 'f')}\r\n");
        }

        // 4. Trailer (7.5.5)
        trailer["Size"] = new PdfInteger(objects.Count);
        output.Write("trailer\n");
        trailer.WriteTo(output);
        output.Write($"\nstartxref\n{PdfFormat.Integer(xrefOffset)}\n%%EOF\n");
    }

    /// <summary>
    /// An incremental update (7.5.6): the original bytes as they were, then the changed and new objects, a
    /// cross-reference section listing only them (a stream when the original's newest section is one), and a
    /// trailer whose /Prev points to the original's newest section. Readers then take each object from the
    /// newest section that lists it.
    /// </summary>
    /// <param name="stream">Where the update goes: the original bytes first.</param>
    /// <param name="original">The file as it was opened.</param>
    /// <param name="changed">The new and changed objects.</param>
    /// <param name="trailer">The update's trailer.</param>
    /// <param name="previous">Where the original's newest cross-reference section starts: the update's /Prev.</param>
    /// <param name="asStream">Whether the update's section is a cross-reference stream.</param>
    /// <param name="size">One more than the highest object number, the update's included.</param>
    public static void WriteIncremental(Stream stream, ReadOnlyMemory<byte> original, List<(PdfReference Reference, PdfObject Value)> changed,
        PdfDictionary trailer, int size, long previous, bool asStream)
    {
        var output = new PdfOutput(stream);
        output.Write(original.Span);
        if (original.Length > 0 && original.Span[^1] is not ((byte)'\n' or (byte)'\r'))
        {
            output.Write("\n");
        }

        var rows = new SortedDictionary<int, (int Type, long Field2, int Field3)>();
        foreach (var (reference, value) in changed)
        {
            rows[reference.ObjectNumber] = (1, output.Position, reference.Generation);
            WriteIndirect(output, reference, value);
        }

        trailer["Prev"] = new PdfInteger(previous);
        long xrefOffset = output.Position;
        if (asStream)
        {
            // The stream lists itself too, under the number after every other.
            rows[size] = (1, xrefOffset, 0);
            int[] widths = [1, BytesFor(Math.Max(xrefOffset, size)), 2];
            int rowLength = widths.Sum();
            var table = new byte[rows.Count * rowLength];
            int row = 0;
            foreach (var (type, field2, field3) in rows.Values)
            {
                Span<byte> fields = table.AsSpan(row++ * rowLength, rowLength);
                fields[0] = (byte)type;
                Put(fields.Slice(1, widths[1]), field2);
                Put(fields.Slice(1 + widths[1], 2), field3);
            }

            var xref = new PdfStream(Deflate(PngUp(table, rowLength)));
            xref.Dictionary["Type"] = new PdfName("XRef");
            xref.Dictionary["Size"] = new PdfInteger(size + 1);
            xref.Dictionary["W"] = new PdfArray(widths.Select(w => (PdfObject)new PdfInteger(w)));
            xref.Dictionary["Index"] = new PdfArray(Runs(rows.Keys).SelectMany(run => new PdfObject[] { new PdfInteger(run.First), new PdfInteger(run.Count) }));
            foreach (var (key, value) in trailer)
            {
                xref.Dictionary[key] = value;
            }

            xref.Dictionary["Filter"] = new PdfName("FlateDecode");
            xref.Dictionary["DecodeParms"] = new PdfDictionary { ["Predictor"] = new PdfInteger(12), ["Columns"] = new PdfInteger(rowLength) };
            WriteIndirect(output, new PdfReference(size, 0), xref);
            output.Write($"startxref\n{PdfFormat.Integer(xrefOffset)}\n%%EOF\n");
            return;
        }

        // A table of subsections, one per run of consecutive numbers (7.5.4). Object 0 comes first, as in the
        // updates Acrobat writes: readers such as pypdf take a table that doesn't start at 0 for a misnumbered one.
        output.Write("xref\n0 1\n0000000000 65535 f\r\n");
        foreach (var (first, count) in Runs(rows.Keys))
        {
            output.Write($"{PdfFormat.Integer(first)} {PdfFormat.Integer(count)}\n");
            for (int number = first; number < first + count; number++)
            {
                output.Write($"{rows[number].Field2:D10} {rows[number].Field3:D5} n\r\n");
            }
        }

        trailer["Size"] = new PdfInteger(size);
        output.Write("trailer\n");
        trailer.WriteTo(output);
        output.Write($"\nstartxref\n{PdfFormat.Integer(xrefOffset)}\n%%EOF\n");
    }

    // Sorted numbers as runs of consecutive ones: 3 4 5 9 gives (3, 3) and (9, 1).
    private static List<(int First, int Count)> Runs(IEnumerable<int> numbers)
    {
        var runs = new List<(int First, int Count)>();
        foreach (int number in numbers)
        {
            if (runs.Count > 0 && runs[^1].First + runs[^1].Count == number)
            {
                runs[^1] = (runs[^1].First, runs[^1].Count + 1);
            }
            else
            {
                runs.Add((number, 1));
            }
        }

        return runs;
    }

    private static void WriteIndirect(PdfOutput output, PdfReference reference, PdfObject value)
    {
        output.Write($"{PdfFormat.Integer(reference.ObjectNumber)} {PdfFormat.Integer(reference.Generation)} obj\n");
        value.WriteTo(output);
        output.Write("\nendobj\n");
    }

    // Numbers no object uses are free entries, linked into a list (7.5.4): object 0 points to the first,
    // each to the next, the last back to 0. Object 0 keeps generation 65535 so it is never used.
    private static void LinkFreeEntries((int Type, long Field2, int Field3)[] rows)
    {
        int next = 0;
        for (int i = rows.Length - 1; i >= 0; i--)
        {
            if (rows[i].Type == 0)
            {
                rows[i] = (0, next, i == 0 ? 65535 : 0);
                next = i;
            }
        }
    }

    // The body as streams and object streams, then the cross-reference stream. The object streams and the
    // cross-reference stream get the numbers after the document's own, so saving again gives the same file.
    // Encrypted, the objects inside an object stream are written plain: the object stream is encrypted as a whole (7.5.7).
    private static void WriteCompressed(PdfOutput output, int count, List<(PdfReference Reference, PdfObject Value)> entries, PdfDictionary trailer,
        Func<PdfReference, PdfObject, PdfObject>? encrypt, int encryptionDictionary)
    {
        // Streams, objects of a later generation and the encryption dictionary can't go in an object stream (7.5.7).
        // A signature dictionary stays out too: signing fills in its /ByteRange and /Contents where they are written.
        bool Packable((PdfReference Reference, PdfObject Value) e) => e.Value is not PdfStream && e.Reference.Generation == 0 && e.Reference.ObjectNumber != encryptionDictionary
            && !(e.Value is PdfDictionary { } d && d["Type"] is PdfName { Value: "Sig" or "DocTimeStamp" });
        var packed = entries.Where(Packable).ToList();
        int streamCount = (packed.Count + ObjectsPerStream - 1) / ObjectsPerStream;
        int xrefNumber = count + streamCount;
        var rows = new (int Type, long Field2, int Field3)[xrefNumber + 1];

        foreach (var (reference, value) in entries.Where(e => !Packable(e)))
        {
            rows[reference.ObjectNumber] = (1, output.Position, reference.Generation);
            WriteIndirect(output, reference, reference.ObjectNumber == encryptionDictionary ? value : encrypt?.Invoke(reference, value) ?? value);
        }

        for (int s = 0; s < streamCount; s++)
        {
            int number = count + s;
            PdfStream objectStream = ObjectStream(packed.Skip(s * ObjectsPerStream).Take(ObjectsPerStream).ToList(), number, rows);
            rows[number] = (1, output.Position, 0);
            var reference = new PdfReference(number, 0);
            WriteIndirect(output, reference, encrypt?.Invoke(reference, objectStream) ?? objectStream);
        }

        // The cross-reference stream (7.5.8) lists itself too. Its fields are as wide as the largest value needs.
        long xrefOffset = output.Position;
        rows[xrefNumber] = (1, xrefOffset, 0);
        LinkFreeEntries(rows);
        int[] widths = [1, BytesFor(Math.Max(xrefOffset, xrefNumber)), 2];
        int rowLength = widths.Sum();
        var table = new byte[rows.Length * rowLength];
        for (int i = 0; i < rows.Length; i++)
        {
            Span<byte> row = table.AsSpan(i * rowLength, rowLength);
            row[0] = (byte)rows[i].Type;
            Put(row.Slice(1, widths[1]), rows[i].Field2);
            Put(row.Slice(1 + widths[1], 2), rows[i].Field3);
        }

        var xref = new PdfStream(Deflate(PngUp(table, rowLength)));
        xref.Dictionary["Type"] = new PdfName("XRef");
        xref.Dictionary["Size"] = new PdfInteger(rows.Length);
        xref.Dictionary["W"] = new PdfArray(widths.Select(w => (PdfObject)new PdfInteger(w)));
        foreach (var (key, value) in trailer)
        {
            xref.Dictionary[key] = value; // /Root, /Info, /ID: the stream's dictionary is the trailer
        }

        xref.Dictionary["Filter"] = new PdfName("FlateDecode");
        xref.Dictionary["DecodeParms"] = new PdfDictionary { ["Predictor"] = new PdfInteger(12), ["Columns"] = new PdfInteger(rowLength) };
        WriteIndirect(output, new PdfReference(xrefNumber, 0), xref);
        output.Write($"startxref\n{PdfFormat.Integer(xrefOffset)}\n%%EOF\n");
    }

    // An object stream (7.5.7): "number offset" pairs, then the objects, each without "obj" and "endobj".
    private static PdfStream ObjectStream(List<(PdfReference Reference, PdfObject Value)> chunk, int number, (int, long, int)[] rows)
    {
        using var body = new MemoryStream();
        var output = new PdfOutput(body);
        var header = new StringBuilder();
        for (int i = 0; i < chunk.Count; i++)
        {
            var (reference, value) = chunk[i];
            header.Append(CultureInfo.InvariantCulture, $"{reference.ObjectNumber} {output.Position} ");
            value.WriteTo(output);
            output.Write("\n");
            rows[reference.ObjectNumber] = (2, number, i);
        }

        byte[] first = Encoding.ASCII.GetBytes(header.ToString());
        var stream = new PdfStream([.. first, .. body.ToArray()]);
        stream.Dictionary["Type"] = new PdfName("ObjStm");
        stream.Dictionary["N"] = new PdfInteger(chunk.Count);
        stream.Dictionary["First"] = new PdfInteger(first.Length);
        stream.CompressFlate();
        return stream;
    }

    // The PNG "Up" filter on every row: each byte minus the one above it. Offsets in a cross-reference grow
    // slowly, so rows differ little from the row above, and Flate then compresses them well (7.4.4.4).
    private static byte[] PngUp(byte[] rows, int columns)
    {
        var filtered = new byte[rows.Length / columns * (columns + 1)];
        for (int r = 0, o = 0; r * columns < rows.Length; r++)
        {
            filtered[o++] = 2;
            for (int c = 0; c < columns; c++)
            {
                int i = (r * columns) + c;
                filtered[o++] = (byte)(rows[i] - (r > 0 ? rows[i - columns] : 0));
            }
        }

        return filtered;
    }

    private static byte[] Deflate(byte[] data)
    {
        using var buffer = new MemoryStream();
        using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return buffer.ToArray();
    }

    private static int BytesFor(long value)
    {
        int bytes = 1;
        while (value >= 1L << (8 * bytes))
        {
            bytes++;
        }

        return bytes;
    }

    // Big-endian, as wide as the field.
    private static void Put(Span<byte> field, long value)
    {
        for (int i = field.Length - 1; i >= 0; i--, value >>= 8)
        {
            field[i] = (byte)value;
        }
    }
}
