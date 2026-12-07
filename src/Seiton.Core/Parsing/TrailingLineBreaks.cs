namespace Seiton.Core.Parsing;

/// <summary>
/// GitHub reads workflow <c>if:</c> and <c>runs-on:</c> without trailing line breaks.
/// The runner keeps them in a composite step's <c>if:</c>.
/// </summary>
internal static class TrailingLineBreaks
{
    /// <summary>
    /// Returns <paramref name="value"/> without its trailing line breaks. Blanks on a line that holds
    /// nothing else go with them: in a block scalar they are the indentation of an empty line. Blanks
    /// after the last text stay, because they are part of the value that GitHub reads.
    /// </summary>
    internal static ReadOnlySpan<byte> Trim(ReadOnlySpan<byte> value, int maxBlankLineIndent = int.MaxValue)
    {
        var end = value.Length;
        while (end > 0)
        {
            var last = value[end - 1];
            if (last is (byte)'\n' or (byte)'\r')
            {
                end--;
                continue;
            }

            if (last is not ((byte)' ' or (byte)'\t'))
            {
                break;
            }

            var start = end - 1;
            while (start > 0 && value[start - 1] is (byte)' ' or (byte)'\t')
            {
                start--;
            }

            if (start == 0 || value[start - 1] is not ((byte)'\n' or (byte)'\r'))
            {
                break;
            }

            // YAML strip chomping keeps spaces beyond the block indentation and literal tabs.
            if (maxBlankLineIndent != int.MaxValue
                && (end - start > maxBlankLineIndent || value[start..end].Contains((byte)'\t')))
            {
                break;
            }

            end = start;
        }

        return value[..end];
    }
}
