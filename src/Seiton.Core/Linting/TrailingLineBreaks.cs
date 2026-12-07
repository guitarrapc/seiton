namespace Seiton.Core.Linting;

/// <summary>
/// GitHub trims the trailing line breaks of <c>if:</c> and <c>runs-on:</c> values in a workflow file
/// before it reads them, so <c>if: |</c> with <c>${{ false }}</c> skips the job (verified on GitHub
/// 2026-12-07). The runner does not trim the <c>if:</c> of a composite step in <c>action.yml</c>.
/// </summary>
internal static class TrailingLineBreaks
{
    /// <summary>
    /// Returns <paramref name="value"/> without its trailing line breaks. Blanks on a line that holds
    /// nothing else go with them: in a block scalar they are the indentation of an empty line. Blanks
    /// after the last text stay, because they are part of the value that GitHub reads.
    /// </summary>
    internal static ReadOnlySpan<byte> Trim(ReadOnlySpan<byte> value)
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

            end = start;
        }

        return value[..end];
    }
}
