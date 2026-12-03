using System.Buffers;

namespace Seiton.Core.Parsing;

/// <summary>
/// Finds a scalar in the YAML source from its decoded value (parser spec §2.6). The decoded bytes come from the YAML
/// parser, and a place is accepted only when its text decodes to them, where a NUL byte can stand for a blank. A spelling
/// that is not understood here is not found. The line folding is the one of the YAML parser and not of YAML 1.2.
/// </summary>
internal static class ScalarSourceText
{
    // The bytes that the YAML parser takes into the name of an anchor or alias. Its test for a digit also takes the control
    // bytes 0x10 to 0x19.
    private static readonly SearchValues<byte> AnchorNameBytes = SearchValues.Create(
        "\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019-0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz"u8);

    /// <summary>
    /// Reads from <paramref name="position"/>, the end of the previous scalar, to the next scalar.
    /// <paramref name="start"/> and <paramref name="length"/> cover its text, without the quotes of a quoted scalar and
    /// without the header of a block scalar. <paramref name="blanks"/> is empty, or a copy of <paramref name="decoded"/>.
    /// When the scalar is plain or quoted, the blanks of its text are written into the copy over the NUL bytes that stand
    /// for them.
    /// </summary>
    public static bool TryFindNext(ReadOnlySpan<byte> source, int position, ReadOnlySpan<byte> decoded, Span<byte> blanks, out int start, out int length, out bool quoted)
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
                case (byte)'\t' when FollowsIndicatorsOnly(source, pos):
                    // A tab is white space in front of a token, but the YAML parser can also start a plain scalar at a tab.
                    // The value then starts with the tab, or with the folded line break when only blanks follow the tab.
                    if (TryMatchPlainScalar(source, pos, decoded, blanks, out var tabPlainEnd))
                    {
                        start = pos;
                        length = tabPlainEnd - pos;
                        return true;
                    }

                    // The YAML parser starts a plain scalar at this tab or at no later tab of the white space. A try at each
                    // later tab would read the rest of the white space again, so the search goes on behind it.
                    var tabWhiteSpaceEnd = source[pos..].IndexOfAnyExcept(" \t\r\n"u8);
                    pos = tabWhiteSpaceEnd < 0 ? source.Length : pos + tabWhiteSpaceEnd;
                    continue;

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

                case (byte)'!' when pos + 1 < source.Length && source[pos + 1] == (byte)'<':
                    // A verbatim tag can hold a flow indicator and a number sign, but no white space. It ends at '>'.
                    var verbatimEnd = source[pos..].IndexOfAny("> \t\r\n"u8);
                    pos = verbatimEnd < 0 ? source.Length : pos + verbatimEnd + 1;
                    continue;

                case (byte)'!':
                    pos = FindTokenEnd(source, pos);
                    continue;

                case (byte)'&' or (byte)'*':
                    // The YAML parser ends the name of an anchor or alias earlier than a tag. A ':' or '?' can follow the
                    // name of an anchor directly and start a plain scalar.
                    var nameLength = source[(pos + 1)..].IndexOfAnyExcept(AnchorNameBytes);
                    pos = nameLength < 0 ? source.Length : pos + 1 + nameLength;
                    continue;

                case (byte)'"' or (byte)'\'':
                    if (QuotedScalarText.TryMatch(source, pos, decoded, out var closingQuote))
                    {
                        if (!blanks.IsEmpty)
                        {
                            QuotedScalarText.RestoreBlanks(source, pos, blanks);
                        }

                        start = pos + 1;
                        length = closingQuote - start;
                        quoted = true;
                        return true;
                    }

                    // An empty double-quoted scalar can also be spelled with escaped line breaks.
                    var emptyEnd = pos + 1 >= source.Length ? -1
                        : source[pos + 1] == source[pos] ? pos + 2
                        : source[pos + 1] == (byte)'\\' && QuotedScalarText.TryMatch(source, pos, default, out var emptyClosingQuote) ? emptyClosingQuote + 1
                        : -1;
                    if (emptyEnd >= 0 && (IsTokenEnd(source, emptyEnd) || source[emptyEnd] == (byte)'#'))
                    {
                        // An empty quoted scalar does not move the search position. A value can follow the colon of an
                        // empty key directly. The YAML parser also starts a comment at a '#' directly behind the closing
                        // quote. A '#' is not a token end, because a '#' directly behind plain text is a part of the text.
                        pos = emptyEnd;
                        if (pos < source.Length && source[pos] == (byte)':')
                        {
                            pos++;
                        }

                        continue;
                    }

                    return false;

                case (byte)'|' or (byte)'>' when BlockHeaderEnd(source, pos) is >= 0 and var headerEnd:
                    if (TryMatchBlock(source, headerEnd, decoded, out start, out var blockEnd))
                    {
                        length = blockEnd - start;
                        return true;
                    }

                    // In a flow collection, the YAML parser reads the text of a header as a plain scalar. The reader
                    // moves behind the header of a block scalar without lines, so that header is not tried for the
                    // scalar after it.
                    goto default;

                default:
                    if (TryMatchPlainScalar(source, pos, decoded, blanks, out var plainEnd))
                    {
                        start = pos;
                        length = plainEnd - pos;
                        return true;
                    }

