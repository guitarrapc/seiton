using Seiton.Core.Parsing;

namespace Seiton.Core.Linting.Rules;

/// <summary>The position of a block scalar on the line of its key.</summary>
internal static class BlockScalarIndicator
{
    /// <summary>
    /// Finds the <c>|</c> or <c>&gt;</c> of a block scalar value, which can be on a line below its key. Returns null
    /// when the value is not a block scalar.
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

        // Line breaks, comment lines, a tag and an anchor can come before the indicator. A header comment comes
        // after it and can also hold '|' or '>', so the search reads forward from the key.
        var offset = separator + 1;
        while (offset < source.Length)
        {
            var b = source[offset];
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                offset++;
            }
            else if (b == (byte)'#')
            {
                var lineEnd = source[offset..].IndexOf((byte)'\n');
                offset = lineEnd < 0 ? source.Length : offset + lineEnd;
            }
            else if (b is (byte)'!' or (byte)'&')
            {
                while (offset < source.Length && source[offset] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
                {
                    offset++;
                }
            }
            else
            {
                break;
            }
        }

        if (offset == source.Length || source[offset] is not ((byte)'|' or (byte)'>'))
        {
            return null;
        }

        var lastLineBreak = source[..offset].LastIndexOf((byte)'\n');
        var line = key.StartLine + source[..offset].Count((byte)'\n');
        var column = lastLineBreak < 0 ? key.StartColumn + offset : offset - lastLineBreak;
        return new TextRange(key.Start + offset, 1, line, column, line, column + 1);
    }

    /// <summary>
    /// The position to report a block scalar at: its indicator when that is on the key line, otherwise the key.
    /// <c>disable-next-line</c> above the key reaches only the key line.
    /// </summary>
    internal static TextRange ReportRange(TextRange indicator, TextRange keyRange)
    {
        return indicator.StartLine == keyRange.StartLine ? indicator : keyRange;
    }
}
