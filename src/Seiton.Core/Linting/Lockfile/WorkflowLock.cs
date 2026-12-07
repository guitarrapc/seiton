using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Seiton.Core.Linting.Lockfile;

internal enum WorkflowLockStatus : byte
{
    /// <summary>
    /// No lockfile concerns the file. Examples are action metadata in a repository without a lockfile, a workflow that
    /// is not in the workflow directory of a repository, and a run with lockfiles off.
    /// </summary>
    NotApplicable,

    /// <summary>A workflow in a repository without a lockfile.</summary>
    NoLockfile,

    /// <summary>A workflow that the lockfile does not list.</summary>
    NotOnboarded,

    /// <summary>A workflow that the lockfile lists. GitHub runs the locked commits.</summary>
    Onboarded,

    /// <summary>
    /// Action metadata in a repository with a lockfile. An onboarded workflow that calls the action needs a lockfile
    /// entry for each ref in it. Other callers run the refs as written.
    /// </summary>
    ActionMetadata,

    /// <summary>A workflow or action metadata in a repository with a lockfile that cannot be used.</summary>
    Unusable,
}

/// <summary>What the lockfile says about one linted file.</summary>
internal readonly struct WorkflowLock
{
    private readonly ActionsLockfilePin[]? _pins;

    private WorkflowLock(WorkflowLockStatus status, string? workflowPath = null, ActionsLockfilePin[]? pins = null)
    {
        Status = status;
        WorkflowPath = workflowPath;
        _pins = pins;
    }

    private WorkflowLock(string? workflowPath, in ActionsLockfileParseResult unusable)
    {
        Status = WorkflowLockStatus.Unusable;
        WorkflowPath = workflowPath;
        Error = unusable.Error;
        VersionError = unusable.VersionError;
    }

    internal WorkflowLockStatus Status { get; }

    /// <summary>Repository-relative path of the workflow. Set only for a workflow of a repository with a lockfile.</summary>
    internal string? WorkflowPath { get; }

    /// <summary>Why the lockfile cannot be used. Set only for <see cref="WorkflowLockStatus.Unusable"/>.</summary>
    internal string? Error { get; }

    /// <summary>Set when the lockfile cannot be used because of a version that needs advice of its own.</summary>
    internal ActionsLockfileVersionError VersionError { get; }

    /// <summary>Whether the lockfile records the ref of a remote action reference.</summary>
    internal bool Covers(ReadOnlySpan<byte> uses) => TryFindPin(uses, out _);

    /// <summary>
    /// Gets the SHA-1 commit that GitHub runs for a step of an onboarded workflow. Returns <c>false</c> when the
    /// lockfile does not cover the step, or covers it with a SHA-256 commit.
    /// </summary>
    internal bool TryGetLockedCommit(ReadOnlySpan<byte> uses, [NotNullWhen(true)] out string? commit)
    {
        commit = Status == WorkflowLockStatus.Onboarded && TryFindPin(uses, out var pin) ? pin.Sha1Commit : null;
        return commit is not null;
    }

    private bool TryFindPin(ReadOnlySpan<byte> uses, out ActionsLockfilePin pin)
    {
        pin = default;
        if (_pins is null || !TryParseActionReference(uses, out var owner, out var repo, out var reference))
        {
            return false;
        }

        for (var i = 0; i < _pins.Length; i++)
        {
            if (_pins[i].Matches(owner, repo, reference))
            {
                pin = _pins[i];
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a lockfile entry can cover the remote action reference at all.</summary>
    internal static bool CanCover(ReadOnlySpan<byte> uses)
    {
        if (!TryParseActionReference(uses, out _, out _, out var reference))
        {
            return false;
        }

        const int MaxStackLength = 256;
        var chars = reference.Length <= MaxStackLength ? stackalloc char[MaxStackLength] : new char[reference.Length];
        return ActionsLockfileParser.IsAcceptedPinRef(chars[..Encoding.UTF8.GetChars(reference, chars)]);
    }

    /// <summary>
    /// Splits <c>owner/repo[/path]@ref</c> for the lookup. The lookup ignores the path, and the check of the rule is
    /// more tolerant. A form such as a second <c>@</c>, a <c>..</c> segment, <c>${</c>, surrounding white space, or a
    /// workflow file must not match the pin of a plain action reference.
    /// </summary>
    private static bool TryParseActionReference(ReadOnlySpan<byte> uses, out ReadOnlySpan<byte> owner, out ReadOnlySpan<byte> repo, out ReadOnlySpan<byte> reference)
    {
        owner = default;
        repo = default;
        reference = default;

        var at = uses.IndexOf((byte)'@');
        Rune.DecodeLastFromUtf8(uses, out var last, out _);
        if (at <= 0 || uses.LastIndexOf((byte)'@') != at || uses.IndexOf("${"u8) >= 0 || Rune.IsWhiteSpace(last))
        {
            return false;
        }

        var actionPath = uses[..at];
        var index = 0;
        foreach (var range in actionPath.Split((byte)'/'))
        {
            var segment = actionPath[range];
            if (!IsNameSegment(segment))
            {
                return false;
            }

            if (index == 0)
            {
                owner = segment;
            }
            else if (index == 1)
            {
                repo = segment;
            }

            index++;
        }

        if (index < 2)
        {
            return false;
        }

        var subPath = actionPath[(owner.Length + 1 + repo.Length)..];
        if (subPath.StartsWith("/.github/workflows/"u8) && (subPath.EndsWith(".yml"u8) || subPath.EndsWith(".yaml"u8)))
        {
            return false;
        }

        reference = uses[(at + 1)..];
        return true;
    }

    private static bool IsNameSegment(ReadOnlySpan<byte> segment)
    {
        foreach (var b in segment)
        {
            if (!char.IsAsciiLetterOrDigit((char)b) && b is not ((byte)'-' or (byte)'_' or (byte)'.'))
            {
                return false;
            }
        }

        return !segment.IsEmpty && !segment.SequenceEqual("."u8) && !segment.SequenceEqual(".."u8);
    }

    /// <summary>Resolves the lock of the workflow at <paramref name="filePath"/> from the lockfile of its repository.</summary>
    internal static WorkflowLock ResolveWorkflow(string filePath, ActionsLockfileStore store)
    {
        var fullPath = ActionRefHelpers.NormalizePath(Path.GetFullPath(filePath));

        // Only files directly in .github/workflows are workflows.
        const string Directory = "/" + ActionsLockfile.WorkflowDirectory;
        var fileNameStart = fullPath.LastIndexOf('/') + 1;
        var rootLength = fileNameStart - Directory.Length;
        if (rootLength < 0
            || !fullPath.AsSpan(rootLength, Directory.Length).Equals(Directory, StringComparison.OrdinalIgnoreCase))
        {
            return default;
        }

        // A root directory keeps its separator.
        var isRootDirectory = rootLength == 0 || (rootLength == 2 && fullPath[1] == ':');
        var repositoryRoot = fullPath[..(isRootDirectory ? rootLength + 1 : rootLength)];
        var typedPath = fullPath[(rootLength + 1)..];
        if (!store.IsRepositoryRoot(repositoryRoot, fullPath) || !store.IsInWorkflowDirectory(repositoryRoot, typedPath))
        {
            return default;
        }

        var result = store.Load(repositoryRoot, out var workflowFileNames);
        if (result == default)
        {
            return new WorkflowLock(WorkflowLockStatus.NoLockfile);
        }

        return ForWorkflow(ActionsLockfileStore.GetWorkflowPath(repositoryRoot, typedPath, workflowFileNames), result);
    }

    /// <summary>Resolves the lock of action metadata in <paramref name="repositoryRoot"/>.</summary>
    internal static WorkflowLock ResolveActionMetadata(string repositoryRoot, ActionsLockfileStore store)
    {
        var result = store.Load(repositoryRoot);
        return result == default ? default : ForActionMetadata(result);
    }

    /// <summary>
    /// Resolves the lock of a file from a lockfile that is given as content. <paramref name="filePath"/> is
    /// repository-relative. Only a path spelled as a file directly in <c>.github/workflows/</c> is a workflow.
    /// </summary>
    internal static WorkflowLock ResolveGiven(string filePath, bool isWorkflow, in ActionsLockfileParseResult lockfile)
    {
        if (!isWorkflow)
        {
            return ForActionMetadata(lockfile);
        }

        const string Directory = ActionsLockfile.WorkflowDirectory;
        var workflowPath = filePath.Replace('\\', '/');
        return workflowPath.StartsWith(Directory, StringComparison.Ordinal) && workflowPath.IndexOf('/', Directory.Length) < 0
            ? ForWorkflow(workflowPath, lockfile)
            : default;
    }

    private static WorkflowLock ForWorkflow(string workflowPath, in ActionsLockfileParseResult result)
    {
        if (result.Lockfile is null)
        {
            return new WorkflowLock(workflowPath, result);
        }

        return result.Lockfile.TryGetWorkflowPins(workflowPath, out var pins)
            ? new WorkflowLock(WorkflowLockStatus.Onboarded, workflowPath, pins)
            : new WorkflowLock(WorkflowLockStatus.NotOnboarded, workflowPath);
    }

    private static WorkflowLock ForActionMetadata(in ActionsLockfileParseResult result)
    {
        return result.Lockfile is null
            ? new WorkflowLock(workflowPath: null, result)
            : new WorkflowLock(WorkflowLockStatus.ActionMetadata, pins: result.Lockfile.AllPins);
    }
}
