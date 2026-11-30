namespace Seiton.Core.Linting.Lockfile;

/// <summary>
/// Reads lockfiles from disk. All file access for the lockfile is here.
/// Keeps one parsed lockfile per repository root and reads it again when the file changes.
/// Not thread-safe: each <see cref="LintEngine"/> owns one.
/// </summary>
internal sealed class ActionsLockfileStore
{
    private readonly Dictionary<string, Entry> _entries = new(ActionRefHelpers.FileSystemPathComparer);

    /// <summary>Loads the lockfile of a repository. Both members of the result are null when it has none.</summary>
    internal ActionsLockfileParseResult Load(string repositoryRoot)
    {
        var file = new FileInfo(Path.Combine(repositoryRoot, ActionsLockfile.RelativePath));
        if (!file.Exists)
        {
            _entries.Remove(repositoryRoot);
            return default;
        }

        if (_entries.TryGetValue(repositoryRoot, out var entry)
            && entry.Length == file.Length
            && entry.LastWriteTimeUtc == file.LastWriteTimeUtc)
        {
            return entry.Result;
        }

        var result = Read(repositoryRoot, file);
        _entries[repositoryRoot] = new Entry(file.Length, file.LastWriteTimeUtc, result);
        return result;
    }

    private static ActionsLockfileParseResult Read(string repositoryRoot, FileInfo file)
    {
        // Same containment policy as self-repository references: the path must not leave the repository.
        if (ActionRefHelpers.NormalizeFullPath(repositoryRoot, "$/" + ActionsLockfile.RelativePath) is null)
        {
            return new ActionsLockfileParseResult(null, "path goes through a symbolic link or another reparse point");
        }

        if (file.Length > ActionsLockfileParser.MaxUtf8Bytes)
        {
            return new ActionsLockfileParseResult(null, $"file exceeds {ActionsLockfileParser.MaxUtf8Bytes} bytes");
        }

        try
        {
            return ActionsLockfileParser.Parse(File.ReadAllBytes(file.FullName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ActionsLockfileParseResult(null, $"file cannot be read ({ex.GetType().Name})");
        }
    }

    private readonly record struct Entry(long Length, DateTime LastWriteTimeUtc, ActionsLockfileParseResult Result);
}
