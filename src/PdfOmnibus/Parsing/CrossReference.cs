using PdfOmnibus.Objects;

namespace PdfOmnibus.Parsing;

/// <summary>Where an object is: nowhere (free), at a byte offset, or inside an object stream.</summary>
internal enum XrefKind : byte
{
    Free,
    Offset,
    InObjectStream,
}

/// <summary>One cross-reference entry.</summary>
/// <param name="Kind">Free, at an offset, or in an object stream.</param>
/// <param name="Value">The byte offset, or the object stream's number.</param>
/// <param name="Generation">The generation number, or the object's index in its object stream.</param>
internal readonly record struct XrefEntry(XrefKind Kind, long Value, int Generation);

/// <summary>
/// The cross-reference information of a file: where every object starts, and the trailer
/// (ISO 32000-1, 7.5.4, 7.5.5, 7.5.6, 7.5.8).
/// </summary>
/// <remarks>
/// <para>A reader starts at the end: the last <c>startxref</c> gives the offset of the newest section.
/// A section is a classic table (<c>xref</c>, then subsections of <c>offset generation n|f</c>, then
/// <c>trailer</c>) or, since PDF 1.5, a cross-reference stream whose dictionary is the trailer.</para>
/// <para>Each incremental update appends a section whose trailer's /Prev points to the one before, so the
/// newest entry for an object wins. A hybrid file's table also points with /XRefStm to a stream listing
/// objects older readers shouldn't see; its entries come after the table's and before /Prev's.</para>
/// </remarks>
internal sealed class CrossReference
{
    private static readonly byte[] StartXref = "startxref"u8.ToArray();

    // Keys that describe a section (its links and, for a stream, its encoding), not the document.
    private static readonly HashSet<string> SectionKeys =
        ["Prev", "XRefStm", "Type", "W", "Index", "Length", "Filter", "DecodeParms", "F", "FFilter", "FDecodeParms", "DL"];

    private readonly Dictionary<int, XrefEntry> _entries = [];

    // Reading one section alone: the numbers it lists twice, and where it ends.
    private List<int>? _duplicates;
    private int _end;

    private CrossReference(PdfDictionary trailer) => Trailer = trailer;

    /// <summary>
    /// One section by itself, for checking a file's revisions: its entries, the object numbers it lists more than
    /// once (7.5.4 allows one entry each), its trailer, and where it ends (after the trailer or after "endobj").
    /// </summary>
    /// <exception cref="PdfParseException">No table or stream there.</exception>
    internal static (IReadOnlyDictionary<int, XrefEntry> Entries, IReadOnlyList<int> Duplicates, PdfDictionary Trailer, int End) ReadAlone(ReadOnlyMemory<byte> data, int position)
    {
        var section = new CrossReference([]) { _duplicates = [] };
        PdfDictionary trailer = section.ReadSection(data, position);
        return (section._entries, section._duplicates, trailer, section._end);
    }

    /// <summary>The newest entry for each object number.</summary>
    public IReadOnlyDictionary<int, XrefEntry> Entries => _entries;

    /// <summary>
    /// The newest trailer, with entries only older trailers have added (/Root, /Info, /ID, /Size ...). Keys about
    /// the sections themselves (/Prev, /XRefStm, and a stream's /Type, /W, /Index, /Length, /Filter ...) are left out.
    /// </summary>
    public PdfDictionary Trailer { get; }

    /// <summary>
    /// How many sections were read: 1, plus one per incremental update and hybrid stream. For a scanned file,
    /// how many trailers and cross-reference streams the scan found.
    /// </summary>
    public int Sections { get; private set; }

    /// <summary>Where the newest section starts, as startxref says: an incremental update points back to it with /Prev. -1 for a scanned file.</summary>
    public long NewestSection { get; private init; } = -1;

    /// <summary>Whether the newest section is a cross-reference stream: an update to such a file adds one too.</summary>
    public bool NewestIsStream { get; private init; }

