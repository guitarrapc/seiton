using Seiton.Cli;
using Seiton.Commands;
using Seiton.Core.Linting.OnlineAudit;
using Seiton.Output;

namespace Seiton.Tests;

/// <summary>check and fix run the online audit when a config enables an online rule.</summary>
public sealed class OnlineAuditCliTests
{
    private const string Sha = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static readonly string ShaWorkflow = $$"""
        on: push
        permissions: {}
        jobs:
          build:
            runs-on: ubuntu-24.04
            permissions: {}
            timeout-minutes: 5
            steps:
              - uses: actions/checkout@{{Sha}}
                with:
                  persist-credentials: false
        """;

    private const string EnableImpostor = """
        rules:
          impostor-commit:
            enabled: true
        """;

    private static readonly ActionRefResolution Missing = new(CommitExists: false, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Unknown);

    [Test]
    [NotInParallel(["Console", "ProcessState"])]
    public async Task Check_OnlineRuleEnabled_ReportsResolvedTargets()
    {
        foreach (var fileCount in new[] { 1, 3 })
        {
            using var workspace = new Workspace(EnableImpostor);
            var files = Enumerable.Range(0, fileCount).Select(i => workspace.AddWorkflow($"w{i}.yml", ShaWorkflow)).ToArray();
            var resolver = new CountingResolver(static _ => Missing);

            var (code, stdout, _) = RunCheck(files, workspace.ConfigPath, resolver);

            await Assert.That(code).IsEqualTo(ExitCode.LintIssuesFound).Because($"{fileCount} file(s)");
            await Assert.That(CountOccurrences(stdout, "impostor-commit")).IsEqualTo(fileCount).Because($"{fileCount} file(s)");
            // The run resolves each target once, whatever the number of files.
            await Assert.That(resolver.Calls).IsEqualTo(1).Because($"{fileCount} file(s)");
        }
    }

    [Test]
    [NotInParallel(["Console", "ProcessState"])]
    public async Task Check_OnlineRulesDisabled_ResolvesNothing()
    {
        using var workspace = new Workspace("rules: {}\n");
        var file = workspace.AddWorkflow("w.yml", ShaWorkflow);
        var resolver = new CountingResolver(static _ => Missing);

        var (_, stdout, _) = RunCheck([file], workspace.ConfigPath, resolver);

        await Assert.That(resolver.Calls).IsEqualTo(0);
        await Assert.That(stdout).DoesNotContain("impostor-commit");
    }

    [Test]
    [NotInParallel(["Console", "ProcessState"])]
    public async Task Check_OnlineDiagnostic_FollowsSuppressionAndSeverity()
    {
        using var workspace = new Workspace("""
            rules:
              impostor-commit:
                enabled: true
                severity: warning
            """);
        var suppressed = workspace.AddWorkflow("a.yml", ShaWorkflow.Replace("      - uses:", "      # seiton: disable-next-line impostor-commit\n      - uses:", StringComparison.Ordinal));
        var reported = workspace.AddWorkflow("b.yml", ShaWorkflow);

        var (_, stdout, _) = RunCheck([suppressed, reported], workspace.ConfigPath, new CountingResolver(static _ => Missing));

        var lines = stdout.Split('\n').Where(static line => line.Contains("[impostor-commit]", StringComparison.Ordinal)).ToArray();
        await Assert.That(lines.Length).IsEqualTo(1);
        await Assert.That(lines[0]).Contains("b.yml");
        await Assert.That(lines[0]).Contains(": warning [impostor-commit]");
    }

    [Test]
    [NotInParallel(["Console", "ProcessState"])]
    public async Task Check_OnErrorSkip_WarnsAndContinues()
    {
        using var workspace = new Workspace(EnableImpostor);
        var file = workspace.AddWorkflow("w.yml", ShaWorkflow);

        var (code, stdout, stderr) = RunCheck([file], workspace.ConfigPath, new CountingResolver(static _ => throw new HttpRequestException("rate limit")));

        await Assert.That(code).IsEqualTo(ExitCode.Success);
        await Assert.That(stdout).DoesNotContain("impostor-commit");
        await Assert.That(stderr).Contains("warning: online audit could not resolve 1 action reference");
    }

    [Test]
    [NotInParallel(["Console", "ProcessState"])]
    public async Task Check_OnErrorFail_ReturnsFatalError()
    {
        using var workspace = new Workspace(EnableImpostor + "\nnetwork:\n  on-error: fail\n");
        var file = workspace.AddWorkflow("w.yml", ShaWorkflow);

        var (code, _, stderr) = RunCheck([file], workspace.ConfigPath, new CountingResolver(static _ => throw new HttpRequestException("rate limit")));

        await Assert.That(code).IsEqualTo(ExitCode.FatalError);
        await Assert.That(stderr).Contains("error: online audit failed: rate limit");
    }

