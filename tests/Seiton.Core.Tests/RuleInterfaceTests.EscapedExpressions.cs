using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Fixing;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

// An expression can be written in a quoted scalar with escapes: `'a == ''b'''` is the value
// `a == 'b'`. A rule that reads the expression must see the value, and must report where the
// text is written (parser spec §2.6). Each case lints the plain spelling and the escaped
// spelling of one value with every default rule, and expects the same diagnostics.
public sealed partial class RuleInterfaceTests
{
    private const string EscapedIfStep = """
        on: issues
        permissions: {}
        jobs:
          build:
            runs-on: ubuntu-24.04
            timeout-minutes: 5
            permissions: {}
            steps:
              - if: {0}
                run: echo ok
        """;

    private const string EscapedIfFlowStep = """
        on: issues
        permissions: {}
        jobs:
          build:
            runs-on: ubuntu-24.04
            timeout-minutes: 5
            permissions: {}
            steps:
              - { if: {0}, run: echo ok }
        """;

    private const string EscapedJobIf = """
        on: issues
        permissions: {}
        jobs:
          build:
            runs-on: ubuntu-24.04
            timeout-minutes: 5
            permissions: {}
            if: {0}
            steps:
              - run: echo ok
        """;

    private const string EscapedRunStep = """
        on: issues
        permissions: {}
        jobs:
          build:
            runs-on: ubuntu-24.04
            timeout-minutes: 5
            permissions: {}
            env:
              FOO: bar
            steps:
              - run: {0}
              - run: echo ok
        """;

    private const string EscapedNameStep = """
        on: issues
        permissions: {}
        jobs:
          build:
            runs-on: ubuntu-24.04
            timeout-minutes: 5
            permissions: {}
            steps:
              - name: {0}
                run: echo ok
        """;

    private const string EscapedEnvStep = """
        on: issues
        permissions: {}
        jobs:
          build:
            runs-on: ubuntu-24.04
            timeout-minutes: 5
            permissions: {}
            steps:
              - run: echo ok
                env:
                  VALUE: {0}
        """;

    private const string EscapedWithStep = """
        on: issues
        permissions: {}
        jobs:
          build:
            runs-on: ubuntu-24.04
            timeout-minutes: 5
            permissions: {}
            steps:
              - uses: actions/github-script@60a0d83039c74a4aee543508d2ffcb1c3799cdea
                with:
                  script: {0}
        """;

    private const string EscapedBotJobIf = """
        on: pull_request_target
        permissions: {}
        jobs:
          build:
            runs-on: ubuntu-24.04
            timeout-minutes: 5
            permissions: {}
            if: {0}
            steps:
              - run: echo ok
        """;

    private const string EscapedJobEnv = """
        on: issues
        permissions: {}
        jobs:
          build:
            runs-on: ubuntu-24.04
            timeout-minutes: 5
            permissions: {}
            env:
              TOKEN: {0}
            steps:
              - run: echo "${TOKEN}"
              - run: echo ok
        """;

    private const string EscapedWorkflowEnv = """
        on: issues
        permissions: {}
        env:
          TOKEN: {0}
        jobs:
          first:
            runs-on: ubuntu-24.04
            timeout-minutes: 5
            permissions: {}
            steps:
              - run: echo ok
          second:
            runs-on: ubuntu-24.04
            timeout-minutes: 5
            permissions: {}
            steps:
              - run: echo ok
        """;

