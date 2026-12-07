using System.Text;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

public sealed partial class ParserTests
{
    private const string LimitsRunExpressionLine = "echo ${{ github.sha }}";

    // Returns the YAML value of a block scalar: lines of text, each ending with a line break,
    // `length` characters in all. The first line is `firstLine`; the others are `echo` and `fill`.
    private static string LimitsRunValue(int length, string firstLine, char fill = 'x')
    {
        var sb = new StringBuilder(firstLine).Append('\n');
        var remaining = length - sb.Length;
        while (remaining > 0)
        {
            var lineLength = remaining <= 100 ? remaining : 80;
            sb.Append("echo ").Append(fill, lineLength - 6).Append('\n');
            remaining -= lineLength;
        }

        return sb.ToString();
    }

    private static string LimitsIndent(string value, string indent)
    {
        var sb = new StringBuilder();
        foreach (var line in value.TrimEnd('\n').Split('\n'))
        {
            sb.Append(indent).Append(line).Append('\n');
        }

        return sb.ToString();
    }

    // `run: |` is on line 6, and its `|` is at column 14.
    private static string LimitsWorkflowRun(string value, string indent = "          ") =>
        "on: push\njobs:\n  build:\n    runs-on: ubuntu-24.04\n    steps:\n      - run: |\n" + LimitsIndent(value, indent);

    private static string LimitsCompositeRun(string value) =>
        "name: a\ndescription: a\nruns:\n  using: composite\n  steps:\n    - shell: bash\n      run: |\n" + LimitsIndent(value, "        ");

    private static Diagnostic[] LimitsDiagnostics(string yaml, string fileName, string messagePart)
    {
        using var result = WorkflowParser.Parse(Encoding.UTF8.GetBytes(yaml), fileName);
        return result.Diagnostics.Where(x => x.Message.Contains(messagePart, StringComparison.Ordinal)).ToArray();
    }

    // A workflow of exactly `size` bytes: a small job and comment lines.
    private static string LimitsWorkflowOfSize(int size, string head = "on: push\njobs:\n  build:\n    runs-on: ubuntu-24.04\n    steps:\n      - run: echo ok\n")
    {
        var sb = new StringBuilder(head);
        while (sb.Length < size)
        {
            var remaining = size - sb.Length;
            var lineLength = remaining <= 200 ? remaining : 100;
            sb.Append('#').Append('x', lineLength - 2).Append('\n');
        }

        return sb.ToString();
    }

