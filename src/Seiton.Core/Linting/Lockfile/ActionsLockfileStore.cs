namespace Seiton.Core.Linting.Lockfile;

/// <summary>
/// Reads lockfiles and their directories from disk. Keeps one parsed lockfile per repository root and
/// reads it again when the file changes. Not thread-safe: each <see cref="LintEngine"/> owns one.
/// </summary>
internal sealed class ActionsLockfileStore
{
    private readonly RepositoryRootCache _repositoryRoots;
    private readonly Dictionary<string, LockfileEntry> _lockfiles = new(ActionRefHelpers.FileSystemPathComparer);
    private readonly Dictionary<string, DirectoryEntry> _workflowDirectories = new(ActionRefHelpers.FileSystemPathComparer);
    private readonly Dictionary<string, bool> _hasExactWorkflowDirectory = new(ActionRefHelpers.FileSystemPathComparer);

    internal ActionsLockfileStore(RepositoryRootCache repositoryRoots)
    {
        _repositoryRoots = repositoryRoots;
    }

    /// <summary>Whether <paramref name="directory"/>, which contains the <c>.github</c> directory of the file, is the repository root.</summary>
    internal bool IsRepositoryRoot(string directory, string filePath)
    {
        return _repositoryRoots.HasGitEntry(directory)
            || (ActionRefHelpers.TryGetRepositoryRoot(filePath, _repositoryRoots, out var root)
                && ActionRefHelpers.FileSystemPathComparer.Equals(root, directory));
    }

