using System.Globalization;
using System.Text;

namespace PdfOmnibus.Html.Css;

/// <summary>
/// The CSS tokenizer (CSS Syntax 3, 4.3): text in, tokens out, errors recovered from as it says. Like tinycss2, the
/// parser WeasyPrint uses, it also makes the match tokens (~= |= ^= $= *= ||) and unicode ranges of the 2014 draft,
/// which selectors and @font-face read more easily whole.
/// </summary>
internal sealed class CssTokenizer
{
    private const int EndOfFile = -1;
    private readonly string _input;
    private int _position;

    private CssTokenizer(string input) => _input = Preprocess(input);

    // 3.3: line breaks as LF, NULs and lone surrogates as U+FFFD.
    private static string Preprocess(string input)
    {
        var text = new StringBuilder(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '\r')
            {
                text.Append('\n');
                if (i + 1 < input.Length && input[i + 1] == '\n')
                {
                    i++;
                }
            }
            else if (c == '\f')
            {
                text.Append('\n');
            }
            else if (c == '\0')
            {
                text.Append('�');
            }
            else if (char.IsHighSurrogate(c) && i + 1 < input.Length && char.IsLowSurrogate(input[i + 1]))
            {
                text.Append(c).Append(input[++i]);
            }
            else if (char.IsSurrogate(c))
            {
                text.Append('�');
            }
            else
            {
                text.Append(c);
            }
        }

