using System.Globalization;
using System.Text;

namespace PdfOmnibus.Barcodes;

/// <summary>The linear symbologies PdfOmnibus draws.</summary>
public enum LinearSymbology
{
    /// <summary>Code 128 (ISO/IEC 15417): any ASCII text, digits packed two to a symbol.</summary>
    Code128,

    /// <summary>GS1-128: Code 128 with FNC1, holding GS1 element strings such as (01) GTIN and (17) expiry date.</summary>
    Gs1128,

    /// <summary>Code 39 (ISO/IEC 16388): digits, capitals and - . space $ / + %.</summary>
    Code39,

    /// <summary>EAN-13 (ISO/IEC 15420): 12 digits and a check digit; a GTIN-13.</summary>
    Ean13,

    /// <summary>EAN-8: 7 digits and a check digit.</summary>
    Ean8,

    /// <summary>UPC-A: 11 digits and a check digit; EAN-13 with a leading 0, written another way.</summary>
    UpcA,

    /// <summary>Interleaved 2 of 5 (ISO/IEC 16390): an even number of digits, in pairs of a bar and a space digit.</summary>
    Itf,

    /// <summary>ITF-14: Interleaved 2 of 5 holding a GTIN-14, 13 digits and a check digit.</summary>
    Itf14,
}

/// <summary>
/// A one-dimensional barcode: bars and spaces in whole modules, with the text people read under it. Made by the
/// factory methods, which check what the symbology can hold and add its check digits.
/// <code>
/// page.Content.DrawBarcode(LinearBarcode.Ean13("400638133393"), 72, 600, 120, 60);
/// </code>
/// </summary>
public sealed class LinearBarcode : Barcode
{
    // A wide element of Code 39 and ITF, in modules: 3 times a narrow one, the ratio both symbologies allow at most and
    // the easiest to read.
    private const int Wide = 3;

    private LinearBarcode(string data, LinearSymbology symbology, int[] widths, string text, int quietZone, int[]? guards = null)
        : base(data, quietZone)
    {
        Symbology = symbology;
        Widths = widths;
        Text = text;
        Guards = guards ?? [];
    }

    /// <summary>The symbology.</summary>
    public LinearSymbology Symbology { get; }

    /// <summary>The widths of the bars and spaces in modules, from the first bar: bar, space, bar, and so on.</summary>
    public IReadOnlyList<int> Widths { get; }

    /// <summary>What people read under the bars: the data, with its check digit, as the symbology shows it.</summary>
    public string Text { get; }

    /// <summary>For EAN and UPC: the indexes in <see cref="Widths"/> of the guard bars, which reach down past the others.</summary>
    internal IReadOnlyList<int> Guards { get; }

    /// <inheritdoc/>
    public override int Width => Widths.Sum() + (2 * QuietZone);

    /// <inheritdoc/>
    public override int Height => 1;

    // ---------------------------------------------------------------- Code 128

    // The 107 symbols' bar and space widths (ISO/IEC 15417, table 1): six elements of 11 modules; the stop, 13.
    private static readonly string[] Code128Patterns =
    [
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312", "132212", "221213",
        "221312", "231212", "112232", "122132", "122231", "113222", "123122", "123221", "223211", "221132",
        "221231", "213212", "223112", "312131", "311222", "321122", "321221", "312212", "322112", "322211",
        "212123", "212321", "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121", "313121", "211331",
        "231131", "213113", "213311", "213131", "311123", "311321", "331121", "312113", "312311", "332111",
        "314111", "221411", "431111", "111224", "111422", "121124", "121421", "141122", "141221", "112214",
        "112412", "122114", "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112", "421211", "212141",
        "214121", "412121", "111143", "111341", "131141", "114113", "114311", "411113", "411311", "113141",
        "114131", "311141", "411131", "211412", "211214", "211232", "2331112",
    ];

    private const int CodeC = 99, CodeB = 100, CodeA = 101, Fnc1 = 102, StartA = 103, Stop = 106;
    private const char Fnc1Character = 'ñ'; // stands for FNC1 inside the encoder, outside what Code 128 takes

