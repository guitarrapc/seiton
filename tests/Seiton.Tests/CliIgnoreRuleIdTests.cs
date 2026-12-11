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
}
