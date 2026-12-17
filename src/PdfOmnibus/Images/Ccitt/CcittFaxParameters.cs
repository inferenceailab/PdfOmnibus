using PdfOmnibus.Objects;

namespace PdfOmnibus.Images.Ccitt;

/// <summary>The CCITTFaxDecode filter's parameters (ISO 32000-1, 7.4.6, Table 11), with their defaults.</summary>
internal sealed record CcittFaxParameters
{
    /// <summary>The coding: negative for two-dimensional rows only (T.6, Group 4), 0 for one-dimensional rows only
    /// (T.4 Modified Huffman), positive for T.4 two-dimensional coding, each row's tag bit saying which.</summary>
    public int K { get; init; }

    /// <summary>Whether every row has an EOL before it. EOLs are read whether or not.</summary>
    public bool EndOfLine { get; init; }

    /// <summary>Whether each row starts on a byte, 0 bits filling the one before.</summary>
    public bool EncodedByteAlign { get; init; }

    /// <summary>Pixels a row.</summary>
    public int Columns { get; init; } = 1728;

    /// <summary>Rows of the image, when /EndOfBlock is false; 0 when the data says, by its end-of-block code or its end.</summary>
    public int Rows { get; init; }

    /// <summary>Whether the data ends with an end-of-block code (EOFB, or RTC for T.4), which then ends the image
    /// whatever /Rows says. Read whether or not.</summary>
    public bool EndOfBlock { get; init; } = true;

    /// <summary>Whether 1 bits are black in the decoded samples; by default they're white.</summary>
    public bool BlackIs1 { get; init; }

    /// <summary>How many damaged rows to put up with before failing, when rows have EOLs and K isn't negative.</summary>
    public int DamagedRowsBeforeError { get; init; }

    /// <summary>The parameters a /DecodeParms dictionary gives; the defaults for what it leaves out.</summary>
    public static CcittFaxParameters From(PdfDictionary? parameters, PdfObjectTable objects)
    {
        int Integer(string key, int defaultValue) =>
            objects.Resolve<PdfNumber>(parameters?[key]) is { } number ? (int)Math.Clamp(number.ToDouble(), int.MinValue, int.MaxValue) : defaultValue;
        bool Boolean(string key, bool defaultValue) => objects.Resolve<PdfBoolean>(parameters?[key])?.Value ?? defaultValue;

        return new CcittFaxParameters
        {
            K = Integer("K", 0),
            EndOfLine = Boolean("EndOfLine", false),
            EncodedByteAlign = Boolean("EncodedByteAlign", false),
            Columns = Integer("Columns", 1728),
            Rows = Integer("Rows", 0),
            EndOfBlock = Boolean("EndOfBlock", true),
            BlackIs1 = Boolean("BlackIs1", false),
            DamagedRowsBeforeError = Integer("DamagedRowsBeforeError", 0),
        };
    }
}