    [Test]
    public async Task Parse_WorkflowFileSize_Above512000Bytes_ReportsError()
    {
        var yaml = LimitsWorkflowOfSize(512_001);
        await Assert.That(Encoding.UTF8.GetByteCount(yaml)).IsEqualTo(512_001);

        var diagnostics = LimitsDiagnostics(yaml, "wf.yml", "workflow file is");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0].Severity).IsEqualTo(DiagnosticSeverity.Error);
        await Assert.That(diagnostics[0].Message).Contains("workflow file is 512001 bytes");
        await Assert.That(diagnostics[0].Message).Contains("larger than 500 KB");
        await Assert.That(diagnostics[0].Location.StartLine).IsEqualTo(1);
        await Assert.That(diagnostics[0].Location.StartColumn).IsEqualTo(1);
    }

    [Test]
    public async Task Parse_WorkflowFileSize_Exactly512000Bytes_NotReported()
    {
        var yaml = LimitsWorkflowOfSize(512_000);
        await Assert.That(Encoding.UTF8.GetByteCount(yaml)).IsEqualTo(512_000);

        await Assert.That(LimitsDiagnostics(yaml, "wf.yml", "workflow file is")).IsEmpty();
    }

    // The limit is for files in .github/workflows. action.yml has no documented size limit.
    [Test]
    public async Task Parse_ActionMetadataFileSize_Above512000Bytes_NotReported()
    {
        var yaml = LimitsWorkflowOfSize(512_001, "name: a\ndescription: a\nruns:\n  using: composite\n  steps:\n    - shell: bash\n      run: echo ok\n");

        await Assert.That(LimitsDiagnostics(yaml, "action.yml", "workflow file is")).IsEmpty();
    }

    [Test]
    public async Task Parse_RunWithExpression_Above21000Characters_ReportsError()
    {
        var value = LimitsRunValue(20_993, LimitsRunExpressionLine);
        await Assert.That(value.Length).IsEqualTo(20_993);

        var diagnostics = LimitsDiagnostics(LimitsWorkflowRun(value), "wf.yml", "run expression is");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0].Severity).IsEqualTo(DiagnosticSeverity.Error);
        await Assert.That(diagnostics[0].Message).Contains("jobs.'build'.steps[1] run expression is 21001 UTF-16 code units long");
        await Assert.That(diagnostics[0].Message).Contains("21000");

        // GitHub reports the block indicator, "(Line: 6, Col: 14)" for this layout. Seiton reports the
        // `run` key on the same line: the YAML reader gives no position for the indicator.
        await Assert.That(diagnostics[0].Location.StartLine).IsEqualTo(6);
        await Assert.That(diagnostics[0].Location.StartColumn).IsEqualTo(9);
    }

    [Test]
    public async Task Parse_RunWithExpression_Exactly21000Characters_NotReported()
    {
        var value = LimitsRunValue(20_992, LimitsRunExpressionLine);

        await Assert.That(LimitsDiagnostics(LimitsWorkflowRun(value), "wf.yml", "run expression is")).IsEmpty();
    }

    // On GitHub a 22,466-byte script without an expression ran.
    [Test]
    public async Task Parse_RunWithoutExpression_Above21000Characters_NotReported()
    {
        var value = LimitsRunValue(22_466, "echo sha");

        await Assert.That(LimitsDiagnostics(LimitsWorkflowRun(value), "wf.yml", "run expression is")).IsEmpty();
    }

    [Test]
    public async Task Parse_CompositeRun_EscapedLiteralPushesExpressionOverLimit_ReportsError()
    {
        var value = LimitsRunValue(16_000, LimitsRunExpressionLine, '{');

        await Assert.That(LimitsDiagnostics(LimitsCompositeRun(value), "action.yml", "21000")).Count().IsEqualTo(1);
    }

    [Test]
    public async Task Parse_CompositeRun_PaddedExpressionBody_NotReported()
    {
        var value = "${{" + new string(' ', 21_000) + "github.sha }}";
        var yaml = LimitsCompositeRun(value).Replace("run: |", "run: |-", StringComparison.Ordinal);

        await Assert.That(LimitsDiagnostics(yaml, "action.yml", "21000")).IsEmpty();
    }

    [Test]
    [Arguments(10_412, false)]
    [Arguments(10_413, true)]
    public async Task Parse_RunExpression_SupplementaryCharactersAndTwoDigitArgumentIndex_UsesExactLimit(int symbols, bool overLimit)
    {
        // The format wrapper takes 10 units. Eleven github.sha arguments take 166 units with their placeholders.
        var value = string.Concat(Enumerable.Repeat("${{ github.sha }}", 11))
            + string.Concat(Enumerable.Repeat("😀", symbols));
        var yaml = LimitsWorkflowRun(value).Replace("run: |", "run: |-", StringComparison.Ordinal);

        await Assert.That(LimitsDiagnostics(yaml, "wf.yml", "run expression is")).Count().IsEqualTo(overLimit ? 1 : 0);
    }

    // The indentation of a block scalar is not a part of the value.
    [Test]
    public async Task Parse_RunWithExpression_IndentationAbove21000Bytes_NotReported()
    {
        var value = LimitsRunValue(20_000, LimitsRunExpressionLine);
        var yaml = LimitsWorkflowRun(value, new string(' ', 30));
        await Assert.That(Encoding.UTF8.GetByteCount(yaml)).IsGreaterThan(21_000);

        await Assert.That(LimitsDiagnostics(yaml, "wf.yml", "run expression is")).IsEmpty();
    }

    // The limit counts characters, not UTF-8 bytes: 'あ' is three bytes and one character.
    [Test]
    public async Task Parse_RunWithExpression_MultiByteAbove21000Bytes_NotReported()
    {
        var value = LimitsRunValue(20_000, LimitsRunExpressionLine, 'あ');
        await Assert.That(Encoding.UTF8.GetByteCount(value)).IsGreaterThan(21_000);

        await Assert.That(LimitsDiagnostics(LimitsWorkflowRun(value), "wf.yml", "run expression is")).IsEmpty();
    }

    [Test]
    public async Task Parse_RunWithExpression_MultiByteAbove21000Characters_ReportsError()
    {
        var value = LimitsRunValue(20_993, LimitsRunExpressionLine, 'あ');

        var diagnostics = LimitsDiagnostics(LimitsWorkflowRun(value), "wf.yml", "run expression is");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0].Message).Contains("run expression is 21001 UTF-16 code units long");
    }

    [Test]
    public async Task Parse_RunWithExpression_ParallelChildAbove21000Characters_ReportsError()
    {
        var value = LimitsRunValue(20_993, LimitsRunExpressionLine);
        var yaml = "on: push\njobs:\n  build:\n    runs-on: ubuntu-24.04\n    steps:\n      - parallel:\n          - run: |\n"
            + LimitsIndent(value, "              ");

        await Assert.That(LimitsDiagnostics(yaml, "wf.yml", "run expression is")).Count().IsEqualTo(1);
    }

    [Test]
    public async Task Parse_CompositeRunWithExpression_Above21000Characters_ReportsError()
    {
        var value = LimitsRunValue(20_993, LimitsRunExpressionLine);

        var diagnostics = LimitsDiagnostics(LimitsCompositeRun(value), "action.yml", "run expression is");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0].Severity).IsEqualTo(DiagnosticSeverity.Error);
        await Assert.That(diagnostics[0].Message).Contains("run expression is 21001 UTF-16 code units long");
        await Assert.That(diagnostics[0].Location.StartLine).IsEqualTo(7);
        await Assert.That(diagnostics[0].Location.StartColumn).IsEqualTo(7);
    }

    [Test]
    [Arguments("\n")]
    [Arguments("\r\n")]
    public async Task Parse_CompositeRunWithExpression_Exactly21000Characters_NotReported(string lineBreak)
    {
        var value = LimitsRunValue(20_992, LimitsRunExpressionLine);
        var yaml = LimitsCompositeRun(value).Replace("\n", lineBreak, StringComparison.Ordinal);

        await Assert.That(LimitsDiagnostics(yaml, "action.yml", "run expression is")).IsEmpty();
    }

    [Test]
    public async Task Parse_CompositeRun_SeparatePhysicalCrAndLf_AreTwoLineBreaks()
    {
        var value = "${{ github.sha }}" + new string('x', 20_973);
        var yaml = $"name: a\ndescription: a\nruns:\n  using: composite\n  steps:\n    - shell: bash\n      run: |+\n        {value}\n\r \n";

        await Assert.That(LimitsDiagnostics(yaml, "action.yml", "run expression is 21001")).Count().IsEqualTo(1);
    }

    [Test]
    [Arguments("\n\n          ", false)]
    [Arguments("\r\n\r\n          ", false)]
    [Arguments("\\n", false)]
    [Arguments("\\r\\n", true)]
    public async Task Parse_QuotedRun_ExpressionLengthDistinguishesPhysicalAndEscapedLineBreaks(string lineBreak, bool overLimit)
    {
        var padding = new string('x', 20_992 - LimitsRunExpressionLine.Length - 1);
        var yaml = $"on: push\njobs:\n  build:\n    runs-on: ubuntu-24.04\n    steps:\n      - run: \"{LimitsRunExpressionLine}{lineBreak}{padding}\"\n";

        await Assert.That(LimitsDiagnostics(yaml, "wf.yml", "run expression is")).Count().IsEqualTo(overLimit ? 1 : 0);
    }

    [Test]
    [Arguments("1.5", "timeout-minutes must be an integer")]
    [Arguments("0.5", "timeout-minutes must be an integer")]
    [Arguments("400", "timeout-minutes must be 360 or less")]
    [Arguments("361", "timeout-minutes must be 360 or less")]
    public async Task Parse_StepTimeoutMinutes_OutsideDocumentedRange_ReportsWarning(string timeout, string expected)
    {
        var yaml = $"on: push\njobs:\n  build:\n    runs-on: ubuntu-24.04\n    steps:\n      - timeout-minutes: {timeout}\n        run: echo ok\n";

        using var result = WorkflowParser.Parse(Encoding.UTF8.GetBytes(yaml), "wf.yml");

        await Assert.That(result.Diagnostics.Length).IsEqualTo(1);
        var diagnostic = result.Diagnostics[0];
        await Assert.That(diagnostic.Severity).IsEqualTo(DiagnosticSeverity.Warning);
        await Assert.That(diagnostic.Message).Contains($"jobs.'build'.steps[1] {expected}");
        await Assert.That(diagnostic.Location.StartLine).IsEqualTo(6);
        await Assert.That(diagnostic.Location.StartColumn).IsEqualTo(9);
    }

    [Test]
    [Arguments("1")]
    [Arguments("360")]
    [Arguments("1.0")]
    [Arguments("${{ inputs.timeout }}")]
    public async Task Parse_StepTimeoutMinutes_InsideDocumentedRange_NotReported(string timeout)
    {
        var yaml = $"on:\n  workflow_dispatch:\n    inputs:\n      timeout:\n        type: number\njobs:\n  build:\n    runs-on: ubuntu-24.04\n    steps:\n      - timeout-minutes: {timeout}\n        run: echo ok\n";

        using var result = WorkflowParser.Parse(Encoding.UTF8.GetBytes(yaml), "wf.yml");

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Parse_StepTimeoutMinutes_ParallelChildAbove360_ReportsWarning()
    {
        var yaml = "on: push\njobs:\n  build:\n    runs-on: ubuntu-24.04\n    steps:\n      - parallel:\n          - timeout-minutes: 400\n            run: echo ok\n";

        using var result = WorkflowParser.Parse(Encoding.UTF8.GetBytes(yaml), "wf.yml");

        await Assert.That(result.Diagnostics.Count(x => x.Message.Contains("timeout-minutes must be 360 or less", StringComparison.Ordinal))).IsEqualTo(1);
    }

    // A value of 0 or less is an error already. It gets no warning on top.
    [Test]
    public async Task Parse_StepTimeoutMinutes_NonPositiveFraction_ReportsErrorOnly()
    {
        var yaml = "on: push\njobs:\n  build:\n    runs-on: ubuntu-24.04\n    steps:\n      - timeout-minutes: -0.5\n        run: echo ok\n";

        using var result = WorkflowParser.Parse(Encoding.UTF8.GetBytes(yaml), "wf.yml");

        await Assert.That(result.Diagnostics.Length).IsEqualTo(1);
        await Assert.That(result.Diagnostics[0].Message).Contains("timeout-minutes must be greater than 0");
    }

    // The job limit differs by runner (6 hours on GitHub-hosted runners, 5 days on self-hosted runners),
    // and the docs give no maximum for the key, so a job value is not checked.
    [Test]
    public async Task Parse_JobTimeoutMinutes_Above360_NotReported()
    {
        var yaml = "on: push\njobs:\n  build:\n    runs-on: ubuntu-24.04\n    timeout-minutes: 1440\n    steps:\n      - run: echo ok\n";

        using var result = WorkflowParser.Parse(Encoding.UTF8.GetBytes(yaml), "wf.yml");

        await Assert.That(result.Diagnostics).IsEmpty();
    }
}
