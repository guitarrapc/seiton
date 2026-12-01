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
}
