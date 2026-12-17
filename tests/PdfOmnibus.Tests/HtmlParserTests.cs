using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PdfOmnibus.Html;
using PdfOmnibus.Html.Parsing;
using Xunit.Abstractions;

namespace PdfOmnibus.Tests;

/// <summary>
/// The HTML parser (WHATWG HTML, 13.2) against html5lib-tests (MIT, Fixtures/html5lib): the tokenizer's
/// cases, and the tree-construction cases a browser's parser must pass, as their tree dumps. Fragment cases
/// (innerHTML) and those for scripting on are left out: PdfOmnibus parses documents, with scripting off.
/// </summary>
public class HtmlParserTests(ITestOutputHelper output)
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "html5lib");

    public static TheoryData<string> TreeFiles() => [.. Directory.GetFiles(Path.Combine(Fixtures, "tree-construction"), "*.dat").Select(file => Path.GetFileName(file))];

    public static TheoryData<string> TokenizerFiles() => [.. Directory.GetFiles(Path.Combine(Fixtures, "tokenizer"), "*.test").Select(file => Path.GetFileName(file))];

    // Cases that test more than parsing: a selectedcontent element showing a copy of the selected option is the DOM's
    // work when options are inserted (4.10.7), which print templates don't use.
    private static readonly HashSet<string> KnownDifferences =
    [
        "webkit02.dat:<select><button><selectedcontent></button><option>X",
        "webkit02.dat:<select><button><selectedcontent></button><option>x<i>i<b>ib</i>b",
        "webkit02.dat:<select><button><selectedcontent></button><option>X<option>Y",
        "webkit02.dat:<select><button><selectedcontent></button><option>X<option selected>Y",
    ];

    [Theory]
    [MemberData(nameof(TreeFiles))]
    public void Tree_construction_matches_html5lib(string file)
    {
        string text = File.ReadAllText(Path.Combine(Fixtures, "tree-construction", file)).Replace("\r\n", "\n", StringComparison.Ordinal);
        var failures = new List<string>();
        int run = 0;
        foreach (string block in Regex.Split("\n" + text, @"\n(?=#data\n)").Where(b => b.StartsWith("#data\n", StringComparison.Ordinal)))
        {
            if (block.Contains("\n#document-fragment\n", StringComparison.Ordinal) || block.Contains("\n#script-on\n", StringComparison.Ordinal))
            {
                continue;
            }

            string data = block[6..block.IndexOf("\n#errors\n", StringComparison.Ordinal)];
            int document = block.IndexOf("\n#document\n", StringComparison.Ordinal);
            string expected = block[(document + 11)..].TrimEnd('\n');
            string actual;
            try
            {
                actual = Dump(HtmlDocument.Parse(data));
            }
            catch (Exception e)
            {
                actual = $"threw {e.GetType().Name}: {e.Message}\n{e.StackTrace?.Split('\n').FirstOrDefault()}";
            }

            run++;
            if (actual != expected && !KnownDifferences.Contains($"{file}:{data}"))
            {
                failures.Add($"--- {file}: {Escape(data)}\nexpected:\n{expected}\nactual:\n{actual}");
            }
        }

        foreach (string failure in failures.Take(8))
        {
            output.WriteLine(failure);
        }

        Assert.True(failures.Count == 0, $"{failures.Count} of {run} cases differ");
    }

    private static string Escape(string text) => text.Replace("\n", "\\n", StringComparison.Ordinal);

    // The html5lib tree dump: "| " and two spaces a level, attributes sorted, template content under "content".
    internal static string Dump(HtmlNode root)
    {
        var lines = new List<string>();
        void Node(HtmlNode node, int depth)
        {
            string indent = "| " + new string(' ', depth * 2);
            switch (node)
            {
                case HtmlDocumentType doctype:
                    lines.Add(doctype.PublicId is null && doctype.SystemId is null
                        ? $"{indent}<!DOCTYPE {doctype.Name}>"
                        : $"{indent}<!DOCTYPE {doctype.Name} \"{doctype.PublicId}\" \"{doctype.SystemId}\">");
                    break;
                case HtmlComment comment:
                    lines.Add($"{indent}<!-- {comment.Data} -->");
                    break;
                case HtmlText t:
                    lines.Add($"{indent}\"{t.Data}\"");
                    break;
                case HtmlElement element:
                    string prefix = element.Namespace switch { HtmlNamespace.Svg => "svg ", HtmlNamespace.MathML => "math ", _ => "" };
                    lines.Add($"{indent}<{prefix}{element.Name}>");
                    foreach (HtmlAttribute attribute in element.Attributes.OrderBy(a => a.Prefix is null ? a.Name : $"{a.Prefix} {a.Name}", StringComparer.Ordinal))
                    {
                        string name = attribute.Prefix is null ? attribute.Name : $"{attribute.Prefix} {attribute.Name}";
                        lines.Add($"{indent}  {name}=\"{attribute.Value}\"");
                    }

                    if (element.Content is { } content)
                    {
                        lines.Add($"{indent}  content");
                        foreach (HtmlNode child in content.Children)
                        {
                            Node(child, depth + 2);
                        }
                    }

                    break;
            }

            foreach (HtmlNode child in node.Children)
            {
                Node(child, depth + 1);
            }
        }

        foreach (HtmlNode child in root.Children)
        {
            Node(child, 0);
        }

        return string.Join("\n", lines);
    }

    [Theory]
    [MemberData(nameof(TokenizerFiles))]
    public void Tokenizer_matches_html5lib(string file)
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures, "tokenizer", file)));
        if (!json.RootElement.TryGetProperty("tests", out JsonElement tests))
        {
            return;
        }

        var failures = new List<string>();
        int run = 0;
        foreach (JsonElement test in tests.EnumerateArray())
        {
            bool doubleEscaped = test.TryGetProperty("doubleEscaped", out JsonElement escaped) && escaped.GetBoolean();
            string input = Unescape(test.GetProperty("input").GetString()!, doubleEscaped);
            string[] states = test.TryGetProperty("initialStates", out JsonElement initial) ? [.. initial.EnumerateArray().Select(s => s.GetString()!)] : ["Data state"];
            string expected = string.Join("\n", Merge(test.GetProperty("output").EnumerateArray().Select(token => Expected(token, doubleEscaped))));
            foreach (string state in states)
            {
                var tokenizer = new HtmlTokenizer(input)
                {
                    State = state switch
                    {
                        "PLAINTEXT state" => TokenizerState.Plaintext,
                        "RCDATA state" => TokenizerState.Rcdata,
                        "RAWTEXT state" => TokenizerState.Rawtext,
                        "Script data state" => TokenizerState.ScriptData,
                        "CDATA section state" => TokenizerState.CdataSection,
                        _ => TokenizerState.Data,
                    },
                    LastStartTag = test.TryGetProperty("lastStartTag", out JsonElement last) ? last.GetString() : null,
                };
                var tokens = new List<string>();
                for (HtmlToken token = tokenizer.Next(); token.Type != TokenType.EndOfFile; token = tokenizer.Next())
                {
                    tokens.Add(Actual(token));
                }

                run++;
                string actual = string.Join("\n", Merge(tokens));
                if (actual != expected)
                {
                    failures.Add($"--- {test.GetProperty("description").GetString()} ({state}): {Escape(input)}\nexpected:\n{expected}\nactual:\n{actual}");
                }
            }
        }

        foreach (string failure in failures.Take(8))
        {
            output.WriteLine(failure);
        }

        Assert.True(failures.Count == 0, $"{failures.Count} of {run} cases differ");
    }

    private static string Unescape(string text, bool escaped) =>
        escaped ? Regex.Replace(text, @"\\u([0-9A-Fa-f]{4})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString()) : text;

    private static string Expected(JsonElement token, bool escaped)
    {
        JsonElement[] parts = [.. token.EnumerateArray()];
        string S(int i) => parts[i].ValueKind == JsonValueKind.Null ? "null" : Unescape(parts[i].GetString()!, escaped);
        return S(0) switch
        {
            "StartTag" => $"StartTag {S(1)} {string.Join(" ", parts[2].EnumerateObject().Select(a => $"{a.Name}={Unescape(a.Value.GetString()!, escaped)}"))}{(parts.Length > 3 && parts[3].GetBoolean() ? " /" : "")}",
            "EndTag" => $"EndTag {S(1)}",
            "Comment" => $"Comment {S(1)}",
            "Character" => $"Character {S(1)}",
            "DOCTYPE" => $"DOCTYPE {S(1)} {S(2)} {S(3)} {parts[4].GetBoolean()}",
            _ => S(0),
        };
    }

    private static string Actual(HtmlToken token) => token.Type switch
    {
        TokenType.StartTag => $"StartTag {token.Name} {string.Join(" ", token.Attributes.Select(a => $"{a.Name}={a.Value}"))}{(token.SelfClosing ? " /" : "")}",
        TokenType.EndTag => $"EndTag {token.Name}",
        TokenType.Comment => $"Comment {token.Data}",
        TokenType.Characters => $"Character {token.Data}",
        TokenType.Doctype => $"DOCTYPE {token.Name ?? "null"} {token.PublicId ?? "null"} {token.SystemId ?? "null"} {!token.ForceQuirks}",
        _ => token.Type.ToString(),
    };

    // Adjacent characters are one run, however they were cut.
    private static List<string> Merge(IEnumerable<string> tokens)
    {
        var merged = new List<string>();
        foreach (string token in tokens)
        {
            if (token.StartsWith("Character ", StringComparison.Ordinal) && merged.Count > 0 && merged[^1].StartsWith("Character ", StringComparison.Ordinal))
            {
                merged[^1] += token["Character ".Length..];
            }
            else
            {
                merged.Add(token);
            }
        }

        return merged;
    }

    [Fact]
    public void A_template_document_parses_into_the_tree_a_browser_builds()
    {
        const string body = "<title>Invoice &amp; receipt</title><p class=total id=sum>Total: &euro;12<p>Paid<table><tr><td>A<td>B</table>";
        HtmlDocument document = HtmlDocument.Parse("<!DOCTYPE html>" + body);

        Assert.Equal("Invoice & receipt", document.Title);
        Assert.Equal(HtmlQuirksMode.NoQuirks, document.QuirksMode);
        HtmlElement total = document.GetElementById("sum")!;
        Assert.Equal(["total"], total.Classes);
        Assert.Equal("Total: €12", total.TextContent);
        Assert.Equal(["p", "p", "table"], document.Body!.Children.OfType<HtmlElement>().Select(e => e.Name)); // the table closes the p
        Assert.Equal(2, document.Descendants().Count(e => e.Is("td")));
        Assert.Empty(document.Errors);

        // Without a doctype, quirks mode: a table doesn't close a paragraph, as old browsers had it.
        HtmlDocument quirky = HtmlDocument.Parse(body);
        Assert.Equal(HtmlQuirksMode.Quirks, quirky.QuirksMode);
        Assert.Equal(["p", "p"], quirky.Body!.Children.OfType<HtmlElement>().Select(e => e.Name));
        Assert.Contains("missing-doctype", quirky.Errors);
    }

    [Fact]
    public void Inline_svg_keeps_its_camel_case_names_and_its_namespace()
    {
        HtmlDocument document = HtmlDocument.Parse("<!DOCTYPE html><p>Logo: <svg viewbox='0 0 10 10'><lineargradient id='g'/><rect width=10 height=10 fill='url(#g)'/></svg> done");

        HtmlElement svg = document.Descendants().Single(e => e.Name == "svg");
        Assert.Equal(HtmlNamespace.Svg, svg.Namespace);
        Assert.Equal("0 0 10 10", svg.GetAttribute("viewBox"));
        Assert.Equal(["linearGradient", "rect"], svg.Children.OfType<HtmlElement>().Select(e => e.Name));
        Assert.Equal("Logo:  done", document.Descendants().Single(e => e.Is("p")).TextContent);
    }
}
