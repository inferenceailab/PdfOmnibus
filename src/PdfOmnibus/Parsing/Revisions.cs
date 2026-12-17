using PdfOmnibus.Objects;

namespace PdfOmnibus.Parsing;

/// <summary>One revision of a file: the original, or an incremental update (ISO 32000-1, 7.5.6).</summary>
/// <param name="Start">Where its bytes start: 0, or the end of the revision before.</param>
/// <param name="End">Just after its "%%EOF".</param>
/// <param name="EndOfLine">After the end-of-line marker that follows "%%EOF", if any: a signature may cover it.</param>
/// <param name="Entries">The cross-reference entries this revision itself lists.</param>
/// <param name="Sections">Where its cross-reference sections start.</param>
/// <param name="Earlier">
/// Its hybrid /XRefStm streams that lie in the bytes of revisions before it. Microsoft Word writes files this way: an
/// update of an empty table whose /XRefStm is a stream in the original. Sound as structure, but after a signature it
/// would bring entries from signed bytes into force, as the Hide-and-Replace shadow attack does.
/// </param>
internal sealed record Revision(int Start, int End, int EndOfLine, IReadOnlyDictionary<int, XrefEntry> Entries, IReadOnlyList<int> Sections, IReadOnlyList<int> Earlier);

/// <summary>
/// A file split into its revisions by its cross-reference structure, for checking signatures: which bytes each
/// signature covers, and what later updates changed.
/// </summary>
/// <remarks>
/// <para><b>From the end:</b> the last "startxref" names the newest section; each trailer's /Prev the one before.
/// A revision is its section (with a hybrid file's /XRefStm stream, and a linearized file's main section, whose
/// first-page section points forward to it), followed by "startxref", that section's offset and "%%EOF" at the start
/// of a line. Nothing is read by searching for "%%EOF": one inside a trailer's string or a comment ends no revision.</para>
/// <para><b>Strict:</b> each revision's sections lie within its own bytes (but a hybrid /XRefStm stream may lie in
/// earlier ones: <see cref="Revision.Earlier"/>), a section lists each object once, and only whitespace follows the
/// last "%%EOF". What breaks a rule is a problem; when one is found, the split stops, and the revisions read until
/// then are all there is.</para>
/// </remarks>
internal sealed class Revisions
{
    private static readonly byte[] StartXref = "startxref"u8.ToArray();
    private static readonly byte[] Eof = "%%EOF"u8.ToArray();

    private Revisions(List<Revision> revisions, List<string> problems)
    {
        All = revisions;
        Problems = problems;
    }

    /// <summary>The revisions, oldest first.</summary>
    public IReadOnlyList<Revision> All { get; }

    /// <summary>What isn't as the file structure requires, in words; empty for a sound file.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>Whether the whole file was split, from its first byte to its last.</summary>
    public bool Complete => Problems.Count == 0 && All.Count > 0;

    public static Revisions Read(ReadOnlyMemory<byte> data)
    {
        var revisions = new List<Revision>();
        var problems = new List<string>();
        ReadOnlySpan<byte> span = data.Span;
        int last = span.LastIndexOf(StartXref);
        if (last < 0 || Startxref(data, last) is not var (newest, end))
        {
            problems.Add("The file doesn't end with \"startxref\", an offset and \"%%EOF\".");
            return new Revisions(revisions, problems);
        }

        int endOfLine = EndOfLine(span, end);
        if (span[endOfLine..].IndexOfAnyExcept(" \t\r\n\f\0"u8) >= 0)
        {
            problems.Add("There is data after the last \"%%EOF\".");
        }

        // Newest to oldest: each revision's section is the /Prev of the one after it.
        var newestFirst = new List<(int Section, int End, int EndOfLine, Dictionary<int, XrefEntry> Entries, List<int> Sections, List<int> Hybrid)>();
        var seen = new HashSet<int>();
        long? next = newest;
        int? knownEnd = end;
        while (next is long offset)
        {
            if (offset < 0 || offset >= data.Length || !seen.Add((int)offset))
            {
                problems.Add($"A /Prev points at {offset}, outside the file or at a section read already.");
                break;
            }

            if (Revision(data, (int)offset, knownEnd, problems) is not var (entries, sections, hybrid, revisionEnd, previous))
            {
                break;
            }

            newestFirst.Add(((int)offset, revisionEnd, EndOfLine(span, revisionEnd), entries, sections, hybrid));
            next = previous;
            knownEnd = null;
        }

        // Oldest first, each starting where the one before ended; its sections must lie in its own bytes.
        newestFirst.Reverse();
        int start = 0;
        foreach (var (_, revisionEnd, revisionEndOfLine, entries, sections, hybrid) in newestFirst)
        {
            // A hybrid /XRefStm stream in earlier bytes is recorded, for signature checks to judge; any other section
            // outside the revision's bytes breaks the structure.
            List<int> earlier = [.. hybrid.Where(stream => stream < start)];
            if (sections.Any(section => section >= revisionEnd || (section < start && !earlier.Contains(section))))
            {
                problems.Add($"A cross-reference section of the revision ending at {revisionEnd} (a hybrid file's /XRefStm, or a /Prev) lies outside that revision's bytes ({start} to {revisionEnd}).");
            }

            revisions.Add(new Revision(start, revisionEnd, revisionEndOfLine, entries, sections, earlier));
            start = revisionEndOfLine;
        }

        return new Revisions(revisions, problems);
    }

