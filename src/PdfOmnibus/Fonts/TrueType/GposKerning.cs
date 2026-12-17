using System.Buffers.Binary;
using System.Numerics;

namespace PdfOmnibus.Fonts.TrueType;

/// <summary>
/// Pair kerning from a font's GPOS table, as HarfBuzz applies it to horizontal text (OpenType spec, "GPOS — Glyph
/// positioning table", lookup types 2 and 9; "OpenType layout common table formats"): the pair adjustment lookups of
/// the <c>kern</c> feature, in a script's default language system.
/// </summary>
/// <remarks>
/// <para>The tables, each found by an offset from the one before it:</para>
/// <code>
/// GPOS     ScriptList → Script → default LangSys → feature indices
///          FeatureList → FeatureRecord (tag "kern") → lookup indices
///          LookupList → Lookup (type 2, or 9 wrapping 2; flags) → PairPos subtables
/// PairPos  format 1: Coverage of first glyphs → PairSet → (second glyph, value records), sorted by second glyph
///          format 2: Coverage of first glyphs; ClassDef of first and of second glyphs → value records per class pair
/// GDEF     glyph classes (base, ligature, mark, component), mark attachment classes, mark glyph sets: what flags skip
/// </code>
/// <para>A pair's kerning is the first glyph's XAdvance: a lookup gives that of its first subtable that applies to the
/// pair, and the lookups of the feature add up, in lookup list order. A format 1 subtable applies when it lists the
/// pair; a format 2 subtable whenever it covers the first glyph, even with nothing for the second (class 0), so the
/// subtables after it aren't tried. A glyph a lookup's flags skip (a mark when it ignores marks, a mark outside its
/// mark filtering set) takes no part in it.</para>
/// <para>Which script's lookups: HarfBuzz takes those of the text's script. Kerning works on a pair of glyphs, so the
/// scripts are tried in turn, the one HarfBuzz picks for Latin text first ("latn", else "DFLT", else "dflt"), then the
/// others, DFLT last, and the first whose lookups cover the first glyph gives its kerning. Fonts give their scripts the
/// same kerning lookups, or lookups for their own letters, so that is the text's script's.</para>
/// <para>Left out, for PdfOmnibus.Shaping.HarfBuzz: contextual kerning (lookup types 7 and 8), kerning across a mark a
/// lookup skips (only adjacent glyphs are paired), placements and vertical adjustments, device and variation tables,
/// and the other features HarfBuzz applies by default, such as <c>dist</c> and <c>mark</c>.</para>
/// </remarks>
internal sealed class GposKerning
{
    // Lookup flags (OpenType spec, "Lookup table").
    private const int IgnoreBaseGlyphs = 0x0002, IgnoreLigatures = 0x0004, IgnoreMarks = 0x0008;
    private const int UseMarkFilteringSet = 0x0010, MarkAttachmentType = 0xFF00;

    // GDEF glyph classes.
    private const int BaseGlyph = 1, Ligature = 2, Mark = 3;

    private readonly ReadOnlyMemory<byte> _gpos;
    private readonly Lookup[][] _scripts;
    private readonly GlyphClasses _classes;

    // Pairs already looked up, direct-mapped by a hash of the pair: in each slot the pair (bits 32 to 63), whether a
    // script covered it (bit 25), its kerning plus 2^23 (bits 0 to 23), and bit 24 set. A slot is one long, read and
    // written whole, so threads measuring with the same font need no lock; a pair that meets another in its slot is
    // looked up again.
    private readonly long[] _memo = new long[4096];

    private GposKerning(ReadOnlyMemory<byte> gpos, Lookup[][] scripts, bool replacesKernTable, GlyphClasses classes)
    {
        _gpos = gpos;
        _scripts = scripts;
        ReplacesKernTable = replacesKernTable;
        _classes = classes;
    }

    /// <summary>
    /// Whether the script HarfBuzz picks for Latin text has a kern feature, so the font's kern table isn't used:
    /// HarfBuzz reads the kern table only when GPOS has no kern feature for the text's script.
    /// </summary>
    public bool ReplacesKernTable { get; }

