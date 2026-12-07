using Seiton.Core.Linting.OnlineAudit;

namespace Seiton.Core.Linting.Rules;

/// <summary>
/// Flags action references whose commit is not the commit of any current tag. The commit is a SHA as written, or the
/// locked commit of a step that the lockfile covers.
/// </summary>
public sealed class StaleActionRefsRule() : OnlineRuleBase(RuleId.StaleActionRefs)
{
    private bool _impostorCommitEnabled;

    public override string Name => "Stale Action Refs";

    public override void SetConfig(LintConfig config)
    {
        base.SetConfig(config);
        _impostorCommitEnabled = LintEngine.IsRuleEnabled(RuleId.ImpostorCommit, config);
    }

    public override void EvaluateTarget(ActionAuditTarget target, OnlineAuditResults results)
    {
        if (target.Commit is not { } commit
            || !results.TryGetRefResolution(target.Owner, target.Repo, commit, out var resolution)
            || resolution.IsTaggedCommit)
        {
            return;
        }

        if (!resolution.CommitExists || resolution.Reachability == CommitReachability.Unreachable)
        {
            // No tag contains a missing commit or one in no history. impostor-commit reports both when it is enabled.
            if (_impostorCommitEnabled)
            {
                return;
            }
        }
        else if (!resolution.IsTagListComplete)
        {
            // The commit can be the commit of a tag that the lookup did not read.
            return;
        }

        AddWarning(
            $"'{target.UsesText}' {DescribeCommit(target, commit)} that is not associated with any current tag in '{target.Owner}/{target.Repo}'",
            target.Location);
    }
}
