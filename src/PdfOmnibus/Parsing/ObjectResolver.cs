using PdfOmnibus.Objects;
using PdfOmnibus.Security;

namespace PdfOmnibus.Parsing;

/// <summary>
/// Finds the object a reference points to in a parsed file, wherever the cross-reference says it is: at
/// a byte offset, or inside an object stream (ISO 32000-1, 7.3.10, 7.5.7). Objects are parsed when first
/// asked for, then kept.
/// </summary>
/// <remarks>
/// <para>An object stream packs many objects into one compressed stream. Its decoded data starts with
/// /N pairs "object-number offset", then the objects themselves from byte /First on, each without
/// <c>obj</c> and <c>endobj</c>:</para>
/// <code>
/// 12 0 13 25 14 61     &lt;&lt; /Type /Page ... &gt;&gt; &lt;&lt; /Type /Font ... &gt;&gt; [0 0 612 792]
/// ^ header             ^ /First
/// </code>
/// <para>A reference to an object that doesn't exist, is free, or has another generation stands for
/// null (7.3.10), so it resolves to null instead of failing.</para>
/// </remarks>
internal sealed class ObjectResolver
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly bool _strict;
    private readonly Dictionary<int, PdfObject?> _objects = [];
    private readonly Dictionary<int, ObjectStream?> _objectStreams = [];
    private readonly HashSet<int> _resolving = [];
    private readonly List<string> _warnings = [];
    private readonly StandardSecurityHandler? _security;
    private readonly int _encryptNumber = -1; // the encryption dictionary, which is never encrypted itself
    private CrossReference? _scanned;

    /// <summary>The password the file was opened with, for reading its revisions the same way.</summary>
    internal string? Password { get; }

    /// <param name="data">The whole file.</param>
    /// <param name="strict">
    /// Throw at the first broken structure. Otherwise (the default) repair it as viewers do and say what was
    /// wrong in <see cref="Warnings"/>: a cross-reference that can't be read is rebuilt by scanning the file,
    /// misplaced objects are found by scanning, a missing /Root is the last catalog in the file, and an object
    /// that can't be parsed is null.
    /// </param>
    /// <param name="password">The user or owner password of an encrypted file; null tries the empty password.</param>
    /// <exception cref="PdfParseException">Strict, and the file's structure is broken.</exception>
    /// <exception cref="PdfPasswordException">The file is encrypted and the password is wrong.</exception>
    public ObjectResolver(ReadOnlyMemory<byte> data, bool strict = false, string? password = null)
    {
        Password = password;
        _data = data;
        _strict = strict;
        CrossReference = ReadOrRepair();

        // An encrypted file (7.6): every string and stream is decrypted as its object is loaded.
        if (CrossReference.Trailer["Encrypt"] is { } encrypt and not PdfNull)
        {
            _encryptNumber = (encrypt as PdfReference)?.ObjectNumber ?? -1;
            PdfDictionary dictionary = Resolve(encrypt) as PdfDictionary
                ?? throw new PdfParseException("The trailer's /Encrypt is not an encryption dictionary", 0);
            byte[] id = Resolve(CrossReference.Trailer["ID"]) is PdfArray { Count: > 0 } ids && Resolve(ids[0]) is PdfString first ? first.Bytes.ToArray() : [];
            _security = StandardSecurityHandler.Create(dictionary, id, password, Resolve);
        }
    }

    public CrossReference CrossReference { get; }

    /// <summary>How the file is encrypted and what the password allows; null when it isn't encrypted.</summary>
    public StandardSecurityHandler? Security => _security;

    /// <summary>The encryption dictionary's object number, or -1: a decrypted file is saved without it.</summary>
    public int EncryptionDictionary => _encryptNumber;

    /// <summary>What was broken and how it was read anyway. Grows as objects are loaded.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>Notes a repair made above this level, such as in the page tree.</summary>
    public void AddWarning(string warning) => _warnings.Add(warning);

    private CrossReference Scanned => _scanned ??= CrossReference.Scan(_data);

    /// <summary>Whether the cross-reference had to be repaired by scanning: an incremental update can't build on it.</summary>
    public bool Repaired => _scanned is not null;

    /// <summary>The file's bytes, which an incremental update keeps as they are.</summary>
    public ReadOnlyMemory<byte> Data => _data;

    private CrossReference ReadOrRepair()
    {
        CrossReference xref;
        try
        {
            xref = CrossReference.Read(_data);
        }
        catch (PdfParseException e) when (!_strict)
        {
            _warnings.Add($"The cross-reference can't be read ({e.Message}), so it was rebuilt by scanning the file for objects.");
            if (Scanned.Sections == 0)
            {
                _warnings.Add(Scanned.Trailer["Root"] is null
                    ? "No trailer and no catalog found while scanning the file."
                    : "No trailer found while scanning the file, so the catalog was found by its /Type, and the document information is lost.");
            }

            return Scanned;
        }

        var misplaced = xref.Misplaced(_data).ToList();
        if (misplaced.Count > 0)
        {
            string examples = string.Join(", ", misplaced.Order().Take(5));
            if (_strict)
            {
                throw new PdfParseException($"{misplaced.Count} objects aren't where the cross-reference says they are, such as {examples}", 0);
            }

            _warnings.Add($"{misplaced.Count} objects weren't where the cross-reference said ({examples}{(misplaced.Count > 5 ? " ..." : "")}), so they were found by scanning the file.");
            xref.RepairFrom(Scanned, misplaced);
        }

        if (!_strict && !xref.HasUsableRoot && xref.RepairRoot(Scanned))
        {
            _warnings.Add("The trailer's /Root leads nowhere, so the last catalog in the file was used.");
        }

        return xref;
    }

    /// <summary>The trailer: /Root, /Info, /ID and /Size.</summary>
    public PdfDictionary Trailer => CrossReference.Trailer;

    /// <summary>The object, or null when there is none, as a reference to a missing object means null.</summary>
    /// <exception cref="PdfParseException">The object is there but its syntax is broken.</exception>
    public PdfObject? Resolve(PdfReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        int number = reference.ObjectNumber;
        if (_objects.TryGetValue(number, out PdfObject? known))
        {
            return known;
        }

        if (!CrossReference.Entries.TryGetValue(number, out XrefEntry entry) || !_resolving.Add(number))
        {
            return null; // missing, or a loop such as a /Length that refers to its own object
        }

        try
        {
            PdfObject? value;
            try
            {
                value = entry.Kind switch
                {
                    XrefKind.Offset when entry.Generation == reference.Generation => AtOffset((int)entry.Value, number),
                    XrefKind.InObjectStream when reference.Generation == 0 => InObjectStream((int)entry.Value, entry.Generation, number),
                    _ => null,
                };
            }
            catch (FormatException e) when (!_strict)
            {
                _warnings.Add($"Object {number} can't be read, so it counts as null: {e.Message}");
                value = null;
            }

            _objects[number] = value;
            return value;
        }
        finally
        {
            _resolving.Remove(number);
        }
    }

    /// <summary>The value itself, or what it refers to when it is a reference.</summary>
    public PdfObject? Resolve(PdfObject? value) => value is PdfReference reference ? Resolve(reference) : value;

    /// <summary>An object by number alone, with the generation the cross-reference gives it; null when free or missing.</summary>
    public (PdfObject? Value, int Generation) Load(int number)
    {
        if (!CrossReference.Entries.TryGetValue(number, out XrefEntry entry) || entry.Kind == XrefKind.Free)
        {
            return (null, 0);
        }

        int generation = entry.Kind == XrefKind.Offset ? entry.Generation : 0;
        return (Resolve(new PdfReference(number, generation)), generation);
    }

    /// <summary>The numbers of the objects the cross-reference lists as in use.</summary>
    public IEnumerable<int> InUse => CrossReference.Entries.Where(e => e.Value.Kind != XrefKind.Free).Select(e => e.Key);

    private PdfObject? AtOffset(int offset, int number)
    {
        if (offset < 0 || offset >= _data.Length)
        {
            return null;
        }

        var (reference, value) = new PdfParser(_data, Resolve, lenient: !_strict).ParseIndirectObject(offset);
        if (reference.ObjectNumber != number)
        {
            return null;
        }

        return _security is null || number == _encryptNumber ? value : Decrypt(value, reference);
    }

    private PdfObject? InObjectStream(int streamNumber, int index, int number)
    {
        if (!_objectStreams.TryGetValue(streamNumber, out ObjectStream? stream))
        {
            try
            {
                stream = ObjectStream.Read(Resolve(new PdfReference(streamNumber, 0)));
            }
            catch (FormatException e) when (!_strict)
            {
                _warnings.Add($"Object stream {streamNumber} can't be read, so the objects in it count as null: {e.Message}");
                stream = null;
            }

            _objectStreams[streamNumber] = stream;
        }

        if (stream is null)
        {
            return null;
        }

        // The cross-reference gives the index; if the header disagrees, look the number up instead.
        int position = index < stream.Numbers.Length && stream.Numbers[index] == number ? index : Array.IndexOf(stream.Numbers, number);
        if (position < 0)
        {
            return null;
        }

        var parser = new PdfParser(stream.Data, Resolve, lenient: !_strict) { Position = stream.First + stream.Offsets[position] };
        return parser.ParseObject();
    }

    // Every string in the object, and its stream data (7.6.2). Objects inside an object stream are not
    // decrypted again: the object stream was, as a whole. Cross-reference streams and the contents of
    // signatures are never encrypted.
    private PdfObject Decrypt(PdfObject value, PdfReference owner)
    {
        switch (value)
        {
            case PdfString text:
                return new PdfString(_security!.DecryptString(text.Bytes, owner), text.Format);
            case PdfArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    array[i] = Decrypt(array[i], owner);
                }

                return array;
            case PdfDictionary dictionary:
                bool signature = dictionary["Type"] is PdfName { Value: "Sig" or "DocTimeStamp" };
                foreach (PdfName key in dictionary.Select(e => e.Key).ToList())
                {
                    if (!(signature && key.Value == "Contents"))
                    {
                        dictionary[key] = Decrypt(dictionary[key]!, owner);
                    }
                }

                return dictionary;
            case PdfStream stream when stream.Dictionary["Type"] is not PdfName { Value: "XRef" }:
                Decrypt(stream.Dictionary, owner);
                string? cryptFilter = TakeCryptFilter(stream.Dictionary);
                stream.ReplaceEncodedData(_security!.DecryptStream(stream, stream.Data, owner, cryptFilter));
                return stream;
            default:
                return value;
        }
    }

    // A stream may name its own crypt filter, first in its /Filter chain, with /Name in its decode parameters
    // (7.4.10; Identity when absent). Decryption undoes it here, so it leaves the chain.
    private string? TakeCryptFilter(PdfDictionary dictionary)
    {
        static string Name(PdfObject? parameters) => (parameters as PdfDictionary)?["Name"] is PdfName { Value: var name } ? name : "Identity";

        switch (Resolve(dictionary["Filter"]))
        {
            case PdfName { Value: "Crypt" }:
                string name = Name(Resolve(dictionary["DecodeParms"]));
                dictionary["Filter"] = null;
                dictionary["DecodeParms"] = null;
                return name;
            case PdfArray { Count: > 0 } filters when filters[0] is PdfName { Value: "Crypt" }:
                var parameters = Resolve(dictionary["DecodeParms"]) as PdfArray;
                string first = Name(parameters is { Count: > 0 } ? Resolve(parameters[0]) : null);
                filters.RemoveAt(0);
                if (parameters is { Count: > 0 })
                {
                    parameters.RemoveAt(0);
                }

                return first;
            default:
                return null;
        }
    }

    /// <summary>An object stream's decoded data and its header: the object numbers and where each starts after /First.</summary>
    internal sealed record ObjectStream(byte[] Data, int First, int[] Numbers, int[] Offsets)
    {
        public static ObjectStream? Read(PdfObject? value)
        {
            if (value is not PdfStream { Dictionary: var dictionary } stream || dictionary["Type"] is not PdfName { Value: "ObjStm" }
                || dictionary["N"] is not PdfInteger { Value: >= 0 } count || dictionary["First"] is not PdfInteger { Value: >= 0 } first)
            {
                return null;
            }

            byte[] data = stream.GetDecodedData();
            var lexer = new PdfLexer(data);
            var numbers = new int[count.Value];
            var offsets = new int[count.Value];
            for (int i = 0; i < count.Value; i++)
            {
                Token number = lexer.Next(), offset = lexer.Next();
                if (number.Kind != TokenKind.Integer || offset.Kind != TokenKind.Integer)
                {
                    throw new PdfParseException("An object stream's header needs pairs of object number and offset", number.Position);
                }

                (numbers[i], offsets[i]) = ((int)number.Integer, (int)offset.Integer);
            }

            return new ObjectStream(data, (int)first.Value, numbers, offsets);
        }
    }
}
