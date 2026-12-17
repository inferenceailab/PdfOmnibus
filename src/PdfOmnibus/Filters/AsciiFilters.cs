namespace PdfOmnibus.Filters;

/// <summary>
/// The two filters that turn binary data into ASCII text (ISO 32000-1, 7.4.2, 7.4.3), for files that
/// must stay 7-bit clean.
/// </summary>
internal static class AsciiFilters
{
    /// <summary>
    /// ASCIIHexDecode: two hex digits per byte, whitespace ignored, <c>&gt;</c> ends the data. An odd
    /// number of digits gets a final 0, as in hex strings.
    /// </summary>
    public static byte[] DecodeHex(ReadOnlySpan<byte> data, bool requireComplete = false)
    {
        if (requireComplete && !data.Contains((byte)'>'))
        {
            throw new FormatException("Cannot redact an ASCIIHex stream without an end marker.");
        }

        var output = new List<byte>(data.Length / 2);
        int high = -1;
        foreach (byte b in data)
        {
            if (b == '>')
            {
                break;
            }

            if (IsWhitespace(b))
            {
                continue;
            }

            int digit = b switch
            {
                >= (byte)'0' and <= (byte)'9' => b - '0',
                >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
                >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
                _ => throw new FormatException($"'{(char)b}' in ASCIIHexDecode data."),
            };

            if (high < 0)
            {
                high = digit;
            }
            else
            {
                output.Add((byte)((high << 4) | digit));
                high = -1;
            }
        }

        if (high >= 0)
        {
            output.Add((byte)(high << 4));
        }

        return [.. output];
    }

    /// <summary>
    /// ASCII85Decode: five characters <c>!</c> to <c>u</c> (values 0 to 84) make four bytes, as a base-85
    /// number. <c>z</c> stands for four zero bytes, whitespace is ignored and <c>~&gt;</c> ends the data. A
    /// final group of n characters (2 to 4) makes n - 1 bytes.
    /// </summary>
    public static byte[] Decode85(ReadOnlySpan<byte> data, bool requireComplete = false)
    {
        if (data.StartsWith("<~"u8))
        {
            data = data[2..]; // the Adobe-style opening some writers add
        }

        int end = data.IndexOf((byte)'~');
        if (requireComplete && (end < 0 || end + 1 >= data.Length || data[end + 1] != '>'))
        {
            throw new FormatException("Cannot redact an ASCII85 stream without an end marker.");
        }

        var output = new List<byte>(data.Length * 4 / 5);
        Span<byte> group = stackalloc byte[5];
        int count = 0;
        foreach (byte b in data)
        {
            if (b == '~')
            {
                break;
            }

            if (IsWhitespace(b))
            {
                continue;
            }

            if (b == 'z' && count == 0)
            {
                output.AddRange([0, 0, 0, 0]);
                continue;
            }

            if (b is < (byte)'!' or > (byte)'u')
            {
                throw new FormatException($"'{(char)b}' in ASCII85Decode data.");
            }

            group[count++] = (byte)(b - '!');
            if (count == 5)
            {
                AddGroup(output, group, 4);
                count = 0;
            }
        }

        if (count == 1)
        {
            throw new FormatException("ASCII85Decode data ends with a single character; a final group needs at least two.");
        }

        if (count > 1)
        {
            for (int i = count; i < 5; i++)
            {
                group[i] = 84; // pad with 'u', the highest digit, then keep count - 1 bytes
            }

            AddGroup(output, group, count - 1);
        }

        return [.. output];
    }

    private static void AddGroup(List<byte> output, ReadOnlySpan<byte> group, int bytes)
    {
        ulong value = 0;
        foreach (byte digit in group)
        {
            value = (value * 85) + digit;
        }

        if (value > uint.MaxValue)
        {
            throw new FormatException("An ASCII85Decode group is larger than 2^32 - 1.");
        }

        for (int i = 0; i < bytes; i++)
        {
            output.Add((byte)(value >> (24 - (8 * i))));
        }
    }

    private static bool IsWhitespace(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;
}
