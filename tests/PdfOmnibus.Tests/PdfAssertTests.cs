using System.Text;
using System.Text.RegularExpressions;
using PdfOmnibus.Fonts;
using Xunit.Sdk;

namespace PdfOmnibus.Tests;

/// <summary>The structure check must catch broken files, or every test that relies on it proves nothing.</summary>
public class PdfAssertTests
{
    private static string ValidFile()
    {
        var document = new PdfDocument { CompressContent = false };
        document.AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 12).ShowText("Hi").EndText();
        return PdfAssert.SaveAndCheck(document);
    }

    // Edits keep the file length the same, so every other offset stays correct.
    private static void AssertDetects(Func<string, string> corrupt, string expectedMessage)
    {
        string broken = corrupt(ValidFile());
        var error = Assert.ThrowsAny<XunitException>(() => PdfAssert.CheckStructure(Encoding.Latin1.GetBytes(broken)));
        Assert.Contains(expectedMessage, error.Message);
    }

    [Fact]
    public void Accepts_a_valid_file() => ValidFile();

    [Fact]
    public void Detects_a_wrong_xref_offset() =>
        AssertDetects(pdf =>
        {
            int entry = pdf.IndexOf(" 00000 n\r\n", StringComparison.Ordinal) - 10;
            int offset = int.Parse(pdf.AsSpan(entry, 10));
            return string.Concat(pdf.AsSpan(0, entry), $"{offset + 1:D10}", pdf.AsSpan(entry + 10));
        }, "doesn't start there");

    [Fact]
    public void Detects_a_wrong_stream_length() =>
        AssertDetects(pdf => AddOne(pdf, @"/Length (\d+) >>"), "says /Length");

    [Fact]
    public void Detects_a_dangling_reference() =>
        AssertDetects(pdf => pdf.Replace("/Parent 2 0 R", "/Parent 9 0 R"), "Reference 9 0 R");

    [Fact]
    public void Detects_a_wrong_startxref() =>
        AssertDetects(pdf => AddOne(pdf, @"startxref\n(\d+)"), "startxref says");

    // Adds 1 to the number captured by the first match of the pattern.
    private static string AddOne(string pdf, string pattern)
    {
        Match match = Regex.Match(pdf, pattern);
        Assert.True(match.Success, $"Test setup: '{pattern}' not found.");
        Group number = match.Groups[1];
        return string.Concat(pdf.AsSpan(0, number.Index), (int.Parse(number.Value) + 1).ToString(), pdf.AsSpan(number.Index + number.Length));
    }
}
