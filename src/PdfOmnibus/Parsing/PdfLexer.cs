using System.Globalization;
using System.Text;

namespace PdfOmnibus.Parsing;

/// <summary>What kind of token the lexer found.</summary>
internal enum TokenKind : byte
{
    EndOfFile,
    Integer,
    Real,
    String,     // (literal), the bytes decoded
    HexString,  // <hex>, the bytes decoded
    Name,       // /Name, with #xx escapes decoded
    Keyword,    // true, false, null, obj, endobj, stream, R, xref, trailer, content operators ...
    ArrayStart, // [
    ArrayEnd,   // ]
    DictionaryStart, // <<
    DictionaryEnd,   // >>
    BraceStart, // { in PostScript calculator functions
    BraceEnd,   // }
    Stray,      // a ')' or single '>' outside a string, given only when lenient
}

/// <summary>A token and where it starts in the data.</summary>
internal readonly record struct Token(TokenKind Kind, int Position, long Integer = 0, double Real = 0, byte[]? Bytes = null, string? Text = null)
{
    public override string ToString() => Kind switch
    {
        TokenKind.Integer => Integer.ToString(CultureInfo.InvariantCulture),
        TokenKind.Real => Real.ToString(CultureInfo.InvariantCulture),
        TokenKind.String => $"({Encoding.Latin1.GetString(Bytes!)})",
        TokenKind.HexString => $"<{Convert.ToHexString(Bytes!)}>",
        TokenKind.Name => $"/{Text}",
        TokenKind.Keyword => Text!,
        _ => Kind.ToString(),
    };
}

/// <summary>Malformed PDF syntax, with the byte offset where it was found.</summary>
public sealed class PdfParseException(string message, long position) : FormatException($"{message} (at byte {position})")
{
    /// <summary>Where in the data the problem is, in bytes from the start.</summary>
    public long Position { get; } = position;
}

/// <summary>
/// Splits PDF bytes into tokens (ISO 32000-1, 7.2): numbers, strings, names, keywords and the
/// delimiters of arrays and dictionaries. Whitespace and comments separate tokens and are skipped.
/// </summary>
/// <remarks>
/// <para>Three classes of bytes (7.2.2): whitespace (NUL, TAB, LF, FF, CR, SPACE), delimiters
/// <c>( ) &lt; &gt; [ ] { } / %</c>, and regular characters, which make up numbers, names and keywords.</para>
/// <para>The lexer works on the whole file in memory and can jump to any position, as reading the
/// cross-reference table needs. Stream data is not tokens: the parser reads it by its /Length.</para>
/// </remarks>
internal sealed class PdfLexer
{
    private readonly ReadOnlyMemory<byte> _data;

    public PdfLexer(ReadOnlyMemory<byte> data) => _data = data;

    /// <summary>The offset of the next byte to read.</summary>
    public int Position { get; set; }

    /// <summary>
    /// Give a stray ')' or '>' as a <see cref="TokenKind.Stray"/> token instead of failing, so the parser can
    /// skip it inside an array or dictionary, as viewers do: real files have them, left by a broken writer. A sign
    /// or a point with no digits ("-", "+.") is then the number 0, as pdf.js and poppler read it.
    /// </summary>
    public bool Lenient { get; init; }

    public int Length => _data.Length;

    private ReadOnlySpan<byte> Data => _data.Span;

