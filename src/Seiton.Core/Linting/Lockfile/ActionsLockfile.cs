using static Seiton.Core.Parsing.SpanHelpers;

namespace Seiton.Core.Linting.Lockfile;

/// <summary>
/// A validated workflow dependency lockfile (<c>.github/workflows/actions.lock</c>).
/// Holds only what lint needs: the pins that are locked for each onboarded workflow.
/// </summary>
internal sealed class ActionsLockfile
{
    /// <summary>Repository-relative path of the lockfile.</summary>
    internal const string RelativePath = WorkflowDirectory + FileName;

    internal const string WorkflowDirectory = ".github/workflows/";

    internal const string FileName = "actions.lock";

    private readonly Dictionary<string, ActionsLockfilePin[]> _workflows;

    internal ActionsLockfile(Dictionary<string, ActionsLockfilePin[]> workflows, ActionsLockfilePin[] allPins)
    {
        _workflows = workflows;
        AllPins = allPins;
    }

    /// <summary>The locked pins of all onboarded workflows.</summary>
    internal ActionsLockfilePin[] AllPins { get; }

    /// <summary>
    /// Gets the locked pins of a workflow by its repository-relative path (case-sensitive).
    /// Returns <c>false</c> when the workflow is not onboarded to the lockfile.
    /// </summary>
    internal bool TryGetWorkflowPins(string workflowPath, out ActionsLockfilePin[] pins)
    {
        if (_workflows.TryGetValue(workflowPath, out var found))
        {
            pins = found;
            return true;
        }

        pins = [];
        return false;
    }
}

/// <summary>A pin key <c>owner/repo@ref</c>. The sub-action path is not part of a pin.</summary>
internal readonly struct ActionsLockfilePin
{
    private readonly byte[] _owner;
    private readonly byte[] _repo;
    private readonly byte[] _reference;

    internal ActionsLockfilePin(byte[] owner, byte[] repo, byte[] reference, string? sha1Commit = null)
    {
        _owner = owner;
        _repo = repo;
        _reference = reference;
        Sha1Commit = sha1Commit;
    }

    /// <summary>The 40-digit commit that GitHub runs for this pin, or null when the entry records a SHA-256 commit.</summary>
    internal string? Sha1Commit { get; }

    /// <summary>Owner and repository ignore ASCII case. The ref is compared as written, because Git refs are case-sensitive.</summary>
    internal bool Matches(ReadOnlySpan<byte> owner, ReadOnlySpan<byte> repo, ReadOnlySpan<byte> reference)
    {
        return EqualsAsciiIgnoreCase(_owner, owner)
            && EqualsAsciiIgnoreCase(_repo, repo)
            && reference.SequenceEqual(_reference);
    }
}

internal enum ActionsLockfileVersionError : byte
{
    None,

    /// <summary>A version that <c>gh actions-lock</c> still reads.</summary>
    Older,

    Newer,
}

/// <summary>Either a lockfile or a single-line reason why it cannot be used.</summary>
internal readonly record struct ActionsLockfileParseResult(
    ActionsLockfile? Lockfile,
    string? Error,
    ActionsLockfileVersionError VersionError = ActionsLockfileVersionError.None);
