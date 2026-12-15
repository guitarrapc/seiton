using System.Diagnostics;
using Seiton.Commands;

namespace Seiton.Tests;

/// <summary>The arguments after <c>--</c> are files, also when they start with <c>-</c>.</summary>
public sealed class CliEndOfOptionsTests
{
    // The job has no timeout-minutes, which is an error, so a run that lints the file exits with 1.
    // ubuntu-latest also gives a runner-no-latest warning.
    internal const string WorkflowWithError = """
        on: push
        permissions: {}
        jobs:
          build:
            runs-on: ubuntu-latest
            permissions: {}
            steps:
              - run: echo hi
        """;

    [Test]
    [Arguments("-- -ci.yml")]
    [Arguments("check -- -ci.yml")]
    [Arguments("--fix --dry-run -- -ci.yml")]
    [NotInParallel("ProcessState")]
    public async Task FileAfterEndOfOptions_IsLinted(string commandLine)
    {
        var (exitCode, output) = await RunInDirectoryWithoutWorkflows(commandLine.Split(' '), "-ci.yml");

        await Assert.That(exitCode).IsEqualTo(ExitCode.LintIssuesFound).Because(output);
        await Assert.That(output).Contains("-ci.yml");
    }

    [Test]
    [NotInParallel("ProcessState")]
    public async Task FilesBeforeAndAfterEndOfOptions_AreBothLinted()
    {
        var (exitCode, output) = await RunInDirectoryWithoutWorkflows(["a.yml", "--", "-b.yml"], "a.yml", "-b.yml");

        await Assert.That(exitCode).IsEqualTo(ExitCode.LintIssuesFound).Because(output);
        await Assert.That(output).Contains("a.yml:");
        await Assert.That(output).Contains("-b.yml:");
    }

    internal static Task<(int ExitCode, string Output)> RunInDirectoryWithoutWorkflows(string[] args, params string[] files)
        => RunInDirectory(args, [.. files.Select(file => (file, WorkflowWithError))]);

    /// <summary>Runs the CLI in a new directory that holds only <paramref name="files"/> (relative path and content).</summary>
    internal static async Task<(int ExitCode, string Output)> RunInDirectory(string[] args, params (string Path, string Content)[] files)
    {
        var root = Path.Combine(Path.GetTempPath(), "seiton-end-of-options-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (var (path, content) in files)
            {
                var fullPath = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add(typeof(CheckCommand).Assembly.Location);
            foreach (var arg in args)
            {
                startInfo.ArgumentList.Add(arg);
            }

            startInfo.Environment.Remove("GITHUB_ACTIONS");
            startInfo.Environment.Remove("SEITON_FORMAT");
            startInfo.Environment.Remove("SEITON_CONFIG");

            using var process = Process.Start(startInfo)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return (process.ExitCode, await stdout + await stderr);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
