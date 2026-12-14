using Seiton.Core.Parsing;

namespace Seiton.Core.Linting.Rules;

/// <summary>The position of a block scalar on the line of its key.</summary>
internal static class BlockScalarIndicator
{
    /// <summary>
    /// Finds the <c>|</c> or <c>&gt;</c> of a block scalar value. Rules report a block scalar there, because
    /// <c>disable-next-line</c> above the key reaches only the key line, whatever the chomping indicator or header
    /// comment. Returns null when the value is not a block scalar.
    /// </summary>
    internal static TextRange? Find(ReadOnlySpan<byte> yaml, TextRange contentRange, TextRange? keyRange)
    {
        if (keyRange is not { } key || contentRange.StartLine <= key.StartLine || contentRange.Start <= key.Start)
        {
            return null;
        }

        var source = yaml[key.Start..contentRange.Start];
        var separator = source.IndexOfAny((byte)':', (byte)'\r', (byte)'\n');
        if (separator < 0 || source[separator] != (byte)':')
        {
            return null;
        }

        // A tag or an anchor can come before the indicator. The indicator comes before any header comment, which
        // can also hold '|' or '>', so the search reads forward from the key.
        var offset = SkipBlanks(source, separator + 1);
        while (offset < source.Length && source[offset] is (byte)'!' or (byte)'&')
        {
            while (offset < source.Length && source[offset] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            {
                offset++;
            }

            offset = SkipBlanks(source, offset);
        }

        if (offset == source.Length || source[offset] is not ((byte)'|' or (byte)'>'))
        {
            return null;
        }

        var column = key.StartColumn + offset;
        return new TextRange(key.Start + offset, 1, key.StartLine, column, key.StartLine, column + 1);
    }

    private static int SkipBlanks(ReadOnlySpan<byte> source, int offset)
    {
        while (offset < source.Length && source[offset] is (byte)' ' or (byte)'\t')
        {
            offset++;
        }

        return offset;
    }
}
