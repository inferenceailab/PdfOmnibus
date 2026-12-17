using System.Text;
using PdfOmnibus.Parsing;

namespace PdfOmnibus.Reading;

/// <summary>
/// A CMap (ISO 32000-1, 9.7.5; Adobe Technical Note 5014): how a composite font's strings split into codes
/// (codespace ranges), which CID each code selects (cidrange, cidchar), and, in a ToUnicode CMap (9.10.3), which
/// text each code stands for (bfrange, bfchar).
/// </summary>
internal sealed class CMap
{
    private readonly List<(byte[] Low, byte[] High)> _codespaces = [];
    private readonly List<(int Length, uint Low, uint High, int Cid)> _cids = [];
    private readonly List<(int Length, uint Low, uint High, byte[]? First, string[]? Each)> _texts = [];
    private bool _identity;

    /// <summary>Identity-H and Identity-V: two-byte codes, each the CID itself.</summary>
    public static CMap Identity { get; } = CreateIdentity();

    /// <summary>Whether it has any codespace ranges. Without them, codes are split by the font's default.</summary>
    public bool HasCodespaces => _codespaces.Count > 0;

    /// <summary>Whether it maps any code to text: a ToUnicode CMap does.</summary>
    public bool HasText => _texts.Count > 0;

    private static CMap CreateIdentity()
    {
        var identity = new CMap { _identity = true };
        identity._codespaces.Add(([0x00, 0x00], [0xFF, 0xFF]));
        return identity;
    }

    /// <summary>Reads a CMap's text; a <c>usecmap</c> brings in another one's mappings through <paramref name="useCMap"/>.</summary>
    public static CMap Parse(byte[] data, Func<string, CMap?>? useCMap = null)
    {
        var cmap = new CMap();
        var lexer = new PdfLexer(data) { Lenient = true };
        Token previous = default;
        try
        {
            for (Token token = Read(lexer); token.Kind != TokenKind.EndOfFile; previous = token, token = Read(lexer))
            {
                if (token.Kind != TokenKind.Keyword)
                {
                    continue;
                }

                switch (token.Text)
                {
                    case "begincodespacerange":
                        while (Next(lexer, "endcodespacerange") is { Bytes: { } low } && Next(lexer, null) is { Bytes: { } high } && low.Length == high.Length)
                        {
                            cmap._codespaces.Add((low, high));
                        }

                        break;
                    case "begincidrange":
                        while (Next(lexer, "endcidrange") is { Bytes: { } low } && Next(lexer, null) is { Bytes: { } high } && Next(lexer, null) is { Kind: TokenKind.Integer } cid)
                        {
                            cmap._cids.Add((low.Length, Value(low), Value(high), (int)cid.Integer));
                        }

                        break;
                    case "begincidchar":
                        while (Next(lexer, "endcidchar") is { Bytes: { } code } && Next(lexer, null) is { Kind: TokenKind.Integer } cid)
                        {
                            cmap._cids.Add((code.Length, Value(code), Value(code), (int)cid.Integer));
                        }

                        break;
                    case "beginbfrange":
                        while (Next(lexer, "endbfrange") is { Bytes: { } low } && Next(lexer, null) is { Bytes: { } high } && Next(lexer, null) is { } target)
                        {
                            if (target.Kind == TokenKind.ArrayStart)
                            {
                                var each = new List<string>();
                                for (Token item = Read(lexer); item.Kind is not (TokenKind.ArrayEnd or TokenKind.EndOfFile); item = Read(lexer))
                                {
                                    each.Add(item.Bytes is { } bytes ? Utf16(bytes) : "");
                                }

                                cmap._texts.Add((low.Length, Value(low), Value(high), null, [.. each]));
                            }
                            else if (target.Bytes is { } first)
                            {
                                cmap._texts.Add((low.Length, Value(low), Value(high), first, null));
                            }
                        }

                        break;
                    case "beginbfchar":
                        while (Next(lexer, "endbfchar") is { Bytes: { } code } && Next(lexer, null) is { } target)
                        {
                            string text = target.Bytes is { } bytes ? Utf16(bytes) : target.Kind == TokenKind.Name ? GlyphList.ToUnicode(target.Text!) ?? "" : "";
                            cmap._texts.Add((code.Length, Value(code), Value(code), null, [text]));
                        }

                        break;
                    case "usecmap" when previous.Kind == TokenKind.Name && useCMap?.Invoke(previous.Text!) is { } used:
                        cmap._identity |= used._identity;
                        cmap._codespaces.AddRange(used._codespaces);
                        cmap._cids.AddRange(used._cids);
                        cmap._texts.AddRange(used._texts);
                        break;
                }
            }
        }
        catch (PdfParseException)
        {
            // A damaged CMap: keep what was read.
        }

        return cmap;
    }

