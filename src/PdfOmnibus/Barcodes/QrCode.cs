using System.Text;

namespace PdfOmnibus.Barcodes;

/// <summary>How much of a QR code can be damaged and still read (ISO/IEC 18004, 5.3.8); more costs room.</summary>
public enum QrErrorCorrection
{
    /// <summary>L: about 7% of the codewords can be restored.</summary>
    Low,

    /// <summary>M: about 15%; the usual choice.</summary>
    Medium,

    /// <summary>Q: about 25%.</summary>
    Quartile,

    /// <summary>H: about 30%, for codes that get dirty or carry a logo.</summary>
    High,
}

/// <summary>
/// A QR code (ISO/IEC 18004:2015, model 2): versions 1 to 40, the four error correction levels, the text in the
/// shortest mix of numeric, alphanumeric and byte segments, UTF-8 with an ECI when it isn't ASCII.
/// <code>
/// page.Content.DrawBarcode(QrCode.Encode("https://example.org/invoice/2026-0043"), 72, 600, 100, 100);
/// </code>
/// </summary>
public sealed class QrCode : MatrixBarcode
{
    private QrCode(string data, int version, QrErrorCorrection level, int mask, byte[] codewords, bool[,] modules)
        : base(data, 4, modules)
    {
        Version = version;
        ErrorCorrection = level;
        Mask = mask;
        Codewords = codewords;
    }

    /// <summary>The version, 1 to 40: a version-n symbol is 4n + 17 modules square.</summary>
    public int Version { get; }

    /// <summary>The error correction level.</summary>
    public QrErrorCorrection ErrorCorrection { get; }

    /// <summary>The data mask, 0 to 7: the one of the eight that scores the lowest penalty, unless one was given.</summary>
    public int Mask { get; }

    /// <summary>The codewords in the order they are placed: the data and error correction blocks interleaved.</summary>
    internal byte[] Codewords { get; }

    /// <summary>
    /// A QR code holding text. Runs of digits go in numeric mode, of capitals and $%*+-./: and space in alphanumeric,
    /// the rest in byte mode, switching where it saves room. Text that isn't ASCII is UTF-8, announced by an ECI.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="errorCorrection">The error correction level, Medium by default.</param>
    /// <param name="version">The version, 1 to 40, or 0 for the smallest the text fits in.</param>
    /// <param name="mask">The data mask, 0 to 7, or -1 for the best.</param>
    /// <exception cref="ArgumentException">The text doesn't fit the version, or any version at this level.</exception>
    public static QrCode Encode(string text, QrErrorCorrection errorCorrection = QrErrorCorrection.Medium, int version = 0, int mask = -1)
    {
        ArgumentNullException.ThrowIfNull(text);
        Rune[] runes = [.. text.EnumerateRunes()];
        bool utf8 = runes.Any(r => r.Value > 127);
        var segmentations = new Dictionary<int, BitWriter?>();
        return Build(text, errorCorrection, version, mask, v =>
        {
            int group = v <= 9 ? 9 : v <= 26 ? 26 : 40; // the versions share their count indicator lengths
            if (!segmentations.TryGetValue(group, out BitWriter? bits))
            {
                segmentations[group] = bits = Segments(runes, group, utf8);
            }

            return bits;
        });
    }