    /// <exception cref="PdfParseException">No startxref, or a section that isn't a table or a stream.</exception>
    public static CrossReference Read(ReadOnlyMemory<byte> data)
    {
        int startxref = data.Span.LastIndexOf(StartXref);
        if (startxref < 0)
        {
            throw new PdfParseException("No \"startxref\" in the file", data.Length);
        }

        var lexer = new PdfLexer(data) { Position = startxref + StartXref.Length };
        Token offset = lexer.Next();
        if (offset.Kind != TokenKind.Integer || offset.Integer < 0 || offset.Integer >= data.Length)
        {
            throw new PdfParseException("\"startxref\" is not followed by an offset in the file", startxref);
        }

        var result = new CrossReference([]) { NewestSection = offset.Integer, NewestIsStream = new PdfLexer(data) { Position = (int)offset.Integer }.Next().Kind == TokenKind.Integer };
        var visited = new HashSet<long>();
        for (long? section = offset.Integer; section is long position && visited.Add(position);)
        {
            PdfDictionary trailer = result.ReadSection(data, (int)position);

            // A hybrid file's /XRefStm comes after the table's own entries, before the older sections.
            if (trailer["XRefStm"] is PdfInteger { Value: >= 0 } stream && stream.Value < data.Length && visited.Add(stream.Value))
            {
                result.ReadSection(data, (int)stream.Value);
            }

            foreach (var (key, value) in trailer)
            {
                if (!SectionKeys.Contains(key.Value) && result.Trailer[key] is null)
                {
                    result.Trailer[key] = value;
                }
            }

            section = trailer["Prev"] is PdfNumber { } previous && previous.ToDouble() is >= 0 and var prev && prev < data.Length ? (long)prev : null;
        }

        return result;
    }

    // Reads the table or stream at position, keeping only entries no newer section has given.
    private PdfDictionary ReadSection(ReadOnlyMemory<byte> data, int position)
    {
        Sections++;
        var lexer = new PdfLexer(data) { Position = position };
        Token first = lexer.Next();
        if (first is { Kind: TokenKind.Keyword, Text: "xref" })
        {
            return ReadTable(data, lexer);
        }

        if (first.Kind == TokenKind.Integer)
        {
            return ReadStream(data, position);
        }

        throw new PdfParseException("No cross-reference table or stream where the file says one starts", position);
    }

    // xref, then subsections "first count" with count entries "offset generation n|f", then trailer << ... >>.
    private PdfDictionary ReadTable(ReadOnlyMemory<byte> data, PdfLexer lexer)
    {
        while (true)
        {
            Token token = lexer.Next();
            if (token is { Kind: TokenKind.Keyword, Text: "trailer" })
            {
                var parser = new PdfParser(data) { Position = lexer.Position };
                PdfDictionary trailer = parser.ParseObject() as PdfDictionary
                    ?? throw new PdfParseException("The trailer is not a dictionary", lexer.Position);
                _end = parser.Position;
                return trailer;
            }

            Token count = lexer.Next();
            if (token.Kind != TokenKind.Integer || count.Kind != TokenKind.Integer || token.Integer < 0 || count.Integer < 0)
            {
                throw new PdfParseException("Expected a subsection \"first count\" or \"trailer\"", token.Position);
            }

            for (long i = 0; i < count.Integer; i++)
            {
                Token offset = lexer.Next(), generation = lexer.Next(), kind = lexer.Next();
                if (offset.Kind != TokenKind.Integer || generation.Kind != TokenKind.Integer || kind is not { Kind: TokenKind.Keyword, Text: "n" or "f" })
                {
                    throw new PdfParseException("Expected a cross-reference entry \"offset generation n|f\"", offset.Position);
                }

                Add((int)(token.Integer + i), new XrefEntry(kind.Text == "n" ? XrefKind.Offset : XrefKind.Free, offset.Integer, (int)generation.Integer));
            }
        }
    }

