using System.Numerics;
using static Seiton.Core.Parsing.SpanHelpers;

namespace Seiton.Core.Parsing;

/// <summary>
/// The user-defined keys of one mapping, compared ASCII case-insensitively to find duplicates.
/// Each key is its place in the source, so keys are not copied.
/// </summary>
internal ref struct DynamicKeySet(Span<long> initialKeys)
{
    private Span<long> _keys = initialKeys;
    private Span<int> _buckets;
    private int _count;
    private TextPositionCursor _cursor;
    private bool _hasCursor;

    /// <summary>
    /// Adds a key. Returns false when the set has an equal key, with the offset of the first one.
    /// <paramref name="keyUtf8"/> is the YAML value, and the offset and length are its source text,
    /// which differs from the value when the key has escapes.
    /// </summary>
    public bool TryAdd(ReadOnlySpan<byte> source, ReadOnlySpan<byte> keyUtf8, int keyOffset, int keyLength, out int previousOffset)
    {
        if (TryFind(source, keyUtf8, out previousOffset))
        {
            return false;
        }

        if (_count == _keys.Length)
        {
            Grow(source);
        }

        _keys[_count] = ((long)keyOffset << 32) | (uint)keyLength;
        if (!_buckets.IsEmpty)
        {
            AddToBuckets(source, _count);
        }

        _count++;
        return true;
    }

    /// <summary>Finds the position of a key that <see cref="TryAdd"/> returned, from the position of its duplicate.</summary>
    public TextPosition LocatePrevious(ReadOnlySpan<byte> source, int previousOffset, TextPosition duplicate)
    {
        // A count from the start of the document for each duplicate makes the time grow with the number of
        // duplicates times the size of the document.
        if (!_hasCursor)
        {
            _cursor = new TextPositionCursor(source, duplicate);
            _hasCursor = true;
        }

        return _cursor.Locate(source, previousOffset);
    }

    private readonly bool TryFind(ReadOnlySpan<byte> source, ReadOnlySpan<byte> keyUtf8, out int offset)
    {
        if (_buckets.IsEmpty)
        {
            for (var i = 0; i < _count; i++)
            {
                if (EqualsAsciiIgnoreCase(KeyAt(source, i), keyUtf8))
                {
                    offset = (int)(_keys[i] >> 32);
                    return true;
                }
            }
        }
        else
        {
            var mask = _buckets.Length - 1;
            for (var slot = Hash(keyUtf8) & mask; _buckets[slot] != 0; slot = (slot + 1) & mask)
            {
                var index = _buckets[slot] - 1;
                if (EqualsAsciiIgnoreCase(KeyAt(source, index), keyUtf8))
                {
                    offset = (int)(_keys[index] >> 32);
                    return true;
                }
            }
        }

        offset = 0;
        return false;
    }

    private void Grow(ReadOnlySpan<byte> source)
    {
        // Rare path: few mappings have more keys than the caller's buffer, so these arrays are not pooled.
        var keys = new long[(int)BitOperations.RoundUpToPowerOf2((uint)_keys.Length * 2)];
        _keys[.._count].CopyTo(keys);
        _keys = keys;
        _buckets = new int[keys.Length * 2];
        for (var i = 0; i < _count; i++)
        {
            AddToBuckets(source, i);
        }
    }

    // Keys are added in order, so of two keys with the same source text the first one is found.
    private readonly void AddToBuckets(ReadOnlySpan<byte> source, int index)
    {
        var mask = _buckets.Length - 1;
        var slot = Hash(KeyAt(source, index)) & mask;
        while (_buckets[slot] != 0)
        {
            slot = (slot + 1) & mask;
        }

        _buckets[slot] = index + 1;
    }

    private readonly ReadOnlySpan<byte> KeyAt(ReadOnlySpan<byte> source, int index)
    {
        var key = _keys[index];
        return source.Slice((int)(key >> 32), (int)(key & 0xFFFFFFFF));
    }

    /// <summary>FNV-1a. Setting bit 5 gives letters of both cases the same hash.</summary>
    private static int Hash(ReadOnlySpan<byte> key)
    {
        var hash = 2166136261u;
        foreach (var b in key)
        {
            hash = (hash ^ (b | 0x20u)) * 16777619u;
        }

        return (int)hash;
    }
}
