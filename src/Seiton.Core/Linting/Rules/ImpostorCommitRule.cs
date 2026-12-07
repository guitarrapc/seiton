using Seiton.Core.Linting.OnlineAudit;

namespace Seiton.Core.Linting.Rules;

/// <summary>
/// Flags action references whose commit is not in the history of any branch or tag of the repository (possible
/// impostor commits from a fork). The commit is a SHA as written, or the locked commit of a step that the lockfile covers.
/// </summary>
public sealed class ImpostorCommitRule() : OnlineRuleBase(RuleId.ImpostorCommit)
{
    public override string Name => "Impostor Commit";

    public override void EvaluateTarget(ActionAuditTarget target, OnlineAuditResults results)
    {
        if (target.Commit is not { } commit || !results.TryGetRefResolution(target.Owner, target.Repo, commit, out var resolution))
        {
            return;
        }

        if (!resolution.CommitExists)
        {
            AddError(
                $"'{target.UsesText}' {DescribeCommit(target, commit)} that is not reachable in '{target.Owner}/{target.Repo}'",
                target.Location);
            return;
        }

        if (resolution.Reachability == CommitReachability.Unreachable)
        {
            AddError(
                $"'{target.UsesText}' {DescribeCommit(target, commit)} that exists in '{target.Owner}/{target.Repo}' object storage but is not in the history of any branch or tag (possible impostor commit from a fork)",
                target.Location);
        }
    }
}
