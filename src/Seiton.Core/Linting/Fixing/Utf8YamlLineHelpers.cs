using Seiton.Core.Parsing;

namespace Seiton.Core.Linting.Fixing;

/// <summary>
/// Line lookups for fixes. They take the line starts of the document (<see cref="LintConfig.GetLineStarts"/>),
/// because a document can have a fix for each step.
/// </summary>
internal static class Utf8YamlLineHelpers
{
    internal static bool ByteLineHasKeyAtIndent(byte[] utf8Yaml, int lineStart, int lineEnd, string indent, ReadOnlySpan<byte> keyBytes)
    {
        if (lineEnd - lineStart < indent.Length)
        {
            return false;
        }

        for (var k = 0; k < indent.Length; k++)
        {
            if (utf8Yaml[lineStart + k] != (byte)indent[k])
            {
                return false;
            }
        }

        var idx = lineStart + indent.Length;
        while (idx < lineEnd && (utf8Yaml[idx] == (byte)' ' || utf8Yaml[idx] == (byte)'\t'))
        {
            idx++;
        }

        var remaining = lineEnd - idx;
        if (remaining < keyBytes.Length)
        {
            return false;
        }

        return utf8Yaml.AsSpan(idx, keyBytes.Length).SequenceEqual(keyBytes);
    }

    internal static int FindLineWithKey(byte[] utf8Yaml, int[] lineStarts, int startLine, int endLine, string indent, ReadOnlySpan<byte> keyPrefix)
    {
        var currentLine = Math.Max(startLine, 1);
        var pos = FindLineStartOffset(utf8Yaml, lineStarts, currentLine);
        while (currentLine <= endLine && pos <= utf8Yaml.Length)
        {
            if (pos >= utf8Yaml.Length)
            {
                break;
            }

            var lineStart = pos;
            while (pos < utf8Yaml.Length && utf8Yaml[pos] != (byte)'\n')
            {
                pos++;
            }

            var lineEnd = pos;
            if (lineEnd > lineStart && utf8Yaml[lineEnd - 1] == (byte)'\r')
            {
                lineEnd--;
            }

            if (pos < utf8Yaml.Length)
            {
                pos++;
            }

            if (ByteLineHasKeyAtIndent(utf8Yaml, lineStart, lineEnd, indent, keyPrefix))
            {
                return currentLine;
            }

            currentLine++;
        }

        return -1;
    }

    internal static int FindLineStartOffset(byte[] utf8Yaml, int[] lineStarts, int lineNumber)
    {
        if (lineNumber <= 1)
        {
            return 0;
        }

        return lineNumber <= lineStarts.Length ? lineStarts[lineNumber - 1] : utf8Yaml.Length;
    }

    internal static int FindLineEndOffsetIncludingNewLine(byte[] utf8Yaml, int[] lineStarts, int lineNumber)
    {
        return FindLineStartOffset(utf8Yaml, lineStarts, Math.Max(lineNumber, 1) + 1);
    }

    internal static int FindLineNumberFromOffset(byte[] utf8Yaml, int[] lineStarts, int offset)
    {
        if (offset >= utf8Yaml.Length)
        {
            // A line break at the end of the document starts a line that is not in the line starts.
            return utf8Yaml is [.., (byte)'\n'] ? lineStarts.Length + 1 : lineStarts.Length;
        }

        return ExpressionScanHelpers.OffsetToLineColumn(lineStarts, offset).Line;
    }

    /// <summary>
    /// Gets whether the scalar value that ends at <paramref name="valueEnd"/> is in a flow collection, where a fix cannot
    /// insert block lines next to it.
    /// </summary>
    internal static bool IsScalarInFlowCollection(byte[] utf8Yaml, int valueEnd)
    {
        // In a flow collection the next token is ',', '}' or ']'. A block collection cannot have one of them there,
        // because a key or a plain scalar cannot start with it.
        var offset = valueEnd;
        if (offset < utf8Yaml.Length && utf8Yaml[offset] is (byte)'"' or (byte)'\'')
        {
            offset++;
        }

        offset = SkipSpacesAndComments(utf8Yaml, offset);
        return offset < utf8Yaml.Length && utf8Yaml[offset] is (byte)',' or (byte)'}' or (byte)']';
    }

    /// <summary>
    /// Gets whether the value of the key that ends at <paramref name="keyEnd"/> is a flow mapping, where a fix cannot
    /// insert block lines.
    /// </summary>
    internal static bool IsFlowMappingValue(byte[] utf8Yaml, int keyEnd)
    {
        var offset = keyEnd;
        if (offset < utf8Yaml.Length && utf8Yaml[offset] is (byte)'"' or (byte)'\'')
        {
            offset++;
        }

        while (offset < utf8Yaml.Length && utf8Yaml[offset] is (byte)' ' or (byte)'\t')
        {
            offset++;
        }

        if (offset >= utf8Yaml.Length || utf8Yaml[offset] != (byte)':')
        {
            return false;
        }

        offset = SkipSpacesAndComments(utf8Yaml, offset + 1);
        while (offset < utf8Yaml.Length && utf8Yaml[offset] is (byte)'!' or (byte)'&')
        {
            // A tag or an anchor comes before the '{' of the mapping.
            while (offset < utf8Yaml.Length && utf8Yaml[offset] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            {
                offset++;
            }

            offset = SkipSpacesAndComments(utf8Yaml, offset);
        }

        return offset < utf8Yaml.Length && utf8Yaml[offset] == (byte)'{';
    }

    private static int SkipSpacesAndComments(byte[] utf8Yaml, int offset)
    {
        while (offset < utf8Yaml.Length)
        {
            var current = utf8Yaml[offset];
            if (current == (byte)'#')
            {
                // The callers start after a token, so a '#' here starts a comment.
                while (offset < utf8Yaml.Length && utf8Yaml[offset] != (byte)'\n')
                {
                    offset++;
                }
            }
            else if (current is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                offset++;
            }
            else
            {
                break;
            }
        }

        return offset;
    }
}