    /// <summary>
    /// The kerning of a GPOS table, or null when it has no pair adjustment for the kern feature, or is damaged: then
    /// the font kerns by its kern table, if it has one.
    /// </summary>
    public static GposKerning? Read(ReadOnlyMemory<byte> gpos, ReadOnlyMemory<byte> gdef)
    {
        try
        {
            return Parse(gpos, gdef);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// The kerning between two glyphs side by side, in font units: the first glyph's advance changes by it. False
    /// when no script's kern lookups cover the first glyph.
    /// </summary>
    public bool TryGet(int first, int second, out int kerning)
    {
        if ((uint)first > 0xFFFF || (uint)second > 0xFFFF)
        {
            return Find(first, second, out kerning); // not a glyph ID; nothing to remember
        }

        uint pair = ((uint)first << 16) | (uint)second;
        int slot = (int)((pair * 0x9E3779B1u) >> 20); // Fibonacci hashing into 4096 slots
        long entry = Volatile.Read(ref _memo[slot]);
        if ((entry & (1L << 24)) != 0 && (uint)(entry >>> 32) == pair)
        {
            kerning = (int)(entry & 0xFFFFFF) - 0x800000;
            return (entry & (1L << 25)) != 0;
        }

        bool covered = Find(first, second, out kerning);
        if (kerning is >= -0x800000 and < 0x800000)
        {
            Volatile.Write(ref _memo[slot], ((long)pair << 32) | (covered ? 1L << 25 : 0) | (1L << 24) | (uint)(kerning + 0x800000));
        }

        return covered;
    }

    private bool Find(int first, int second, out int kerning)
    {
        ReadOnlySpan<byte> gpos = _gpos.Span;
        foreach (Lookup[] lookups in _scripts)
        {
            bool covered = false;
            kerning = 0;
            foreach (Lookup lookup in lookups)
            {
                bool skipsFirst = Skips(lookup, first), skipsSecond = Skips(lookup, second);
                foreach (PairSubtable subtable in lookup.Subtables)
                {
                    int index = subtable.Coverage.IndexOf(gpos, first);
                    if (index < 0)
                    {
                        continue;
                    }

                    covered = true;
                    if (skipsFirst || skipsSecond)
                    {
                        break;
                    }

                    if (subtable.TryApply(gpos, index, first, second, out int value))
                    {
                        kerning += value;
                        break;
                    }
                }
            }

            if (covered)
            {
                return true;
            }
        }

        kerning = 0;
        return false;
    }

    // Whether a lookup's flags skip a glyph (OpenType spec, "Lookup table", lookupFlag; GDEF).
    private bool Skips(Lookup lookup, int glyph)
    {
        int flags = lookup.Flags;
        if ((flags & (IgnoreBaseGlyphs | IgnoreLigatures | IgnoreMarks | UseMarkFilteringSet | MarkAttachmentType)) == 0)
        {
            return false;
        }

        switch (_classes.ClassOf(glyph))
        {
            case BaseGlyph:
                return (flags & IgnoreBaseGlyphs) != 0;
            case Ligature:
                return (flags & IgnoreLigatures) != 0;
            case Mark when (flags & IgnoreMarks) != 0:
                return true;
            case Mark when (flags & UseMarkFilteringSet) != 0:
                return !_classes.InMarkSet(lookup.MarkFilteringSet, glyph);
            case Mark when (flags & MarkAttachmentType) != 0:
                return _classes.AttachmentClassOf(glyph) != (flags >> 8);
            default:
                return false;
        }
    }

    private static GposKerning? Parse(ReadOnlyMemory<byte> gposMemory, ReadOnlyMemory<byte> gdef)
    {
        ReadOnlySpan<byte> gpos = gposMemory.Span;
        if (gpos.Length < 10 || U16(gpos, 0) != 1)
        {
            return null; // not version 1.0 or 1.1
        }

        int scriptList = U16(gpos, 4), featureList = U16(gpos, 6), lookupList = U16(gpos, 8);
        if (scriptList == 0 || featureList == 0 || lookupList == 0)
        {
            return null;
        }

        // Every script's default LangSys, and the lookups of its first kern feature.
        var scripts = new List<(string Tag, int[] Lookups)>();
        int scriptCount = U16(gpos, scriptList);
        for (int i = 0; i < scriptCount; i++)
        {
            int record = scriptList + 2 + (i * 6);
            string tag = Tag(gpos, record);
            int script = scriptList + U16(gpos, record + 4);
            int langSys = U16(gpos, script);
            if (langSys != 0)
            {
                scripts.Add((tag, KernLookups(gpos, featureList, script + langSys)));
            }
        }

        // The script HarfBuzz picks for Latin text (hb_ot_layout_table_select_script): latn, else DFLT, else dflt.
        int primary = new[] { "latn", "DFLT", "dflt" }.Select(tag => scripts.FindIndex(s => s.Tag == tag)).FirstOrDefault(i => i >= 0, -1);
        bool replacesKernTable = primary >= 0 && scripts[primary].Lookups.Length > 0;
        var order = new List<int[]>();
        if (primary >= 0)
        {
            order.Add(scripts[primary].Lookups);
        }

        order.AddRange(scripts.Where((s, i) => i != primary && s.Tag is not ("DFLT" or "dflt")).Select(s => s.Lookups));
        order.AddRange(scripts.Where((s, i) => i != primary && s.Tag is ("DFLT" or "dflt")).Select(s => s.Lookups));

        var lookups = new Dictionary<int, Lookup?>();
        var sets = new List<Lookup[]>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (int[] indices in order)
        {
            if (indices.Length == 0 || !seen.Add(string.Join(',', indices)))
            {
                continue; // no kerning, or the same lookups as a script before
            }

            var set = new List<Lookup>();
            foreach (int index in indices)
            {
                if (!lookups.TryGetValue(index, out Lookup? lookup))
                {
                    lookup = lookups[index] = ReadLookup(gpos, lookupList, index);
                }

                if (lookup is not null)
                {
                    set.Add(lookup);
                }
            }

            if (set.Count > 0)
            {
                sets.Add([.. set]);
            }
        }

        // A kern feature of contextual lookups only still keeps HarfBuzz from the kern table: no kerning PdfOmnibus applies.
        return sets.Count == 0 && !replacesKernTable ? null : new GposKerning(gposMemory, [.. sets], replacesKernTable, GlyphClasses.Read(gdef));
    }

    // The lookup indices of a LangSys's first kern feature (the required feature included), sorted: HarfBuzz applies a
    // feature's lookups in lookup list order.
    private static int[] KernLookups(ReadOnlySpan<byte> gpos, int featureList, int langSys)
    {
        int required = U16(gpos, langSys + 2), count = U16(gpos, langSys + 4);
        int featureCount = U16(gpos, featureList);
        for (int i = required == 0xFFFF ? 0 : -1; i < count; i++)
        {
            int feature = i < 0 ? required : U16(gpos, langSys + 6 + (i * 2));
            if (feature >= featureCount)
            {
                continue;
            }

            int record = featureList + 2 + (feature * 6);
            if (Tag(gpos, record) != "kern")
            {
                continue;
            }

            int table = featureList + U16(gpos, record + 4);
            var indices = new SortedSet<int>();
            for (int l = U16(gpos, table + 2) - 1; l >= 0; l--)
            {
                indices.Add(U16(gpos, table + 4 + (l * 2)));
            }

            return [.. indices];
        }

        return [];
    }

    // A lookup's pair adjustment subtables, those in extension subtables (type 9) included; null for another type.
    private static Lookup? ReadLookup(ReadOnlySpan<byte> gpos, int lookupList, int index)
    {
        if (index >= U16(gpos, lookupList))
        {
            return null;
        }

        int lookup = lookupList + U16(gpos, lookupList + 2 + (index * 2));
        int type = U16(gpos, lookup), flags = U16(gpos, lookup + 2), count = U16(gpos, lookup + 4);
        int markSet = (flags & UseMarkFilteringSet) != 0 ? U16(gpos, lookup + 6 + (count * 2)) : 0;
        var subtables = new List<PairSubtable>();
        for (int i = 0; i < count; i++)
        {
            int subtable = lookup + U16(gpos, lookup + 6 + (i * 2));
            int subtableType = type;
            if (type == 9 && U16(gpos, subtable) == 1)
            {
                subtableType = U16(gpos, subtable + 2);
                subtable += (int)BinaryPrimitives.ReadUInt32BigEndian(gpos[(subtable + 4)..]);
            }

            if (subtableType == 2 && PairSubtable.Read(gpos, subtable) is { } pairs)
            {
                subtables.Add(pairs);
            }
        }

        return subtables.Count == 0 ? null : new Lookup(flags, markSet, [.. subtables]);
    }

    private static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);

    private static string Tag(ReadOnlySpan<byte> data, int offset) => System.Text.Encoding.ASCII.GetString(data.Slice(offset, 4));

    private sealed record Lookup(int Flags, int MarkFilteringSet, PairSubtable[] Subtables);

    /// <summary>A pair adjustment subtable (lookup type 2), format 1 or 2, checked when read to lie within the table.</summary>
    private sealed class PairSubtable
    {
        private int _format, _offset, _recordSize, _advance;
        private ClassDefinition _first, _second;
        private int _class1Count, _class2Count;

        public Coverage Coverage { get; private set; }

        public static PairSubtable? Read(ReadOnlySpan<byte> gpos, int offset)
        {
            int format = U16(gpos, offset), valueFormat1 = U16(gpos, offset + 4), valueFormat2 = U16(gpos, offset + 6);
            int size1 = ValueSize(valueFormat1), size2 = ValueSize(valueFormat2);
            var subtable = new PairSubtable
            {
                _format = format,
                _offset = offset,
                Coverage = Coverage.Read(gpos, offset + U16(gpos, offset + 2)),
                _advance = (valueFormat1 & 0x0004) != 0 ? 2 * BitOperations.PopCount((uint)(valueFormat1 & 0x0003)) : -1,
            };
            switch (format)
            {
                case 1:
                    subtable._recordSize = 2 + size1 + size2;
                    int pairSets = U16(gpos, offset + 8);
                    for (int i = 0; i < pairSets; i++)
                    {
                        int set = offset + U16(gpos, offset + 10 + (i * 2));
                        _ = gpos.Slice(set + 2, U16(gpos, set) * subtable._recordSize); // within the table
                    }

                    return subtable;
                case 2:
                    subtable._recordSize = size1 + size2;
                    subtable._first = ClassDefinition.Read(gpos, offset + U16(gpos, offset + 8));
                    subtable._second = ClassDefinition.Read(gpos, offset + U16(gpos, offset + 10));
                    subtable._class1Count = U16(gpos, offset + 12);
                    subtable._class2Count = U16(gpos, offset + 14);
                    _ = gpos.Slice(offset + 16, subtable._class1Count * subtable._class2Count * subtable._recordSize);
                    return subtable;
                default:
                    return null;
            }
        }

        /// <summary>
        /// Whether the subtable applies to the pair, its first glyph at <paramref name="index"/> of the coverage, and
        /// the first glyph's XAdvance it gives (0 when its value record has none).
        /// </summary>
        public bool TryApply(ReadOnlySpan<byte> gpos, int index, int first, int second, out int advance)
        {
            advance = 0;
            int record;
            if (_format == 1)
            {
                if (index >= U16(gpos, _offset + 8))
                {
                    return false;
                }

                int set = _offset + U16(gpos, _offset + 10 + (index * 2));
                int low = 0, high = U16(gpos, set) - 1;
                record = -1;
                while (low <= high)
                {
                    int middle = (low + high) >>> 1;
                    int at = set + 2 + (middle * _recordSize);
                    int glyph = U16(gpos, at);
                    if (glyph == second)
                    {
                        record = at + 2;
                        break;
                    }

                    if (glyph < second)
                    {
                        low = middle + 1;
                    }
                    else
                    {
                        high = middle - 1;
                    }
                }

                if (record < 0)
                {
                    return false; // the pair isn't listed: the next subtable may have it
                }
            }
            else
            {
                int class1 = _first.ClassOf(gpos, first), class2 = _second.ClassOf(gpos, second);
                if (class1 >= _class1Count || class2 >= _class2Count)
                {
                    return false;
                }

                record = _offset + 16 + (((class1 * _class2Count) + class2) * _recordSize);
            }

            if (_advance >= 0)
            {
                advance = BinaryPrimitives.ReadInt16BigEndian(gpos[(record + _advance)..]);
            }

            return true;
        }

        // A value record's size: two bytes for each field its format has (OpenType spec, "ValueRecord").
        private static int ValueSize(int valueFormat) => 2 * BitOperations.PopCount((uint)(valueFormat & 0xFF));
    }

    /// <summary>A Coverage table (format 1, a sorted glyph array; format 2, sorted glyph ranges): a glyph's index in it.</summary>
    private readonly record struct Coverage(int Offset, int Format, int Count)
    {
        public static Coverage Read(ReadOnlySpan<byte> data, int offset)
        {
            int format = U16(data, offset), count = U16(data, offset + 2);
            if (format is not (1 or 2))
            {
                throw new FormatException($"A coverage table has format {format}.");
            }

            _ = data.Slice(offset + 4, count * (format == 1 ? 2 : 6)); // within the table
            return new Coverage(offset, format, count);
        }

        public int IndexOf(ReadOnlySpan<byte> data, int glyph)
        {
            int low = 0, high = Count - 1;
            while (low <= high)
            {
                int middle = (low + high) >>> 1;
                if (Format == 1)
                {
                    int value = U16(data, Offset + 4 + (middle * 2));
                    if (value == glyph)
                    {
                        return middle;
                    }

                    (low, high) = value < glyph ? (middle + 1, high) : (low, middle - 1);
                }
                else
                {
                    int range = Offset + 4 + (middle * 6);
                    int start = U16(data, range), end = U16(data, range + 2);
                    if (glyph >= start && glyph <= end)
                    {
                        return U16(data, range + 4) + glyph - start;
                    }

                    (low, high) = end < glyph ? (middle + 1, high) : (low, middle - 1);
                }
            }

            return -1;
        }
    }

    /// <summary>A ClassDef table (format 1, classes from a start glyph; format 2, glyph ranges): a glyph's class, 0 when it has none.</summary>
    private readonly record struct ClassDefinition(int Offset, int Format, int Count)
    {
        public static ClassDefinition Read(ReadOnlySpan<byte> data, int offset)
        {
            int format = U16(data, offset);
            switch (format)
            {
                case 1:
                    int count = U16(data, offset + 4);
                    _ = data.Slice(offset + 6, count * 2);
                    return new ClassDefinition(offset, 1, count);
                case 2:
                    int ranges = U16(data, offset + 2);
                    _ = data.Slice(offset + 4, ranges * 6);
                    return new ClassDefinition(offset, 2, ranges);
                default:
                    throw new FormatException($"A class definition table has format {format}.");
            }
        }

        public int ClassOf(ReadOnlySpan<byte> data, int glyph)
        {
            if (Format == 1)
            {
                int index = glyph - U16(data, Offset + 2);
                return index >= 0 && index < Count ? U16(data, Offset + 6 + (index * 2)) : 0;
            }

            int low = 0, high = Count - 1;
            while (low <= high)
            {
                int middle = (low + high) >>> 1;
                int range = Offset + 4 + (middle * 6);
                int start = U16(data, range), end = U16(data, range + 2);
                if (glyph >= start && glyph <= end)
                {
                    return U16(data, range + 4);
                }

                (low, high) = end < glyph ? (middle + 1, high) : (low, middle - 1);
            }

            return 0;
        }
    }

    /// <summary>
    /// What GDEF says of glyphs that lookup flags ask about: its glyph class, mark attachment class and mark glyph sets
    /// (OpenType spec, "GDEF — Glyph definition table"). Without a GDEF table, every glyph has class 0 and no flag
    /// skips it.
    /// </summary>
    private sealed class GlyphClasses
    {
        private readonly ReadOnlyMemory<byte> _gdef;
        private readonly ClassDefinition? _glyphClasses, _attachmentClasses;
        private readonly Coverage[] _markSets;

        private GlyphClasses(ReadOnlyMemory<byte> gdef, ClassDefinition? glyphClasses, ClassDefinition? attachmentClasses, Coverage[] markSets)
        {
            _gdef = gdef;
            _glyphClasses = glyphClasses;
            _attachmentClasses = attachmentClasses;
            _markSets = markSets;
        }

        public static GlyphClasses Read(ReadOnlyMemory<byte> memory)
        {
            ReadOnlySpan<byte> gdef = memory.Span;
            try
            {
                if (gdef.Length < 12 || U16(gdef, 0) != 1)
                {
                    return new GlyphClasses(memory, null, null, []);
                }

                Coverage[] sets = [];
                if (U16(gdef, 2) >= 2 && gdef.Length >= 14 && U16(gdef, 12) is var markSets and not 0)
                {
                    ReadOnlySpan<byte> table = gdef[markSets..];
                    int count = U16(table, 2);
                    sets = new Coverage[count];
                    for (int i = 0; i < count; i++)
                    {
                        sets[i] = Coverage.Read(gdef, markSets + (int)BinaryPrimitives.ReadUInt32BigEndian(table[(4 + (i * 4))..]));
                    }
                }

                int glyphClasses = U16(gdef, 4), attachmentClasses = U16(gdef, 10);
                return new GlyphClasses(memory, glyphClasses == 0 ? null : ClassDefinition.Read(gdef, glyphClasses),
                    attachmentClasses == 0 ? null : ClassDefinition.Read(gdef, attachmentClasses), sets);
            }
            catch (Exception error) when (error is ArgumentOutOfRangeException or FormatException)
            {
                return new GlyphClasses(memory, null, null, []); // a damaged GDEF: no glyph is skipped
            }
        }

        public int ClassOf(int glyph) => _glyphClasses?.ClassOf(_gdef.Span, glyph) ?? 0;

        public int AttachmentClassOf(int glyph) => _attachmentClasses?.ClassOf(_gdef.Span, glyph) ?? 0;

        public bool InMarkSet(int set, int glyph) => set < _markSets.Length && _markSets[set].IndexOf(_gdef.Span, glyph) >= 0;
    }
}
