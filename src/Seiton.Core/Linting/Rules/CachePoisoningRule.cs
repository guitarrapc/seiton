using Seiton.Core.Generated;
using Seiton.Core.Parsing.Ast;

using static Seiton.Core.Parsing.SpanHelpers;

using static Seiton.Core.Linting.RuleConfigHelpers;

namespace Seiton.Core.Linting.Rules;

/// <summary>
/// Detects cache-poisoning risks where low-trust triggers use write-capable cache actions
/// on the default-branch cache scope. Aligns with GitHub Actions read-only cache tokens for
/// low-trust workflow triggers (see dependency caching reference).
/// </summary>
public sealed class CachePoisoningRule() : RuleBase(RuleId.CachePoisoning)
{
    private const string WriteCapableCacheModeAdvice =
        "grants cache write access on low-trust triggers and bypasses the default read-only cache access; use 'read' or 'none', or save caches from trusted triggers only (push, schedule, workflow_dispatch, etc.)";

    private bool hasLowTrustTrigger;
    private HashSet<string> additionalLowTrustTriggers = [];

    public override string Name => "Cache Poisoning Rule";

    public override void SetConfig(LintConfig config)
    {
        base.SetConfig(config);
        additionalLowTrustTriggers = config.GetRuleConfig(Id)?.UntrustedTriggers is { Count: > 0 } triggers
            ? BuildNormalizedSet(triggers)
            : [];
    }

    public override void VisitWorkflowPre(WorkflowRef workflow)
    {
        base.VisitWorkflowPre(workflow);
        hasLowTrustTrigger = Config.Utf8Yaml is not null
            && HasLowTrustTrigger(workflow, additionalLowTrustTriggers);

        // A workflow-level value grants access only to jobs that do not set their own.
        if (hasLowTrustTrigger && IsWriteCapableCacheMode(workflow.CacheModeKind) && AnyJobInheritsCacheMode(workflow))
        {
            AddWorkflowWarning(
                workflow,
                $"workflow cache-mode '{WriteCapableCacheModeName(workflow.CacheModeKind)}' {WriteCapableCacheModeAdvice}",
                workflow.CacheMode.Range);
        }
    }

    public override void VisitJobPre(JobRef job)
    {
        if (!hasLowTrustTrigger || !IsWriteCapableCacheMode(job.CacheModeKind))
        {
            return;
        }

        AddJobWarning(
            job,
            $"cache-mode '{WriteCapableCacheModeName(job.CacheModeKind)}' in jobs.'{job.Id.Decode()}' {WriteCapableCacheModeAdvice}",
            job.CacheMode.Range);
    }

    public override void VisitStep(StepRef step)
    {
        if (!hasLowTrustTrigger || step.Exec.Kind != StepExecKind.Action || Config.Utf8Yaml is null)
        {
            return;
        }

        var action = step.Exec.AsAction();
        var uses = action.Uses.Value;
        if (!IsWriteCapableCacheAction(uses))
        {
            return;
        }

        var actionRef = action.Uses.Decode();
        AddStepWarning(
            step,
            $"write-capable cache action '{actionRef}' runs in a workflow with low-trust triggers; use actions/cache/restore on low-trust events or save caches from trusted triggers only (push, schedule, workflow_dispatch, etc.)",
            BuildUsesLocation(action));
    }

    private bool HasLowTrustTrigger(WorkflowRef workflow, HashSet<string> additionalLowTrustTriggers)
    {
        for (var i = 0; i < workflow.On.Count; i++)
        {
            if (workflow.On[i].Kind != EventKind.Webhook)
            {
                continue;
            }

            var webhook = workflow.On[i].AsWebhook();
            var hook = webhook.Hook.Value;
            // Match event families because outside activity can start default-branch runs in public repositories.
            if (WebhookTypes.TryGet(hook, out _, out var spec)
                && spec.Id is WebhookTypes.EventId.PullRequestTarget
                    or WebhookTypes.EventId.WorkflowRun
                    or WebhookTypes.EventId.IssueComment
                    or WebhookTypes.EventId.Discussion
                    or WebhookTypes.EventId.DiscussionComment
                    or WebhookTypes.EventId.Fork
                    or WebhookTypes.EventId.Gollum
                    or WebhookTypes.EventId.Issues
                    or WebhookTypes.EventId.Watch)
            {
                return true;
            }

            if (IsAdditionalLowTrustTrigger(hook, additionalLowTrustTriggers))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAdditionalLowTrustTrigger(ReadOnlySpan<byte> hook, HashSet<string> additionalLowTrustTriggers)
    {
        if (additionalLowTrustTriggers.Count == 0)
        {
            return false;
        }

        return additionalLowTrustTriggers.Contains(NormalizeAsciiLower(hook));
    }

    // An explicit write-capable `cache-mode` opts out of the read-only cache access that GitHub
    // gives low-trust runs by default. `read`, `none`, and invalid values grant no write access.
    // The kind comes from the decoded scalar, so an escaped spelling ("\x77rite") counts too.
    private static bool IsWriteCapableCacheMode(CacheModeKind cacheMode)
        => cacheMode is CacheModeKind.Write or CacheModeKind.WriteOnly;

    private static string WriteCapableCacheModeName(CacheModeKind cacheMode)
        => cacheMode == CacheModeKind.WriteOnly ? "write-only" : "write";

    private static bool AnyJobInheritsCacheMode(WorkflowRef workflow)
    {
        var jobs = workflow.Jobs;
        for (var i = 0; i < jobs.Count; i++)
        {
            if (jobs.GetAt(i).Value.CacheModeKind == CacheModeKind.Unspecified)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWriteCapableCacheAction(ReadOnlySpan<byte> uses)
    {
        return IsActionReference(uses, "actions/cache"u8)
            || IsActionReference(uses, "actions/cache/save"u8);
    }

    private static bool IsActionReference(ReadOnlySpan<byte> uses, ReadOnlySpan<byte> actionName)
    {
        var at = uses.IndexOf((byte)'@');
        if (at <= 0)
        {
            return false;
        }

        return EqualsAsciiIgnoreCase(uses[..at], actionName);
    }
}
