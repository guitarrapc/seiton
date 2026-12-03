using System.Buffers.Text;

namespace Seiton.Core.Parsing;

/// <summary>
/// Reads the source text of a quoted YAML scalar: a double-quoted scalar with <c>\</c> escapes,
/// or a single-quoted scalar with a doubled <c>''</c> (parser spec §2.6).
/// </summary>
internal static class QuotedScalarText
{
    /// <summary>
    /// Walks the quoted scalar that opens at <paramref name="quote"/> and compares what it decodes
    /// to with <paramref name="decoded"/>. The decoded bytes come from the YAML parser, so a
    /// spelling this walk does not understand fails the comparison instead of producing a wrong
    /// location.
    /// </summary>
    public static bool TryMatch(ReadOnlySpan<byte> source, int quote, ReadOnlySpan<byte> decoded, out int closingQuote) =>
        TryMatch(source, quote, decoded, decodedIndex: -1, out closingQuote, out _);

    /// <summary>
    /// The same walk, and also the offset in <paramref name="source"/> where the byte at
    /// <paramref name="decodedIndex"/> of the decoded value is written. An index inside the bytes
    /// of one escape or one folded line break gives the start of that escape or break. The length
    /// of the decoded value gives the closing quote.
    /// </summary>
    public static bool TryMatch(ReadOnlySpan<byte> source, int quote, ReadOnlySpan<byte> decoded, int decodedIndex, out int closingQuote, out int sourceOffset)
    {
        closingQuote = 0;
        sourceOffset = -1;
        var quoteChar = source[quote];
        var doubleQuoted = quoteChar == (byte)'"';
        Span<byte> escaped = stackalloc byte[4];
        var i = quote + 1;
        var j = 0;
        while (i < source.Length)
        {
            var b = source[i];
            if (b == quoteChar)
            {
                if (doubleQuoted || i + 1 >= source.Length || source[i + 1] != quoteChar)
                {
                    closingQuote = i;
                    if (sourceOffset < 0)
                    {
                        sourceOffset = i;
                    }

                    return j == decoded.Length;
                }

                // '' is one quote.
                if (j >= decoded.Length || decoded[j] != quoteChar)
                {
                    return false;
                }

                if (j == decodedIndex)
                {
                    sourceOffset = i;
                }

                i += 2;
                j++;
                continue;
            }

            if (b == (byte)'\\' && doubleQuoted)
            {
                if (i + 1 >= source.Length)
                {
                    return false;
                }

                if (source[i + 1] is (byte)'\n' or (byte)'\r')
                {
                    // An escaped line break joins the lines: the break and the next line's indent
                    // vanish. When empty lines follow, the YAML parser keeps a line feed for each
                    // of them and one more for the escaped break (YAML 1.2 keeps none for the
                    // escaped break, and the match follows the parser).
                    var escapedBreak = i;
                    var emptyLines = 0;
                    i++;
                    i += ScalarSourceText.LineBreakLength(source, i);
                    while (true)
                    {
                        while (i < source.Length && source[i] is (byte)' ' or (byte)'\t')
                        {
                            i++;
                        }

                        if (i >= source.Length || source[i] is not ((byte)'\n' or (byte)'\r'))
                        {
                            break;
                        }

                        var emptyLineBreak = ScalarSourceText.LineBreakLength(decoded, j);
                        if (emptyLineBreak == 0)
                        {
                            return false;
                        }

                        if (decodedIndex >= j && decodedIndex < j + emptyLineBreak)
                        {
                            sourceOffset = i;
                        }

                        j += emptyLineBreak;
                        emptyLines++;
                        i += ScalarSourceText.LineBreakLength(source, i);
                    }

                    if (emptyLines > 0)
                    {
                        var keptBreak = ScalarSourceText.LineBreakLength(decoded, j);
                        if (keptBreak == 0)
                        {
                            return false;
                        }

                        if (decodedIndex >= j && decodedIndex < j + keptBreak)
                        {
                            sourceOffset = escapedBreak;
                        }

                        j += keptBreak;
                    }

                    continue;
                }

                if (!TryDecodeEscape(source, i + 1, escaped, out var consumed, out var written)
                    || !decoded[j..].StartsWith(escaped[..written]))
                {
                    return false;
                }

                if (decodedIndex >= j && decodedIndex < j + written)
                {
                    sourceOffset = i;
                }

                i += 1 + consumed;
                j += written;
                continue;
            }

            if (b is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r')
            {
                var runEnd = i;
                var lineBreaks = 0;
                while (runEnd < source.Length && source[runEnd] is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r')
                {
                    var lineBreak = ScalarSourceText.LineBreakLength(source, runEnd);
                    if (lineBreak > 0)
                    {
                        lineBreaks++;
                    }

                    runEnd += Math.Max(lineBreak, 1);
                }

                if (lineBreaks == 0)
                {
                    if (!decoded[j..].StartsWith(source[i..runEnd]))
                    {
                        return false;
                    }

                    if (decodedIndex >= j && decodedIndex < j + (runEnd - i))
                    {
                        sourceOffset = i + (decodedIndex - j);
                    }

                    j += runEnd - i;
                    i = runEnd;
                    continue;
                }

                // Line folding: one break is a space, n breaks are n - 1 line breaks. White space
                // around the breaks is dropped.
                var foldedLength = 1;
                if (lineBreaks == 1)
                {
                    if (j >= decoded.Length || decoded[j] != (byte)' ')
                    {
                        return false;
                    }
                }
                else if (ScalarSourceText.CountLineBreaks(decoded[j..], lineBreaks - 1, out foldedLength) != lineBreaks - 1)
                {
                    return false;
                }

                if (decodedIndex >= j && decodedIndex < j + foldedLength)
                {
                    sourceOffset = source[i..runEnd].IndexOfAny((byte)'\n', (byte)'\r') + i;
                }

                j += foldedLength;
                i = runEnd;
                continue;
            }

            if (j >= decoded.Length || decoded[j] != b)
            {
                return false;
            }

            if (j == decodedIndex)
            {
                sourceOffset = i;
            }

            i++;
            j++;
        }

        return false;
    }

    /// <summary>
    /// Decodes the double-quoted escape whose character after the backslash is at
    /// <paramref name="index"/> (YAML 1.2 §5.7) into UTF-8. <c>\'</c> is not in YAML 1.2,
    /// but VYaml reads it as <c>'</c>, so it is here too.
    /// </summary>
    private static bool TryDecodeEscape(ReadOnlySpan<byte> source, int index, Span<byte> destination, out int consumed, out int written)
    {
        consumed = 1;
        written = 1;
        var codePoint = source[index] switch
        {
            (byte)'0' => 0x00,
            (byte)'a' => 0x07,
            (byte)'b' => 0x08,
            (byte)'t' or (byte)'\t' => 0x09,
            (byte)'n' => 0x0A,
            (byte)'v' => 0x0B,
            (byte)'f' => 0x0C,
            (byte)'r' => 0x0D,
            (byte)'e' => 0x1B,
            (byte)' ' => 0x20,
            (byte)'"' => 0x22,
            (byte)'\'' => 0x27,
            (byte)'/' => 0x2F,
            (byte)'\\' => 0x5C,
            (byte)'N' => 0x85,
            (byte)'_' => 0xA0,
            (byte)'L' => 0x2028,
            (byte)'P' => 0x2029,
            _ => -1,
        };

        if (codePoint < 0)
        {
            var digits = source[index] switch
            {
                (byte)'x' => 2,
                (byte)'u' => 4,
                (byte)'U' => 8,
                _ => 0,
            };

            if (digits == 0
                || source.Length - (index + 1) < digits
                || !Utf8Parser.TryParse(source.Slice(index + 1, digits), out uint parsed, out var parsedLength, 'x')
                || parsedLength != digits)
            {
                return false;
            }

            codePoint = (int)parsed;
            consumed = 1 + digits;

            // Two \u escapes can spell one character as a surrogate pair.
            var low = index + consumed;
            if (digits == 4
                && char.IsHighSurrogate((char)parsed)
                && source.Length - low >= 6
                && source[low] == (byte)'\\'
                && source[low + 1] == (byte)'u'
                && Utf8Parser.TryParse(source.Slice(low + 2, 4), out uint lowParsed, out var lowLength, 'x')
                && lowLength == 4
                && char.IsLowSurrogate((char)lowParsed))
            {
                codePoint = char.ConvertToUtf32((char)parsed, (char)lowParsed);
                consumed += 6;
            }
        }

        return System.Text.Rune.TryCreate(codePoint, out var rune) && rune.TryEncodeToUtf8(destination, out written);
    }
}