    [Test]
    // Conditions. No diagnostic is expected for the first two in either spelling except if-expr-wrapper.
    [Arguments("if-valid", EscapedIfStep, "github.ref == 'refs/heads/main'")]
    [Arguments("if-valid-wrapped", EscapedIfStep, "${{ github.ref == 'refs/heads/main' }}")]
    [Arguments("job-if-valid", EscapedJobIf, "github.ref == 'refs/heads/main'")]
    [Arguments("if-constant", EscapedIfStep, "${{ 'a' == 'a' }}")]
    [Arguments("if-undefined-context", EscapedIfStep, "foo.bar == 'x'")]
    [Arguments("if-undefined-context-after-string", EscapedIfStep, "github.ref == 'x' && foo.bar")]
    [Arguments("if-always-true", EscapedIfStep, "${{ github.ref == 'x' }} && ${{ github.ref == 'y' }}")]
    [Arguments("if-bot-actor", EscapedIfStep, "github.actor == 'dependabot[bot]'")]
    [Arguments("if-unsound-contains", EscapedIfStep, "contains('refs/heads/main refs/heads/develop', github.ref)")]
    [Arguments("if-bot-actor-on-pull-request-target", EscapedBotJobIf, "github.actor == 'dependabot[bot]'")]
    [Arguments("if-fake-ternary", EscapedJobIf, "${{ github.ref_name == 'main' && 'prod' || 'dev' }}")]
    [Arguments("if-secrets-outside-env", EscapedIfStep, "${{ secrets.GITHUB_TOKEN != '' }}")]
    // Environment values that map a secret.
    [Arguments("job-env-secret", EscapedJobEnv, "${{ secrets.GITHUB_TOKEN || 'x' }}")]
    [Arguments("workflow-env-secret", EscapedWorkflowEnv, "${{ secrets.GITHUB_TOKEN || 'x' }}")]
    // Inline scripts.
    [Arguments("run-valid", EscapedRunStep, "echo ${{ contains(github.ref, 'main') }}")]
    [Arguments("run-undefined-context", EscapedRunStep, "echo ${{ format('{0}', foo.bar) }}")]
    [Arguments("run-injection-in-function", EscapedRunStep, "echo ${{ format('{0}', github.event.issue.title) }}")]
    [Arguments("run-injection-after-string", EscapedRunStep, "echo ${{ 'a' }} ${{ github.event.issue.title }}")]
    [Arguments("run-injection-index", EscapedRunStep, "echo ${{ github.event['issue'].title }}")]
    [Arguments("run-secrets-whole", EscapedRunStep, "echo ${{ format('{0}', toJSON(secrets)) }}")]
    // Direct context references in a script. These rules also read the shell quoting around the
    // expression. The quotes of the YAML scalar are not shell quotes.
    [Arguments("run-env-context", EscapedRunStep, "echo ${{ env.FOO }}")]
    [Arguments("run-env-context-in-function", EscapedRunStep, "echo ${{ format('{0}', env.FOO) }}")]
    [Arguments("run-env-context-in-shell-single-quotes", EscapedRunStep, "echo '${{ env.FOO }}'")]
    [Arguments("run-env-context-in-shell-double-quotes", EscapedRunStep, "echo \"${{ env.FOO }}\"")]
    [Arguments("run-env-context-after-shell-single-quotes", EscapedRunStep, "echo 'a' ${{ env.FOO }}")]
    [Arguments("run-inputs-context", EscapedRunStep, "echo ${{ inputs.name }}")]
    [Arguments("run-inputs-context-in-function", EscapedRunStep, "echo ${{ format('{0}', inputs.name) }}")]
    [Arguments("run-inputs-context-in-shell-single-quotes", EscapedRunStep, "echo '${{ inputs.name }}'")]
    [Arguments("run-secrets-context", EscapedRunStep, "echo ${{ secrets.TOKEN }}")]
    [Arguments("run-secrets-context-in-function", EscapedRunStep, "echo ${{ format('{0}', secrets.TOKEN) }}")]
    [Arguments("run-secrets-context-in-shell-single-quotes", EscapedRunStep, "echo '${{ secrets.TOKEN }}'")]
    [Arguments("run-secrets-unredacted", EscapedRunStep, "echo ${{ fromJSON(secrets.TOKEN)['key'] }}")]
    // Other values that hold expressions.
    [Arguments("name-valid", EscapedNameStep, "Deploy ${{ format('{0}', github.ref) }}")]
    [Arguments("name-undefined-context", EscapedNameStep, "Deploy ${{ format('{0}', foo.bar) }}")]
    [Arguments("env-undefined-context", EscapedEnvStep, "${{ format('{0}', foo.bar) }}")]
    [Arguments("env-secrets-unredacted", EscapedEnvStep, "${{ fromJSON(secrets.TOKEN)['key'] }}")]
    [Arguments("with-injection", EscapedWithStep, "console.log('${{ github.event.issue.title }}')")]
    [Arguments("with-undefined-context", EscapedWithStep, "return '${{ foo.bar }}'")]
    // Values with a double quote, so that the double-quoted spelling has escapes too.
    [Arguments("if-double-quote-in-string", EscapedIfStep, "github.event.head_commit.message == 'say \"hi\"' && foo.bar")]
    [Arguments("run-double-quote-before-expression", EscapedRunStep, "echo \"${{ 'a' }}\" \"${{ github.event.issue.title }}\"")]
    public async Task EscapedSpelling_LintsLikePlainSpelling(string name, string template, string value)
    {
        _ = name;
        var plain = Lint(template, value, out var plainStart);

        foreach (var quote in new[] { '\'', '"' })
        {
            // Index in the value -> index in the quoted source text. `'` is written `''` in single
            // quotes. `"` and `\` are written `\"` and `\\` in double quotes.
            var sourceText = new StringBuilder();
            var sourceIndex = new int[value.Length + 1];
            for (var i = 0; i < value.Length; i++)
            {
                sourceIndex[i] = sourceText.Length;
                var c = value[i];
                if (quote == '\'' && c == '\'')
                {
                    sourceText.Append("''");
                }
                else if (quote == '"' && c is '"' or '\\')
                {
                    sourceText.Append('\\').Append(c);
                }
                else
                {
                    sourceText.Append(c);
                }
            }

            sourceIndex[^1] = sourceText.Length;
            var scalar = quote + sourceText.ToString() + quote;
            var escaped = Lint(template, scalar, out var escapedStart);
            escapedStart++;

            // Where each plain diagnostic is expected in the escaped document: unchanged before the
            // value, mapped inside it, and shifted by the longer scalar after it.
            var expected = new List<string>();
            foreach (var diagnostic in plain)
            {
                var start = diagnostic.Location.Start;
                var index = start - plainStart;
                var expectedStart = index < 0
                    ? start
                    : index <= value.Length
                        ? escapedStart + sourceIndex[index]
                        : start + (scalar.Length - value.Length);
                expected.Add($"{diagnostic.RuleId}@{expectedStart}: {diagnostic.Message}");
            }

            var actual = escaped.Select(diagnostic => $"{diagnostic.RuleId}@{diagnostic.Location.Start}: {diagnostic.Message}").ToList();
            var missing = expected.Except(actual).Order(StringComparer.Ordinal).Select(line => $"{quote} missing: {line}");
            var unexpected = actual.Except(expected).Order(StringComparer.Ordinal).Select(line => $"{quote} unexpected: {line}");

            var difference = string.Join("\n", missing.Concat(unexpected));
            if (difference.Length > 0)
            {
                Assert.Fail(difference);
            }

            await Assert.That(actual.Count).IsEqualTo(expected.Count);
        }
    }