    public static bool IsWhitespace(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;

    public static bool IsDelimiter(byte b) => b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']'
        or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

    public static bool IsRegular(byte b) => !IsWhitespace(b) && !IsDelimiter(b);

    /// <summary>The next token, or <see cref="TokenKind.EndOfFile"/> at the end.</summary>
    /// <exception cref="PdfParseException">Malformed syntax, such as an unterminated string.</exception>
    public Token Next()
    {
        SkipWhitespaceAndComments();
        int start = Position;
        if (start >= Data.Length)
        {
            return new Token(TokenKind.EndOfFile, start);
        }

        byte b = Data[start];
        switch (b)
        {
            case (byte)'[':
                Position++;
                return new Token(TokenKind.ArrayStart, start);
            case (byte)']':
                Position++;
                return new Token(TokenKind.ArrayEnd, start);
            case (byte)'{':
                Position++;
                return new Token(TokenKind.BraceStart, start);
            case (byte)'}':
                Position++;
                return new Token(TokenKind.BraceEnd, start);
            case (byte)'(':
                return new Token(TokenKind.String, start, Bytes: ReadLiteralString());
            case (byte)'/':
                return new Token(TokenKind.Name, start, Text: ReadName());
            case (byte)'<' when Peek(1) == '<':
                Position += 2;
                return new Token(TokenKind.DictionaryStart, start);
            case (byte)'<':
                return new Token(TokenKind.HexString, start, Bytes: ReadHexString());
            case (byte)'>' when Peek(1) == '>':
                Position += 2;
                return new Token(TokenKind.DictionaryEnd, start);
            case (byte)'>' or (byte)')' when Lenient:
                Position++;
                return new Token(TokenKind.Stray, start);
            case (byte)'>' or (byte)')':
                throw new PdfParseException($"Unexpected '{(char)b}'", start);
            default:
                return ReadNumberOrKeyword();
        }
    }

    /// <summary>The token after the current position, without moving past it.</summary>
    public Token Peek()
    {
        int position = Position;
        Token token = Next();
        Position = position;
        return token;
    }

    /// <summary>Skips whitespace and comments (7.2.3: % to the end of the line).</summary>
    public void SkipWhitespaceAndComments()
    {
        ReadOnlySpan<byte> data = Data;
        while (Position < data.Length)
        {
            byte b = data[Position];
            if (IsWhitespace(b))
            {
                Position++;
            }
            else if (b == '%')
            {
                while (Position < data.Length && data[Position] is not ((byte)'\r' or (byte)'\n'))
                {
                    Position++;
                }
            }
            else
            {
                break;
            }
        }
    }

    private int Peek(int offset) => Position + offset < Data.Length ? Data[Position + offset] : -1;

    // Numbers (7.3.3): an optional sign, digits, and an optional point with more digits: 17, -98, 4., -.002.
    // Any other run of regular characters is a keyword.
    private Token ReadNumberOrKeyword()
    {
        int start = Position;
        ReadOnlySpan<byte> data = Data;
        while (Position < data.Length && IsRegular(data[Position]))
        {
            Position++;
        }

        ReadOnlySpan<byte> text = data[start..Position];
        if (Lenient && text is [(byte)'-' or (byte)'+'] or [(byte)'.'] or [(byte)'-' or (byte)'+', (byte)'.'])
        {
            return new Token(TokenKind.Integer, start, Integer: 0);
        }

        if (IsNumber(text, out bool hasPoint))
        {
            string number = Encoding.ASCII.GetString(text);
            if (!hasPoint && long.TryParse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long integer))
            {
                return new Token(TokenKind.Integer, start, Integer: integer);
            }

            // A point, or an integer too large for 64 bits.
            return new Token(TokenKind.Real, start, Real: double.Parse(number.EndsWith('.') ? number + "0" : number,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture), Text: number);
        }

        return new Token(TokenKind.Keyword, start, Text: Encoding.Latin1.GetString(text));
    }

    private static bool IsNumber(ReadOnlySpan<byte> text, out bool hasPoint)
    {
        hasPoint = false;
        int i = text.Length > 0 && text[0] is (byte)'+' or (byte)'-' ? 1 : 0;
        bool digits = false;
        for (; i < text.Length; i++)
        {
            if (text[i] is >= (byte)'0' and <= (byte)'9')
            {
                digits = true;
            }
            else if (text[i] == '.' && !hasPoint)
            {
                hasPoint = true;
            }
            else
            {
                return false;
            }
        }

        return digits;
    }

