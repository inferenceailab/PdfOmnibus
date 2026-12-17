using System.Globalization;
using System.IO.Compression;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// The Unicode Bidirectional Algorithm (UAX #9) against Unicode's two conformance tests, in
/// Fixtures/unicode (gzipped, Unicode license): BidiTest.txt, sequences of Bidi_Class values in all
/// paragraph directions, and BidiCharacterTest.txt, real text including bracket pairs.
/// </summary>
public class BidiConformanceTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "unicode");

    private static IEnumerable<(int Number, string Line)> Lines(string file)
    {
        using var reader = new StreamReader(new GZipStream(File.OpenRead(Path.Combine(Folder, file)), CompressionMode.Decompress));
        string? line;
        for (int number = 1; (line = reader.ReadLine()) is not null; number++)
        {
            yield return (number, line);
        }
    }

    // Levels after L1 as the tests write them ("x" for characters X9 removes), and the visual order without those.
    private static (string Levels, string Order) Run(BidiClass[] classes, int[]? codePoints, int paragraphLevel, out int baseLevel)
    {
        byte[] levels = BidiResolver.Resolve(classes, codePoints, paragraphLevel, out baseLevel);
        byte[] line = BidiResolver.LineLevels(classes, levels, baseLevel, 0, classes.Length);
        string shown = string.Join(" ", levels.Select((level, i) => level == BidiResolver.Removed ? "x" : line[i].ToString(CultureInfo.InvariantCulture)));
        string order = string.Join(" ", BidiResolver.VisualOrder(line).Where(i => levels[i] != BidiResolver.Removed));
        return (shown, order);
    }

    private static string Normalize(string text) => string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public void Unicode_bidi_test_passes()
    {
        string expectedLevels = "", expectedOrder = "";
        var failures = new List<string>();
        int count = 0;
        bool versionChecked = false;
        foreach (var (number, line) in Lines("BidiTest.txt.gz"))
        {
            if (!versionChecked)
            {
                Assert.Equal($"# BidiTest-{BidiData.UnicodeVersion}.txt", line); // test and data are the same version
                versionChecked = true;
            }

            if (line.StartsWith("@Levels:", StringComparison.Ordinal))
            {
                expectedLevels = Normalize(line["@Levels:".Length..]);
            }
            else if (line.StartsWith("@Reorder:", StringComparison.Ordinal))
            {
                expectedOrder = Normalize(line["@Reorder:".Length..]);
            }
            else if (line.Length > 0 && line[0] != '#' && line.Contains(';', StringComparison.Ordinal))
            {
                // "L LRE R; 7": the classes, then a bit set of paragraph directions: 1 auto, 2 left-to-right, 4 right-to-left
                string[] parts = line.Split(';');
                BidiClass[] classes = [.. parts[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<BidiClass>)];
                int directions = int.Parse(parts[1].Trim(), CultureInfo.InvariantCulture);
                foreach (var (bit, level) in new[] { (1, -1), (2, 0), (4, 1) })
                {
                    if ((directions & bit) == 0)
                    {
                        continue;
                    }

                    count++;
                    var (levels, order) = Run(classes, null, level, out _);
                    if (levels != expectedLevels || order != expectedOrder)
                    {
                        failures.Add($"line {number} ({parts[0].Trim()}, paragraph {level}): levels [{levels}] order [{order}], "
                            + $"expected [{expectedLevels}] [{expectedOrder}]");
                    }
                }
            }
        }

        Assert.True(count > 400_000, $"only {count} cases");
        Assert.True(failures.Count == 0, $"{failures.Count} of {count} cases fail:\n{string.Join("\n", failures.Take(15))}");
    }

    [Fact]
    public void Unicode_bidi_character_test_passes()
    {
        var failures = new List<string>();
        int count = 0;
        foreach (var (number, line) in Lines("BidiCharacterTest.txt.gz"))
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            // code points; paragraph direction (0, 1, 2 = auto); resolved paragraph level; levels; visual order
            string[] fields = line.Split(';');
            int[] codePoints = [.. fields[0].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(hex => int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture))];
            int direction = int.Parse(fields[1], CultureInfo.InvariantCulture);
            BidiClass[] classes = [.. codePoints.Select(BidiData.GetClass)];

            count++;
            var (levels, order) = Run(classes, codePoints, direction == 2 ? -1 : direction, out int baseLevel);
            if (baseLevel != int.Parse(fields[2], CultureInfo.InvariantCulture) || levels != Normalize(fields[3]) || order != Normalize(fields[4]))
            {
                failures.Add($"line {number}: paragraph {baseLevel} levels [{levels}] order [{order}]; expected {fields[2]} [{fields[3]}] [{fields[4]}]");
            }
        }

        Assert.True(count > 90_000, $"only {count} cases");
        Assert.True(failures.Count == 0, $"{failures.Count} of {count} cases fail:\n{string.Join("\n", failures.Take(15))}");
    }
}