    // A fix for an expression in `run:` writes shell text into the scalar. For each spelling of
    // the script (plain, single-quoted, double-quoted), the rule reports, and an offered fix leaves
    // a document that parses and that the rule accepts. No fix is offered when the new text would
    // need YAML escapes: the scalar has escapes already, or the fix writes a double quote into a
    // double-quoted scalar.
    [Test]
    //                                                                              fix offered: plain, single-quoted, double-quoted
    [Arguments("run-env-context-direct-use", "echo ${{ env.FOO }}", true, true, true)]
    [Arguments("run-env-context-direct-use", "echo '${{ env.FOO }}'", true, false, false)]
    [Arguments("run-inputs-context-direct-use", "echo ${{ inputs.name }}", true, true, true)]
    [Arguments("run-secrets-context-direct-use", "echo ${{ secrets.TOKEN }}", true, true, true)]
    [Arguments("template-injection", "echo ${{ github.event.issue.title }}", true, true, true)]
    [Arguments("template-injection", "echo \"${{ github.event.issue.title }}\"", true, true, false)]
    public async Task QuotedRunScript_OfferedFix_LeavesAValidDocument(string ruleId, string script, bool plainFix, bool singleQuotedFix, bool doubleQuotedFix)
    {
        // Strict mode reports env and inputs references inside shell single quotes too.
        var config = new LintConfig
        {
            Fix = new FixConfig { Enabled = true },
            Rules = new Dictionary<string, RuleConfig>(StringComparer.OrdinalIgnoreCase)
            {
                ["run-env-context-direct-use"] = new RuleConfig { Strict = true },
                ["run-inputs-context-direct-use"] = new RuleConfig { Strict = true },
            },
        };
        var spellings = new (string Scalar, bool ExpectFix)[]
        {
            (script, plainFix),
            ("'" + script.Replace("'", "''") + "'", singleQuotedFix),
            ("\"" + script.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"", doubleQuotedFix),
        };

        var engine = new LintEngine();
        foreach (var (scalar, expectFix) in spellings)
        {
            var sourceBytes = Encoding.UTF8.GetBytes(EscapedRunStep.Replace("{0}", scalar));
            using var result = engine.Check(sourceBytes, ".github/workflows/quoted-run.yaml", config);
            var diagnostics = result.Diagnostics.Where(d => d.RuleId == ruleId).ToArray();

            await Assert.That(diagnostics.Length).IsEqualTo(1);
            if ((diagnostics[0].Fix is not null) != expectFix)
            {
                Assert.Fail($"fix offered = {diagnostics[0].Fix is not null}, expected {expectFix}, for: {scalar}");
            }

            if (diagnostics[0].Fix is not { } fix)
            {
                continue;
            }

            var fixedBytes = FixEngine.Apply(sourceBytes, fix.Edits);
            using var relinted = engine.Check(fixedBytes, ".github/workflows/quoted-run.yaml", config);
            var remaining = relinted.Diagnostics.Where(d => d.RuleId == ruleId || d.RuleId is null).Select(d => d.Message).ToArray();
            if (remaining.Length > 0)
            {
                Assert.Fail($"after the fix for: {scalar}\n{Encoding.UTF8.GetString(fixedBytes)}\n{string.Join("\n", remaining)}");
            }
        }
    }

