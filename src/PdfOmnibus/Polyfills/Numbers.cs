using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace System
{
    /// <summary>What .NET Core added to Math and floating point numbers, for the netstandard2.0 build.</summary>
    internal static class NumberPolyfills
    {
        extension(Math)
        {
            public static int Clamp(int value, int min, int max) => Bounded(min, max) && value < min ? min : value > max ? max : value;

            public static long Clamp(long value, long min, long max) => Bounded(min, max) && value < min ? min : value > max ? max : value;

            public static uint Clamp(uint value, uint min, uint max) => Bounded(min, max) && value < min ? min : value > max ? max : value;

            public static byte Clamp(byte value, byte min, byte max) => Bounded(min, max) && value < min ? min : value > max ? max : value;

            public static float Clamp(float value, float min, float max) => Bounded(min, max) && value < min ? min : value > max ? max : value;

            public static double Clamp(double value, double min, double max) => Bounded(min, max) && value < min ? min : value > max ? max : value;

            public static double Log2(double value) => Math.Log(value, 2);
        }

        extension(double)
        {
            public static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

            public static bool IsNegative(double value) => BitConverter.DoubleToInt64Bits(value) < 0;

            public static bool TryParse(ReadOnlySpan<char> text, NumberStyles style, IFormatProvider? provider, out double result) =>
                double.TryParse(text.ToString(), style, provider, out result);

            public static double Parse(ReadOnlySpan<char> text, NumberStyles style, IFormatProvider? provider) => double.Parse(text.ToString(), style, provider);

            public static double Parse(ReadOnlySpan<char> text, IFormatProvider? provider) => double.Parse(text.ToString(), provider);

            /// <summary>.NET 7's parsing with a provider: as .NET's, numbers with thousands separators and exponents.</summary>
            public static bool TryParse(string? text, IFormatProvider? provider, out double result) =>
                double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, provider, out result);
        }

        extension(float)
        {
            public static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        }

        extension(char)
        {
            public static bool IsAscii(char c) => c <= 0x7F;

            public static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';

            public static bool IsAsciiLetter(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';

            public static bool IsAsciiLetterUpper(char c) => c is >= 'A' and <= 'Z';

            public static bool IsAsciiLetterLower(char c) => c is >= 'a' and <= 'z';

            public static bool IsAsciiLetterOrDigit(char c) => char.IsAsciiLetter(c) || char.IsAsciiDigit(c);

            public static bool IsAsciiHexDigit(char c) => c is >= '0' and <= '9' or >= 'A' and <= 'F' or >= 'a' and <= 'f';
        }

        extension(OperatingSystem)
        {
            public static bool IsWindows() => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

            public static bool IsMacOS() => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);

            public static bool IsLinux() => RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
        }

        // Clamp throws, as .NET's does, when the bounds are the wrong way round.
        private static bool Bounded<T>(T min, T max)
            where T : IComparable<T> =>
            min.CompareTo(max) <= 0 ? true : throw new ArgumentException($"'{min}' cannot be greater than {max}.");
    }

    /// <summary>int's members, in a class of their own: static extension members of int and double would collide.</summary>
    internal static class IntegerPolyfills
    {
        extension(int)
        {
            public static bool TryParse(ReadOnlySpan<char> text, out int result) => int.TryParse(text.ToString(), out result);

            public static bool TryParse(ReadOnlySpan<char> text, NumberStyles style, IFormatProvider? provider, out int result) =>
                int.TryParse(text.ToString(), style, provider, out result);

            /// <summary>.NET 8's parsing of UTF-8 text, in the current culture as there.</summary>
            public static bool TryParse(ReadOnlySpan<byte> utf8Text, out int result) => int.TryParse(Encoding.UTF8.GetString(utf8Text.ToArray()), out result);

            public static int Parse(ReadOnlySpan<char> text, NumberStyles style = NumberStyles.Integer, IFormatProvider? provider = null) =>
                int.Parse(text.ToString(), style, provider);

            public static int PopCount(int value) => Numerics.BitOperations.PopCount((uint)value);

            public static int LeadingZeroCount(int value) => Numerics.BitOperations.LeadingZeroCount((uint)value);

            public static int TrailingZeroCount(int value) => Numerics.BitOperations.TrailingZeroCount((uint)value);
        }
    }

    /// <summary>long's span parsing, in a class of its own for the same reason.</summary>
    internal static class LongPolyfills
    {
        extension(long)
        {
            public static bool TryParse(ReadOnlySpan<char> text, out long result) => long.TryParse(text.ToString(), out result);

            public static bool TryParse(ReadOnlySpan<char> text, NumberStyles style, IFormatProvider? provider, out long result) =>
                long.TryParse(text.ToString(), style, provider, out result);
        }
    }

    /// <summary>.NET Core's <c>MathF</c>, the members PdfOmnibus uses: the double result of Math, exact for a float's value.</summary>
    internal static class MathF
    {
        public static float Round(float value) => (float)Math.Round(value);

        public static float Round(float value, MidpointRounding mode) => (float)Math.Round(value, mode);

        public static float Floor(float value) => (float)Math.Floor(value);

        public static float Ceiling(float value) => (float)Math.Ceiling(value);

        public static float Abs(float value) => Math.Abs(value);

        public static float Sqrt(float value) => (float)Math.Sqrt(value);
    }
}

namespace System.Numerics
{
    /// <summary>.NET Core's <c>BitOperations</c>, the members PdfOmnibus uses.</summary>
    internal static class BitOperations
    {
        public static int PopCount(uint value)
        {
            value -= (value >> 1) & 0x55555555;
            value = (value & 0x33333333) + ((value >> 2) & 0x33333333);
            return (int)((((value + (value >> 4)) & 0x0F0F0F0F) * 0x01010101) >> 24);
        }

        public static int PopCount(ulong value) => PopCount((uint)value) + PopCount((uint)(value >> 32));

        public static int LeadingZeroCount(uint value)
        {
            if (value == 0)
            {
                return 32;
            }

            int count = 0;
            for (uint bit = 0x80000000; (value & bit) == 0; bit >>= 1)
            {
                count++;
            }

            return count;
        }

        public static int LeadingZeroCount(ulong value) => (value >> 32) == 0 ? 32 + LeadingZeroCount((uint)value) : LeadingZeroCount((uint)(value >> 32));

        public static int TrailingZeroCount(uint value)
        {
            if (value == 0)
            {
                return 32;
            }

            int count = 0;
            for (; (value & 1) == 0; value >>= 1)
            {
                count++;
            }

            return count;
        }

        public static int TrailingZeroCount(int value) => TrailingZeroCount((uint)value);

        public static int TrailingZeroCount(ulong value) => (uint)value == 0 ? 32 + TrailingZeroCount((uint)(value >> 32)) : TrailingZeroCount((uint)value);

        public static int Log2(uint value) => 31 - LeadingZeroCount(value | 1);

        public static uint RotateLeft(uint value, int offset) => (value << offset) | (value >> (32 - offset));

        public static uint RotateRight(uint value, int offset) => (value >> offset) | (value << (32 - offset));
    }
}
