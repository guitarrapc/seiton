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
        var separator = FindValueSeparator(source);
        if (separator < 0)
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
                offset = SkipComment(source, offset);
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

        // CRLF, LF, and a lone CR each end a line.
        var before = source[..offset];
        var lastLineBreak = before.LastIndexOfAny((byte)'\r', (byte)'\n');
        var line = key.StartLine + before.Count((byte)'\n') + before.Count((byte)'\r') - before.Count("\r\n"u8);
        var column = lastLineBreak < 0 ? key.StartColumn + offset : offset - lastLineBreak;
        return new TextRange(key.Start + offset, 1, line, column, line, column + 1);
    }

    /// <summary>
    /// The offset of the <c>:</c> that YAML reads as the value separator of the key at the start of
    /// <paramref name="source"/>, or -1. An explicit key (<c>? if</c>) has it on a later line, and a comment after the
    /// key can hold another <c>:</c>, so the search passes the key text, then blanks, line breaks, and comments.
    /// </summary>
    private static int FindValueSeparator(ReadOnlySpan<byte> source)
    {
        var offset = SkipKeyText(source);
        while (offset < source.Length)
        {
            var b = source[offset];
            if (b == (byte)':')
            {
                return offset;
            }

            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                offset++;
            }
            else if (b == (byte)'#')
            {
                offset = SkipComment(source, offset);
            }
            else
            {
                return -1;
            }
        }

        return -1;
    }

    /// <summary>The offset of the line break that ends the comment at <paramref name="offset"/>. A lone CR ends a line too.</summary>
    private static int SkipComment(ReadOnlySpan<byte> source, int offset)
    {
        var lineEnd = source[offset..].IndexOfAny((byte)'\r', (byte)'\n');
        return lineEnd < 0 ? source.Length : offset + lineEnd;
    }

    private static int SkipKeyText(ReadOnlySpan<byte> source)
    {
        if (source.IsEmpty)
        {
            return 0;
        }

        var quote = source[0];
        var offset = 1;
        if (quote == (byte)'"')
        {
            while (offset < source.Length)
            {
                var b = source[offset];
                offset += b == (byte)'\\' ? 2 : 1;
                if (b == (byte)'"')
                {
                    return offset;
                }
            }

            return source.Length;
        }

        if (quote == (byte)'\'')
        {
            while (offset < source.Length)
            {
                if (source[offset] == (byte)'\'')
                {
                    if (offset + 1 < source.Length && source[offset + 1] == (byte)'\'')
                    {
                        offset += 2;
                        continue;
                    }

                    return offset + 1;
                }

                offset++;
            }

            return source.Length;
        }

        while (offset < source.Length && source[offset] is not ((byte)' ' or (byte)'\t' or (byte)':' or (byte)'\r' or (byte)'\n'))
        {
            offset++;
        }

        return offset;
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
