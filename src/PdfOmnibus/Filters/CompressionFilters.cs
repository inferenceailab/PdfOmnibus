using System.IO.Compression;

namespace PdfOmnibus.Filters;

/// <summary>The compression filters: Flate (zlib), LZW and RunLength (ISO 32000-1, 7.4.4, 7.4.5).</summary>
internal static class CompressionFilters
{
    /// <summary>
    /// FlateDecode: the zlib format (RFC 1950) around deflate data (RFC 1951). Damaged streams are common,
    /// so the decoder keeps what it decoded before an error, and reads raw deflate data without the zlib
    /// header too, as viewers do.
    /// </summary>
    /// <remarks>
    /// Outside redaction the zlib wrapper's Adler-32 checksum isn't checked: writers that get it wrong are
    /// common, and a reader that checks it loses the data it guards (.NET's ZLibStream throws before handing over
    /// the last bytes it inflated). The deflate data after the two-byte header is inflated as it is.
    /// </remarks>
    /// <exception cref="FormatException">The data cannot be inflated, or a required integrity check failed.</exception>
    public static byte[] DecodeFlate(byte[] data, bool requireComplete = false)
    {
        if (data.Length == 0)
        {
            return []; // some writers emit no bytes at all for an empty stream
        }

        // Two bytes can pass the zlib header check by chance; if they lead nowhere, try the whole data as deflate.
        bool zlibHeader = data.Length >= 2 && (data[0] & 0x0F) == 8 && ((data[0] << 8) | data[1]) % 31 == 0;
        if (requireComplete && !zlibHeader)
        {
            throw new FormatException("Cannot redact a Flate stream without a valid zlib header.");
        }

        return (zlibHeader ? Inflate(data[2..], requireComplete) : null)
            ?? Inflate(data, requireComplete)
            ?? throw new FormatException("The Flate data is damaged from its start.");
    }

    // The inflated data, or null when it fails before giving a single byte. A truncated or corrupt end keeps
    // what came before, as viewers show what they can.
    private static byte[]? Inflate(byte[] data, bool requireComplete)
    {
        using var input = new MemoryStream(data, writable: false);
        using var decompressor = new DeflateStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[16384];
        try
        {
            int read;
            while ((read = decompressor.Read(buffer)) > 0)
            {
                output.Write(buffer, 0, read);
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException) // zlib's own errors are IOExceptions
        {
            if (requireComplete)
            {
                throw new FormatException("Cannot redact a damaged Flate stream.", e);
            }

            if (output.Length == 0)
            {
                return null;
            }
        }

        if (requireComplete)
        {
            // DeflateStream can return a partial result at EOF. Check the zlib trailer (RFC 1950, 2.2).
            uint a = 1, b = 0;
            foreach (byte value in output.GetBuffer().AsSpan(0, (int)output.Length))
            {
                a = (a + value) % 65521;
                b = (b + a) % 65521;
            }

            // Many writers count the end-of-line before "endstream" in /Length, so white space may follow the trailer.
            int end = data.Length;
            while (end < 4 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(end - 4)) != ((b << 16) | a))
            {
                if (end <= 4 || !Parsing.PdfLexer.IsWhitespace(data[end - 1]))
                {
                    throw new FormatException("Cannot redact a Flate stream with an invalid checksum.");
                }

                end--;
            }
        }

        return output.ToArray();
    }

    /// <summary>
    /// LZWDecode: variable-length codes of 9 to 12 bits. Codes 0 to 255 are bytes, 256 clears the table,
    /// 257 ends the data, and each later code stands for an earlier string plus one byte. With
    /// EarlyChange 1 (the default) the code length grows one code early, as in TIFF.
    /// </summary>
    public static byte[] DecodeLzw(ReadOnlySpan<byte> data, int earlyChange, bool requireComplete = false)
    {
        var output = new List<byte>(data.Length * 3);
        var table = new List<byte[]>(4096);
        void Reset()
        {
            table.Clear();
            for (int i = 0; i < 256; i++)
            {
                table.Add([(byte)i]);
            }

            table.Add([]); // 256: clear
            table.Add([]); // 257: end of data
        }

        Reset();
        int codeLength = 9;
        byte[]? previous = null;
        int bitBuffer = 0, bits = 0, position = 0;
        while (true)
        {
            while (bits < codeLength && position < data.Length)
            {
                bitBuffer = (bitBuffer << 8) | data[position++];
                bits += 8;
            }

            if (bits < codeLength)
            {
                if (requireComplete)
                {
                    throw new FormatException("Cannot redact an LZW stream without an end code.");
                }

                break; // the data ended without code 257
            }

            int code = (bitBuffer >> (bits - codeLength)) & ((1 << codeLength) - 1);
            bits -= codeLength;
            bitBuffer &= (1 << bits) - 1;

            if (code == 256)
            {
                Reset();
                codeLength = 9;
                previous = null;
                continue;
            }

            if (code == 257)
            {
                break;
            }

            byte[] entry;
            if (code < table.Count)
            {
                entry = table[code];
            }
            else if (code == table.Count && previous is not null)
            {
                entry = [.. previous, previous[0]]; // the string being defined: previous plus its own first byte
            }
            else
            {
                throw new FormatException($"LZWDecode code {code} is not in the table yet.");
            }

            output.AddRange(entry);
            if (previous is not null && table.Count < 4096)
            {
                table.Add([.. previous, entry[0]]);
                if (table.Count + earlyChange >= 1 << codeLength && codeLength < 12)
                {
                    codeLength++;
                }
            }

            previous = entry;
        }

        return [.. output];
    }

    /// <summary>
    /// RunLengthDecode: a length byte n then data. n from 0 to 127 copies the next n + 1 bytes; n from
    /// 129 to 255 repeats the next byte 257 - n times; 128 ends the data.
    /// </summary>
    public static byte[] DecodeRunLength(ReadOnlySpan<byte> data, bool requireComplete = false)
    {
        var output = new List<byte>(data.Length * 2);
        int i = 0;
        while (i < data.Length)
        {
            int length = data[i++];
            if (length == 128)
            {
                return [.. output];
            }

            if (length < 128)
            {
                int count = Math.Min(length + 1, data.Length - i);
                output.AddRange(data.Slice(i, count));
                i += count;
            }
            else if (i < data.Length)
            {
                byte repeated = data[i++];
                for (int n = 0; n < 257 - length; n++)
                {
                    output.Add(repeated);
                }
            }
        }

        return requireComplete ? throw new FormatException("Cannot redact a RunLength stream without an end code.") : [.. output];
    }
}