    // The next token of a section; null at its end keyword (or the end of the data).
    private static Token? Next(PdfLexer lexer, string? end)
    {
        Token token = Read(lexer);
        return token.Kind == TokenKind.EndOfFile || (token.Kind == TokenKind.Keyword && (end is null || token.Text == end)) ? null : token;
    }

    // The next token, stepping over bytes that make none, as viewers do: a damaged CMap's stray ">" or unclosed
    // string costs only what it spoils, not the mappings after it.
    private static Token Read(PdfLexer lexer)
    {
        while (true)
        {
            int at = lexer.Position;
            try
            {
                return lexer.Next();
            }
            catch (PdfParseException)
            {
                lexer.Position = at + 1;
            }
        }
    }

    /// <summary>
    /// Splits a string into codes (9.7.6.2): at each position, the shortest byte sequence inside a codespace range.
    /// Bytes that fit no range are taken as one code of the shortest length, as viewers do.
    /// </summary>
    public List<(int Code, int Length)> Split(ReadOnlySpan<byte> bytes)
    {
        var codes = new List<(int Code, int Length)>();
        int fallback = _codespaces.Count == 0 ? 1 : _codespaces.Min(range => range.Low.Length);
        for (int i = 0; i < bytes.Length;)
        {
            int length = 0;
            for (int n = 1; n <= 4 && i + n <= bytes.Length && length == 0; n++)
            {
                foreach (var (low, high) in _codespaces)
                {
                    if (low.Length == n && Inside(bytes.Slice(i, n), low, high))
                    {
                        length = n;
                        break;
                    }
                }
            }

            length = length == 0 ? Math.Min(fallback, bytes.Length - i) : length;
            codes.Add(((int)Value(bytes.Slice(i, length)), length));
            i += length;
        }

        return codes;
    }

    /// <summary>The CID a code selects; for Identity the code itself, otherwise null when no range covers it.</summary>
    public int? Cid(int code, int length)
    {
        if (_identity)
        {
            return code;
        }

        foreach (var (rangeLength, low, high, cid) in _cids)
        {
            if (rangeLength == length && (uint)code >= low && (uint)code <= high)
            {
                return cid + (int)((uint)code - low);
            }
        }

        return null;
    }

    /// <summary>
    /// The text a code stands for in a ToUnicode CMap, or null. A code is looked up among the mappings of its own
    /// length first, then by value alone: real ToUnicode CMaps give two-byte codes one-byte mappings, and viewers
    /// read them by value.
    /// </summary>
    public string? Text(int code, int length) => Text(code, length, exactLength: true) ?? Text(code, length, exactLength: false);

    private string? Text(int code, int length, bool exactLength)
    {
        // Later mappings win, as a CMap's own entries override what usecmap brought in.
        for (int i = _texts.Count - 1; i >= 0; i--)
        {
            var (rangeLength, low, high, first, each) = _texts[i];
            if ((exactLength && rangeLength != length) || (uint)code < low || (uint)code > high)
            {
                continue;
            }

            int offset = (int)((uint)code - low);
            if (each is not null)
            {
                return offset < each.Length ? each[offset] : null;
            }

            // A range adds the offset to the last byte of the first text (bfrange with a string).
            byte[] text = [.. first!];
            int carry = offset;
            for (int b = text.Length - 1; b >= 0 && carry > 0; b--)
            {
                int sum = text[b] + carry;
                text[b] = (byte)sum;
                carry = sum >> 8;
            }

            return Utf16(text);
        }

        return null;
    }

    private static bool Inside(ReadOnlySpan<byte> code, byte[] low, byte[] high)
    {
        for (int k = 0; k < code.Length; k++)
        {
            if (code[k] < low[k] || code[k] > high[k])
            {
                return false;
            }
        }

        return true;
    }

    private static uint Value(ReadOnlySpan<byte> bytes)
    {
        uint value = 0;
        foreach (byte b in bytes)
        {
            value = (value << 8) | b;
        }

        return value;
    }

    // ToUnicode text is UTF-16BE; an odd byte at the end (a broken CMap) is taken as one character.
    private static string Utf16(byte[] bytes) => bytes.Length % 2 == 0
        ? Encoding.BigEndianUnicode.GetString(bytes)
        : Encoding.BigEndianUnicode.GetString(bytes, 0, bytes.Length - 1) + (char)bytes[^1];
}
