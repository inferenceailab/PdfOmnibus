namespace PdfOmnibus.Images.Ccitt;

/// <summary>
/// The codes of CCITT fax data (ITU-T T.4, Tables 2 to 4; T.6 uses the same): run lengths of white and black, and the
/// modes of two-dimensional coding. Written as bit strings, as the recommendation prints them, and made into lookups
/// on the next bits for decoding.
/// </summary>
internal static class CcittCodes
{
    /// <summary>How many bits a run lookup reads: the longest run code, a black make-up code, has 13.</summary>
    public const int RunBits = 13;

    /// <summary>How many bits the mode lookup reads: the longest mode code, VL3 and VR3, has 7.</summary>
    public const int ModeBits = 7;

    /// <summary>The end-of-line code (T.4, 4.1.2): eleven 0 bits and a 1, which no other code has.</summary>
    public const int EndOfLine = 1;

    /// <summary>Its length in bits.</summary>
    public const int EndOfLineBits = 12;

    // T.4, Table 2: terminating codes, run lengths 0 to 63.
    private static readonly string[] WhiteTerminating =
    [
        "00110101", "000111", "0111", "1000", "1011", "1100", "1110", "1111",
        "10011", "10100", "00111", "01000", "001000", "000011", "110100", "110101",
        "101010", "101011", "0100111", "0001100", "0001000", "0010111", "0000011", "0000100",
        "0101000", "0101011", "0010011", "0100100", "0011000", "00000010", "00000011", "00011010",
        "00011011", "00010010", "00010011", "00010100", "00010101", "00010110", "00010111", "00101000",
        "00101001", "00101010", "00101011", "00101100", "00101101", "00000100", "00000101", "00001010",
        "00001011", "01010010", "01010011", "01010100", "01010101", "00100100", "00100101", "01011000",
        "01011001", "01011010", "01011011", "01001010", "01001011", "00110010", "00110011", "00110100",
    ];

    private static readonly string[] BlackTerminating =
    [
        "0000110111", "010", "11", "10", "011", "0011", "0010", "00011",
        "000101", "000100", "0000100", "0000101", "0000111", "00000100", "00000111", "000011000",
        "0000010111", "0000011000", "0000001000", "00001100111", "00001101000", "00001101100", "00000110111", "00000101000",
        "00000010111", "00000011000", "000011001010", "000011001011", "000011001100", "000011001101", "000001101000", "000001101001",
        "000001101010", "000001101011", "000011010010", "000011010011", "000011010100", "000011010101", "000011010110", "000011010111",
        "000001101100", "000001101101", "000011011010", "000011011011", "000001010100", "000001010101", "000001010110", "000001010111",
        "000001100100", "000001100101", "000001010010", "000001010011", "000000100100", "000000110111", "000000111000", "000000100111",
        "000000101000", "000001011000", "000001011001", "000000101011", "000000101100", "000001011010", "000001100110", "000001100111",
    ];

    // T.4, Table 3: make-up codes, run lengths 64 to 1728 by 64.
    private static readonly string[] WhiteMakeUp =
    [
        "11011", "10010", "010111", "0110111", "00110110", "00110111", "01100100", "01100101", "01101000",
        "01100111", "011001100", "011001101", "011010010", "011010011", "011010100", "011010101", "011010110",
        "011010111", "011011000", "011011001", "011011010", "011011011", "010011000", "010011001", "010011010",
        "011000", "010011011",
    ];

    private static readonly string[] BlackMakeUp =
    [
        "0000001111", "000011001000", "000011001001", "000001011011", "000000110011", "000000110100", "000000110101",
        "0000001101100", "0000001101101", "0000001001010", "0000001001011", "0000001001100", "0000001001101",
        "0000001110010", "0000001110011", "0000001110100", "0000001110101", "0000001110110", "0000001110111",
        "0000001010010", "0000001010011", "0000001010100", "0000001010101", "0000001011010", "0000001011011",
        "0000001100100", "0000001100101",
    ];

