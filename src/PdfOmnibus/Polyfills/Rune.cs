using System.Buffers;
using System.Collections;
using System.Globalization;
using System.Text;

namespace System.Text
{

    /// <summary>
    /// .NET's <c>System.Text.Rune</c> for the netstandard2.0 build: a Unicode scalar value, U+0000 to U+10FFFF
    /// without the surrogates, with the members PdfOmnibus uses. Invalid UTF-16 reads as .NET reads it: a lone surrogate is
    /// U+FFFD where runes are enumerated or decoded, and an error where <see cref="GetRuneAt"/> asks for one.
    /// </summary>
    internal readonly struct Rune : IEquatable<Rune>, IComparable<Rune>
    {
        private Rune(int value, bool _) => Value = value;

        public Rune(int value)
        {
            if (!IsValid(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), $"U+{value:X} is not a Unicode scalar value.");
            }

            Value = value;
        }

        public Rune(char value)
            : this((int)value)
        {
        }

        public static Rune ReplacementChar => new(0xFFFD, false);

        /// <summary>A character that isn't a surrogate, unchecked.</summary>
        internal static Rune FromBmp(char value) => new(value, false);

        public int Value { get; }

        public bool IsBmp => Value <= 0xFFFF;

        public int Utf16SequenceLength => IsBmp ? 1 : 2;

        public int Utf8SequenceLength => Value switch { < 0x80 => 1, < 0x800 => 2, < 0x10000 => 3, _ => 4 };

        public int EncodeToUtf8(Span<byte> destination)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(ToString());
            bytes.CopyTo(destination);
            return bytes.Length;
        }

        public int EncodeToUtf16(Span<char> destination)
        {
            string text = ToString();
            text.AsSpan().CopyTo(destination);
            return text.Length;
        }

        public static bool IsValid(int value) => value is >= 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF);

        public static bool TryCreate(char value, out Rune result)
        {
            bool valid = !char.IsSurrogate(value);
            result = valid ? new Rune(value, false) : default;
            return valid;
        }

        public static bool TryCreate(int value, out Rune result)
        {
            bool valid = IsValid(value);
            result = valid ? new Rune(value, false) : default;
            return valid;
        }

        /// <exception cref="ArgumentException">A lone surrogate at <paramref name="index"/>.</exception>
        public static Rune GetRuneAt(string input, int index)
        {
            if (input is null)
            {
                throw new ArgumentNullException(nameof(input));
            }

            if ((uint)index >= (uint)input.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            return DecodeFromUtf16(input.AsSpan(index), out Rune rune, out _) == OperationStatus.Done
                ? rune
                : throw new ArgumentException($"The text has a lone surrogate at {index}.", nameof(index));
        }

        public static OperationStatus DecodeFromUtf16(ReadOnlySpan<char> source, out Rune result, out int charsConsumed)
        {
            if (source.IsEmpty)
            {
                (result, charsConsumed) = (ReplacementChar, 0);
                return OperationStatus.NeedMoreData;
            }

            char first = source[0];
            if (!char.IsSurrogate(first))
            {
                (result, charsConsumed) = (new Rune(first, false), 1);
                return OperationStatus.Done;
            }

            if (char.IsHighSurrogate(first))
            {
                if (source.Length == 1)
                {
                    (result, charsConsumed) = (ReplacementChar, 1);
                    return OperationStatus.NeedMoreData;
                }

                if (char.IsLowSurrogate(source[1]))
                {
                    (result, charsConsumed) = (new Rune(char.ConvertToUtf32(first, source[1]), false), 2);
                    return OperationStatus.Done;
                }
            }

            (result, charsConsumed) = (ReplacementChar, 1);
            return OperationStatus.InvalidData;
        }

        public static bool IsWhiteSpace(Rune value) => value.IsBmp && char.IsWhiteSpace((char)value.Value); // none outside the BMP

        public static bool IsLetter(Rune value) => value.IsBmp ? char.IsLetter((char)value.Value) : char.IsLetter(value.ToString(), 0);

        public static UnicodeCategory GetUnicodeCategory(Rune value) =>
            value.IsBmp ? CharUnicodeInfo.GetUnicodeCategory((char)value.Value) : CharUnicodeInfo.GetUnicodeCategory(value.ToString(), 0);

        public static explicit operator Rune(int value) => new(value);

        public static explicit operator Rune(char value) => new(value);

        public static bool operator ==(Rune left, Rune right) => left.Value == right.Value;

        public static bool operator !=(Rune left, Rune right) => left.Value != right.Value;

        public bool Equals(Rune other) => Value == other.Value;

        public override bool Equals(object? obj) => obj is Rune other && Equals(other);

        public override int GetHashCode() => Value;

        public int CompareTo(Rune other) => Value.CompareTo(other.Value);

        public override string ToString() => IsBmp ? ((char)Value).ToString() : char.ConvertFromUtf32(Value);
    }

    /// <summary>The runes of a string, as .NET's <c>StringRuneEnumerator</c> gives them: a lone surrogate is U+FFFD.</summary>
    internal struct StringRuneEnumerator(string text) : IEnumerable<Rune>, IEnumerator<Rune>
    {
        private int _next;

        public Rune Current { get; private set; }

        readonly object IEnumerator.Current => Current;

        public bool MoveNext()
        {
            if (_next >= text.Length)
            {
                Current = default;
                return false;
            }

            // Most characters aren't surrogates: those without a span, which is slow on .NET Framework.
            char first = text[_next];
            if (!char.IsSurrogate(first))
            {
                Current = Rune.FromBmp(first);
                _next++;
                return true;
            }

            Rune.DecodeFromUtf16(text.AsSpan(_next), out Rune rune, out int consumed);
            Current = rune;
            _next += consumed;
            return true;
        }

        public readonly StringRuneEnumerator GetEnumerator() => this;

        readonly IEnumerator<Rune> IEnumerable<Rune>.GetEnumerator() => this;

        readonly IEnumerator IEnumerable.GetEnumerator() => this;

        public void Reset()
        {
            _next = 0;
            Current = default;
        }

        public readonly void Dispose()
        {
        }
    }

    /// <summary>The runes of a span of UTF-16, as .NET's <c>SpanRuneEnumerator</c> gives them.</summary>
    internal ref struct SpanRuneEnumerator(ReadOnlySpan<char> text)
    {
        private ReadOnlySpan<char> _rest = text;

        public Rune Current { get; private set; }

        public readonly SpanRuneEnumerator GetEnumerator() => this;

        public bool MoveNext()
        {
            if (_rest.IsEmpty)
            {
                Current = default;
                return false;
            }

            Rune.DecodeFromUtf16(_rest, out Rune rune, out int consumed);
            Current = rune;
            _rest = _rest.Slice(consumed);
            return true;
        }
    }
}

namespace System
{
    /// <summary>.NET Core's EnumerateRunes, for the netstandard2.0 build.</summary>
    internal static class RunePolyfills
    {
        extension(string text)
        {
            public StringRuneEnumerator EnumerateRunes() => new(text ?? throw new ArgumentNullException(nameof(text)));
        }

        extension(ReadOnlySpan<char> text)
        {
            public SpanRuneEnumerator EnumerateRunes() => new(text);
        }
    }
}
