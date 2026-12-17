using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace System
{
    /// <summary>What .NET Core added to strings, characters and text, for the netstandard2.0 build.</summary>
    internal static class StringPolyfills
    {
        private static readonly Encoding Latin1Encoding = Encoding.GetEncoding(28591);

        extension(string text)
        {
            public bool StartsWith(char value) => text.Length > 0 && text[0] == value;

            public bool EndsWith(char value) => text.Length > 0 && text[text.Length - 1] == value;

            public bool Contains(char value) => text.IndexOf(value) >= 0;

            public bool Contains(char value, StringComparison comparison) => text.IndexOf(value.ToString(), comparison) >= 0;

            public bool Contains(string value, StringComparison comparison) => text.IndexOf(value, comparison) >= 0;

            public int IndexOf(char value, StringComparison comparison) => text.IndexOf(value.ToString(), comparison);

            public string Replace(string oldValue, string? newValue, StringComparison comparison)
            {
                if (comparison == StringComparison.Ordinal)
                {
                    return text.Replace(oldValue, newValue);
                }

                var result = new StringBuilder();
                int start = 0;
                for (int at = text.IndexOf(oldValue, comparison); at >= 0; at = text.IndexOf(oldValue, start, comparison))
                {
                    result.Append(text, start, at - start).Append(newValue);
                    start = at + oldValue.Length;
                }

                return result.Append(text, start, text.Length - start).ToString();
            }

            public string[] Split(char separator, StringSplitOptions options = StringSplitOptions.None) => Split(text.Split(separator), options);

            public string[] Split(char separator, int count, StringSplitOptions options = StringSplitOptions.None) => Split(text.Split([separator], count), options);

            public string[] Split(string? separator, StringSplitOptions options = StringSplitOptions.None) =>
                Split(text.Split([separator ?? ""], StringSplitOptions.None), options);

            public string ReplaceLineEndings(string replacement) =>
                Regex.Replace(text, "\r\n|[\r\n\f\u0085\u2028\u2029]", replacement.Replace("$", "$$"));

            public string ReplaceLineEndings() => text.ReplaceLineEndings(Environment.NewLine);

            public int GetHashCode(StringComparison comparison) => StringComparer.FromComparison(comparison).GetHashCode(text);
        }

        extension(string)
        {
            public static string Join(char separator, params string?[] values) => string.Join(separator.ToString(), values);

            public static string Join(char separator, params object?[] values) => string.Join(separator.ToString(), values);

            public static string Join<T>(char separator, IEnumerable<T> values) => string.Join(separator.ToString(), values);

            public static string Create(IFormatProvider? provider, FormattableString text) => text.ToString(provider);

            public static string Create<TState>(int length, TState state, SpanAction<char, TState> action)
            {
                char[] chars = new char[length];
                action(chars, state);
                return new string(chars);
            }

            public static string Concat(ReadOnlySpan<char> first, ReadOnlySpan<char> second) => first.ToString() + second.ToString();

            public static string Concat(ReadOnlySpan<char> first, ReadOnlySpan<char> second, ReadOnlySpan<char> third) =>
                first.ToString() + second.ToString() + third.ToString();
        }

        extension(StringComparer)
        {
            public static StringComparer FromComparison(StringComparison comparison) => comparison switch
            {
                StringComparison.CurrentCulture => StringComparer.CurrentCulture,
                StringComparison.CurrentCultureIgnoreCase => StringComparer.CurrentCultureIgnoreCase,
                StringComparison.InvariantCulture => StringComparer.InvariantCulture,
                StringComparison.InvariantCultureIgnoreCase => StringComparer.InvariantCultureIgnoreCase,
                StringComparison.Ordinal => StringComparer.Ordinal,
                StringComparison.OrdinalIgnoreCase => StringComparer.OrdinalIgnoreCase,
                _ => throw new ArgumentException($"{comparison} isn't a StringComparison.", nameof(comparison)),
            };
        }

        extension(StringSplitOptions)
        {
            /// <summary>.NET 5's TrimEntries, which netstandard2.0's enum lacks: the shims' Split trims for it.</summary>
            public static StringSplitOptions TrimEntries => (StringSplitOptions)2;
        }

        extension(StringBuilder builder)
        {
            public StringBuilder Append(IFormatProvider? provider, FormattableString text) => builder.Append(text.ToString(provider));

            public StringBuilder Append(ReadOnlySpan<char> value) => builder.Append(value.ToString());

            public StringBuilder Append(ReadOnlyMemory<char> value) => builder.Append(value.Span.ToString());

            public StringBuilder AppendJoin(char separator, IEnumerable<string> values) => builder.Append(string.Join(separator.ToString(), values));

            public StringBuilder AppendJoin(string separator, IEnumerable<string> values) => builder.Append(string.Join(separator, values));
        }

        extension(TextWriter writer)
        {
            public void Write(ReadOnlySpan<char> value) => writer.Write(value.ToString());
        }

        extension(Encoding encoding)
        {
            public string GetString(ReadOnlySpan<byte> bytes) => encoding.GetString(bytes.ToArray());

            public byte[] GetBytes(ReadOnlySpan<char> chars) => encoding.GetBytes(chars.ToArray());

            public int GetBytes(ReadOnlySpan<char> chars, Span<byte> bytes)
            {
                byte[] encoded = encoding.GetBytes(chars.ToArray());
                encoded.CopyTo(bytes);
                return encoded.Length;
            }

            public int GetByteCount(ReadOnlySpan<char> chars) => encoding.GetByteCount(chars.ToArray());
        }

        extension(Encoding)
        {
            /// <summary>ISO 8859-1, which .NET Framework has as code page 28591.</summary>
            public static Encoding Latin1 => Latin1Encoding;
        }

        extension(Convert)
        {
            public static string ToHexString(byte[] bytes) => Hex(bytes, upper: true);

            public static string ToHexString(ReadOnlySpan<byte> bytes) => Hex(bytes, upper: true);

            public static string ToHexString(byte[] bytes, int offset, int length) => Hex(bytes.AsSpan(offset, length), upper: true);

            public static string ToHexStringLower(byte[] bytes) => Hex(bytes, upper: false);

            public static string ToHexStringLower(ReadOnlySpan<byte> bytes) => Hex(bytes, upper: false);

            public static byte[] FromHexString(string text)
            {
                if (text.Length % 2 != 0)
                {
                    throw new FormatException("The text has an odd number of hexadecimal digits.");
                }

                byte[] bytes = new byte[text.Length / 2];
                for (int i = 0; i < bytes.Length; i++)
                {
                    bytes[i] = (byte)((Digit(text[2 * i]) << 4) | Digit(text[(2 * i) + 1]));
                }

                return bytes;
            }

            public static byte[] FromHexString(ReadOnlySpan<char> text) => Convert.FromHexString(text.ToString());

            /// <summary>Hexadecimal digits given as UTF-8 (ASCII) bytes.</summary>
            public static byte[] FromHexString(ReadOnlySpan<byte> utf8Text) => Convert.FromHexString(Text.Encoding.ASCII.GetString(utf8Text.ToArray()));

            public static string ToBase64String(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes.ToArray());
        }

        extension(StringInfo)
        {
            /// <summary>
            /// The length of the text element at the start: .NET Framework's text elements (a character and its combining
            /// marks), not .NET 5's extended grapheme clusters, which also keep emoji sequences and Hangul syllables whole.
            /// </summary>
            public static int GetNextTextElementLength(string text, int index) =>
                index >= text.Length ? 0 : StringInfo.GetNextTextElement(text, index).Length;

            public static int GetNextTextElementLength(ReadOnlySpan<char> text) =>
                text.IsEmpty ? 0 : StringInfo.GetNextTextElement(text.ToString(), 0).Length;
        }

        extension(Capture capture)
        {
            public ReadOnlySpan<char> ValueSpan => capture.Value.AsSpan();
        }

        private static string[] Split(string[] parts, StringSplitOptions options)
        {
            IEnumerable<string> result = parts;
            if (((int)options & 2) != 0)
            {
                result = result.Select(part => part.Trim());
            }

            if ((options & StringSplitOptions.RemoveEmptyEntries) != 0)
            {
                result = result.Where(part => part.Length > 0);
            }

            return [.. result];
        }

        private static string Hex(ReadOnlySpan<byte> bytes, bool upper)
        {
            string digits = upper ? "0123456789ABCDEF" : "0123456789abcdef";
            char[] chars = new char[bytes.Length * 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                chars[2 * i] = digits[bytes[i] >> 4];
                chars[(2 * i) + 1] = digits[bytes[i] & 0xF];
            }

            return new string(chars);
        }

        private static int Digit(char c) => c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'A' and <= 'F' => c - 'A' + 10,
            >= 'a' and <= 'f' => c - 'a' + 10,
            _ => throw new FormatException($"'{c}' isn't a hexadecimal digit."),
        };
    }
}

namespace System.Buffers
{
    /// <summary>The callback of <c>string.Create</c>.</summary>
    internal delegate void SpanAction<T, in TArg>(Span<T> span, TArg arg);
}
