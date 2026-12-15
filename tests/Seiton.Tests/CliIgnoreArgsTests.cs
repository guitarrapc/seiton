using System.Diagnostics;
using Seiton.Cli;
using Seiton.Commands;

namespace Seiton.Tests;

public sealed class CliIgnoreArgsTests
{
    [Test]
    public async Task MergeRepeated_TwoIgnoreOptions_JoinsTheirValues()
    {
        var merged = CliIgnoreArgs.MergeRepeated(["check", "--ignore", "a", "--oneline", "--ignore", "b", "ci.yml"]);

        await Assert.That(merged).IsEquivalentTo(["check", "--ignore", "a,b", "--oneline", "ci.yml"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task MergeRepeated_OneIgnoreOption_KeepsTheArguments()
    {
        string[] args = ["--ignore", "a", "ci.yml"];

        await Assert.That(CliIgnoreArgs.MergeRepeated(args)).IsSameReferenceAs(args);
    }

    [Test]
    public async Task MergeRepeated_IgnoreBehindEndOfOptions_IsNotJoined()
    {
        var merged = CliIgnoreArgs.MergeRepeated(["--ignore", "a", "--ignore", "b", "--", "--ignore", "c"]);

        await Assert.That(merged).IsEquivalentTo(["--ignore", "a,b", "--", "--ignore", "c"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    // Each pattern hides one of the two warnings, so the run exits 0 only when both patterns apply.
    [Test]
    [NotInParallel("ProcessState")]
    public async Task Root_IgnoreGivenTwice_HidesTheMessagesOfBothPatterns()
    {
        var root = Path.Combine(Path.GetTempPath(), "seiton-ignore-" + Guid.NewGuid().ToString("N"));
        var workflows = Directory.CreateDirectory(Path.Combine(root, ".github", "workflows"));
        try
        {
            File.WriteAllText(Path.Combine(workflows.FullName, "ci.yml"), """
                on: push
                permissions: {}
                jobs:
                  build:
                    runs-on: ubuntu-latest
                    timeout-minutes: 5
                    permissions: {}
                    steps:
                      - if: ${{ true }}
                        run: echo hi
                """);
            var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                ArgumentList = { typeof(CheckCommand).Assembly.Location, "--ignore", "moving latest", "--ignore", "constant expression", "--oneline", "--color", "never" },
            };

            using var process = Process.Start(startInfo)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            await Assert.That(process.ExitCode).IsEqualTo(ExitCode.Success).Because(await stdout + await stderr);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
