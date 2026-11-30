using System.Text.Json;
using System.Diagnostics;
using Seiton.Cli;
using Seiton.Commands;
using Seiton.Output;

namespace Seiton.Tests;

public sealed class CheckCommandTests
{
    [Test]
    public async Task Check_AbsoluteStdinFilename_DoesNotUseRepositoryLockfile()
    {
        const string Yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v7.0.1
            """;
        var root = Path.Combine(Path.GetTempPath(), "seiton-stdin-" + Guid.NewGuid().ToString("N"));
        var workflows = Directory.CreateDirectory(Path.Combine(root, ".github", "workflows"));
        try
        {
            var path = Path.Combine(workflows.FullName, "ci.yml");
            File.WriteAllText(path, Yaml);
            File.WriteAllText(Path.Combine(workflows.FullName, "actions.lock"), "version: 'v0.0.3'\nworkflows:\n  .github/workflows/ci.yml: []\n");
            var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                WorkingDirectory = root,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                ArgumentList = { typeof(CheckCommand).Assembly.Location, "check", "--stdin-filename", path, "--format", "json", "-" },
            };
            using var process = Process.Start(startInfo)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteAsync(Yaml);
            process.StandardInput.Close();
            await process.WaitForExitAsync();

            await Assert.That(process.ExitCode).IsEqualTo(ExitCode.LintIssuesFound).Because(await stderr);
            var output = await stdout;
            await Assert.That(output).Contains("unpinned-uses");
            await Assert.That(output).DoesNotContain("actions.lock");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [NotInParallel("Console")]
    public async Task Check_GitHubActionsOneline_EmitsGroupedOutputAndDoesNotReturnInvalidOptions()
    {
        var filePath = CreateWorkflowFile(
          """
      on: push
      jobs:
        build:
          runs-on: ubuntu-latest
          steps:
            - run: echo hi
      """);

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        try
        {
#pragma warning disable TUnit0055
            Console.SetOut(stdout);
            Console.SetError(stderr);
#pragma warning restore TUnit0055

            var code = CheckCommand.Run(
              [filePath],
              config: null,
              stdinFilename: "stdin.yml",
              ignore: [],
              minSeverity: null,
              format: OutputFormat.GitHubActions,
              oneline: true,
              color: ColorMode.Never,
              noColor: true,
              verboseLevel: VerboseLevel.Off,
              includeActions: false);

            await Assert.That(code).IsEqualTo(ExitCode.LintIssuesFound);
            await Assert.That(stdout.ToString()).Contains("::group::");
            await Assert.That(stdout.ToString()).Contains("::endgroup::");
            await Assert.That(stdout.ToString()).Contains(": warning [");
        }
        finally
        {
#pragma warning disable TUnit0055
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
#pragma warning restore TUnit0055
            DeleteContainingDirectory(filePath);
        }
    }

    [Test]
    [NotInParallel("Console")]
    public async Task Check_JsonFormat_RunInputsContextDirectUse_Case2ReportsFixableTrue()
    {
        var configPath = CreateConfigFile(
            """
            rules:
              runner-no-latest:
                enabled: false
              job-timeout-minutes-required:
                enabled: false
              job-permissions-required:
                enabled: false
            """);
        var filePath = CreateWorkflowFile(
            """
            on:
              workflow_call:
                inputs:
                  target:
                    required: false
                    type: string
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - run: echo "${{ inputs.target }}"
            """);

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        try
        {
#pragma warning disable TUnit0055
            Console.SetOut(stdout);
            Console.SetError(stderr);
#pragma warning restore TUnit0055

            _ = CheckCommand.Run(
                [filePath],
                config: configPath,
                stdinFilename: "stdin.yml",
                ignore: [],
                minSeverity: null,
                format: OutputFormat.Json,
                oneline: false,
                color: ColorMode.Never,
                noColor: true,
                verboseLevel: VerboseLevel.Off,
                includeActions: false);

            using var json = JsonDocument.Parse(stdout.ToString());
            var diagnostics = json.RootElement;

            JsonElement? target = null;
            for (var i = 0; i < diagnostics.GetArrayLength(); i++)
            {
                var d = diagnostics[i];
                if (d.TryGetProperty("ruleId", out var ruleId)
                    && ruleId.ValueKind == JsonValueKind.String
                    && ruleId.GetString() == "run-inputs-context-direct-use")
                {
                    target = d;
                    break;
                }
            }

            await Assert.That(target.HasValue).IsTrue();
            await Assert.That(target!.Value.GetProperty("fixable").GetBoolean()).IsTrue();
        }
        finally
        {
#pragma warning disable TUnit0055
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
#pragma warning restore TUnit0055
            DeleteContainingDirectory(filePath);
            DeleteContainingDirectory(configPath);
        }
    }

    private static string CreateWorkflowFile(string yaml)
    {
        var dir = Path.Combine(Path.GetTempPath(), "Seiton.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var filePath = Path.Combine(dir, "workflow.yml");
        File.WriteAllText(filePath, yaml);
        return filePath;
    }

    private static string CreateConfigFile(string yaml)
    {
        var dir = Path.Combine(Path.GetTempPath(), "Seiton.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var filePath = Path.Combine(dir, "seiton.yml");
        File.WriteAllText(filePath, yaml);
        return filePath;
    }

    private static void DeleteContainingDirectory(string filePath)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (directory is not null && Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    [Test]
    [NotInParallel("Console")]
    public async Task Check_IncludeActionsNotice_WhenActionsDirExists_WritesEarlyNotice()
    {
        var root = Path.Combine(Path.GetTempPath(), "Seiton.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, ".github", "workflows"));
        Directory.CreateDirectory(Path.Combine(root, ".github", "actions", "my-action"));
        File.WriteAllText(
            Path.Combine(root, ".github", "workflows", "ci.yml"),
            """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - run: echo ok
            """);
        File.WriteAllText(
            Path.Combine(root, ".github", "actions", "my-action", "action.yml"),
            """
            name: my-action
            runs:
              using: composite
              steps:
                - run: echo ok
            """);

        var originalCwd = Environment.CurrentDirectory;
        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        try
        {
            Environment.CurrentDirectory = root;
#pragma warning disable TUnit0055
            Console.SetOut(stdout);
            Console.SetError(stderr);
#pragma warning restore TUnit0055

            _ = CheckCommand.Run(
                [],
                config: null,
                stdinFilename: "stdin.yml",
                ignore: [],
                minSeverity: null,
                format: OutputFormat.Text,
                oneline: false,
                color: ColorMode.Never,
                noColor: true,
                verboseLevel: VerboseLevel.Off,
                includeActions: false);

            var err = stderr.ToString();
            await Assert.That(err).Contains("notice: composite actions are not included");
            await Assert.That(err).Contains("--include-actions");
            await Assert.That(err.TrimStart().StartsWith("notice:", StringComparison.Ordinal)).IsTrue();
        }
        finally
        {
            Environment.CurrentDirectory = originalCwd;
#pragma warning disable TUnit0055
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
#pragma warning restore TUnit0055
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [NotInParallel("Console")]
    public async Task Check_IncludeActionsNotice_WhenFlagOn_DoesNotWriteNotice()
    {
        var root = Path.Combine(Path.GetTempPath(), "Seiton.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, ".github", "workflows"));
        Directory.CreateDirectory(Path.Combine(root, ".github", "actions", "my-action"));
        File.WriteAllText(
            Path.Combine(root, ".github", "workflows", "ci.yml"),
            """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - run: echo ok
            """);
        File.WriteAllText(
            Path.Combine(root, ".github", "actions", "my-action", "action.yml"),
            """
            name: my-action
            runs:
              using: composite
              steps:
                - run: echo ok
            """);

        var originalCwd = Environment.CurrentDirectory;
        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        try
        {
            Environment.CurrentDirectory = root;
#pragma warning disable TUnit0055
            Console.SetOut(stdout);
            Console.SetError(stderr);
#pragma warning restore TUnit0055

            _ = CheckCommand.Run(
                [],
                config: null,
                stdinFilename: "stdin.yml",
                ignore: [],
                minSeverity: null,
                format: OutputFormat.Text,
                oneline: false,
                color: ColorMode.Never,
                noColor: true,
                verboseLevel: VerboseLevel.Off,
                includeActions: true);

            await Assert.That(stderr.ToString()).DoesNotContain("composite actions are not included");
        }
        finally
        {
            Environment.CurrentDirectory = originalCwd;
#pragma warning disable TUnit0055
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
#pragma warning restore TUnit0055
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [NotInParallel("Console")]
    public async Task Check_IncludeActionsNotice_WhenNoActionsDir_DoesNotWriteNotice()
    {
        var root = Path.Combine(Path.GetTempPath(), "Seiton.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, ".github", "workflows"));
        File.WriteAllText(
            Path.Combine(root, ".github", "workflows", "ci.yml"),
            """
            on: push
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - run: echo ok
            """);

        var originalCwd = Environment.CurrentDirectory;
        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        try
        {
            Environment.CurrentDirectory = root;
#pragma warning disable TUnit0055
            Console.SetOut(stdout);
            Console.SetError(stderr);
#pragma warning restore TUnit0055

            _ = CheckCommand.Run(
                [],
                config: null,
                stdinFilename: "stdin.yml",
                ignore: [],
                minSeverity: null,
                format: OutputFormat.Text,
                oneline: false,
                color: ColorMode.Never,
                noColor: true,
                verboseLevel: VerboseLevel.Off,
                includeActions: false);

            await Assert.That(stderr.ToString()).DoesNotContain("composite actions are not included");
        }
        finally
        {
            Environment.CurrentDirectory = originalCwd;
#pragma warning disable TUnit0055
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
#pragma warning restore TUnit0055
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [NotInParallel("Console")]
    public async Task Check_TextMode_EmitsStaticHelp_ForImplicitLatestServiceImage()
    {
        var configPath = CreateConfigFile(
            """
            rules:
              runner-no-latest:
                enabled: false
              job-timeout-minutes-required:
                enabled: false
              job-permissions-required:
                enabled: false
            """);
        var filePath = CreateWorkflowFile(
            """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                services:
                  redis:
                    image: redis
                steps:
                  - run: echo ok
            """);

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        try
        {
#pragma warning disable TUnit0055
            Console.SetOut(stdout);
            Console.SetError(stderr);
#pragma warning restore TUnit0055

            var code = CheckCommand.Run(
                [filePath],
                config: configPath,
                stdinFilename: "stdin.yml",
                ignore: [],
                minSeverity: null,
                format: OutputFormat.Text,
                oneline: false,
                color: ColorMode.Never,
                noColor: true,
                verboseLevel: VerboseLevel.Off,
                includeActions: false);

            await Assert.That(code).IsEqualTo(ExitCode.LintIssuesFound);
            await Assert.That(stdout.ToString()).Contains("help: pinning skipped: tag 'latest' matches fix.images.exclude-tags");
        }
        finally
        {
#pragma warning disable TUnit0055
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
#pragma warning restore TUnit0055
            DeleteContainingDirectory(filePath);
            DeleteContainingDirectory(configPath);
        }
    }

    [Test]
    [NotInParallel("Console")]
    public async Task Check_TextMode_EmitsStaticHelp_ForMainActionRef()
    {
        var configPath = CreateConfigFile(
            """
            rules:
              runner-no-latest:
                enabled: false
              job-timeout-minutes-required:
                enabled: false
              job-permissions-required:
                enabled: false
            """);
        var filePath = CreateWorkflowFile(
            """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: octocat/hello-world-action@main
            """);

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        try
        {
#pragma warning disable TUnit0055
            Console.SetOut(stdout);
            Console.SetError(stderr);
#pragma warning restore TUnit0055

            var code = CheckCommand.Run(
                [filePath],
                config: configPath,
                stdinFilename: "stdin.yml",
                ignore: [],
                minSeverity: null,
                format: OutputFormat.Text,
                oneline: false,
                color: ColorMode.Never,
                noColor: true,
                verboseLevel: VerboseLevel.Off,
                includeActions: false);

            await Assert.That(code).IsEqualTo(ExitCode.LintIssuesFound);
            await Assert.That(stdout.ToString()).Contains("pinning skipped: ref 'main' matches fix.pinning.exclude-branches for 'octocat/hello-world-action'");
        }
        finally
        {
#pragma warning disable TUnit0055
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
#pragma warning restore TUnit0055
            DeleteContainingDirectory(filePath);
            DeleteContainingDirectory(configPath);
        }
    }

    [Test]
    [NotInParallel("Console")]
    public async Task Check_TextMode_EmitsStaticHelp_ForIgnoreActionsMatchedRef()
    {
        var configPath = CreateConfigFile(
            """
            rules:
              runner-no-latest:
                enabled: false
              job-timeout-minutes-required:
                enabled: false
              job-permissions-required:
                enabled: false
            fix:
              pinning:
                ignore-actions:
                  - uses: "octocat/*"
                    ref: "v4"
            """);
        var filePath = CreateWorkflowFile(
            """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: octocat/hello-world-action@v4
            """);

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        try
        {
#pragma warning disable TUnit0055
            Console.SetOut(stdout);
            Console.SetError(stderr);
#pragma warning restore TUnit0055

            var code = CheckCommand.Run(
                [filePath],
                config: configPath,
                stdinFilename: "stdin.yml",
                ignore: [],
                minSeverity: null,
                format: OutputFormat.Text,
                oneline: false,
                color: ColorMode.Never,
                noColor: true,
                verboseLevel: VerboseLevel.Off,
                includeActions: false);

            await Assert.That(code).IsEqualTo(ExitCode.LintIssuesFound);
            await Assert.That(stdout.ToString()).Contains("pinning skipped: 'octocat/hello-world-action@v4' matches fix.pinning.ignore-actions");
        }
        finally
        {
#pragma warning disable TUnit0055
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
#pragma warning restore TUnit0055
            DeleteContainingDirectory(filePath);
            DeleteContainingDirectory(configPath);
        }
    }

    [Test]
    [NotInParallel("Console")]
    public async Task Check_TextMode_DuplicateStepEnv_IsReportedAndSummaryIsNotZeroIssues()
    {
        var filePath = CreateWorkflowFile(
            """
            on:
              workflow_dispatch:

            jobs:
              action-pin-samples:
                permissions:
                  contents: read
                timeout-minutes: 10
                runs-on: ubuntu-24.04
                steps:
                  - run: foo "$FOOBAR"
                    env:
                      FOOBAR: "foobar"
                    env:
                      PIYOPIYO: "piyopiyo"
            """);

        var originalOut = Console.Out;
        var originalErr = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        try
        {
#pragma warning disable TUnit0055
            Console.SetOut(stdout);
            Console.SetError(stderr);
#pragma warning restore TUnit0055

            var code = CheckCommand.Run(
                [filePath],
                config: null,
                stdinFilename: "stdin.yml",
                ignore: [],
                minSeverity: null,
                format: OutputFormat.Text,
                oneline: false,
                color: ColorMode.Never,
                noColor: true,
                verboseLevel: VerboseLevel.Off,
                includeActions: false,
                formatExplicitlySet: true);

            await Assert.That(code).IsEqualTo(ExitCode.LintIssuesFound);
            await Assert.That(stdout.ToString()).Contains("error[syntax-check]:");
            await Assert.That(stdout.ToString()).Contains("steps[1] key \"env\" is duplicated in step");
            await Assert.That(stderr.ToString()).DoesNotContain("0 issues in 1 file");
            await Assert.That(stderr.ToString()).Contains("| syntax-check");
        }
        finally
        {
#pragma warning disable TUnit0055
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
#pragma warning restore TUnit0055
            DeleteContainingDirectory(filePath);
        }
    }
}
