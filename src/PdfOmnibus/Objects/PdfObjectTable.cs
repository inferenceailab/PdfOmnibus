using System.Security.Cryptography;
using PdfOmnibus.Parsing;

namespace PdfOmnibus.Objects;

/// <summary>
/// The indirect objects of a file (ISO 32000-1, 7.3.10). Each object added here gets an
/// object number and is written once as <c>N 0 obj ... endobj</c>. Everything else points
/// at it with <c>N 0 R</c>. The cross-reference table lists where each one starts in the file.
/// </summary>
/// <remarks>
/// A table of an opened file loads each object the first time something resolves a reference to
/// it, so opening a large file reads only its cross-reference. A reference to an object that
/// doesn't exist there, is free, or has another generation stands for null (7.3.10).
/// </remarks>
public sealed class PdfObjectTable
{
    private readonly Dictionary<int, Slot> _objects = [];
    private readonly ObjectResolver? _file;

    // Object number 0 is reserved: it is the head of the free list in the xref table.
    private int _count = 1;

    /// <summary>An empty table, for a new document.</summary>
    public PdfObjectTable()
    {
    }

    /// <summary>The objects of a parsed file, loaded when first resolved.</summary>
    internal PdfObjectTable(ObjectResolver file)
    {
        _file = file;
        _count = file.CrossReference.Entries.Keys.DefaultIfEmpty(0).Max() + 1;
    }

    /// <summary>Number of entries including object 0. This is the trailer's /Size.</summary>
    public int Count => _count;

    /// <summary>Whether the objects come from a parsed file.</summary>
    internal bool IsParsed => _file is not null;

    /// <summary>Adds an object and returns a reference to it.</summary>
    public PdfReference Add(PdfObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value is PdfReference)
        {
            throw new ArgumentException("A reference cannot be an indirect object itself.", nameof(value));
        }

        _objects[_count] = new Slot(value, 0);
        return new PdfReference(_count++, 0);
    }

    /// <summary>
    /// The object a reference points to. In an opened file, a reference to nothing gives
    /// <see cref="PdfNull.Instance"/>, as the spec says.
    /// </summary>
    /// <exception cref="ArgumentException">A document being built has no such object.</exception>
    public PdfObject Resolve(PdfReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (Load(reference.ObjectNumber) is { Value: { } value } slot && slot.Generation == reference.Generation)
        {
            return value;
        }

        return _file is not null
            ? PdfNull.Instance
            : throw new ArgumentException($"Object {reference.ObjectNumber} {reference.Generation} R is not in this document.", nameof(reference));
    }

    /// <summary>
    /// The value as a <typeparamref name="T"/>, following it first if it is a reference: what a wrapper
    /// needs, since a parsed file may store any value as an indirect object. Null when it is something else.
    /// </summary>
    public T? Resolve<T>(PdfObject? value)
        where T : PdfObject => (value is PdfReference reference ? Resolve(reference) : value) as T;

    /// <summary>
    /// Whether a value refers to an object the file lists, but which can't be read or has another generation. It resolves
    /// to null, as one that isn't there does, though another reader may find something.
    /// </summary>
    internal bool IsUnreadable(PdfObject? value) =>
        value is PdfReference reference && _file is not null && Resolve(reference) is PdfNull
        && Load(reference.ObjectNumber) is not { Value: PdfNull } && _file.InUse.Contains(reference.ObjectNumber);

    // Follow indirect objects once, including the dictionaries of streams such as form XObjects.
    internal IEnumerable<PdfObject> Reachable(params PdfObject[] roots)
    {
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<PdfObject>(roots);
        while (stack.TryPop(out PdfObject? item))
        {
            if (Resolve<PdfObject>(item) is not { } value || !visited.Add(value))
            {
                continue;
            }

            yield return value;
            IEnumerable<PdfObject> children = value switch
            {
                PdfArray array => array,
                PdfStream stream => [stream.Dictionary],
                PdfDictionary dictionary => dictionary.Select(entry => entry.Value),
                _ => [],
            };
            foreach (PdfObject child in children)
            {
                stack.Push(child);
            }
        }
    }

    internal IEnumerable<(PdfReference Reference, PdfObject Value)> Entries
    {
        get
        {
            IEnumerable<int> numbers = _file is null ? Enumerable.Range(1, _count - 1) : _file.InUse.Union(_objects.Keys).Where(n => n > 0).Order();
            foreach (int number in numbers)
            {
                if (Load(number) is { Value: { } value } slot)
                {
                    yield return (new PdfReference(number, slot.Generation), value);
                }
            }
        }
    }

    // The slot for an object number, loading it from the file the first time.
    private Slot? Load(int number)
    {
        if (_objects.TryGetValue(number, out Slot slot))
        {
            return slot;
        }

        if (_file is null || number <= 0)
        {
            return null;
        }

        var (value, generation) = _file.Load(number);
        slot = new Slot(value, generation);
        _objects[number] = slot;
        if (value is not null)
        {
            _fingerprints[number] = Fingerprint(value);
        }

        return slot;
    }

    /// <summary>
    /// What an incremental update must write (7.5.6): the objects added since the file was opened, and the loaded
    /// ones that changed since, found by comparing fingerprints. Objects never loaded can't have changed.
    /// </summary>
    internal IEnumerable<(PdfReference Reference, PdfObject Value)> Changed =>
        _objects.Where(e => e.Value.Value is not null
                && (!_fingerprints.TryGetValue(e.Key, out byte[]? before) || !before.AsSpan().SequenceEqual(Fingerprint(e.Value.Value))))
            .OrderBy(e => e.Key)
            .Select(e => (new PdfReference(e.Key, e.Value.Generation), e.Value.Value!));

    // A hash of how an object is written. A stream's /Length is left out: it is written from the data anyway. So is its
    // data on request, for a caller that compares it itself.
    internal static byte[] Fingerprint(PdfObject value, bool withData = true)
    {
        using var buffer = new MemoryStream();
        var output = new IO.PdfOutput(buffer);
        if (value is PdfStream stream)
        {
            var dictionary = new PdfDictionary();
            foreach (var (key, item) in stream.Dictionary.Where(e => e.Key.Value != "Length"))
            {
                dictionary[key] = item;
            }

            dictionary.WriteTo(output);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(buffer.GetBuffer(), 0, (int)buffer.Length);
            if (withData)
            {
                hash.AppendData(stream.Data); // without copying an image or a font program into the buffer first
            }

            return hash.GetHashAndReset();
        }

        value.WriteTo(output);
        return SHA256.HashData(buffer.ToArray());
    }

    private readonly Dictionary<int, byte[]> _fingerprints = [];

    private readonly record struct Slot(PdfObject? Value, int Generation);
}
