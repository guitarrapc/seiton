namespace Seiton.Core.Parsing;

/// <summary>
/// Reads the text of a scalar in the YAML source (parser spec §2.6). The YAML parser gives the range of the scalar and its
/// decoded value. The text is compared with the value only where the range does not give the answer. The line folding is
/// the one of the YAML parser and not of YAML 1.2.
/// </summary>
internal static class ScalarSourceText
{
    /// <summary>
    /// Writes the blanks of the plain scalar from <paramref name="start"/> to <paramref name="end"/> over the NUL bytes
    /// of <paramref name="value"/> that stand for them. Returns false and writes nothing when the text does not decode to
    /// <paramref name="value"/>.
    /// </summary>
    public static bool TryRestorePlainBlanks(ReadOnlySpan<byte> source, int start, int end, Span<byte> value)
    {
        // A try that fails can write blanks, so they are written only after the whole text matches.
        if (!TryMatchPlain(source, start, value, blanks: default, out var matchEnd) || matchEnd != end)
        {
            return false;
        }

        _ = TryMatchPlain(source, start, value, value, out _);
        return true;
    }

    /// <summary>
    /// Finds the text of the block scalar whose header is at <paramref name="header"/>. <paramref name="start"/> is its
    /// first line without the indentation, and <paramref name="end"/> is behind its last line and the line breaks that the
    /// value keeps. Returns false when the lines do not decode to <paramref name="decoded"/>.
    /// </summary>
    public static bool TryMatchBlock(ReadOnlySpan<byte> source, int header, ReadOnlySpan<byte> decoded, out int start, out int end)
    {
        start = 0;
        end = 0;
        return BlockHeaderEnd(source, header) is >= 0 and var headerEnd && TryMatchBlockLines(source, headerEnd, decoded, out start, out end);
    }

    /// <summary>
    /// The length of the common prefix of <paramref name="text"/> and <paramref name="decoded"/>. The YAML parser holds a
    /// run of blanks in a buffer of 16 bytes or more. When the run outgrows the buffer, the blanks in it become NUL bytes,
    /// and at least one blank of the run follows them. So a run of 16 or more NUL bytes also matches as many blanks of the
    /// text, when the run of blanks there is longer and text that is not a line break follows it. When
    /// <paramref name="blanks"/> is not empty, those blanks are written into it at the indexes of the NUL bytes.
    /// </summary>
    internal static int MatchedLength(ReadOnlySpan<byte> text, ReadOnlySpan<byte> decoded, Span<byte> blanks)
    {
        var length = text.CommonPrefixLength(decoded);
        while (length < decoded.Length && decoded[length] == 0)
        {
            var blankCount = text[length..].IndexOfAnyExcept(" \t"u8);
            if (blankCount < 0 || text[length + blankCount] is (byte)'\r' or (byte)'\n')
            {
                break;
            }

            var nulCount = decoded.Slice(length, Math.Min(blankCount, decoded.Length - length)).IndexOfAnyExcept((byte)0);
            if (nulCount < MinNulRun)
            {
                break;
            }

            if (!blanks.IsEmpty)
            {
                text.Slice(length, nulCount).CopyTo(blanks[length..]);
            }

            var blankEnd = length + blankCount;
            length += nulCount;
            length += text[length..].CommonPrefixLength(decoded[length..]);

            // A run of blanks has one run of NUL bytes. Another one would read the rest of the run of blanks again.
            if (length < blankEnd)
            {
                break;
            }
        }

        return length;
    }

    // The smallest buffer of blanks in the YAML parser. A shorter run of NUL bytes is in the text or written by an escape.
    private const int MinNulRun = 16;

