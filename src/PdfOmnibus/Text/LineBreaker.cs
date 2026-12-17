using System.Text;
using static PdfOmnibus.Text.LineBreakClass;

namespace PdfOmnibus.Text;

/// <summary>A place where a line may end: the next line starts at <see cref="Index"/> (a UTF-16 index).</summary>
/// <param name="Index">Where the next line starts; the text's length for the break at its end.</param>
/// <param name="IsMandatory">True after a line or paragraph separator, and at the end of the text.</param>
public readonly record struct LineBreak(int Index, bool IsMandatory);

/// <summary>
/// Finds where lines may break, in any script, with the Unicode Line Breaking Algorithm
/// (UAX #14, https://www.unicode.org/reports/tr14/):
/// <code>
/// LineBreaker.FindBreaks("Hello, world!")   // [(7, false), (13, true)]: before "world", and the end
/// LineBreaker.FindBreaks("fox—jumps")       // before and after the em dash, and the end
/// LineBreaker.FindBreaks("日本語")           // between ideographs, which need no spaces
/// </code>
/// </summary>
/// <remarks>
/// <para>Every character has a line breaking class (Unicode's LineBreak.txt): AL for letters, SP for
/// spaces, OP for opening punctuation like "(", ID for ideographs, and about 40 more. The rules LB1 to
/// LB31 then decide, one position at a time and first rule wins, whether a line may break there:
/// "!" must, "÷" may, "×" may not.</para>
/// <para>This is the default algorithm without tailoring, so it passes Unicode's LineBreakTest.txt.
/// Not handled: Thai, Lao, Khmer and Myanmar words, which need a dictionary to find word ends
/// (class SA is treated as letters, so they break only at spaces), and hyphenation.</para>
/// </remarks>
public static class LineBreaker
{
    private enum Decision
    {
        Prohibited, // ×
        Allowed,    // ÷
        Mandatory,  // !
    }

    /// <summary>The Unicode version of the line breaking data, like "18.0.0".</summary>
    public static string UnicodeVersion => LineBreakData.UnicodeVersion;

    /// <summary>
    /// Every position where a line may break, in order. The last one is the end of the text, which is
    /// mandatory. Empty text has none.
    /// </summary>
    public static IReadOnlyList<LineBreak> FindBreaks(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Unit[] units = Units(text);
        var breaks = new List<LineBreak>();
        for (int k = 1; k < units.Length; k++)
        {
            Decision decision = Decide(units, k);
            if (decision != Decision.Prohibited)
            {
                breaks.Add(new LineBreak(units[k].Start, decision == Decision.Mandatory));
            }
        }

        if (text.Length > 0)
        {
            breaks.Add(new LineBreak(text.Length, IsMandatory: true)); // LB3: always break at the end of text
        }

        return breaks;
    }

    /// <summary>
    /// A character with the combining marks that follow it (LB9): the rules after LB9 see one unit
    /// with the class and properties of its first character.
    /// </summary>
    private record struct Unit(LineBreakClass Class, LineBreakFlags Flags, bool DottedCircle, bool EndsWithZwj, int Start)
    {
        public readonly bool Is(LineBreakFlags flag) => (Flags & flag) != 0;
    }

    private static Unit[] Units(string text)
    {
        var units = new List<Unit>(text.Length);
        int index = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            var (cls, flags) = LineBreakData.Get(rune.Value);

            // LB1: resolve classes that depend on things outside this algorithm.
            cls = cls switch
            {
                AI or SG or XX => AL,
                SA => (flags & LineBreakFlags.Mark) != 0 ? CM : AL,
                CJ => NS,
                _ => cls,
            };

            // LB9: X (CM | ZWJ)* is treated as X, unless X is BK, CR, LF, NL, SP or ZW.
            if (cls is CM or ZWJ && units.Count > 0 && units[^1].Class is not (BK or CR or LF or NL or SP or ZW))
            {
                units[^1] = units[^1] with { EndsWithZwj = cls == ZWJ };
            }
            else if (cls is CM or ZWJ)
            {
                // LB10: any other CM or ZWJ is treated as "A": AL with no other properties.
                units.Add(new Unit(AL, LineBreakFlags.None, false, cls == ZWJ, index));
            }
            else
            {
                units.Add(new Unit(cls, flags & ~LineBreakFlags.Mark, rune.Value == 0x25CC, false, index));
            }

            index += rune.Utf16SequenceLength;
        }

