using static PdfOmnibus.Text.BidiClass;

namespace PdfOmnibus.Text;

/// <summary>
/// The Unicode Bidirectional Algorithm (UAX #9, https://www.unicode.org/reports/tr9/) on one paragraph,
/// one entry per character (code point). Rule names in the comments are the spec's.
/// </summary>
/// <remarks>
/// <para>Resolving gives every character an embedding level: even for left-to-right, odd for
/// right-to-left, higher for text nested in the other direction. In "he said שלום 123" with a
/// left-to-right paragraph, the English is level 0, the Hebrew 1 and the number 2.</para>
/// <para>Then, line by line, <see cref="LineLevels"/> (L1) puts trailing spaces back at the
/// paragraph level, and <see cref="VisualOrder"/> (L2) reverses every run at level 1 or more, then
/// every run at 2 or more, and so on: the order the characters are drawn in, left to right.</para>
/// </remarks>
internal static class BidiResolver
{
    public const int MaxDepth = 125;

    /// <summary>Level of characters removed by X9 (embedding controls, BN): they get none.</summary>
    public const byte Removed = 255;

    /// <summary>
    /// Embedding levels for a paragraph (P2–I2). <paramref name="paragraphLevel"/> is 0, 1, or -1 to
    /// find it from the first strong character (P2, P3). Without code points no character is a bracket.
    /// </summary>
    public static byte[] Resolve(BidiClass[] classes, int[]? codePoints, int paragraphLevel, out int baseLevel)
    {
        int n = classes.Length;
        var types = (BidiClass[])classes.Clone();
        var (matchingPdi, matchingInitiator) = MatchIsolates(classes);
        baseLevel = paragraphLevel >= 0 ? paragraphLevel : Math.Max(0, FirstStrong(classes, matchingPdi, 0, n));

        byte[] levels = ExplicitLevels(classes, types, matchingPdi, baseLevel);
        bool[] removed = [.. classes.Select(type => type is RLE or LRE or RLO or LRO or PDF or BN)]; // X9

        // sos and eos come from the explicit levels, before any sequence's implicit levels change them (X10).
        byte[] explicitLevels = (byte[])levels.Clone();
        foreach (int[] sequence in IsolatingRunSequences(classes, explicitLevels, removed, matchingPdi, matchingInitiator))
        {
            ResolveSequence(sequence, classes, types, explicitLevels, levels, removed, codePoints, baseLevel);
        }

        for (int i = 0; i < n; i++)
        {
            if (removed[i])
            {
                levels[i] = Removed;
            }
        }

        return levels;
    }

    /// <summary>
    /// L1 for the line of characters <c>[start, end)</c>: segment and paragraph separators, and whitespace
    /// and isolate controls before them or at the line's end, go back to the paragraph level.
    /// Removed characters take the level of the character before them, so they stay with it.
    /// </summary>
    public static byte[] LineLevels(BidiClass[] classes, byte[] levels, int baseLevel, int start, int end)
    {
        var line = new byte[end - start];
        byte previous = (byte)baseLevel;
        for (int i = start; i < end; i++)
        {
            line[i - start] = levels[i] == Removed ? previous : levels[i];
            previous = line[i - start];
        }

        bool trailing = true; // in whitespace that ends the line or comes before a separator
        for (int i = end - 1; i >= start; i--)
        {
            BidiClass type = classes[i];
            if (type is S or B)
            {
                line[i - start] = (byte)baseLevel;
                trailing = true;
            }
            else if (trailing && (type is WS or LRI or RLI or FSI or PDI || levels[i] == Removed))
            {
                line[i - start] = (byte)baseLevel;
            }
            else
            {
                trailing = false;
            }
        }

        return line;
    }

    /// <summary>
    /// L2: the line's character indexes (0-based in the line) in drawing order, left to right: from the
    /// highest level down to the lowest odd one, reverse every run at that level or higher.
    /// </summary>
    public static int[] VisualOrder(byte[] lineLevels)
    {
        int[] order = [.. Enumerable.Range(0, lineLevels.Length)];
        if (lineLevels.Length == 0)
        {
            return order;
        }

        int highest = lineLevels.Max(), lowestOdd = lineLevels.Min() | 1;
        for (int level = highest; level >= lowestOdd; level--)
        {
            for (int i = 0; i < order.Length; i++)
            {
                if (lineLevels[order[i]] < level)
                {
                    continue;
                }

                int j = i;
                while (j + 1 < order.Length && lineLevels[order[j + 1]] >= level)
                {
                    j++;
                }

                Array.Reverse(order, i, j - i + 1);
                i = j;
            }
        }

        return order;
    }