    // The if-expr-wrapper fix replaces the quoted scalar with a plain `${{ }}` scalar, so it must
    // write the value. The source text would keep the YAML escapes inside the expression.
    [Test]
    [Arguments("'github.ref == ''refs/heads/main'''", "if: ${{ github.ref == 'refs/heads/main' }}")]
    [Arguments("\"github.event.head_commit.message == 'say \\\"hi\\\"'\"", "if: ${{ github.event.head_commit.message == 'say \"hi\"' }}")]
    public async Task EscapedSpelling_IfExprWrapperFix_WritesTheValue(string scalar, string expectedLine)
    {
        var sourceBytes = Encoding.UTF8.GetBytes(EscapedIfStep.Replace("{0}", scalar));
        var engine = new LintEngine();
        using var result = engine.Check(sourceBytes, ".github/workflows/escaped.yaml");
        var diagnostic = result.Diagnostics.First(d => d.RuleId == "if-expr-wrapper");

        await Assert.That(diagnostic.Fix is not null).IsTrue();

        var fixedBytes = FixEngine.Apply(sourceBytes, diagnostic.Fix!.Value.Edits);
        using var relinted = engine.Check(fixedBytes, ".github/workflows/escaped.yaml");

        await Assert.That(Encoding.UTF8.GetString(fixedBytes)).Contains(expectedLine);
        await Assert.That(relinted.Diagnostics.Any(d => d.RuleId is "if-expr-wrapper" or "if-cond" or null)).IsFalse();
    }

