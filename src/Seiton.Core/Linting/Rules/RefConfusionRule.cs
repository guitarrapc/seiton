using Seiton.Core.Linting.OnlineAudit;

namespace Seiton.Core.Linting.Rules;

/// <summary>
/// Flags action references where the ref could be confused between branches and tags. Reads the ref as written,
/// also for a step that the lockfile covers: the ref decides which commit a refresh of the lockfile records.
/// </summary>
public sealed class RefConfusionRule() : OnlineRuleBase(RuleId.RefConfusion)
{
    public override string Name => "Ref Confusion";

    public override void EvaluateTarget(ActionAuditTarget target, OnlineAuditResults results)
    {
        if (target.IsCommitSha
            || !results.TryGetRefResolution(target.Owner, target.Repo, target.Reference, out var resolution)
            || !resolution.HasBranchReference
            || !resolution.HasTagReference)
        {
            return;
        }

        AddError(
            $"'{target.UsesText}' references ambiguous symbolic ref '{target.Reference}' present as both branch and tag in '{target.Owner}/{target.Repo}'",
            target.Location);
    }
}
