using System.Collections;
using PdfOmnibus.IO;

namespace PdfOmnibus.Objects;

/// <summary>
/// A dictionary (ISO 32000-1, 7.3.7): <c>&lt;&lt; /Type /Page /Parent 2 0 R &gt;&gt;</c>.
/// Keys are names. Entries are written in insertion order, so output is predictable.
/// </summary>
public sealed class PdfDictionary : PdfObject, IEnumerable<KeyValuePair<PdfName, PdfObject>>
{
    private readonly OrderedDictionary<PdfName, PdfObject> _entries = [];

    /// <summary>How many entries the dictionary has.</summary>
    public int Count => _entries.Count;

    /// <summary>
    /// Gets or sets an entry. Getting a missing key returns null.
    /// Setting null or <see cref="PdfNull"/> removes the key: the spec treats a null value
    /// the same as a missing entry (7.3.7).
    /// </summary>
    public PdfObject? this[PdfName key]
    {
        get => _entries.GetValueOrDefault(key);
        set
        {
            if (value is null or PdfNull)
            {
                _entries.Remove(key);
            }
            else
            {
                _entries[key] = value;
            }
        }
    }

    /// <summary>Whether the dictionary has an entry for the key.</summary>
    public bool ContainsKey(PdfName key) => _entries.ContainsKey(key);

    /// <summary>Takes out the entry for the key; false when there was none.</summary>
    public bool Remove(PdfName key) => _entries.Remove(key);

    /// <summary>
    /// Returns the dictionary stored under <paramref name="key"/>, adding an empty one if the key is missing.
    /// Throws if the key holds something else, rather than overwriting data.
    /// </summary>
    internal PdfArray GetOrAddArray(PdfName key)
    {
        switch (this[key])
        {
            case PdfArray existing:
                return existing;
            case null:
                var created = new PdfArray();
                this[key] = created;
                return created;
            default:
                // Parsed files may store this as a reference (5 0 R). Resolving references comes with the parser (phase 7).
                throw new InvalidOperationException($"/{key.Value} is not a direct array.");
        }
    }

    internal PdfDictionary GetOrAddDictionary(PdfName key)
    {
        switch (this[key])
        {
            case PdfDictionary existing:
                return existing;
            case null:
                var created = new PdfDictionary();
                this[key] = created;
                return created;
            default:
                // Parsed files may store this as a reference (5 0 R). Resolving references comes with the parser (phase 7).
                throw new InvalidOperationException($"/{key.Value} is not a direct dictionary.");
        }
    }

    /// <inheritdoc/>
    public IEnumerator<KeyValuePair<PdfName, PdfObject>> GetEnumerator() => _entries.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal override void WriteTo(PdfOutput output)
    {
        output.Write("<<");
        foreach (var (key, value) in _entries)
        {
            output.Write((byte)' ');
            key.WriteTo(output);
            output.Write((byte)' ');
            output.WriteDirect(value);
        }

        output.Write(" >>");
    }
}
