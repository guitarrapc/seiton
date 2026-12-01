using System.Collections.Concurrent;
using Seiton.Core.Parsing;

namespace Seiton.Core.Linting.PinRemediation;

/// <summary>Structured keys for pin-related diagnostics (<c>unpinned-uses</c>, <c>unpinned-image</c>).</summary>
public static class PinDiagnosticMetadata
{
    public const string UsesRefKey = "uses-ref";

    public const string ImageRefKey = "image-ref";

    public const string LockfileWorkflowKey = "lockfile-workflow";

    /// <summary>
    /// Dedupes metadata objects for repeated identical refs (common in workflows). Thread-safe; unbounded per process.
    /// </summary>
    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> UsesRefCache =
        new(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> ImageRefCache =
        new(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> LockfileCache =
        new(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<(string UsesRef, string WorkflowPath), IReadOnlyDictionary<string, string>> UsesRefAndLockfileCache = new();

    /// <summary>Creates or retrieves a cached metadata dictionary for the given <c>uses</c> reference string.</summary>
    public static IReadOnlyDictionary<string, string> ForUsesRef(string usesRef) =>
        UsesRefCache.GetOrAdd(usesRef, static ur => new SingleEntryReadOnlyDictionary(UsesRefKey, ur));

    /// <summary>Creates or retrieves a cached metadata dictionary for the given image reference string.</summary>
    public static IReadOnlyDictionary<string, string> ForImageRef(string imageRef) =>
        ImageRefCache.GetOrAdd(imageRef, static ir => new SingleEntryReadOnlyDictionary(ImageRefKey, ir));

    /// <summary>
    /// Creates or retrieves cached metadata for a reference that only the workflow dependency lockfile can fix.
    /// <paramref name="workflowPath"/> is the repository-relative path of the workflow to lock.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ForLockfile(string workflowPath) =>
        LockfileCache.GetOrAdd(workflowPath, static path => new SingleEntryReadOnlyDictionary(LockfileWorkflowKey, path));

    /// <summary>
    /// Creates or retrieves cached metadata for a reference that either pinning or the workflow dependency lockfile can fix.
    /// <paramref name="workflowPath"/> is the repository-relative path of the workflow to lock, or empty when the
    /// repository has no lockfile.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ForUsesRefAndLockfile(string usesRef, string workflowPath) =>
        UsesRefAndLockfileCache.GetOrAdd((usesRef, workflowPath), static key => new Dictionary<string, string>(2, StringComparer.Ordinal)
        {
            [UsesRefKey] = key.UsesRef,
            [LockfileWorkflowKey] = key.WorkflowPath,
        }.AsReadOnly());

    /// <summary>
    /// Extracts the repository-relative path of the workflow to lock. Empty when the repository has no lockfile.
    /// The path is not escaped for a shell.
    /// </summary>
    public static bool TryGetLockfileWorkflow(in Diagnostic diagnostic, out string workflowPath)
    {
        if (diagnostic.Metadata is not null && diagnostic.Metadata.TryGetValue(LockfileWorkflowKey, out var value))
        {
            workflowPath = value;
            return true;
        }

        workflowPath = string.Empty;
        return false;
    }

    /// <summary>Extracts the <c>uses-ref</c> value from a diagnostic's metadata.</summary>
    public static bool TryGetUsesRef(in Diagnostic diagnostic, out string usesRef) =>
        TryGet(diagnostic.Metadata, UsesRefKey, out usesRef);

    /// <summary>Extracts the <c>image-ref</c> value from a diagnostic's metadata.</summary>
    public static bool TryGetImageRef(in Diagnostic diagnostic, out string imageRef) =>
        TryGet(diagnostic.Metadata, ImageRefKey, out imageRef);

    private static bool TryGet(IReadOnlyDictionary<string, string>? metadata, string key, out string value)
    {
        if (metadata is not null && metadata.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v))
        {
            value = v;
            return true;
        }

        value = string.Empty;
        return false;
    }
}
