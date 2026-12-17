using System.Globalization;
using System.Text;
using PdfOmnibus.Objects;

namespace PdfOmnibus;

/// <summary>How a range of page labels numbers its pages (ISO 32000-1, 12.4.2, Table 159, /S).</summary>
public enum PageNumberStyle
{
    /// <summary>No number: the label is only the prefix.</summary>
    None,

    /// <summary>1, 2, 3 (/D).</summary>
    Decimal,

    /// <summary>I, II, III (/R).</summary>
    UpperRoman,

    /// <summary>i, ii, iii (/r).</summary>
    LowerRoman,

    /// <summary>A to Z, then AA to ZZ, then AAA (/A).</summary>
    UpperLetters,

    /// <summary>a to z, then aa to zz (/a).</summary>
    LowerLetters,
}

/// <summary>
/// Page labels: the page numbers a viewer shows instead of 1, 2, 3, such as i, ii for a preface and
/// then 1, 2 for the body (12.4.2). They live in the catalog's /PageLabels number tree (7.9.7): each
/// entry starts a range at a page index and says how to number it.
/// <code>
/// /PageLabels &lt;&lt; /Nums [0 &lt;&lt; /S /r &gt;&gt; 2 &lt;&lt; /S /D &gt;&gt;] &gt;&gt;     pages: i, ii, 1, 2, 3 ...
/// </code>
/// </summary>
internal static class PageLabels
{
    public static void Set(PdfDictionary catalog, PdfObjectTable objects, int pageIndex, PageNumberStyle style, string? prefix, int start)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfLessThan(start, 1);
        if (!Enum.IsDefined(style))
        {
            throw new ArgumentOutOfRangeException(nameof(style), style, "Unknown page number style.");
        }

        var label = new PdfDictionary { ["Type"] = new PdfName("PageLabel") };
        if (Name(style) is { } name)
        {
            label["S"] = new PdfName(name);
        }

        if (!string.IsNullOrEmpty(prefix))
        {
            label["P"] = PdfString.FromText(prefix);
        }

        if (start != 1)
        {
            label["St"] = new PdfInteger(start);
        }

        // A single leaf: /Nums [key1 value1 key2 value2 ...], keys in ascending order, starting at 0.
        PdfArray nums = EditableLabels(catalog, objects);
        if (nums.Count == 0 && pageIndex > 0)
        {
            nums.Add(new PdfInteger(0)); // the tree must cover page 0; until then pages are numbered 1, 2, 3
            nums.Add(new PdfDictionary { ["Type"] = new PdfName("PageLabel"), ["S"] = new PdfName("D") });
        }

        int index = 0;
        while (index < nums.Count && Key(nums, index) < pageIndex)
        {
            index += 2;
        }

