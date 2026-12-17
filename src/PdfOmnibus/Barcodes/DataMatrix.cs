using System.Text;

namespace PdfOmnibus.Barcodes;

/// <summary>Which DataMatrix symbols to choose from.</summary>
public enum DataMatrixShape
{
    /// <summary>Square symbols, 10 × 10 to 144 × 144 modules: the usual choice.</summary>
    Square,

    /// <summary>Rectangular symbols, 8 × 18 to 16 × 48, for narrow spaces such as a label's edge.</summary>
    Rectangular,

    /// <summary>The smallest symbol of either shape.</summary>
    Any,
}

/// <summary>
/// A DataMatrix code, ECC 200 (ISO/IEC 16022:2006): the 24 square and 6 rectangular symbols, the data in the shortest
/// mix of ASCII (digits two to a codeword), C40, Text and Base 256 encodation.
/// <code>
/// page.Content.DrawBarcode(DataMatrix.Encode("PDF-2026-0042"), 72, 600, 60, 60);
/// </code>
/// Text that isn't ASCII is announced by an ECI, so readers that guess a character set read it right: ISO 8859-1 when it
/// fits, UTF-8 otherwise.
/// </summary>
public sealed class DataMatrix : MatrixBarcode
{
    // A symbol size (table 7): its rows and columns, a data region's rows and columns, data and error correction
    // codewords, and the Reed-Solomon blocks they are interleaved in.
    private sealed record Size(int Rows, int Columns, int RegionRows, int RegionColumns, int Data, int Ecc, int Blocks)
    {
        public bool Square => Rows == Columns;

        public int RegionsAcross => Columns / (RegionColumns + 2);

        public int RegionsDown => Rows / (RegionRows + 2);
    }

    private static readonly Size[] Sizes =
    [
        new(10, 10, 8, 8, 3, 5, 1), new(12, 12, 10, 10, 5, 7, 1), new(8, 18, 6, 16, 5, 7, 1),
        new(14, 14, 12, 12, 8, 10, 1), new(8, 32, 6, 14, 10, 11, 1), new(16, 16, 14, 14, 12, 12, 1),
        new(12, 26, 10, 24, 16, 14, 1), new(18, 18, 16, 16, 18, 14, 1), new(20, 20, 18, 18, 22, 18, 1),
        new(12, 36, 10, 16, 22, 18, 1), new(22, 22, 20, 20, 30, 20, 1), new(16, 36, 14, 16, 32, 24, 1),
        new(24, 24, 22, 22, 36, 24, 1), new(26, 26, 24, 24, 44, 28, 1), new(16, 48, 14, 22, 49, 28, 1),
        new(32, 32, 14, 14, 62, 36, 1), new(36, 36, 16, 16, 86, 42, 1), new(40, 40, 18, 18, 114, 48, 1),
        new(44, 44, 20, 20, 144, 56, 1), new(48, 48, 22, 22, 174, 68, 1), new(52, 52, 24, 24, 204, 84, 2),
        new(64, 64, 14, 14, 280, 112, 2), new(72, 72, 16, 16, 368, 144, 4), new(80, 80, 18, 18, 456, 192, 4),
        new(88, 88, 20, 20, 576, 224, 4), new(96, 96, 22, 22, 696, 272, 4), new(104, 104, 24, 24, 816, 336, 6),
        new(120, 120, 18, 18, 1050, 408, 6), new(132, 132, 20, 20, 1304, 496, 8), new(144, 144, 22, 22, 1558, 620, 10),
    ];

    private DataMatrix(string data, byte[] codewords, bool[,] modules)
        : base(data, 1, modules) => Codewords = codewords;

    /// <summary>The codewords in the order they are placed: data, padding, then the interleaved error correction.</summary>
    internal byte[] Codewords { get; }

    /// <summary>A DataMatrix code holding text, in the smallest symbol of the shape.</summary>
    /// <exception cref="ArgumentException">The text doesn't fit the largest symbol of the shape.</exception>
    public static DataMatrix Encode(string text, DataMatrixShape shape = DataMatrixShape.Square)
    {
        var (bytes, eci) = Bytes(text);
        return Build(text, bytes, eci, Sizes.Where(s => shape == DataMatrixShape.Any || s.Square == (shape == DataMatrixShape.Square)));
    }