    // A cross-reference stream (7.5.8): rows of /W byte widths (type, field 2, field 3), for the object
    // numbers /Index lists in pairs "first count" (default: 0 to /Size).
    private PdfDictionary ReadStream(ReadOnlyMemory<byte> data, int position)
    {
        var parser = new PdfParser(data);
        var (_, value) = parser.ParseIndirectObject(position);
        _end = parser.Position;
        if (value is not PdfStream { Dictionary: var dictionary } stream || dictionary["Type"] is not PdfName { Value: "XRef" })
        {
            throw new PdfParseException("The object where the cross-reference should be is not an /XRef stream", position);
        }

        if (dictionary["W"] is not PdfArray { Count: 3 } widths || widths.Any(w => w is not PdfInteger { Value: >= 0 and <= 8 }))
        {
            throw new PdfParseException("A cross-reference stream needs /W with three widths", position);
        }

        int[] w = [.. widths.Select(width => (int)((PdfInteger)width).Value)];
        long size = dictionary["Size"] is PdfInteger { } s ? s.Value : 0;
        long[] index = dictionary["Index"] is PdfArray array && array.Count % 2 == 0 && array.All(i => i is PdfInteger)
            ? [.. array.Select(i => ((PdfInteger)i).Value)]
            : [0, size];

        byte[] rows = stream.GetDecodedData();
        int rowLength = w.Sum(), row = 0;
        for (int pair = 0; pair < index.Length; pair += 2)
        {
            for (long i = 0; i < index[pair + 1] && (row + 1) * rowLength <= rows.Length; i++, row++)
            {
                ReadOnlySpan<byte> fields = rows.AsSpan(row * rowLength, rowLength);
                long type = w[0] == 0 ? 1 : Field(fields[..w[0]]); // without a type field, every entry is in use
                long second = Field(fields.Slice(w[0], w[1]));
                long third = Field(fields.Slice(w[0] + w[1], w[2]));
                int number = (int)(index[pair] + i);
                switch (type)
                {
                    case 0: Add(number, new XrefEntry(XrefKind.Free, second, (int)third)); break;
                    case 1: Add(number, new XrefEntry(XrefKind.Offset, second, (int)third)); break;
                    case 2: Add(number, new XrefEntry(XrefKind.InObjectStream, second, (int)third)); break;
                    default: break; // other types are references to nothing: ignore them (7.5.8.3)
                }
            }
        }

        return dictionary;
    }

    private static long Field(ReadOnlySpan<byte> bytes)
    {
        long value = 0;
        foreach (byte b in bytes)
        {
            value = (value << 8) | b;
        }

        return value;
    }

    // The newest section wins. Numbers above Annex C's limit of 8,388,607 indirect objects come from damage,
    // and would make the table absurdly large: they are ignored.
    private void Add(int number, XrefEntry entry)
    {
        if (number is >= 0 and <= MaxObjectNumber && !_entries.TryAdd(number, entry))
        {
            _duplicates?.Add(number);
        }
    }

    private const int MaxObjectNumber = 8_388_607;

    // ---------------------------------------------------------------- repair

    /// <summary>
    /// The objects whose entry gives an offset where that object doesn't start: no <c>N G obj</c> with this
    /// number there. A file edited as text, or written by a broken tool, has them.
    /// </summary>
    public IEnumerable<int> Misplaced(ReadOnlyMemory<byte> data) =>
        _entries.Where(e => e.Value.Kind == XrefKind.Offset && !StartsObject(data, e.Value.Value, e.Key)).Select(e => e.Key).ToList();

    private static bool StartsObject(ReadOnlyMemory<byte> data, long offset, int number)
    {
        if (offset <= 0 || offset >= data.Length)
        {
            return false;
        }

        try
        {
            var lexer = new PdfLexer(data) { Position = (int)offset };
            Token first = lexer.Next(), second = lexer.Next(), keyword = lexer.Next();
            return first.Kind == TokenKind.Integer && first.Integer == number && second.Kind == TokenKind.Integer && keyword is { Kind: TokenKind.Keyword, Text: "obj" };
        }
        catch (PdfParseException)
        {
            return false;
        }
    }