    // BD9: each isolate initiator's matching PDI, and each PDI's initiator; -1 for none.
    private static (int[] MatchingPdi, int[] MatchingInitiator) MatchIsolates(BidiClass[] classes)
    {
        int[] pdi = [.. Enumerable.Repeat(-1, classes.Length)];
        int[] initiator = [.. Enumerable.Repeat(-1, classes.Length)];
        var open = new Stack<int>();
        for (int i = 0; i < classes.Length; i++)
        {
            switch (classes[i])
            {
                case LRI or RLI or FSI:
                    open.Push(i);
                    break;
                case PDI when open.Count > 0:
                    int start = open.Pop();
                    (pdi[start], initiator[i]) = (i, start);
                    break;
                case B:
                    open.Clear();
                    break;
            }
        }

        return (pdi, initiator);
    }

    // P2, P3: 0 or 1 from the first L, R or AL in [start, end), skipping isolates; -1 if there is none.
    private static int FirstStrong(BidiClass[] classes, int[] matchingPdi, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            switch (classes[i])
            {
                case L:
                    return 0;
                case R or AL:
                    return 1;
                case LRI or RLI or FSI:
                    if (matchingPdi[i] < 0)
                    {
                        return -1;
                    }

                    i = matchingPdi[i];
                    break;
                case B:
                    return -1;
            }
        }

