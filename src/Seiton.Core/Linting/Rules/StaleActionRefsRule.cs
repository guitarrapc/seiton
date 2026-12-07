using Seiton.Core.Linting.OnlineAudit;

namespace Seiton.Core.Linting.Rules;

/// <summary>
/// Flags action references whose commit is not the commit of any current tag. The commit is a SHA as written, or the
/// locked commit of a step that the lockfile covers.
/// </summary>
public sealed class StaleActionRefsRule() : OnlineRuleBase(RuleId.StaleActionRefs)
{
    public override string Name => "Stale Action Refs";

    public override void EvaluateTarget(ActionAuditTarget target, OnlineAuditResults results)
    {
        // impostor-commit reports a commit that is missing or in no history. An incomplete tag list proves nothing.
        if (target.Commit is not { } commit
            || !results.TryGetRefResolution(target.Owner, target.Repo, commit, out var resolution)
            || !resolution.CommitExists
            || resolution.IsTaggedCommit
            || !resolution.IsTagListComplete
            || resolution.Reachability == CommitReachability.Unreachable)
        {
            return;
        }

        AddWarning(
            $"'{target.UsesText}' {DescribeCommit(target, commit)} that is not associated with any current tag in '{target.Owner}/{target.Repo}'",
            target.Location);
    }
}
