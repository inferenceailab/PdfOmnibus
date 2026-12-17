using PdfOmnibus.Objects;

namespace PdfOmnibus.Filters;

/// <summary>
/// Undoes a stream's /Filter chain (ISO 32000-1, 7.4): each filter in order, each with its
/// /DecodeParms. Image formats (DCT, JPX, JBIG2, CCITT fax) stop the chain: their data stays encoded,
/// for an image decoder.
/// </summary>
internal static class StreamFilters
{
    /// <summary>Filters whose data is an image format, left for image decoders.</summary>
    private static readonly HashSet<string> ImageFilters = ["DCTDecode", "JPXDecode", "JBIG2Decode", "CCITTFaxDecode"];

    public static byte[] Decode(PdfStream stream, PdfObjectTable? objects = null, bool forRedaction = false)
    {
        var (filters, parameters) = Chain(stream.Dictionary, objects);
        byte[] data = stream.Data;
        for (int i = 0; i < filters.Count; i++)
        {
            string filter = Full(filters[i]);
            if (ImageFilters.Contains(filter))
            {
                if (forRedaction)
                {
                    throw new NotSupportedException($"A content stream with the image filter {filter} cannot be redacted.");
                }

                break;
            }

            data = Decode(filter, data, parameters[i], forRedaction);
        }

        return data;
    }

    // /Filter is a name or an array of names; /DecodeParms a dictionary or an array with an entry (or null) per filter.
    private static (List<string> Filters, List<PdfDictionary?> Parameters) Chain(PdfDictionary dictionary, PdfObjectTable? objects)
    {
        PdfObject? Resolve(PdfObject? item) => objects is null ? item : objects.Resolve<PdfObject>(item);
        List<string> filters = Resolve(dictionary["Filter"]) switch
        {
            null => [],
            PdfName name => [name.Value],
            PdfArray array => [.. array.Select(item => Resolve(item) is PdfName name ? name.Value : throw new FormatException("A /Filter array holds a non-name."))],
            var other => throw new FormatException($"/Filter is {other.GetType().Name}, not a name or an array."),
        };

        PdfObject? parms = Resolve(dictionary["DecodeParms"] ?? dictionary["DP"]);
        List<PdfDictionary?> parameters = parms switch
        {
            PdfDictionary single => [single],
            PdfArray array => [.. array.Select(item => Resolve(item) as PdfDictionary)],
            _ => [],
        };

        // The predictor's numbers can themselves be indirect. Keep the original dictionaries intact.
        for (int i = 0; objects is not null && i < parameters.Count; i++)
        {
            if (parameters[i] is { } source && source.Any(entry => entry.Value is PdfReference))
            {
                var resolved = new PdfDictionary();
                foreach (var (key, value) in source)
                {
                    resolved[key] = Resolve(value);
                }

                parameters[i] = resolved;
            }
        }

        while (parameters.Count < filters.Count)
        {
            parameters.Add(null);
        }

        return (filters, parameters);
    }

    private static byte[] Decode(string filter, byte[] data, PdfDictionary? parameters, bool forRedaction) => filter switch
    {
        "ASCIIHexDecode" => AsciiFilters.DecodeHex(data, forRedaction),
        "ASCII85Decode" => AsciiFilters.Decode85(data, forRedaction),
        "FlateDecode" => Predict(CompressionFilters.DecodeFlate(data, forRedaction), parameters),
        "LZWDecode" => Predict(CompressionFilters.DecodeLzw(data, Integer(parameters, "EarlyChange", 1), forRedaction), parameters),
        "RunLengthDecode" => CompressionFilters.DecodeRunLength(data, forRedaction),
        "Crypt" when parameters?["Name"] is null or PdfName { Value: "Identity" } => data,
        _ => throw new NotSupportedException($"The {filter} filter is not supported yet."),
    };

    private static byte[] Predict(byte[] data, PdfDictionary? parameters) => parameters is null
        ? data
        : Predictors.Undo(data, Integer(parameters, "Predictor", 1), Integer(parameters, "Colors", 1),
            Integer(parameters, "BitsPerComponent", 8), Integer(parameters, "Columns", 1));

    private static int Integer(PdfDictionary? parameters, string key, int defaultValue) =>
        parameters?[key] is PdfInteger value ? (int)value.Value : defaultValue;

    // Inline images may use abbreviations (8.9.7, Table 94).
    private static string Full(string filter) => filter switch
    {
        "AHx" => "ASCIIHexDecode",
        "A85" => "ASCII85Decode",
        "LZW" => "LZWDecode",
        "Fl" => "FlateDecode",
        "RL" => "RunLengthDecode",
        "CCF" => "CCITTFaxDecode",
        "DCT" => "DCTDecode",
        _ => filter,
    };
}