    /// <summary>Takes the misplaced objects' entries from a scan, and adds the objects only the scan found.</summary>
    public void RepairFrom(CrossReference scanned, IEnumerable<int> misplaced)
    {
        foreach (int number in misplaced)
        {
            if (!scanned._entries.TryGetValue(number, out XrefEntry entry))
            {
                _entries.Remove(number); // nowhere in the file: references to it mean null
                continue;
            }

            _entries[number] = entry;
        }

        foreach (var (number, entry) in scanned._entries)
        {
            _entries.TryAdd(number, entry);
        }
    }

    /// <summary>Whether the trailer's /Root is a reference to an object the cross-reference lists.</summary>
    public bool HasUsableRoot => IsUsableRoot(Trailer["Root"], _entries);

    // A catalog given inline (broken, but readable), or a reference to an object in use.
    private static bool IsUsableRoot(PdfObject? root, Dictionary<int, XrefEntry> entries) => root is PdfDictionary
        || (root is PdfReference reference && entries.TryGetValue(reference.ObjectNumber, out XrefEntry entry) && entry.Kind != XrefKind.Free);

    /// <summary>Uses the scan's /Root, and the entry it needs, when this trailer has none that leads anywhere.</summary>
    public bool RepairRoot(CrossReference scanned)
    {
        if (HasUsableRoot || !scanned.HasUsableRoot)
        {
            return false;
        }

        Trailer["Root"] = scanned.Trailer["Root"];
        if (scanned.Trailer["Root"] is PdfReference found)
        {
            _entries[found.ObjectNumber] = scanned._entries[found.ObjectNumber];
        }

        return true;
    }

    /// <summary>
    /// Rebuilds the cross-reference of a file whose own is missing or broken, the way viewers do: by scanning
    /// every byte for <c>N G obj</c>. A later copy of an object wins, as an incremental update's would. Stream
    /// data is skipped, so compressed bytes or an embedded PDF can't pass for objects. Object streams are
    /// read for the objects inside them. The trailer comes from every <c>trailer</c> and cross-reference stream
    /// found, newest first; without a /Root, the last catalog dictionary in the file becomes it.
    /// </summary>
    public static CrossReference Scan(ReadOnlyMemory<byte> data)
    {
        ReadOnlySpan<byte> bytes = data.Span;
        var objects = new Dictionary<int, (int Offset, int Generation)>();
        var streams = new List<(int Offset, int Number)>(); // objects that have a stream
        var trailers = new List<int>();                    // positions just after "trailer"
        (int Offset, int Number)? current = null;
        for (int i = 0; i < bytes.Length;)
        {
            int next = bytes[i..].IndexOfAny((byte)'o', (byte)'s', (byte)'t');
            if (next < 0)
            {
                break;
            }

            i += next;
            if (IsKeyword(bytes, i, "obj"u8) && ObjectHeader(bytes, i) is (int start, int number, int generation))
            {
                objects[number] = (start, generation);
                current = (start, number);
                i += 3;
            }
            else if (IsKeyword(bytes, i, "stream"u8) && i + 6 < bytes.Length && bytes[i + 6] is (byte)'\r' or (byte)'\n')
            {
                if (current is { } owner)
                {
                    streams.Add(owner);
                }

                int end = bytes[(i + 6)..].IndexOf("endstream"u8);
                if (end < 0)
                {
                    break; // the file ends inside this stream
                }

                i += 6 + end + "endstream".Length;
            }
            else if (IsKeyword(bytes, i, "trailer"u8))
            {
                trailers.Add(i + "trailer".Length);
                i += "trailer".Length;
            }
            else
            {
                i++;
            }
        }

        var result = new CrossReference([]);
        var foundAt = new Dictionary<int, int>(); // where each entry's object was found, so the newest wins
        foreach (var (number, (offset, generation)) in objects)
        {
            result._entries[number] = new XrefEntry(XrefKind.Offset, offset, generation);
            foundAt[number] = offset;
        }

        var candidates = new List<(int Position, PdfDictionary Trailer)>();
        foreach (int position in trailers)
        {
            if (Try(() => new PdfParser(data) { Position = position }.ParseObject()) is PdfDictionary trailer)
            {
                candidates.Add((position, trailer));
            }
        }

        foreach (var (offset, number) in streams)
        {
            if (Try(() => new PdfParser(data).ParseIndirectObject(offset).Value) is not PdfStream { Dictionary: var dictionary } stream)
            {
                continue;
            }

            if (dictionary["Type"] is PdfName { Value: "XRef" })
            {
                candidates.Add((offset, dictionary));
            }
            else if (dictionary["Type"] is PdfName { Value: "ObjStm" } && Try(() => ObjectResolver.ObjectStream.Read(stream)) is { } packed)
            {
                for (int index = 0; index < packed.Numbers.Length; index++)
                {
                    int packedNumber = packed.Numbers[index];
                    if (packedNumber is > 0 and <= MaxObjectNumber && (!foundAt.TryGetValue(packedNumber, out int at) || at < offset))
                    {
                        result._entries[packedNumber] = new XrefEntry(XrefKind.InObjectStream, number, index);
                        foundAt[packedNumber] = offset;
                    }
                }
            }
        }

        result.Sections = candidates.Count; // the trailers and cross-reference streams found
        foreach (var (_, trailer) in candidates.OrderByDescending(c => c.Position))
        {
            foreach (var (key, value) in trailer)
            {
                if (!SectionKeys.Contains(key.Value) && result.Trailer[key] is null)
                {
                    result.Trailer[key] = value;
                }
            }
        }

        if (!result.HasUsableRoot)
        {
            result.Trailer["Root"] = null;
            foreach (var (number, (offset, generation)) in objects.OrderByDescending(o => o.Value.Offset))
            {
                if (Try(() => new PdfParser(data).ParseIndirectObject(offset).Value) is PdfDictionary { } candidate && candidate["Type"] is PdfName { Value: "Catalog" })
                {
                    result.Trailer["Root"] = new PdfReference(number, generation);
                    break;
                }
            }
        }

        return result;
    }

