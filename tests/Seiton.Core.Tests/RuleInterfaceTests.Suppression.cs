using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Rules;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{
    [Test]
    public async Task DisableNextLine_StepIf_CommentAboveStep_DoesNotSuppressDiagnostic()
    {
        // Comment is above the step (- run:), NOT above the if: key.
        // disable-next-line targets the YAML line immediately following the comment.
        // The if-cond diagnostic reports on the if: key's line, which is a different line.
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    # seiton: disable-next-line if-cond
                    - run: echo ok
                      if: ${{ true }}
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var ifCondDiags = result.Diagnostics.Where(d => d.RuleId == "if-cond").ToArray();

        // Expect: diagnostic is NOT suppressed because comment targets the step line, not the if: line
        await Assert.That(ifCondDiags.Length).IsGreaterThanOrEqualTo(1);
    }

    [Test]
    public async Task DisableNextLine_StepIf_CommentAboveIfKey_SuppressesDiagnostic()
    {
        // Comment is directly above the if: key — this is the correct placement.
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo ok
                      # seiton: disable-next-line if-cond
                      if: ${{ true }}
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var ifCondDiags = result.Diagnostics.Where(d => d.RuleId == "if-cond").ToArray();

        // Expect: diagnostic IS suppressed because comment targets the if: line
        await Assert.That(ifCondDiags.Length).IsEqualTo(0);
    }

    [Test]
    public async Task DisableNextLine_JobIf_CommentAboveJobIfKey_SuppressesDiagnostic()
    {
        // Comment directly above job-level if: key.
        var yaml = """
        on: push
        jobs:
            build:
                # seiton: disable-next-line if-cond
                if: ${{ true }}
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var ifCondDiags = result.Diagnostics.Where(d => d.RuleId == "if-cond").ToArray();

        // Expect: suppressed
        await Assert.That(ifCondDiags.Length).IsEqualTo(0);
    }

    [Test]
    public async Task DisableNextLine_Matrix_CommentAboveStrategy_DiagnosticLineCheck()
    {
        // Comment is above strategy:, but matrix diagnostics report on positions
        // within the matrix structure (axis name, etc.), not on the strategy: line.
        var yaml = """
        on: push
        jobs:
            build:
                # seiton: disable-next-line matrix
                strategy:
                    matrix:
                        os: []
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var matrixDiags = result.Diagnostics.Where(d => d.RuleId == "matrix").ToArray();

        // The comment targets strategy: line (N+1), but matrix diagnostics are on deeper lines (axis name line).
        // Expect: NOT suppressed because diagnostic line != strategy: line
        await Assert.That(matrixDiags.Length).IsGreaterThanOrEqualTo(1);
    }

    [Test]
    public async Task DisableJob_Matrix_CheckBehavior()
    {
        var yaml = """
        # seiton: disable-job build matrix
        on: push
        jobs:
            build:
                strategy:
                    matrix:
                        os: []
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var matrixDiags = result.Diagnostics.Where(d => d.RuleId == "matrix").ToArray();
        var configErrors = result.Diagnostics.Where(d => d.RuleId is null).ToArray();

        // Check for config errors (e.g., "unknown job-id")
        var unknownJobErrors = configErrors.Where(d => d.Message.Contains("unknown job-id", StringComparison.Ordinal)).ToArray();

        // If there are unknown-job errors, disable-job didn't recognize the job ID
        await Assert.That(unknownJobErrors.Length).IsEqualTo(0);

        // Check if matrix was actually suppressed
        var matrixSuppressed = result.SuppressionSummary.SuppressedByRule.ContainsKey("matrix");

        // FIXED: disable-job now correctly suppresses matrix diagnostics because Job.Range
        // covers the full job mapping block, allowing TryFindJobIdForLine to attribute
        // diagnostics within the job body to the correct job.
        await Assert.That(matrixSuppressed).IsTrue();
        await Assert.That(matrixDiags).IsEmpty();
    }

    [Test]
    public async Task DisableNextLine_JobIfBlockScalar_CommentAboveIfKey_SuppressesDiagnostic()
    {
        // Block scalar if: | with a constant expression: GitHub trims the trailing \n in a workflow file.
        // IfCondRule adjusts diagnostic range back to indicator line.
        var yaml = """
        on: push
        jobs:
            build:
                # seiton: disable-next-line if-cond
                if: |
                    ${{ false }}
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var ifCondDiags = result.Diagnostics.Where(d => d.RuleId == "if-cond").ToArray();

        // IfCondRule adjusts block scalar diagnostic to the | indicator line (same as if: key line).
        // disable-next-line targets if: line → should suppress.
        await Assert.That(ifCondDiags.Length).IsEqualTo(0);
    }

    [Test]
    public async Task DisableNextLine_JobIfBlockScalar_WithoutComment_EmitsDiagnostic()
    {
        // Verify the block scalar actually triggers if-cond (baseline for suppression test).
        var yaml = """
        on: push
        jobs:
            build:
                if: |
                    ${{ false }}
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var ifCondDiags = result.Diagnostics.Where(d => d.RuleId == "if-cond").ToArray();

        // Block scalar if: | with a constant expression → reported at the | indicator
        await Assert.That(ifCondDiags.Length).IsGreaterThanOrEqualTo(1);
    }

    [Test]
    public async Task DisableNextLine_StepIfBlockScalar_CommentAboveIfKey_SuppressesDiagnostic()
    {
        // Step-level block scalar if: |
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - name: ok
                      # seiton: disable-next-line if-cond
                      if: |
                          ${{ false }}
                      run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var ifCondDiags = result.Diagnostics.Where(d => d.RuleId == "if-cond").ToArray();

        // Same block scalar adjustment: diagnostic should be on the if: line → suppressed.
        await Assert.That(ifCondDiags.Length).IsEqualTo(0);
    }

    [Test]
    public async Task DisableNextLine_CommaSeparatedRuleIds_SuppressesAll()
    {
        // Comma-separated is the supported format for multiple rule IDs.
        var yaml = """
        on: push
        jobs:
            # seiton: disable-next-line job-timeout-minutes-required, job-permissions-required
            build:
                runs-on: ubuntu-24.04
                steps:
                    - run: echo test
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        // Both comma-separated rule IDs should be suppressed
        await Assert.That(result.Diagnostics.Any(d => d.RuleId == "job-timeout-minutes-required")).IsFalse();
        await Assert.That(result.Diagnostics.Any(d => d.RuleId == "job-permissions-required")).IsFalse();
    }

    [Test]
    public async Task DisableNextLine_SpaceSeparatedRuleIds_SuppressesBothRules()
    {
        // Space-separated rule IDs are accepted, matching comma-separated rule lists.
        var yaml = """
        on: push
        jobs:
            # seiton: disable-next-line job-timeout-minutes-required job-permissions-required
            build:
                runs-on: ubuntu-24.04
                steps:
                    - run: echo test
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        var configErrors = result.Diagnostics.Where(d => d.RuleId is null && d.Message.Contains("unknown rule-id", StringComparison.Ordinal)).ToArray();
        await Assert.That(configErrors).IsEmpty();
        await Assert.That(result.Diagnostics.Any(d => d.RuleId == "job-timeout-minutes-required")).IsFalse();
        await Assert.That(result.Diagnostics.Any(d => d.RuleId == "job-permissions-required")).IsFalse();
    }

    [Test]
    public async Task DisableJob_RunnerNoLatest_SuppressesDiagnostic()
    {
        var yaml = """
        # seiton: disable-job build runner-no-latest
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var runnerDiags = result.Diagnostics.Where(d => d.RuleId == "runner-no-latest").ToArray();

        await Assert.That(runnerDiags).IsEmpty();
        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("runner-no-latest")).IsTrue();
    }

    [Test]
    public async Task DisableJob_IfCond_SuppressesDiagnostic()
    {
        var yaml = """
        # seiton: disable-job build if-cond
        on: push
        jobs:
            build:
                if: true
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var ifCondDiags = result.Diagnostics.Where(d => d.RuleId == "if-cond").ToArray();

        await Assert.That(ifCondDiags).IsEmpty();
        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("if-cond")).IsTrue();
    }

    [Test]
    public async Task DisableJob_MultipleJobs_SuppressesOnlyTargetJob()
    {
        var yaml = """
        # seiton: disable-job build runner-no-latest
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo build
            test:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo test
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var runnerDiags = result.Diagnostics.Where(d => d.RuleId == "runner-no-latest").ToArray();

        // Only 'test' job should still have runner-no-latest diagnostics
        await Assert.That(runnerDiags.Length).IsEqualTo(1);
        // The remaining diagnostic should be on 'test' job line
        await Assert.That(runnerDiags[0].Location.StartLine).IsGreaterThanOrEqualTo(10);
        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("runner-no-latest")).IsTrue();
    }

    [Test]
    public async Task DisableJob_JobTimeoutMinutesRequired_SuppressesDiagnostic()
    {
        var yaml = """
        # seiton: disable-job build job-timeout-minutes-required
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                permissions: {}
                steps:
                    - run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var timeoutDiags = result.Diagnostics.Where(d => d.RuleId == "job-timeout-minutes-required").ToArray();

        await Assert.That(timeoutDiags).IsEmpty();
        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("job-timeout-minutes-required")).IsTrue();
    }

    [Test]
    public async Task ConfigExclusion_Jobs_Matrix_SuppressesDiagnostic()
    {
        var yaml = """
        on: push
        jobs:
            build:
                strategy:
                    matrix:
                        os: []
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo ok
        """;

        var config = new LintConfig
        {
            Exclusions =
            [
                new LintExclusion("**/*.yml", ["matrix"], Jobs: ["build"]),
            ],
        };

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "workflows/main.yml", config);
        var matrixDiags = result.Diagnostics.Where(d => d.RuleId == "matrix").ToArray();

        await Assert.That(matrixDiags).IsEmpty();
        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("matrix")).IsTrue();
    }

    [Test]
    public async Task ConfigExclusion_Jobs_RunnerNoLatest_SuppressesDiagnostic()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo ok
        """;

        var config = new LintConfig
        {
            Exclusions =
            [
                new LintExclusion("**/*.yml", ["runner-no-latest"], Jobs: ["build"]),
            ],
        };

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "workflows/main.yml", config);
        var runnerDiags = result.Diagnostics.Where(d => d.RuleId == "runner-no-latest").ToArray();

        await Assert.That(runnerDiags).IsEmpty();
        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("runner-no-latest")).IsTrue();
    }

    [Test]
    public async Task ConfigExclusion_Jobs_NullRules_SuppressesAllJobBodyDiagnostics()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                steps:
                    - uses: actions/checkout@v4
            test:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo test
        """;

        var config = new LintConfig
        {
            Exclusions =
            [
                new LintExclusion("**/*.yml", Rules: null, Jobs: ["build"]),
            ],
        };

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "workflows/main.yml", config);

        // 'build' job diagnostics (runner-no-latest, action-ref, job-permissions-required, etc.) should be suppressed
        // 'test' job should still have runner-no-latest diagnostic (not excluded)
        var testRunnerDiags = result.Diagnostics.Where(d => d.RuleId == "runner-no-latest").ToArray();
        await Assert.That(testRunnerDiags.Length).IsEqualTo(1);
        await Assert.That(result.SuppressionSummary.TotalSuppressed).IsGreaterThanOrEqualTo(1);
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.ConfigJob)).IsTrue();
    }

    [Test]
    public async Task DisableJob_CheckoutPersistCredentials_SuppressesStepDiagnostic()
    {
        var yaml = """
        # seiton: disable-job build checkout-persist-credentials
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions:
                    contents: read
                steps:
                    - uses: actions/checkout@692973e3d937129bcbf40652eb9f2f61becf3332
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var checkoutDiags = result.Diagnostics.Where(d => d.RuleId == "checkout-persist-credentials").ToArray();

        await Assert.That(checkoutDiags).IsEmpty();
        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("checkout-persist-credentials")).IsTrue();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineJob)).IsTrue();
    }

    [Test]
    public async Task DisableJob_IfExprWrapper_SuppressesJobIfDiagnostic()
    {
        var yaml = """
        # seiton: disable-job build if-expr-wrapper
        on: push
        jobs:
            build:
                if: github.ref == 'refs/heads/main'
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var wrapperDiags = result.Diagnostics.Where(d => d.RuleId == "if-expr-wrapper").ToArray();

        await Assert.That(wrapperDiags).IsEmpty();
        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("if-expr-wrapper")).IsTrue();
    }

    [Test]
    public async Task DisableJob_JobPermissionsRequired_SuppressesJobIdLineDiagnostic()
    {
        // job-permissions-required reports on the job ID line — verify it's still suppressed
        var yaml = """
        # seiton: disable-job build job-permissions-required
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                steps:
                    - run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var permsDiags = result.Diagnostics.Where(d => d.RuleId == "job-permissions-required").ToArray();

        await Assert.That(permsDiags).IsEmpty();
        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("job-permissions-required")).IsTrue();
    }

    [Test]
    public async Task DisableJob_MultipleRulesCommaSeparated_SuppressesAll()
    {
        var yaml = """
        # seiton: disable-job build runner-no-latest, job-timeout-minutes-required
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                permissions: {}
                steps:
                    - run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var runnerDiags = result.Diagnostics.Where(d => d.RuleId == "runner-no-latest").ToArray();
        var timeoutDiags = result.Diagnostics.Where(d => d.RuleId == "job-timeout-minutes-required").ToArray();

        await Assert.That(runnerDiags).IsEmpty();
        await Assert.That(timeoutDiags).IsEmpty();
        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("runner-no-latest")).IsTrue();
        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("job-timeout-minutes-required")).IsTrue();
    }

    [Test]
    public async Task DisableJob_MissingRuleId_ReportsConfigurationError()
    {
        var yaml = """
        # seiton: disable-job build
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var configErrors = result.Diagnostics.Where(d =>
            d.RuleId is null
            && d.Message.Contains("disable-job requires", StringComparison.Ordinal)).ToArray();

        await Assert.That(configErrors.Length).IsEqualTo(1);
    }

    [Test]
    public async Task DisableJob_SuppressionSourceIsInlineJob()
    {
        var yaml = """
        # seiton: disable-job build runner-no-latest
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineJob)).IsTrue();
        await Assert.That(result.SuppressionSummary.Records.All(x =>
            x.Source != SuppressionSource.ConfigJob)).IsTrue();
    }

    [Test]
    public async Task DisableJob_DoesNotAffectOtherJobs_ThreeJobs()
    {
        var yaml = """
        # seiton: disable-job build runner-no-latest
        on: push
        jobs:
            lint:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo lint
            build:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo build
            deploy:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo deploy
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var runnerDiags = result.Diagnostics.Where(d => d.RuleId == "runner-no-latest").ToArray();

        // lint and deploy should still have runner-no-latest diagnostics
        await Assert.That(runnerDiags.Length).IsEqualTo(2);
        // build should be suppressed
        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("runner-no-latest")).IsTrue();
        await Assert.That(result.SuppressionSummary.SuppressedByRule["runner-no-latest"]).IsEqualTo(1);
    }

    [Test]
    public async Task DisableJob_MultipleJobsDifferentRules_SuppressesCorrectly()
    {
        var yaml = """
        # seiton: disable-job build runner-no-latest
        # seiton: disable-job test job-timeout-minutes-required
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo build
            test:
                runs-on: ubuntu-24.04
                permissions: {}
                steps:
                    - run: echo test
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        // build: runner-no-latest suppressed, timeout-minutes NOT suppressed (has timeout)
        var buildRunnerDiags = result.Diagnostics.Where(d => d.RuleId == "runner-no-latest").ToArray();
        await Assert.That(buildRunnerDiags).IsEmpty();

        // test: runner-no-latest NOT suppressed (uses ubuntu-24.04 which isn't latest), timeout suppressed
        var testTimeoutDiags = result.Diagnostics.Where(d => d.RuleId == "job-timeout-minutes-required").ToArray();
        await Assert.That(testTimeoutDiags).IsEmpty();
    }

    [Test]
    public async Task DisableJob_AndDisableNextLine_BothApply()
    {
        var yaml = """
        # seiton: disable-job build runner-no-latest
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    # seiton: disable-next-line if-cond
                    - if: true
                      run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        // runner-no-latest suppressed by disable-job
        var runnerDiags = result.Diagnostics.Where(d => d.RuleId == "runner-no-latest").ToArray();
        await Assert.That(runnerDiags).IsEmpty();

        // if-cond suppressed by disable-next-line
        var ifCondDiags = result.Diagnostics.Where(d => d.RuleId == "if-cond").ToArray();
        await Assert.That(ifCondDiags).IsEmpty();

        // Both suppression sources should appear
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineJob)).IsTrue();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineNextLine)).IsTrue();
    }

    [Test]
    public async Task DisableStep_RunBlockScalarSuppressesDiagnosticInsideStep()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                env:
                    SYNCED_COSIGN_PRIVATE_KEY: ${{ secrets.SYNCED_COSIGN_PRIVATE_KEY }}
                steps:
                    # seiton: disable-step unredacted-secrets
                    - name: Setup Cosign keys
                      run: |
                        echo "${SYNCED_COSIGN_PRIVATE_KEY}" > cosign.key
                        chmod 600 cosign.key
        """;

        using var result = new LintEngine([new UnredactedSecretsRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var secretDiags = result.Diagnostics.Where(d => d.RuleId == "unredacted-secrets").ToArray();

        await Assert.That(secretDiags).IsEmpty();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsTrue();
    }

    // The value range of `run:` ends on its first line, so these diagnostics are behind it in the same step.
    [Test]
    public async Task DisableStep_DiagnosticBehindTheFirstLineOfRun_IsSuppressed()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                env:
                    SYNCED_COSIGN_PRIVATE_KEY: ${{ secrets.SYNCED_COSIGN_PRIVATE_KEY }}
                steps:
                    # seiton: disable-step unredacted-secrets if-cond
                    - name: Setup Cosign keys
                      run: |
                        set -eu
                        echo "${SYNCED_COSIGN_PRIVATE_KEY}" > cosign.key
                      if: ${{ true }}
        """;

        using var result = new LintEngine([new UnredactedSecretsRule(), new IfCondRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        await Assert.That(result.Diagnostics.Where(d => d.RuleId is "unredacted-secrets" or "if-cond")).IsEmpty();
        await Assert.That(result.SuppressionSummary.Records.Count(x => x.Source == SuppressionSource.InlineStep)).IsEqualTo(2);
    }

    // The last step ends where a key of the job or the next job starts.
    [Test]
    public async Task DisableStep_OnTheLastStep_DoesNotSuppressTheJobKeysAndTheNextJob()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                steps:
                    # seiton: disable-step if-cond
                    - run: echo a
                if: ${{ true }}
            test:
                if: ${{ true }}
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo b
        """;

        using var result = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        await Assert.That(result.Diagnostics.Count(d => d.RuleId == "if-cond")).IsEqualTo(2);
    }

    // The comment is at the indent of the dash, where the next step item would end the step.
    [Test]
    public async Task DisableStep_CommentAtTheIndentOfTheDash_DoesNotEndTheStep()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                steps:
                    # seiton: disable-step if-cond
                    - run: echo a
                    # a comment
                      if: ${{ true }}
        """;

        using var result = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        await Assert.That(result.Diagnostics.Where(d => d.RuleId == "if-cond")).IsEmpty();
        await Assert.That(result.SuppressionSummary.Records.Count(x => x.Source == SuppressionSource.InlineStep)).IsEqualTo(1);
    }

    // The dash is at the indent of the job keys, so the job `if:` behind the step is not indented more than the dash.
    // The step `if:` shows that the directive applies to the step.
    [Test]
    public async Task DisableStep_StepsAtTheIndentOfTheJobKeys_EndsBeforeTheNextJobKey()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                steps:
                # seiton: disable-step if-cond
                - run: echo a
                  if: ${{ true }}
                if: ${{ true }}
        """;

        using var result = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        await Assert.That(result.Diagnostics.Count(d => d.RuleId == "if-cond")).IsEqualTo(1);
        await Assert.That(result.SuppressionSummary.Records.Count(x => x.Source == SuppressionSource.InlineStep)).IsEqualTo(1);
    }

    [Test]
    public async Task DisableStep_DoesNotSuppressFollowingStep()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                env:
                    FIRST_SECRET: ${{ secrets.FIRST_SECRET }}
                    SECOND_SECRET: ${{ secrets.SECOND_SECRET }}
                steps:
                    # seiton: disable-step unredacted-secrets
                    - name: Suppressed
                      run: echo "${FIRST_SECRET}"
                    - name: Unsuppressed
                      run: echo "${SECOND_SECRET}"
        """;

        using var result = new LintEngine([new UnredactedSecretsRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var secretDiags = result.Diagnostics.Where(d => d.RuleId == "unredacted-secrets").ToArray();

        await Assert.That(secretDiags.Length).IsEqualTo(1);
        await Assert.That(secretDiags[0].Message).Contains("SECOND_SECRET");
    }

    [Test]
    public async Task DisableStep_NestedSequenceBeforeRun_BindsStepItemNotNestedItem()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                env:
                    TOKEN: ${{ secrets.TOKEN }}
                steps:
                    # seiton: disable-step unredacted-secrets
                    - name: Suppressed
                      with:
                        args:
                          - --example
                      run: echo "${TOKEN}"
        """;

        using var result = new LintEngine([new UnredactedSecretsRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var configErrors = result.Diagnostics.Where(d =>
            d.RuleId is null
            && d.Message.Contains("disable-step requires a following step item", StringComparison.Ordinal)).ToArray();
        var secretDiags = result.Diagnostics.Where(d => d.RuleId == "unredacted-secrets").ToArray();

        await Assert.That(configErrors).IsEmpty();
        await Assert.That(secretDiags).IsEmpty();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsTrue();
    }

    // The range of a wait step is its first target, which here is on a line that starts with `-`.
    [Test]
    public async Task DisableStep_WaitWithBlockSequenceOfTargets_SuppressesDiagnostic()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                steps:
                    # seiton: disable-step background-steps
                    - wait:
                        - missing
        """;

        using var result = new LintEngine([new BackgroundStepsRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        await Assert.That(result.Diagnostics.Where(d => d.RuleId is null || d.RuleId == "background-steps")).IsEmpty();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsTrue();
    }

    // The first key of the step is on the line after the dash.
    [Test]
    public async Task DisableStep_WaitOnTheLineAfterTheDash_SuppressesDiagnostic()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                steps:
                    # seiton: disable-step background-steps
                    - # wait for the build
                      wait:
                        - missing
        """;

        using var result = new LintEngine([new BackgroundStepsRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        await Assert.That(result.Diagnostics.Where(d => d.RuleId is null || d.RuleId == "background-steps")).IsEmpty();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsTrue();
    }

    // The keys of the step are indented one space more than the dash.
    [Test]
    public async Task DisableStep_KeysOneSpaceDeeperThanTheDash_SuppressesDiagnostic()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                env:
                    TOKEN: ${{ secrets.TOKEN }}
                steps:
                    # seiton: disable-step unredacted-secrets
                    -
                     run: |
                         echo "${TOKEN}"
        """;

        using var result = new LintEngine([new UnredactedSecretsRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        await Assert.That(result.Diagnostics.Where(d => d.RuleId is null || d.RuleId == "unredacted-secrets")).IsEmpty();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsTrue();
    }

    // The first key of the step is an alias, whose position is where its anchor is.
    [Test]
    public async Task DisableStep_FirstKeyIsAnAlias_SuppressesDiagnostic()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                env:
                    TOKEN: ${{ secrets.TOKEN }}
                steps:
                    - &step_name name: First
                      run: echo first
                    # seiton: disable-step unredacted-secrets
                    - *step_name : Second
                      run: echo "${TOKEN}"
        """;

        using var result = new LintEngine([new UnredactedSecretsRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        await Assert.That(result.Diagnostics.Where(d => d.RuleId is null || d.RuleId == "unredacted-secrets")).IsEmpty();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsTrue();
    }

    // The steps are a flow sequence, so no dash belongs to them. The dash above is a label of runs-on.
    [Test]
    public async Task DisableStep_BeforeRunsOnLabelAndFlowSteps_ReportsConfigurationError()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on:
                    # seiton: disable-step if-cond
                    - ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                steps: [
                     { if: true, run: echo hi }
                    ]
        """;

        using var result = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var configErrors = result.Diagnostics.Where(d =>
            d.RuleId is null
            && d.Message.Contains("disable-step requires a following step item", StringComparison.Ordinal)).ToArray();

        await Assert.That(configErrors.Length).IsEqualTo(1);
        await Assert.That(result.Diagnostics.Any(d => d.RuleId == "if-cond")).IsTrue();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsFalse();
    }

    // The key `steps` has a property, so its line starts with `&` or `!`, but it is not a line of properties only.
    [Test]
    [Arguments("&steps_key steps")]
    [Arguments("!!str steps")]
    public async Task DisableStep_BeforeRunsOnLabelAndFlowStepsOnKeyWithProperty_ReportsConfigurationError(string stepsKey)
    {
        var yaml = $$"""
        on: push
        jobs:
            build:
                timeout-minutes: 10
                permissions: {}
                runs-on:
                    # seiton: disable-step if-cond
                    - ubuntu-24.04
                {{stepsKey}}: [{ if: true, run: echo hi }]
        """;

        using var result = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var configErrors = result.Diagnostics.Where(d =>
            d.RuleId is null
            && d.Message.Contains("disable-step requires a following step item", StringComparison.Ordinal)).ToArray();

        await Assert.That(configErrors.Length).IsEqualTo(1);
        await Assert.That(result.Diagnostics.Any(d => d.RuleId == "if-cond")).IsTrue();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsFalse();
    }

    // A line of a quoted scalar in the step before starts with `-`. The steps are a flow sequence, so no dash belongs to them.
    [Test]
    public async Task DisableStep_DashLineInQuotedScalarOfFlowStepBefore_ReportsConfigurationError()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                steps: [
                    {run: "echo a
                    # seiton: disable-step if-cond
                    - b"},
                    {if: true, run: echo c}
                    ]
        """;

        using var result = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var configErrors = result.Diagnostics.Where(d =>
            d.RuleId is null
            && d.Message.Contains("disable-step requires a following step item", StringComparison.Ordinal)).ToArray();

        await Assert.That(configErrors.Length).IsEqualTo(1);
        await Assert.That(result.Diagnostics.Any(d => d.RuleId == "if-cond")).IsTrue();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsFalse();
    }

    // The first key is an explicit key (`?`) on the line after the dash.
    [Test]
    public async Task DisableStep_ExplicitWaitKeyOnTheLineAfterTheDash_SuppressesDiagnostic()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                steps:
                    # seiton: disable-step background-steps
                    -
                      ? wait
                      :
                        - missing
        """;

        using var result = new LintEngine([new BackgroundStepsRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        await Assert.That(result.Diagnostics.Where(d => d.RuleId is null || d.RuleId == "background-steps")).IsEmpty();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsTrue();
    }

    // A flow mapping step whose keys are on the lines after the dash, at the indent of the dash.
    [Test]
    public async Task DisableStep_MultiLineFlowMappingStep_SuppressesDiagnostic()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                env:
                    TOKEN: ${{ secrets.TOKEN }}
                steps:
                    # seiton: disable-step unredacted-secrets
                    - {
                    name: Print,
                      run: 'echo "${TOKEN}"' }
        """;

        using var result = new LintEngine([new UnredactedSecretsRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        await Assert.That(result.Diagnostics.Where(d => d.RuleId is null || d.RuleId == "unredacted-secrets")).IsEmpty();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsTrue();
    }

    // The diagnostics of a step read through an alias are at its anchor, so the directive cannot suppress them.
    [Test]
    public async Task DisableStep_BeforeAliasOfWholeStep_ReportsConfigurationError()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                env:
                    TOKEN: ${{ secrets.TOKEN }}
                steps:
                    - &print
                      run: echo "${TOKEN}"
                    # seiton: disable-step unredacted-secrets
                    - *print
        """;

        using var result = new LintEngine([new UnredactedSecretsRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var configErrors = result.Diagnostics.Where(d =>
            d.RuleId is null
            && d.Message.Contains("disable-step requires a following step item", StringComparison.Ordinal)).ToArray();

        await Assert.That(configErrors.Length).IsEqualTo(1);
        await Assert.That(result.Diagnostics.Any(d => d.RuleId == "unredacted-secrets")).IsTrue();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsFalse();
    }

    // The value of the aliased first key continues on a line that starts with `-`.
    [Test]
    public async Task DisableStep_AliasedFirstKeyWithValueContinuedOnDashLine_SuppressesDiagnostic()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                env:
                    TOKEN: ${{ secrets.TOKEN }}
                steps:
                    - &step_name name: First
                      run: echo first
                    # seiton: disable-step unredacted-secrets
                    - *step_name : "Second
                     - part"
                      run: echo "${TOKEN}"
        """;

        using var result = new LintEngine([new UnredactedSecretsRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        await Assert.That(result.Diagnostics.Where(d => d.RuleId is null || d.RuleId == "unredacted-secrets")).IsEmpty();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsTrue();
    }

    // The range of the step is the run: value, and the first line of the block scalar starts with `-`.
    [Test]
    public async Task DisableStep_RunBlockScalarFirstLineStartsWithDash_SuppressesDiagnostic()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                env:
                    TOKEN: ${{ secrets.TOKEN }}
                steps:
                    # seiton: disable-step unredacted-secrets
                    - run: |
                        - echo "${TOKEN}"
        """;

        using var result = new LintEngine([new UnredactedSecretsRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");

        await Assert.That(result.Diagnostics.Where(d => d.RuleId is null || d.RuleId == "unredacted-secrets")).IsEmpty();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsTrue();
    }

    [Test]
    public async Task DisableStep_BlanksCommentsAndMultipleDirectives_TargetSameStep()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                env:
                    TOKEN: ${{ secrets.TOKEN }}
                steps:
                    # seiton: disable-step unredacted-secrets

                    # reason: this step intentionally writes a local secret file in docs
                    # seiton: disable-step if-cond
                    - if: true
                      run: echo "${TOKEN}"
        """;

        using var result = new LintEngine([new UnredactedSecretsRule(), new IfCondRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var secretDiags = result.Diagnostics.Where(d => d.RuleId == "unredacted-secrets").ToArray();
        var ifCondDiags = result.Diagnostics.Where(d => d.RuleId == "if-cond").ToArray();

        await Assert.That(secretDiags).IsEmpty();
        await Assert.That(ifCondDiags).IsEmpty();
        await Assert.That(result.SuppressionSummary.Records.Count(x => x.Source == SuppressionSource.InlineStep)).IsEqualTo(2);
    }

    [Test]
    public async Task DisableStep_NotBeforeStepItem_ReportsConfigurationError()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                # seiton: disable-step unredacted-secrets
                steps:
                    - run: echo ok
        """;

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var configErrors = result.Diagnostics.Where(d =>
            d.RuleId is null
            && d.Message.Contains("disable-step requires a following step item", StringComparison.Ordinal)).ToArray();

        await Assert.That(configErrors.Length).IsEqualTo(1);
    }

    [Test]
    public async Task DisableStep_NextSequenceItemIsNotStep_ReportsConfigurationError()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                env:
                    TOKEN: ${{ secrets.TOKEN }}
                services:
                    redis:
                        image: redis
                        ports:
                            # seiton: disable-step unredacted-secrets
                            - 6379:6379
                steps:
                    - run: echo "${TOKEN}"
        """;

        using var result = new LintEngine([new UnredactedSecretsRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var configErrors = result.Diagnostics.Where(d =>
            d.RuleId is null
            && d.Message.Contains("disable-step requires a following step item", StringComparison.Ordinal)).ToArray();
        var secretDiags = result.Diagnostics.Where(d => d.RuleId == "unredacted-secrets").ToArray();

        await Assert.That(configErrors.Length).IsEqualTo(1);
        await Assert.That(secretDiags.Length).IsEqualTo(1);
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsFalse();
    }

    [Test]
    public async Task DisableStep_CompositeActionStep_SuppressesDiagnostic()
    {
        var yaml = """
        name: demo
        description: demo composite action
        runs:
          using: composite
          steps:
            # seiton: disable-step if-cond
            - name: Setup Cosign keys
              if: true
              run: |
                echo "${SYNCED_COSIGN_PRIVATE_KEY}" > cosign.key
              shell: bash
              env:
                SYNCED_COSIGN_PRIVATE_KEY: ${{ secrets.SYNCED_COSIGN_PRIVATE_KEY }}
        """;

        using var result = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(yaml), ".github/actions/demo/action.yml");
        var ifCondDiags = result.Diagnostics.Where(d => d.RuleId == "if-cond").ToArray();

        await Assert.That(ifCondDiags).IsEmpty();
        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.InlineStep)).IsTrue();
    }

    [Test]
    public async Task ConfigExclusion_Jobs_MultipleJobIds_SuppressesBoth()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo build
            test:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo test
            deploy:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo deploy
        """;

        var config = new LintConfig
        {
            Exclusions =
            [
                new LintExclusion("**/*.yml", ["runner-no-latest"], Jobs: ["build", "test"]),
            ],
        };

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "workflows/main.yml", config);
        var runnerDiags = result.Diagnostics.Where(d => d.RuleId == "runner-no-latest").ToArray();

        // deploy uses ubuntu-24.04 which doesn't have -latest, so no diagnostic expected for deploy either
        // build and test use ubuntu-latest, but they're excluded
        await Assert.That(runnerDiags).IsEmpty();
        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("runner-no-latest")).IsTrue();
        await Assert.That(result.SuppressionSummary.SuppressedByRule["runner-no-latest"]).IsEqualTo(2);
    }

    [Test]
    public async Task ConfigExclusion_Jobs_StepLevelRule_SuppressesInTargetJob()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions:
                    contents: read
                steps:
                    - uses: actions/checkout@692973e3d937129bcbf40652eb9f2f61becf3332
            test:
                runs-on: ubuntu-24.04
                timeout-minutes: 10
                permissions:
                    contents: read
                steps:
                    - uses: actions/checkout@692973e3d937129bcbf40652eb9f2f61becf3332
        """;

        var config = new LintConfig
        {
            Exclusions =
            [
                new LintExclusion("**/*.yml", ["checkout-persist-credentials"], Jobs: ["build"]),
            ],
        };

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "workflows/main.yml", config);
        var checkoutDiags = result.Diagnostics.Where(d => d.RuleId == "checkout-persist-credentials").ToArray();

        // build's checkout-persist-credentials suppressed, test's should remain
        await Assert.That(checkoutDiags.Length).IsEqualTo(1);
        // The remaining diagnostic should be in the test job
        await Assert.That(checkoutDiags[0].Location.StartLine).IsGreaterThanOrEqualTo(13);
    }

    [Test]
    public async Task ConfigExclusion_Jobs_DifferentRulesPerJob()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                permissions: {}
                steps:
                    - run: echo build
            test:
                runs-on: ubuntu-latest
                permissions: {}
                steps:
                    - run: echo test
        """;

        var config = new LintConfig
        {
            Exclusions =
            [
                new LintExclusion("**/*.yml", ["runner-no-latest"], Jobs: ["build"]),
                new LintExclusion("**/*.yml", ["job-timeout-minutes-required"], Jobs: ["test"]),
            ],
        };

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "workflows/main.yml", config);

        // build: runner-no-latest suppressed, but job-timeout-minutes-required should still appear
        var buildTimeout = result.Diagnostics.Where(d => d.RuleId == "job-timeout-minutes-required" && d.Location.StartLine <= 7).ToArray();
        await Assert.That(buildTimeout.Length).IsEqualTo(1);

        // test: job-timeout-minutes-required suppressed, but runner-no-latest should still appear
        var testRunner = result.Diagnostics.Where(d => d.RuleId == "runner-no-latest" && d.Location.StartLine >= 8).ToArray();
        await Assert.That(testRunner.Length).IsEqualTo(1);

        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("runner-no-latest")).IsTrue();
        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("job-timeout-minutes-required")).IsTrue();
    }

    [Test]
    public async Task ConfigExclusion_Jobs_SuppressionSourceIsConfigJob()
    {
        var yaml = """
        on: push
        jobs:
            build:
                runs-on: ubuntu-latest
                timeout-minutes: 10
                permissions: {}
                steps:
                    - run: echo ok
        """;

        var config = new LintConfig
        {
            Exclusions =
            [
                new LintExclusion("**/*.yml", ["runner-no-latest"], Jobs: ["build"]),
            ],
        };

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "workflows/main.yml", config);

        await Assert.That(result.SuppressionSummary.Records.Any(x => x.Source == SuppressionSource.ConfigJob)).IsTrue();
    }

    // Config exclusion: additional job-scoped scenarios
    // ──────────────────────────────────────────────────────────────────────

    [Test]
    public async Task ConfigExclusion_Jobs_ReusableWorkflowCall_SuppressesDiagnostic()
    {
        var yaml = """
        on: push
        jobs:
            call:
                uses: org/repo/.github/workflows/reusable.yml@main
                secrets: inherit
        """;

        var config = new LintConfig
        {
            Exclusions =
            [
                new LintExclusion("**/*.yml", ["deny-inherit-secrets"], Jobs: ["call"]),
            ],
        };

        using var result = new LintEngine().Check(Encoding.UTF8.GetBytes(yaml), "workflows/main.yml", config);
        var inheritDiags = result.Diagnostics.Where(d => d.RuleId == "deny-inherit-secrets").ToArray();

        await Assert.That(inheritDiags).IsEmpty();
        await Assert.That(result.SuppressionSummary.SuppressedByRule.ContainsKey("deny-inherit-secrets")).IsTrue();
    }

    // The text around ${{ }} makes if-cond report every header form, so a missing report cannot pass as suppressed.
    [Test]
    [Arguments("|")]
    [Arguments("|-")]
    [Arguments("|+")]
    [Arguments(">")]
    [Arguments(">-")]
    [Arguments("|2-")]
    [Arguments("|- # note")]
    [Arguments("| # note")]
    [Arguments("!!str |-")]
    public async Task DisableNextLine_BlockScalarIf_CommentAboveIfKey_SuppressesIfCond(string header)
    {
        static string Workflow(string header, string comment) => $$$"""
            on: push
            jobs:
                build:
            {{{comment}}}        if: {{{header}}}
                      x ${{ github.event_name == 'push' }}
                    runs-on: ubuntu-24.04
                    steps:
                        - run: echo ok
            {{{comment}}}              if: {{{header}}}
                            x ${{ github.event_name == 'push' }}
                        - run: echo after
            """;

        using var reported = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(Workflow(header, "")), "test.yml");
        var lines = reported.Diagnostics.Where(static d => d.RuleId == "if-cond").Select(static d => d.Location.StartLine).ToArray();
        await Assert.That(lines).IsEquivalentTo([4, 9]);

        using var suppressed = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(Workflow(header, "        # seiton: disable-next-line if-cond\n")), "test.yml");
        await Assert.That(suppressed.Diagnostics.Where(static d => d.RuleId == "if-cond")).IsEmpty();
    }

    [Test]
    [Arguments("|")]
    [Arguments("|-")]
    public async Task DisableNextLine_BlockScalarIfAtEndOfFile_CommentAboveIfKey_SuppressesIfCond(string header)
    {
        static string Workflow(string header, string comment) => $$$"""
            on: push
            jobs:
                build:
                    runs-on: ubuntu-24.04
                    steps:
                        - run: echo ok
            {{{comment}}}              if: {{{header}}}
                            x ${{ github.event_name == 'push' }}
            """;

        using var reported = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(Workflow(header, "")), "test.yml");
        var lines = reported.Diagnostics.Where(static d => d.RuleId == "if-cond").Select(static d => d.Location.StartLine).ToArray();
        await Assert.That(lines).IsEquivalentTo([7]);

        using var suppressed = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(Workflow(header, "        # seiton: disable-next-line if-cond\n")), "test.yml");
        await Assert.That(suppressed.Diagnostics.Where(static d => d.RuleId == "if-cond")).IsEmpty();
    }

    // The value separator of an explicit key is on the line below the key, and a comment after the key can hold ': |'.
    // Only the separator that YAML reads decides whether the value is a block scalar.
    [Test]
    [Arguments("? if\n    : |", 4)]
    [Arguments("? if # note\n    : |-", 4)]
    [Arguments("\"if\": |", 4)]
    [Arguments("'if': |-", 4)]
    [Arguments("\"i\\x66\": |", 4)]
    [Arguments("? if # note\r    : |", 4)]
    [Arguments("? if # note : |\n    : x ${{ github.event_name == 'push' }}", 5)]
    [Arguments("? if # note : |\n    :\n      x ${{ github.event_name == 'push' }}", 6)]
    public async Task IfCond_KeySpelling_ReportsOnSeparatorOfYaml(string ifEntry, int line)
    {
        var content = ifEntry.Contains("x ${{", StringComparison.Ordinal) ? "" : "\n      x ${{ github.event_name == 'push' }}";
        static string Workflow(string ifEntry, string content, string comment) => $$$"""
            on: push
            jobs:
              build:
            {{{comment}}}    {{{ifEntry}}}{{{content}}}
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ok
            """;

        using var reported = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(Workflow(ifEntry, content, "")), "test.yml");
        var lines = reported.Diagnostics.Where(static d => d.RuleId == "if-cond").Select(static d => d.Location.StartLine).ToArray();
        await Assert.That(lines).IsEquivalentTo([line]);

        // A comment above the key suppresses exactly the reports on the key line.
        using var commented = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(Workflow(ifEntry, content, "    # seiton: disable-next-line if-cond\n")), "test.yml");
        var remaining = commented.Diagnostics.Count(static d => d.RuleId == "if-cond");
        await Assert.That(remaining).IsEqualTo(line == 4 ? 0 : 1);
    }

    // A plain or quoted value below if: is not a block scalar, even after a comment that holds '|' or '>'.
    [Test]
    [Arguments("\n      x ${{ github.event_name == 'push' }}", 5)]
    [Arguments(" # a | b > c\n      x ${{ github.event_name == 'push' }}", 5)]
    [Arguments("\n      # |\n      'x ${{ github.event_name == ''push'' }}'", 6)]
    public async Task IfCond_ValueBelowIfKeyThatIsNotBlockScalar_ReportsAtValue(string afterKey, int line)
    {
        var yaml = $$$"""
            on: push
            jobs:
              build:
                if:{{{afterKey}}}
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ok
            """;

        using var result = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var lines = result.Diagnostics.Where(static d => d.RuleId == "if-cond").Select(static d => d.Location.StartLine).ToArray();
        await Assert.That(lines).IsEquivalentTo([line]);
    }

    // The indicator is on a line below if:, so a search that stops at the end of the key line misses it.
    [Test]
    [Arguments("\n      |")]
    [Arguments("\n      |-")]
    [Arguments(" # note\n      |")]
    [Arguments("\n      # note\n      |")]
    [Arguments("\n      !!str |-")]
    [Arguments(" # note\r      |")]
    public async Task DisableNextLine_BlockScalarIndicatorBelowIfKey_SuppressesIfCond(string afterKey)
    {
        static string Workflow(string afterKey, string comment) => $$$"""
            on: push
            jobs:
              build:
            {{{comment}}}    if:{{{afterKey}}}
                  x ${{ github.event_name == 'push' }}
                runs-on: ubuntu-24.04
                steps:
                  - run: echo ok
            """;

        using var reported = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(Workflow(afterKey, "")), "test.yml");
        var lines = reported.Diagnostics.Where(static d => d.RuleId == "if-cond").Select(static d => d.Location.StartLine).ToArray();
        await Assert.That(lines).IsEquivalentTo([4]);

        using var suppressed = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(Workflow(afterKey, "    # seiton: disable-next-line if-cond\n")), "test.yml");
        await Assert.That(suppressed.Diagnostics.Where(static d => d.RuleId == "if-cond")).IsEmpty();
    }

    // The comment is one line too high, so it must not reach the if: key line or the content line.
    [Test]
    [Arguments("|")]
    [Arguments("|-")]
    [Arguments("|- # note")]
    public async Task DisableNextLine_BlockScalarIf_CommentAboveParent_DoesNotSuppressIfCond(string header)
    {
        var yaml = $$$"""
            on: push
            jobs:
                build:
                    runs-on: ubuntu-24.04
                    steps:
                        # seiton: disable-next-line if-cond
                        - run: echo ok
                          if: {{{header}}}
                            x ${{ github.event_name == 'push' }}
                        - run: echo after
            """;

        using var result = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(yaml), "test.yml");
        var lines = result.Diagnostics.Where(static d => d.RuleId == "if-cond").Select(static d => d.Location.StartLine).ToArray();
        await Assert.That(lines).IsEquivalentTo([8]);
    }
}