    /// <summary>
    /// Code 128: any ASCII text (characters 0 to 127). The shortest mix of its code sets is chosen: A for control
    /// characters, B for text, C for runs of digits, two to a symbol.
    /// </summary>
    /// <exception cref="ArgumentException">Empty, or a character outside ASCII.</exception>
    public static LinearBarcode Code128(string data)
    {
        ArgumentException.ThrowIfNullOrEmpty(data);
        foreach (char c in data.Where(c => c > 127))
        {
            throw new ArgumentException($"Code 128 holds ASCII only; \"{c}\" (U+{(int)c:X4}) isn't.", nameof(data));
        }

        return new LinearBarcode(data, LinearSymbology.Code128, Code128Widths(Code128Symbols(data)), data, 10);
    }

    /// <summary>
    /// GS1-128: GS1 element strings, each an application identifier in parentheses and its data, such as
    /// <c>(01)09501101530003(17)261231(10)AB-123</c>. FNC1 starts the code and ends each field of variable length
    /// that isn't the last, as the GS1 General Specifications say.
    /// </summary>
    /// <exception cref="ArgumentException">Not element strings in parentheses, or a character outside ASCII.</exception>
    public static LinearBarcode Gs1128(string elementStrings)
    {
        ArgumentException.ThrowIfNullOrEmpty(elementStrings);
        var fields = new List<(string Ai, string Data)>();
        for (int at = 0; at < elementStrings.Length;)
        {
            int close = elementStrings[at] == '(' ? elementStrings.IndexOf(')', at) : -1;
            if (close < 0)
            {
                throw new ArgumentException($"GS1 element strings start each field with its application identifier in parentheses: \"{elementStrings}\" doesn't at {at}.", nameof(elementStrings));
            }

            int next = elementStrings.IndexOf('(', close);
            string ai = elementStrings[(at + 1)..close], value = elementStrings[(close + 1)..(next < 0 ? elementStrings.Length : next)];
            if (ai.Length is < 2 or > 4 || !ai.All(char.IsAsciiDigit) || value.Length == 0 || value.Any(c => c is < ' ' or > '~'))
            {
                throw new ArgumentException($"\"({ai}){value}\" isn't a GS1 element string: a 2 to 4 digit identifier, then its data.", nameof(elementStrings));
            }

            fields.Add((ai, value));
            at = next < 0 ? elementStrings.Length : next;
        }

        var raw = new StringBuilder().Append(Fnc1Character);
        for (int i = 0; i < fields.Count; i++)
        {
            raw.Append(fields[i].Ai).Append(fields[i].Data);
            if (i < fields.Count - 1 && !PredefinedLength(fields[i].Ai))
            {
                raw.Append(Fnc1Character); // a separator after a field of variable length
            }
        }

        return new LinearBarcode(elementStrings, LinearSymbology.Gs1128, Code128Widths(Code128Symbols(raw.ToString())), elementStrings, 10);
    }

    // The identifiers whose fields have a predefined length, by their first two digits (GS1 General Specifications,
    // figure 7.8.5-2): no FNC1 follows them.
    private static bool PredefinedLength(string ai) => ai[..2] is "00" or "01" or "02" or "03" or "04" or "11" or "12" or "13" or "14"
        or "15" or "16" or "17" or "18" or "19" or "20" or "31" or "32" or "33" or "34" or "35" or "36" or "41";