        return -1;
    }

    // X1–X8: explicit embedding levels; directional overrides change types.
    private static byte[] ExplicitLevels(BidiClass[] classes, BidiClass[] types, int[] matchingPdi, int baseLevel)
    {
        var levels = new byte[classes.Length];
        var stack = new (int Level, BidiClass? Override, bool Isolate)[MaxDepth + 2];
        int depth = 0;
        stack[depth++] = (baseLevel, null, false);
        int overflowIsolates = 0, overflowEmbeddings = 0, validIsolates = 0;

        for (int i = 0; i < classes.Length; i++)
        {
            var top = stack[depth - 1];
            BidiClass type = classes[i];
            switch (type)
            {
                case RLE or LRE or RLO or LRO: // X2–X5
                    {
                        int level = type is RLE or RLO ? (top.Level + 1) | 1 : (top.Level + 2) & ~1;
                        if (level <= MaxDepth && overflowIsolates == 0 && overflowEmbeddings == 0)
                        {
                            stack[depth++] = (level, type switch { RLO => R, LRO => L, _ => null }, false);
                        }
                        else if (overflowIsolates == 0)
                        {
                            overflowEmbeddings++;
                        }

                        levels[i] = (byte)top.Level;
                        break;
                    }

                case RLI or LRI or FSI: // X5a–X5c
                    {
                        levels[i] = (byte)top.Level;
                        if (top.Override is { } forced)
                        {
                            types[i] = forced;
                        }

                        bool rightToLeft = type == RLI
                            || (type == FSI && FirstStrong(classes, matchingPdi, i + 1, matchingPdi[i] >= 0 ? matchingPdi[i] : classes.Length) == 1);
                        int level = rightToLeft ? (top.Level + 1) | 1 : (top.Level + 2) & ~1;
                        if (level <= MaxDepth && overflowIsolates == 0 && overflowEmbeddings == 0)
                        {
                            validIsolates++;
                            stack[depth++] = (level, null, true);
                        }
                        else
                        {
                            overflowIsolates++;
                        }

                        break;
                    }

                case PDI: // X6a
                    if (overflowIsolates > 0)
                    {
                        overflowIsolates--;
                    }
                    else if (validIsolates > 0)
                    {
                        overflowEmbeddings = 0;
                        while (!stack[depth - 1].Isolate)
                        {
                            depth--;
                        }

                        depth--;
                        validIsolates--;
                    }

                    top = stack[depth - 1];
                    levels[i] = (byte)top.Level;
                    if (top.Override is { } pdiForced)
                    {
                        types[i] = pdiForced;
                    }

                    break;

                case PDF: // X7
                    if (overflowIsolates > 0)
                    {
                    }
                    else if (overflowEmbeddings > 0)
                    {
                        overflowEmbeddings--;
                    }
                    else if (!top.Isolate && depth >= 2)
                    {
                        depth--;
                    }

                    levels[i] = (byte)top.Level;
                    break;

                case B: // X8
                    levels[i] = (byte)baseLevel;
                    break;

                case BN:
                    levels[i] = (byte)top.Level;
                    break;

                default: // X6
                    levels[i] = (byte)top.Level;
                    if (top.Override is { } characterForced)
                    {
                        types[i] = characterForced;
                    }

                    break;
            }
        }

        return levels;
    }

    // BD13, X10: level runs of the characters X9 keeps, chained through matching isolate initiators and PDIs.
    private static List<int[]> IsolatingRunSequences(BidiClass[] classes, byte[] levels, bool[] removed, int[] matchingPdi, int[] matchingInitiator)
    {
        var runs = new List<List<int>>();
        var runOf = new int[classes.Length];
        for (int i = 0; i < classes.Length; i++)
        {
            if (removed[i])
            {
                continue;
            }

            if (runs.Count == 0 || levels[runs[^1][^1]] != levels[i])
            {
                runs.Add([]);
            }

            runs[^1].Add(i);
            runOf[i] = runs.Count - 1;
        }

        var sequences = new List<int[]>();
        foreach (List<int> run in runs)
        {
            int first = run[0];
            if (classes[first] == PDI && matchingInitiator[first] >= 0)
            {
                continue; // continues the sequence of its isolate initiator
            }

            var sequence = new List<int>(run);
            int last = sequence[^1];
            while (classes[last] is LRI or RLI or FSI && matchingPdi[last] >= 0 && !removed[matchingPdi[last]])
            {
                sequence.AddRange(runs[runOf[matchingPdi[last]]]);
                last = sequence[^1];
            }

            sequences.Add([.. sequence]);
        }

        return sequences;
    }

    // W1–W7, N0–N2, I1–I2 on one isolating run sequence.
    private static void ResolveSequence(int[] sequence, BidiClass[] classes, BidiClass[] types, byte[] explicitLevels, byte[] levels,
        bool[] removed, int[]? codePoints, int baseLevel)
    {
        int m = sequence.Length;
        int first = sequence[0], last = sequence[^1];
        int level = explicitLevels[first];

        // X10: sos and eos from the higher level on each side of the sequence.
        int before = first - 1;
        while (before >= 0 && removed[before])
        {
            before--;
        }

        int after = last + 1;
        while (after < classes.Length && removed[after])
        {
            after++;
        }

        int beforeLevel = before >= 0 ? explicitLevels[before] : baseLevel;
        int afterLevel = after < classes.Length && classes[last] is not (LRI or RLI or FSI) ? explicitLevels[after] : baseLevel;
        BidiClass sos = (Math.Max(level, beforeLevel) & 1) == 1 ? R : L;
        BidiClass eos = (Math.Max(level, afterLevel) & 1) == 1 ? R : L;

        var t = new BidiClass[m];
        for (int k = 0; k < m; k++)
        {
            t[k] = types[sequence[k]];
        }

        bool[] marks = [.. t.Select(type => type == NSM)]; // before W1, for N0

        // W1: a nonspacing mark takes the type of the character before it (ON after an isolate control).
        for (int k = 0; k < m; k++)
        {
            if (t[k] == NSM)
            {
                t[k] = k == 0 ? sos : t[k - 1] is LRI or RLI or FSI or PDI ? ON : t[k - 1];
            }
        }

        // W2: a European number after an Arabic letter is an Arabic number.
        BidiClass strong = sos;
        for (int k = 0; k < m; k++)
        {
            if (t[k] is L or R or AL)
            {
                strong = t[k];
            }
            else if (t[k] == EN && strong == AL)
            {
                t[k] = AN;
            }
        }

        // W3: Arabic letters are right-to-left.
        for (int k = 0; k < m; k++)
        {
            if (t[k] == AL)
            {
                t[k] = R;
            }
        }

        // W4: one separator between two numbers of the same kind joins them.
        for (int k = 1; k < m - 1; k++)
        {
            if (t[k] == ES && t[k - 1] == EN && t[k + 1] == EN)
            {
                t[k] = EN;
            }
            else if (t[k] == CS && t[k - 1] is EN or AN && t[k + 1] == t[k - 1])
            {
                t[k] = t[k - 1];
            }
        }

        // W5: terminators next to a European number belong to it.
        for (int k = 0; k < m; k++)
        {
            if (t[k] != ET)
            {
                continue;
            }

            int end = k;
            while (end < m && t[end] == ET)
            {
                end++;
            }

            if ((k > 0 && t[k - 1] == EN) || (end < m && t[end] == EN))
            {
                for (int j = k; j < end; j++)
                {
                    t[j] = EN;
                }
            }

            k = end - 1;
        }

        // W6: other separators and terminators are neutral.
        for (int k = 0; k < m; k++)
        {
            if (t[k] is ES or ET or CS)
            {
                t[k] = ON;
            }
        }

        // W7: a European number after left-to-right text is left-to-right.
        strong = sos;
        for (int k = 0; k < m; k++)
        {
            if (t[k] is L or R)
            {
                strong = t[k];
            }
            else if (t[k] == EN && strong == L)
            {
                t[k] = L;
            }
        }

        BidiClass embedding = (level & 1) == 1 ? R : L;
        if (codePoints is not null)
        {
            ResolveBrackets(sequence, t, marks, codePoints, sos, embedding);
        }

        // N1, N2: neutrals between two of the same direction take it; the rest take the embedding direction.
        for (int k = 0; k < m; k++)
        {
            if (!IsNeutral(t[k]))
            {
                continue;
            }

            int end = k;
            while (end < m && IsNeutral(t[end]))
            {
                end++;
            }

            BidiClass leading = k == 0 ? sos : Direction(t[k - 1]);
            BidiClass trailing = end == m ? eos : Direction(t[end]);
            BidiClass resolved = leading == trailing ? leading : embedding;
            for (int j = k; j < end; j++)
            {
                t[j] = resolved;
            }

            k = end - 1;
        }

        // I1, I2: implicit levels.
        for (int k = 0; k < m; k++)
        {
            int index = sequence[k];
            levels[index] = (byte)((level & 1) == 0
                ? t[k] switch { R => level + 1, AN or EN => level + 2, _ => level }
                : t[k] is L or EN or AN ? level + 1 : level);
        }
    }

    // N0: a bracket pair takes the direction of the strong text inside it, or of the context before it.
    private static void ResolveBrackets(int[] sequence, BidiClass[] t, bool[] marks, int[] codePoints, BidiClass sos, BidiClass embedding)
    {
        foreach (var (open, close) in BracketPairs(sequence, t, codePoints))
        {
            bool sameDirection = false, opposite = false;
            for (int k = open + 1; k < close; k++)
            {
                BidiClass direction = StrongDirection(t[k]);
                sameDirection |= direction == embedding;
                opposite |= direction is L or R && direction != embedding;
            }

            BidiClass? resolved = null;
            if (sameDirection)
            {
                resolved = embedding;
            }
            else if (opposite)
            {
                BidiClass context = sos;
                for (int k = open - 1; k >= 0; k--)
                {
                    if (StrongDirection(t[k]) is L or R)
                    {
                        context = StrongDirection(t[k]);
                        break;
                    }
                }

                resolved = context != embedding ? context : embedding;
            }

            if (resolved is not { } pairDirection)
            {
                continue;
            }

            foreach (int bracket in new[] { open, close })
            {
                t[bracket] = pairDirection;
                for (int k = bracket + 1; k < t.Length && marks[k]; k++)
                {
                    t[k] = pairDirection; // marks on a bracket follow it
                }
            }
        }
    }

    // BD16: bracket pairs in the sequence (positions in it), in the order of their opening brackets.
    private static List<(int Open, int Close)> BracketPairs(int[] sequence, BidiClass[] t, int[] codePoints)
    {
        var pairs = new List<(int, int)>();
        var stack = new List<(int Bracket, int Position)>();
        for (int k = 0; k < sequence.Length; k++)
        {
            if (t[k] != ON)
            {
                continue; // BD14, BD15: only characters whose type is still ON
            }

            int codePoint = codePoints[sequence[k]];
            var (pair, type) = BidiData.GetBracket(codePoint);
            if (type == BracketType.Open)
            {
                if (stack.Count == 63)
                {
                    return [];
                }

                stack.Add((Canonical(pair), k));
            }
            else if (type == BracketType.Close)
            {
                for (int s = stack.Count - 1; s >= 0; s--)
                {
                    if (stack[s].Bracket == Canonical(codePoint))
                    {
                        pairs.Add((stack[s].Position, k));
                        stack.RemoveRange(s, stack.Count - s);
                        break;
                    }
                }
            }
        }

        pairs.Sort();
        return pairs;
    }

    // The only canonically equivalent brackets: U+2329, U+232A and U+3008, U+3009.
    private static int Canonical(int codePoint) => codePoint switch { 0x2329 => 0x3008, 0x232A => 0x3009, _ => codePoint };

    private static bool IsNeutral(BidiClass type) => type is B or S or WS or ON or LRI or RLI or FSI or PDI;

    // For N1: numbers count as right-to-left.
    private static BidiClass Direction(BidiClass type) => type is EN or AN ? R : type;

    // For N0: L or R (numbers as R), or ON for anything else.
    private static BidiClass StrongDirection(BidiClass type) => type switch { L => L, R or EN or AN => R, _ => ON };
}
