using System.Collections.Concurrent;
using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.OnlineAudit;
using Seiton.Core.Linting.PinRemediation;

namespace Seiton.Core.Tests;

/// <summary>Online rules on a step that the lockfile covers: GitHub runs the locked commit, not the ref as written.</summary>
public sealed partial class RuleInterfaceTests
{
    private const string LockedSuffix = "from .github/workflows/actions.lock";

    private static readonly ActionRefResolution Ambiguous = new(CommitExists: false, HasBranchReference: true, HasTagReference: true, IsTaggedCommit: false, Reachability: CommitReachability.Unknown);
    private static readonly ActionRefResolution Unreachable = new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Unreachable);
    private static readonly ActionRefResolution Untagged = new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Reachable);
    private static readonly ActionRefResolution Tagged = new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: true, Reachability: CommitReachability.Reachable);

    [Test]
    public async Task OnlineRules_Lockfile_CoveredStep_EvaluatesLockedCommit()
    {
        var cases = new (string Name, string Uses, ActionRefResolution Locked, string[] Expected)[]
        {
            ("impostor locked commit", "actions/checkout@v7.0.1", Unreachable,
                [$"impostor-commit: 'actions/checkout@v7.0.1' runs commit '{LockedCommit}' {LockedSuffix} that exists in 'actions/checkout' object storage but is not in the history of any branch or tag"]),
            ("missing locked commit", "actions/checkout@v7.0.1", default(ActionRefResolution) with { Reachability = CommitReachability.Unknown },
                [$"impostor-commit: 'actions/checkout@v7.0.1' runs commit '{LockedCommit}' {LockedSuffix} that is not reachable in 'actions/checkout'"]),
            ("untagged locked commit of a branch", "actions/checkout@main", Untagged,
                [$"stale-action-refs: 'actions/checkout@main' runs commit '{LockedCommit}' {LockedSuffix} that is not associated with any current tag in 'actions/checkout'"]),
            ("tagged locked commit", "actions/checkout@v7.0.1", Tagged, []),
            ("sub-action path", "github/codeql-action/init@v4.39.4", Unreachable,
                [$"impostor-commit: 'github/codeql-action/init@v4.39.4' runs commit '{LockedCommit}' {LockedSuffix}"]),
        };

        foreach (var (name, uses, locked, expected) in cases)
        {
            using var repository = new LockfileRepository();
            var pin = uses.StartsWith("github/codeql-action/", StringComparison.Ordinal) ? "github/codeql-action@v4.39.4" : uses;
            repository.WriteLockfile("ci.yml", [pin]);
            var requested = new ConcurrentBag<string>();

            var diagnostics = await LintOnlineAsync(repository, ".github/workflows/ci.yml", StepWorkflow(uses), (owner, repo, reference) =>
            {
                requested.Add($"{owner}/{repo}@{reference}");
                return reference == LockedCommit ? locked : default;
            });

            await Assert.That(diagnostics.Length).IsEqualTo(expected.Length).Because(name);
            for (var i = 0; i < expected.Length; i++)
            {
                await Assert.That(diagnostics[i]).StartsWith(expected[i]).Because(name);
            }

            var (owner, repo) = uses.StartsWith("github/", StringComparison.Ordinal) ? ("github", "codeql-action") : ("actions", "checkout");
            await Assert.That(requested).Contains($"{owner}/{repo}@{LockedCommit}").Because(name);
        }
    }

    [Test]
    public async Task OnlineRules_Lockfile_CoveredStep_RefConfusionStillReadsWrittenRef()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);

        var diagnostics = await LintOnlineAsync(repository, ".github/workflows/ci.yml", StepWorkflow("actions/checkout@v7.0.1"),
            static (_, _, reference) => reference == LockedCommit ? Tagged : Ambiguous);

        await Assert.That(diagnostics).IsEquivalentTo(new[]
        {
            "ref-confusion: 'actions/checkout@v7.0.1' references ambiguous symbolic ref 'v7.0.1' present as both branch and tag in 'actions/checkout'",
        });
    }

    [Test]
    public async Task OnlineRules_Lockfile_StepNotCovered_EvaluatesRefAsWritten()
    {
        var cases = new (string Name, Action<LockfileRepository> Arrange, string Path, string Yaml)[]
        {
            ("no lockfile", static _ => { }, ".github/workflows/ci.yml", StepWorkflow("actions/checkout@v7.0.1")),
            ("workflow not onboarded", static r => r.WriteLockfile("other.yml", ["actions/checkout@v7.0.1"]), ".github/workflows/ci.yml", StepWorkflow("actions/checkout@v7.0.1")),
            ("other ref locked", static r => r.WriteLockfile("ci.yml", ["actions/checkout@v7.0.0"]), ".github/workflows/ci.yml", StepWorkflow("actions/checkout@v7.0.1")),
            ("escaped uses", static r => r.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]), ".github/workflows/ci.yml", StepWorkflow("\"actions/checkout@v7.0\\x2e1\"")),
            ("64 digit locked commit", static r => r.WriteLockfileText(
                $"version: 'v0.0.3'\nworkflows:\n    '.github/workflows/ci.yml':\n        - 'actions/checkout@v7.0.1'\ndependencies:\n    'actions/checkout@v7.0.1':\n        ref: 'v7.0.1'\n        commit: 'sha256-{LockedCommit64}'\n        owner_id: 44036562\n        repo_id: 197814629\n"),
                ".github/workflows/ci.yml", StepWorkflow("actions/checkout@v7.0.1")),
            ("reusable workflow call", static r => r.WriteLockfile("ci.yml", ["octo-org/workflows@v1"]), ".github/workflows/ci.yml", """
                on: push
                jobs:
                  call:
                    uses: octo-org/workflows/.github/workflows/build.yml@v1
                """),
            ("file outside the workflow directory", static r => r.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]), "ci.yml", StepWorkflow("actions/checkout@v7.0.1")),
        };

        foreach (var (name, arrange, path, yaml) in cases)
        {
            using var repository = new LockfileRepository();
            arrange(repository);
            var requested = new ConcurrentBag<string>();

            var diagnostics = await LintOnlineAsync(repository, path, yaml, (_, _, reference) =>
            {
                requested.Add(reference);
                return Unreachable;
            });

            // A symbolic ref as written is no commit, so impostor-commit and stale-action-refs have nothing to check.
            await Assert.That(diagnostics).IsEmpty().Because(name);
            await Assert.That(requested).DoesNotContain(LockedCommit).Because(name);
        }
    }

    [Test]
    public async Task OnlineRules_Lockfile_CoveredShaStep_ReportsOnceAsWritten()
    {
        // A lockfile entry for a SHA records the same commit, so the step reads as a SHA pin.
        using var repository = new LockfileRepository();
        repository.WriteLockfileText(
            $"version: 'v0.0.3'\nworkflows:\n    '.github/workflows/ci.yml':\n        - 'actions/checkout@{LockedCommit}'\ndependencies:\n    'actions/checkout@{LockedCommit}':\n        ref: 'v7.0.1'\n        commit: 'sha1-{LockedCommit}'\n        owner_id: 44036562\n        repo_id: 197814629\n");

        var diagnostics = await LintOnlineAsync(repository, ".github/workflows/ci.yml", StepWorkflow("actions/checkout@" + LockedCommit),
            static (_, _, _) => Unreachable);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith($"impostor-commit: 'actions/checkout@{LockedCommit}' pins commit '{LockedCommit}' that exists");
    }

    [Test]
    public async Task OnlineRules_Lockfile_IgnoredShaStep_DoesNotDecideForLockedStepOfSameCommit()
    {
        // ignore-actions matches the SHA as written. The locked step runs the same commit and is still checked,
        // whichever step comes first.
        const string Ignored = "- uses: actions/checkout@" + LockedCommit;
        const string Locked = "- uses: actions/checkout@v7.0.1";
        var cases = new (string Name, string First, string Second)[]
        {
            ("ignored step first", Ignored, Locked),
            ("locked step first", Locked, Ignored),
        };

        foreach (var (name, first, second) in cases)
        {
            using var repository = new LockfileRepository();
            repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
            var yaml = $"on: push\njobs:\n  build:\n    runs-on: ubuntu-24.04\n    steps:\n      {first}\n      {second}\n";

            var diagnostics = await LintOnlineAsync(repository, ".github/workflows/ci.yml", yaml,
                static (_, _, reference) => reference == LockedCommit ? Unreachable : default,
                [new IgnoreActionEntry("actions/checkout", LockedCommit)]);

            await Assert.That(diagnostics.Length).IsEqualTo(1).Because(name);
            await Assert.That(diagnostics[0]).StartsWith($"impostor-commit: 'actions/checkout@v7.0.1' runs commit '{LockedCommit}' {LockedSuffix}").Because(name);
        }
    }

    [Test]
    public async Task OnlineRules_Lockfile_IgnoredShaInLaterLint_IsNotReported()
    {
        // stdin, or a ref that a fix writes, is linted before its targets are resolved. The ignored SHA as written
        // must stay unreported although the locked step of another file resolved the same commit.
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
        var config = new LintConfig
        {
            Rules = new Dictionary<string, RuleConfig>(StringComparer.Ordinal)
            {
                [RuleId.ImpostorCommit.ToId()] = new() { Enabled = true },
            },
        };
        var audit = new OnlineAuditEngine(null, new DelegateRefResolver(static (_, _, _) => Unreachable), new NetworkConfig(), [new IgnoreActionEntry("actions/checkout", LockedCommit)]);
        var engine = new LintEngine();
        var lockedYaml = StepWorkflow("actions/checkout@v7.0.1");
        using (engine.Check(Encoding.UTF8.GetBytes(lockedYaml), repository.WriteFile(".github/workflows/ci.yml", lockedYaml), config))
        {
        }

        await audit.ResolveAsync(engine.ActiveOnlineRules);
        config.OnlineAudit = audit.Results;
        var ignoredYaml = StepWorkflow("actions/checkout@" + LockedCommit);
        using var result = engine.Check(Encoding.UTF8.GetBytes(ignoredYaml), repository.WriteFile(".github/workflows/other.yml", ignoredYaml), config);

        await Assert.That(result.CopyDiagnostics().Any(static d => d.RuleId == "impostor-commit")).IsFalse();
    }

    private static async Task<string[]> LintOnlineAsync(
        LockfileRepository repository,
        string relativePath,
        string yaml,
        Func<string, string, string, ActionRefResolution> resolve,
        IReadOnlyList<IgnoreActionEntry>? ignoreActions = null)
    {
        var config = new LintConfig
        {
            Rules = new Dictionary<string, RuleConfig>(StringComparer.Ordinal)
            {
                [RuleId.ImpostorCommit.ToId()] = new() { Enabled = true },
                [RuleId.RefConfusion.ToId()] = new() { Enabled = true },
                [RuleId.StaleActionRefs.ToId()] = new() { Enabled = true },
            },
        };
        var path = repository.WriteFile(relativePath, yaml);
        var source = Encoding.UTF8.GetBytes(yaml);
        var engine = new LintEngine();
        using (engine.Check(source, path, config))
        {
        }

        var audit = new OnlineAuditEngine(null, new DelegateRefResolver(resolve), new NetworkConfig(), ignoreActions);
        await audit.ResolveAsync(engine.ActiveOnlineRules);
        config.OnlineAudit = audit.Results;
        using var result = engine.Check(source, path, config);
        return [.. result.CopyDiagnostics()
            .Where(static d => d.RuleId is "impostor-commit" or "ref-confusion" or "stale-action-refs")
            .Select(static d => $"{d.RuleId}: {d.Message}")];
    }

    private sealed class DelegateRefResolver(Func<string, string, string, ActionRefResolution> resolve) : IActionRefResolver
    {
        public Task<ActionRefResolution> ResolveAsync(string owner, string repo, string reference, CancellationToken cancellationToken = default)
            => Task.FromResult(resolve(owner, repo, reference));
    }
}