    // The fix removes the quotes only when the value is safe as a plain scalar. `: ` and ` #` are
    // not: the first starts a mapping value and the second a comment. A flow collection is not
    // either, because `{` and `}` are indicators there. In these cases the quotes and the source
    // text stay, and `${{ }}` is written inside them.
    [Test]
    [Arguments(EscapedIfStep, "\"github.ref == 'a\\x3a b'\"")]     // the decoded value holds `: `
    [Arguments(EscapedIfStep, "\"github.ref == 'a: b'\"")]          // the same without an escape
    [Arguments(EscapedIfStep, "'github.ref == ''a #b'''")]          // the decoded value holds ` #`
    [Arguments(EscapedIfStep, "\"github.ref == 'a #b'\"")]
    [Arguments(EscapedIfStep, "\"github.ref == 'a\\tb'\"")]         // a control character
    [Arguments(EscapedIfStep, "'github.ref == ''refs/heads/main'''")]
    [Arguments(EscapedIfStep, "\"github.ref == 'refs/heads/main'\"")]
    [Arguments(EscapedIfFlowStep, "\"github.ref == 'refs/heads/main'\"")]
    [Arguments(EscapedIfFlowStep, "'github.ref == ''refs/heads/main'''")]
    public async Task IfExprWrapperFix_OnQuotedCondition_LeavesAValidDocumentWithTheSameCondition(string template, string scalar)
    {
        var sourceBytes = Encoding.UTF8.GetBytes(template.Replace("{0}", scalar));
        var engine = new LintEngine();
        using var result = engine.Check(sourceBytes, ".github/workflows/escaped.yaml");
        var diagnostic = result.Diagnostics.First(d => d.RuleId == "if-expr-wrapper");
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);
        var condition = Encoding.UTF8.GetString(job.Steps[0].If.UnescapedValue);

        await Assert.That(diagnostic.Fix is not null).IsTrue();

        var fixedBytes = FixEngine.Apply(sourceBytes, diagnostic.Fix!.Value.Edits);
        using var relinted = engine.Check(fixedBytes, ".github/workflows/escaped.yaml");
        var remaining = relinted.Diagnostics.Where(d => d.RuleId is "if-expr-wrapper" or "if-cond" or null).Select(d => d.Message).ToArray();
        if (remaining.Length > 0)
        {
            Assert.Fail($"after the fix:\n{Encoding.UTF8.GetString(fixedBytes)}\n{string.Join("\n", remaining)}");
        }

        relinted.Workflow.Jobs.TryGetValue("build"u8, out var fixedJob);
        await Assert.That(Encoding.UTF8.GetString(fixedJob.Steps[0].If.UnescapedValue)).IsEqualTo("${{ " + condition + " }}");
    }

    // A plain condition in a flow collection cannot take the wrapper: `{` and `}` are indicators
    // there, and the scalar has no quotes that could keep them. The diagnostic has no fix.
    [Test]
    public async Task IfExprWrapperFix_OnPlainConditionInFlowMapping_IsNotOffered()
    {
        var sourceBytes = Encoding.UTF8.GetBytes(EscapedIfFlowStep.Replace("{0}", "github.ref == 'refs/heads/main'"));
        using var result = new LintEngine().Check(sourceBytes, ".github/workflows/escaped.yaml");
        var diagnostic = result.Diagnostics.First(d => d.RuleId == "if-expr-wrapper");

        await Assert.That(result.Diagnostics.Any(d => d.RuleId is null)).IsFalse();
        await Assert.That(diagnostic.Fix is null).IsTrue();
    }

    private static Diagnostic[] Lint(string template, string scalar, out int scalarStart, LintConfig? config = null)
    {
        var yaml = template.Replace("{0}", scalar);
        scalarStart = Encoding.UTF8.GetByteCount(yaml.AsSpan(0, yaml.IndexOf(scalar, StringComparison.Ordinal)));
        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), ".github/workflows/escaped.yaml", config);
        return result.Diagnostics.ToArray();
    }
}
