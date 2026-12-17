using System.Collections;
using PdfOmnibus.IO;

namespace PdfOmnibus.Objects;

/// <summary>An array (ISO 32000-1, 7.3.6): <c>[0 0 595 842]</c>. Items can have mixed types.</summary>
public sealed class PdfArray : PdfObject, IEnumerable<PdfObject>
{
    private readonly List<PdfObject> _items;

    /// <summary>An array of these items, in order.</summary>
    public PdfArray(params IEnumerable<PdfObject> items) => _items = [.. items];

    /// <summary>How many items the array has.</summary>
    public int Count => _items.Count;

    /// <summary>The item at an index.</summary>
    public PdfObject this[int index]
    {
        get => _items[index];
        set => _items[index] = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>Creates an array of numbers, for example a rectangle: <c>FromNumbers(0, 0, 595, 842)</c>.</summary>
    public static PdfArray FromNumbers(params IEnumerable<double> values) => new(values.Select(v => new PdfReal(v)));

    /// <summary>Adds an item at the end.</summary>
    public void Add(PdfObject item) => _items.Add(item ?? throw new ArgumentNullException(nameof(item)));

    /// <summary>Puts an item at an index, moving the items from there on along.</summary>
    public void Insert(int index, PdfObject item) => _items.Insert(index, item ?? throw new ArgumentNullException(nameof(item)));

    /// <summary>Takes out the item at an index.</summary>
    public void RemoveAt(int index) => _items.RemoveAt(index);

    /// <inheritdoc/>
    public IEnumerator<PdfObject> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal override void WriteTo(PdfOutput output)
    {
        output.Write((byte)'[');
        for (int i = 0; i < _items.Count; i++)
        {
            if (i > 0)
            {
                output.Write((byte)' ');
            }

            output.WriteDirect(_items[i]);
        }

        output.Write((byte)']');
    }
}