    /// <summary>
    /// Whether a path that is spelled like a path in <c>.github/workflows</c>, ignoring case, is in that directory.
    /// GitHub compares paths case-sensitively, but a file system that ignores case opens the file under any spelling.
    /// Which file systems do so depends on the volume and not only on the operating system.
    /// </summary>
    internal bool IsInWorkflowDirectory(string repositoryRoot, string typedPath)
    {
        var isExact = typedPath.StartsWith(ActionsLockfile.WorkflowDirectory, StringComparison.Ordinal);
        try
        {
            // A directory with exactly the other spelling is another directory.
            var isSameDirectory = isExact
                || (File.Exists(Path.Combine(repositoryRoot, typedPath))
                    && !HasExactName(repositoryRoot, typedPath[..ActionsLockfile.WorkflowDirectory.Length]));
            return isSameDirectory && HasExactWorkflowDirectory(repositoryRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return isExact;
        }
    }

    /// <summary>Gets the repository-relative path of a file in <c>.github/workflows</c> with the name on disk.</summary>
    /// <param name="workflowFileNames">The names that <see cref="Load(string, out string[])"/> listed for this file.</param>
    internal static string GetWorkflowPath(string repositoryRoot, string typedPath, string[]? workflowFileNames)
    {
        var typedName = typedPath[ActionsLockfile.WorkflowDirectory.Length..];
        var name = typedName;

        // A name that is on the list as typed needs no look at the disk.
        if (workflowFileNames is not null
            && Array.IndexOf(workflowFileNames, typedName) < 0
            && File.Exists(Path.Combine(repositoryRoot, typedPath)))
        {
            name = Array.Find(workflowFileNames, fileName => fileName.Equals(typedName, StringComparison.OrdinalIgnoreCase)) ?? typedName;
        }

        return ActionsLockfile.WorkflowDirectory + name;
    }

    /// <summary>Loads the lockfile of a repository. The result is default when it has none.</summary>
    internal ActionsLockfileParseResult Load(string repositoryRoot) => Load(repositoryRoot, out _);

    /// <summary>Loads the lockfile of a repository. The result is default when it has none.</summary>
    /// <param name="workflowFileNames">
    /// The names of the files in <c>.github/workflows</c> when the result is not default, or null when they cannot be listed.
    /// </param>
    internal ActionsLockfileParseResult Load(string repositoryRoot, out string[]? workflowFileNames)
    {
        workflowFileNames = null;
        var file = new FileInfo(Path.Combine(repositoryRoot, ActionsLockfile.RelativePath));
        if (!file.Exists)
        {
            return default;
        }

        var directory = GetWorkflowDirectory(repositoryRoot);
        if (directory is { HasLockfile: false })
        {
            return default;
        }

        workflowFileNames = directory?.FileNames;

        if (_lockfiles.TryGetValue(repositoryRoot, out var entry)
            && entry.Length == file.Length
            && entry.LastWriteTimeUtc == file.LastWriteTimeUtc)
        {
            return entry.Result;
        }

        // Only the content decides a parse result. A path or read error can end without a change of the file.
        if (TryRead(repositoryRoot, file, out var utf8Yaml) is { } error)
        {
            return new ActionsLockfileParseResult(null, error);
        }

        var result = ActionsLockfileParser.Parse(utf8Yaml);
        _lockfiles[repositoryRoot] = new LockfileEntry(file.Length, file.LastWriteTimeUtc, result);
        return result;
    }

    private static string? TryRead(string repositoryRoot, FileInfo file, out byte[] utf8Yaml)
    {
        utf8Yaml = [];

        // Same containment policy as self-repository references: the path must not leave the repository.
        if (ActionRefHelpers.NormalizeFullPath(repositoryRoot, "$/" + ActionsLockfile.RelativePath) is null)
        {
            return "path goes through a symbolic link or another reparse point";
        }

        if (file.Length > ActionsLockfileParser.MaxUtf8Bytes)
        {
            return $"file exceeds {ActionsLockfileParser.MaxUtf8Bytes} bytes";
        }

        try
        {
            utf8Yaml = File.ReadAllBytes(file.FullName);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"file cannot be read ({ex.GetType().Name})";
        }
    }

    // Kept, so that the directories are not listed again for each workflow.
    private bool HasExactWorkflowDirectory(string repositoryRoot)
    {
        if (!_hasExactWorkflowDirectory.TryGetValue(repositoryRoot, out var isExact))
        {
            // Content that is not on disk can belong to a directory that does not exist yet.
            isExact = !Directory.Exists(Path.Combine(repositoryRoot, ActionsLockfile.WorkflowDirectory))
                || HasExactName(repositoryRoot, ActionsLockfile.WorkflowDirectory);
            _hasExactWorkflowDirectory.Add(repositoryRoot, isExact);
        }

        return isExact;
    }

    private DirectoryEntry? GetWorkflowDirectory(string repositoryRoot)
    {
        var path = Path.Combine(repositoryRoot, ActionsLockfile.WorkflowDirectory);
        try
        {
            var lastWriteTimeUtc = Directory.GetLastWriteTimeUtc(path);
            if (_workflowDirectories.TryGetValue(repositoryRoot, out var entry) && entry.LastWriteTimeUtc == lastWriteTimeUtc)
            {
                return entry;
            }

            var names = Array.ConvertAll(new DirectoryInfo(path).GetFiles(), static file => file.Name);
            var hasLockfile = Array.Exists(names, static name => name == ActionsLockfile.FileName)
                && HasExactName(repositoryRoot, ActionsLockfile.WorkflowDirectory);
            entry = new DirectoryEntry(lastWriteTimeUtc, names, hasLockfile);
            _workflowDirectories[repositoryRoot] = entry;
            return entry;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Whether each segment of a relative directory path has exactly this name on disk.</summary>
    private static bool HasExactName(string root, string relativeDirectory)
    {
        var current = root;
        foreach (var segment in relativeDirectory.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Array.Exists(new DirectoryInfo(current).GetDirectories(segment), child => child.Name == segment))
            {
                return false;
            }

            current = Path.Combine(current, segment);
        }

        return true;
    }

    private readonly record struct LockfileEntry(long Length, DateTime LastWriteTimeUtc, ActionsLockfileParseResult Result);

    private sealed record DirectoryEntry(DateTime LastWriteTimeUtc, string[] FileNames, bool HasLockfile);
}