    [Test]
    [NotInParallel(["Console", "ProcessState"])]
    public async Task Check_FileChangedDuringLookup_ReportsTheContentThatWasLookedUp()
    {
        foreach (var fileCount in new[] { 1, 3 })
        {
            using var workspace = new Workspace(EnableImpostor);
            var files = Enumerable.Range(0, fileCount).Select(i => workspace.AddWorkflow($"w{i}.yml", ShaWorkflow)).ToArray();
            var changed = ShaWorkflow.Replace(Sha, new string('c', 40), StringComparison.Ordinal);
            var resolver = new CountingResolver(_ =>
            {
                // Another process writes a ref that the lookup does not see.
                foreach (var file in files)
                {
                    File.WriteAllText(file, changed);
                }

                return Missing;
            });

            var (code, stdout, _) = RunCheck(files, workspace.ConfigPath, resolver);

            await Assert.That(code).IsEqualTo(ExitCode.LintIssuesFound).Because($"{fileCount} file(s)");
            await Assert.That(CountOccurrences(stdout, $"pins commit '{Sha}'")).IsEqualTo(fileCount).Because($"{fileCount} file(s)");
        }
    }

    [Test]
    [NotInParallel(["Console", "ProcessState"])]
    public async Task Check_OnlyKnownVulnerableActions_MakesNoLookup()
    {
        // known-vulnerable-actions has no advisory source, so a lookup could only fail the run.
        using var workspace = new Workspace("""
            rules:
              known-vulnerable-actions:
                enabled: true
            network:
              on-error: fail
            """);
        var file = workspace.AddWorkflow("w.yml", ShaWorkflow);
        var resolver = new CountingResolver(static _ => throw new HttpRequestException("rate limit"));

        var (code, _, stderr) = RunCheck([file], workspace.ConfigPath, resolver);

        await Assert.That(code).IsEqualTo(ExitCode.Success);
        await Assert.That(resolver.Calls).IsEqualTo(0);
        await Assert.That(stderr).DoesNotContain("online audit");
    }

    [Test]
    [NotInParallel(["Console", "ProcessState"])]
    public async Task Fix_Stdin_IsRejectedBeforeLookup()
    {
        foreach (var stdinFirst in new[] { true, false })
        {
            using var workspace = new Workspace(EnableImpostor + "\nnetwork:\n  on-error: fail\n");
            var file = workspace.AddWorkflow("w.yml", ShaWorkflow);
            var resolver = new CountingResolver(static _ => throw new HttpRequestException("rate limit"));
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var code = await RunFixAsync(stdinFirst ? ["-", file] : [file, "-"], workspace.ConfigPath, resolver, stdout, stderr);

            await Assert.That(code).IsEqualTo(ExitCode.InvalidOptions).Because($"stdin first: {stdinFirst}");
            await Assert.That(stderr.ToString()).Contains("fix: stdin not supported for fix command").Because($"stdin first: {stdinFirst}");
            await Assert.That(resolver.Calls).IsEqualTo(0).Because($"stdin first: {stdinFirst}");
        }
    }

    [Test]
    [NotInParallel(["Console", "ProcessState"])]
    public async Task Fix_OnlineRuleEnabled_ReportsRemainingOnlineDiagnostics()
    {
        using var workspace = new Workspace(EnableImpostor);
        var file = workspace.AddWorkflow("w.yml", ShaWorkflow);
        var resolver = new CountingResolver(static _ => Missing);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var code = await RunFixAsync([file], workspace.ConfigPath, resolver, stdout, stderr);

        await Assert.That(code).IsEqualTo(ExitCode.LintIssuesFound);
        await Assert.That(stdout.ToString()).Contains("impostor-commit");
        await Assert.That(resolver.Calls).IsEqualTo(1);
    }

    private static Task<int> RunFixAsync(string[] files, string configPath, IActionRefResolver resolver, StringWriter stdout, StringWriter stderr)
        => FixCommand.RunAsync(
            files,
            config: configPath,
            stdinFilename: "stdin.yml",
            ignore: [],
            minSeverity: null,
            format: OutputFormat.Text,
            formatExplicitlySet: true,
            oneline: true,
            color: ColorMode.Never,
            noColor: true,
            verboseLevel: VerboseLevel.Off,
            dryRun: false,
            check: false,
            enablePinNetwork: false,
            enableImageNetwork: false,
            includeActions: false,
            output: stdout,
            error: stderr,
            onlineRefResolver: resolver);

    private static (int Code, string Stdout, string Stderr) RunCheck(string[] files, string configPath, IActionRefResolver resolver)
    {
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
                files,
                config: configPath,
                stdinFilename: "stdin.yml",
                ignore: [],
                minSeverity: null,
                format: OutputFormat.Text,
                oneline: true,
                color: ColorMode.Never,
                noColor: true,
                verboseLevel: VerboseLevel.Off,
                includeActions: false,
                onlineRefResolver: resolver);
            return (code, stdout.ToString(), stderr.ToString());
        }
        finally
        {
#pragma warning disable TUnit0055
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
#pragma warning restore TUnit0055
        }
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private sealed class CountingResolver(Func<string, ActionRefResolution> resolve) : IActionRefResolver
    {
        private int _calls;

        public int Calls => _calls;

        public Task<ActionRefResolution> ResolveAsync(string owner, string repo, string reference, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(resolve(reference));
        }
    }

    private sealed class Workspace : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "Seiton.Tests", Guid.NewGuid().ToString("N"));

        public Workspace(string config)
        {
            Directory.CreateDirectory(_root);
            ConfigPath = Path.Combine(_root, "seiton.yml");
            File.WriteAllText(ConfigPath, config);
        }

        public string ConfigPath { get; }

        public string AddWorkflow(string name, string yaml)
        {
            var path = Path.Combine(_root, name);
            File.WriteAllText(path, yaml);
            return path;
        }

        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
    }
}
