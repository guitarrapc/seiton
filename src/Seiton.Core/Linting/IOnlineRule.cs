using Seiton.Core.Linting.OnlineAudit;

namespace Seiton.Core.Linting;

/// <summary>
/// An <see cref="IRule"/> that collects action-reference targets during <see cref="WorkflowVisitor"/> traversal.
/// <see cref="OnlineAuditEngine"/> resolves them, and a lint with <see cref="LintConfig.OnlineAudit"/> set evaluates
/// them during traversal.
/// </summary>
public interface IOnlineRule : IRule
{
    /// <summary>
    /// Targets collected during the most recent visitor traversal.
    /// </summary>
    public IReadOnlyList<ActionAuditTarget> CollectedTargets { get; }

    /// <summary>
    /// Evaluate a single target against the resolved data and add diagnostics if applicable.
    /// Called during traversal when <see cref="LintConfig.OnlineAudit"/> is set.
    /// </summary>
    public void EvaluateTarget(ActionAuditTarget target, OnlineAuditResults results);
}