    /// <summary>A QR code holding bytes, in one byte mode segment, with no ECI: how a reader shows them is up to it.</summary>
    /// <exception cref="ArgumentException">The bytes don't fit the version, or any version at this level.</exception>
    public static QrCode Encode(byte[] data, QrErrorCorrection errorCorrection = QrErrorCorrection.Medium, int version = 0, int mask = -1)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Build(Convert.ToHexString(data), errorCorrection, version, mask, v =>
        {
            if (data.Length >= 1 << CountBits(Mode.Byte, v))
            {
                return null;
            }

            var bits = new BitWriter();
            bits.Append((int)Mode.Byte, 4);
            bits.Append(data.Length, CountBits(Mode.Byte, v));
            foreach (byte b in data)
            {
                bits.Append(b, 8);
            }

            return bits;
        });
    }

    private static QrCode Build(string data, QrErrorCorrection level, int version, int mask, Func<int, BitWriter?> encode)
    {
        if (!Enum.IsDefined(level))
        {
            throw new ArgumentOutOfRangeException(nameof(level), level, "Not an error correction level.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(mask, -1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(mask, 7);
        if (version is < 0 or > 40)
        {
            throw new ArgumentOutOfRangeException(nameof(version), version, "A QR code's version is 1 to 40, or 0 for the smallest that fits.");
        }

        BitWriter? bits = null;
        int chosen = 0;
        for (int v = version == 0 ? 1 : version; v <= (version == 0 ? 40 : version); v++)
        {
            bits = encode(v);
            if (bits is not null && bits.Length <= DataCodewords(v, level) * 8)
            {
                chosen = v;
                break;
            }
        }

        if (chosen == 0)
        {
            string needs = version == 0 ? "version 40 holds" : $"version {version} holds";
            int smallest = Enumerable.Range(1, 40).FirstOrDefault(v => encode(v) is { } b && b.Length <= DataCodewords(v, level) * 8);
            throw new ArgumentException(
                $"The data doesn't fit a QR code at level {level}: {needs} {DataCodewords(version == 0 ? 40 : version, level)} codewords of data" +
                (smallest > 0 ? $"; it needs version {smallest}." : "; use a lower level or less data."), nameof(data));
        }

        // The terminator, padding to a byte, then the pad codewords 11101100 and 00010001 (7.4.10).
        int capacity = DataCodewords(chosen, level) * 8;
        bits!.Append(0, Math.Min(4, capacity - bits.Length));
        bits.Append(0, (8 - (bits.Length % 8)) % 8);
        for (int pad = 0xEC; bits.Length < capacity; pad ^= 0xEC ^ 0x11)
        {
            bits.Append(pad, 8);
        }

        byte[] codewords = Interleave(bits.ToBytes(), chosen, level);
        var symbol = new Symbol(chosen);
        symbol.DrawFunctionPatterns();
        symbol.DrawCodewords(codewords);
        int best = mask;
        if (mask < 0)
        {
            int lowest = int.MaxValue;
            for (int m = 0; m < 8; m++)
            {
                symbol.ApplyMask(m);
                symbol.DrawFormat(level, m);
                int penalty = symbol.Penalty();
                if (penalty < lowest)
                {
                    (lowest, best) = (penalty, m);
                }

                symbol.ApplyMask(m); // a mask is an XOR: applying it again takes it off
            }
        }

        symbol.ApplyMask(best);
        symbol.DrawFormat(level, best);
        return new QrCode(data, chosen, level, best, codewords, symbol.Modules);
    }

    // ---------------------------------------------------------------- Segments

    private enum Mode
    {
        Numeric = 1,
        Alphanumeric = 2,
        Byte = 4,
        Eci = 7,
    }

    private const string AlphanumericCharacters = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";

    // The character count indicator's length (table 3), by version.
    private static int CountBits(Mode mode, int version) => mode switch
    {
        Mode.Numeric => version <= 9 ? 10 : version <= 26 ? 12 : 14,
        Mode.Alphanumeric => version <= 9 ? 9 : version <= 26 ? 11 : 13,
        _ => version <= 9 ? 8 : 16,
    };

    private static bool IsNumeric(Rune r) => r.Value is >= '0' and <= '9';

    private static bool IsAlphanumeric(Rune r) => r.Value < 128 && AlphanumericCharacters.Contains((char)r.Value, StringComparison.Ordinal);

    // The bit stream of the text for versions sharing count lengths with `version`: the shortest mix of modes, by dynamic
    // programming over the mode each character is in (costs in sixths of a bit, as digits take 10/3 bits and
    // alphanumeric characters 11/2); null when a segment is too long for its count indicator.
    private static BitWriter? Segments(Rune[] runes, int version, bool utf8)
    {
        Mode[] modes = [Mode.Byte, Mode.Alphanumeric, Mode.Numeric];
        int[] head = [.. modes.Select(m => (4 + CountBits(m, version)) * 6)];
        int[] previous = [.. head];
        var from = new int[runes.Length, 3]; // the mode index character i is in, when in state j after it; -1 none
        for (int i = 0; i < runes.Length; i++)
        {
            var current = new int[3];
            for (int j = 0; j < 3; j++)
            {
                from[i, j] = -1;
                current[j] = int.MaxValue;
            }

            (current[0], from[i, 0]) = (previous[0] + (runes[i].Utf8SequenceLength * 8 * 6), 0);
            if (IsAlphanumeric(runes[i]))
            {
                (current[1], from[i, 1]) = (previous[1] + 33, 1);
            }

            if (IsNumeric(runes[i]))
            {
                (current[2], from[i, 2]) = (previous[2] + 20, 2);
            }

            // Ending this character's segment and starting one in another mode: whole bits, then that mode's header.
            var ended = (int[])current.Clone();
            for (int j = 0; j < 3; j++)
            {
                for (int k = 0; k < 3; k++)
                {
                    if (k != j && ended[k] != int.MaxValue)
                    {
                        int cost = ((ended[k] + 5) / 6 * 6) + head[j];
                        if (cost < current[j])
                        {
                            (current[j], from[i, j]) = (cost, k);
                        }
                    }
                }
            }

            previous = current;
        }

        var characterModes = new Mode[runes.Length];
        int state = Array.IndexOf(previous, previous.Min());
        for (int i = runes.Length - 1; i >= 0; i--)
        {
            state = from[i, state];
            characterModes[i] = modes[state];
        }

        var bits = new BitWriter();
        if (utf8)
        {
            bits.Append((int)Mode.Eci, 4);
            bits.Append(26, 8); // ECI 000026: UTF-8
        }

        for (int start = 0; start < runes.Length;)
        {
            Mode mode = characterModes[start];
            int end = start;
            while (end < runes.Length && characterModes[end] == mode)
            {
                end++;
            }

            ReadOnlySpan<Rune> part = runes.AsSpan(start, end - start);
            int count = mode == Mode.Byte ? part.ToArray().Sum(r => r.Utf8SequenceLength) : part.Length;
            if (count >= 1 << CountBits(mode, version))
            {
                return null;
            }

            bits.Append((int)mode, 4);
            bits.Append(count, CountBits(mode, version));
            AppendData(bits, mode, part);
            start = end;
        }

        return bits;
    }

    private static void AppendData(BitWriter bits, Mode mode, ReadOnlySpan<Rune> part)
    {
        switch (mode)
        {
            case Mode.Numeric: // three digits in 10 bits, two in 7, one in 4
                for (int i = 0; i < part.Length; i += 3)
                {
                    int n = Math.Min(3, part.Length - i), value = 0;
                    for (int d = 0; d < n; d++)
                    {
                        value = (value * 10) + (part[i + d].Value - '0');
                    }

                    bits.Append(value, (n * 3) + 1);
                }

                break;
            case Mode.Alphanumeric: // pairs in 11 bits as 45a + b, one left over in 6
                for (int i = 0; i < part.Length; i += 2)
                {
                    int a = AlphanumericCharacters.IndexOf((char)part[i].Value, StringComparison.Ordinal);
                    if (i + 1 < part.Length)
                    {
                        bits.Append((a * 45) + AlphanumericCharacters.IndexOf((char)part[i + 1].Value, StringComparison.Ordinal), 11);
                    }
                    else
                    {
                        bits.Append(a, 6);
                    }
                }

                break;
            default:
                Span<byte> utf8 = stackalloc byte[4];
                foreach (Rune r in part)
                {
                    int length = r.EncodeToUtf8(utf8);
                    for (int b = 0; b < length; b++)
                    {
                        bits.Append(utf8[b], 8);
                    }
                }

                break;
        }
    }

    // ---------------------------------------------------------------- Codewords

    // Error correction codewords per block and the number of blocks (table 9), by level (L, M, Q, H) and version.
    private static readonly int[][] EccPerBlock =
    [
        [-1, 7, 10, 15, 20, 26, 18, 20, 24, 30, 18, 20, 24, 26, 30, 22, 24, 28, 30, 28, 28, 28, 28, 30, 30, 26, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30],
        [-1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28],
        [-1, 13, 22, 18, 26, 18, 24, 18, 22, 20, 24, 28, 26, 24, 20, 30, 24, 28, 28, 26, 30, 28, 30, 30, 30, 30, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30],
        [-1, 17, 28, 22, 16, 22, 28, 26, 26, 24, 28, 24, 28, 22, 24, 24, 30, 28, 28, 26, 28, 30, 24, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30],
    ];

    private static readonly int[][] Blocks =
    [
        [-1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 4, 4, 4, 4, 4, 6, 6, 6, 6, 7, 8, 8, 9, 9, 10, 12, 12, 12, 13, 14, 15, 16, 17, 18, 19, 19, 20, 21, 22, 24, 25],
        [-1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49],
        [-1, 1, 1, 2, 2, 4, 4, 6, 6, 8, 8, 8, 10, 12, 16, 12, 17, 16, 18, 21, 20, 23, 23, 25, 27, 29, 34, 34, 35, 38, 40, 43, 45, 48, 51, 53, 56, 59, 62, 65, 68],
        [-1, 1, 1, 2, 4, 4, 4, 5, 6, 8, 8, 11, 11, 16, 16, 18, 16, 19, 21, 25, 25, 25, 34, 30, 32, 35, 37, 40, 42, 45, 48, 51, 54, 57, 60, 63, 66, 70, 74, 77, 81],
    ];

    // The modules left for codewords once the function patterns and format and version information are placed.
    private static int RawModules(int version)
    {
        int result = (((16 * version) + 128) * version) + 64;
        if (version >= 2)
        {
            int alignments = (version / 7) + 2;
            result -= (((25 * alignments) - 10) * alignments) - 55;
            if (version >= 7)
            {
                result -= 36;
            }
        }

        return result;
    }

    internal static int DataCodewords(int version, QrErrorCorrection level) =>
        (RawModules(version) / 8) - (EccPerBlock[(int)level][version] * Blocks[(int)level][version]);

    // Splits the data into blocks, the last ones a codeword longer, adds each block's error correction, and interleaves
    // them: the first codeword of every block, then the second, ..., then the error correction the same way (7.6).
    private static byte[] Interleave(byte[] data, int version, QrErrorCorrection level)
    {
        int blocks = Blocks[(int)level][version], ecc = EccPerBlock[(int)level][version], total = RawModules(version) / 8;
        int shortBlocks = blocks - (total % blocks), shortLength = (total / blocks) - ecc;
        var dataBlocks = new byte[blocks][];
        var eccBlocks = new byte[blocks][];
        for (int b = 0, at = 0; b < blocks; b++)
        {
            int length = shortLength + (b < shortBlocks ? 0 : 1);
            dataBlocks[b] = data[at..(at + length)];
            eccBlocks[b] = ReedSolomon.Qr.Codewords(dataBlocks[b], ecc);
            at += length;
        }

        var result = new List<byte>(total);
        for (int i = 0; i <= shortLength; i++)
        {
            result.AddRange(dataBlocks.Where(block => i < block.Length).Select(block => block[i]));
        }

        for (int i = 0; i < ecc; i++)
        {
            result.AddRange(eccBlocks.Select(block => block[i]));
        }

        return [.. result];
    }

    // ---------------------------------------------------------------- The symbol

    private sealed class Symbol
    {
        private readonly int _size;
        private readonly int _version;
        private readonly bool[,] _function;

        public Symbol(int version)
        {
            _version = version;
            _size = (version * 4) + 17;
            Modules = new bool[_size, _size];
            _function = new bool[_size, _size];
        }

        public bool[,] Modules { get; }

        private void Set(int x, int y, bool dark)
        {
            Modules[y, x] = dark;
            _function[y, x] = true;
        }

        public void DrawFunctionPatterns()
        {
            for (int i = 0; i < _size; i++)
            {
                Set(6, i, i % 2 == 0); // timing patterns
                Set(i, 6, i % 2 == 0);
            }

            foreach (var (x, y) in new[] { (3, 3), (_size - 4, 3), (3, _size - 4) })
            {
                for (int dy = -4; dy <= 4; dy++)
                {
                    for (int dx = -4; dx <= 4; dx++)
                    {
                        int distance = Math.Max(Math.Abs(dx), Math.Abs(dy));
                        if (x + dx >= 0 && x + dx < _size && y + dy >= 0 && y + dy < _size)
                        {
                            Set(x + dx, y + dy, distance is not 2 and not 4); // the finder and its light separator
                        }
                    }
                }
            }

            int[] positions = AlignmentPositions(_version);
            int last = positions.Length - 1;
            for (int i = 0; i <= last; i++)
            {
                for (int j = 0; j <= last; j++)
                {
                    if ((i, j) is not (0, 0) && (i, j) != (0, last) && (i, j) != (last, 0))
                    {
                        for (int dy = -2; dy <= 2; dy++)
                        {
                            for (int dx = -2; dx <= 2; dx++)
                            {
                                Set(positions[i] + dx, positions[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
                            }
                        }
                    }
                }
            }

            DrawFormat(QrErrorCorrection.Medium, 0); // reserves the format areas; drawn for real once the mask is known
            if (_version >= 7)
            {
                // The version in 6 bits and its BCH (18, 6) code, generator x¹² + x¹¹ + x¹⁰ + x⁹ + x⁸ + x⁵ + x² + 1 (7.10).
                int remainder = _version;
                for (int i = 0; i < 12; i++)
                {
                    remainder = (remainder << 1) ^ ((remainder >> 11) * 0x1F25);
                }

                int bits = (_version << 12) | remainder;
                for (int i = 0; i < 18; i++)
                {
                    bool dark = ((bits >> i) & 1) != 0;
                    int a = _size - 11 + (i % 3), b = i / 3;
                    Set(a, b, dark);
                    Set(b, a, dark);
                }
            }
        }

        // The centres of the alignment patterns along each axis (annex E): 6, then evenly spaced up to size - 7.
        internal static int[] AlignmentPositions(int version)
        {
            if (version == 1)
            {
                return [];
            }

            int count = (version / 7) + 2, size = (version * 4) + 17;
            int step = (((version * 8) + (count * 3) + 5) / ((count * 4) - 4)) * 2;
            var result = new int[count];
            result[0] = 6;
            for (int i = count - 1, position = size - 7; i >= 1; i--, position -= step)
            {
                result[i] = position;
            }

            return result;
        }

        // The level and mask in 5 bits, their BCH (15, 5) code (generator x¹⁰ + x⁸ + x⁵ + x⁴ + x² + x + 1), XOR 101010000010010 (7.9).
        public void DrawFormat(QrErrorCorrection level, int mask)
        {
            int levelBits = level switch { QrErrorCorrection.Low => 1, QrErrorCorrection.Medium => 0, QrErrorCorrection.Quartile => 3, _ => 2 };
            int data = (levelBits << 3) | mask, remainder = data;
            for (int i = 0; i < 10; i++)
            {
                remainder = (remainder << 1) ^ ((remainder >> 9) * 0x537);
            }

            int bits = ((data << 10) | remainder) ^ 0x5412;
            bool Bit(int i) => ((bits >> i) & 1) != 0;

            // Around the top left finder.
            for (int i = 0; i <= 5; i++)
            {
                Set(8, i, Bit(i));
            }

            Set(8, 7, Bit(6));
            Set(8, 8, Bit(7));
            Set(7, 8, Bit(8));
            for (int i = 9; i < 15; i++)
            {
                Set(14 - i, 8, Bit(i));
            }

            // Split between the other two finders, and the dark module.
            for (int i = 0; i < 8; i++)
            {
                Set(_size - 1 - i, 8, Bit(i));
            }

            for (int i = 8; i < 15; i++)
            {
                Set(8, _size - 15 + i, Bit(i));
            }

            Set(8, _size - 8, true);
        }

        // In two-module columns from the bottom right, up then down, skipping the vertical timing pattern (7.7.3).
        public void DrawCodewords(byte[] codewords)
        {
            int bit = 0;
            for (int right = _size - 1; right >= 1; right -= 2)
            {
                if (right == 6)
                {
                    right = 5;
                }

                bool upward = ((right + 1) & 2) == 0;
                for (int vertical = 0; vertical < _size; vertical++)
                {
                    int y = upward ? _size - 1 - vertical : vertical;
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j;
                        if (!_function[y, x] && bit < codewords.Length * 8)
                        {
                            Modules[y, x] = ((codewords[bit >> 3] >> (7 - (bit & 7))) & 1) != 0;
                            bit++;
                        }
                    }
                }
            }
        }

        // The eight data masks (table 10), i the row and j the column: where the condition holds, the module flips.
        public void ApplyMask(int mask)
        {
            for (int i = 0; i < _size; i++)
            {
                for (int j = 0; j < _size; j++)
                {
                    bool flip = mask switch
                    {
                        0 => (i + j) % 2 == 0,
                        1 => i % 2 == 0,
                        2 => j % 3 == 0,
                        3 => (i + j) % 3 == 0,
                        4 => ((i / 2) + (j / 3)) % 2 == 0,
                        5 => ((i * j) % 2) + ((i * j) % 3) == 0,
                        6 => (((i * j) % 2) + ((i * j) % 3)) % 2 == 0,
                        _ => (((i + j) % 2) + ((i * j) % 3)) % 2 == 0,
                    };
                    if (flip && !_function[i, j])
                    {
                        Modules[i, j] = !Modules[i, j];
                    }
                }
            }
        }

        // The penalty of the masked symbol (7.8.3, table 11): runs of five or more, 2 × 2 blocks, finder-like
        // 1:1:3:1:1 patterns beside four light modules (the quiet zone counts as light), and the share of dark modules.
        public int Penalty()
        {
            int penalty = 0, dark = 0;
            for (int line = 0; line < _size; line++)
            {
                foreach (bool rows in new[] { true, false })
                {
                    bool At(int k) => rows ? Modules[line, k] : Modules[k, line];
                    bool Light(int from, int to)
                    {
                        for (int k = Math.Max(from, 0); k < Math.Min(to, _size); k++)
                        {
                            if (At(k))
                            {
                                return false;
                            }
                        }

                        return true;
                    }

                    for (int k = 0, run = 0; k <= _size; k++)
                    {
                        if (k < _size && k > 0 && At(k) == At(k - 1))
                        {
                            run++;
                            continue;
                        }

                        if (run >= 5)
                        {
                            penalty += 3 + (run - 5);
                        }

                        run = 1;
                    }

                    for (int k = 0; k + 6 < _size; k++)
                    {
                        if (At(k) && !At(k + 1) && At(k + 2) && At(k + 3) && At(k + 4) && !At(k + 5) && At(k + 6)
                            && (Light(k - 4, k) || Light(k + 7, k + 11)))
                        {
                            penalty += 40;
                        }
                    }
                }

                for (int k = 0; k < _size; k++)
                {
                    dark += Modules[line, k] ? 1 : 0;
                    if (line + 1 < _size && k + 1 < _size && Modules[line, k] == Modules[line, k + 1]
                        && Modules[line, k] == Modules[line + 1, k] && Modules[line, k] == Modules[line + 1, k + 1])
                    {
                        penalty += 3;
                    }
                }
            }

            int total = _size * _size;
            return penalty + (Math.Abs((dark * 2) - total) * 10 / total * 10);
        }
    }

    private sealed class BitWriter
    {
        private readonly List<bool> _bits = [];

        public int Length => _bits.Count;

        public void Append(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                _bits.Add(((value >> i) & 1) != 0);
            }
        }

        public byte[] ToBytes()
        {
            var bytes = new byte[_bits.Count / 8];
            for (int i = 0; i < _bits.Count; i++)
            {
                if (_bits[i])
                {
                    bytes[i >> 3] |= (byte)(0x80 >> (i & 7));
                }
            }

            return bytes;
        }
    }
}
