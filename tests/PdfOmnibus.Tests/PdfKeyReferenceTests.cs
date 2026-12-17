using System.Reflection;
using PdfOmnibus.Reference;

namespace PdfOmnibus.Tests;

/// <summary>
/// The key reference (docs/reference/pdf-keys.md) stays true: every member it names exists, and the page
/// matches the table it's generated from.
/// </summary>
/// <remarks>
/// To regenerate the page after changing the table, run the tests with PDFOMNIBUS_UPDATE_REFERENCE=1:
/// <code>PDFOMNIBUS_UPDATE_REFERENCE=1 dotnet test --filter PdfKeyReferenceTests</code>
/// </remarks>
public class PdfKeyReferenceTests
{
    private static string ReferencePage
    {
        get
        {
            var folder = new DirectoryInfo(AppContext.BaseDirectory);
            while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PdfOmnibus.slnx")))
            {
                folder = folder.Parent;
            }

            return Path.Combine(folder?.FullName ?? throw new InvalidOperationException("The repository root (PdfOmnibus.slnx) is not above the test folder."),
                "docs", "reference", "pdf-keys.md");
        }
    }

    [Fact]
    public void Every_member_the_reference_names_exists()
    {
        var missing = new List<string>();
        foreach (WrapperKeys wrapper in PdfKeyReference.All)
        {
            foreach (PdfKey key in wrapper.Keys.Where(key => key.Handled is not null and not "written by PdfOmnibus"))
            {
                foreach (string member in key.Handled!.Split(", "))
                {
                    if (wrapper.Wrapper.GetMember(member, BindingFlags.Public | BindingFlags.Instance).Length == 0)
                    {
                        missing.Add($"{wrapper.Wrapper.Name}.{member} (for /{key.Name})");
                    }
                }
            }
        }

        Assert.Empty(missing);
    }

    [Fact]
    public void Keys_are_listed_once_with_a_version()
    {
        foreach (WrapperKeys wrapper in PdfKeyReference.All)
        {
            Assert.Equal(wrapper.Keys.Length, wrapper.Keys.Select(key => key.Name).Distinct().Count());
            Assert.All(wrapper.Keys, key => Assert.Matches(@"^1\.[0-7]$", key.Since));
        }
    }

    [Fact]
    public void The_reference_page_is_up_to_date()
    {
        string expected = PdfKeyReference.ToMarkdown();
        if (Environment.GetEnvironmentVariable("PDFOMNIBUS_UPDATE_REFERENCE") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ReferencePage)!);
            File.WriteAllText(ReferencePage, expected);
        }

        Assert.True(File.Exists(ReferencePage), $"{ReferencePage} is missing: run the tests with PDFOMNIBUS_UPDATE_REFERENCE=1.");
        Assert.True(File.ReadAllText(ReferencePage).ReplaceLineEndings("\n") == expected,
            "docs/reference/pdf-keys.md is out of date: run the tests with PDFOMNIBUS_UPDATE_REFERENCE=1 and commit the page.");
    }
}
