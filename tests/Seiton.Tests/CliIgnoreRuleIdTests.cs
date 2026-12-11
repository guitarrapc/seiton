using Seiton.Commands;

namespace Seiton.Tests;

/// <summary><c>--ignore</c> with a whole rule ID suppresses every diagnostic of that rule.</summary>
public sealed class CliIgnoreRuleIdTests
{
    [Test]
    [Arguments("--ignore job-timeout-minutes-required ci.yml")]
    [Arguments("--ignore JOB-TIMEOUT-MINUTES-REQUIRED ci.yml")]
    [Arguments("check --ignore job-timeout-minutes-required ci.yml")]
    [Arguments("--fix --dry-run --ignore job-timeout-minutes-required ci.yml")]
    public async Task RuleId_SuppressesThatRuleOnly(string commandLine)
    {
        var (exitCode, output) = await CliEndOfOptionsTests.RunInDirectoryWithoutWorkflows(commandLine.Split(' '), "ci.yml");

        // The runner-no-latest warning stays, so the exit code is still 1.
        await Assert.That(exitCode).IsEqualTo(ExitCode.LintIssuesFound).Because(output);
        await Assert.That(output).DoesNotContain("job-timeout-minutes-required");
        await Assert.That(output).Contains("runner-no-latest");
    }

    [Test]
    public async Task PartOfRuleId_SuppressesNothing()
    {
        var (exitCode, output) = await CliEndOfOptionsTests.RunInDirectoryWithoutWorkflows(["--ignore", "job-timeout", "ci.yml"], "ci.yml");

        await Assert.That(exitCode).IsEqualTo(ExitCode.LintIssuesFound).Because(output);
        await Assert.That(output).Contains("job-timeout-minutes-required");
    }

    // Both rules have a fix: the config gives job-timeout-minutes-required a default, and the checkout step gets
    // persist-credentials: false.
    private const string FixDefaultsConfig = """
        fix:
          defaults:
            job-timeout-minutes: 15
        """;

    private const string WorkflowWithTwoFixes = """
        on: push
        permissions: {}
        jobs:
          build:
            runs-on: ubuntu-24.04
            permissions: {}
            steps:
              - uses: actions/checkout@de0fac2e4500dabe0009e67214ff5f5447ce83dd # v6.0.2
              - run: echo hi
        """;

    // A hidden diagnostic is not fixed, by rule ID or by message text. The fixes of other diagnostics still apply.
    [Test]
    [Arguments("--dry-run", "job-timeout-minutes-required")]
    [Arguments("--dry-run", "should define timeout-minutes")]
    [Arguments("--show-diff", "job-timeout-minutes-required")]
    public async Task Ignored_InFixMode_IsNotFixed(string mode, string pattern)
    {
        var (exitCode, output) = await CliEndOfOptionsTests.RunInDirectory(
            ["--fix", mode, "--ignore", pattern, "ci.yml"],
            ("ci.yml", WorkflowWithTwoFixes),
            (".github/seiton.yaml", FixDefaultsConfig));

        await Assert.That(output).DoesNotContain("timeout-minutes: 15").Because(output);
        await Assert.That(output).Contains("+          persist-credentials: false");
        await Assert.That(output).DoesNotContain("job-timeout-minutes-required");
        await Assert.That(exitCode).IsEqualTo(ExitCode.Success);
    }

    // --fix --check agrees with --fix: a hidden diagnostic is not counted as fixable.
    [Test]
    public async Task Ignored_InFixCheckMode_IsNotCounted()
    {
        var (exitCode, output) = await CliEndOfOptionsTests.RunInDirectory(
            ["--fix", "--check", "--ignore", "job-timeout-minutes-required", "--ignore", "persist-credentials", "ci.yml"],
            ("ci.yml", WorkflowWithTwoFixes),
            (".github/seiton.yaml", FixDefaultsConfig));

        await Assert.That(exitCode).IsEqualTo(ExitCode.Success).Because(output);
    }

    // syntax-check is only the label of parser diagnostics, which have no rule ID.
    [Test]
    public async Task SyntaxCheckLabel_SuppressesNothing()
    {
        const string workflow = """
            on: push
            permissions: {}
            jobs:
              build:
                runs-on: ubuntu-24.04
                timeout-minutes: 5
                permissions: {}
                unknown-key: 1
                steps:
                  - run: echo hi
            """;
        var (exitCode, output) = await CliEndOfOptionsTests.RunInDirectory(
            ["--ignore", "syntax-check", "--oneline", "ci.yml"],
            ("ci.yml", workflow));

        await Assert.That(exitCode).IsEqualTo(ExitCode.LintIssuesFound).Because(output);
        await Assert.That(output).Contains("[syntax-check]");
    }
}
