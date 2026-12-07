using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Rules;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{
    private const string TrailingLineBreaksExpr = "${{ github.event_name == 'push' }}";

    // The empty line after "|+" distinguishes keep chomping from clip chomping.
    private static string TrailingLineBreaksScalar(string style, string keyLine, string contentIndent, string value) => style switch
    {
        "plain" => $"{keyLine} {value}\n",
        "|+" => $"{keyLine} |+\n{contentIndent}{value}\n\n",
        _ => $"{keyLine} {style}\n{contentIndent}{value}\n",
    };

    private static string TrailingLineBreaksJobIf(string style, string value) =>
        $"on: push\njobs:\n  build:\n    runs-on: ubuntu-24.04\n{TrailingLineBreaksScalar(style, "    if:", "      ", value)}    steps:\n      - run: echo ok\n";

    private static string TrailingLineBreaksStepIf(string style, string value) =>
        $"on: push\njobs:\n  build:\n    runs-on: ubuntu-24.04\n    steps:\n{TrailingLineBreaksScalar(style, "      - if:", "          ", value)}        run: echo ok\n";

    private static string TrailingLineBreaksCompositeIf(string style, string value) =>
        $"name: a\ndescription: a\nruns:\n  using: composite\n  steps:\n{TrailingLineBreaksScalar(style, "    - if:", "        ", value)}      shell: bash\n      run: echo ok\n";

    private static string TrailingLineBreaksRunsOn(string style, string label, string on = "push") =>
        $"on: {on}\njobs:\n  build:\n{TrailingLineBreaksScalar(style, "    runs-on:", "      ", label)}    steps:\n      - run: echo ok\n";

    private static string[] LintTrailingLineBreaks(IRule rule, string ruleId, string yaml, string fileName)
    {
        using var result = new LintEngine([rule]).Check(Encoding.UTF8.GetBytes(yaml), fileName);
        return result.Diagnostics.Where(x => x.RuleId == ruleId).Select(static x => x.Message).ToArray();
    }

    [Test]
    [Arguments("|")]
    [Arguments(">")]
    [Arguments("|+")]
    [Arguments("|-")]
    [Arguments("plain")]
    public async Task TrailingLineBreaks_WorkflowIf_NotReported(string style)
    {
        foreach (var yaml in new[] { TrailingLineBreaksJobIf(style, TrailingLineBreaksExpr), TrailingLineBreaksStepIf(style, TrailingLineBreaksExpr) })
        {
            await Assert.That(LintTrailingLineBreaks(new IfCondRule(), "if-cond", yaml, "wf.yml")).IsEmpty();
            await Assert.That(LintTrailingLineBreaks(new UnsoundConditionRule(), "unsound-condition", yaml, "wf.yml")).IsEmpty();
        }
    }

    [Test]
    public async Task TrailingLineBreaks_WorkflowIf_Crlf_NotReported()
    {
        var yaml = TrailingLineBreaksJobIf("|", TrailingLineBreaksExpr).Replace("\n", "\r\n");

        await Assert.That(LintTrailingLineBreaks(new IfCondRule(), "if-cond", yaml, "wf.yml")).IsEmpty();
    }

    // Trimming the line breaks leaves the condition whole, so `false` is reported as for a plain scalar.
    [Test]
    public async Task TrailingLineBreaks_WorkflowIf_ConstantAfterTrim_ReportedAsConstant()
    {
        var messages = LintTrailingLineBreaks(new IfCondRule(), "if-cond", TrailingLineBreaksJobIf("|", "${{ false }}"), "wf.yml");

        await Assert.That(messages).Count().IsEqualTo(1);
        await Assert.That(messages[0]).IsEqualTo("constant expression \"false\" in condition. the condition is always false");
    }

    [Test]
    [Arguments("ng-leading-text", "|", "x ${{ github.event_name == 'push' }}", "\"x ${{ github.event_name == 'push' }}\" is always evaluated to true")]
    [Arguments("ng-trailing-blank-before-line-break", "|", "${{ github.event_name == 'push' }} ", "\"${{ github.event_name == 'push' }} \" is always evaluated to true")]
    [Arguments("ng-trailing-blank-quoted", "plain", "\"${{ github.event_name == 'push' }} \"", "is always evaluated to true")]
    [Arguments("ng-two-expressions", "|", "${{ github.event_name == 'push' }} && ${{ github.ref == 'refs/heads/main' }}", "is always evaluated to true")]
    public async Task TrailingLineBreaks_WorkflowIf_OtherExtraCharacters_StillReported(string name, string style, string value, string expected)
    {
        foreach (var yaml in new[] { TrailingLineBreaksJobIf(style, value), TrailingLineBreaksStepIf(style, value) })
        {
            var messages = LintTrailingLineBreaks(new IfCondRule(), "if-cond", yaml, $"{name}.yml");
            await Assert.That(messages).Count().IsEqualTo(1);
            await Assert.That(messages[0]).Contains(expected);

            // unsound-condition is about the line break only, which GitHub removes in a workflow file
            await Assert.That(LintTrailingLineBreaks(new UnsoundConditionRule(), "unsound-condition", yaml, $"{name}.yml")).IsEmpty();
        }
    }

    [Test]
    [Arguments("|")]
    [Arguments(">")]
    [Arguments("|+")]
    public async Task TrailingLineBreaks_ActionMetadataIf_StillReported(string style)
    {
        var yaml = TrailingLineBreaksCompositeIf(style, TrailingLineBreaksExpr);

        var ifCond = LintTrailingLineBreaks(new IfCondRule(), "if-cond", yaml, "action.yml");
        await Assert.That(ifCond).Count().IsEqualTo(1);
        await Assert.That(ifCond[0]).Contains("is always evaluated to true because extra characters are around");

        var unsound = LintTrailingLineBreaks(new UnsoundConditionRule(), "unsound-condition", yaml, "action.yml");
        await Assert.That(unsound).Count().IsEqualTo(1);
        await Assert.That(unsound[0]).Contains("trailing newline makes it always truthy");
    }

    [Test]
    [Arguments("|-")]
    [Arguments("plain")]
    public async Task TrailingLineBreaks_ActionMetadataIf_WithoutLineBreak_NotReported(string style)
    {
        var yaml = TrailingLineBreaksCompositeIf(style, TrailingLineBreaksExpr);

        await Assert.That(LintTrailingLineBreaks(new IfCondRule(), "if-cond", yaml, "action.yml")).IsEmpty();
        await Assert.That(LintTrailingLineBreaks(new UnsoundConditionRule(), "unsound-condition", yaml, "action.yml")).IsEmpty();
    }

    [Test]
    [Arguments("|")]
    [Arguments(">")]
    [Arguments("|+")]
    [Arguments("|-")]
    [Arguments("plain")]
    public async Task TrailingLineBreaks_RunsOn_KnownLabel_NotReported(string style)
    {
        await Assert.That(LintTrailingLineBreaks(new RunnerLabelRule(), "runner-label", TrailingLineBreaksRunsOn(style, "ubuntu-24.04"), "wf.yml")).IsEmpty();
        await Assert.That(LintTrailingLineBreaks(new RunnerLabelRule(), "runner-label", TrailingLineBreaksRunsOn(style, "self-hosted"), "wf.yml")).IsEmpty();
    }

    [Test]
    public async Task TrailingLineBreaks_RunsOn_Crlf_NotReported()
    {
        var yaml = TrailingLineBreaksRunsOn("|", "ubuntu-24.04").Replace("\n", "\r\n");

        await Assert.That(LintTrailingLineBreaks(new RunnerLabelRule(), "runner-label", yaml, "wf.yml")).IsEmpty();
    }

    [Test]
    [Arguments("    runs-on: |+\n")]
    [Arguments("    runs-on:\n      - self-hosted\n      - >+\n")]
    [Arguments("    runs-on:\n      labels: |+\n")]
    [Arguments("    runs-on: \"\\n\"\n")]
    public async Task TrailingLineBreaks_RunsOn_NewlineOnlyLabel_ReportsSyntaxError(string runsOn)
    {
        var yaml = $"on: push\njobs:\n  build:\n{runsOn}\n    steps:\n      - run: echo ok\n";
        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "wf.yml");

        await Assert.That(result.Diagnostics.Count(d =>
            d.RuleId is null && d.Message.Contains("\"runs-on\" label should not be empty", StringComparison.Ordinal))).IsEqualTo(1);
    }

    [Test]
    public async Task TrailingLineBreaks_RunsOn_SequenceItem_NotReported()
    {
        var yaml = "on: push\njobs:\n  build:\n    runs-on:\n      - |\n        ubuntu-24.04\n    steps:\n      - run: echo ok\n";

        await Assert.That(LintTrailingLineBreaks(new RunnerLabelRule(), "runner-label", yaml, "wf.yml")).IsEmpty();
    }

    [Test]
    public async Task TrailingLineBreaks_RunsOn_UnknownLabel_ReportedWithoutLineBreak()
    {
        var messages = LintTrailingLineBreaks(new RunnerLabelRule(), "runner-label", TrailingLineBreaksRunsOn("|", "ubuntu-24.05"), "wf.yml");

        await Assert.That(messages).Count().IsEqualTo(1);
        await Assert.That(messages[0]).StartsWith("label \"ubuntu-24.05\" is unknown");
    }

    // A blank is not a line break: GitHub keeps it, so the label stays unknown.
    [Test]
    public async Task TrailingLineBreaks_RunsOn_TrailingBlank_StillReported()
    {
        var messages = LintTrailingLineBreaks(new RunnerLabelRule(), "runner-label", TrailingLineBreaksRunsOn("plain", "\"ubuntu-24.04 \""), "wf.yml");

        await Assert.That(messages).Count().IsEqualTo(1);
        await Assert.That(messages[0]).StartsWith("label \"ubuntu-24.04 \" is unknown");
    }

    [Test]
    public async Task TrailingLineBreaks_RunsOn_LatestLabel_Reported()
    {
        var messages = LintTrailingLineBreaks(new RunnerNoLatestRule(), "runner-no-latest", TrailingLineBreaksRunsOn("|", "ubuntu-latest"), "wf.yml");

        await Assert.That(messages).Count().IsEqualTo(1);
        await Assert.That(messages[0]).Contains("label 'ubuntu-latest' is a moving latest label");
    }

    [Test]
    [Arguments("|", "self-hosted")]
    [Arguments("plain", "\"self-hosted\\r\\n\"")]
    public async Task TrailingLineBreaks_RunsOn_SelfHostedUnderUntrustedTrigger_Reported(string style, string label)
    {
        var messages = LintTrailingLineBreaks(new SelfHostedRunnerRule(), "self-hosted-runner-trigger", TrailingLineBreaksRunsOn(style, label, on: "pull_request"), "wf.yml");

        await Assert.That(messages).Count().IsEqualTo(1);
        await Assert.That(messages[0]).Contains("uses self-hosted runner under untrusted triggers");
    }
}
