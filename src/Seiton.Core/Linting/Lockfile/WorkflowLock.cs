namespace Seiton.Core.Linting.Lockfile;

internal enum WorkflowLockStatus : byte
{
    /// <summary>A lockfile cannot apply: not a workflow on disk, or GitHub Enterprise Server.</summary>
    NotApplicable,

    /// <summary>The repository has no lockfile.</summary>
    NoLockfile,

    /// <summary>The repository has a lockfile that does not list the workflow.</summary>
    NotOnboarded,

    /// <summary>The workflow is onboarded. GitHub runs the locked commits.</summary>
    Onboarded,

    /// <summary>A lockfile exists but cannot be used, so it is unknown whether the workflow is onboarded.</summary>
    Unusable,
}

/// <summary>What the lockfile says about one workflow.</summary>
internal readonly struct WorkflowLock
{
    private readonly ActionsLockfilePin[]? _pins;

    private WorkflowLock(WorkflowLockStatus status, string workflowPath, ActionsLockfilePin[]? pins = null, string? error = null)
    {
        Status = status;
        WorkflowPath = workflowPath;
        _pins = pins;
        Error = error;
    }

    internal WorkflowLockStatus Status { get; }

    /// <summary>Repository-relative path of the workflow. Null only for <see cref="WorkflowLockStatus.NotApplicable"/>.</summary>
    internal string? WorkflowPath { get; }

    /// <summary>Why the lockfile cannot be used. Set only for <see cref="WorkflowLockStatus.Unusable"/>.</summary>
    internal string? Error { get; }

    /// <summary>Whether a remote action reference of a step runs the commit that the lockfile records.</summary>
    internal bool Covers(ReadOnlySpan<byte> actionPath, ReadOnlySpan<byte> reference)
    {
        if (_pins is null || !ActionRefHelpers.TryParseOwnerRepoSegments(actionPath, out var owner, out var repo))
        {
            return false;
        }

        for (var i = 0; i < _pins.Length; i++)
        {
            if (_pins[i].Matches(owner, repo, reference))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Resolves the lock of the workflow at <paramref name="filePath"/> from the lockfile of its repository.</summary>
    internal static WorkflowLock Resolve(string filePath, string repositoryRoot, ActionsLockfileStore store)
    {
        // The root may come from the text of the path, so both must be in the same form.
        repositoryRoot = ActionRefHelpers.NormalizePath(Path.GetFullPath(repositoryRoot)).TrimEnd('/');
        var fullPath = ActionRefHelpers.NormalizePath(Path.GetFullPath(filePath));
        if (fullPath.Length <= repositoryRoot.Length + 1
            || fullPath[repositoryRoot.Length] != '/'
            || !ActionRefHelpers.FileSystemPathComparer.Equals(fullPath[..repositoryRoot.Length], repositoryRoot))
        {
            return default;
        }

        // Only files directly in .github/workflows are workflows.
        const string WorkflowDirectory = ".github/workflows/";
        var workflowPath = fullPath[(repositoryRoot.Length + 1)..];
        if (!workflowPath.StartsWith(WorkflowDirectory, StringComparison.Ordinal)
            || workflowPath.IndexOf('/', WorkflowDirectory.Length) >= 0)
        {
            return default;
        }

        var (lockfile, error) = store.Load(repositoryRoot);
        if (error is not null)
        {
            return new WorkflowLock(WorkflowLockStatus.Unusable, workflowPath, error: error);
        }

        if (lockfile is null)
        {
            return new WorkflowLock(WorkflowLockStatus.NoLockfile, workflowPath);
        }

        return lockfile.TryGetWorkflowPins(workflowPath, out var pins)
            ? new WorkflowLock(WorkflowLockStatus.Onboarded, workflowPath, pins)
            : new WorkflowLock(WorkflowLockStatus.NotOnboarded, workflowPath);
    }
}
