using System.Collections;
using System.Runtime.CompilerServices;

namespace System.Collections.Generic;

/// <summary>
/// .NET 9's <c>OrderedDictionary&lt;TKey, TValue&gt;</c> for the netstandard2.0 build: a dictionary that
/// enumerates in the order keys were added, with the members PdfOmnibus uses. Removing is linear, as in .NET.
/// </summary>
internal sealed class OrderedDictionary<TKey, TValue> : IReadOnlyDictionary<TKey, TValue>
    where TKey : notnull
{
    private readonly Dictionary<TKey, int> _indexes;
    private readonly List<KeyValuePair<TKey, TValue>> _entries = [];

    public OrderedDictionary() => _indexes = [];

    public OrderedDictionary(IEqualityComparer<TKey>? comparer) => _indexes = new Dictionary<TKey, int>(comparer);

    public int Count => _entries.Count;

    public IEnumerable<TKey> Keys => _entries.Select(entry => entry.Key);

    public IEnumerable<TValue> Values => _entries.Select(entry => entry.Value);

    public TValue this[TKey key]
    {
        get => _indexes.TryGetValue(key, out int index) ? _entries[index].Value : throw new KeyNotFoundException($"{key} isn't in the dictionary.");
        set
        {
            if (_indexes.TryGetValue(key, out int index))
            {
                _entries[index] = new(key, value);
            }
            else
            {
                _indexes.Add(key, _entries.Count);
                _entries.Add(new(key, value));
            }
        }
    }

    public void Add(TKey key, TValue value)
    {
        _indexes.Add(key, _entries.Count);
        _entries.Add(new(key, value));
    }

    public bool TryAdd(TKey key, TValue value)
    {
        if (_indexes.ContainsKey(key))
        {
            return false;
        }

        Add(key, value);
        return true;
    }

    public bool ContainsKey(TKey key) => _indexes.ContainsKey(key);

    public bool TryGetValue(TKey key, out TValue value)
    {
        if (_indexes.TryGetValue(key, out int index))
        {
            value = _entries[index].Value;
            return true;
        }

        value = default!;
        return false;
    }

    public bool Remove(TKey key)
    {
        if (!_indexes.TryGetValue(key, out int index))
        {
            return false;
        }

        _indexes.Remove(key);
        _entries.RemoveAt(index);
        for (int i = index; i < _entries.Count; i++)
        {
            _indexes[_entries[i].Key] = i;
        }

        return true;
    }

    public void Clear()
    {
        _indexes.Clear();
        _entries.Clear();
    }

    public List<KeyValuePair<TKey, TValue>>.Enumerator GetEnumerator() => _entries.GetEnumerator();

    IEnumerator<KeyValuePair<TKey, TValue>> IEnumerable<KeyValuePair<TKey, TValue>>.GetEnumerator() => _entries.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _entries.GetEnumerator();
}

/// <summary>.NET 5's <c>ReferenceEqualityComparer</c>: objects equal only to themselves, whatever their Equals says.</summary>
internal sealed class ReferenceEqualityComparer : IEqualityComparer<object?>, IEqualityComparer
{
    private ReferenceEqualityComparer()
    {
    }

    public static ReferenceEqualityComparer Instance { get; } = new();

    public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);

#pragma warning disable CS0436 // the shim's RuntimeHelpers, which reaches the framework's GetHashCode
    public int GetHashCode(object? obj) => RuntimeHelpers.GetHashCode(obj!);
#pragma warning restore CS0436
}

/// <summary>.NET Core's <c>KeyValuePair.Create</c>.</summary>
internal static class KeyValuePair
{
    public static KeyValuePair<TKey, TValue> Create<TKey, TValue>(TKey key, TValue value) => new(key, value);
}

/// <summary>What .NET Core added to collections, and PdfOmnibus uses. The receiver fixes the type arguments, as for .NET's own methods.</summary>
internal static class CollectionPolyfills
{
    extension<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> dictionary)
    {
        public TValue? GetValueOrDefault(TKey key) => dictionary.TryGetValue(key, out TValue? value) ? value : default;

        public TValue GetValueOrDefault(TKey key, TValue defaultValue) => dictionary.TryGetValue(key, out TValue? value) ? value : defaultValue;
    }

    extension<TKey, TValue>(Dictionary<TKey, TValue> dictionary)
        where TKey : notnull
    {
        public TValue? GetValueOrDefault(TKey key) => dictionary.TryGetValue(key, out TValue? value) ? value : default;

        public TValue GetValueOrDefault(TKey key, TValue defaultValue) => dictionary.TryGetValue(key, out TValue? value) ? value : defaultValue;

        public bool TryAdd(TKey key, TValue value)
        {
            if (dictionary.ContainsKey(key))
            {
                return false;
            }

            dictionary.Add(key, value);
            return true;
        }

        public bool Remove(TKey key, out TValue value) => dictionary.TryGetValue(key, out value!) && dictionary.Remove(key);
    }

    extension<TKey, TValue>(KeyValuePair<TKey, TValue> pair)
    {
        public void Deconstruct(out TKey key, out TValue value) => (key, value) = (pair.Key, pair.Value);
    }

    extension<T>(Queue<T> queue)
    {
        public bool TryDequeue(out T result)
        {
            bool any = queue.Count > 0;
            result = any ? queue.Dequeue() : default!;
            return any;
        }

        public bool TryPeek(out T result)
        {
            bool any = queue.Count > 0;
            result = any ? queue.Peek() : default!;
            return any;
        }
    }

    extension<T>(Stack<T> stack)
    {
        public bool TryPop(out T result)
        {
            bool any = stack.Count > 0;
            result = any ? stack.Pop() : default!;
            return any;
        }

        public bool TryPeek(out T result)
        {
            bool any = stack.Count > 0;
            result = any ? stack.Peek() : default!;
            return any;
        }
    }

    extension<T>(HashSet<T> set)
    {
        public bool TryGetValue(T equalValue, out T actualValue)
        {
            foreach (T item in set)
            {
                if (set.Comparer.Equals(item, equalValue))
                {
                    actualValue = item;
                    return true;
                }
            }

            actualValue = default!;
            return false;
        }
    }

    extension<T>(List<T> list)
    {
        /// <summary>
        /// Grows as .NET's does: to at least twice the capacity. Exactly the capacity asked for would copy the list on
        /// every call, and a list built by many small AddRanges would take quadratic time.
        /// </summary>
        public void EnsureCapacity(int capacity)
        {
            if (list.Capacity < capacity)
            {
                list.Capacity = Math.Max(capacity, list.Capacity == 0 ? 4 : (int)Math.Min(2L * list.Capacity, 0x7FFFFFC7));
            }
        }
    }
}
