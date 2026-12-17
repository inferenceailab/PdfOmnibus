using System.Globalization;
using System.Reflection;
using System.Text;

namespace PdfOmnibus.Html.Parsing;

internal enum TokenType
{
    Doctype,
    StartTag,
    EndTag,
    Comment,
    Characters,
    EndOfFile,
}

/// <summary>A token (WHATWG HTML, 13.2.5): a tag, a comment, a document type, a run of characters, or the end.</summary>
internal sealed class HtmlToken(TokenType type)
{
    public TokenType Type { get; set; } = type;

    /// <summary>A tag's name, lowercase; a document type's name (null when it has none).</summary>
    public string? Name { get; set; }

    /// <summary>A comment's text, or the characters.</summary>
    public string Data { get; set; } = "";

    public List<HtmlAttribute> Attributes { get; } = [];

    public bool SelfClosing { get; set; }

    public string? PublicId { get; set; }

    public string? SystemId { get; set; }

    public bool ForceQuirks { get; set; }

    public string? GetAttribute(string name) => Attributes.Find(a => a.Name == name)?.Value;

    public override string ToString() => Type switch
    {
        TokenType.StartTag => $"<{Name}>",
        TokenType.EndTag => $"</{Name}>",
        TokenType.Characters => $"\"{Data}\"",
        _ => Type.ToString(),
    };
}

/// <summary>
/// The HTML tokenizer (WHATWG HTML, 13.2.5): characters in, tokens out, every state as the standard writes it, its
/// errors recovered from as it says. The tree builder switches its state (RCDATA after &lt;title&gt;, raw text after
/// &lt;style&gt;, ...) between tokens, which is why tokens are pulled one by one.
/// </summary>
internal sealed class HtmlTokenizer
{
    private const int EndOfFile = -1;

    private static readonly Lazy<(Dictionary<string, string> Names, int Longest)> NamedCharacters = new(ReadNamedCharacters);

    // Numeric references to C1 controls mean what windows-1252 has there (13.2.5.80).
    private static readonly Dictionary<int, int> Windows1252 = new()
    {
        [0x80] = 0x20AC,
        [0x82] = 0x201A,
        [0x83] = 0x0192,
        [0x84] = 0x201E,
        [0x85] = 0x2026,
        [0x86] = 0x2020,
        [0x87] = 0x2021,
        [0x88] = 0x02C6,
        [0x89] = 0x2030,
        [0x8A] = 0x0160,
        [0x8B] = 0x2039,
        [0x8C] = 0x0152,
        [0x8E] = 0x017D,
        [0x91] = 0x2018,
        [0x92] = 0x2019,
        [0x93] = 0x201C,
        [0x94] = 0x201D,
        [0x95] = 0x2022,
        [0x96] = 0x2013,
        [0x97] = 0x2014,
        [0x98] = 0x02DC,
        [0x99] = 0x2122,
        [0x9A] = 0x0161,
        [0x9B] = 0x203A,
        [0x9C] = 0x0153,
        [0x9E] = 0x017E,
        [0x9F] = 0x0178,
    };

    private readonly string _input;
    private readonly Queue<HtmlToken> _queue = new();
    private readonly StringBuilder _characters = new();
    private readonly StringBuilder _buffer = new(); // the temporary buffer
    private readonly List<(StringBuilder Name, StringBuilder Value, bool Duplicate)> _attributes = [];
    private int _position;
    private HtmlToken? _tag;
    private HtmlToken? _comment;
    private HtmlToken? _doctype;
    private StringBuilder _commentData = new();
    private StringBuilder _doctypeName = new();
    private StringBuilder? _identifier; // the doctype identifier being read
    private TokenizerState _return;
    private long _code;
    private bool _done;

    /// <summary>Starts on text whose line breaks are already normalized (13.2.3.5).</summary>
    public HtmlTokenizer(string input)
    {
        _input = input.Contains('\r', StringComparison.Ordinal) ? input.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n') : input;
    }

    public TokenizerState State { get; set; } = TokenizerState.Data;

    /// <summary>The name of the last start tag emitted: what an end tag in RCDATA or raw text must match.</summary>
    public string? LastStartTag { get; set; }

    /// <summary>Whether the adjusted current node is outside HTML, where &lt;![CDATA[ opens a CDATA section.</summary>
    public Func<bool> InForeignContent { get; set; } = () => false;

    /// <summary>The parse errors met, by the standard's names.</summary>
    public List<string> Errors { get; } = [];

    public HtmlToken Next()
    {
        while (_queue.Count == 0)
        {
            if (_done)
            {
                return new HtmlToken(TokenType.EndOfFile);
            }

            Step();
        }

        return _queue.Dequeue();
    }

    // The next character, or the end; reading past the end still moves on, so that reconsuming the end works too.
    private int Consume()
    {
        int c = _position < _input.Length ? _input[_position] : EndOfFile;
        _position++;
        return c;
    }

    private void Reconsume(TokenizerState state)
    {
        _position--;
        State = state;
    }

    private void Error(string name) => Errors.Add(name);

    private void Emit(int c) => _characters.Append((char)c);

    private void Emit(string text) => _characters.Append(text);

    private void EmitToken(HtmlToken token)
    {
        if (_characters.Length > 0)
        {
            _queue.Enqueue(new HtmlToken(TokenType.Characters) { Data = _characters.ToString() });
            _characters.Clear();
        }

        _queue.Enqueue(token);
    }

    private void EmitEndOfFile()
    {
        EmitToken(new HtmlToken(TokenType.EndOfFile));
        _done = true;
    }

    private static bool IsWhitespace(int c) => c is '\t' or '\n' or '\f' or ' ';

