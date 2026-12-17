using PdfOmnibus.Objects;

namespace PdfOmnibus.Parsing;

/// <summary>
/// Builds PDF objects from tokens (ISO 32000-1, 7.3): numbers, strings, names, booleans, null, arrays,
/// dictionaries, references <c>N G R</c>, and streams, as direct objects or as indirect objects
/// <c>N G obj ... endobj</c>.
/// </summary>
/// <remarks>
/// <para>A stream's data is read by its /Length (7.3.8). /Length may be a reference to another object,
/// which the parser asks the caller to resolve. When /Length is wrong or can't be resolved, the data runs
/// to the next <c>endstream</c>, as viewers do with damaged files.</para>
/// </remarks>
internal sealed class PdfParser
{
    private static readonly byte[] EndStream = "endstream"u8.ToArray();

    private readonly ReadOnlyMemory<byte> _data;
    private readonly PdfLexer _lexer;
    private readonly Func<PdfReference, PdfObject?>? _resolve;
    private readonly bool _lenient;

    /// <param name="data">The whole file.</param>
    /// <param name="resolve">Finds an indirect object, for a stream's indirect /Length; null if none can be found.</param>
    /// <param name="lenient">
    /// Read past the small syntax errors viewers read past, inside arrays and dictionaries: a stray ')' or '>',
    /// and a dictionary key that isn't a name (skipped, with the value after it read as the next key). An object
    /// that is nothing but such an error stays an error.
    /// </param>
    public PdfParser(ReadOnlyMemory<byte> data, Func<PdfReference, PdfObject?>? resolve = null, bool lenient = false)
    {
        _data = data;
        _lexer = new PdfLexer(data) { Lenient = lenient };
        _resolve = resolve;
        _lenient = lenient;
    }

    /// <summary>The offset of the next byte to read.</summary>
    public int Position
    {
        get => _lexer.Position;
        set => _lexer.Position = value;
    }

    /// <summary>Reads <c>N G obj ... endobj</c> starting at <paramref name="position"/>.</summary>
    /// <exception cref="PdfParseException">Not an indirect object there, or malformed syntax.</exception>
    public (PdfReference Reference, PdfObject Value) ParseIndirectObject(int position)
    {
        Position = position;
        Token number = _lexer.Next(), generation = _lexer.Next(), keyword = _lexer.Next();
        if (number.Kind != TokenKind.Integer || generation.Kind != TokenKind.Integer || keyword is not { Kind: TokenKind.Keyword, Text: "obj" })
        {
            throw new PdfParseException("Expected \"N G obj\"", position);
        }

        var reference = new PdfReference((int)number.Integer, (int)generation.Integer);
        PdfObject value = ParseObject();
        if (_lexer.Peek() is { Kind: TokenKind.Keyword, Text: "endobj" })
        {
            _lexer.Next();
        }

        return (reference, value);
    }

    /// <summary>Reads one object at the current position; a dictionary followed by <c>stream</c> is a stream.</summary>
    /// <exception cref="PdfParseException">Malformed syntax.</exception>
    public PdfObject ParseObject()
    {
        Token token = _lexer.Next();
        PdfObject value = ParseValue(token);
        if (value is PdfDictionary dictionary && _lexer.Peek() is { Kind: TokenKind.Keyword, Text: "stream" })
        {
            _lexer.Next();
            return ReadStream(dictionary);
        }

        return value;
    }

    private PdfObject ParseValue(Token token) => token.Kind switch
    {
        TokenKind.Integer => ReferenceOrInteger(token),
        TokenKind.Real => new PdfReal(token.Real) { Source = token.Text },
        TokenKind.String => new PdfString(token.Bytes!),
        TokenKind.HexString => new PdfString(token.Bytes!, PdfStringFormat.Hexadecimal),
        TokenKind.Name => new PdfName(token.Text!),
        TokenKind.ArrayStart => ParseArray(),
        TokenKind.DictionaryStart => ParseDictionary(),
        TokenKind.Keyword => token.Text switch
        {
            "true" => PdfBoolean.True,
            "false" => PdfBoolean.False,
            "null" => PdfNull.Instance,
            _ => throw new PdfParseException($"Unexpected keyword \"{token.Text}\"", token.Position),
        },
        TokenKind.EndOfFile => throw new PdfParseException("Unexpected end of file", token.Position),
        _ => throw new PdfParseException($"Unexpected {token.Kind}", token.Position),
    };