    // A value, or null when the bytes there can't be parsed or decoded: a scan keeps what it can use.
    private static T? Try<T>(Func<T?> read)
        where T : class
    {
        try
        {
            return read();
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // A keyword at i: not part of a longer word or a name like /stream.
    private static bool IsKeyword(ReadOnlySpan<byte> bytes, int i, ReadOnlySpan<byte> keyword) =>
        bytes[i..].StartsWith(keyword)
        && (i == 0 || (IsSeparator(bytes[i - 1]) && bytes[i - 1] != '/'))
        && (i + keyword.Length == bytes.Length || IsSeparator(bytes[i + keyword.Length]));

    // "N G obj" ending at the "obj" at i: the object number, its generation, and where the number starts.
    private static (int Start, int Number, int Generation)? ObjectHeader(ReadOnlySpan<byte> bytes, int i)
    {
        int end = SkipBack(bytes, i, whitespace: true);
        int generationStart = SkipBack(bytes, end, whitespace: false);
        int numberEnd = SkipBack(bytes, generationStart, whitespace: true);
        int numberStart = SkipBack(bytes, numberEnd, whitespace: false);
        if (end == i || generationStart == end || numberEnd == generationStart || numberStart == numberEnd
            || (numberStart > 0 && !IsSeparator(bytes[numberStart - 1]))
            || !int.TryParse(bytes[generationStart..end], out int generation) || generation > 65535
            || !int.TryParse(bytes[numberStart..numberEnd], out int number) || number is <= 0 or > MaxObjectNumber)
        {
            return null;
        }

        return (numberStart, number, generation);
    }

    // Moves back from i over whitespace, or over digits: the start of that run.
    private static int SkipBack(ReadOnlySpan<byte> bytes, int i, bool whitespace)
    {
        while (i > 0 && (whitespace ? IsWhitespace(bytes[i - 1]) : bytes[i - 1] is >= (byte)'0' and <= (byte)'9'))
        {
            i--;
        }

        return i;
    }

    private static bool IsWhitespace(byte b) => b is 0 or (byte)'\t' or (byte)'\n' or (byte)'\f' or (byte)'\r' or (byte)' ';

    private static bool IsSeparator(byte b) => IsWhitespace(b) || b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';
}
