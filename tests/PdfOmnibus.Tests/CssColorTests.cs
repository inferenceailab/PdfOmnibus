using System.Text.Json;
using PdfOmnibus.Html.Style;
using Xunit.Abstractions;

namespace PdfOmnibus.Tests;

/// <summary>CSS colors (CSS Color 4) against css-parsing-tests (CC0): each as CSSOM serializes it.</summary>
public class CssColorTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("color_keywords_3.json")]
    [InlineData("color_hexadecimal_3.json")]
    [InlineData("color_hexadecimal_4.json")]
    [InlineData("color_hsl_3.json")]
    [InlineData("color_hsl_4.json")]
    [InlineData("color_hwb_4.json")]
    public void Colors_serialize_as_css_parsing_tests_say(string file)
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "css-parsing-tests", file)));
        JsonElement[] items = [.. json.RootElement.EnumerateArray()];
        var failures = new List<string>();
        for (int i = 0; i + 1 < items.Length; i += 2)
        {
            string input = items[i].GetString()!;
            string expected = items[i + 1].ValueKind == JsonValueKind.Null ? "null" : items[i + 1].GetString()!;
            CssColor? color = CssColorParser.Parse(input);
            if (!Same(color, expected))
            {
                failures.Add($"{input}: expected {expected}, got {color?.ToString() ?? "null"}");
            }
        }

        foreach (string failure in failures.Take(12))
        {
            output.WriteLine(failure);
        }

        Assert.True(failures.Count == 0, $"{failures.Count} of {items.Length / 2} cases differ");
    }

    // The fixtures give channels unrounded ("rgb(31.875, 31.875, 31.875)"): compared to a thousandth of a level.
    private static bool Same(CssColor? color, string expected)
    {
        if (color is not { } c || expected == "null")
        {
            return color is null && expected == "null";
        }

        double[] numbers = [.. expected[(expected.IndexOf('(') + 1)..^1].Split(',').Select(n => double.Parse(n, System.Globalization.CultureInfo.InvariantCulture))];
        double[] actual = [c.R * 255, c.G * 255, c.B * 255, c.A];
        return numbers.Select((n, i) => Math.Abs(n - actual[i]) < 1e-3).All(x => x) && (numbers.Length == 4 || c.A == 1);
    }
}