    private static bool IsAlpha(int c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z');

    private static bool IsUpper(int c) => c is >= 'A' and <= 'Z';

    private static bool IsDigit(int c) => c is >= '0' and <= '9';

    private static bool IsHex(int c) => IsDigit(c) || c is (>= 'a' and <= 'f') or (>= 'A' and <= 'F');

    private static bool IsAlphanumeric(int c) => IsAlpha(c) || IsDigit(c);

    private static char Lower(int c) => (char)(IsUpper(c) ? c + 0x20 : c);

    // --- Tags and attributes ---

    private void NewTag(TokenType type)
    {
        _tag = new HtmlToken(type) { Name = "" };
        _tagName.Clear();
        _attributes.Clear();
    }

    private readonly StringBuilder _tagName = new();

    private void NewAttribute(string name = "") => _attributes.Add((new StringBuilder(name), new StringBuilder(), false));

    // Leaving the attribute name state: a name the tag already has makes the attribute a duplicate, dropped (13.2.5.33).
    private void EndAttributeName()
    {
        if (_attributes.Count == 0)
        {
            return;
        }

        var (name, value, _) = _attributes[^1];
        string text = name.ToString();
        for (int i = 0; i < _attributes.Count - 1; i++)
        {
            if (!_attributes[i].Duplicate && _attributes[i].Name.ToString() == text)
            {
                Error("duplicate-attribute");
                _attributes[^1] = (name, value, true);
                return;
            }
        }
    }

    private void EmitTag()
    {
        HtmlToken tag = _tag!;
        tag.Name = _tagName.ToString();
        foreach (var (name, value, duplicate) in _attributes)
        {
            if (!duplicate)
            {
                tag.Attributes.Add(new HtmlAttribute(name.ToString(), value.ToString()));
            }
        }

        if (tag.Type == TokenType.StartTag)
        {
            LastStartTag = tag.Name;
        }
        else if (tag.Attributes.Count > 0 || tag.SelfClosing)
        {
            Error(tag.Attributes.Count > 0 ? "end-tag-with-attributes" : "end-tag-with-trailing-solidus");
        }

        EmitToken(tag);
        _tag = null;
    }

    private bool AppropriateEndTag => _tag is { Type: TokenType.EndTag } && _tagName.ToString() == LastStartTag;

    private bool InAttributeValue => _return is TokenizerState.AttributeValueDoubleQuoted or TokenizerState.AttributeValueSingleQuoted or TokenizerState.AttributeValueUnquoted;

    private void FlushReference()
    {
        if (InAttributeValue)
        {
            _attributes[^1].Value.Append(_buffer);
        }
        else
        {
            Emit(_buffer.ToString());
        }
    }

    // --- Comments and document types ---

    private void NewComment(string data = "")
    {
        _comment = new HtmlToken(TokenType.Comment);
        _commentData = new StringBuilder(data);
    }

    private void EmitComment()
    {
        _comment!.Data = _commentData.ToString();
        EmitToken(_comment);
        _comment = null;
    }

    private void NewDoctype(bool quirks = false)
    {
        _doctype = new HtmlToken(TokenType.Doctype) { ForceQuirks = quirks };
        _doctypeName = new StringBuilder();
        _identifier = null;
    }

    private void EmitDoctype(bool forceQuirks = false)
    {
        _doctype!.ForceQuirks |= forceQuirks;
        EmitToken(_doctype);
        _doctype = null;
    }

    // RCDATA, raw text, script data: an end tag only when it closes the element that started them (13.2.5.11 and on).
    private void EndTagName(int c, TokenizerState fallback)
    {
        if (IsWhitespace(c) && AppropriateEndTag)
        {
            State = TokenizerState.BeforeAttributeName;
        }
        else if (c == '/' && AppropriateEndTag)
        {
            State = TokenizerState.SelfClosingStartTag;
        }
        else if (c == '>' && AppropriateEndTag)
        {
            State = TokenizerState.Data;
            EmitTag();
        }
        else if (IsAlpha(c))
        {
            _tagName.Append(Lower(c));
            _buffer.Append((char)c);
        }
        else
        {
            Emit("</");
            Emit(_buffer.ToString());
            _tag = null;
            Reconsume(fallback);
        }
    }

    private void EndTagOpen(int c, TokenizerState name, TokenizerState fallback)
    {
        if (IsAlpha(c))
        {
            NewTag(TokenType.EndTag);
            Reconsume(name);
        }
        else
        {
            Emit("</");
            Reconsume(fallback);
        }
    }

    private bool Next(string text, bool ignoreCase)
    {
        if (_position + text.Length > _input.Length
            || string.Compare(_input, _position, text, 0, text.Length, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) != 0)
        {
            return false;
        }

        _position += text.Length;
        return true;
    }

    private void Step()
    {
        int c = Consume();
        switch (State)
        {
            case TokenizerState.Data:
                switch (c)
                {
                    case '&':
                        _return = TokenizerState.Data;
                        State = TokenizerState.CharacterReference;
                        break;
                    case '<':
                        State = TokenizerState.TagOpen;
                        break;
                    case 0:
                        Error("unexpected-null-character");
                        Emit(0);
                        break;
                    case EndOfFile:
                        EmitEndOfFile();
                        break;
                    default:
                        Emit(c);
                        break;
                }

                break;

            case TokenizerState.Rcdata:
                switch (c)
                {
                    case '&':
                        _return = TokenizerState.Rcdata;
                        State = TokenizerState.CharacterReference;
                        break;
                    case '<':
                        State = TokenizerState.RcdataLessThanSign;
                        break;
                    case 0:
                        Error("unexpected-null-character");
                        Emit('�');
                        break;
                    case EndOfFile:
                        EmitEndOfFile();
                        break;
                    default:
                        Emit(c);
                        break;
                }

                break;

            case TokenizerState.Rawtext or TokenizerState.ScriptData or TokenizerState.Plaintext:
                if (c == '<' && State != TokenizerState.Plaintext)
                {
                    State = State == TokenizerState.Rawtext ? TokenizerState.RawtextLessThanSign : TokenizerState.ScriptDataLessThanSign;
                }
                else if (c == 0)
                {
                    Error("unexpected-null-character");
                    Emit('�');
                }
                else if (c == EndOfFile)
                {
                    EmitEndOfFile();
                }
                else
                {
                    Emit(c);
                }

                break;

            case TokenizerState.TagOpen:
                if (c == '!')
                {
                    State = TokenizerState.MarkupDeclarationOpen;
                }
                else if (c == '/')
                {
                    State = TokenizerState.EndTagOpen;
                }
                else if (IsAlpha(c))
                {
                    NewTag(TokenType.StartTag);
                    Reconsume(TokenizerState.TagName);
                }
                else if (c == '?')
                {
                    Error("unexpected-question-mark-instead-of-tag-name");
                    NewComment();
                    Reconsume(TokenizerState.BogusComment);
                }
                else if (c == EndOfFile)
                {
                    Error("eof-before-tag-name");
                    Emit('<');
                    EmitEndOfFile();
                }
                else
                {
                    Error("invalid-first-character-of-tag-name");
                    Emit('<');
                    Reconsume(TokenizerState.Data);
                }

                break;

            case TokenizerState.EndTagOpen:
                if (IsAlpha(c))
                {
                    NewTag(TokenType.EndTag);
                    Reconsume(TokenizerState.TagName);
                }
                else if (c == '>')
                {
                    Error("missing-end-tag-name");
                    State = TokenizerState.Data;
                }
                else if (c == EndOfFile)
                {
                    Error("eof-before-tag-name");
                    Emit("</");
                    EmitEndOfFile();
                }
                else
                {
                    Error("invalid-first-character-of-tag-name");
                    NewComment();
                    Reconsume(TokenizerState.BogusComment);
                }

                break;

            case TokenizerState.TagName:
                if (IsWhitespace(c))
                {
                    State = TokenizerState.BeforeAttributeName;
                }
                else if (c == '/')
                {
                    State = TokenizerState.SelfClosingStartTag;
                }
                else if (c == '>')
                {
                    State = TokenizerState.Data;
                    EmitTag();
                }
                else if (c == 0)
                {
                    Error("unexpected-null-character");
                    _tagName.Append('�');
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-tag");
                    EmitEndOfFile();
                }
                else
                {
                    _tagName.Append(Lower(c));
                }

                break;

            case TokenizerState.RcdataLessThanSign or TokenizerState.RawtextLessThanSign:
                bool rcdata = State == TokenizerState.RcdataLessThanSign;
                if (c == '/')
                {
                    _buffer.Clear();
                    State = rcdata ? TokenizerState.RcdataEndTagOpen : TokenizerState.RawtextEndTagOpen;
                }
                else
                {
                    Emit('<');
                    Reconsume(rcdata ? TokenizerState.Rcdata : TokenizerState.Rawtext);
                }

                break;

            case TokenizerState.RcdataEndTagOpen:
                EndTagOpen(c, TokenizerState.RcdataEndTagName, TokenizerState.Rcdata);
                break;
            case TokenizerState.RcdataEndTagName:
                EndTagName(c, TokenizerState.Rcdata);
                break;
            case TokenizerState.RawtextEndTagOpen:
                EndTagOpen(c, TokenizerState.RawtextEndTagName, TokenizerState.Rawtext);
                break;
            case TokenizerState.RawtextEndTagName:
                EndTagName(c, TokenizerState.Rawtext);
                break;

            case TokenizerState.ScriptDataLessThanSign:
                if (c == '/')
                {
                    _buffer.Clear();
                    State = TokenizerState.ScriptDataEndTagOpen;
                }
                else if (c == '!')
                {
                    State = TokenizerState.ScriptDataEscapeStart;
                    Emit("<!");
                }
                else
                {
                    Emit('<');
                    Reconsume(TokenizerState.ScriptData);
                }

                break;

            case TokenizerState.ScriptDataEndTagOpen:
                EndTagOpen(c, TokenizerState.ScriptDataEndTagName, TokenizerState.ScriptData);
                break;
            case TokenizerState.ScriptDataEndTagName:
                EndTagName(c, TokenizerState.ScriptData);
                break;

            case TokenizerState.ScriptDataEscapeStart or TokenizerState.ScriptDataEscapeStartDash:
                if (c == '-')
                {
                    State = State == TokenizerState.ScriptDataEscapeStart ? TokenizerState.ScriptDataEscapeStartDash : TokenizerState.ScriptDataEscapedDashDash;
                    Emit('-');
                }
                else
                {
                    Reconsume(TokenizerState.ScriptData);
                }

                break;

            case TokenizerState.ScriptDataEscaped or TokenizerState.ScriptDataEscapedDash or TokenizerState.ScriptDataEscapedDashDash:
                if (c == '-')
                {
                    State = State == TokenizerState.ScriptDataEscaped ? TokenizerState.ScriptDataEscapedDash : TokenizerState.ScriptDataEscapedDashDash;
                    Emit('-');
                }
                else if (c == '<')
                {
                    State = TokenizerState.ScriptDataEscapedLessThanSign;
                }
                else if (c == '>' && State == TokenizerState.ScriptDataEscapedDashDash)
                {
                    State = TokenizerState.ScriptData;
                    Emit('>');
                }
                else if (c == 0)
                {
                    Error("unexpected-null-character");
                    State = TokenizerState.ScriptDataEscaped;
                    Emit('�');
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-script-html-comment-like-text");
                    EmitEndOfFile();
                }
                else
                {
                    State = TokenizerState.ScriptDataEscaped;
                    Emit(c);
                }

                break;

            case TokenizerState.ScriptDataEscapedLessThanSign:
                if (c == '/')
                {
                    _buffer.Clear();
                    State = TokenizerState.ScriptDataEscapedEndTagOpen;
                }
                else if (IsAlpha(c))
                {
                    _buffer.Clear();
                    Emit('<');
                    Reconsume(TokenizerState.ScriptDataDoubleEscapeStart);
                }
                else
                {
                    Emit('<');
                    Reconsume(TokenizerState.ScriptDataEscaped);
                }

                break;

            case TokenizerState.ScriptDataEscapedEndTagOpen:
                EndTagOpen(c, TokenizerState.ScriptDataEscapedEndTagName, TokenizerState.ScriptDataEscaped);
                break;
            case TokenizerState.ScriptDataEscapedEndTagName:
                EndTagName(c, TokenizerState.ScriptDataEscaped);
                break;

            case TokenizerState.ScriptDataDoubleEscapeStart or TokenizerState.ScriptDataDoubleEscapeEnd:
                bool starting = State == TokenizerState.ScriptDataDoubleEscapeStart;
                if (IsWhitespace(c) || c is '/' or '>')
                {
                    bool script = _buffer.ToString() == "script";
                    State = starting == script ? TokenizerState.ScriptDataDoubleEscaped : TokenizerState.ScriptDataEscaped;
                    Emit(c);
                }
                else if (IsAlpha(c))
                {
                    _buffer.Append(Lower(c));
                    Emit(c);
                }
                else
                {
                    Reconsume(starting ? TokenizerState.ScriptDataEscaped : TokenizerState.ScriptDataDoubleEscaped);
                }

                break;

            case TokenizerState.ScriptDataDoubleEscaped or TokenizerState.ScriptDataDoubleEscapedDash or TokenizerState.ScriptDataDoubleEscapedDashDash:
                if (c == '-')
                {
                    State = State == TokenizerState.ScriptDataDoubleEscaped ? TokenizerState.ScriptDataDoubleEscapedDash : TokenizerState.ScriptDataDoubleEscapedDashDash;
                    Emit('-');
                }
                else if (c == '<')
                {
                    State = TokenizerState.ScriptDataDoubleEscapedLessThanSign;
                    Emit('<');
                }
                else if (c == '>' && State == TokenizerState.ScriptDataDoubleEscapedDashDash)
                {
                    State = TokenizerState.ScriptData;
                    Emit('>');
                }
                else if (c == 0)
                {
                    Error("unexpected-null-character");
                    State = TokenizerState.ScriptDataDoubleEscaped;
                    Emit('�');
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-script-html-comment-like-text");
                    EmitEndOfFile();
                }
                else
                {
                    State = TokenizerState.ScriptDataDoubleEscaped;
                    Emit(c);
                }

                break;

            case TokenizerState.ScriptDataDoubleEscapedLessThanSign:
                if (c == '/')
                {
                    _buffer.Clear();
                    State = TokenizerState.ScriptDataDoubleEscapeEnd;
                    Emit('/');
                }
                else
                {
                    Reconsume(TokenizerState.ScriptDataDoubleEscaped);
                }

                break;

            case TokenizerState.BeforeAttributeName:
                if (IsWhitespace(c))
                {
                    break;
                }

                if (c is '/' or '>' or EndOfFile)
                {
                    Reconsume(TokenizerState.AfterAttributeName);
                }
                else if (c == '=')
                {
                    Error("unexpected-equals-sign-before-attribute-name");
                    NewAttribute("=");
                    State = TokenizerState.AttributeName;
                }
                else
                {
                    NewAttribute();
                    Reconsume(TokenizerState.AttributeName);
                }

                break;

            case TokenizerState.AttributeName:
                if (IsWhitespace(c) || c is '/' or '>' or EndOfFile)
                {
                    EndAttributeName();
                    Reconsume(TokenizerState.AfterAttributeName);
                }
                else if (c == '=')
                {
                    EndAttributeName();
                    State = TokenizerState.BeforeAttributeValue;
                }
                else if (c == 0)
                {
                    Error("unexpected-null-character");
                    _attributes[^1].Name.Append('�');
                }
                else
                {
                    if (c is '"' or '\'' or '<')
                    {
                        Error("unexpected-character-in-attribute-name");
                    }

                    _attributes[^1].Name.Append(Lower(c));
                }

                break;

            case TokenizerState.AfterAttributeName:
                if (IsWhitespace(c))
                {
                    break;
                }

                if (c == '/')
                {
                    State = TokenizerState.SelfClosingStartTag;
                }
                else if (c == '=')
                {
                    State = TokenizerState.BeforeAttributeValue;
                }
                else if (c == '>')
                {
                    State = TokenizerState.Data;
                    EmitTag();
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-tag");
                    EmitEndOfFile();
                }
                else
                {
                    NewAttribute();
                    Reconsume(TokenizerState.AttributeName);
                }

                break;

            case TokenizerState.BeforeAttributeValue:
                if (IsWhitespace(c))
                {
                    break;
                }

                if (c == '"')
                {
                    State = TokenizerState.AttributeValueDoubleQuoted;
                }
                else if (c == '\'')
                {
                    State = TokenizerState.AttributeValueSingleQuoted;
                }
                else if (c == '>')
                {
                    Error("missing-attribute-value");
                    State = TokenizerState.Data;
                    EmitTag();
                }
                else
                {
                    Reconsume(TokenizerState.AttributeValueUnquoted);
                }

                break;

            case TokenizerState.AttributeValueDoubleQuoted or TokenizerState.AttributeValueSingleQuoted:
                char quote = State == TokenizerState.AttributeValueDoubleQuoted ? '"' : '\'';
                if (c == quote)
                {
                    State = TokenizerState.AfterAttributeValueQuoted;
                }
                else if (c == '&')
                {
                    _return = State;
                    State = TokenizerState.CharacterReference;
                }
                else if (c == 0)
                {
                    Error("unexpected-null-character");
                    _attributes[^1].Value.Append('�');
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-tag");
                    EmitEndOfFile();
                }
                else
                {
                    _attributes[^1].Value.Append((char)c);
                }

                break;

            case TokenizerState.AttributeValueUnquoted:
                if (IsWhitespace(c))
                {
                    State = TokenizerState.BeforeAttributeName;
                }
                else if (c == '&')
                {
                    _return = TokenizerState.AttributeValueUnquoted;
                    State = TokenizerState.CharacterReference;
                }
                else if (c == '>')
                {
                    State = TokenizerState.Data;
                    EmitTag();
                }
                else if (c == 0)
                {
                    Error("unexpected-null-character");
                    _attributes[^1].Value.Append('�');
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-tag");
                    EmitEndOfFile();
                }
                else
                {
                    if (c is '"' or '\'' or '<' or '=' or '`')
                    {
                        Error("unexpected-character-in-unquoted-attribute-value");
                    }

                    _attributes[^1].Value.Append((char)c);
                }

                break;

            case TokenizerState.AfterAttributeValueQuoted:
                if (IsWhitespace(c))
                {
                    State = TokenizerState.BeforeAttributeName;
                }
                else if (c == '/')
                {
                    State = TokenizerState.SelfClosingStartTag;
                }
                else if (c == '>')
                {
                    State = TokenizerState.Data;
                    EmitTag();
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-tag");
                    EmitEndOfFile();
                }
                else
                {
                    Error("missing-whitespace-between-attributes");
                    Reconsume(TokenizerState.BeforeAttributeName);
                }

                break;

            case TokenizerState.SelfClosingStartTag:
                if (c == '>')
                {
                    _tag!.SelfClosing = true;
                    State = TokenizerState.Data;
                    EmitTag();
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-tag");
                    EmitEndOfFile();
                }
                else
                {
                    Error("unexpected-solidus-in-tag");
                    Reconsume(TokenizerState.BeforeAttributeName);
                }

                break;

            case TokenizerState.BogusComment:
                if (c == '>')
                {
                    State = TokenizerState.Data;
                    EmitComment();
                }
                else if (c == EndOfFile)
                {
                    EmitComment();
                    EmitEndOfFile();
                }
                else
                {
                    _commentData.Append(c == 0 ? '�' : (char)c);
                }

                break;

            case TokenizerState.MarkupDeclarationOpen:
                _position--; // look at what follows "<!" from its first character
                if (Next("--", ignoreCase: false))
                {
                    NewComment();
                    State = TokenizerState.CommentStart;
                }
                else if (Next("DOCTYPE", ignoreCase: true))
                {
                    State = TokenizerState.Doctype;
                }
                else if (Next("[CDATA[", ignoreCase: false))
                {
                    if (InForeignContent())
                    {
                        State = TokenizerState.CdataSection;
                    }
                    else
                    {
                        Error("cdata-in-html-content");
                        NewComment("[CDATA[");
                        State = TokenizerState.BogusComment;
                    }
                }
                else
                {
                    Error("incorrectly-opened-comment");
                    NewComment();
                    State = TokenizerState.BogusComment;
                }

                break;

            case TokenizerState.CommentStart:
                if (c == '-')
                {
                    State = TokenizerState.CommentStartDash;
                }
                else if (c == '>')
                {
                    Error("abrupt-closing-of-empty-comment");
                    State = TokenizerState.Data;
                    EmitComment();
                }
                else
                {
                    Reconsume(TokenizerState.Comment);
                }

                break;

            case TokenizerState.CommentStartDash:
                if (c == '-')
                {
                    State = TokenizerState.CommentEnd;
                }
                else if (c == '>')
                {
                    Error("abrupt-closing-of-empty-comment");
                    State = TokenizerState.Data;
                    EmitComment();
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-comment");
                    EmitComment();
                    EmitEndOfFile();
                }
                else
                {
                    _commentData.Append('-');
                    Reconsume(TokenizerState.Comment);
                }

                break;

            case TokenizerState.Comment:
                if (c == '<')
                {
                    _commentData.Append('<');
                    State = TokenizerState.CommentLessThanSign;
                }
                else if (c == '-')
                {
                    State = TokenizerState.CommentEndDash;
                }
                else if (c == 0)
                {
                    Error("unexpected-null-character");
                    _commentData.Append('�');
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-comment");
                    EmitComment();
                    EmitEndOfFile();
                }
                else
                {
                    _commentData.Append((char)c);
                }

                break;

            case TokenizerState.CommentLessThanSign:
                if (c == '!')
                {
                    _commentData.Append('!');
                    State = TokenizerState.CommentLessThanSignBang;
                }
                else if (c == '<')
                {
                    _commentData.Append('<');
                }
                else
                {
                    Reconsume(TokenizerState.Comment);
                }

                break;

            case TokenizerState.CommentLessThanSignBang:
                if (c == '-')
                {
                    State = TokenizerState.CommentLessThanSignBangDash;
                }
                else
                {
                    Reconsume(TokenizerState.Comment);
                }

                break;

            case TokenizerState.CommentLessThanSignBangDash:
                if (c == '-')
                {
                    State = TokenizerState.CommentLessThanSignBangDashDash;
                }
                else
                {
                    Reconsume(TokenizerState.CommentEndDash);
                }

                break;

            case TokenizerState.CommentLessThanSignBangDashDash:
                if (c is not ('>' or EndOfFile))
                {
                    Error("nested-comment");
                }

                Reconsume(TokenizerState.CommentEnd);
                break;

            case TokenizerState.CommentEndDash:
                if (c == '-')
                {
                    State = TokenizerState.CommentEnd;
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-comment");
                    EmitComment();
                    EmitEndOfFile();
                }
                else
                {
                    _commentData.Append('-');
                    Reconsume(TokenizerState.Comment);
                }

                break;

            case TokenizerState.CommentEnd:
                if (c == '>')
                {
                    State = TokenizerState.Data;
                    EmitComment();
                }
                else if (c == '!')
                {
                    State = TokenizerState.CommentEndBang;
                }
                else if (c == '-')
                {
                    _commentData.Append('-');
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-comment");
                    EmitComment();
                    EmitEndOfFile();
                }
                else
                {
                    _commentData.Append("--");
                    Reconsume(TokenizerState.Comment);
                }

                break;

            case TokenizerState.CommentEndBang:
                if (c == '-')
                {
                    _commentData.Append("--!");
                    State = TokenizerState.CommentEndDash;
                }
                else if (c == '>')
                {
                    Error("incorrectly-closed-comment");
                    State = TokenizerState.Data;
                    EmitComment();
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-comment");
                    EmitComment();
                    EmitEndOfFile();
                }
                else
                {
                    _commentData.Append("--!");
                    Reconsume(TokenizerState.Comment);
                }

                break;

            case TokenizerState.Doctype:
                if (IsWhitespace(c))
                {
                    State = TokenizerState.BeforeDoctypeName;
                }
                else if (c == '>')
                {
                    Reconsume(TokenizerState.BeforeDoctypeName);
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-doctype");
                    NewDoctype(quirks: true);
                    EmitDoctype();
                    EmitEndOfFile();
                }
                else
                {
                    Error("missing-whitespace-before-doctype-name");
                    Reconsume(TokenizerState.BeforeDoctypeName);
                }

                break;

            case TokenizerState.BeforeDoctypeName:
                if (IsWhitespace(c))
                {
                    break;
                }

                if (c == '>')
                {
                    Error("missing-doctype-name");
                    NewDoctype(quirks: true);
                    State = TokenizerState.Data;
                    EmitDoctype();
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-doctype");
                    NewDoctype(quirks: true);
                    EmitDoctype();
                    EmitEndOfFile();
                }
                else
                {
                    NewDoctype();
                    _doctypeName.Append(c == 0 ? '�' : Lower(c));
                    _doctype!.Name = "";
                    State = TokenizerState.DoctypeName;
                }

                break;

            case TokenizerState.DoctypeName:
                if (IsWhitespace(c))
                {
                    _doctype!.Name = _doctypeName.ToString();
                    State = TokenizerState.AfterDoctypeName;
                }
                else if (c == '>')
                {
                    _doctype!.Name = _doctypeName.ToString();
                    State = TokenizerState.Data;
                    EmitDoctype();
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-doctype");
                    _doctype!.Name = _doctypeName.ToString();
                    EmitDoctype(forceQuirks: true);
                    EmitEndOfFile();
                }
                else
                {
                    _doctypeName.Append(c == 0 ? '�' : Lower(c));
                }

                break;

            case TokenizerState.AfterDoctypeName:
                if (IsWhitespace(c))
                {
                    break;
                }

                if (c == '>')
                {
                    State = TokenizerState.Data;
                    EmitDoctype();
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-doctype");
                    EmitDoctype(forceQuirks: true);
                    EmitEndOfFile();
                }
                else
                {
                    _position--;
                    if (Next("PUBLIC", ignoreCase: true))
                    {
                        State = TokenizerState.AfterDoctypePublicKeyword;
                    }
                    else if (Next("SYSTEM", ignoreCase: true))
                    {
                        State = TokenizerState.AfterDoctypeSystemKeyword;
                    }
                    else
                    {
                        Error("invalid-character-sequence-after-doctype-name");
                        _doctype!.ForceQuirks = true;
                        State = TokenizerState.BogusDoctype;
                    }
                }

                break;

            case TokenizerState.AfterDoctypePublicKeyword or TokenizerState.AfterDoctypeSystemKeyword:
            case TokenizerState.BeforeDoctypePublicIdentifier or TokenizerState.BeforeDoctypeSystemIdentifier:
                bool isPublic = State is TokenizerState.AfterDoctypePublicKeyword or TokenizerState.BeforeDoctypePublicIdentifier;
                bool keyword = State is TokenizerState.AfterDoctypePublicKeyword or TokenizerState.AfterDoctypeSystemKeyword;
                if (IsWhitespace(c))
                {
                    if (keyword)
                    {
                        State = isPublic ? TokenizerState.BeforeDoctypePublicIdentifier : TokenizerState.BeforeDoctypeSystemIdentifier;
                    }
                }
                else if (c is '"' or '\'')
                {
                    if (keyword)
                    {
                        Error(isPublic ? "missing-whitespace-after-doctype-public-keyword" : "missing-whitespace-after-doctype-system-keyword");
                    }

                    _identifier = new StringBuilder();
                    State = (isPublic, c == '"') switch
                    {
                        (true, true) => TokenizerState.DoctypePublicIdentifierDoubleQuoted,
                        (true, false) => TokenizerState.DoctypePublicIdentifierSingleQuoted,
                        (false, true) => TokenizerState.DoctypeSystemIdentifierDoubleQuoted,
                        _ => TokenizerState.DoctypeSystemIdentifierSingleQuoted,
                    };
                }
                else if (c == '>')
                {
                    Error(isPublic ? "missing-doctype-public-identifier" : "missing-doctype-system-identifier");
                    State = TokenizerState.Data;
                    EmitDoctype(forceQuirks: true);
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-doctype");
                    EmitDoctype(forceQuirks: true);
                    EmitEndOfFile();
                }
                else
                {
                    Error(isPublic ? "missing-quote-before-doctype-public-identifier" : "missing-quote-before-doctype-system-identifier");
                    _doctype!.ForceQuirks = true;
                    Reconsume(TokenizerState.BogusDoctype);
                }

                break;

            case TokenizerState.DoctypePublicIdentifierDoubleQuoted or TokenizerState.DoctypePublicIdentifierSingleQuoted
                or TokenizerState.DoctypeSystemIdentifierDoubleQuoted or TokenizerState.DoctypeSystemIdentifierSingleQuoted:
                bool publicId = State is TokenizerState.DoctypePublicIdentifierDoubleQuoted or TokenizerState.DoctypePublicIdentifierSingleQuoted;
                char close = State is TokenizerState.DoctypePublicIdentifierDoubleQuoted or TokenizerState.DoctypeSystemIdentifierDoubleQuoted ? '"' : '\'';
                if (c == close)
                {
                    SetIdentifier(publicId);
                    State = publicId ? TokenizerState.AfterDoctypePublicIdentifier : TokenizerState.AfterDoctypeSystemIdentifier;
                }
                else if (c == '>')
                {
                    Error(publicId ? "abrupt-doctype-public-identifier" : "abrupt-doctype-system-identifier");
                    SetIdentifier(publicId);
                    State = TokenizerState.Data;
                    EmitDoctype(forceQuirks: true);
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-doctype");
                    SetIdentifier(publicId);
                    EmitDoctype(forceQuirks: true);
                    EmitEndOfFile();
                }
                else
                {
                    _identifier!.Append(c == 0 ? '�' : (char)c);
                }

                break;

            case TokenizerState.AfterDoctypePublicIdentifier or TokenizerState.BetweenDoctypePublicAndSystemIdentifiers:
                bool after = State == TokenizerState.AfterDoctypePublicIdentifier;
                if (IsWhitespace(c))
                {
                    State = TokenizerState.BetweenDoctypePublicAndSystemIdentifiers;
                }
                else if (c == '>')
                {
                    State = TokenizerState.Data;
                    EmitDoctype();
                }
                else if (c is '"' or '\'')
                {
                    if (after)
                    {
                        Error("missing-whitespace-between-doctype-public-and-system-identifiers");
                    }

                    _identifier = new StringBuilder();
                    State = c == '"' ? TokenizerState.DoctypeSystemIdentifierDoubleQuoted : TokenizerState.DoctypeSystemIdentifierSingleQuoted;
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-doctype");
                    EmitDoctype(forceQuirks: true);
                    EmitEndOfFile();
                }
                else
                {
                    Error("missing-quote-before-doctype-system-identifier");
                    _doctype!.ForceQuirks = true;
                    Reconsume(TokenizerState.BogusDoctype);
                }

                break;

            case TokenizerState.AfterDoctypeSystemIdentifier:
                if (IsWhitespace(c))
                {
                    break;
                }

                if (c == '>')
                {
                    State = TokenizerState.Data;
                    EmitDoctype();
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-doctype");
                    EmitDoctype(forceQuirks: true);
                    EmitEndOfFile();
                }
                else
                {
                    Error("unexpected-character-after-doctype-system-identifier");
                    Reconsume(TokenizerState.BogusDoctype); // not a quirk
                }

                break;

            case TokenizerState.BogusDoctype:
                if (c == '>')
                {
                    State = TokenizerState.Data;
                    EmitDoctype();
                }
                else if (c == EndOfFile)
                {
                    EmitDoctype();
                    EmitEndOfFile();
                }
                else if (c == 0)
                {
                    Error("unexpected-null-character");
                }

                break;

            case TokenizerState.CdataSection:
                if (c == ']')
                {
                    State = TokenizerState.CdataSectionBracket;
                }
                else if (c == EndOfFile)
                {
                    Error("eof-in-cdata");
                    EmitEndOfFile();
                }
                else
                {
                    Emit(c);
                }

                break;

            case TokenizerState.CdataSectionBracket:
                if (c == ']')
                {
                    State = TokenizerState.CdataSectionEnd;
                }
                else
                {
                    Emit(']');
                    Reconsume(TokenizerState.CdataSection);
                }

                break;

            case TokenizerState.CdataSectionEnd:
                if (c == ']')
                {
                    Emit(']');
                }
                else if (c == '>')
                {
                    State = TokenizerState.Data;
                }
                else
                {
                    Emit("]]");
                    Reconsume(TokenizerState.CdataSection);
                }

                break;

            case TokenizerState.CharacterReference:
                _buffer.Clear();
                _buffer.Append('&');
                if (IsAlphanumeric(c))
                {
                    Reconsume(TokenizerState.NamedCharacterReference);
                }
                else if (c == '#')
                {
                    _buffer.Append('#');
                    State = TokenizerState.NumericCharacterReference;
                }
                else
                {
                    FlushReference();
                    Reconsume(_return);
                }

                break;

            case TokenizerState.NamedCharacterReference:
                _position--;
                NamedReference();
                break;

            case TokenizerState.AmbiguousAmpersand:
                if (IsAlphanumeric(c))
                {
                    if (InAttributeValue)
                    {
                        _attributes[^1].Value.Append((char)c);
                    }
                    else
                    {
                        Emit(c);
                    }
                }
                else
                {
                    if (c == ';')
                    {
                        Error("unknown-named-character-reference");
                    }

                    Reconsume(_return);
                }

                break;

            case TokenizerState.NumericCharacterReference:
                _code = 0;
                if (c is 'x' or 'X')
                {
                    _buffer.Append((char)c);
                    State = TokenizerState.HexadecimalCharacterReferenceStart;
                }
                else
                {
                    Reconsume(TokenizerState.DecimalCharacterReferenceStart);
                }

                break;

            case TokenizerState.HexadecimalCharacterReferenceStart or TokenizerState.DecimalCharacterReferenceStart:
                bool hex = State == TokenizerState.HexadecimalCharacterReferenceStart;
                if (hex ? IsHex(c) : IsDigit(c))
                {
                    Reconsume(hex ? TokenizerState.HexadecimalCharacterReference : TokenizerState.DecimalCharacterReference);
                }
                else
                {
                    Error("absence-of-digits-in-numeric-character-reference");
                    FlushReference();
                    Reconsume(_return);
                }

                break;

            case TokenizerState.HexadecimalCharacterReference or TokenizerState.DecimalCharacterReference:
                bool hexadecimal = State == TokenizerState.HexadecimalCharacterReference;
                if (hexadecimal ? IsHex(c) : IsDigit(c))
                {
                    int digit = IsDigit(c) ? c - '0' : (Lower(c) - 'a' + 10);
                    _code = Math.Min((_code * (hexadecimal ? 16 : 10)) + digit, 0x110000);
                }
                else if (c == ';')
                {
                    NumericReferenceEnd();
                }
                else
                {
                    Error("missing-semicolon-after-character-reference");
                    _position--;
                    NumericReferenceEnd();
                }

                break;
        }
    }

    private void SetIdentifier(bool publicId)
    {
        if (publicId)
        {
            _doctype!.PublicId = _identifier!.ToString();
        }
        else
        {
            _doctype!.SystemId = _identifier!.ToString();
        }
    }

    // The longest name of the table the input starts with (13.2.5.73).
    private void NamedReference()
    {
        var (names, longest) = NamedCharacters.Value;
        for (int length = Math.Min(longest, _input.Length - _position); length > 0; length--)
        {
            string candidate = _input.Substring(_position, length);
            if (!names.TryGetValue(candidate, out string? text))
            {
                continue;
            }

            _position += length;
            int next = _position < _input.Length ? _input[_position] : EndOfFile;
            if (InAttributeValue && candidate[^1] != ';' && (next == '=' || IsAlphanumeric(next)))
            {
                // A legacy name without its semicolon inside an attribute value stays text (historical reasons).
                _buffer.Append(candidate);
                FlushReference();
                State = _return;
                return;
            }

            if (candidate[^1] != ';')
            {
                Error("missing-semicolon-after-character-reference");
            }

            _buffer.Clear();
            _buffer.Append(text);
            FlushReference();
            State = _return;
            return;
        }

        FlushReference();
        State = TokenizerState.AmbiguousAmpersand;
    }

    // The code a numeric reference gives, mended as 13.2.5.80 says.
    private void NumericReferenceEnd()
    {
        long code = _code;
        if (code == 0)
        {
            Error("null-character-reference");
            code = 0xFFFD;
        }
        else if (code > 0x10FFFF)
        {
            Error("character-reference-outside-unicode-range");
            code = 0xFFFD;
        }
        else if (code is >= 0xD800 and <= 0xDFFF)
        {
            Error("surrogate-character-reference");
            code = 0xFFFD;
        }
        else if (code is >= 0xFDD0 and <= 0xFDEF || (code & 0xFFFE) == 0xFFFE)
        {
            Error("noncharacter-character-reference");
        }
        else if (code == 0x0D || (code < 0x20 && !IsWhitespace((int)code)) || code is >= 0x7F and <= 0x9F)
        {
            Error("control-character-reference");
            if (Windows1252.TryGetValue((int)code, out int replaced))
            {
                code = replaced;
            }
        }

        _buffer.Clear();
        _buffer.Append(char.ConvertFromUtf32((int)code));
        FlushReference();
        State = _return;
    }

    private static (Dictionary<string, string> Names, int Longest) ReadNamedCharacters()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("PdfOmnibus.Html.Parsing.NamedCharacters.txt")
            ?? throw new InvalidOperationException("The named character references are missing from the assembly.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        int longest = 0;
        for (string? line = reader.ReadLine(); line is not null; line = reader.ReadLine())
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            string[] parts = line.Split(' ');
            names[parts[0]] = string.Concat(parts.Skip(1).Select(hex => char.ConvertFromUtf32(int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture))));
            longest = Math.Max(longest, parts[0].Length);
        }