    // The revision whose (first) section is at offset: its entries, its sections and which of them are hybrid
    // /XRefStm streams, where it ends and its /Prev. knownEnd is where the newest revision must end: just after the
    // file's last "%%EOF".
    private static (Dictionary<int, XrefEntry> Entries, List<int> Sections, List<int> Hybrid, int End, long? Previous)? Revision(
        ReadOnlyMemory<byte> data, int offset, int? knownEnd, List<string> problems)
    {
        var entries = new Dictionary<int, XrefEntry>();
        var sections = new List<int>();
        var hybrid = new List<int>();
        try
        {
            var (_, trailer, sectionEnd) = Section(data, offset, entries, sections, hybrid, problems);
            long? previous = Number(trailer["Prev"]);

            // A linearized file's first-page section points forward to the main one (Annex F): one revision.
            if (previous is long forward && forward > offset)
            {
                (_, PdfDictionary main, sectionEnd) = Section(data, (int)forward, entries, sections, hybrid, problems);
                previous = Number(main["Prev"]);
            }

            // "startxref" names the section: its offset, or (as some writers' /Prev is off by the whitespace before
            // the section) where its first token starts.
            int first = new PdfLexer(data) { Position = offset }.Next().Position;
            var lexer = new PdfLexer(data) { Position = sectionEnd };
            Token token = lexer.Next();
            if (token is not { Kind: TokenKind.Keyword, Text: "startxref" } || Startxref(data, token.Position) is not var (pointsAt, end) || (pointsAt != offset && pointsAt != first))
            {
                problems.Add($"The section at {offset} isn't followed by \"startxref {offset}\" and \"%%EOF\".");
                return null;
            }

            if (knownEnd is int expected && end != expected)
            {
                problems.Add($"The newest section at {offset} ends a revision at {end}, not at the file's last \"%%EOF\".");
                return null;
            }

            return (entries, sections, hybrid, end, previous);
        }
        catch (Exception e) when (e is PdfParseException or FormatException or NotSupportedException or InvalidDataException)
        {
            problems.Add($"The cross-reference section at {offset} can't be read: {e.Message}");
            return null;
        }
    }

    // One section, with a hybrid file's /XRefStm stream: entries the revision doesn't have yet are added (the
    // table's own come first, 7.5.8.4).
    private static (Dictionary<int, XrefEntry> Entries, PdfDictionary Trailer, int End) Section(
        ReadOnlyMemory<byte> data, int offset, Dictionary<int, XrefEntry> entries, List<int> sections, List<int> hybrid, List<string> problems)
    {
        var (own, duplicates, trailer, end) = CrossReference.ReadAlone(data, offset);
        sections.Add(offset);
        if (duplicates.Count > 0)
        {
            problems.Add($"The cross-reference section at {offset} lists object {duplicates[0]} more than once.");
        }

        foreach (var (number, entry) in own)
        {
            entries.TryAdd(number, entry);
        }

        if (Number(trailer["XRefStm"]) is long stream && stream >= 0 && stream < data.Length)
        {
            var (streamEntries, _, _, _) = CrossReference.ReadAlone(data, (int)stream);
            sections.Add((int)stream);
            hybrid.Add((int)stream);
            foreach (var (number, entry) in streamEntries)
            {
                entries.TryAdd(number, entry);
            }
        }

        return (entries, trailer, end);
    }

    // "startxref", an offset, then "%%EOF" at the start of a line: the offset, and where "%%EOF" ends.
    private static (long Offset, int End)? Startxref(ReadOnlyMemory<byte> data, int position)
    {
        var lexer = new PdfLexer(data) { Position = position };
        if (lexer.Next() is not { Kind: TokenKind.Keyword, Text: "startxref" } || lexer.Next() is not { Kind: TokenKind.Integer } offset)
        {
            return null;
        }

        ReadOnlySpan<byte> span = data.Span;
        int at = lexer.Position;
        while (at < span.Length && span[at] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or 0)
        {
            at++;
        }

        bool lineStart = at > 0 && span[at - 1] is (byte)'\r' or (byte)'\n';
        return lineStart && span[at..].StartsWith(Eof) ? (offset.Integer, at + Eof.Length) : null;
    }

    // After the end-of-line marker that follows position, if there is one.
    private static int EndOfLine(ReadOnlySpan<byte> span, int position) =>
        span[position..] switch
        {
            [(byte)'\r', (byte)'\n', ..] => position + 2,
            [(byte)'\r' or (byte)'\n', ..] => position + 1,
            _ => position,
        };

    private static long? Number(PdfObject? value) => value is PdfInteger { Value: >= 0 } integer ? integer.Value : null;
}
