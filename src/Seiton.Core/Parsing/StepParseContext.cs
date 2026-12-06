using System.Runtime.CompilerServices;
using Seiton.Core.Generated;

namespace Seiton.Core.Parsing;

/// <summary>Parse context for workflow job steps, parallel children, or composite action steps.</summary>
internal enum StepParseContext : byte
{
    WorkflowJobStep = 0,
    ParallelChild = 1,
    CompositeActionStep = 2,
}

internal static class StepParseContextRules
{
    internal const string WorkflowMissingPrimaryMessage =
        "must run script with \"run\" section or run action with \"uses\" section, or use \"wait\", \"wait-all\", \"cancel\", or \"parallel\"";

    internal const string RestrictedMissingPrimaryMessage =
        "must run script with \"run\" section or run action with \"uses\" section";

    internal const string ParallelChildExpectedKeys =
        "\"continue-on-error\", \"env\", \"id\", \"if\", \"name\", \"run\", \"shell\", \"timeout-minutes\", \"uses\", \"with\", \"working-directory\"";

    internal const string CompositeActionExpectedKeys =
        "\"continue-on-error\", \"env\", \"id\", \"if\", \"name\", \"run\", \"shell\", \"uses\", \"with\", \"working-directory\"";

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsRestricted(StepParseContext context)
        => context is not StepParseContext.WorkflowJobStep;

    /// <summary>GitHub's runner fails to load an action whose composite step has <c>timeout-minutes</c> (verified 2026-12-07).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsTimeoutMinutesAllowed(StepParseContext context)
        => context is not StepParseContext.CompositeActionStep;

    internal static string GetExpectedKeys(StepParseContext context)
        => context is StepParseContext.CompositeActionStep ? CompositeActionExpectedKeys : ParallelChildExpectedKeys;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string GetMissingPrimaryMessage(StepParseContext context)
        => IsRestricted(context) ? RestrictedMissingPrimaryMessage : WorkflowMissingPrimaryMessage;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsPrimaryFormAllowed(StepParseContext context, StepSchema.FormId form)
        => !IsRestricted(context) || form is StepSchema.FormId.Run or StepSchema.FormId.Uses;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsBackgroundModifierAllowed(StepParseContext context, StepSchema.FormId? form)
        => context == StepParseContext.WorkflowJobStep
            && form is StepSchema.FormId.Run or StepSchema.FormId.Uses;

    /// <summary>GitHub runtime rejects <c>if:</c> on parallel / wait / wait-all / cancel steps (verified 2026-06-27).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsIfKeyAllowed(StepSchema.FormId form)
        => form is StepSchema.FormId.Run or StepSchema.FormId.Uses;

    internal static string GetScopeDescription(StepParseContext context)
        => context switch
        {
            StepParseContext.ParallelChild => "step in parallel group",
            StepParseContext.CompositeActionStep => "step in composite action",
            _ => "step",
        };
}