    // The symbol values, start to check: the fewest symbols, found by dynamic programming over where each code set
    // starts. Set A takes ASCII 0 to 95, B 32 to 127, C pairs of digits; FNC1 is in all three.
    private static List<int> Code128Symbols(string data)
    {
        int n = data.Length;
        var cost = new int[n + 1, 3]; // symbols for data[i..] when set s is current (0 A, 1 B, 2 C)
        var step = new (int Set, int Take)[n + 1, 3]; // the set to encode the next part in (a switch when it differs), and how many characters
        const int Infinite = int.MaxValue / 4;
        for (int i = n - 1; i >= 0; i--)
        {
            var direct = new int[3];
            var take = new int[3];
            for (int s = 0; s < 3; s++)
            {
                take[s] = Takes(data, i, s);
                direct[s] = take[s] > 0 ? 1 + cost[i + take[s], s] : Infinite;
            }

            for (int s = 0; s < 3; s++)
            {
                (cost[i, s], step[i, s]) = (direct[s], (s, take[s]));
                for (int t = 0; t < 3; t++)
                {
                    if (t != s && 1 + direct[t] < cost[i, s])
                    {
                        (cost[i, s], step[i, s]) = (1 + direct[t], (t, take[t]));
                    }
                }
            }
        }

        // The start chooses the first set; ties go to C, then B, as they make the shortest codes for digits and text.
        int set = new[] { 2, 1, 0 }.OrderBy(s => cost[0, s]).First();
        var symbols = new List<int> { StartA + set };
        for (int i = 0; i < n;)
        {
            var (next, count) = step[i, set];
            if (next != set)
            {
                symbols.Add(next switch { 0 => CodeA, 1 => CodeB, _ => CodeC });
                set = next;
            }

            symbols.Add(Value(data, i, set));
            i += count;
        }

        int check = symbols[0];
        for (int i = 1; i < symbols.Count; i++)
        {
            check += symbols[i] * i;
        }

        symbols.Add(check % 103);
        symbols.Add(Stop);
        return symbols;
    }

    // How many characters at i one symbol of set s takes: 1 in A or B, 2 digits in C (1 for FNC1); 0 when it can't.
    private static int Takes(string data, int i, int set)
    {
        char c = data[i];
        if (c == Fnc1Character)
        {
            return 1;
        }

        return set switch
        {
            0 => c <= 95 ? 1 : 0,
            1 => c is >= ' ' and <= (char)127 ? 1 : 0,
            _ => i + 1 < data.Length && char.IsAsciiDigit(c) && char.IsAsciiDigit(data[i + 1]) ? 2 : 0,
        };
    }

    private static int Value(string data, int i, int set) => data[i] == Fnc1Character ? Fnc1 : set switch
    {
        0 => data[i] < ' ' ? data[i] + 64 : data[i] - 32,
        1 => data[i] - 32,
        _ => ((data[i] - '0') * 10) + (data[i + 1] - '0'),
    };

    private static int[] Code128Widths(List<int> symbols) =>
        [.. symbols.SelectMany(symbol => Code128Patterns[symbol].Select(c => c - '0'))];

    // ---------------------------------------------------------------- Code 39

    private const string Code39Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-. $/+%";

    // Each character's nine elements, bar first, a set bit wide (ISO/IEC 16388, table 1); the last is the start and stop *.
    private static readonly int[] Code39Patterns =
    [
        0x034, 0x121, 0x061, 0x160, 0x031, 0x130, 0x070, 0x025, 0x124, 0x064,
        0x109, 0x049, 0x148, 0x019, 0x118, 0x058, 0x00D, 0x10C, 0x04C, 0x01C,
        0x103, 0x043, 0x142, 0x013, 0x112, 0x052, 0x007, 0x106, 0x046, 0x016,
        0x181, 0x0C1, 0x1C0, 0x091, 0x190, 0x0D0, 0x085, 0x184, 0x0C4, 0x0A8,
        0x0A2, 0x08A, 0x02A, 0x094,
    ];

    /// <summary>
    /// Code 39: digits, capital letters and - . space $ / + %. With <paramref name="checkDigit"/>, the modulo 43 check
    /// character is added (and shown).
    /// </summary>
    /// <exception cref="ArgumentException">Empty, or a character Code 39 doesn't have; lower case isn't raised.</exception>
    public static LinearBarcode Code39(string data, bool checkDigit = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(data);
        foreach (char c in data.Where(c => !Code39Alphabet.Contains(c, StringComparison.Ordinal)))
        {
            throw new ArgumentException($"Code 39 has digits, capitals and - . space $ / + % only; \"{c}\" (U+{(int)c:X4}) isn't one.", nameof(data));
        }

        string text = checkDigit ? data + Code39Alphabet[data.Sum(c => Code39Alphabet.IndexOf(c, StringComparison.Ordinal)) % 43] : data;
        var widths = new List<int>();
        foreach (int pattern in new[] { 43 }.Concat(text.Select(c => Code39Alphabet.IndexOf(c, StringComparison.Ordinal))).Append(43).Select(i => Code39Patterns[i]))
        {
            if (widths.Count > 0)
            {
                widths.Add(1); // the space between characters, one narrow element
            }

            for (int bit = 8; bit >= 0; bit--)
            {
                widths.Add((pattern >> bit & 1) == 1 ? Wide : 1);
            }
        }

        return new LinearBarcode(data, LinearSymbology.Code39, [.. widths], text, 10);
    }

