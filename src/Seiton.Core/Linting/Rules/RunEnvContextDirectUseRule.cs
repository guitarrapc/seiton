using Seiton.Core.Parsing;
using Seiton.Core.Parsing.Ast;

using static Seiton.Core.Parsing.SpanHelpers;
using static Seiton.Core.Parsing.ExpressionScanHelpers;
using static Seiton.Core.Linting.Rules.RunContextDirectUseAnalyzer;

namespace Seiton.Core.Linting.Rules;

/// <summary>Flags direct use of <c>env.*</c> context in <c>run:</c> scripts where shell environment variables should be used instead.</summary>
public sealed class RunEnvContextDirectUseRule() : RuleBase(RuleId.RunEnvContextDirectUse)
{
    private WorkflowRef _currentWorkflow;
    private JobRef _currentJob;
    private bool _strict;

    public override string Name => "Run Env Context Direct Use Rule";

    public override void VisitWorkflowPre(WorkflowRef workflow)
    {
        base.VisitWorkflowPre(workflow);
        _currentWorkflow = workflow;
        _currentJob = default;
    }

    public override void SetConfig(LintConfig config)
    {
        base.SetConfig(config);
        _strict = config.GetRuleConfig(Id)?.Strict == true;
    }

    public override void VisitWorkflowPost(WorkflowRef workflow)
    {
        _currentWorkflow = default;
        _currentJob = default;
    }

    public override void VisitJobPre(JobRef job)
    {
        _currentJob = job;
    }

    public override void VisitJobPost(JobRef job)
    {
        _currentJob = default;
    }

    public override void VisitStep(StepRef step)
    {
        if (Config.Utf8Yaml is null || step.Exec.Kind != StepExecKind.Run)
        {
            return;
        }

        var run = step.Exec.AsRun();
        CheckRunNode(step, run, run.Run);
    }

    private void CheckRunNode(StepRef step, ExecRunRef run, StringRef runNode)
    {
        if (Config.Utf8Yaml is null)
        {
            return;
        }

        // The script is the YAML value. A position in it is mapped back to the source text.
        var runText = runNode.UnescapedValue;
        var searchStart = 0;
        while (TryFindExpression(runText, searchStart, out var bodyStart, out var bodyLength, out var nextSearchStart))
        {
            searchStart = nextSearchStart;
            var location = BuildExpressionLocation(Config.Utf8Yaml, runNode, bodyStart, nextSearchStart, Config.GetLineStarts());

            var expression = TrimAsciiWhiteSpace(runText.Slice(bodyStart, bodyLength));
            if (expression.Length == 0)
            {
                continue;
            }

            var parseResult = Config.ParseExpression(expression);
            if (!parseResult.HasRoot || parseResult.Diagnostics.Length > 0)
            {
                continue;
            }

            if (!ContainsContextRootReference(
                parseResult.RootNode,
                parentId: -1,
                parseResult.Nodes,
                parseResult.Arguments,
                expression,
                "env"u8))
            {
                continue;
            }

            // Skip detection inside no-expand heredoc (<<'EOF') where shell variables don't expand
            var absoluteOffset = runNode.Slice.Offset + runNode.SourceIndexOf(bodyStart - 3);
            if (ShouldSuppressNoExpandDirectUseDiagnostic(Config.Utf8Yaml, absoluteOffset, runNode, bodyStart - 3, _strict))
            {
                continue;
            }

            if (TryBuildFix(step, runNode, expression, bodyStart, nextSearchStart - (bodyStart - 3), out var fix))
            {
                AddStepError(
                    step,
                    "run script must not reference ${{ env.* }} directly; use shell variables instead (e.g. $NAME or $env:NAME)",
                    location,
                    fix);
            }
            else if (!TryParseSimpleContextReferenceBounds(expression, "env"u8, out _, out _))
            {
                // Composite expression (e.g. "${{ env.FOO }}-suffix") — suggest env: block mapping
                AddStepError(
                    step,
                    "run script must not reference ${{ env.* }} directly; use shell variables instead (e.g. $NAME or $env:NAME)",
                    location,
                    "consider moving the entire expression to an env: block and referencing the shell variable instead");
            }
            else
            {
                AddStepError(
                    step,
                    "run script must not reference ${{ env.* }} directly; use shell variables instead (e.g. $NAME or $env:NAME)",
                    location);
            }

            return;
        }
    }

