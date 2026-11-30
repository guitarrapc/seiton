using static Seiton.Core.Parsing.SpanHelpers;

namespace Seiton.Core.Linting.Lockfile;

/// <summary>
/// A validated workflow dependency lockfile (<c>.github/workflows/actions.lock</c>).
/// Holds only what lint needs: the pins that are locked for each onboarded workflow.
/// </summary>
internal sealed class ActionsLockfile
{
    /// <summary>Repository-relative path of the lockfile.</summary>
    internal const string RelativePath = ".github/workflows/actions.lock";

    private readonly Dictionary<string, ActionsLockfilePin[]> _workflows;

    internal ActionsLockfile(Dictionary<string, ActionsLockfilePin[]> workflows)
    {
        _workflows = workflows;
    }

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

    internal ActionsLockfilePin(byte[] owner, byte[] repo, byte[] reference)
    {
        _owner = owner;
        _repo = repo;
        _reference = reference;
    }

    /// <summary>
    /// Owner and repository ignore ASCII case. The ref is compared as written, because Git refs are
    /// case-sensitive, except that a full commit SHA ignores case.
    /// </summary>
    internal bool Matches(ReadOnlySpan<byte> owner, ReadOnlySpan<byte> repo, ReadOnlySpan<byte> reference)
    {
        return EqualsAsciiIgnoreCase(_owner, owner)
            && EqualsAsciiIgnoreCase(_repo, repo)
            && (reference.SequenceEqual(_reference)
                || (ActionRefHelpers.IsFullCommitSha(reference) && EqualsAsciiIgnoreCase(_reference, reference)));
    }
}

/// <summary>Either a lockfile or a single-line reason why it cannot be used.</summary>
internal readonly record struct ActionsLockfileParseResult(ActionsLockfile? Lockfile, string? Error);
