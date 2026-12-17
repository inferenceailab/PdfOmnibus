using System.Buffers.Binary;

namespace PdfOmnibus.Fonts.TrueType;

/// <summary>
/// Follows Type 2 charstrings (Adobe Technical Note #5177) far enough to find the subroutines a set of glyphs calls,
/// so a subset can leave the others out. Nothing is drawn: only numbers, hints and calls are tracked.
/// </summary>
/// <remarks>
/// A subroutine's number is the last number on the stack when it is called, plus a bias that depends on how many
/// subroutines there are. Hint masks are as many bytes as there are stem hints so far, so stems are counted too.
/// Charstrings that compute (the arithmetic operators), call deeper than 10, or run longer than a budget, can't be
/// followed this way: then <see cref="Find"/> gives up and every subroutine is kept.
/// </remarks>
internal static class CffCharStrings
{
    private const int MaxDepth = 10; // TN #5177, Appendix B: the subroutine nesting limit
    private const int MaxStack = 513; // the CFF2 limit; CFF's is 48, but some fonts push more
    private const int Budget = 50_000_000; // bytes of charstrings followed, in all

    /// <summary>The subroutines the glyphs call.</summary>
    /// <param name="Global">For each global subroutine, whether it's called.</param>
    /// <param name="Local">For each Font DICT, for each of its local subroutines, whether it's called.</param>
    /// <param name="Seac">Whether a glyph is an accented character made with endchar's seac form, which takes its
    /// base and accent from other glyphs by their standard encoding codes.</param>
    internal sealed record Use(bool[] Global, bool[][] Local, bool Seac);

    /// <summary>The subroutines <paramref name="glyphs"/> call, or null when the charstrings can't be followed.</summary>
    public static Use? Find(CffTable cff, IEnumerable<int> glyphs)
    {
        var state = new State(cff);
        try
        {
            foreach (int glyph in glyphs)
            {
                state.Run(glyph);
            }
        }
        catch (Unfollowable)
        {
            return null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null; // a charstring that runs off its end, or calls a subroutine that doesn't exist
        }
        catch (IndexOutOfRangeException)
        {
            return null;
        }

        return new Use(state.Global, state.Local, state.Seac);
    }

    /// <summary>The bias added to a subroutine number (TN #5177, 4.7): it lets small numbers reach every subroutine.</summary>
    public static int Bias(int count) => count < 1240 ? 107 : count < 33900 ? 1131 : 32768;

    private sealed class Unfollowable : Exception;

    private sealed class State(CffTable cff)
    {
        private readonly List<double> _stack = new(MaxStack);
        private int _stems;
        private int _budget = Budget;

        public bool[] Global { get; } = new bool[cff.GlobalSubrs.Count];

        public bool[][] Local { get; } = [.. cff.FontDicts.Select(fd => new bool[fd.Subrs?.Count ?? 0])];

        public bool Seac { get; private set; }

        public void Run(int glyph)
        {
            _stack.Clear();
            _stems = 0;
            int fontDict = cff.FontDictOfGlyph[glyph];
            Execute(cff.CharStrings.Item(cff.Data, glyph), fontDict, 0);
        }

        // Runs a charstring; true when it ended the glyph (endchar), false when it returned from a subroutine.
        private bool Execute(ReadOnlySpan<byte> program, int fontDict, int depth)
        {
            if (depth > MaxDepth || (_budget -= program.Length) < 0)
            {
                throw new Unfollowable();
            }

            int at = 0;
            while (at < program.Length)
            {
                int b0 = program[at];
                if (b0 >= 32 || b0 == 28)
                {
                    at += Push(program[at..]);
                    continue;
                }

                at++;
                switch (b0)
                {
                    case 1 or 3 or 18 or 23: // hstem, vstem, hstemhm, vstemhm
                        _stems += _stack.Count / 2;
                        _stack.Clear();
                        break;
                    case 19 or 20: // hintmask, cntrmask: numbers before it are vstems; then a bit per stem
                        _stems += _stack.Count / 2;
                        _stack.Clear();
                        at += (_stems + 7) / 8;
                        break;
                    case 10 or 29: // callsubr, callgsubr
                        if (_stack.Count == 0)
                        {
                            throw new Unfollowable();
                        }

                        bool global = b0 == 29;
                        CffIndex subrs = global ? cff.GlobalSubrs : cff.FontDicts[fontDict].Subrs ?? throw new Unfollowable();
                        int number = (int)_stack[^1] + Bias(subrs.Count);
                        _stack.RemoveAt(_stack.Count - 1);
                        if ((uint)number >= (uint)subrs.Count)
                        {
                            throw new Unfollowable();
                        }

                        (global ? Global : Local[fontDict])[number] = true;
                        if (Execute(subrs.Item(cff.Data, number), fontDict, depth + 1))
                        {
                            return true;
                        }

                        break;
                    case 11: // return
                        return false;
                    case 14: // endchar; with 4 numbers (and maybe a width) it's seac
                        Seac |= _stack.Count >= 4;
                        return true;
                    case 12:
                        int b1 = program[at++];
                        if (b1 is not (34 or 35 or 36 or 37)) // anything but the flex operators computes or is reserved
                        {
                            throw new Unfollowable();
                        }

                        _stack.Clear();
                        break;
                    case 4 or 5 or 6 or 7 or 8 or 21 or 22 or 24 or 25 or 26 or 27 or 30 or 31: // moves, lines and curves
                        _stack.Clear();
                        break;
                    default: // reserved
                        throw new Unfollowable();
                }
            }

            return false; // a subroutine may end without return (TN #5177 allows endchar or return; some fonts end with neither)
        }

        // A number (TN #5177, Table 1); its length in bytes.
        private int Push(ReadOnlySpan<byte> data)
        {
            if (_stack.Count >= MaxStack)
            {
                throw new Unfollowable();
            }

            (double value, int length) = data[0] switch
            {
                28 => (BinaryPrimitives.ReadInt16BigEndian(data[1..]), 3),
                <= 246 => (data[0] - 139, 1),
                <= 250 => (((data[0] - 247) * 256) + data[1] + 108, 2),
                <= 254 => ((-(data[0] - 251) * 256) - data[1] - 108, 2),
                _ => (BinaryPrimitives.ReadInt32BigEndian(data[1..]) / 65536.0, 5), // 255: 16.16 fixed point
            };
            _stack.Add(value);
            return length;
        }
    }
}