    // Literal strings (7.3.4.2): balanced parentheses nest; a backslash escapes; an end-of-line
    // after a backslash continues the line; any other end-of-line (CR, LF or CR LF) is one LF byte.
    private byte[] ReadLiteralString()
    {
        int start = Position;
        ReadOnlySpan<byte> data = Data;
        var bytes = new List<byte>();
        int depth = 1;
        Position++;
        while (true)
        {
            if (Position >= data.Length)
            {
                throw new PdfParseException("Unterminated string", start);
            }

            byte b = data[Position++];
            switch (b)
            {
                case (byte)'(':
                    depth++;
                    bytes.Add(b);
                    break;
                case (byte)')':
                    if (--depth == 0)
                    {
                        return [.. bytes];
                    }

                    bytes.Add(b);
                    break;
                case (byte)'\r':
                    bytes.Add((byte)'\n');
                    if (Position < data.Length && data[Position] == '\n')
                    {
                        Position++;
                    }

                    break;
                case (byte)'\\':
                    ReadEscape(bytes, start);
                    break;
                default:
                    bytes.Add(b);
                    break;
            }
        }
    }

    // Table 3: \n \r \t \b \f \( \) \\, \ddd with one to three octal digits, and a backslash before an
    // end-of-line, which joins the lines. A backslash before any other byte is ignored.
    private void ReadEscape(List<byte> bytes, int start)
    {
        ReadOnlySpan<byte> data = Data;
        if (Position >= data.Length)
        {
            throw new PdfParseException("Unterminated string", start);
        }

        byte b = data[Position++];
        switch (b)
        {
            case (byte)'n': bytes.Add((byte)'\n'); break;
            case (byte)'r': bytes.Add((byte)'\r'); break;
            case (byte)'t': bytes.Add((byte)'\t'); break;
            case (byte)'b': bytes.Add((byte)'\b'); break;
            case (byte)'f': bytes.Add((byte)'\f'); break;
            case (byte)'\r':
                if (Position < data.Length && data[Position] == '\n')
                {
                    Position++;
                }

                break;
            case (byte)'\n':
                break;
            case >= (byte)'0' and <= (byte)'7':
                int value = b - '0';
                for (int digits = 1; digits < 3 && Position < data.Length && data[Position] is >= (byte)'0' and <= (byte)'7'; digits++)
                {
                    value = (value * 8) + (data[Position++] - '0');
                }

                bytes.Add((byte)value); // a value above 255 keeps its low byte, as readers do
                break;
            default:
                bytes.Add(b); // \( \) \\ and unknown escapes: the byte itself
                break;
        }
    }

    // Hexadecimal strings (7.3.4.3): pairs of hex digits, whitespace ignored; an odd count gets a final 0.
    private byte[] ReadHexString()
    {
        int start = Position;
        ReadOnlySpan<byte> data = Data;
        var bytes = new List<byte>();
        int high = -1;
        Position++;
        while (true)
        {
            if (Position >= data.Length)
            {
                throw new PdfParseException("Unterminated hexadecimal string", start);
            }

            byte b = data[Position++];
            if (b == '>')
            {
                if (high >= 0)
                {
                    bytes.Add((byte)(high << 4));
                }

                return [.. bytes];
            }

            if (IsWhitespace(b))
            {
                continue;
            }

            int digit = HexValue(b);
            if (digit < 0)
            {
                throw new PdfParseException($"'{(char)b}' in a hexadecimal string", Position - 1);
            }

            if (high < 0)
            {
                high = digit;
            }
            else
            {
                bytes.Add((byte)((high << 4) | digit));
                high = -1;
            }
        }
    }

    // Names (7.3.5): a slash, then regular characters; #xx is the byte with that hex value. The bytes are
    // UTF-8 (as PdfOmnibus writes them, and as PDF 2.0 recommends); other bytes are read as Latin-1.
    private string ReadName()
    {
        ReadOnlySpan<byte> data = Data;
        var bytes = new List<byte>();
        Position++;
        while (Position < data.Length && IsRegular(data[Position]))
        {
            byte b = data[Position++];
            if (b == '#' && Position + 1 < data.Length && HexValue(data[Position]) is >= 0 and var high && HexValue(data[Position + 1]) is >= 0 and var low)
            {
                bytes.Add((byte)((high << 4) | low));
                Position += 2;
            }
            else
            {
                bytes.Add(b); // a lone # was a plain character before PDF 1.2
            }
        }

        byte[] name = [.. bytes];
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(name);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(name);
        }
    }

    private static int HexValue(byte b) => b switch
    {
        >= (byte)'0' and <= (byte)'9' => b - '0',
        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
        >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
        _ => -1,
    };
}