    private static bool TryMatchPlain(ReadOnlySpan<byte> source, int start, ReadOnlySpan<byte> decoded, Span<byte> blanks, out int end)
    {
        end = start + decoded.Length;
        var prefix = MatchedLength(source[start..], decoded, blanks);
        if (prefix == decoded.Length)
        {
            return IsTokenEnd(source, end);
        }

        var pos = start;
        var rest = decoded;
        while (true)
        {
            var line = source[pos..FindLineEnd(source, pos)];
            var matched = MatchedLength(line, rest, blanks.IsEmpty ? blanks : blanks[^rest.Length..]);
            if (matched == rest.Length)
            {
                end = pos + matched;
                return IsTokenEnd(source, end);
            }

            // White space before the line break is not in the value.
            var text = line.TrimEnd(" \t"u8);
            if (matched < text.Length)
            {
                return false;
            }

            rest = rest[text.Length..];
            pos += line.Length;
            var lineBreaks = 0;
            while (LineBreakLength(source, pos) is > 0 and var lineBreak)
            {
                lineBreaks++;
                pos += lineBreak;
                while (pos < source.Length && source[pos] is (byte)' ' or (byte)'\t')
                {
                    pos++;
                }
            }

            // One line break is a space. Of n line breaks, the YAML parser keeps one, and YAML 1.2 keeps n - 1.
            var kept = CountLineBreaks(rest, int.MaxValue, out var keptLength);
            if (lineBreaks == 1 && rest[0] == (byte)' ')
            {
                rest = rest[1..];
            }
            else if (kept > 0 && kept < lineBreaks)
            {
                rest = rest[keptLength..];
            }
            else
            {
                return false;
            }
        }
    }

    /// <summary>The index of the line break that ends the block scalar header at <paramref name="header"/>, or -1.</summary>
    private static int BlockHeaderEnd(ReadOnlySpan<byte> source, int header)
    {
        var pos = header + 1;
        while (pos < source.Length && source[pos] is (byte)'+' or (byte)'-' or (>= (byte)'1' and <= (byte)'9'))
        {
            pos++;
        }

        while (pos < source.Length && source[pos] is (byte)' ' or (byte)'\t')
        {
            pos++;
        }

        if (pos < source.Length && source[pos] == (byte)'#')
        {
            pos = FindLineEnd(source, pos);
        }

        return LineBreakLength(source, pos) > 0 ? pos : -1;
    }

    private static bool TryMatchBlockLines(ReadOnlySpan<byte> source, int headerEnd, ReadOnlySpan<byte> decoded, out int start, out int end)
    {
        start = 0;
        end = 0;
        var pos = headerEnd + LineBreakLength(source, headerEnd);

        // The header does not always give the indentation, and an indentation in it is relative to the parent node.
        var indent = GetBlockIndent(source[pos..], decoded);
        start = SkipSpaces(source, pos, indent);
        pos = start;
        var j = 0;
        while (true)
        {
            var lineEnd = FindLineEnd(source, pos);
            var line = source[pos..lineEnd];
            if (!decoded[j..].StartsWith(line))
            {
                return false;
            }

            j += line.Length;
            pos = lineEnd;
            end = pos;
            if (j == decoded.Length)
            {
                return true;
            }

            var kept = CountLineBreaks(decoded[j..], int.MaxValue, out var keptLength);
            var lineBreaks = 0;
            while (LineBreakLength(source, pos) is > 0 and var lineBreak)
            {
                lineBreaks++;
                pos += lineBreak;
                if (lineBreaks == kept)
                {
                    end = pos;
                }

                var next = SkipSpaces(source, pos, indent);
                if (LineBreakLength(source, next) == 0)
                {
                    break;
                }

                // A blank line
                pos = next;
            }

            if (j + keptLength == decoded.Length)
            {
                // The rest of the value is its final line breaks. Chomping can keep fewer than the source has, and at the end
                // of the source the parser adds one that the source does not have.
                return true;
            }

            if (kept == 0)
            {
                if (lineBreaks != 1 || decoded[j] != (byte)' ')
                {
                    return false;
                }

                j++;
            }
            else if (kept == lineBreaks || kept + 1 == lineBreaks)
            {
                j += keptLength;
            }
            else
            {
                return false;
            }

            pos = SkipSpaces(source, pos, indent);
        }
    }