    // "12 0 R" is a reference; "12" alone is an integer. Two tokens of lookahead decide.
    private PdfObject ReferenceOrInteger(Token number)
    {
        int position = _lexer.Position;
        Token generation = _lexer.Next();
        if (generation.Kind == TokenKind.Integer && _lexer.Next() is { Kind: TokenKind.Keyword, Text: "R" }
            && number.Integer is >= 0 and <= int.MaxValue && generation.Integer is >= 0 and <= ushort.MaxValue)
        {
            return new PdfReference((int)number.Integer, (int)generation.Integer);
        }

        _lexer.Position = position;
        return new PdfInteger(number.Integer);
    }

    private PdfArray ParseArray()
    {
        var array = new PdfArray();
        while (true)
        {
            Token token = _lexer.Next();
            if (token.Kind == TokenKind.ArrayEnd)
            {
                return array;
            }

            if (token.Kind == TokenKind.Stray)
            {
                continue; // only the lenient lexer gives these
            }

            array.Add(ParseValue(token));
        }
    }

    // Keys are names; a key without a value before ">>" is dropped, as damaged files sometimes have.
    private PdfDictionary ParseDictionary()
    {
        var dictionary = new PdfDictionary();
        while (true)
        {
            Token key = _lexer.Next();
            if (key.Kind == TokenKind.DictionaryEnd)
            {
                return dictionary;
            }

            if (key.Kind != TokenKind.Name)
            {
                if (_lenient && key.Kind is not (TokenKind.EndOfFile or TokenKind.Keyword))
                {
                    // Skip it and read on, as pdf.js does; a whole array or dictionary goes, not just its start.
                    _ = key.Kind switch
                    {
                        TokenKind.ArrayStart => ParseArray(),
                        TokenKind.DictionaryStart => ParseDictionary(),
                        _ => (PdfObject?)null,
                    };
                    continue;
                }

                throw new PdfParseException($"A dictionary key must be a name, not {key.Kind}", key.Position);
            }

            Token value = _lexer.Next();
            if (value.Kind == TokenKind.DictionaryEnd)
            {
                return dictionary;
            }

            dictionary[key.Text!] = ParseValue(value);
        }
    }

    // After "stream": CR LF or LF, then /Length bytes, then an optional end-of-line and "endstream" (7.3.8.1).
    private PdfStream ReadStream(PdfDictionary dictionary)
    {
        ReadOnlySpan<byte> data = _data.Span;
        int start = _lexer.Position;
        if (start < data.Length && data[start] == '\r')
        {
            start++;
        }

        if (start < data.Length && data[start] == '\n')
        {
            start++;
        }

        int length = Length(dictionary);
        if (length >= 0 && start + length <= data.Length && EndsAt(start + length))
        {
            _lexer.Position = start + length;
            _lexer.Next(); // endstream
            return new PdfStream(data.Slice(start, length).ToArray(), dictionary);
        }

        // /Length is missing, wrong or unresolvable: the data runs to the next "endstream".
        int end = data[start..].IndexOf(EndStream);
        if (end < 0)
        {
            throw new PdfParseException("A stream without \"endstream\"", start);
        }

        int dataEnd = start + end;
        _lexer.Position = dataEnd + EndStream.Length;
        if (dataEnd > start && data[dataEnd - 1] == '\n')
        {
            dataEnd--;
        }

        if (dataEnd > start && data[dataEnd - 1] == '\r')
        {
            dataEnd--;
        }

        return new PdfStream(data[start..dataEnd].ToArray(), dictionary);
    }

    // /Length, direct or indirect; -1 when it is missing or can't be resolved.
    private int Length(PdfDictionary dictionary) => dictionary["Length"] switch
    {
        PdfInteger { Value: >= 0 and <= int.MaxValue } length => (int)length.Value,
        PdfReference reference when _resolve?.Invoke(reference) is PdfInteger { Value: >= 0 and <= int.MaxValue } length => (int)length.Value,
        _ => -1,
    };

    // True when "endstream" follows position, after an optional end-of-line.
    private bool EndsAt(int position)
    {
        ReadOnlySpan<byte> data = _data.Span;
        int i = position;
        while (i < data.Length && i < position + 2 && data[i] is (byte)'\r' or (byte)'\n')
        {
            i++;
        }

        return data[i..].StartsWith(EndStream);
    }
}