        return (names, longest);
    }
}

/// <summary>The tokenizer's states (WHATWG HTML, 13.2.5.1 to 13.2.5.80).</summary>
internal enum TokenizerState
{
    Data,
    Rcdata,
    Rawtext,
    ScriptData,
    Plaintext,
    TagOpen,
    EndTagOpen,
    TagName,
    RcdataLessThanSign,
    RcdataEndTagOpen,
    RcdataEndTagName,
    RawtextLessThanSign,
    RawtextEndTagOpen,
    RawtextEndTagName,
    ScriptDataLessThanSign,
    ScriptDataEndTagOpen,
    ScriptDataEndTagName,
    ScriptDataEscapeStart,
    ScriptDataEscapeStartDash,
    ScriptDataEscaped,
    ScriptDataEscapedDash,
    ScriptDataEscapedDashDash,
    ScriptDataEscapedLessThanSign,
    ScriptDataEscapedEndTagOpen,
    ScriptDataEscapedEndTagName,
    ScriptDataDoubleEscapeStart,
    ScriptDataDoubleEscaped,
    ScriptDataDoubleEscapedDash,
    ScriptDataDoubleEscapedDashDash,
    ScriptDataDoubleEscapedLessThanSign,
    ScriptDataDoubleEscapeEnd,
    BeforeAttributeName,
    AttributeName,
    AfterAttributeName,
    BeforeAttributeValue,
    AttributeValueDoubleQuoted,
    AttributeValueSingleQuoted,
    AttributeValueUnquoted,
    AfterAttributeValueQuoted,
    SelfClosingStartTag,
    BogusComment,
    MarkupDeclarationOpen,
    CommentStart,
    CommentStartDash,
    Comment,
    CommentLessThanSign,
    CommentLessThanSignBang,
    CommentLessThanSignBangDash,
    CommentLessThanSignBangDashDash,
    CommentEndDash,
    CommentEnd,
    CommentEndBang,
    Doctype,
    BeforeDoctypeName,
    DoctypeName,
    AfterDoctypeName,
    AfterDoctypePublicKeyword,
    BeforeDoctypePublicIdentifier,
    DoctypePublicIdentifierDoubleQuoted,
    DoctypePublicIdentifierSingleQuoted,
    AfterDoctypePublicIdentifier,
    BetweenDoctypePublicAndSystemIdentifiers,
    AfterDoctypeSystemKeyword,
    BeforeDoctypeSystemIdentifier,
    DoctypeSystemIdentifierDoubleQuoted,
    DoctypeSystemIdentifierSingleQuoted,
    AfterDoctypeSystemIdentifier,
    BogusDoctype,
    CdataSection,
    CdataSectionBracket,
    CdataSectionEnd,
    CharacterReference,
    NamedCharacterReference,
    AmbiguousAmpersand,
    NumericCharacterReference,
    HexadecimalCharacterReferenceStart,
    DecimalCharacterReferenceStart,
    HexadecimalCharacterReference,
    DecimalCharacterReference,
}
