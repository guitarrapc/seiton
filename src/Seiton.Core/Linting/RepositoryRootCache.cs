namespace Seiton.Core.Linting;

/// <summary>
/// Keeps whether each directory has a <c>.git</c> entry, so that the repository root of the next file in the same
/// directories is found without asking the disk again. Each <see cref="LintEngine"/> owns one for its life, so a
/// <c>.git</c> entry that is created or removed later is not seen. Not thread-safe.
/// </summary>
internal sealed class RepositoryRootCache
{
    private readonly Dictionary<string, bool> _hasGitEntry = new(ActionRefHelpers.FileSystemPathComparer);

    /// <summary>Whether <paramref name="directory"/> has a <c>.git</c> directory or file.</summary>
    internal bool HasGitEntry(string directory)
    {
        if (!_hasGitEntry.TryGetValue(directory, out var hasGitEntry))
        {
            hasGitEntry = ActionRefHelpers.HasGitEntry(directory);
            _hasGitEntry.Add(directory, hasGitEntry);
        }

        return hasGitEntry;
    }
}
