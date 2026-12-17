using System.Globalization;
using System.Text;
using System.Text.Json;
using PdfOmnibus.Html.Css;
using Xunit.Abstractions;

namespace PdfOmnibus.Tests;

/// <summary>
/// The CSS parser (CSS Syntax 3) against css-parsing-tests (CC0, Fixtures/css-parsing-tests): tokens,
/// component values, declarations, rules and stylesheets as tinycss2, WeasyPrint's parser, reads them.
/// </summary>
public class CssParserTests(ITestOutputHelper output)
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "css-parsing-tests");

    [Theory]
    [InlineData("component_value_list.json")]
    [InlineData("one_component_value.json")]
    [InlineData("declaration_list.json")]
    [InlineData("blocks_contents.json")]
    [InlineData("one_declaration.json")]
    [InlineData("rule_list.json")]
    [InlineData("one_rule.json")]
    [InlineData("stylesheet.json")]
    public void Parsing_matches_css_parsing_tests(string file)
    {
        Func<string, object?> parse = file switch
        {
            "component_value_list.json" => css => CssParser.ComponentValues(css),
            "one_component_value.json" => CssParser.ParseOneComponentValue,
            "declaration_list.json" => css => CssParser.ParseDeclarationList(css),
            "blocks_contents.json" => css => CssParser.ParseBlockContents(css),
            "one_declaration.json" => CssParser.ParseOneDeclaration,
            "rule_list.json" => css => CssParser.ParseRuleList(css),
            "one_rule.json" => CssParser.ParseOneRule,
            _ => css => CssParser.ParseStylesheet(css),
        };
        Run(file, parse);
    }

    private void Run(string file, Func<string, object?> parse)
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures, file)));
        JsonElement[] items = [.. json.RootElement.EnumerateArray()];
        var failures = new List<string>();
        for (int i = 0; i + 1 < items.Length; i += 2)
        {
            string input = items[i].GetString()!;
            string expected = Canonical(items[i + 1]);
            string actual;
            try
            {
                actual = Canonical(parse(input));
            }
            catch (Exception e)
            {
                actual = $"threw {e.GetType().Name}: {e.Message}";
            }

            if (actual != expected)
            {
                failures.Add($"--- {input.Replace("\n", "\\n", StringComparison.Ordinal)}\nexpected: {expected}\nactual:   {actual}");
            }
        }

        foreach (string failure in failures.Take(10))
        {
            output.WriteLine(failure);
        }

        Assert.True(failures.Count == 0, $"{failures.Count} of {items.Length / 2} cases differ");
    }

    // Both sides as one canonical text: arrays, strings quoted, numbers in their shortest round-trip form.
    private static string Canonical(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => "[" + string.Join(",", value.EnumerateArray().Select(Canonical)) + "]",
        JsonValueKind.String => Quote(value.GetString()!),
        JsonValueKind.Number => Number(value.GetDouble()),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => "null",
    };

    private static string Quote(string text) => JsonSerializer.Serialize(text);

    private static string Number(double value) => value == 0 ? "0" : value.ToString("R", CultureInfo.InvariantCulture); // -0 as 0, as the fixtures write it

    private static string List(IEnumerable<string> items) => "[" + string.Join(",", items) + "]";

    internal static string Canonical(object? value) => value switch
    {
        null => "null",
        CssToken token => Token(token),
        CssBlock block => List([Quote(block.Open switch { '{' => "{}", '[' => "[]", _ => "()" }), .. block.Content.Select(Canonical)]),
        CssFunction function => List([Quote("function"), Quote(function.Name), .. function.Arguments.Select(Canonical)]),
        CssDeclaration declaration => List([Quote("declaration"), Quote(declaration.Name), List(declaration.Value.Select(Canonical)), declaration.Important ? "true" : "false"]),
        CssAtRule rule => List([Quote("at-rule"), Quote(rule.Name), List(rule.Prelude.Select(Canonical)), rule.Block is null ? "null" : List(rule.Block.Select(Canonical))]),
        CssQualifiedRule rule => List([Quote("qualified rule"), List(rule.Prelude.Select(Canonical)), List(rule.Block.Select(Canonical))]),
        CssParseError error => List([Quote("error"), Quote(error.Kind)]),
        System.Collections.IEnumerable items => List(items.Cast<object?>().Select(Canonical)),
        _ => Quote(value.ToString()!),
    };

    private static string Token(CssToken token)
    {
        string type = token.IsInteger ? "integer" : "number";
        return token.Kind switch
        {
            CssTokenKind.Ident => List([Quote("ident"), Quote(token.Value)]),
            CssTokenKind.AtKeyword => List([Quote("at-keyword"), Quote(token.Value)]),
            CssTokenKind.Hash => List([Quote("hash"), Quote(token.Value), Quote(token.IsId ? "id" : "unrestricted")]),
            CssTokenKind.String => List([Quote("string"), Quote(token.Value)]),
            CssTokenKind.Url => List([Quote("url"), Quote(token.Value)]),
            CssTokenKind.Delim => Quote(token.Value),
            CssTokenKind.Number => List([Quote("number"), Quote(token.Representation), Number(token.Number), Quote(type)]),
            CssTokenKind.Percentage => List([Quote("percentage"), Quote(token.Representation), Number(token.Number), Quote(type)]),
            CssTokenKind.Dimension => List([Quote("dimension"), Quote(token.Representation), Number(token.Number), Quote(type), Quote(token.Unit)]),
            CssTokenKind.UnicodeRange => List([Quote("unicode-range"), Number(token.Range.Start), Number(token.Range.End)]),
            CssTokenKind.IncludeMatch => Quote("~="),
            CssTokenKind.DashMatch => Quote("|="),
            CssTokenKind.PrefixMatch => Quote("^="),
            CssTokenKind.SuffixMatch => Quote("$="),
            CssTokenKind.SubstringMatch => Quote("*="),
            CssTokenKind.Column => Quote("||"),
            CssTokenKind.Whitespace => Quote(" "),
            CssTokenKind.Cdo => Quote("<!--"),
            CssTokenKind.Cdc => Quote("-->"),
            CssTokenKind.Colon => Quote(":"),
            CssTokenKind.Semicolon => Quote(";"),
            CssTokenKind.Comma => Quote(","),
            CssTokenKind.Error => List([Quote("error"), Quote(token.Value)]),
            _ => Quote(token.Kind.ToString()),
        };
    }

    [Fact]
    public void A_stylesheet_reads_into_rules_and_declarations()
    {
        List<CssRule> rules = CssParser.ParseStylesheet("@page { size: A4; margin: 2cm } h1, .title > b { color: #c00 !important; font: bold 12pt/1.2 serif }");

        CssAtRule page = Assert.IsType<CssAtRule>(rules[0]);
        Assert.Equal("page", page.Name);
        Assert.Equal(["size", "margin"], CssParser.ParseDeclarationList(page.Block!).OfType<CssDeclaration>().Select(d => d.Name));
        CssQualifiedRule style = Assert.IsType<CssQualifiedRule>(rules[1]);
        List<CssDeclaration> declarations = [.. CssParser.ParseDeclarationList(style.Block).OfType<CssDeclaration>()];
        Assert.True(declarations[0].Important);
        Assert.Equal(["color", "font"], declarations.Select(d => d.Name));
        var text = new StringBuilder();
        foreach (CssComponent value in declarations[1].Value)
        {
            text.Append(value);
        }

        Assert.Equal(" bold 12pt/1.2 serif ", text.ToString()); // a value keeps its white space, as tinycss2's does
    }
}
