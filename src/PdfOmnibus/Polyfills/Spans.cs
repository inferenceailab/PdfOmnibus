namespace System;

/// <summary>What .NET 5 to 8 added to MemoryExtensions and to lists of spans, and PdfOmnibus uses, for the netstandard2.0 build.</summary>
internal static class SpanPolyfills
{
    extension<T>(ReadOnlySpan<T> span)
        where T : IEquatable<T>
    {
        public bool Contains(T value) => span.IndexOf(value) >= 0;

        public int IndexOfAnyExcept(T value)
        {
            for (int i = 0; i < span.Length; i++)
            {
                if (!span[i].Equals(value))
                {
                    return i;
                }
            }

            return -1;
        }

        public int IndexOfAnyExcept(ReadOnlySpan<T> values)
        {
            for (int i = 0; i < span.Length; i++)
            {
                if (values.IndexOf(span[i]) < 0)
                {
                    return i;
                }
            }

            return -1;
        }

        public int LastIndexOfAnyExcept(T value)
        {
            for (int i = span.Length - 1; i >= 0; i--)
            {
                if (!span[i].Equals(value))
                {
                    return i;
                }
            }

            return -1;
        }

        public bool ContainsAnyExcept(T value) => span.IndexOfAnyExcept(value) >= 0;

        public bool ContainsAnyExcept(ReadOnlySpan<T> values) => span.IndexOfAnyExcept(values) >= 0;
    }

    extension<T>(List<T> list)
    {
        /// <summary>.NET 8's Slice, which C# 14 also takes for a list's ranges: <c>list[1..^1]</c>.</summary>
        public List<T> Slice(int start, int length) => list.GetRange(start, length);

        public void AddRange(ReadOnlySpan<T> items)
        {
            list.EnsureCapacity(list.Count + items.Length);
            foreach (T item in items)
            {
                list.Add(item);
            }
        }
    }
}
