namespace Seiton.Commands;

internal static class DiagnosticsIgnoreFilter
{
    /// <returns>
    /// True when any pattern is found as a substring in <paramref name="message"/>, or is equal to the whole
    /// <paramref name="ruleId"/> (both case-insensitive, ordinal).
    /// </returns>
    internal static bool IsIgnored(ReadOnlySpan<string> patterns, string message, string? ruleId)
    {
        for (var i = 0; i < patterns.Length; i++)
        {
            var pattern = patterns[i];
            if (string.IsNullOrWhiteSpace(pattern))
                continue;
            if (message.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(pattern, ruleId, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
