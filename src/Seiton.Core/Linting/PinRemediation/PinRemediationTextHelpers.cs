namespace Seiton.Core.Linting.PinRemediation;

public static class PinRemediationTextHelpers
{
    internal static bool ContainsExact(IReadOnlyList<string> values, ReadOnlySpan<char> target)
    {
        var count = values.Count;
        for (var i = 0; i < count; i++)
        {
            if (values[i] is { } value && target.SequenceEqual(value.AsSpan()))
            {
                return true;
            }
        }

        return false;
    }

    public static string AppendHelp(string? originalHelp, string skipReason)
    {
        if (string.IsNullOrWhiteSpace(originalHelp))
        {
            return skipReason;
        }

        if (string.Equals(originalHelp, skipReason, StringComparison.Ordinal))
        {
            return originalHelp;
        }

        return string.Concat(originalHelp, "\n", skipReason);
    }
}
