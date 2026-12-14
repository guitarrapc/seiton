using System.Text;
using Seiton.Core.Linting.Lockfile;
using Seiton.Core.Linting.OnlineAudit;
using Seiton.Core.Parsing;
using Seiton.Core.Parsing.Ast;

using static Seiton.Core.Linting.ActionRefHelpers;

namespace Seiton.Core.Linting;

/// <summary>
/// Base class for online rules. Collects <see cref="ActionAuditTarget"/> during <see cref="WorkflowVisitor"/>
/// traversal, and evaluates each target when the config carries resolved online data.
/// </summary>
public abstract class OnlineRuleBase : RuleBase, IOnlineRule
{
    private readonly List<ActionAuditTarget> _targets = [];

    protected OnlineRuleBase(RuleId id) : base(id) { }

    public IReadOnlyList<ActionAuditTarget> CollectedTargets => _targets;

    public override bool SupportsDocumentKind(DocumentKind documentKind)
        => documentKind == DocumentKind.Workflow;

    public override void VisitWorkflowPre(WorkflowRef workflow)
    {
        base.VisitWorkflowPre(workflow);
        _targets.Clear();
    }

    public override void VisitJobPre(JobRef job)
    {
        if (job.WorkflowCall.HasValue)
        {
            TryCollectTarget(job.WorkflowCall.Uses, isStep: false);
        }
    }

    public override void VisitStep(StepRef step)
    {
        if (step.Exec.Kind == StepExecKind.Action)
        {
            TryCollectTarget(step.Exec.AsAction().Uses, isStep: true);
        }
    }

    private void TryCollectTarget(StringRef usesNode, bool isStep)
    {
        var usesBytes = usesNode.Value;
        if (usesBytes.IsEmpty)
        {
            return;
        }

        var usesText = Encoding.UTF8.GetString(usesBytes);
        if (usesText.StartsWith("./", StringComparison.Ordinal)
            || usesText.StartsWith("docker://", StringComparison.OrdinalIgnoreCase)
            || !TryParseActionReference(usesText, out var owner, out var repo, out var reference)
            || !IsGitHubOwnerAndRepo(owner, repo))
        {
            return;
        }

        // The lockfile covers steps only. A match against an escaped spelling cannot establish which ref is locked.
        string? lockedCommit = null;
        if (isStep
            && !usesNode.HasEscapes
            && Config.GetWorkflowLock(isWorkflow: true).TryGetLockedCommit(usesBytes, out var commit)
            && !commit.Equals(reference, StringComparison.OrdinalIgnoreCase))
        {
            lockedCommit = commit;
        }

        var target = new ActionAuditTarget(usesText, owner, repo, reference, usesNode.Range, Config.FilePath!, lockedCommit);
        _targets.Add(target);
        if (Config.OnlineAudit is { } results && !results.IsIgnored(target))
        {
            EvaluateTarget(target, results);
        }
    }

    public abstract void EvaluateTarget(ActionAuditTarget target, OnlineAuditResults results);

    /// <summary>How a message names the commit that GitHub runs for <paramref name="target"/>.</summary>
    protected static string DescribeCommit(in ActionAuditTarget target, string commit)
        => target.LockedCommit is null
            ? $"pins commit '{commit}'"
            : $"runs commit '{commit}' from {ActionsLockfile.RelativePath}";
}
