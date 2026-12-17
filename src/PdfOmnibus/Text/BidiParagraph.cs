using System.Text;

namespace PdfOmnibus.Text;

/// <summary>The direction of a paragraph or a run of text.</summary>
public enum TextDirection
{
    /// <summary>From the text: the direction of its first strong letter (UAX #9, P2 and P3), left to right if it has none.</summary>
    Auto,
    /// <summary>Left to right, as Latin and Cyrillic are written.</summary>
    LeftToRight,
    /// <summary>Right to left, as Arabic and Hebrew are written.</summary>
    RightToLeft,
}

/// <summary>A run of text at one embedding level: right to left when the level is odd.</summary>
/// <param name="Start">The run's first UTF-16 index in the paragraph's text.</param>
/// <param name="Length">Its length in UTF-16 code units.</param>
/// <param name="Level">Its embedding level: 0 or even for left to right, odd for right to left.</param>
public readonly record struct BidiRun(int Start, int Length, int Level)
{
    /// <summary>Whether the run goes right to left: its embedding level is odd.</summary>
    public bool IsRightToLeft => (Level & 1) == 1;

    /// <summary>The run's direction.</summary>
    public TextDirection Direction => IsRightToLeft ? TextDirection.RightToLeft : TextDirection.LeftToRight;
}

/// <summary>
/// The Unicode Bidirectional Algorithm (UAX #9) for one paragraph: which parts of mixed left-to-right
/// and right-to-left text run in which direction, and in which order a line's parts are drawn.
/// <code>
/// var paragraph = BidiParagraph.Create("The title is עברית today");
/// paragraph.GetVisualRuns(0, paragraph.Text.Length);
/// // [(0, 13, 0) "The title is ", (13, 5, 1) "עברית" drawn right to left, (18, 6, 0) " today"]
/// </code>
/// </summary>
/// <remarks>
/// Levels are resolved for the whole paragraph; lines are then reordered one at a time, after the text
/// is broken into lines (rules L1 and L2). Embedding and isolate controls (U+202A–U+202E,
/// U+2066–U+2069) are honored; they take no room.
/// </remarks>
public sealed class BidiParagraph
{
    private readonly BidiClass[] _classes; // per UTF-16 index: the code point's class (both halves of a pair)
    private readonly byte[] _levels;       // per UTF-16 index; BidiResolver.Removed for removed controls

    private BidiParagraph(string text, BidiClass[] classes, byte[] levels, int baseLevel)
    {
        Text = text;
        _classes = classes;
        _levels = levels;
        BaseLevel = baseLevel;
    }

    /// <summary>The paragraph's text.</summary>
    public string Text { get; }

    /// <summary>The paragraph's embedding level: 0 for left to right, 1 for right to left.</summary>
    public int BaseLevel { get; }

    /// <summary>Whether the paragraph's base direction is right to left.</summary>
    public bool IsRightToLeft => (BaseLevel & 1) == 1;

    /// <summary>The paragraph's direction, which decides where lines start (<see cref="TextAlignment.Start"/>).</summary>
    public TextDirection Direction => IsRightToLeft ? TextDirection.RightToLeft : TextDirection.LeftToRight;

    /// <summary>
    /// Resolves the embedding levels of <paramref name="text"/>, one paragraph: it should hold no
    /// paragraph separators. <see cref="TextDirection.Auto"/> takes the direction from the first strong letter.
    /// </summary>
    public static BidiParagraph Create(string text, TextDirection direction = TextDirection.Auto)
    {
        ArgumentNullException.ThrowIfNull(text);
        var classes = new List<BidiClass>(text.Length);
        var codePoints = new List<int>(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            classes.Add(BidiData.GetClass(rune.Value));
            codePoints.Add(rune.Value);
        }

        int paragraphLevel = direction switch { TextDirection.LeftToRight => 0, TextDirection.RightToLeft => 1, _ => -1 };
        BidiClass[] perCharacter = [.. classes];
        byte[] levels = BidiResolver.Resolve(perCharacter, [.. codePoints], paragraphLevel, out int baseLevel);

        // Back to UTF-16 indexes: both halves of a surrogate pair share their character's values.
        var unitClasses = new BidiClass[text.Length];
        var unitLevels = new byte[text.Length];
        int index = 0, character = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            for (int unit = 0; unit < rune.Utf16SequenceLength; unit++)
            {
                (unitClasses[index + unit], unitLevels[index + unit]) = (perCharacter[character], levels[character]);
            }

            index += rune.Utf16SequenceLength;
            character++;
        }

        return new BidiParagraph(text, unitClasses, unitLevels, baseLevel);
    }

    /// <summary>
    /// The runs of the line <c>Text[start..end]</c> in the order they are drawn, left to right (L1, L2).
    /// A right-to-left run is itself drawn from its last character to its first.
    /// </summary>
    public IReadOnlyList<BidiRun> GetVisualRuns(int start, int end)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(end, Text.Length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, end);

        byte[] line = BidiResolver.LineLevels(_classes, _levels, BaseLevel, start, end);

        // Runs of one level in logical order, then L2 on the runs: reversing a sequence of runs at a
        // level reverses their order, and a run at an odd level ends up drawn backwards.
        var runs = new List<BidiRun>();
        for (int i = 0; i < line.Length;)
        {
            int j = i;
            while (j < line.Length && line[j] == line[i])
            {
                j++;
            }

            runs.Add(new BidiRun(start + i, j - i, line[i]));
            i = j;
        }

        byte[] runLevels = [.. runs.Select(run => (byte)run.Level)];
        return [.. BidiResolver.VisualOrder(runLevels).Select(i => runs[i])];
    }

    /// <summary>True when the first strong letter of the range is right to left (P2): for shaping a run with no direction given.</summary>
    internal static bool FirstStrongIsRightToLeft(string text, int start, int length)
    {
        int index = start, end = start + length;
        while (index < end)
        {
            Rune.DecodeFromUtf16(text.AsSpan(index, end - index), out Rune rune, out int consumed);
            switch (BidiData.GetClass(rune.Value))
            {
                case BidiClass.L:
                    return false;
                case BidiClass.R or BidiClass.AL:
                    return true;
            }

            index += consumed;
        }

        return false;
    }
}
