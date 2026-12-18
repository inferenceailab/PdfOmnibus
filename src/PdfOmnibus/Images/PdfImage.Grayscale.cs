using System.IO.Compression;
using PdfOmnibus.Content;
using PdfOmnibus.Filters;
using PdfOmnibus.Images.Jpeg;

namespace PdfOmnibus.Images;

/// <summary>Turning an image gray, for output in black and white.</summary>
public sealed partial class PdfImage
{
    /// <summary>
    /// The image in gray, 0.3 red + 0.59 green + 0.11 blue as PDF converts colors (ISO 32000-1, 10.3), or the image
    /// itself when it is gray already. Its size, transparency and <see cref="Resolution"/> stay.
    /// </summary>
    /// <remarks>
    /// <para>Nothing more than the color is lost. A JPEG in YCbCr, as nearly all are, keeps its brightness exactly as it
    /// was compressed, without its two color components; only one coded in RGB or CMYK is compressed anew, as finely as
    /// it was. A palette PNG keeps its data with a gray palette. Others become 8-bit gray samples, compressed without loss.</para>
    /// <para>CMYK becomes 1 − min(1, 0.3 cyan + 0.59 magenta + 0.11 yellow + black).</para>
    /// </remarks>
    /// <example><code>
    /// page.Content.DrawImage(PdfImage.FromPng(logo).ToGrayscale(), 72, 700, 120, 40);
    /// </code></example>
    /// <exception cref="FormatException">The image's data is damaged: some of it is read here for the first time.</exception>
    /// <exception cref="NotSupportedException">The image is too large to decode.</exception>
    public PdfImage ToGrayscale()
    {
        if (ColorSpace == DeviceColorSpace.DeviceGray)
        {
            return this;
        }

        if (_palette is { } palette)
        {
            return new PdfImage(Width, Height, DeviceColorSpace.DeviceGray, _data, _encoding, BitsPerComponent, Gray(palette, 3)) { Resolution = Resolution };
        }

        if (_encoding == Encoding.Jpeg)
        {
            byte[] jpeg = JpegWriter.Write(JpegImage.Read(_data).ToGray(samples => Gray(samples, DeviceColorSpaces.ComponentCount(ColorSpace), _invertedCmyk)));
            return new PdfImage(Width, Height, DeviceColorSpace.DeviceGray, jpeg, Encoding.Jpeg) { Resolution = Resolution };
        }

        // A PNG's rows compress better filtered, as they came; samples as they are given go the way they always do.
        bool predicted = _encoding == Encoding.PngPredicted;
        byte[] gray = Gray(predicted ? Samples() : _data, DeviceColorSpaces.ComponentCount(ColorSpace));
        return new PdfImage(Width, Height, DeviceColorSpace.DeviceGray, predicted ? Deflate(Predictors.Png(gray, 1, 8, Width)) : gray, _encoding, alpha: Alpha) { Resolution = Resolution };
    }

    // An RGB PNG's samples, 8 bits each: its data inflated and its row filters undone; of 16 bits, rounded.
    private byte[] Samples()
    {
        // As much as the image's rows take, each with its filter type before it; nothing that comes after.
        long length = ((long)Width * 3 * BitsPerComponent / 8 + 1) * Height;
        if (length > Array.MaxLength)
        {
            throw new NotSupportedException($"The PNG is too large to decode: {Width} x {Height} pixels.");
        }

        var rows = new byte[length];
        try
        {
            using var zlib = new ZLibStream(new MemoryStream(_data), CompressionMode.Decompress);
            for (int read, at = 0; at < rows.Length && (read = zlib.Read(rows, at, rows.Length - at)) > 0; at += read)
            {
            }
        }
        catch (InvalidDataException e)
        {
            throw new FormatException("The PNG's compressed data is damaged.", e);
        }

        byte[] samples = Predictors.Undo(rows, 15, 3, BitsPerComponent, Width);
        if (BitsPerComponent == 16)
        {
            samples = [.. Enumerable.Range(0, samples.Length / 2).Select(i => (byte)((((samples[2 * i] << 8) | samples[(2 * i) + 1]) * 255 + 32767) / 65535))];
        }

        return samples;
    }

    private static byte[] Deflate(byte[] data)
    {
        using var buffer = new MemoryStream();
        using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return buffer.ToArray();
    }

    // One gray byte for each color of three (RGB) or four (CMYK) bytes; CMYK the other way around when inverted.
    private static byte[] Gray(byte[] colors, int components, bool inverted = false)
    {
        var gray = new byte[colors.Length / components];
        for (int i = 0, at = 0; i < gray.Length; i++, at += components)
        {
            if (components == 3)
            {
                gray[i] = (byte)(((30 * colors[at]) + (59 * colors[at + 1]) + (11 * colors[at + 2]) + 50) / 100);
                continue;
            }

            int c = colors[at], m = colors[at + 1], y = colors[at + 2], k = colors[at + 3];
            if (inverted)
            {
                (c, m, y, k) = (255 - c, 255 - m, 255 - y, 255 - k);
            }

            gray[i] = (byte)(255 - Math.Min(255, (((30 * c) + (59 * m) + (11 * y) + 50) / 100) + k));
        }

        return gray;
    }
}