    /// <summary>A DataMatrix code holding text, in the symbol of the given size, such as 16 × 48.</summary>
    /// <exception cref="ArgumentException">Not a DataMatrix size, or the text doesn't fit it.</exception>
    public static DataMatrix Encode(string text, int rows, int columns)
    {
        var (bytes, eci) = Bytes(text);
        return Build(text, bytes, eci, [Find(rows, columns)]);
    }

    /// <summary>A DataMatrix code holding bytes, with no ECI, in the smallest symbol of the shape.</summary>
    /// <exception cref="ArgumentException">The bytes don't fit the largest symbol of the shape.</exception>
    public static DataMatrix Encode(byte[] data, DataMatrixShape shape = DataMatrixShape.Square)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Build(Convert.ToHexString(data), data, 0, Sizes.Where(s => shape == DataMatrixShape.Any || s.Square == (shape == DataMatrixShape.Square)));
    }

    private static Size Find(int rows, int columns) =>
        Sizes.FirstOrDefault(s => s.Rows == rows && s.Columns == columns)
        ?? throw new ArgumentException($"{rows} × {columns} isn't a DataMatrix size; they are {string.Join(", ", Sizes.Select(s => $"{s.Rows} × {s.Columns}"))}.", nameof(rows));

    // The bytes and the ECI to announce them with: none for ASCII, 3 for ISO 8859-1, 26 for UTF-8.
    private static (byte[] Bytes, int Eci) Bytes(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Any(c => c > 255) ? (Encoding.UTF8.GetBytes(text), 26)
            : text.Any(c => c > 127) ? (Encoding.Latin1.GetBytes(text), 3)
            : (Encoding.Latin1.GetBytes(text), 0);
    }

    private static DataMatrix Build(string data, byte[] bytes, int eci, IEnumerable<Size> sizes)
    {
        var (codewords, optionalUnlatch) = Encodation.Encode(bytes, eci);
        Size? size = null;
        foreach (Size s in sizes.OrderBy(s => s.Data))
        {
            // A last unlatch from C40 or Text may go when the data ends exactly at the end of the symbol.
            if (s.Data >= codewords.Count || (optionalUnlatch && s.Data == codewords.Count - 1))
            {
                size = s;
                break;
            }
        }

        if (size is null)
        {
            Size largest = sizes.MaxBy(s => s.Data)!;
            throw new ArgumentException($"The data takes {codewords.Count} codewords; the largest DataMatrix symbol here, {largest.Rows} × {largest.Columns}, holds {largest.Data}.", nameof(data));
        }

        if (size.Data == codewords.Count - 1)
        {
            codewords.RemoveAt(codewords.Count - 1);
        }

        // Padding (5.2.3): 129, then 129 plus a pseudo-random number of the codeword's position, 253-state.
        for (bool first = true; codewords.Count < size.Data; first = false)
        {
            int position = codewords.Count + 1, pad = 129 + (((149 * position) % 253) + 1);
            codewords.Add((byte)(first ? 129 : pad > 254 ? pad - 254 : pad));
        }

        byte[] all = WithErrorCorrection([.. codewords], size);
        return new DataMatrix(data, all, Place(all, size));
    }

    // Each block takes every Blocks-th data codeword; its error correction codewords go in the same interleaved order
    // after the data (5.7.2). Of 144 × 144, the last two blocks have one data codeword fewer.
    private static byte[] WithErrorCorrection(byte[] data, Size size)
    {
        var result = new byte[size.Data + size.Ecc];
        data.CopyTo(result, 0);
        int eccPerBlock = size.Ecc / size.Blocks;
        for (int block = 0; block < size.Blocks; block++)
        {
            var blockData = new List<byte>();
            for (int i = block; i < size.Data; i += size.Blocks)
            {
                blockData.Add(data[i]);
            }

            byte[] ecc = ReedSolomon.DataMatrix.Codewords([.. blockData], eccPerBlock);
            for (int i = 0; i < eccPerBlock; i++)
            {
                result[size.Data + block + (i * size.Blocks)] = ecc[i];
            }
        }

        return result;
    }

    // ---------------------------------------------------------------- Placement (annex F)

    private static bool[,] Place(byte[] codewords, Size size)
    {
        int rows = size.RegionsDown * size.RegionRows, columns = size.RegionsAcross * size.RegionColumns;
        var placer = new Placer(codewords, rows, columns);
        placer.Place();

        // The mapping matrix split into data regions, each with its finder (solid left and bottom edges) and timing
        // (alternating top and right edges) around it.
        var modules = new bool[size.Rows, size.Columns];
        for (int r = 0; r < size.Rows; r++)
        {
            int regionRow = r % (size.RegionRows + 2);
            for (int c = 0; c < size.Columns; c++)
            {
                int regionColumn = c % (size.RegionColumns + 2);
                modules[r, c] = regionRow == size.RegionRows + 1 ? true // bottom edge
                    : regionColumn == 0 ? true // left edge
                    : regionRow == 0 ? c % 2 == 0 // top edge
                    : regionColumn == size.RegionColumns + 1 ? r % 2 == 1 // right edge
                    : placer.Dark(((r / (size.RegionRows + 2)) * size.RegionRows) + regionRow - 1, ((c / (size.RegionColumns + 2)) * size.RegionColumns) + regionColumn - 1);
            }
        }

        return modules;
    }

    // Places each codeword's eight bits in the "utah" shape along diagonals, with the four special corner shapes, as
    // annex F's algorithm does.
    private sealed class Placer(byte[] codewords, int rows, int columns)
    {
        private readonly sbyte[,] _bits = Filled(rows, columns);

        private static sbyte[,] Filled(int rows, int columns)
        {
            var bits = new sbyte[rows, columns];
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < columns; c++)
                {
                    bits[r, c] = -1;
                }
            }

            return bits;
        }

        public bool Dark(int row, int column) => _bits[row, column] == 1;

        public void Place()
        {
            int position = 0, row = 4, column = 0;
            do
            {
                if (row == rows && column == 0)
                {
                    Corner(position++, [(rows - 1, 0), (rows - 1, 1), (rows - 1, 2), (0, columns - 2), (0, columns - 1), (1, columns - 1), (2, columns - 1), (3, columns - 1)]);
                }

                if (row == rows - 2 && column == 0 && columns % 4 != 0)
                {
                    Corner(position++, [(rows - 3, 0), (rows - 2, 0), (rows - 1, 0), (0, columns - 4), (0, columns - 3), (0, columns - 2), (0, columns - 1), (1, columns - 1)]);
                }

                if (row == rows - 2 && column == 0 && columns % 8 == 4)
                {
                    Corner(position++, [(rows - 3, 0), (rows - 2, 0), (rows - 1, 0), (0, columns - 2), (0, columns - 1), (1, columns - 1), (2, columns - 1), (3, columns - 1)]);
                }

                if (row == rows + 4 && column == 2 && columns % 8 == 0)
                {
                    Corner(position++, [(rows - 1, 0), (rows - 1, columns - 1), (0, columns - 3), (0, columns - 2), (0, columns - 1), (1, columns - 3), (1, columns - 2), (1, columns - 1)]);
                }

                do // up and to the right
                {
                    if (row < rows && column >= 0 && _bits[row, column] < 0)
                    {
                        Utah(row, column, position++);
                    }

                    row -= 2;
                    column += 2;
                }
                while (row >= 0 && column < columns);

                row++;
                column += 3;
                do // down and to the left
                {
                    if (row >= 0 && column < columns && _bits[row, column] < 0)
                    {
                        Utah(row, column, position++);
                    }

                    row += 2;
                    column -= 2;
                }
                while (row < rows && column >= 0);

                row += 3;
                column++;
            }
            while (row < rows || column < columns);

            if (_bits[rows - 1, columns - 1] < 0) // the fixed pattern of an untouched lower right corner
            {
                _bits[rows - 1, columns - 1] = _bits[rows - 2, columns - 2] = 1;
                _bits[rows - 1, columns - 2] = _bits[rows - 2, columns - 1] = 0;
            }
        }

        private void Utah(int row, int column, int position) => Corner(position,
        [
            (row - 2, column - 2), (row - 2, column - 1), (row - 1, column - 2), (row - 1, column - 1),
            (row - 1, column), (row, column - 2), (row, column - 1), (row, column),
        ]);

        // Bit 1 (the most significant) to bit 8 of a codeword at eight places, wrapped around the edges as F.2 says.
        private void Corner(int position, (int Row, int Column)[] places)
        {
            for (int bit = 0; bit < 8; bit++)
            {
                var (row, column) = places[bit];
                if (row < 0)
                {
                    row += rows;
                    column += 4 - ((rows + 4) % 8);
                }

                if (column < 0)
                {
                    column += columns;
                    row += 4 - ((columns + 4) % 8);
                }

                _bits[row, column] = (sbyte)((codewords[position] >> (7 - bit)) & 1);
            }
        }
    }

    // ---------------------------------------------------------------- Encodation (5.2)

    private static class Encodation
    {
        private const int Ascii = 0, C40 = 1, Text = 4, Base256 = 7, States = 8; // C40 and Text take 3 states each: values mod 3
        private const int LatchC40 = 230, LatchBase256 = 231, UpperShift = 235, LatchText = 239, Eci = 241, Unlatch = 254;
        private const int Infinite = int.MaxValue / 2;

        // The fewest codewords for the bytes, by dynamic programming over (position, mode) with costs in thirds of a
        // codeword, as three C40 or Text values take two. C40 and Text segments end only on whole triples. Returns the
        // codewords, and whether the last is an unlatch that may be left out at the end of the symbol.
        public static (List<byte> Codewords, bool OptionalUnlatch) Encode(byte[] data, int eci)
        {
            int n = data.Length;
            var cost = new int[n + 1, States];
            var from = new (int Position, int State, bool Pair)[n + 1, States];
            for (int i = 0; i <= n; i++)
            {
                for (int s = 0; s < States; s++)
                {
                    cost[i, s] = Infinite;
                }
            }

            cost[0, Ascii] = 0;
            for (int i = 0; i <= n; i++)
            {
                // Latches and unlatches don't move: ASCII from a whole C40 or Text triple or a Base 256 run, then the latches.
                foreach (int s in new[] { C40, Text })
                {
                    Relax(cost, from, i, s, i, Ascii, 3, false);
                }

                Relax(cost, from, i, Base256, i, Ascii, 0, false);
                foreach (int s in new[] { C40, Text })
                {
                    Relax(cost, from, i, Ascii, i, s, 3, false);
                }

                Relax(cost, from, i, Ascii, i, Base256, 6, false); // the latch and a length codeword
                if (i == n)
                {
                    break;
                }

                byte b = data[i];
                if (i + 1 < n && IsDigit(b) && IsDigit(data[i + 1]))
                {
                    Relax(cost, from, i, Ascii, i + 2, Ascii, 3, true);
                }

                Relax(cost, from, i, Ascii, i + 1, Ascii, b > 127 ? 6 : 3, false);
                foreach (int mode in new[] { C40, Text })
                {
                    int values = Values(b, mode == Text).Count;
                    for (int r = 0; r < 3; r++)
                    {
                        Relax(cost, from, i, mode + r, i + 1, mode + ((r + values) % 3), values * 2, false);
                    }
                }

                Relax(cost, from, i, Base256, i + 1, Base256, 3, false);
            }

            // Retrace the cheapest way to the end, then write the codewords along it. Ending in C40 or Text is preferred
            // when it costs no more: its last unlatch may then be left out, if the symbol is full without it.
            int end = new[] { C40, Text }.Where(s => cost[n, s] + 3 <= cost[n, Ascii]).DefaultIfEmpty(Ascii).MinBy(s => cost[n, s]);
            var steps = new List<(int Position, int State, bool Pair)>();
            for (int position = n, state = end; position > 0 || state != Ascii;)
            {
                steps.Add((position, state, from[position, state].Pair));
                (position, state, _) = from[position, state];
            }

            steps.Reverse();
            if (end != Ascii)
            {
                steps.Add((n, Ascii, false)); // the unlatch
            }

            return Write(data, eci, steps);
        }

        private static void Relax(int[,] cost, (int, int, bool)[,] from, int i, int s, int j, int t, int step, bool pair)
        {
            if (cost[i, s] < Infinite && cost[i, s] + step < cost[j, t])
            {
                cost[j, t] = cost[i, s] + step;
                from[j, t] = (i, s, pair);
            }
        }

        private static bool IsDigit(byte b) => b is >= (byte)'0' and <= (byte)'9';

        private static int Mode(int state) => state switch { Ascii => Ascii, < Text => C40, < Base256 => Text, _ => Base256 };

        private static (List<byte>, bool) Write(byte[] data, int eci, List<(int Position, int State, bool Pair)> steps)
        {
            var codewords = new List<byte>();
            if (eci > 0)
            {
                codewords.Add(Eci);
                codewords.Add((byte)(eci + 1)); // an ECI below 127 in one codeword, plus 1 (5.4.1)
            }

            var values = new List<int>();
            int base256Start = -1, mode = Ascii, at = 0;
            bool optionalUnlatch = false;
            foreach (var (position, state, pair) in steps)
            {
                int next = Mode(state);
                if (position == at)
                {
                    // A latch or an unlatch. An unlatch from C40 or Text as the very last step may be left out.
                    optionalUnlatch = mode is C40 or Text && position == data.Length;
                    if (mode == Base256)
                    {
                        EndBase256(codewords, base256Start);
                    }
                    else if (mode is C40 or Text)
                    {
                        codewords.Add(Unlatch);
                    }

                    if (next == Base256)
                    {
                        codewords.Add(LatchBase256);
                        base256Start = codewords.Count;
                    }
                    else if (next != Ascii)
                    {
                        codewords.Add(next == C40 ? (byte)LatchC40 : (byte)LatchText);
                    }

                    mode = next;
                    continue;
                }

                byte b = data[at];
                switch (mode)
                {
                    case Ascii when pair:
                        codewords.Add((byte)(130 + ((b - '0') * 10) + (data[at + 1] - '0')));
                        break;
                    case Ascii when b > 127:
                        codewords.Add(UpperShift);
                        codewords.Add((byte)(b - 127));
                        break;
                    case Ascii:
                        codewords.Add((byte)(b + 1));
                        break;
                    case C40 or Text:
                        values.AddRange(Values(b, mode == Text));
                        for (; values.Count >= 3; values.RemoveRange(0, 3))
                        {
                            int packed = (1600 * values[0]) + (40 * values[1]) + values[2] + 1;
                            codewords.Add((byte)(packed >> 8));
                            codewords.Add((byte)(packed & 0xFF));
                        }

                        break;
                    default:
                        codewords.Add(b); // randomized with the length once the run ends
                        break;
                }

                at = position;
            }

            // The path ends in ASCII: a C40 or Text segment was closed by an unlatch, a Base 256 run by its length.
            return (codewords, optionalUnlatch);
        }

        // A Base 256 run: its length in one codeword (to 249) or two, then everything after the latch randomized
        // with the 255-state algorithm of its position (5.2.9).
        private static void EndBase256(List<byte> codewords, int start)
        {
            int length = codewords.Count - start;
            byte[] header = length <= 249 ? [(byte)length] : [(byte)((length / 250) + 249), (byte)(length % 250)];
            codewords.InsertRange(start, header);
            for (int i = start; i < codewords.Count; i++)
            {
                int position = i + 1, value = codewords[i] + (((149 * position) % 255) + 1);
                codewords[i] = (byte)(value <= 255 ? value : value - 256);
            }
        }

        // A byte's C40 or Text values (5.2.5, table C.1 and C.2): the basic set takes one, the shift sets two,
        // bytes above 127 an upper shift first.
        private static List<int> Values(byte b, bool text)
        {
            if (b > 127)
            {
                return [1, 30, .. Values((byte)(b - 128), text)];
            }

            char c = (char)b;
            if (c == ' ')
            {
                return [3];
            }

            if (char.IsAsciiDigit(c))
            {
                return [c - '0' + 4];
            }

            if (text ? char.IsAsciiLetterLower(c) : char.IsAsciiLetterUpper(c))
            {
                return [c - (text ? 'a' : 'A') + 14];
            }

            if (c < 32)
            {
                return [0, c];
            }

            if (c is >= '!' and <= '/')
            {
                return [1, c - '!'];
            }

            if (c is >= ':' and <= '@')
            {
                return [1, c - ':' + 15];
            }

            if (c is >= '[' and <= '_')
            {
                return [1, c - '[' + 22];
            }

            // Shift 3: ` then the other case of letters, then { | } ~ DEL.
            return [2, c == '`' ? 0 : char.IsAsciiLetter(c) ? char.ToLowerInvariant(c) - 'a' + 1 : c - '{' + 27];
        }
    }
}
