using System.Buffers.Binary;
using System.Numerics;
using static Seiton.Core.Parsing.SpanHelpers;

namespace Seiton.Core.Parsing;

/// <summary>
/// The user-defined keys of one mapping, compared by value and ASCII case-insensitively to find duplicates.
/// A key is its place in the source. Only a key whose source text is not its value is copied.
/// </summary>
internal ref struct DynamicKeySet(Span<long> initialKeys)
{
    // An entry has the offset of the key in the source in its high half. With this bit clear, the low half is the length of
    // the source text. With it set, the rest of the low half is the offset in _values of the value's length, and the value
    // follows the length.
    private const uint ValueBit = 0x8000_0000;

    private Span<long> _keys = initialKeys;
    private Span<int> _buckets;
    private byte[]? _values;
    private int _valuesLength;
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

        var entry = (uint)keyLength;
        if (keyLength != keyUtf8.Length || !source.Slice(keyOffset, keyLength).SequenceEqual(keyUtf8))
        {
            entry = ValueBit | (uint)AddValue(keyUtf8);
        }

        _keys[_count] = ((long)keyOffset << 32) | entry;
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

    // Rare path: a key with escapes or line breaks.
    private int AddValue(ReadOnlySpan<byte> value)
    {
        var start = _valuesLength;
        var end = start + sizeof(int) + value.Length;
        if (_values is null || end > _values.Length)
        {
            var values = new byte[Math.Max(256, (int)BitOperations.RoundUpToPowerOf2((uint)end))];
            _values?.AsSpan(0, start).CopyTo(values);
            _values = values;
        }

        BinaryPrimitives.WriteInt32LittleEndian(_values.AsSpan(start), value.Length);
        value.CopyTo(_values.AsSpan(start + sizeof(int)));
        _valuesLength = end;
        return start;
    }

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
        var entry = (uint)key;
        if ((entry & ValueBit) == 0)
        {
            return source.Slice((int)(key >> 32), (int)entry);
        }

        var start = (int)(entry & ~ValueBit);
        return _values.AsSpan(start + sizeof(int), BinaryPrimitives.ReadInt32LittleEndian(_values.AsSpan(start)));
    }

    /// <summary>FNV-1a. Letters of both cases have the same hash. Other bytes keep bit 5, because the comparison keeps it.</summary>
    private static int Hash(ReadOnlySpan<byte> key)
    {
        var hash = 2166136261u;
        foreach (var b in key)
        {
            hash = (hash ^ ((uint)((b | 0x20) - 'a') < 26 ? b | 0x20u : b)) * 16777619u;
        }

        return (int)hash;
    }
}