        return [.. units];
    }

    // Whether a line may break before units[k]. Each rule's comment is its UAX #14 regular expression.
    private static Decision Decide(Unit[] units, int k)
    {
        Unit a = units[k - 1], b = units[k];
        LineBreakClass? Before(int j) => j >= 0 ? units[j].Class : null; // null: start of text
        LineBreakClass? After(int j) => j < units.Length ? units[j].Class : null; // null: end of text
        bool EastAsian(int j) => j >= 0 && j < units.Length && units[j].Is(LineBreakFlags.EastAsian);
        bool Aksara(Unit u) => u.Class is AK or AS || u.DottedCircle; // (AK | ◌ | AS)

        // The unit before any spaces that end the text before k: for "X SP* ×" rules.
        int beforeSpaces = k - 1;
        while (beforeSpaces >= 0 && units[beforeSpaces].Class == SP)
        {
            beforeSpaces--;
        }

        LineBreakClass? x = Before(beforeSpaces);

        // LB4, LB5: BK !, CR × LF, CR !, LF !, NL !
        if (a.Class == BK || (a.Class == CR && b.Class != LF) || a.Class is LF or NL)
        {
            return Decision.Mandatory;
        }

        if (a.Class == CR)
        {
            return Decision.Prohibited;
        }

        // LB6: × (BK | CR | LF | NL)
        // LB7: × SP, × ZW
        if (b.Class is BK or CR or LF or NL or SP or ZW)
        {
            return Decision.Prohibited;
        }

        // LB8: ZW SP* ÷
        if (x == ZW)
        {
            return Decision.Allowed;
        }

        // LB8a: ZWJ ×
        // LB11: × WJ, WJ ×
        // LB12: GL ×
        // LB12a: [^SP HY HH] × GL
        // LB13: × CL, × CP, × EX, × SY
        // LB14: OP SP* ×
        if (a.EndsWithZwj || a.Class is WJ or GL || b.Class == WJ
            || (b.Class == GL && a.Class is not (SP or HY or HH))
            || b.Class is CL or CP or EX or SY
            || x == OP)
        {
            return Decision.Prohibited;
        }

        // LB15a: (sot | BK | CR | LF | NL | OP | QU | GL | SP | ZW) [\p{Pi}&QU] SP* ×
        if (x == QU && units[beforeSpaces].Is(LineBreakFlags.Pi)
            && Before(beforeSpaces - 1) is null or BK or CR or LF or NL or OP or QU or GL or SP or ZW)
        {
            return Decision.Prohibited;
        }

        // LB15b: × [\p{Pf}&QU] ( SP | GL | WJ | CL | QU | CP | EX | IS | SY | BK | CR | LF | NL | ZW | eot )
        if (b.Class == QU && b.Is(LineBreakFlags.Pf)
            && After(k + 1) is null or SP or GL or WJ or CL or QU or CP or EX or IS or SY or BK or CR or LF or NL or ZW)
        {
            return Decision.Prohibited;
        }

        // LB15c: SP ÷ IS NU
        if (a.Class == SP && b.Class == IS && After(k + 1) == NU)
        {
            return Decision.Allowed;
        }

        // LB15d: × IS
        // LB16: (CL | CP) SP* × NS
        // LB17: B2 SP* × B2
        if (b.Class == IS || (b.Class == NS && x is CL or CP) || (b.Class == B2 && x == B2))
        {
            return Decision.Prohibited;
        }

        // LB18: SP ÷
        if (a.Class == SP)
        {
            return Decision.Allowed;
        }

        // LB19: × [ QU - \p{Pi} ], [ QU - \p{Pf} ] ×
        if ((b.Class == QU && !b.Is(LineBreakFlags.Pi)) || (a.Class == QU && !a.Is(LineBreakFlags.Pf)))
        {
            return Decision.Prohibited;
        }

        // LB19a: [^$EastAsian] × QU, × QU ( [^$EastAsian] | eot ),
        //        QU × [^$EastAsian], ( sot | [^$EastAsian] ) QU ×
        if ((b.Class == QU && (!EastAsian(k - 1) || !EastAsian(k + 1)))
            || (a.Class == QU && (!EastAsian(k) || !EastAsian(k - 2))))
        {
            return Decision.Prohibited;
        }

        // LB20: ÷ CB, CB ÷
        if (a.Class == CB || b.Class == CB)
        {
            return Decision.Allowed;
        }

        // LB20a: ( sot | BK | CR | LF | NL | SP | ZW | CB | GL ) ( HY | HH ) × ( AL | HL )
        // LB21: × BA, × HH, × HY, × NS, BB ×
        // LB21a: HL (HY | HH) × [^HL]
        // LB21b: SY × HL
        // LB22: × IN
        if ((a.Class is HY or HH && b.Class is AL or HL && Before(k - 2) is null or BK or CR or LF or NL or SP or ZW or CB or GL)
            || b.Class is BA or HH or HY or NS || a.Class == BB
            || (a.Class is HY or HH && Before(k - 2) == HL && b.Class != HL)
            || (a.Class == SY && b.Class == HL)
            || b.Class == IN)
        {
            return Decision.Prohibited;
        }

        // LB23: (AL | HL) × NU, NU × (AL | HL)
        // LB23a: PR × (ID | EB | EM), (ID | EB | EM) × PO
        // LB24: (PR | PO) × (AL | HL), (AL | HL) × (PR | PO)
        if ((a.Class is AL or HL && b.Class == NU) || (a.Class == NU && b.Class is AL or HL)
            || (a.Class == PR && b.Class is ID or EB or EM) || (a.Class is ID or EB or EM && b.Class == PO)
            || (a.Class is PR or PO && b.Class is AL or HL) || (a.Class is AL or HL && b.Class is PR or PO))
        {
            return Decision.Prohibited;
        }

        if (Lb25(units, k))
        {
            return Decision.Prohibited;
        }

        // LB26: JL × (JL | JV | H2 | H3), (JV | H2) × (JV | JT), (JT | H3) × JT
        // LB27: (JL | JV | JT | H2 | H3) × PO, PR × (JL | JV | JT | H2 | H3)
        // LB28: (AL | HL) × (AL | HL)
        if ((a.Class == JL && b.Class is JL or JV or H2 or H3)
            || (a.Class is JV or H2 && b.Class is JV or JT)
            || (a.Class is JT or H3 && b.Class == JT)
            || (a.Class is JL or JV or JT or H2 or H3 && b.Class == PO)
            || (a.Class == PR && b.Class is JL or JV or JT or H2 or H3)
            || (a.Class is AL or HL && b.Class is AL or HL))
        {
            return Decision.Prohibited;
        }

        // LB28a: AP × (AK | ◌ | AS), (AK | ◌ | AS) × (VF | VI),
        //        (AK | ◌ | AS) VI × (AK | ◌), (AK | ◌ | AS) × (AK | ◌ | AS) VF
        if ((a.Class == AP && Aksara(b))
            || (Aksara(a) && b.Class is VF or VI)
            || (a.Class == VI && k >= 2 && Aksara(units[k - 2]) && (b.Class == AK || b.DottedCircle))
            || (Aksara(a) && Aksara(b) && After(k + 1) == VF))
        {
            return Decision.Prohibited;
        }

        // LB29: IS × (AL | HL)
        // LB30: (AL | HL | NU) × [OP - $EastAsian], [CP - $EastAsian] × (AL | HL | NU)
        if ((a.Class == IS && b.Class is AL or HL)
            || (a.Class is AL or HL or NU && b.Class == OP && !b.Is(LineBreakFlags.EastAsian))
            || (a.Class == CP && !a.Is(LineBreakFlags.EastAsian) && b.Class is AL or HL or NU))
        {
            return Decision.Prohibited;
        }

        // LB30a: sot (RI RI)* RI × RI, [^RI] (RI RI)* RI × RI: keep flag emoji (pairs of RIs) together.
        if (a.Class == RI && b.Class == RI)
        {
            int count = 0;
            for (int j = k - 1; j >= 0 && units[j].Class == RI; j--)
            {
                count++;
            }

            if (count % 2 == 1)
            {
                return Decision.Prohibited;
            }
        }

        // LB30b: EB × EM, [\p{Extended_Pictographic}&\p{Cn}] × EM
        if (b.Class == EM && (a.Class == EB || a.Is(LineBreakFlags.ExtPictCn)))
        {
            return Decision.Prohibited;
        }

        // LB31: ALL ÷, ÷ ALL
        return Decision.Allowed;
    }

    // LB25: do not break numbers like "$(12.35)", "12,1234", "(12)¢", ".50", "-1/12".
    private static bool Lb25(Unit[] units, int k)
    {
        LineBreakClass a = units[k - 1].Class, b = units[k].Class;
        LineBreakClass? After(int j) => j < units.Length ? units[j].Class : null;

        // NU ( SY | IS )* followed by the unit at j: true when j is preceded that way.
        bool AfterNumber(int j)
        {
            while (j >= 0 && units[j].Class is SY or IS)
            {
                j--;
            }

            return j >= 0 && units[j].Class == NU;
        }

        return
            // NU ( SY | IS )* (CL | CP) × (PO | PR)
            (a is CL or CP && b is PO or PR && AfterNumber(k - 2))
            // NU ( SY | IS )* × (PO | PR)
            || (b is PO or PR && AfterNumber(k - 1))
            // (PO | PR) × OP NU, (PO | PR) × OP IS NU
            || (a is PO or PR && b == OP && (After(k + 1) == NU || (After(k + 1) == IS && After(k + 2) == NU)))
            // (PO | PR) × NU, HY × NU, IS × NU
            || (a is PO or PR or HY or IS && b == NU)
            // NU ( SY | IS )* × NU
            || (b == NU && AfterNumber(k - 1));
    }
}