                    // A null word at the start of a token is skipped, so a search that starts in front of a null still finds
                    // the scalar behind it.
                    var nullLength = NullWordLength(source[pos..]);
                    if (nullLength > 0)
                    {
                        pos += nullLength;
                        continue;
                    }

                    // A colon in front of a flow indicator is a value indicator in a flow collection. Outside one, it
                    // can start a plain scalar, so it is skipped only after the try.
                    if (source[pos] == (byte)':' && pos + 1 < source.Length && source[pos + 1] is (byte)',' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}')
                    {
                        pos++;
                        continue;
                    }

                    return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether only spaces and indicators are in front of <paramref name="index"/> on its line. An indicator is '-', '?' or
    /// ':' with a space or the start of the line in front of it and a space or a tab behind it. So when an indicator is
    /// directly in front of <paramref name="index"/>, the byte at <paramref name="index"/> must be a space or a tab. In block
    /// context a key can start at such an index, and the YAML parser can start a plain scalar at a tab there. Behind other
    /// text, such as the colon of a key or a tag, a tab is white space in front of a token. In a flow collection a tab is
    /// always white space, but the search cannot tell that it is in one.
    /// </summary>
    internal static bool FollowsIndicatorsOnly(ReadOnlySpan<byte> source, int index)
    {
        var pos = index;
        while (true)
        {
            while (pos > 0 && source[pos - 1] == (byte)' ')
            {
                pos--;
            }

            if (IsLineStart(source, pos))
            {
                return true;
            }

            // A '-', '?' or ':' that is not an indicator is text, such as the key '-' of '-: x' or a document marker.
            if (source[pos - 1] is not ((byte)'-' or (byte)'?' or (byte)':') || (pos == index && source[index] is not ((byte)' ' or (byte)'\t')))
            {
                return false;
            }

            pos--;
            if (!IsLineStart(source, pos) && source[pos - 1] != (byte)' ')
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Whether the text at <paramref name="start"/> is a plain scalar that decodes to <paramref name="decoded"/>. When it is,
    /// the blanks of its text are written into <paramref name="blanks"/>, unless that is empty.
    /// </summary>
    private static bool TryMatchPlainScalar(ReadOnlySpan<byte> source, int start, ReadOnlySpan<byte> decoded, Span<byte> blanks, out int end)
    {
        if (!TryMatchPlain(source, start, decoded, blanks: default, out end) || !CanBePlain(decoded))
        {
            return false;
        }

        // In a flow collection, a colon directly in front of a flow indicator is a value indicator. Outside one, the plain
        // scalar goes on behind the flow indicator. So no plain scalar ends with such a colon.
        if (end < source.Length && source[end - 1] == (byte)':' && source[end] is (byte)',' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}')
        {
            return false;
        }

        // A try that fails can write blanks, so they are written only for the scalar that is found.
        if (!blanks.IsEmpty)
        {
            _ = TryMatchPlain(source, start, blanks, blanks, out _);
        }

        return true;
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

    /// <summary>
    /// Whether a plain scalar can decode to <paramref name="decoded"/>. A '#' after a blank or a line break starts a
    /// comment, so a plain scalar ends before it. A search that starts in front of a null word can meet text that spells
    /// such a value.
    /// </summary>
    private static bool CanBePlain(ReadOnlySpan<byte> decoded)
    {
        var offset = 0;
        while (decoded[offset..].IndexOf((byte)'#') is >= 0 and var index)
        {
            var hash = offset + index;
            if (hash > 0 && decoded[hash - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                return false;
            }

            offset = hash + 1;
        }

        return true;
    }

    private static bool TryMatchPlain(ReadOnlySpan<byte> source, int start, ReadOnlySpan<byte> decoded, Span<byte> blanks, out int end)
    {
        end = start + decoded.Length;
        var prefix = MatchedLength(source[start..], decoded, blanks);
        if (prefix == decoded.Length)
        {
            return IsTokenEnd(source, end);
        }

        // A value on more than one line matches its first line up to the white space before the line break.
        // Without this check, each try at a token that is not the scalar, such as a colon in front of a flow
        // indicator, reads to the end of its line.
        var next = start + prefix;
        while (next < source.Length && source[next] is (byte)' ' or (byte)'\t')
        {
            next++;
        }

        if (next < source.Length && source[next] is not ((byte)'\r' or (byte)'\n'))
        {
            return false;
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

    private static bool TryMatchBlock(ReadOnlySpan<byte> source, int headerEnd, ReadOnlySpan<byte> decoded, out int start, out int end)
    {
        start = 0;
        end = 0;
        var pos = headerEnd + LineBreakLength(source, headerEnd);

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

    internal static bool IsWhiteSpaceOrEnd(ReadOnlySpan<byte> source, int index) =>
        index >= source.Length || source[index] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    /// <summary>Whether <paramref name="index"/> is at column 0 for the reader, which also counts the place after a BOM at the start of the source.</summary>
    internal static bool IsLineStart(ReadOnlySpan<byte> source, int index) =>
        index == 0 || source[index - 1] is (byte)'\r' or (byte)'\n' || (index == 3 && source is [0xEF, 0xBB, 0xBF, ..]);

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
