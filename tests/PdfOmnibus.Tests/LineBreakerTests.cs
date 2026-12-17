using System.Globalization;
using System.IO.Compression;
using System.Text;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// The Unicode Line Breaking Algorithm (UAX #14) against Unicode's own conformance test,
/// LineBreakTest.txt (Fixtures/unicode, gzipped, Unicode license), and a few readable cases.
/// </summary>
public class LineBreakerTests
{
    private static readonly string TestFile = Path.Combine(AppContext.BaseDirectory, "Fixtures", "unicode", "LineBreakTest.txt.gz");

    // The UTF-16 indexes where lines may break, end of text included.
    private static int[] Breaks(string text) => [.. LineBreaker.FindBreaks(text).Select(b => b.Index)];

    [Fact]
    public void Unicode_line_break_test_passes()
    {
        using var reader = new StreamReader(new GZipStream(File.OpenRead(TestFile), CompressionMode.Decompress));
        string header = reader.ReadLine()!;
        Assert.Equal($"# LineBreakTest-{LineBreaker.UnicodeVersion}.txt", header); // the test and the data are the same version

        var failures = new List<string>();
        int count = 0;
        string? line;
        for (int number = 2; (line = reader.ReadLine()) is not null; number++)
        {
            string data = line.Split('#')[0].Trim();
            if (data.Length == 0)
            {
                continue;
            }

            // "× 0041 × 0062 ÷ 0020 ÷": a sign before and after every code point
            string[] tokens = data.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var text = new StringBuilder();
            var expected = new List<int>();
            for (int i = 1; i < tokens.Length; i += 2)
            {
                text.Append(char.ConvertFromUtf32(int.Parse(tokens[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
                if (tokens[i + 1] == "÷")
                {
                    expected.Add(text.Length);
                }
            }

            count++;
            int[] actual = Breaks(text.ToString());
            if (!actual.SequenceEqual(expected))
            {
                failures.Add($"line {number}: expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]: {line}");
            }
        }

        Assert.True(count > 10_000, $"only {count} test lines");
        Assert.True(failures.Count == 0, $"{failures.Count} of {count} lines fail:\n{string.Join("\n", failures.Take(20))}");
    }

    [Theory]
    [InlineData("Hello, world!", new[] { 7, 13 })]               // after the space only; "," and "!" stay with their word
    [InlineData("fox\x2014jumps", new[] { 3, 4, 9 })]            // before and after an em dash
    [InlineData("\x65E5\x672C\x8A9E", new[] { 1, 2, 3 })]        // between ideographs
    [InlineData("person(s) and $(12.35)", new[] { 10, 14, 22 })] // "(" after a letter, and numbers, hold together
    [InlineData("well-known", new[] { 5, 10 })]                  // after a hyphen
    [InlineData("-5 or 1/2", new[] { 3, 6, 9 })]                 // a minus sign stays with its number
    [InlineData("a\x00A0b c", new[] { 4, 5 })]                   // no break at a no-break space
    [InlineData("\xAB Bonjour \xBB", new[] { 11 })]              // French quotes stay with their words
    [InlineData("", new int[0])]
    public void Breaks_fall_where_readers_expect_them(string text, int[] breaks) =>
        Assert.Equal(breaks, Breaks(text));

    [Fact]
    public void Line_separators_force_a_break()
    {
        Assert.Equal(
            [new LineBreak(2, true), new LineBreak(5, true), new LineBreak(7, false), new LineBreak(9, true)],
            LineBreaker.FindBreaks("a\nb\r\nc d\x2028")); // after LF, after CR LF (one break), before "d", the end
    }

    [Fact]
    public void Emoji_and_flags_stay_whole()
    {
        string family = "\U0001F468\x200D\U0001F469\x200D\U0001F467"; // man ZWJ woman ZWJ girl: one emoji
        string flags = "\U0001F1EB\U0001F1F7\U0001F1E9\U0001F1EA";      // FR DE: two flags, four regional indicators
        string thumb = "\U0001F44D\U0001F3FD";                           // thumbs up with a skin tone

        Assert.Equal([family.Length], Breaks(family));
        Assert.Equal([4, 8], Breaks(flags));
        Assert.Equal([thumb.Length], Breaks(thumb));
    }

    [Fact]
    public void Combining_marks_stay_with_their_letter() =>
        Assert.Equal([3, 5], Breaks("e\x0301 a\x0308")); // é and ä written with combining accents: before "ä", the end
}