        if (index < nums.Count && Key(nums, index) == pageIndex)
        {
            nums[index + 1] = label;
        }
        else
        {
            nums.Insert(index, new PdfInteger(pageIndex));
            nums.Insert(index + 1, label);
        }
    }

    // Normalize a parsed number tree to the same single leaf PdfOmnibus writes (7.9.7). Keep the root and
    // label objects, including any keys an editor added, and make all indexes direct for subsequent edits.
    private static PdfArray EditableLabels(PdfDictionary catalog, PdfObjectTable objects)
    {
        PdfDictionary tree = objects.Resolve<PdfDictionary>(catalog["PageLabels"]) ?? catalog.GetOrAddDictionary("PageLabels");
        if (tree["Kids"] is null && objects.Resolve<PdfArray>(tree["Nums"]) is { } existing
            && existing.Count % 2 == 0 && Enumerable.Range(0, existing.Count / 2).All(i => existing[2 * i] is PdfInteger))
        {
            return existing;
        }

        var leaf = new PdfArray();
        foreach (var (key, label) in Entries(tree, objects, 0).OrderBy(entry => entry.Key))
        {
            leaf.Add(new PdfInteger(key));
            leaf.Add(label);
        }

        tree.Remove("Kids");
        tree.Remove("Limits");
        tree["Nums"] = leaf;
        return leaf;
    }

    /// <summary>
    /// Keeps the ranges with their pages when a page is removed: ranges after it start one page earlier, and a
    /// range that held only the removed page goes.
    /// </summary>
    public static void RemovePage(PdfDictionary catalog, PdfObjectTable objects, int pageIndex, int remaining)
    {
        if (objects.Resolve<PdfDictionary>(catalog["PageLabels"]) is null)
        {
            return;
        }

        PdfArray nums = EditableLabels(catalog, objects);
        if (remaining == 0)
        {
            catalog.Remove("PageLabels");
            return;
        }

        if (pageIndex == remaining && nums.Count >= 2 && Key(nums, nums.Count - 2) == pageIndex)
        {
            nums.RemoveAt(nums.Count - 1);
            nums.RemoveAt(nums.Count - 1);
        }

        for (int i = 0; i + 1 < nums.Count; i += 2)
        {
            if (objects.Resolve<PdfInteger>(nums[i]) is { } key && key.Value > pageIndex)
            {
                nums[i] = new PdfInteger(key.Value - 1);
            }
        }

        // Two ranges now starting at the same page: the first held only the removed page.
        for (int i = nums.Count - 4; i >= 0; i -= 2)
        {
            if (objects.Resolve<PdfInteger>(nums[i])?.Value == objects.Resolve<PdfInteger>(nums[i + 2])?.Value)
            {
                nums.RemoveAt(i + 1);
                nums.RemoveAt(i);
            }
        }
    }

    /// <summary>The label a viewer shows for a page: the prefix and the number in the range's style.</summary>
    public static string Get(PdfDictionary catalog, PdfObjectTable objects, int pageIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);

        // The range that starts last at or before the page.
        (int Start, PdfDictionary Label)? range = null;
        foreach (var (key, value) in Entries(objects.Resolve<PdfDictionary>(catalog["PageLabels"]), objects, depth: 0))
        {
            if (key <= pageIndex && (range is null || key >= range.Value.Start) && objects.Resolve<PdfDictionary>(value) is { } label)
            {
                range = (key, label);
            }
        }

        if (range is not var (rangeStart, found))
        {
            return (pageIndex + 1).ToString(CultureInfo.InvariantCulture); // no labels: viewers count from 1
        }

        int start = objects.Resolve<PdfInteger>(found["St"]) is { } st ? (int)st.Value : 1;
        string prefix = objects.Resolve<PdfString>(found["P"])?.ToText() ?? "";
        return prefix + (objects.Resolve<PdfName>(found["S"]) is { Value: var s } ? Format(start + pageIndex - rangeStart, s) : "");
    }

    // Every key and value of a number tree (7.9.7): a node holds them in /Nums, or has /Kids that do. Files
    // PdfOmnibus writes have one node; others may split a long list. Any of it may be indirect in an opened file.
    private static IEnumerable<(int Key, PdfObject Value)> Entries(PdfDictionary? node, PdfObjectTable objects, int depth)
    {
        const int MaxDepth = 32; // a /Kids loop in a broken file ends here
        if (node is null || depth > MaxDepth)
        {
            yield break;
        }

        if (objects.Resolve<PdfArray>(node["Nums"]) is { } nums)
        {
            for (int i = 0; i + 1 < nums.Count; i += 2)
            {
                if (objects.Resolve<PdfInteger>(nums[i]) is { Value: >= 0 and <= int.MaxValue } key)
                {
                    yield return ((int)key.Value, nums[i + 1]);
                }
            }
        }

        foreach (PdfObject kid in objects.Resolve<PdfArray>(node["Kids"]) ?? [])
        {
            foreach (var entry in Entries(objects.Resolve<PdfDictionary>(kid), objects, depth + 1))
            {
                yield return entry;
            }
        }
    }

    private static int Key(PdfArray nums, int index) => (int)((PdfInteger)nums[index]).Value;

    private static string? Name(PageNumberStyle style) => style switch
    {
        PageNumberStyle.Decimal => "D",
        PageNumberStyle.UpperRoman => "R",
        PageNumberStyle.LowerRoman => "r",
        PageNumberStyle.UpperLetters => "A",
        PageNumberStyle.LowerLetters => "a",
        _ => null,
    };

    private static string Format(int number, string style) => style switch
    {
        "D" => number.ToString(CultureInfo.InvariantCulture),
        "R" => Roman(number),
        "r" => Roman(number).ToLowerInvariant(),
        "A" => Letters(number),
        "a" => Letters(number).ToLowerInvariant(),
        _ => "",
    };

    private static string Roman(int number)
    {
        (int Value, string Digits)[] numerals =
            [(1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I")];
        var text = new StringBuilder();
        foreach (var (value, digits) in numerals)
        {
            for (; number >= value; number -= value)
            {
                text.Append(digits);
            }
        }

        return text.ToString();
    }

    // 1-26: A-Z, 27-52: AA-ZZ, 53-78: AAA-ZZZ (12.4.2: the letter repeats, it doesn't count like a spreadsheet column).
    private static string Letters(int number) => new((char)('A' + ((number - 1) % 26)), ((number - 1) / 26) + 1);
}