    // ---------------------------------------------------------------- EAN and UPC

    // Each digit's seven modules in the L set, 1 dark (ISO/IEC 15420, table 1); R is L inverted, G is R reversed.
    private static readonly string[] LCodes = ["0001101", "0011001", "0010011", "0111101", "0100011", "0110001", "0101111", "0111011", "0110111", "0001011"];

    // The L and G sets of EAN-13's left half, by its first digit, which no bars of their own show.
    private static readonly string[] FirstDigitParity = ["LLLLLL", "LLGLGG", "LLGGLG", "LLGGGL", "LGLLGG", "LGGLLG", "LGGGLL", "LGLGLG", "LGLGGL", "LGGLGL"];

    /// <summary>EAN-13: 12 digits, to which the check digit is added, or 13 with a check digit that must be right.</summary>
    /// <exception cref="ArgumentException">Not 12 or 13 digits, or a wrong check digit.</exception>
    public static LinearBarcode Ean13(string digits)
    {
        string gtin = WithCheckDigit(digits, 12, "EAN-13");
        string parity = FirstDigitParity[gtin[0] - '0'];
        var (widths, guards) = Ean([.. gtin[1..7].Select((d, i) => parity[i] == 'L' ? LCodes[d - '0'] : G(d))], [.. gtin[7..].Select(R)]);
        return new LinearBarcode(digits, LinearSymbology.Ean13, widths, gtin, 11, guards);
    }

    /// <summary>EAN-8: 7 digits, to which the check digit is added, or 8 with a check digit that must be right.</summary>
    /// <exception cref="ArgumentException">Not 7 or 8 digits, or a wrong check digit.</exception>
    public static LinearBarcode Ean8(string digits)
    {
        string gtin = WithCheckDigit(digits, 7, "EAN-8");
        var (widths, guards) = Ean([.. gtin[..4].Select(d => LCodes[d - '0'])], [.. gtin[4..].Select(R)]);
        return new LinearBarcode(digits, LinearSymbology.Ean8, widths, gtin, 7, guards);
    }

    /// <summary>UPC-A: 11 digits, to which the check digit is added, or 12 with a check digit that must be right.</summary>
    /// <exception cref="ArgumentException">Not 11 or 12 digits, or a wrong check digit.</exception>
    public static LinearBarcode UpcA(string digits)
    {
        string upc = WithCheckDigit(digits, 11, "UPC-A");
        var (widths, guards) = Ean([.. upc[..6].Select(d => LCodes[d - '0'])], [.. upc[6..].Select(R)], outerDigits: true);
        return new LinearBarcode(digits, LinearSymbology.UpcA, widths, upc, 9, guards);
    }

    private static string R(char digit) => new([.. LCodes[digit - '0'].Select(m => m == '1' ? '0' : '1')]);

    private static string G(char digit) => new([.. R(digit).Reverse()]);

    // Start guard, the left half, the centre guard, the right half, the end guard, as bar and space widths; the guards'
    // bars marked to be drawn longer, and in UPC-A also the bars of the first and last digits (outerDigits).
    private static (int[] Widths, int[] Guards) Ean(string[] left, string[] right, bool outerDigits = false)
    {
        string modules = "101" + string.Concat(left) + "01010" + string.Concat(right) + "101";
        var widths = new List<int>();
        var guards = new List<int>();
        int leftEnd = 3 + (left.Length * 7), rightStart = leftEnd + 5, outer = outerDigits ? 10 : 3;
        for (int at = 0; at < modules.Length;)
        {
            int run = 1;
            while (at + run < modules.Length && modules[at + run] == modules[at])
            {
                run++;
            }

            // Runs alternate from a bar; a bar of the guards is at modules 0-2, the centre or the last three.
            if (modules[at] == '1' && (at < outer || (at >= leftEnd && at < rightStart) || at >= modules.Length - outer))
            {
                guards.Add(widths.Count);
            }

            widths.Add(run);
            at += run;
        }

        return ([.. widths], [.. guards]);
    }

