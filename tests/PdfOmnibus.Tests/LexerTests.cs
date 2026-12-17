using System.Text;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;

namespace PdfOmnibus.Tests;

/// <summary>
/// The lexer (ISO 32000-1, 7.2, 7.3): every kind of token, the spec's own examples, and round trips
/// through PdfOmnibus's writer.
/// </summary>
public class LexerTests
{
    private static Token[] Tokens(string text)
    {
        var lexer = new PdfLexer(Encoding.Latin1.GetBytes(text));
        var tokens = new List<Token>();
        for (Token token = lexer.Next(); token.Kind != TokenKind.EndOfFile; token = lexer.Next())
        {
            tokens.Add(token);
        }

        return [.. tokens];
    }

    private static Token Single(string text) => Assert.Single(Tokens(text));

    private static string Latin1(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    // ---------------------------------------------------------------- whitespace, comments, delimiters

    [Fact]
    public void Whitespace_and_comments_separate_tokens()
    {
        Token[] tokens = Tokens("%PDF-1.7\n\0\t\f 1 % a comment\r\n2\r%%EOF");
        Assert.Equal([1L, 2L], tokens.Select(t => t.Integer));
    }

    [Fact]
    public void Delimiters_are_tokens_of_their_own()
    {
        Assert.Equal(
            [TokenKind.DictionaryStart, TokenKind.Name, TokenKind.ArrayStart, TokenKind.Integer, TokenKind.ArrayEnd, TokenKind.DictionaryEnd,
             TokenKind.BraceStart, TokenKind.Keyword, TokenKind.BraceEnd],
            Tokens("<</Kids[1]>>{add}").Select(t => t.Kind));
    }

    [Fact]
    public void Tokens_know_where_they_start() =>
        Assert.Equal([0, 3, 6], Tokens("12 /A (x)").Select(t => t.Position));

    // ---------------------------------------------------------------- numbers (7.3.3)

    [Theory]
    [InlineData("123", 123)]
    [InlineData("43445", 43445)]
    [InlineData("+17", 17)]
    [InlineData("-98", -98)]
    [InlineData("0", 0)]
    public void Integers(string text, long value) =>
        Assert.Equal((TokenKind.Integer, value), (Single(text).Kind, Single(text).Integer));

    [Theory]
    [InlineData("34.5", 34.5)]
    [InlineData("-3.62", -3.62)]
    [InlineData("+123.6", 123.6)]
    [InlineData("4.", 4)]
    [InlineData("-.002", -0.002)]
    [InlineData("0.0", 0)]
    [InlineData("99999999999999999999", 1e20)] // too large for 64 bits
    public void Reals(string text, double value) =>
        Assert.Equal((TokenKind.Real, value), (Single(text).Kind, Single(text).Real));

    [Theory]
    [InlineData("1.2.3")]
    [InlineData("+")]
    [InlineData("-.")]
    [InlineData("12abc")]
    public void Almost_numbers_are_keywords(string text) =>
        Assert.Equal((TokenKind.Keyword, text), (Single(text).Kind, Single(text).Text));

    // ---------------------------------------------------------------- literal strings (7.3.4.2)

    [Theory]
    [InlineData("(This is a string)", "This is a string")]
    [InlineData("(Strings may contain balanced parentheses ( ) and\nspecial characters (*!&}^% and so on).)",
        "Strings may contain balanced parentheses ( ) and\nspecial characters (*!&}^% and so on).")]
    [InlineData("()", "")]
    [InlineData("(It has zero (0) length.)", "It has zero (0) length.")]
    [InlineData("(Escapes: \\n\\r\\t\\b\\f\\(\\)\\\\)", "Escapes: \n\r\t\b\f()\\")]
    [InlineData("(\\0053)", "\x0005" + "3")]        // three octal digits at most: \005, then 3
    [InlineData("(\\53)", "+")]                      // \053 written short
    [InlineData("(\\7)", "\x0007")]
    [InlineData("(\\q)", "q")]                       // an unknown escape is the character itself
    [InlineData("(These \\\r\ntwo strings \\\nare the same.)", "These two strings are the same.")] // backslash + end-of-line
    [InlineData("(a\r\nb\rc\nd)", "a\nb\nc\nd")]     // every bare end-of-line is one LF
    public void Literal_strings(string text, string value)
    {
        Token token = Single(text);
        Assert.Equal((TokenKind.String, value), (token.Kind, Latin1(token.Bytes!)));
    }

    [Theory]
    [InlineData("(no end")]
    [InlineData("(open (inner)")]
    [InlineData("(ends in a backslash\\")]
    public void Unterminated_strings_are_errors(string text)
    {
        var error = Assert.Throws<PdfParseException>(() => Tokens(text));
        Assert.Equal(0, error.Position);
    }

    // ---------------------------------------------------------------- hexadecimal strings (7.3.4.3)

    [Theory]
    [InlineData("<4E6F762073686D6F7A206B6120706F702E>", "Nov shmoz ka pop.")]
    [InlineData("<90 1f\na3>", "\x0090\x001F\x00A3")]
    [InlineData("<901FA>", "\x0090\x001F\x00A0")] // an odd count: the last digit gets a 0
    [InlineData("<>", "")]
    public void Hexadecimal_strings(string text, string value) =>
        Assert.Equal(value, Latin1(Single(text).Bytes!));

    [Fact]
    public void A_bad_digit_in_a_hexadecimal_string_is_an_error() =>
        Assert.Equal(3, Assert.Throws<PdfParseException>(() => Tokens("<4EzA>")).Position);

    // ---------------------------------------------------------------- names (7.3.5, Table 4)

    [Theory]
    [InlineData("/Name1", "Name1")]
    [InlineData("/ASomewhatLongerName", "ASomewhatLongerName")]
    [InlineData("/A;Name_With-Various***Characters?", "A;Name_With-Various***Characters?")]
    [InlineData("/1.2", "1.2")]
    [InlineData("/$$", "$$")]
    [InlineData("/@pattern", "@pattern")]
    [InlineData("/.notdef", ".notdef")]
    [InlineData("/Lime#20Green", "Lime Green")]
    [InlineData("/paired#28#29parentheses", "paired()parentheses")]
    [InlineData("/The_Key_of_F#23_Minor", "The_Key_of_F#_Minor")]
    [InlineData("/A#42", "AB")]
    [InlineData("/", "")]                          // the empty name is a name
    [InlineData("/caf#C3#A9", "caf\x00E9")]        // UTF-8 bytes
    [InlineData("/caf#E9", "caf\x00E9")]           // not UTF-8: read as Latin-1
    [InlineData("/A#2", "A#2")]                    // a # without two hex digits stays
    public void Names(string text, string value) =>
        Assert.Equal((TokenKind.Name, value), (Single(text).Kind, Single(text).Text));

    [Fact]
    public void A_name_ends_at_the_next_delimiter() =>
        Assert.Equal(["Type", "Page"], Tokens("/Type/Page").Select(t => t.Text));

    // ---------------------------------------------------------------- keywords

    [Fact]
    public void Keywords_are_runs_of_regular_characters() =>
        Assert.Equal(["true", "false", "null", "obj", "endobj", "R", "stream", "xref", "trailer", "startxref", "Tj", "T*", "'", "\""],
            Tokens("true false null obj endobj R stream xref trailer startxref Tj T* ' \"").Select(t => t.Text));

    [Fact]
    public void A_reference_is_three_tokens() =>
        Assert.Equal(["12", "0", "R"], Tokens("12 0 R").Select(t => t.ToString()));

    [Theory]
    [InlineData(">")]
    [InlineData(")")]
    public void Stray_closing_delimiters_are_errors(string text) =>
        Assert.Throws<PdfParseException>(() => Tokens(text));

    // ---------------------------------------------------------------- round trips through PdfOmnibus's writer

    [Fact]
    public void Every_byte_survives_a_literal_string_round_trip()
    {
        byte[] all = [.. Enumerable.Range(0, 256).Select(b => (byte)b)];
        Assert.Equal(all, Single(new PdfString(all).ToString()).Bytes);
    }

    [Fact]
    public void Every_byte_survives_a_hexadecimal_string_round_trip()
    {
        byte[] all = [.. Enumerable.Range(0, 256).Select(b => (byte)b)];
        Assert.Equal(all, Single(new PdfString(all, PdfStringFormat.Hexadecimal).ToString()).Bytes);
    }

    [Theory]
    [InlineData("Type")]
    [InlineData("A B")]
    [InlineData("paired()<>[]{}/%#")]
    [InlineData("\x00E9\x03A9\x4E2D")]                    // é Ω 中: UTF-8 written as #xx
    [InlineData("")]
    public void Names_survive_a_round_trip(string name) =>
        Assert.Equal(name, Single(new PdfName(name).ToString()).Text);

    [Theory]
    [InlineData(0)]
    [InlineData(-0.5)]
    [InlineData(612.35)]
    [InlineData(-12345.12345)]
    [InlineData(1e-5)]
    public void Reals_survive_a_round_trip(double value)
    {
        Token token = Single(new PdfReal(value).ToString()); // whole numbers come back as integers: 0, not 0.0
        Assert.Equal(value, token.Kind == TokenKind.Integer ? token.Integer : token.Real, precision: 5);
    }

    [Fact]
    public void A_whole_dictionary_written_by_PdfOmnibus_lexes_back()
    {
        var dictionary = new PdfDictionary
        {
            ["Type"] = new PdfName("Annot"),
            ["Rect"] = PdfArray.FromNumbers(72, 700.5, 172, 714),
            ["Contents"] = PdfString.FromText("Caf\x00E9 (menu)"),
            ["F"] = new PdfInteger(4),
            ["Open"] = PdfBoolean.True,
            ["Parent"] = new PdfReference(3, 0),
            ["Nothing"] = PdfNull.Instance, // a null entry is the same as none (7.3.7), so the writer leaves it out
        };

        Assert.Equal(
            // The text string isn't ASCII, so PdfOmnibus writes it as UTF-16BE in hexadecimal.
            "<< /Type /Annot /Rect [ 72 700.5 172 714 ] /Contents <FEFF00430061006600E900200028006D0065006E00750029> /F 4 /Open true /Parent 3 0 R >>",
            string.Join(" ", Tokens(dictionary.ToString()).Select(t => t.Kind switch
            {
                TokenKind.DictionaryStart => "<<",
                TokenKind.DictionaryEnd => ">>",
                TokenKind.ArrayStart => "[",
                TokenKind.ArrayEnd => "]",
                _ => t.ToString(),
            })));
    }
}
