using Seiton.Core.Linting;
using Seiton.Core.Linting.Rules;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{

    [Test]
    public async Task RuleRegression_ReusableWorkflowRule_TableDriven()
    {
        var cases = new[]
        {
            new RuleCase(
            "ok-reusable-allowed-keys",
            """
            on: push
            jobs:
                reuse:
                    uses: owner/repo/.github/workflows/reuse.yml@main
                    with:
                        target: prod
                    secrets: inherit
                    if: ${{ github.ref != '' }}
                    needs: []
                    concurrency: deploy
            """,
            []),
            new RuleCase(
            "ng-without-uses",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    with:
                        target: prod
                    steps:
                        - run: echo ng
            """,
            ["key 'with' requires uses"]),
            new RuleCase(
            "ng-forbidden-key-with-uses",
            """
            on: push
            jobs:
                reuse:
                    uses: owner/repo/.github/workflows/reuse.yml@main
                    container: node:20
            """,
            ["calls reusable workflow with uses"]),
            new RuleCase(
            "ng-remote-missing-ref",
            """
            on: push
            jobs:
                reuse:
                    uses: "foo/bar/workflow.yml"
            """,
            ["is not following the format"]),
            new RuleCase(
            "ng-remote-absolute-path",
            """
            on: push
            jobs:
                reuse:
                    uses: "/foo/bar/workflow.yml@main"
            """,
            ["is not following the format"]),
            new RuleCase(
            "ng-remote-missing-repo-path",
            """
            on: push
            jobs:
                reuse:
                    uses: "foo/workflow.yml@main"
            """,
            ["is not following the format"]),
            new RuleCase(
            "ok-remote-valid-format",
            """
            on: push
            jobs:
                reuse:
                    uses: owner/repo/path/to/workflow.yml@main
            """,
            []),
            new RuleCase(
            "ok-self-repository-format",
            """
            on: push
            jobs:
                reuse:
                    uses: $/.github/workflows/reuse.yml
            """,
            []),
            new RuleCase(
            "ng-self-repository-outside-workflows-directory",
            """
            on: push
            jobs:
                reuse:
                    uses: $/workflows/reuse.yml
            """,
            ["is not following the format", "$/.github/workflows/{filename}"]),
            new RuleCase(
            "ng-self-repository-workflow-subdirectory",
            """
            on: push
            jobs:
                reuse:
                    uses: $/.github/workflows/nested/reuse.yml
            """,
            ["is not following the format", "$/.github/workflows/{filename}"]),
            new RuleCase(
            "ng-self-repository-workflow-missing-extension",
            """
            on: push
            jobs:
                reuse:
                    uses: $/.github/workflows/reuse
            """,
            ["is not following the format", "$/.github/workflows/{filename}"]),
            new RuleCase(
            "ng-self-repository-with-ref",
            """
            on: push
            jobs:
                reuse:
                    uses: $/.github/workflows/reuse.yml@main
            """,
            ["local reusable workflow reference must not contain '@ref'", "remove '@main'"]),
        };

        await AssertRuleCases(new ReusableWorkflowRule(), "reusable-workflow", cases);
    }

    [Test]
    public async Task ReusableWorkflowRule_SelfRepositoryReferenceOnGhes_ReportsUnsupportedSyntax()
    {
        var config = new LintConfig
        {
            Network = new NetworkConfig
            {
                GitHub = new GitHubNetworkConfig { GhesApiUrl = "https://ghes.example.com/api/v3" },
            },
        };
        var yaml = """
        on: push
        jobs:
          reuse:
            uses: $/.github/workflows/reuse.yml
        """;

        await AssertRuleCases(
            new ReusableWorkflowRule(),
            "reusable-workflow",
            [new RuleCase("ng-self-repository-ghes", yaml, ["not available on GitHub Enterprise Server"])],
            config);
    }















































































    // regression: parser + lint rule duplicate diagnostics are suppressed


    // C-3: hashFiles function context restriction (linter diagnostic)





    // C-4: job-level secrets exclusion



    [Test]
    public async Task ReusableWorkflowRule_InvalidFormat_IncludesDocUrl()
    {
        var yaml = """
        on: push
        jobs:
            reuse:
                uses: "foo/bar/workflow.yml"
        """u8;

        using var result = new LintEngine([new ReusableWorkflowRule()]).Check(yaml.ToArray(), "test.yaml");
        var msgs = result.Diagnostics.Where(d => d.Message.Contains("is not following the format", StringComparison.Ordinal)).ToArray();
        await Assert.That(msgs.Length).IsGreaterThan(0);
        await Assert.That(msgs[0].Message.Contains("see https://docs.github.com/en/actions/learn-github-actions/reusing-workflows for more details", StringComparison.Ordinal)).IsTrue();
    }



    // regression: alias-expanded steps that produce the same error at the same position
    // must be deduplicated even though each step gets a unique step-index prefix.

    // regression: action metadata composite steps with alias expansion must also dedup.
    // steps[N] prefix (no jobs.'<id>') must be stripped for dedup consistency.

    // reusable-workflow forbidden-key diagnostics must report at the forbidden key position
    [Test]
    public async Task ReusableWorkflowRule_ForbiddenKey_ReportsAtKeyPosition()
    {
        var yaml = """
        on: push
        jobs:
          call1:
            uses: org/repo/workflow.yml@v1
            steps:
              - run: echo
        """u8;

        using var result = new LintEngine().Check(yaml.ToArray(), "test.yaml");
        var forbiddenKeyDiag = result.Diagnostics
            .Where(d => d.Message.Contains("key 'steps' is not allowed", StringComparison.Ordinal))
            .ToArray();
        await Assert.That(forbiddenKeyDiag).Count().IsEqualTo(1);
        // Must report at the 'steps:' key position (line 5), not the job ID position (line 3)
        await Assert.That(forbiddenKeyDiag[0].Location.StartLine).IsEqualTo(5);
        await Assert.That(forbiddenKeyDiag[0].Location.StartColumn).IsEqualTo(5);
    }


    [Test]
    public async Task ReusableWorkflowRule_ForbiddenRunsOn_ReportsAtKeyPosition()
    {
        var yaml = """
        on: push
        jobs:
          call1:
            uses: org/repo/workflow.yml@v1
            runs-on: ubuntu-latest
        """u8;

        using var result = new LintEngine().Check(yaml.ToArray(), "test.yaml");
        var forbiddenKeyDiag = result.Diagnostics
            .Where(d => d.Message.Contains("key 'runs-on' is not allowed", StringComparison.Ordinal))
            .ToArray();
        await Assert.That(forbiddenKeyDiag).Count().IsEqualTo(1);
        // Must report at the 'runs-on:' key position (line 5), not the job ID position (line 3)
        await Assert.That(forbiddenKeyDiag[0].Location.StartLine).IsEqualTo(5);
        await Assert.That(forbiddenKeyDiag[0].Location.StartColumn).IsEqualTo(5);
    }


    [Test]
    public async Task ReusableWorkflowRule_WithRequiresUses_ReportsAtWithKeyPosition()
    {
        var yaml = """
        on: push
        jobs:
          call2:
            with:
              foo: bar
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """u8;

        using var result = new LintEngine().Check(yaml.ToArray(), "test.yaml");
        var requiresUsesDiag = result.Diagnostics
            .Where(d => d.Message.Contains("key 'with' requires uses", StringComparison.Ordinal))
            .ToArray();
        await Assert.That(requiresUsesDiag).Count().IsEqualTo(1);
        // Must report at the 'with:' key position (line 4), not the job ID position (line 3)
        await Assert.That(requiresUsesDiag[0].Location.StartLine).IsEqualTo(4);
        await Assert.That(requiresUsesDiag[0].Location.StartColumn).IsEqualTo(5);
    }


    [Test]
    public async Task ReusableWorkflowRule_SecretsRequiresUses_ReportsAtSecretsKeyPosition()
    {
        var yaml = """
        on: push
        jobs:
          call3:
            secrets:
              aaa: bbb
            runs-on: ubuntu-latest
            steps:
              - run: echo
        """u8;

        using var result = new LintEngine().Check(yaml.ToArray(), "test.yaml");
        var requiresUsesDiag = result.Diagnostics
            .Where(d => d.Message.Contains("key 'secrets' requires uses", StringComparison.Ordinal))
            .ToArray();
        await Assert.That(requiresUsesDiag).Count().IsEqualTo(1);
        // Must report at the 'secrets:' key position (line 4), not the job ID position (line 3)
        await Assert.That(requiresUsesDiag[0].Location.StartLine).IsEqualTo(4);
        await Assert.That(requiresUsesDiag[0].Location.StartColumn).IsEqualTo(5);
    }

    private static readonly HashSet<(string Caller, string Called)> DisallowedCacheModeRequests =
    [
        ("read", "write"), ("read", "write-only"),
        ("write-only", "write"), ("write-only", "read"),
        ("none", "write"), ("none", "read"), ("none", "write-only"),
    ];

    [Test]
    public async Task ReusableWorkflowRule_CacheModeCap_TableDriven()
    {
        string?[] values = [null, "write", "read", "write-only", "none"];
        var failures = new List<string>();
        var reportedCount = 0;

        foreach (var caller in values)
        {
            foreach (var called in values)
            {
                var messages = LintLocalReusableCall(CacheModeCaller(null, caller), CacheModeCallee(called, ("build", null)));
                var cacheModeMessages = messages.Where(x => x.Message.Contains("cache-mode", StringComparison.Ordinal)).ToArray();
                var expectReported = caller is not null && called is not null && DisallowedCacheModeRequests.Contains((caller, called));
                var label = $"caller={caller ?? "<absent>"} called={called ?? "<absent>"}";

                if (!expectReported)
                {
                    if (cacheModeMessages.Length != 0)
                    {
                        failures.Add($"{label}: expected no report, got {string.Join(" | ", cacheModeMessages.Select(x => x.Message))}");
                    }

                    continue;
                }

                reportedCount++;
                if (cacheModeMessages.Length != 1
                    || !cacheModeMessages[0].Message.Contains($"with cache-mode '{caller}'", StringComparison.Ordinal)
                    || !cacheModeMessages[0].Message.Contains($"the workflow-level cache-mode in the called workflow requests '{called}'", StringComparison.Ordinal)
                    || !cacheModeMessages[0].Message.Contains("the run will not start", StringComparison.Ordinal))
                {
                    failures.Add($"{label}: expected one report, got {string.Join(" | ", cacheModeMessages.Select(x => x.Message))}");
                }
            }
        }

        await Assert.That(reportedCount).IsEqualTo(7);
        await Assert.That(failures).IsEmpty();
    }

    [Test]
    public async Task ReusableWorkflowRule_CacheModeCap_CallerInheritsWorkflowLevelValue()
    {
        var inherited = LintLocalReusableCall(CacheModeCaller("read", null), CacheModeCallee("write", ("build", null)));
        var jobOverridesToWrite = LintLocalReusableCall(CacheModeCaller("none", "write"), CacheModeCallee("write", ("build", null)));
        var jobOverridesToNone = LintLocalReusableCall(CacheModeCaller("write", "none"), CacheModeCallee("read", ("build", null)));

        await Assert.That(inherited.Count(x => x.Message.Contains("with cache-mode 'read', which allows only 'read' or 'none'", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(jobOverridesToWrite.Any(x => x.Message.Contains("cache-mode", StringComparison.Ordinal))).IsFalse();
        await Assert.That(jobOverridesToNone.Count(x => x.Message.Contains("with cache-mode 'none', which allows only 'none'", StringComparison.Ordinal))).IsEqualTo(1);
    }

    [Test]
    public async Task ReusableWorkflowRule_CacheModeCap_CalledJobOverride()
    {
        // A workflow-level value that every job overrides does not take effect.
        var allJobsOverride = LintLocalReusableCall(
            CacheModeCaller(null, "read"),
            CacheModeCallee("write", ("a", "read"), ("b", "none")));
        // One job inherits the workflow-level value, so it takes effect.
        var oneJobInherits = LintLocalReusableCall(
            CacheModeCaller(null, "read"),
            CacheModeCallee("write", ("a", "read"), ("b", null)));
        // A job-level value is a request on its own.
        var jobRequest = LintLocalReusableCall(
            CacheModeCaller(null, "read"),
            CacheModeCallee("read", ("build", "write-only")));
        var jobRequestWithoutWorkflowValue = LintLocalReusableCall(
            CacheModeCaller(null, "write-only"),
            CacheModeCallee(null, ("build", "read")));

        await Assert.That(allJobsOverride.Any(x => x.Message.Contains("cache-mode", StringComparison.Ordinal))).IsFalse();
        await Assert.That(oneJobInherits.Count(x => x.Message.Contains("the workflow-level cache-mode in the called workflow requests 'write'", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(jobRequest.Count(x => x.Message.Contains("jobs.'build' in the called workflow requests 'write-only'", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(jobRequestWithoutWorkflowValue.Count(x => x.Message.Contains("jobs.'build' in the called workflow requests 'read'", StringComparison.Ordinal))).IsEqualTo(1);
    }

    [Test]
    [Arguments("[]")]
    [Arguments("{}")]
    public async Task ReusableWorkflowRule_CacheModeCap_InvalidJobValueDoesNotInherit(string invalid)
    {
        var invalidCaller = LintLocalReusableCall(
            CacheModeCaller("read", invalid),
            CacheModeCallee("write", ("build", null)));
        var invalidCallee = LintLocalReusableCall(
            CacheModeCaller(null, "read"),
            CacheModeCallee("write", ("build", invalid)));

        await Assert.That(invalidCaller.Any(x => x.Message.Contains("cache-mode", StringComparison.Ordinal))).IsFalse();
        await Assert.That(invalidCallee.Any(x => x.Message.Contains("cache-mode", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task ReusableWorkflowRule_CacheModeCap_ReportsOncePerCallAtUses()
    {
        var messages = LintLocalReusableCall(
            CacheModeCaller(null, "none"),
            CacheModeCallee("write", ("a", null), ("b", "read"), ("c", "write-only")));
        var cacheModeMessages = messages.Where(x => x.Message.Contains("cache-mode", StringComparison.Ordinal)).ToArray();

        await Assert.That(cacheModeMessages).Count().IsEqualTo(1);
        // Line 5 is `uses:` (on, jobs, call, cache-mode, uses).
        await Assert.That(cacheModeMessages[0].Line).IsEqualTo(5);
        await Assert.That(cacheModeMessages[0].Message).Contains("jobs.'call' calls local reusable workflow './.github/workflows/reusable.yml' with cache-mode 'none'");
        await Assert.That(cacheModeMessages[0].Message).Contains("the workflow-level cache-mode in the called workflow requests 'write'");
    }

    [Test]
    public async Task ReusableWorkflowRule_CacheModeCap_ReportsFirstIncompatibleJobInFileOrder()
    {
        var messages = LintLocalReusableCall(
            CacheModeCaller(null, "read"),
            CacheModeCallee(null, ("allowed", "read"), ("first", "write-only"), ("second", "write"), ("third", "write-only")));
        var cacheModeMessages = messages.Where(x => x.Message.Contains("cache-mode", StringComparison.Ordinal)).ToArray();

        await Assert.That(cacheModeMessages).Count().IsEqualTo(1);
        await Assert.That(cacheModeMessages[0].Message).Contains("jobs.'first' in the called workflow requests 'write-only'");
    }

    [Test]
    public async Task ReusableWorkflowRule_CacheModeCap_SelfRepositoryReference()
    {
        var messages = LintLocalReusableCall(
            CacheModeCaller(null, "read", "$/.github/workflows/reusable.yml"),
            CacheModeCallee("write", ("build", null)));

        await Assert.That(messages.Count(x => x.Message.Contains("local reusable workflow '$/.github/workflows/reusable.yml' with cache-mode 'read'", StringComparison.Ordinal))).IsEqualTo(1);
    }

    [Test]
    public async Task ReusableWorkflowRule_CacheModeCap_NotReportedWithoutReliableValues()
    {
        var unresolved = LintLocalReusableCall(
            CacheModeCaller(null, "none", "./.github/workflows/missing.yml"),
            CacheModeCallee("write", ("build", null)));
        var remote = LintLocalReusableCall(
            CacheModeCaller(null, "none", "octo/repo/.github/workflows/reusable.yml@v1"),
            CacheModeCallee("write", ("build", null)));
        var invalidCaller = LintLocalReusableCall(CacheModeCaller(null, "bogus"), CacheModeCallee("write", ("build", null)));
        var invalidCalled = LintLocalReusableCall(CacheModeCaller(null, "none"), CacheModeCallee("bogus", ("build", null)));

        await Assert.That(unresolved.Any(x => x.Message.Contains("does not exist", StringComparison.Ordinal))).IsTrue();
        await Assert.That(unresolved.Any(x => x.Message.Contains("cache-mode", StringComparison.Ordinal))).IsFalse();
        await Assert.That(remote.Any(x => x.Message.Contains("cache-mode", StringComparison.Ordinal))).IsFalse();
        await Assert.That(invalidCaller.Any(x => x.Message.Contains("cache-mode", StringComparison.Ordinal))).IsFalse();
        await Assert.That(invalidCalled.Any(x => x.Message.Contains("cache-mode", StringComparison.Ordinal))).IsFalse();
    }

    // The called workflow is in .github/workflows/ beside the caller. ./ starts at the repository root, so ./reusable.yml is not that file.
    [Test]
    public async Task ReusableWorkflowRule_DotSlashPathOutsideGithubDirectory_ResolvesFromRepositoryRoot()
    {
        var besideCaller = LintLocalReusableCall(CacheModeCaller(null, null, "./reusable.yml"), CacheModeCallee(null, ("build", null)));
        var fromRoot = LintLocalReusableCall(CacheModeCaller(null, null, "./.github/workflows/reusable.yml"), CacheModeCallee(null, ("build", null)));

        await Assert.That(besideCaller.Any(x => x.Message.Contains("local reusable workflow './reusable.yml' but the file does not exist", StringComparison.Ordinal))).IsTrue();
        await Assert.That(fromRoot.Any(x => x.Message.Contains("does not exist", StringComparison.Ordinal))).IsFalse();
    }

    // The caller path has no .github/, so only the .git root can give ./ its base.
    // The missing input is reported only after the called workflow is found from that root.
    [Test]
    public async Task ReusableWorkflowRule_CallerOutsideGithubDirectory_ResolvesFromGitRoot()
    {
        var rootDir = Path.Combine(Path.GetTempPath(), "seiton-reuse-outside-github-" + Guid.NewGuid().ToString("N", System.Globalization.CultureInfo.InvariantCulture));
        var workflowsDir = Path.Combine(rootDir, ".github", "workflows");
        var templatesDir = Path.Combine(rootDir, "templates");
        try
        {
            Directory.CreateDirectory(Path.Combine(rootDir, ".git"));
            Directory.CreateDirectory(workflowsDir);
            Directory.CreateDirectory(templatesDir);
            File.WriteAllText(Path.Combine(workflowsDir, "reusable.yml"), "on:\n  workflow_call:\n    inputs:\n      name:\n        required: true\n        type: string\njobs:\n  build:\n    runs-on: ubuntu-latest\n    steps:\n      - run: echo ok\n");
            var callerPath = Path.Combine(templatesDir, "ci.yml");
            File.WriteAllText(callerPath, CacheModeCaller(null, null));

            using var result = new LintEngine([new ReusableWorkflowRule()]).Check(File.ReadAllBytes(callerPath), callerPath);
            var messages = result.Diagnostics.Where(x => x.RuleId == "reusable-workflow").Select(x => x.Message).ToArray();

            await Assert.That(messages.Any(m => m.Contains("is missing required reusable workflow input 'name'", StringComparison.Ordinal))).IsTrue();
            await Assert.That(messages.Any(m => m.Contains("does not exist", StringComparison.Ordinal))).IsFalse();
        }
        finally
        {
            TryDeleteDirectory(rootDir);
        }
    }

    private static string CacheModeCaller(string? workflowMode, string? jobMode, string uses = "./.github/workflows/reusable.yml")
    {
        var sb = new System.Text.StringBuilder("on: push\n");
        if (workflowMode is not null)
        {
            sb.Append("cache-mode: ").Append(workflowMode).Append('\n');
        }

        sb.Append("jobs:\n  call:\n");
        if (jobMode is not null)
        {
            sb.Append("    cache-mode: ").Append(jobMode).Append('\n');
        }

        sb.Append("    uses: ").Append(uses).Append('\n');
        return sb.ToString();
    }

    private static string CacheModeCallee(string? workflowMode, params (string Id, string? Mode)[] jobs)
    {
        var sb = new System.Text.StringBuilder("on:\n  workflow_call:\n");
        if (workflowMode is not null)
        {
            sb.Append("cache-mode: ").Append(workflowMode).Append('\n');
        }

        sb.Append("jobs:\n");
        foreach (var (id, mode) in jobs)
        {
            sb.Append("  ").Append(id).Append(":\n    runs-on: ubuntu-latest\n");
            if (mode is not null)
            {
                sb.Append("    cache-mode: ").Append(mode).Append('\n');
            }

            sb.Append("    steps:\n      - run: echo ok\n");
        }

        return sb.ToString();
    }

    private static (int Line, string Message)[] LintLocalReusableCall(string callerYaml, string calleeYaml)
    {
        var rootDir = Path.Combine(Path.GetTempPath(), "seiton-reuse-cache-mode-" + Guid.NewGuid().ToString("N", System.Globalization.CultureInfo.InvariantCulture));
        var workflowsDir = Path.Combine(rootDir, ".github", "workflows");
        Directory.CreateDirectory(workflowsDir);
        try
        {
            File.WriteAllText(Path.Combine(workflowsDir, "reusable.yml"), calleeYaml);
            var callerPath = Path.Combine(workflowsDir, "caller.yml");
            File.WriteAllText(callerPath, callerYaml);

            using var result = new LintEngine([new ReusableWorkflowRule()]).Check(File.ReadAllBytes(callerPath), callerPath);
            return result.Diagnostics
                .Where(x => x.RuleId == "reusable-workflow")
                .Select(x => (x.Location.StartLine, x.Message))
                .ToArray();
        }
        finally
        {
            TryDeleteDirectory(rootDir);
        }
    }
}