    /// <summary>The length of the line break at <paramref name="index"/>, or zero.</summary>
    public static int LineBreakLength(ReadOnlySpan<byte> text, int index)
    {
        if (index >= text.Length)
        {
            return 0;
        }

        return text[index] switch
        {
            (byte)'\n' => 1,
            (byte)'\r' => index + 1 < text.Length && text[index + 1] == (byte)'\n' ? 2 : 1,
            _ => 0,
        };
    }

    /// <summary>Counts the line breaks that <paramref name="text"/> begins with, up to <paramref name="limit"/>.</summary>
    public static int CountLineBreaks(ReadOnlySpan<byte> text, int limit, out int length)
    {
        var count = 0;
        length = 0;
        while (count < limit && LineBreakLength(text, length) is > 0 and var lineBreak)
        {
            length += lineBreak;
            count++;
        }

        return count;
    }

    private static int GetBlockIndent(ReadOnlySpan<byte> source, ReadOnlySpan<byte> decoded)
    {
        var first = decoded.IndexOfAnyExcept(" \r\n"u8);
        if (first >= 0)
        {
            var decodedIndent = first - (decoded[..first].LastIndexOfAny((byte)'\r', (byte)'\n') + 1);
            return CountFirstLineSpaces(source) - decodedIndent;
        }

        // Explicit indentation can leave spaces on a line with no other text.
        var leadingBreaks = CountLineBreaks(decoded, int.MaxValue, out var decodedStart);
        if (decodedStart == decoded.Length)
        {
            // All spaces in a block that decodes to line breaks belong to its indentation.
            var indent = 0;
            for (var pos = 0; pos < source.Length;)
            {
                var lineEnd = FindLineEnd(source, pos);
                indent = Math.Max(indent, lineEnd - pos);
                pos = lineEnd + LineBreakLength(source, lineEnd);
            }

            return indent;
        }

        var sourceStart = 0;
        for (var i = 0; i < leadingBreaks; i++)
        {
            var lineEnd = FindLineEnd(source, sourceStart);
            sourceStart = lineEnd + LineBreakLength(source, lineEnd);
        }

        var sourceWidth = FindLineEnd(source, sourceStart) - sourceStart;
        var decodedWidth = FindLineEnd(decoded, decodedStart) - decodedStart;
        return Math.Max(0, sourceWidth - decodedWidth);
    }

    private static int CountFirstLineSpaces(ReadOnlySpan<byte> text)
    {
        var first = text.IndexOfAnyExcept(" \r\n"u8);
        if (first < 0)
        {
            return 0;
        }

        return first - (text[..first].LastIndexOfAny((byte)'\r', (byte)'\n') + 1);
    }

    private static int SkipSpaces(ReadOnlySpan<byte> source, int index, int count)
    {
        var limit = Math.Min(source.Length, index + count);
        while (index < limit && source[index] == (byte)' ')
        {
            index++;
        }

        return index;
    }

    private static int FindLineEnd(ReadOnlySpan<byte> source, int index)
    {
        var length = source[index..].IndexOfAny((byte)'\r', (byte)'\n');
        return length < 0 ? source.Length : index + length;
    }

    private static bool IsTokenEnd(ReadOnlySpan<byte> source, int index) =>
        index >= source.Length
        || source[index] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)',' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)':';

    /// <summary>Whether <paramref name="index"/> is at column 0 for the reader, which also counts the place after a BOM at the start of the source.</summary>
    internal static bool IsLineStart(ReadOnlySpan<byte> source, int index) =>
        index == 0 || source[index - 1] is (byte)'\r' or (byte)'\n' || (index == 3 && source is [0xEF, 0xBB, 0xBF, ..]);
}
