using System.Text;
using Seiton.Core.Parsing;

namespace Seiton.Core.Linting;

/// <summary>
/// Resolves local action metadata (outputs) for building step context types.
/// Caches parsed metadata across calls within a single workflow.
/// </summary>
internal sealed class LocalActionOutputResolver
{
    private readonly string _workflowDirectory;
    private readonly string? _repositoryRoot;
    private readonly string? _githubDirectoryRoot;
    private readonly Dictionary<string, string[]?> _cache = new(ActionRefHelpers.FileSystemPathComparer);

    public LocalActionOutputResolver(string workflowFilePath)
        : this(workflowFilePath, ActionRefHelpers.TryGetRepositoryRoot(ActionRefHelpers.NormalizePath(workflowFilePath), out var repositoryRoot) ? repositoryRoot : null)
    {
    }

    /// <param name="repositoryRoot">The repository root of the workflow, or null when it has none.</param>
    public LocalActionOutputResolver(string workflowFilePath, string? repositoryRoot)
    {
        _workflowDirectory = ActionRefHelpers.NormalizePath(Path.GetDirectoryName(workflowFilePath) ?? string.Empty);
        var normalizedWorkflowPath = ActionRefHelpers.NormalizePath(workflowFilePath);
        _repositoryRoot = repositoryRoot;
        _githubDirectoryRoot = ActionRefHelpers.TryGetGithubDirectoryRoot(normalizedWorkflowPath, out var githubDirectoryRoot)
            ? githubDirectoryRoot
            : null;
    }

    /// <summary>
    /// Given a local action uses reference (e.g. "./.github/actions/my-action" or "$/.github/actions/my-action"), returns the output names
    /// declared in the action metadata, or null if the action cannot be resolved.
    /// </summary>
    public string[]? ResolveOutputNames(ReadOnlySpan<byte> usesValue)
    {
        if (!ActionRefHelpers.IsLocalActionUses(usesValue))
        {
            return null;
        }

        if (usesValue.IndexOf((byte)'@') >= 0)
        {
            return null;
        }

        var relativePath = ActionRefHelpers.NormalizePath(DecodeUtf8(usesValue));

        if (_cache.TryGetValue(relativePath, out var cached))
        {
            return cached;
        }

        // The bound depends on the prefix, so check it before the cache that all prefixes share by full path.
        var resolvedPath = ResolveWithinBound(relativePath);
        if (resolvedPath is null)
        {
            _cache[relativePath] = null;
            return null;
        }

        if (_cache.TryGetValue(resolvedPath, out cached))
        {
            _cache[relativePath] = cached;
            return cached;
        }

        var result = Parse(resolvedPath);
        _cache[relativePath] = result;
        _cache[resolvedPath] = result;
        return result;
    }

    /// <summary>Returns the full path of <paramref name="relativePath"/>, or null when it is outside the bound of its prefix.</summary>
    private string? ResolveWithinBound(string relativePath)
    {
        var baseDirectory = ResolveLocalReferenceBaseDirectory(relativePath);
        if (string.IsNullOrEmpty(baseDirectory))
        {
            return null;
        }

        var resolvedPath = ActionRefHelpers.NormalizeFullPath(baseDirectory, relativePath);
        if (resolvedPath is null)
        {
            return null;
        }

        // Guard against path traversal. The bound of $/ is the repository root that it starts from.
        // ../ starts at this file's directory. The bound of ./ and ../ is the root that ./ starts from, because a ../ path can leave the file's directory and still stay in the repository.
        var isSelfRepository = relativePath.StartsWith("$/", StringComparison.Ordinal);
        var traversalBase = isSelfRepository
            ? baseDirectory
            : ActionRefHelpers.SelectLocalReferenceRoot(_githubDirectoryRoot, _repositoryRoot) ?? baseDirectory;
        var relativeToBase = Path.GetRelativePath(traversalBase, resolvedPath);
        var isTraversal = string.Equals(relativeToBase, "..", StringComparison.Ordinal)
            || relativeToBase.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || relativeToBase.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal);
        if (isTraversal || Path.IsPathRooted(relativeToBase))
        {
            return null;
        }

        // A './' or '../' path accepts a link that stays inside the bound, but not one that leads outside.
        // Check the directory before FindActionYaml touches the disk, then the metadata file, which can be a link itself.
        if (!isSelfRepository
            && (ActionRefHelpers.HasLinkOutside(traversalBase, resolvedPath)
                || (FindActionYaml(resolvedPath) is { } metadataPath && ActionRefHelpers.HasLinkOutside(traversalBase, metadataPath))))
        {
            return null;
        }

        // NormalizeFullPath checks a $/ path up to the directory. The metadata file in it can be a reparse point too.
        if (isSelfRepository
            && FindActionYaml(resolvedPath) is { } actionYamlPath
            && ActionRefHelpers.IsReparsePointFile(actionYamlPath))
        {
            return null;
        }

        return resolvedPath;
    }

    private static string[]? Parse(string resolvedPath)
    {
        var actionYamlPath = FindActionYaml(resolvedPath);
        if (actionYamlPath is null)
        {
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(actionYamlPath);
        }
        catch
        {
            return null;
        }

        using var parseHandle = WorkflowParser.Parse(bytes, actionYamlPath);
        if (parseHandle.HasFatalError || parseHandle.ActionMetadataNode is null)
        {
            return null;
        }

        var outputs = parseHandle.ActionMetadata.Outputs;
        if (!outputs.HasValue || outputs.Count == 0)
        {
            return [];
        }

        var names = new string[outputs.Count];
        var idx = 0;
        foreach (var kv in outputs)
        {
            names[idx++] = Encoding.UTF8.GetString(kv.Key.Slice.AsSpan(bytes));
        }

        return names;
    }

    private static string? FindActionYaml(string resolvedPath)
    {
        if (File.Exists(resolvedPath))
        {
            var fileName = Path.GetFileName(resolvedPath);
            if (fileName.Equals("action.yml", StringComparison.OrdinalIgnoreCase)
                || fileName.Equals("action.yaml", StringComparison.OrdinalIgnoreCase))
            {
                return resolvedPath;
            }
        }

        if (Directory.Exists(resolvedPath))
        {
            var yml = Path.Combine(resolvedPath, "action.yml");
            if (File.Exists(yml))
            {
                return ActionRefHelpers.NormalizePath(yml);
            }

            var yaml = Path.Combine(resolvedPath, "action.yaml");
            if (File.Exists(yaml))
            {
                return ActionRefHelpers.NormalizePath(yaml);
            }
        }

        return null;
    }

    private string ResolveLocalReferenceBaseDirectory(string localPath)
    {
        if (string.IsNullOrEmpty(_workflowDirectory))
        {
            return string.Empty;
        }

        if (localPath.StartsWith("$/", StringComparison.Ordinal))
        {
            return _repositoryRoot ?? string.Empty;
        }

        // ./ starts at the repository root and not at this file's directory, also in a composite action.
        if (localPath.StartsWith("./", StringComparison.Ordinal))
        {
            return ActionRefHelpers.SelectLocalReferenceRoot(_githubDirectoryRoot, _repositoryRoot) ?? _workflowDirectory;
        }

        return _workflowDirectory;
    }

    private static string DecodeUtf8(ReadOnlySpan<byte> utf8)
    {
        return Encoding.UTF8.GetString(utf8);
    }
}
