namespace System.Linq;

/// <summary>What .NET 6 to 9 added to LINQ, and PdfOmnibus uses, for the netstandard2.0 build.</summary>
internal static class LinqPolyfills
{
    extension<T>(IEnumerable<T> source)
    {
        public IOrderedEnumerable<T> Order() => source.OrderBy(item => item);

        public IOrderedEnumerable<T> Order(IComparer<T>? comparer) => source.OrderBy(item => item, comparer);

        public IOrderedEnumerable<T> OrderDescending() => source.OrderByDescending(item => item);

        public HashSet<T> ToHashSet(IEqualityComparer<T>? comparer = null) => new(source, comparer);

        public IEnumerable<T[]> Chunk(int size)
        {
            if (size < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(size));
            }

            var chunk = new List<T>(size);
            foreach (T item in source)
            {
                chunk.Add(item);
                if (chunk.Count == size)
                {
                    yield return [.. chunk];
                    chunk.Clear();
                }
            }

            if (chunk.Count > 0)
            {
                yield return [.. chunk];
            }
        }

        public IEnumerable<(T First, TSecond Second)> Zip<TSecond>(IEnumerable<TSecond> second) => source.Zip(second, (a, b) => (a, b));

        public T? MinBy<TKey>(Func<T, TKey> keySelector) => By(source, keySelector, -1);

        public T? MaxBy<TKey>(Func<T, TKey> keySelector) => By(source, keySelector, 1);

        public IEnumerable<T> DistinctBy<TKey>(Func<T, TKey> keySelector)
        {
            var seen = new HashSet<TKey>();
            foreach (T item in source)
            {
                if (seen.Add(keySelector(item)))
                {
                    yield return item;
                }
            }
        }

        public IEnumerable<T> TakeLast(int count)
        {
            List<T> all = [.. source];
            return all.Skip(Math.Max(0, all.Count - count));
        }

        public IEnumerable<T> SkipLast(int count)
        {
            List<T> all = [.. source];
            return all.Take(Math.Max(0, all.Count - count));
        }

        public T FirstOrDefault(T defaultValue)
        {
            foreach (T item in source)
            {
                return item;
            }

            return defaultValue;
        }

        public T FirstOrDefault(Func<T, bool> predicate, T defaultValue)
        {
            foreach (T item in source)
            {
                if (predicate(item))
                {
                    return item;
                }
            }

            return defaultValue;
        }
    }

    // The first item whose key is the least (sign -1) or the greatest (1); a null key never wins, as in .NET.
    private static T? By<T, TKey>(IEnumerable<T> source, Func<T, TKey> keySelector, int sign)
    {
        Comparer<TKey> comparer = Comparer<TKey>.Default;
        using IEnumerator<T> items = source.GetEnumerator();
        if (!items.MoveNext())
        {
            return default(T) is null ? default : throw new InvalidOperationException("The sequence is empty.");
        }

        T best = items.Current;
        TKey bestKey = keySelector(best);
        while (items.MoveNext())
        {
            TKey key = keySelector(items.Current);
            if (key is not null && (bestKey is null || (Math.Sign(comparer.Compare(key, bestKey)) == sign)))
            {
                (best, bestKey) = (items.Current, key);
            }
        }

        return best;
    }
}
