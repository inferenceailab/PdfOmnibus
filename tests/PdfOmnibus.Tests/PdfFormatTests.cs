using PdfOmnibus.IO;

namespace PdfOmnibus.Tests;

public class PdfFormatTests
{
    [Fact]
    public void Date_with_only_a_year_defaults_the_rest() =>
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), PdfFormat.ParseDate("D:2026"));

    [Fact]
    public void Date_with_z_is_utc() =>
        Assert.Equal(new DateTimeOffset(2026, 11, 29, 14, 30, 5, TimeSpan.Zero), PdfFormat.ParseDate("D:20261129143005Z"));

    [Fact]
    public void Date_with_negative_offset() =>
        Assert.Equal(
            new DateTimeOffset(2026, 11, 29, 14, 30, 5, new TimeSpan(-5, -30, 0)),
            PdfFormat.ParseDate("D:20261129143005-05'30'"));

    [Theory]
    [InlineData("garbage")]
    [InlineData("D:20261340")]
    [InlineData("D:20261129143005X")]
    public void Invalid_date_returns_null(string text) => Assert.Null(PdfFormat.ParseDate(text));

    [Fact]
    public void Formatted_date_parses_back()
    {
        var date = new DateTimeOffset(2026, 6, 15, 8, 5, 59, TimeSpan.FromHours(-7));
        Assert.Equal(date, PdfFormat.ParseDate(PdfFormat.Date(date)));
    }
}
