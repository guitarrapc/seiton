using Seiton.Core.Parsing;
using Seiton.Core.Parsing.Ast;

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
    /// Gets whether the scalar value is in a flow collection, where a fix cannot insert block lines next to it. It is
    /// true when the end of a quoted value is not known, so that no fix is offered.
    /// </summary>
    internal static bool IsScalarInFlowCollection(byte[] utf8Yaml, StringRef value)
    {
        var offset = value.Slice.Length == 0 && !value.Quoted
            ? SkipNullValue(utf8Yaml, value.Slice.Offset)
            : FindScalarEnd(utf8Yaml, value);
        if (offset < 0)
        {
            return true;
        }

        // In a flow collection the next token is ',', '}' or ']'. A block collection cannot have one of them there,
        // because a key or a plain scalar cannot start with it.
        offset = SkipSpacesAndComments(utf8Yaml, offset);
        return offset < utf8Yaml.Length && utf8Yaml[offset] is (byte)',' or (byte)'}' or (byte)']';
    }

    /// <summary>
    /// Gets whether the value of the key is a flow mapping, where a fix cannot insert block lines. It is true when the
    /// end of a quoted key is not known, so that no fix is offered.
    /// </summary>
    internal static bool IsFlowMappingValue(byte[] utf8Yaml, StringRef key)
    {
        var offset = FindScalarEnd(utf8Yaml, key);
        if (offset < 0)
        {
            return true;
        }

        // The ':' of an explicit key (? build) can be on a later line.
        offset = SkipSpacesAndComments(utf8Yaml, offset);
        if (offset >= utf8Yaml.Length || utf8Yaml[offset] != (byte)':')
        {
            return false;
        }

        // A tag or an anchor comes before the '{' of the mapping.
        offset = SkipTagsAndAnchors(utf8Yaml, SkipSpacesAndComments(utf8Yaml, offset + 1));
        return offset < utf8Yaml.Length && utf8Yaml[offset] == (byte)'{';
    }

    /// <summary>
    /// Gets the offset after the text of the scalar, or -1 when the closing quote of a quoted scalar is not found.
    /// </summary>
    private static int FindScalarEnd(byte[] utf8Yaml, StringRef scalar)
    {
        var slice = scalar.Slice;
        var end = slice.Offset + slice.Length;
        if (!scalar.Quoted)
        {
            return end;
        }

        // The slice of a quoted scalar is its value when the text holds the value. So the slice of "feature\\" is
        // `feature\` and ends inside an escape, and the slices of "\\d+" and '''a' are `\d+` and `'a` and start inside
        // one. The scan reads the escapes from the first quote before the slice. When the scan ends inside the slice,
        // that quote was not the opening quote, and the end is not known.
        var opening = Math.Min(slice.Offset, utf8Yaml.Length) - 1;
        while (opening >= 0 && utf8Yaml[opening] is not ((byte)'"' or (byte)'\''))
        {
            opening--;
        }

        if (opening < 0)
        {
            return -1;
        }

        if (utf8Yaml[opening] == (byte)'\'')
        {
            // An escaped single quote is two quotes, and the opening quote never comes right after a quote.
            while (opening > 0 && utf8Yaml[opening - 1] == (byte)'\'')
            {
                opening--;
            }
        }

        var quote = utf8Yaml[opening];
        for (var i = opening + 1; i < utf8Yaml.Length; i++)
        {
            var current = utf8Yaml[i];
            if (quote == (byte)'"' && current == (byte)'\\')
            {
                i++;
            }
            else if (current == quote)
            {
                if (quote == (byte)'\'' && i + 1 < utf8Yaml.Length && utf8Yaml[i + 1] == (byte)'\'')
                {
                    i++;
                }
                else
                {
                    return i >= end ? i + 1 : -1;
                }
            }
        }

        return -1;
    }

    /// <summary>
    /// Gets the offset after the ':', the tags and anchors, and the null word (`~`, `null`, `Null` or `NULL`) of a null
    /// value.
    /// </summary>
    private static int SkipNullValue(byte[] utf8Yaml, int offset)
    {
        // A null value has an empty slice at the end of its key, so its ':' and its null word come after the slice.
        offset = SkipSpacesAndComments(utf8Yaml, offset);
        if (offset >= utf8Yaml.Length || utf8Yaml[offset] != (byte)':')
        {
            return offset;
        }

        offset = SkipTagsAndAnchors(utf8Yaml, SkipSpacesAndComments(utf8Yaml, offset + 1));
        var rest = utf8Yaml.AsSpan(offset);
        if (rest.StartsWith("~"u8))
        {
            return offset + 1;
        }

        return rest.StartsWith("null"u8) || rest.StartsWith("Null"u8) || rest.StartsWith("NULL"u8) ? offset + 4 : offset;
    }

    private static int SkipTagsAndAnchors(byte[] utf8Yaml, int offset)
    {
        while (offset < utf8Yaml.Length && utf8Yaml[offset] is (byte)'!' or (byte)'&')
        {
            if (utf8Yaml.AsSpan(offset).StartsWith("!<"u8))
            {
                // A verbatim tag can hold a flow indicator (`!<tag:yaml.org,2002:map>`), so it ends at its '>'.
                var close = utf8Yaml.AsSpan(offset).IndexOf((byte)'>');
                offset = close < 0 ? utf8Yaml.Length : offset + close + 1;
            }
            else
            {
                // A shorthand tag or an anchor name cannot hold a flow indicator, so `{ref: !!null}` ends the tag at
                // the '}'.
                while (offset < utf8Yaml.Length
                    && utf8Yaml[offset] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)',' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}'))
                {
                    offset++;
                }
            }

            offset = SkipSpacesAndComments(utf8Yaml, offset);
        }

        return offset;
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