        return text.ToString();
    }

    private int Peek(int ahead = 0) => _position + ahead < _input.Length ? _input[_position + ahead] : EndOfFile;

    private static bool IsNewline(int c) => c == '\n';

    private static bool IsWhitespace(int c) => c is '\n' or '\t' or ' ';

    private static bool IsDigit(int c) => c is >= '0' and <= '9';

    private static bool IsHex(int c) => IsDigit(c) || c is (>= 'a' and <= 'f') or (>= 'A' and <= 'F');

    private static bool IsNameStart(int c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or '_' || c >= 0x80;

    private static bool IsName(int c) => IsNameStart(c) || IsDigit(c) || c == '-';

    private static bool IsNonPrintable(int c) => c is (>= 0 and <= 8) or 0x0B or (>= 0x0E and <= 0x1F) or 0x7F;

    // 4.3.8: a backslash not followed by a newline starts an escape.
    private static bool ValidEscape(int first, int second) => first == '\\' && second != '\n';

    private bool ValidEscape(int ahead = 0) => ValidEscape(Peek(ahead), Peek(ahead + 1));

    // 4.3.9: whether three code points would start an identifier.
    private bool StartsIdentifier(int ahead = 0)
    {
        int first = Peek(ahead), second = Peek(ahead + 1);
        return first switch
        {
            '-' => IsNameStart(second) || second == '-' || ValidEscape(second, Peek(ahead + 2)),
            '\\' => ValidEscape(first, second),
            _ => IsNameStart(first),
        };
    }

    // 4.3.10: whether three code points would start a number.
    private bool StartsNumber(int ahead = 0)
    {
        int first = Peek(ahead), second = Peek(ahead + 1);
        return first switch
        {
            '+' or '-' => IsDigit(second) || (second == '.' && IsDigit(Peek(ahead + 2))),
            '.' => IsDigit(second),
            _ => IsDigit(first),
        };
    }

    private CssToken? Next()
    {
        ConsumeComments();
        int c = Peek();
        if (c == EndOfFile)
        {
            return null;
        }

        _position++;
        switch (c)
        {
            case '\n' or '\t' or ' ':
                while (IsWhitespace(Peek()))
                {
                    _position++;
                }

                return new CssToken(CssTokenKind.Whitespace);
            case '"' or '\'':
                return ConsumeString(c);
            case '#':
                if (IsName(Peek()) || ValidEscape())
                {
                    bool id = StartsIdentifier();
                    return new CssToken(CssTokenKind.Hash, ConsumeName()) { IsId = id };
                }

                return Delim(c);
            case '$' or '*' or '^' or '~' when Peek() == '=':
                _position++;
                return new CssToken(c switch { '$' => CssTokenKind.SuffixMatch, '*' => CssTokenKind.SubstringMatch, '^' => CssTokenKind.PrefixMatch, _ => CssTokenKind.IncludeMatch });
            case '|' when Peek() == '=':
                _position++;
                return new CssToken(CssTokenKind.DashMatch);
            case '|' when Peek() == '|':
                _position++;
                return new CssToken(CssTokenKind.Column);
            case '(':
                return new CssToken(CssTokenKind.LeftParenthesis);
            case ')':
                return new CssToken(CssTokenKind.RightParenthesis);
            case '+' or '.' when StartsNumber(-1):
                _position--;
                return ConsumeNumeric();
            case ',':
                return new CssToken(CssTokenKind.Comma);
            case '-':
                if (StartsNumber(-1))
                {
                    _position--;
                    return ConsumeNumeric();
                }

                if (Peek() == '-' && Peek(1) == '>')
                {
                    _position += 2;
                    return new CssToken(CssTokenKind.Cdc);
                }

                if (StartsIdentifier(-1))
                {
                    _position--;
                    return ConsumeIdentLike();
                }

                return Delim(c);
            case ':':
                return new CssToken(CssTokenKind.Colon);
            case ';':
                return new CssToken(CssTokenKind.Semicolon);
            case '<' when Peek() == '!' && Peek(1) == '-' && Peek(2) == '-':
                _position += 3;
                return new CssToken(CssTokenKind.Cdo);
            case '@':
                return StartsIdentifier() ? new CssToken(CssTokenKind.AtKeyword, ConsumeName()) : Delim(c);
            case '[':
                return new CssToken(CssTokenKind.LeftBracket);
            case '\\':
                if (ValidEscape(-1))
                {
                    _position--;
                    return ConsumeIdentLike();
                }

                return Delim(c);
            case ']':
                return new CssToken(CssTokenKind.RightBracket);
            case '{':
                return new CssToken(CssTokenKind.LeftBrace);
            case '}':
                return new CssToken(CssTokenKind.RightBrace);
            case 'u' or 'U' when Peek() == '+' && (IsHex(Peek(1)) || Peek(1) == '?'):
                _position++;
                return ConsumeUnicodeRange();
            default:
                if (IsDigit(c))
                {
                    _position--;
                    return ConsumeNumeric();
                }

                if (IsNameStart(c))
                {
                    _position--;
                    return ConsumeIdentLike();
                }

                return Delim(c);
        }
    }

    private static CssToken Delim(int c) => new(CssTokenKind.Delim, ((char)c).ToString());

    private void ConsumeComments()
    {
        while (Peek() == '/' && Peek(1) == '*')
        {
            int end = _input.IndexOf("*/", _position + 2, StringComparison.Ordinal);
            _position = end < 0 ? _input.Length : end + 2;
        }
    }

    // 4.3.5
    private CssToken ConsumeString(int quote)
    {
        var text = new StringBuilder();
        while (true)
        {
            int c = Peek();
            if (c == EndOfFile)
            {
                _pending = new CssToken(CssTokenKind.Error, "eof-in-string");
                return new CssToken(CssTokenKind.String, text.ToString());
            }

            _position++;
            if (c == quote)
            {
                return new CssToken(CssTokenKind.String, text.ToString());
            }

            if (IsNewline(c))
            {
                _position--;
                return new CssToken(CssTokenKind.BadString);
            }

            if (c == '\\')
            {
                if (Peek() == EndOfFile)
                {
                    continue;
                }

                if (IsNewline(Peek()))
                {
                    _position++;
                    continue;
                }

                text.Append(ConsumeEscape());
                continue;
            }

            text.Append((char)c);
        }
    }

    // A token the tokenizer owes after the one it returned: an error at the end of a string or URL.
    private CssToken? _pending;

    /// <summary>
    /// Every token of the text, without comments, up to the end; a string or URL the end cut short is followed by an
    /// error token, as tinycss2 reports it.
    /// </summary>
    public static List<CssToken> Tokenize(string css)
    {
        var tokenizer = new CssTokenizer(css);
        var tokens = new List<CssToken>();
        while (tokenizer.Next() is { } token)
        {
            tokens.Add(token);
            if (tokenizer._pending is { } pending)
            {
                tokens.Add(pending);
                tokenizer._pending = null;
            }
        }

        return tokens;
    }

    // 4.3.7: after the backslash.
    private string ConsumeEscape()
    {
        int c = Peek();
        if (c == EndOfFile)
        {
            return "�";
        }

        _position++;
        if (!IsHex(c))
        {
            // The character itself; a surrogate pair is one character.
            return char.IsHighSurrogate((char)c) && Peek() != EndOfFile && char.IsLowSurrogate((char)Peek())
                ? new string([(char)c, _input[_position++]])
                : ((char)c).ToString();
        }

        int value = HexValue(c);
        for (int i = 1; i < 6 && IsHex(Peek()); i++)
        {
            value = (value * 16) + HexValue(Peek());
            _position++;
        }

        if (IsWhitespace(Peek()))
        {
            _position++;
        }

        return value == 0 || value is >= 0xD800 and <= 0xDFFF || value > 0x10FFFF ? "�" : char.ConvertFromUtf32(value);
    }

    private static int HexValue(int c) => IsDigit(c) ? c - '0' : (char.ToLowerInvariant((char)c) - 'a' + 10);

    // 4.3.11
    private string ConsumeName()
    {
        var name = new StringBuilder();
        while (true)
        {
            int c = Peek();
            if (IsName(c))
            {
                name.Append((char)c);
                _position++;
            }
            else if (ValidEscape())
            {
                _position++;
                name.Append(ConsumeEscape());
            }
            else
            {
                return name.ToString();
            }
        }
    }

    // 4.3.12: the number's text, its value and whether it is an integer.
    private (string Representation, double Value, bool Integer) ConsumeNumber()
    {
        int start = _position;
        bool integer = true;
        if (Peek() is '+' or '-')
        {
            _position++;
        }

        while (IsDigit(Peek()))
        {
            _position++;
        }

        if (Peek() == '.' && IsDigit(Peek(1)))
        {
            integer = false;
            _position++;
            while (IsDigit(Peek()))
            {
                _position++;
            }
        }

        if (Peek() is 'e' or 'E' && (IsDigit(Peek(1)) || (Peek(1) is '+' or '-' && IsDigit(Peek(2)))))
        {
            integer = false;
            _position += Peek(1) is '+' or '-' ? 2 : 1;
            while (IsDigit(Peek()))
            {
                _position++;
            }
        }

        string representation = _input[start.._position];
        return (representation, CssNumbers.Parse(representation), integer);
    }

    // 4.3.3
    private CssToken ConsumeNumeric()
    {
        var (representation, value, integer) = ConsumeNumber();
        if (StartsIdentifier())
        {
            return new CssToken(CssTokenKind.Dimension) { Representation = representation, Number = value, IsInteger = integer, Unit = ConsumeName() };
        }

        if (Peek() == '%')
        {
            _position++;
            return new CssToken(CssTokenKind.Percentage) { Representation = representation, Number = value, IsInteger = integer };
        }

        return new CssToken(CssTokenKind.Number) { Representation = representation, Number = value, IsInteger = integer };
    }

    // 4.3.4: an identifier, a function, or url( with an unquoted address.
    private CssToken ConsumeIdentLike()
    {
        string name = ConsumeName();
        if (name.Equals("url", StringComparison.OrdinalIgnoreCase) && Peek() == '(')
        {
            _position++;
            while (IsWhitespace(Peek()) && IsWhitespace(Peek(1)))
            {
                _position++;
            }

            if (Peek() is '"' or '\'' || (IsWhitespace(Peek()) && Peek(1) is '"' or '\''))
            {
                return new CssToken(CssTokenKind.Function, name);
            }

            return ConsumeUrl();
        }

        if (Peek() == '(')
        {
            _position++;
            return new CssToken(CssTokenKind.Function, name);
        }

        return new CssToken(CssTokenKind.Ident, name);
    }

    // 4.3.6
    private CssToken ConsumeUrl()
    {
        var url = new StringBuilder();
        while (IsWhitespace(Peek()))
        {
            _position++;
        }

        while (true)
        {
            int c = Peek();
            if (c == EndOfFile)
            {
                _pending = new CssToken(CssTokenKind.Error, "eof-in-url");
                return new CssToken(CssTokenKind.Url, url.ToString());
            }

            _position++;
            if (c == ')')
            {
                return new CssToken(CssTokenKind.Url, url.ToString());
            }

            if (IsWhitespace(c))
            {
                while (IsWhitespace(Peek()))
                {
                    _position++;
                }

                if (Peek() == ')')
                {
                    _position++;
                    return new CssToken(CssTokenKind.Url, url.ToString());
                }

                if (Peek() == EndOfFile)
                {
                    _pending = new CssToken(CssTokenKind.Error, "eof-in-url");
                    return new CssToken(CssTokenKind.Url, url.ToString());
                }

                ConsumeBadUrlRemnants();
                return new CssToken(CssTokenKind.BadUrl);
            }

            if (c is '"' or '\'' or '(' || IsNonPrintable(c))
            {
                ConsumeBadUrlRemnants();
                return new CssToken(CssTokenKind.BadUrl);
            }

            if (c == '\\')
            {
                if (ValidEscape(-1))
                {
                    url.Append(ConsumeEscape());
                    continue;
                }

                ConsumeBadUrlRemnants();
                return new CssToken(CssTokenKind.BadUrl);
            }

            url.Append((char)c);
        }
    }

    // 4.3.14
    private void ConsumeBadUrlRemnants()
    {
        while (true)
        {
            int c = Peek();
            if (c == EndOfFile)
            {
                return;
            }

            _position++;
            if (c == ')')
            {
                return;
            }

            if (ValidEscape(-1))
            {
                ConsumeEscape();
            }
        }
    }

    // CSS Syntax 3 (2014), 4.3.7: U+ then hex digits and question marks, or two ranges joined by a hyphen.
    private CssToken ConsumeUnicodeRange()
    {
        var first = new StringBuilder();
        while (first.Length < 6 && IsHex(Peek()))
        {
            first.Append((char)Peek());
            _position++;
        }

        bool wildcard = false;
        while (first.Length < 6 && Peek() == '?')
        {
            first.Append('?');
            wildcard = true;
            _position++;
        }

        if (wildcard)
        {
            int low = int.Parse(first.ToString().Replace('?', '0'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            int high = int.Parse(first.ToString().Replace('?', 'F'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return new CssToken(CssTokenKind.UnicodeRange) { Range = (low, high) };
        }

        int start = int.Parse(first.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (Peek() == '-' && IsHex(Peek(1)))
        {
            _position++;
            var last = new StringBuilder();
            while (last.Length < 6 && IsHex(Peek()))
            {
                last.Append((char)Peek());
                _position++;
            }

            return new CssToken(CssTokenKind.UnicodeRange) { Range = (start, int.Parse(last.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture)) };
        }

        return new CssToken(CssTokenKind.UnicodeRange) { Range = (start, start) };
    }
}