    private bool TryBuildFix(StepRef step, StringRef runNode, ReadOnlySpan<byte> expression, int expressionBodyStart, int expressionLength, out DiagnosticFix fix)
    {
        fix = default;

        // The replacement is shell text. Inside a quoted scalar with escapes it would need YAML
        // escapes of its own, so no fix is offered there.
        if (runNode.HasEscapes)
        {
            return false;
        }

        if (Config.Utf8Yaml is null)
        {
            return false;
        }

        var absoluteOffset = runNode.Slice.Offset + expressionBodyStart - 3;
        if (IsInsideNoExpandHereDoc(Config.Utf8Yaml, absoluteOffset))
        {
            return false;
        }

        if (!TryParseSimpleContextReferenceBounds(expression, "env"u8, out _, out _))
        {
            return false;
        }

        var isPowerShell = RunContextDirectUseAnalyzer.IsPowerShellWithDefaults(step, _currentJob, _currentWorkflow, Config.Utf8Yaml);
        if (isPowerShell is null)
        {
            return false;
        }

        if (IsInsideShellSingleQuotes(runNode, expressionBodyStart - 3))
        {
            // This edit writes shell double quotes. In a quoted YAML scalar they would need a
            // YAML escape or would end the scalar, so no fix is offered there.
            if (runNode.Quoted)
            {
                return false;
            }

            if (!TryBuildSingleQuotedSimpleEdit(Config.Utf8Yaml, absoluteOffset, expressionLength, expression, isPowerShell.Value, out var singleQuotedEdit))
            {
                return false;
            }

            fix = new DiagnosticFix(
                "replace direct env context expansion with shell variable",
                [singleQuotedEdit]);
            return true;
        }

        if (!TryBuildShellReplacement(expression, isPowerShell.Value, wrapInDoubleQuotes: false, out var replacement))
        {
            return false;
        }

        fix = new DiagnosticFix(
            "replace direct env context expansion with shell variable",
            [new TextEdit(absoluteOffset, expressionLength, replacement)]);
        return true;
    }

    private static bool TryBuildSingleQuotedSimpleEdit(
        byte[] source,
        int absoluteOffset,
        int expressionLength,
        ReadOnlySpan<byte> expression,
        bool isPowerShell,
        out TextEdit edit)
    {
        edit = default;
        if ((uint)absoluteOffset >= (uint)source.Length || expressionLength <= 0)
        {
            return false;
        }

        var singleQuoteStart = absoluteOffset - 1;
        var singleQuoteEnd = absoluteOffset + expressionLength;
        if ((uint)singleQuoteStart >= (uint)source.Length || (uint)singleQuoteEnd >= (uint)source.Length)
        {
            return false;
        }

        if (source[singleQuoteStart] != (byte)'\'' || source[singleQuoteEnd] != (byte)'\'')
        {
            return false;
        }

        if (!TryBuildShellReplacement(expression, isPowerShell, wrapInDoubleQuotes: true, out var replacement))
        {
            return false;
        }

        edit = new TextEdit(singleQuoteStart, expressionLength + 2, replacement);
        return true;
    }

    private static bool TryBuildShellReplacement(ReadOnlySpan<byte> expression, bool isPowerShell, bool wrapInDoubleQuotes, out string replacement)
    {
        replacement = string.Empty;
        if (!TryParseSimpleContextReferenceBounds(expression, "env"u8, out var nameStart, out var nameLength))
        {
            return false;
        }

        return TryBuildShellVariableReplacementFromExpression(
            expression,
            nameStart,
            nameLength,
            isPowerShell,
            wrapInDoubleQuotes,
            out replacement);
    }

    private static bool IsInsideNoExpandHereDoc(byte[] source, int targetOffset)
        => RunContextDirectUseAnalyzer.IsInsideNoExpandHereDoc(source, targetOffset);
}