    // The digits with their GS1 check digit (weights 3 and 1 from the right), added, or checked when given.
    private static string WithCheckDigit(string digits, int length, string name)
    {
        ArgumentNullException.ThrowIfNull(digits);
        if (!digits.All(char.IsAsciiDigit) || (digits.Length != length && digits.Length != length + 1))
        {
            throw new ArgumentException($"{name} takes {length} digits, or {length + 1} with the check digit: \"{digits}\" isn't.", nameof(digits));
        }

        char check = CheckDigit(digits[..length]);
        if (digits.Length == length + 1 && digits[^1] != check)
        {
            throw new ArgumentException($"The check digit of {name} \"{digits}\" is {check}, not {digits[^1]}.", nameof(digits));
        }

        return digits[..length] + check;
    }

    // GS1 modulo 10: from the rightmost digit, weights 3, 1, 3, ...
    private static char CheckDigit(string digits)
    {
        int sum = 0;
        for (int i = 0; i < digits.Length; i++)
        {
            sum += (digits[^(i + 1)] - '0') * (i % 2 == 0 ? 3 : 1);
        }

        return (char)('0' + ((10 - (sum % 10)) % 10));
    }

    // ---------------------------------------------------------------- Interleaved 2 of 5

    // Each digit's five elements, a 1 wide (ISO/IEC 16390, table 1).
    private static readonly string[] ItfPatterns = ["00110", "10001", "01001", "11000", "00101", "10100", "01100", "00011", "10010", "01010"];

    /// <summary>
    /// Interleaved 2 of 5: an even number of digits, or an odd one with <paramref name="checkDigit"/>, which adds the GS1
    /// check digit to make it even.
    /// </summary>
    /// <exception cref="ArgumentException">Not digits, or an odd number of them without a check digit.</exception>
    public static LinearBarcode Itf(string digits, bool checkDigit = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(digits);
        if (!digits.All(char.IsAsciiDigit))
        {
            throw new ArgumentException($"Interleaved 2 of 5 holds digits only: \"{digits}\" isn't.", nameof(digits));
        }

        string all = checkDigit ? digits + CheckDigit(digits) : digits;
        if (all.Length % 2 != 0)
        {
            throw new ArgumentException($"Interleaved 2 of 5 holds digits in pairs: \"{all}\" has {all.Length}{(checkDigit ? " with its check digit" : "; add a check digit or a leading 0")}.", nameof(digits));
        }

        return new LinearBarcode(digits, LinearSymbology.Itf, ItfWidths(all), all, 10);
    }

    /// <summary>ITF-14: 13 digits of a GTIN-14, to which the check digit is added, or 14 with one that must be right.</summary>
    /// <exception cref="ArgumentException">Not 13 or 14 digits, or a wrong check digit.</exception>
    public static LinearBarcode Itf14(string digits)
    {
        string gtin = WithCheckDigit(digits, 13, "ITF-14");
        return new LinearBarcode(digits, LinearSymbology.Itf14, ItfWidths(gtin), gtin, 10);
    }

    // Start (four narrow), the pairs (the first digit in the bars, the second in the spaces), stop (wide bar, two narrow).
    private static int[] ItfWidths(string digits)
    {
        var widths = new List<int> { 1, 1, 1, 1 };
        for (int i = 0; i < digits.Length; i += 2)
        {
            string bars = ItfPatterns[digits[i] - '0'], spaces = ItfPatterns[digits[i + 1] - '0'];
            for (int e = 0; e < 5; e++)
            {
                widths.Add(bars[e] == '1' ? Wide : 1);
                widths.Add(spaces[e] == '1' ? Wide : 1);
            }
        }

        widths.AddRange([Wide, 1, 1]);
        return [.. widths];
    }

    /// <inheritdoc/>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Symbology} {Text}");
}
