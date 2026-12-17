using System.Collections.Concurrent;
using System.Text;
using PdfOmnibus.Security;

namespace PdfOmnibus.Tests;

/// <summary>
/// Damaged files fail cleanly: mutants of the parser fixtures (truncated, with bytes changed, ranges cut
/// out or repeated, digits changed) are opened, read and saved. Each must open or fail with PdfOmnibus's own exceptions,
/// never crash with another, and never hang.
/// </summary>
/// <remarks>
/// The mutants are seeded: a failure names its fixture, mutant number and mutation, and the same run reproduces it.
/// <c>PDFOMNIBUS_MUTANTS</c> sets how many mutants each fixture gets, for a longer run than CI's.
/// </remarks>
public class MalformedInputTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private static readonly string[] Folders = ["damaged", "producers", "xref", "pages", "text", "forms", "encrypted"];
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private static int MutantsPerFile => int.TryParse(Environment.GetEnvironmentVariable("PDFOMNIBUS_MUTANTS"), out int count) ? count : 80;

    // A seed that is the same in every run, unlike string.GetHashCode.
    private static int Seed(string name, int mutant) => name.Aggregate(17, (hash, c) => unchecked((hash * 31) + c)) ^ (mutant * 7919);

    /// <summary>One of five kinds of damage, chosen and placed by the seed.</summary>
    internal static (byte[] Data, string What) Mutate(byte[] original, int seed)
    {
        var random = new Random(seed);
        byte[] data = [.. original];
        int at = random.Next(data.Length);
        switch (random.Next(5))
        {
            case 0:
                return (data[..at], $"truncated at {at}");
            case 1:
                int count = random.Next(1, 9);
                for (int i = 0; i < count; i++)
                {
                    data[random.Next(data.Length)] = (byte)random.Next(256);
                }

                return (data, $"{count} bytes changed");
            case 2:
                int cut = Math.Min(random.Next(1, 257), data.Length - at);
                return ([.. data[..at], .. data[(at + cut)..]], $"{cut} bytes cut at {at}");
            case 3:
                int length = Math.Min(random.Next(1, 257), data.Length - at);
                return ([.. data[..(at + length)], .. data[at..(at + length)], .. data[(at + length)..]], $"{length} bytes at {at} repeated");
            default:
                // A digit changed: offsets, lengths, counts and object numbers are where parsers trust the file.
                int[] digits = [.. Enumerable.Range(0, data.Length).Where(i => data[i] is >= (byte)'0' and <= (byte)'9')];
                if (digits.Length == 0)
                {
                    return (data, "no digit to change");
                }

                int digit = digits[random.Next(digits.Length)];
                data[digit] = (byte)('0' + random.Next(10));
                return (data, $"digit at {digit} changed");
        }
    }

    // What PdfOmnibus may throw for a damaged file: its parse errors (a FormatException), a password it can't use, an
    // encryption it doesn't support.
    private static bool Expected(Exception e) => e is FormatException or PdfPasswordException or NotSupportedException;

    // Opens the data, reads every page's text and saves it; null when that ends cleanly, else what went wrong.
    private static string? Check(byte[] data, string? password)
    {
        var work = Task.Run(() =>
        {
            try
            {
                PdfDocument document = PdfDocument.Open(data, new PdfOpenOptions { Password = password });
                foreach (PdfPage page in document.Pages)
                {
                    _ = page.ExtractText();
                }

                document.Save(new MemoryStream());
                return null;
            }
            catch (Exception e) when (Expected(e))
            {
                return null;
            }
            catch (Exception e)
            {
                return $"{e.GetType().Name}: {e.Message} {e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}";
            }
        });
        return work.Wait(Limit) ? work.Result : $"no end within {Limit.TotalSeconds:0} s";
    }

    public static TheoryData<string> Files() =>
        [.. Folders.SelectMany(folder => Directory.GetFiles(Path.Combine(Fixtures, folder), "*.pdf").Select(file => $"{folder}/{Path.GetFileName(file)}")).Order()];

    [Theory]
    [MemberData(nameof(Files))]
    public void Mutants_of_a_fixture_open_or_fail_with_PdfOmnibuss_exceptions(string file)
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Fixtures, file));
        string? password = file.StartsWith("encrypted/", StringComparison.Ordinal) ? "user" : null;
        var failures = new ConcurrentBag<string>();

        Parallel.For(0, MutantsPerFile, mutant =>
        {
            var (data, what) = Mutate(original, Seed(file, mutant));
            if (Check(data, password) is { } failure)
            {
                failures.Add($"mutant {mutant} ({what}): {failure}");
            }
        });

        Assert.True(failures.IsEmpty, $"{failures.Count} of {MutantsPerFile} mutants of {file} failed:\n" + string.Join("\n", failures.Order().Take(10)));
    }

    // The mutants that found bugs, kept whatever MutantsPerFile is.
    [Theory]
    [InlineData("encrypted/r3-rc4-128.pdf", 734)] // a /Length asking for a key longer than MD5 gives
    [InlineData("encrypted/r3-empty-user-password.pdf", 7302)]
    [InlineData("encrypted/r3-empty-user-password.pdf", 7939)]
    [InlineData("encrypted/r4-aes-128-clear-metadata.pdf", 6157)]
    [InlineData("damaged/no-startxref.pdf", 5989)] // zlib's internal error, an IOException
    public void Mutants_that_found_bugs_now_end_cleanly(string file, int mutant)
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Fixtures, file));
        string? password = file.StartsWith("encrypted/", StringComparison.Ordinal) ? "user" : null;

        Assert.Null(Check(Mutate(original, Seed(file, mutant)).Data, password));
    }

    [Fact]
    public void A_damaged_key_length_is_held_to_what_the_algorithm_gives()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures, "encrypted", "r3-rc4-128.pdf"));
        string text = Encoding.Latin1.GetString(file);
        byte[] damaged = Encoding.Latin1.GetBytes(text.Replace("/Filter /Standard /Length 128", "/Filter /Standard /Length 999", StringComparison.Ordinal));
        Assert.NotEqual(file, damaged);

        PdfDocument document = PdfDocument.Open(damaged, new PdfOpenOptions { Password = "user" });

        Assert.Equal(PdfDocument.Open(file, new PdfOpenOptions { Password = "user" }).Pages[0].ExtractText(), document.Pages[0].ExtractText());
    }

    [Fact]
    public void Mutants_are_the_same_for_the_same_seed()
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Fixtures, "xref", Directory.GetFiles(Path.Combine(Fixtures, "xref"), "*.pdf").Select(Path.GetFileName).Order().First()!));

        Assert.Equal(Mutate(original, 42).Data, Mutate(original, 42).Data);
        Assert.NotEqual(Mutate(original, 42).Data, Mutate(original, 43).Data);
    }
}
