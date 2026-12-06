using Seiton.Core.Linting;
using Seiton.Core.Linting.Rules;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{

    [Test]
    public async Task RuleRegression_CachePoisoningRule_TableDriven()
    {
        var cases = new[]
        {
            new RuleCase(
            "ok-cache-on-trusted-trigger",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/cache@v4
                          with:
                              path: ~/.npm
                              key: npm-${{ runner.os }}
            """,
            []),
            new RuleCase(
            "ok-cache-on-pull-request",
            """
            on: pull_request
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/cache@v4
                          with:
                              path: ~/.npm
                              key: npm-${{ runner.os }}
            """,
            []),
            new RuleCase(
            "ok-cache-on-push-and-pull-request",
            """
            on:
                push:
                    branches: [main]
                pull_request:
                    branches: [main]
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/cache@v4
                          with:
                              path: ~/.cache/go-build
                              key: ${{ runner.os }}-go-${{ hashFiles('**/go.sum') }}
            """,
            []),
            new RuleCase(
            "ok-cache-restore-on-pull-request-target",
            """
            on: pull_request_target
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/cache/restore@v4
                          with:
                              path: ~/.npm
                              key: npm-${{ runner.os }}
            """,
            []),
            new RuleCase(
            "ok-cache-restore-on-workflow-run",
            """
            on: workflow_run
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/cache/restore@v4
                          with:
                              path: ~/.npm
                              key: npm-${{ runner.os }}
            """,
            []),
            new RuleCase(
            "ok-cache-restore-on-issue-comment",
            """
            on: issue_comment
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/cache/restore@v4
                          with:
                              path: ~/.npm
                              key: npm-${{ runner.os }}
            """,
            []),
            new RuleCase(
            "ng-cache-lookup-only-on-pull-request-target",
            """
            on: pull_request_target
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/cache@v4
                          with:
                              path: ~/.npm
                              key: npm-${{ runner.os }}
                              lookup-only: true
            """,
            ["write-capable cache action", "low-trust triggers"]),
            new RuleCase(
            "ng-cache-on-push-and-pull-request-target",
            """
            on:
                push:
                    branches: [main]
                pull_request_target:
                    types: [labeled]
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/cache@v4
                          with:
                              path: ~/.npm
                              key: npm-${{ runner.os }}
            """,
            ["write-capable cache action", "low-trust triggers"]),
            new RuleCase(
            "ng-cache-on-pull-request-target",
            """
            on: pull_request_target
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/cache@v4
                          with:
                              path: ~/.npm
                              key: npm-${{ runner.os }}
            """,
            ["write-capable cache action", "low-trust triggers"]),
            new RuleCase(
            "ng-cache-save-on-issue-comment",
            """
            on: issue_comment
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/cache/save@v4
                          with:
                              path: ~/.npm
                              key: npm-${{ runner.os }}
            """,
            ["write-capable cache action", "low-trust triggers"]),
            new RuleCase(
            "ng-cache-on-workflow-run",
            """
            on: workflow_run
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/cache@v4
                          with:
                              path: ~/.npm
                              key: npm-${{ runner.os }}
            """,
            ["write-capable cache action", "low-trust triggers"]),
        };

        await AssertRuleCases(new CachePoisoningRule(), "cache-poisoning-trigger", cases);
    }

    [Test]
    public async Task RuleRegression_CachePoisoningRule_BuiltInTriggerSet_TableDriven()
    {
        string[] lowTrust =
        [
            "discussion", "discussion_comment", "fork", "gollum", "issues", "watch",
        ];
        string[] notLowTrust =
        [
            // May write default-branch caches by default.
            "push", "workflow_dispatch", "repository_dispatch", "delete", "registry_package", "page_build", "schedule",
            // Cache scope comes from the PR, event ref, or caller.
            "pull_request", "pull_request_review", "pull_request_review_comment", "create", "deployment",
            "deployment_status", "merge_group", "release", "workflow_call",
            // Default branch, but started by apps or CI integrations, not directly by an outside user.
            "check_run", "check_suite", "status",
            // Default branch, but only maintainers can start them.
            "branch_protection_rule", "image_version", "label", "milestone", "public",
        ];

        static string Workflow(string trigger)
        {
            var on = trigger switch
            {
                "schedule" => "on:\n    schedule:\n        - cron: '0 0 * * *'",
                "image_version" => "on:\n    image_version:\n        names: [my-image]",
                _ => $"on: {trigger}",
            };
            return on + """

            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/cache@v4
                          with:
                              path: ~/.npm
                              key: npm-${{ runner.os }}
            """;
        }

        var cases = lowTrust
            .Select(x => new RuleCase($"ng-cache-on-{x}", Workflow(x), ["write-capable cache action", "low-trust triggers"]))
            .Concat(notLowTrust.Select(x => new RuleCase($"ok-cache-on-{x}", Workflow(x), [])))
            .ToArray();

        await Assert.That(notLowTrust.Length).IsGreaterThanOrEqualTo(lowTrust.Length);
        await AssertRuleCases(new CachePoisoningRule(), "cache-poisoning-trigger", cases);
    }

    [Test]
    [Arguments("[]")]
    [Arguments("{}")]
    public async Task RuleRegression_CachePoisoningRule_InvalidJobCacheModeDoesNotInherit(string invalid)
    {
        var yaml = $$"""
            on: issues
            cache-mode: write
            jobs:
                build:
                    runs-on: ubuntu-latest
                    cache-mode: {{invalid}}
                    steps:
                        - run: echo ok
            """;

        await AssertRuleCases(new CachePoisoningRule(), "cache-poisoning-trigger",
            [new RuleCase("ok-invalid-job-mode", yaml, [])]);
    }

    [Test]
    public async Task RuleRegression_CachePoisoningRule_CacheMode_TableDriven()
    {
        var cases = new[]
        {
            new RuleCase(
            "ng-job-cache-mode-write-on-pull-request-target",
            """
            on: pull_request_target
            jobs:
                build:
                    runs-on: ubuntu-latest
                    cache-mode: write
                    steps:
                        - run: echo ng
            """,
            ["cache-mode 'write' in jobs.'build' grants cache write access on low-trust triggers"]),
            new RuleCase(
            "ng-job-cache-mode-write-only-on-issue-comment",
            """
            on: issue_comment
            jobs:
                build:
                    runs-on: ubuntu-latest
                    cache-mode: write-only
                    steps:
                        - run: echo ng
            """,
            ["cache-mode 'write-only' in jobs.'build' grants cache write access on low-trust triggers"]),
            new RuleCase(
            "ng-workflow-cache-mode-write-inherited-on-workflow-run",
            """
            on: workflow_run
            cache-mode: write
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ng
            """,
            ["workflow cache-mode 'write' grants cache write access on low-trust triggers"]),
            new RuleCase(
            "ng-workflow-cache-mode-write-only-inherited-by-one-job",
            """
            on: pull_request_target
            cache-mode: write-only
            jobs:
                reads:
                    runs-on: ubuntu-latest
                    cache-mode: read
                    steps:
                        - run: echo ok
                inherits:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ng
            """,
            ["workflow cache-mode 'write-only' grants cache write access on low-trust triggers"]),
            new RuleCase(
            "ng-workflow-and-job-write-both-effective",
            """
            on: pull_request_target
            cache-mode: write
            jobs:
                explicit:
                    runs-on: ubuntu-latest
                    cache-mode: write
                    steps:
                        - run: echo ng
                inherits:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ng
            """,
            [
                "workflow cache-mode 'write' grants cache write access on low-trust triggers",
                "cache-mode 'write' in jobs.'explicit' grants cache write access on low-trust triggers",
            ]),
            new RuleCase(
            "ng-reusable-call-job-cache-mode-write",
            """
            on: pull_request_target
            jobs:
                call:
                    uses: octo/repo/.github/workflows/build.yml@0ad4b8fadaa221de15dcec353f45205ec38ea70b
                    cache-mode: write
            """,
            ["cache-mode 'write' in jobs.'call' grants cache write access on low-trust triggers"]),
            new RuleCase(
            "ng-job-cache-mode-write-on-mixed-triggers",
            """
            on: [push, pull_request_target]
            jobs:
                build:
                    runs-on: ubuntu-latest
                    cache-mode: write
                    steps:
                        - run: echo ng
            """,
            ["cache-mode 'write' in jobs.'build' grants cache write access on low-trust triggers"]),
            new RuleCase(
            "ok-job-cache-mode-write-on-push",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    cache-mode: write
                    steps:
                        - run: echo ok
            """,
            []),
            new RuleCase(
            "ok-workflow-cache-mode-write-on-pull-request",
            """
            on: pull_request
            cache-mode: write
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ok
            """,
            []),
            new RuleCase(
            "ok-workflow-cache-mode-write-only-on-schedule",
            """
            on:
                schedule:
                    - cron: '0 0 * * *'
            cache-mode: write-only
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ok
            """,
            []),
            new RuleCase(
            "ok-job-cache-mode-read-on-pull-request-target",
            """
            on: pull_request_target
            jobs:
                build:
                    runs-on: ubuntu-latest
                    cache-mode: read
                    steps:
                        - run: echo ok
            """,
            []),
            new RuleCase(
            "ok-job-cache-mode-none-on-issue-comment",
            """
            on: issue_comment
            jobs:
                build:
                    runs-on: ubuntu-latest
                    cache-mode: none
                    steps:
                        - run: echo ok
            """,
            []),
            new RuleCase(
            "ok-workflow-cache-mode-read-on-workflow-run",
            """
            on: workflow_run
            cache-mode: read
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ok
            """,
            []),
            new RuleCase(
            "ok-cache-mode-absent-on-pull-request-target",
            """
            on: pull_request_target
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ok
            """,
            []),
            new RuleCase(
            "ok-workflow-cache-mode-write-overridden-by-every-job",
            """
            on: pull_request_target
            cache-mode: write
            jobs:
                first:
                    runs-on: ubuntu-latest
                    cache-mode: read
                    steps:
                        - run: echo ok
                second:
                    runs-on: ubuntu-latest
                    cache-mode: none
                    steps:
                        - run: echo ok
            """,
            []),
            new RuleCase(
            "ok-job-cache-mode-invalid-value-on-pull-request-target",
            """
            on: pull_request_target
            jobs:
                build:
                    runs-on: ubuntu-latest
                    cache-mode: WRITE
                    steps:
                        - run: echo ok
            """,
            []),
            new RuleCase(
            "ok-workflow-cache-mode-write-without-jobs",
            """
            on: pull_request_target
            cache-mode: write
            jobs: {}
            """,
            []),
            // YAML escapes in a double-quoted scalar: the decision follows the decoded value.
            new RuleCase(
            "ng-workflow-cache-mode-escaped-write-on-pull-request-target",
            """
            on: pull_request_target
            cache-mode: "\x77rite"
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ng
            """,
            ["workflow cache-mode 'write' grants cache write access on low-trust triggers"]),
            new RuleCase(
            "ng-job-cache-mode-escaped-write-only-on-pull-request-target",
            """
            on: pull_request_target
            jobs:
                build:
                    runs-on: ubuntu-latest
                    cache-mode: "write\x2Donly"
                    steps:
                        - run: echo ng
            """,
            ["cache-mode 'write-only' in jobs.'build' grants cache write access on low-trust triggers"]),
            new RuleCase(
            "ok-workflow-cache-mode-escaped-read-on-pull-request-target",
            """
            on: pull_request_target
            cache-mode: "read"
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - run: echo ok
            """,
            []),
            new RuleCase(
            "ok-job-cache-mode-escaped-none-on-pull-request-target",
            """
            on: pull_request_target
            jobs:
                build:
                    runs-on: ubuntu-latest
                    cache-mode: "n\x6Fne"
                    steps:
                        - run: echo ok
            """,
            []),
            new RuleCase(
            "ok-job-cache-mode-escaped-write-on-push",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    cache-mode: "\x77rite"
                    steps:
                        - run: echo ok
            """,
            []),
            new RuleCase(
            "ok-job-cache-mode-single-quoted-backslash-is-not-write",
            """
            on: pull_request_target
            jobs:
                build:
                    runs-on: ubuntu-latest
                    cache-mode: '\x77rite'
                    steps:
                        - run: echo ok
            """,
            []),
        };

        await AssertRuleCases(new CachePoisoningRule(), "cache-poisoning-trigger", cases);
    }

    [Test]
    public async Task CachePoisoningRule_CacheModeWrite_ReportsAtValueLocation()
    {
        var yaml = """
        on: pull_request_target
        cache-mode: write
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo ng
          other:
            runs-on: ubuntu-latest
            cache-mode: write-only
            steps:
              - run: echo ng
        """.Replace("\r\n", "\n");

        var engine = new LintEngine([new CachePoisoningRule()]);
        using var result = engine.Check(System.Text.Encoding.UTF8.GetBytes(yaml), "test.yaml");
        var diagnostics = result.Diagnostics.Where(d => d.RuleId == "cache-poisoning-trigger").ToList();

        await Assert.That(diagnostics.Count).IsEqualTo(2);
        await Assert.That(diagnostics[0].Location.StartLine).IsEqualTo(2);
        await Assert.That(diagnostics[0].Location.StartColumn).IsEqualTo(13);
        await Assert.That(diagnostics[1].Location.StartLine).IsEqualTo(10);
        await Assert.That(diagnostics[1].Location.StartColumn).IsEqualTo(17);
    }

    // An escaped spelling is reported at the value itself, not at a later scalar that contains
    // the decoded text (`contents: write`).
    [Test]
    public async Task CachePoisoningRule_EscapedCacheModeWrite_ReportsAtValueLocation()
    {
        var yaml = """
        on: pull_request_target
        cache-mode: "\x77rite"
        permissions:
          contents: write
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo ng
          other:
            runs-on: ubuntu-latest
            cache-mode: "write\x2Donly"
            steps:
              - run: echo ng
        """.Replace("\r\n", "\n");

        var engine = new LintEngine([new CachePoisoningRule()]);
        using var result = engine.Check(System.Text.Encoding.UTF8.GetBytes(yaml), "test.yaml");
        var diagnostics = result.Diagnostics.Where(d => d.RuleId == "cache-poisoning-trigger").ToList();

        await Assert.That(diagnostics.Count).IsEqualTo(2);
        await Assert.That(diagnostics[0].Message).Contains("workflow cache-mode 'write' grants");
        await Assert.That(diagnostics[0].Location.StartLine).IsEqualTo(2);
        await Assert.That(diagnostics[0].Location.StartColumn).IsEqualTo(14);
        await Assert.That(diagnostics[1].Message).Contains("cache-mode 'write-only' in jobs.'other' grants");
        await Assert.That(diagnostics[1].Location.StartLine).IsEqualTo(12);
        await Assert.That(diagnostics[1].Location.StartColumn).IsEqualTo(18);
    }

    [Test]
    public async Task CachePoisoningRule_CacheModeWrite_UsesConfiguredUntrustedTriggers()
    {
        var yaml = """
        on: create
        jobs:
          build:
            runs-on: ubuntu-latest
            cache-mode: write
            steps:
              - run: echo ng
        """.Replace("\r\n", "\n");

        var bytes = System.Text.Encoding.UTF8.GetBytes(yaml);
        var engine = new LintEngine([new CachePoisoningRule()]);
        using var withoutConfig = engine.Check(bytes, "test.yaml");
        using var withConfig = engine.Check(
            bytes,
            "test.yaml",
            new LintConfig
            {
                Rules = new Dictionary<string, RuleConfig>
                {
                    ["cache-poisoning-trigger"] = new RuleConfig { UntrustedTriggers = (string[])["create"] },
                },
            });

        await Assert.That(withoutConfig.Diagnostics.Any(d => d.RuleId == "cache-poisoning-trigger")).IsFalse();
        await Assert.That(withConfig.Diagnostics.Count(d => d.RuleId == "cache-poisoning-trigger"
            && d.Message.Contains("cache-mode 'write' in jobs.'build'", StringComparison.Ordinal))).IsEqualTo(1);
    }

    [Test]
    public async Task CachePoisoningRule_WorkflowCacheModeWrite_ReportedOnceRegardlessOfInheritingJobCount()
    {
        var yaml = """
        on: pull_request_target
        cache-mode: write
        jobs:
          first:
            runs-on: ubuntu-latest
            steps:
              - run: echo ng
          second:
            runs-on: ubuntu-latest
            steps:
              - run: echo ng
          reads:
            runs-on: ubuntu-latest
            cache-mode: read
            steps:
              - run: echo ok
        """.Replace("\r\n", "\n");

        var engine = new LintEngine([new CachePoisoningRule()]);
        using var result = engine.Check(System.Text.Encoding.UTF8.GetBytes(yaml), "test.yaml");
        var diagnostics = result.Diagnostics.Where(d => d.RuleId == "cache-poisoning-trigger").ToList();

        await Assert.That(diagnostics.Count).IsEqualTo(1);
        await Assert.That(diagnostics[0].Message).Contains("workflow cache-mode 'write'");
    }

    [Test]
    public async Task CachePoisoningRule_CacheModeRead_DoesNotSuppressWriteCapableCacheStep()
    {
        // Suppressing here would relax the existing check; it is a separate decision (linter spec §5.8.4).
        var yaml = """
        on: pull_request_target
        jobs:
          build:
            runs-on: ubuntu-latest
            cache-mode: read
            steps:
              - uses: actions/cache@v4
                with:
                  path: ~/.npm
                  key: npm
        """.Replace("\r\n", "\n");

        var engine = new LintEngine([new CachePoisoningRule()]);
        using var result = engine.Check(System.Text.Encoding.UTF8.GetBytes(yaml), "test.yaml");
        var diagnostics = result.Diagnostics.Where(d => d.RuleId == "cache-poisoning-trigger").ToList();

        await Assert.That(diagnostics.Count).IsEqualTo(1);
        await Assert.That(diagnostics[0].Message).Contains("write-capable cache action");
    }
}
