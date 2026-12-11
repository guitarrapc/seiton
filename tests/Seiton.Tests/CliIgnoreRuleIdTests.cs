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

    // --ignore filters the report only. With a fix default for the rule, fix mode still writes the fix.
    [Test]
    public async Task RuleId_InFixMode_StillAppliesTheFix()
    {
        const string config = """
            fix:
              defaults:
                job-timeout-minutes: 15
            """;
        var (exitCode, output) = await CliEndOfOptionsTests.RunInDirectory(
            ["--fix", "--dry-run", "--ignore", "job-timeout-minutes-required", "ci.yml"],
            ("ci.yml", CliEndOfOptionsTests.WorkflowWithError),
            (".github/seiton.yaml", config));

        await Assert.That(output).Contains("+    timeout-minutes: 15").Because(output);
        await Assert.That(output).DoesNotContain("error[job-timeout-minutes-required]");
        await Assert.That(exitCode).IsEqualTo(ExitCode.LintIssuesFound);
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
