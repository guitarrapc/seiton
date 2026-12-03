namespace Seiton.Core.Parsing;

/// <summary>
/// Finds a scalar in the YAML source from its decoded value (parser spec §2.6). The decoded bytes come from the YAML
/// parser, and a place is accepted only when its text decodes to them. A spelling that is not understood here is not
/// found. The line folding is the one of the YAML parser and not of YAML 1.2.
/// </summary>
internal static class ScalarSourceText
{
    /// <summary>
    /// Reads from <paramref name="position"/>, the end of the previous scalar, to the next scalar.
    /// <paramref name="start"/> and <paramref name="length"/> cover its text, without the quotes of a quoted scalar and
    /// without the header of a block scalar.
    /// </summary>
    public static bool TryFindNext(ReadOnlySpan<byte> source, int position, ReadOnlySpan<byte> decoded, out int start, out int length, out bool quoted)
    {
        start = 0;
        length = 0;
        quoted = false;
        if (decoded.IsEmpty)
        {
            return false;
        }

        var pos = position;
        if (pos == 0 && source is [0xEF, 0xBB, 0xBF, ..])
        {
            pos = 3;
        }
        else if (pos > 0 && pos < source.Length && source[pos] == (byte)':' && source[pos - 1] is (byte)'"' or (byte)'\'')
        {
            // The value of a quoted key in a flow mapping can follow the colon directly.
            pos++;
        }

        while (pos < source.Length)
        {
            switch (source[pos])
            {
                case (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)',' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}':
                    pos++;
                    continue;

                case (byte)'#':
                    pos = FindLineEnd(source, pos);
                    continue;

                case (byte)'%' when IsLineStart(source, pos):
                    pos = FindLineEnd(source, pos);
                    continue;

                case (byte)'-' or (byte)'.' when IsDocumentMarker(source, pos):
                    pos += 3;
                    continue;

                case (byte)'-' or (byte)'?' or (byte)':' when IsWhiteSpaceOrEnd(source, pos + 1):
                    pos++;
                    continue;

                case (byte)'!' or (byte)'&' or (byte)'*':
                    pos = FindTokenEnd(source, pos);
                    continue;

                case (byte)'"' or (byte)'\'':
                    if (QuotedScalarText.TryMatch(source, pos, decoded, out var closingQuote))
                    {
                        start = pos + 1;
                        length = closingQuote - start;
                        quoted = true;
                        return true;
                    }

                    if (pos + 1 < source.Length && source[pos + 1] == source[pos] && IsTokenEnd(source, pos + 2))
                    {
                        // An empty scalar does not move the search position.
                        pos += 2;
                        continue;
                    }

                    return false;

                case (byte)'|' or (byte)'>' when TryMatchBlock(source, pos, decoded, out start, out var blockEnd):
                    length = blockEnd - start;
                    return true;

                default:
                    if (TryMatchPlain(source, pos, decoded, out var plainEnd))
                    {
                        start = pos;
                        length = plainEnd - pos;
                        return true;
                    }

                    // A null does not move the search position. It is written as a word, or as a block scalar without lines.
                    var nullLength = source[pos] is (byte)'|' or (byte)'>' ? FindLineEnd(source, pos) - pos : NullWordLength(source[pos..]);
                    if (nullLength == 0)
                    {
                        return false;
                    }

                    pos += nullLength;
                    continue;
            }
        }

        return false;
    }

    private static bool TryMatchPlain(ReadOnlySpan<byte> source, int start, ReadOnlySpan<byte> decoded, out int end)
    {
        end = start + decoded.Length;
        if (source[start..].StartsWith(decoded))
        {
            return IsTokenEnd(source, end);
        }

        var pos = start;
        var rest = decoded;
        while (true)
        {
            var line = source[pos..FindLineEnd(source, pos)];
            var matched = line.CommonPrefixLength(rest);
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

            // One line break is a space. The parser keeps one or more of several line breaks.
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

    private static bool TryMatchBlock(ReadOnlySpan<byte> source, int header, ReadOnlySpan<byte> decoded, out int start, out int end)
    {
        start = 0;
        end = 0;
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

        if (LineBreakLength(source, pos) is not (> 0 and var headerBreak))
        {
            return false;
        }

        pos += headerBreak;

        // The header does not always give the indentation, and an indentation in it is relative to the parent node.
        var indent = CountFirstLineSpaces(source[pos..]) - CountFirstLineSpaces(decoded);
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
                // At the end of the source, the parser adds a line break that the source does not have.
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

    private static int FindTokenEnd(ReadOnlySpan<byte> source, int index)
    {
        var length = source[index..].IndexOfAny(" \t\r\n,[]{}"u8);
        return length < 0 ? source.Length : Math.Max(index + length, index + 1);
    }

    private static bool IsTokenEnd(ReadOnlySpan<byte> source, int index) =>
        index >= source.Length
        || source[index] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)',' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)':';

    private static bool IsWhiteSpaceOrEnd(ReadOnlySpan<byte> source, int index) =>
        index >= source.Length || source[index] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    private static bool IsLineStart(ReadOnlySpan<byte> source, int index) => index == 0 || source[index - 1] is (byte)'\r' or (byte)'\n';

    private static bool IsDocumentMarker(ReadOnlySpan<byte> source, int index) =>
        IsLineStart(source, index)
        && (source[index..].StartsWith("---"u8) || source[index..].StartsWith("..."u8))
        && IsWhiteSpaceOrEnd(source, index + 3);

    private static int NullWordLength(ReadOnlySpan<byte> text)
    {
        if (text[0] == (byte)'~')
        {
            return 1;
        }

        return text.StartsWith("null"u8) || text.StartsWith("Null"u8) || text.StartsWith("NULL"u8) ? 4 : 0;
    }
}