    // T.4, Table 3 (continued): the make-up codes both colors share, run lengths 1792 to 2560 by 64.
    private static readonly string[] ExtendedMakeUp =
    [
        "00000001000", "00000001100", "00000001101", "000000010010", "000000010011", "000000010100", "000000010101",
        "000000010110", "000000010111", "000000011100", "000000011101", "000000011110", "000000011111",
    ];

    /// <summary>The modes of two-dimensional coding a lookup gives (T.4, 4.2.1.3.2, Table 4).</summary>
    public const int Pass = 1, Horizontal = 2, Extension = 3, Vertical = 7; // vertical: Vertical + (a1 - b1), 4 to 10

    // T.4, Table 4: P, H, V0, VR1 to VR3, VL1 to VL3, and the extension code that starts uncompressed mode.
    private static readonly (string Code, int Mode)[] ModeCodes =
    [
        ("0001", Pass), ("001", Horizontal), ("1", Vertical), ("011", Vertical + 1), ("000011", Vertical + 2),
        ("0000011", Vertical + 3), ("010", Vertical - 1), ("000010", Vertical - 2), ("0000010", Vertical - 3), ("0000001", Extension),
    ];

    /// <summary>The next 13 bits → (code length &lt;&lt; 12) | run length of a white run code; 0 where none starts so.</summary>
    public static readonly ushort[] WhiteRuns = RunLookup(WhiteTerminating, WhiteMakeUp);

    /// <summary>The same for black run codes.</summary>
    public static readonly ushort[] BlackRuns = RunLookup(BlackTerminating, BlackMakeUp);

    /// <summary>The next 7 bits → (code length &lt;&lt; 4) | mode; 0 where no mode code starts so (an EOL, or damage).</summary>
    public static readonly byte[] Modes = ModeLookup();

    /// <summary>The codes of a run of one color, as (code, length) pairs, the make-up codes before the terminating one
    /// (T.4, 4.1.1): 2560 while more than 2560 + 63 is left, then a make-up code for the multiple of 64, then the rest.</summary>
    public static void Run(int length, bool white, List<(int Code, int Length)> codes)
    {
        while (length > 2560 + 63)
        {
            codes.Add(Parse(ExtendedMakeUp[^1]));
            length -= 2560;
        }

        if (length >= 64)
        {
            int makeUp = length / 64;
            codes.Add(Parse(makeUp <= 27 ? (white ? WhiteMakeUp : BlackMakeUp)[makeUp - 1] : ExtendedMakeUp[makeUp - 28]));
        }

        codes.Add(Parse((white ? WhiteTerminating : BlackTerminating)[length % 64]));
    }

    /// <summary>The code of a mode, as (code, length).</summary>
    public static (int Code, int Length) Mode(int mode) => Parse(ModeCodes.First(entry => entry.Mode == mode).Code);

    private static ushort[] RunLookup(string[] terminating, string[] makeUp)
    {
        var lookup = new ushort[1 << RunBits];
        for (int run = 0; run < 64; run++)
        {
            Add(lookup, terminating[run], run);
        }

        for (int i = 0; i < makeUp.Length; i++)
        {
            Add(lookup, makeUp[i], (i + 1) * 64);
        }

        for (int i = 0; i < ExtendedMakeUp.Length; i++)
        {
            Add(lookup, ExtendedMakeUp[i], (i + 28) * 64);
        }

        return lookup;

        static void Add(ushort[] lookup, string code, int run)
        {
            var (bits, length) = Parse(code);
            lookup.AsSpan(bits << (RunBits - length), 1 << (RunBits - length)).Fill((ushort)((length << 12) | run));
        }
    }

    private static byte[] ModeLookup()
    {
        var lookup = new byte[1 << ModeBits];
        foreach (var (code, mode) in ModeCodes)
        {
            var (bits, length) = Parse(code);
            lookup.AsSpan(bits << (ModeBits - length), 1 << (ModeBits - length)).Fill((byte)((length << 4) | mode));
        }

        return lookup;
    }

    private static (int Code, int Length) Parse(string code) => (Convert.ToInt32(code, 2), code.Length);
}
