using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Parsing;
using Seiton.Core.Linting.Rules;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{

    [Test]
    public async Task RuleRegression_OutdatedActionRunnerRule_TableDriven()
    {
        // Older majors can declare a different runtime from the latest catalog entry.
        var cases = new[]
        {
            new RuleCase(
            "ng-node20-checkout-v4",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/checkout@v4
            """,
            ["the runner of \"actions/checkout@v4\" action is node20, which GitHub Actions no longer provides. GitHub runs the action on Node 24 instead. update the action's version to fix this issue"]),
            new RuleCase(
            "ok-node24-checkout-v5",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/checkout@v5
            """,
            []),
            new RuleCase(
            "ng-outdated-checkout-v3",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/checkout@v3
            """,
            ["the runner of \"actions/checkout@v3\" action is node16 or older, which GitHub Actions no longer provides. GitHub runs the action on Node 24 instead. update the action's version to fix this issue"]),
            new RuleCase(
            "ng-outdated-checkout-v2",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/checkout@v2
            """,
            ["the runner of \"actions/checkout@v2\" action is node16 or older"]),
            new RuleCase(
            "ok-unknown-action-not-in-catalog",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: some/action@v1
            """,
            []),
            new RuleCase(
            "ok-sha-ref",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/checkout@a5ac7e51b41094c92402da3b24376905380afc29
            """,
            []),
            new RuleCase(
            "ng-node20-docker-login-v3",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: docker/login-action@v3
            """,
            ["the runner of \"docker/login-action@v3\" action is node20"]),
            new RuleCase(
            "ok-docker-login-current",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: docker/login-action@v4
            """,
            []),
            new RuleCase(
            "ng-docker-login-v2",
            """
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: docker/login-action@v2
            """,
            ["the runner of \"docker/login-action@v2\" action is node16 or older"]),
        };

        await AssertRuleCases(new OutdatedActionRunnerRule(), "outdated-action-runner", cases);
    }

    [Test]
    public async Task RuleRegression_OutdatedActionRunnerRule_RuntimeGenerationBoundaries()
    {
        var cases = new (string Uses, DiagnosticSeverity? Severity, string? Runtime)[]
        {
            ("actions/cache@v3", DiagnosticSeverity.Error, "node16 or older"),
            ("actions/cache@v4", DiagnosticSeverity.Warning, "node20"),
            ("actions/cache@v5", null, null),
            ("actions/checkout@v3", DiagnosticSeverity.Error, "node16 or older"),
            ("actions/checkout@v4", DiagnosticSeverity.Warning, "node20"),
            ("actions/checkout@v5", null, null),
            ("actions/download-artifact@v3", DiagnosticSeverity.Error, "node16 or older"),
            ("actions/download-artifact@v4", DiagnosticSeverity.Warning, "node20"),
            ("actions/download-artifact@v6", DiagnosticSeverity.Warning, "node20"),
            ("actions/download-artifact@v7", null, null),
            ("actions/setup-dotnet@v3", DiagnosticSeverity.Error, "node16 or older"),
            ("actions/setup-dotnet@v4", DiagnosticSeverity.Warning, "node20"),
            ("actions/setup-dotnet@v5", null, null),
            ("actions/setup-go@v4", DiagnosticSeverity.Error, "node16 or older"),
            ("actions/setup-go@v5", DiagnosticSeverity.Warning, "node20"),
            ("actions/setup-go@v6", null, null),
            ("actions/setup-node@v3", DiagnosticSeverity.Error, "node16 or older"),
            ("actions/setup-node@v4", DiagnosticSeverity.Warning, "node20"),
            ("actions/setup-node@v5", null, null),
            ("actions/attest@v2", DiagnosticSeverity.Warning, "node20"),
            ("actions/attest@v3", null, null),
            // attest-build-provenance is a composite action in every major.
            ("actions/attest-build-provenance@v1", null, null),
            ("actions/deploy-pages@v2", DiagnosticSeverity.Error, "node16 or older"),
            ("actions/deploy-pages@v3", DiagnosticSeverity.Warning, "node20"),
            ("actions/deploy-pages@v4", DiagnosticSeverity.Warning, "node20"),
            ("actions/deploy-pages@v5", null, null),
            ("actions/stale@v8", DiagnosticSeverity.Error, "node16 or older"),
            ("actions/stale@v9", DiagnosticSeverity.Warning, "node20"),
            ("actions/stale@v10", null, null),
            ("actions/upload-artifact@v3", DiagnosticSeverity.Error, "node16 or older"),
            ("actions/upload-artifact@v4", DiagnosticSeverity.Warning, "node20"),
            ("actions/upload-artifact@v5", DiagnosticSeverity.Warning, "node20"),
            ("actions/upload-artifact@v6", null, null),
            ("docker/login-action@v2", DiagnosticSeverity.Error, "node16 or older"),
            ("docker/login-action@v3", DiagnosticSeverity.Warning, "node20"),
            ("docker/login-action@v4", null, null),
            // octokit/request-action v1 is node12, and major 2 ends on node20.
            ("octokit/request-action@v1", DiagnosticSeverity.Error, "node16 or older"),
            ("octokit/request-action@v2.4.0", DiagnosticSeverity.Warning, "node20"),
            ("octokit/request-action@v3", null, null),
            // A minor or patch version is judged by its major.
            ("actions/checkout@v3.6.0", DiagnosticSeverity.Error, "node16 or older"),
            ("actions/checkout@v4.2.2", DiagnosticSeverity.Warning, "node20"),
            // The runtime changed inside major 1, which a major threshold cannot express. The latest release is node24.
            ("rhysd/action-setup-vim@v1", null, null),
            ("pypa/gh-action-pypi-publish@release/v1", null, null),
            // Known limit: a SHA pin is not evaluated.
            ("actions/checkout@34e114876b0b11c390a56381ad16ebd13914f8d5", null, null),
            // A branch ref is judged by the catalog's latest runs.using (node24).
            ("actions/checkout@main", null, null),
        };

        foreach (var (uses, severity, runtime) in cases)
        {
            var yaml = NormalizeYaml($$"""
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: {{uses}}
            """);
            using var result = new LintEngine([new OutdatedActionRunnerRule()]).Check(Encoding.UTF8.GetBytes(yaml), "outdated-action-runner-boundary.yml");
            var diagnostics = result.Diagnostics.Where(static x => x.RuleId == "outdated-action-runner").ToArray();

            if (severity is null)
            {
                if (diagnostics.Length != 0)
                {
                    throw new InvalidOperationException($"uses={uses} expected no diagnostic, observed={string.Join(" | ", diagnostics.Select(static x => x.Message))}");
                }

                continue;
            }

            var expectedMessage = $"the runner of \"{uses}\" action is {runtime}, which GitHub Actions no longer provides. GitHub runs the action on Node 24 instead. update the action's version to fix this issue";
            if (diagnostics.Length != 1 || diagnostics[0].Severity != severity || diagnostics[0].Message != expectedMessage)
            {
                throw new InvalidOperationException($"uses={uses} expected={severity}: {expectedMessage} observed={string.Join(" | ", diagnostics.Select(static x => $"{x.Severity}: {x.Message}"))}");
            }
        }

        await Assert.That(cases.Length).IsGreaterThan(0);
    }

    [Test]
    public async Task RuleRegression_OutdatedActionRunnerRule_RepeatedRefReusesMessage()
    {
        // The quoted ref has a different source range but the same value bytes as the preceding ref.
        var yaml = NormalizeYaml("""
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: actions/checkout@v4
                        - uses: actions/checkout@v4
                        - uses: actions/setup-node@v4
                        - uses: actions/checkout@v4
                        - uses: actions/checkout@v3
                        - uses: "actions/checkout@v3"
            """);
        using var result = new LintEngine([new OutdatedActionRunnerRule()]).Check(Encoding.UTF8.GetBytes(yaml), "outdated-action-runner-repeat.yml");
        var diagnostics = result.Diagnostics.Where(static x => x.RuleId == "outdated-action-runner").ToArray();

        var expected = new (string Uses, DiagnosticSeverity Severity, string Runtime)[]
        {
            ("actions/checkout@v4", DiagnosticSeverity.Warning, "node20"),
            ("actions/checkout@v4", DiagnosticSeverity.Warning, "node20"),
            ("actions/setup-node@v4", DiagnosticSeverity.Warning, "node20"),
            ("actions/checkout@v4", DiagnosticSeverity.Warning, "node20"),
            ("actions/checkout@v3", DiagnosticSeverity.Error, "node16 or older"),
            ("actions/checkout@v3", DiagnosticSeverity.Error, "node16 or older"),
        };
        await Assert.That(diagnostics.Length).IsEqualTo(expected.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            var (uses, severity, runtime) = expected[i];
            await Assert.That(diagnostics[i].Severity).IsEqualTo(severity);
            await Assert.That(diagnostics[i].Message).IsEqualTo($"the runner of \"{uses}\" action is {runtime}, which GitHub Actions no longer provides. GitHub runs the action on Node 24 instead. update the action's version to fix this issue");
        }

        await Assert.That(ReferenceEquals(diagnostics[0].Message, diagnostics[1].Message)).IsTrue();
        await Assert.That(ReferenceEquals(diagnostics[4].Message, diagnostics[5].Message)).IsTrue();
    }

    [Test]
    public async Task RuleRegression_OutdatedActionRunnerRule_NextFileDoesNotReuseMessage()
    {
        // The two refs have the same length and sit at the same offset. A message kept from the first file
        // must not be reported for the second.
        static string Workflow(string uses) => NormalizeYaml($$"""
            on: push
            jobs:
                build:
                    runs-on: ubuntu-latest
                    steps:
                        - uses: {{uses}}
            """);

        var engine = new LintEngine([new OutdatedActionRunnerRule()]);
        using var first = engine.Check(Encoding.UTF8.GetBytes(Workflow("actions/checkout@v4")), "first.yml");
        var firstMessage = first.Diagnostics.Single(static x => x.RuleId == "outdated-action-runner").Message;
        using var second = engine.Check(Encoding.UTF8.GetBytes(Workflow("actions/setup-go@v5")), "second.yml");
        var secondMessage = second.Diagnostics.Single(static x => x.RuleId == "outdated-action-runner").Message;

        await Assert.That(firstMessage).Contains("\"actions/checkout@v4\"");
        await Assert.That(secondMessage).Contains("\"actions/setup-go@v5\"");
    }
}
