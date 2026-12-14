using System.Collections.Concurrent;
using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.OnlineAudit;
using Seiton.Core.Linting.PinRemediation;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

public sealed class OnlineAuditEngineTests
{
    private const string Sha = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static readonly string ShaStep = $"""
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@{Sha}
        """;

    private const string TagStep = """
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@v4
        """;

    private static LintConfig EnableAllOnlineRules() => new()
    {
        Rules = new Dictionary<string, RuleConfig>(StringComparer.Ordinal)
        {
            [RuleId.KnownVulnerableActions.ToId()] = new() { Enabled = true },
            [RuleId.ImpostorCommit.ToId()] = new() { Enabled = true },
            [RuleId.RefConfusion.ToId()] = new() { Enabled = true },
            [RuleId.StaleActionRefs.ToId()] = new() { Enabled = true },
        },
    };

    private static OnlineAuditEngine CreateAudit(Func<string, string, string, ActionRefResolution> resolve, NetworkConfig? network = null)
        => new(null, new DelegateActionRefResolver((owner, repo, reference, _) => Task.FromResult(resolve(owner, repo, reference))), network ?? new NetworkConfig());

    /// <summary>Lints once to collect the targets, resolves them, and lints again with the results.</summary>
    private static async Task<Diagnostic[]> LintOnlineAsync(string yaml, OnlineAuditEngine audit, LintConfig? config = null)
    {
        config ??= EnableAllOnlineRules();
        var engine = new LintEngine();
        var source = Encoding.UTF8.GetBytes(yaml);
        using (engine.Check(source, "workflow.yml", config))
        {
        }

        await audit.ResolveAsync(engine.ActiveOnlineRules);
        config.OnlineAudit = audit.Results;
        using var result = engine.Check(source, "workflow.yml", config);
        return [.. result.CopyDiagnostics().Where(static d => d.RuleId is "impostor-commit" or "ref-confusion" or "stale-action-refs" or "known-vulnerable-actions")];
    }

    [Test]
    public async Task ResolveAsync_NoDiagnostics_WhenProvidersReturnNoData()
    {
        var audit = new OnlineAuditEngine(
            new DelegateActionAdvisoryProvider((_, _, _, _) => Task.FromResult<ActionAdvisory?>(null)),
            new DelegateActionRefResolver((_, _, _, _) => Task.FromResult(new ActionRefResolution())),
            new NetworkConfig());

        var diagnostics = await LintOnlineAsync(TagStep, audit);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(audit.Results.SkippedCount).IsEqualTo(0);
        await Assert.That(audit.Results.FailedCount).IsEqualTo(0);
    }

    [Test]
    public async Task ResolveAsync_ResolvesNothing_WhenOnlineRulesNotEnabled()
    {
        var calls = 0;
        var engine = new LintEngine();
        using (engine.Check(Encoding.UTF8.GetBytes(TagStep), "workflow.yml"))
        {
        }

        var audit = CreateAudit((_, _, _) =>
        {
            calls++;
            return default;
        });
        var resolved = await audit.ResolveAsync(engine.ActiveOnlineRules);

        await Assert.That(engine.ActiveOnlineRules.Count).IsEqualTo(0);
        await Assert.That(resolved).IsEqualTo(0);
        await Assert.That(calls).IsEqualTo(0);
    }

    [Test]
    public async Task Check_WithoutResults_ReportsNoOnlineDiagnostics()
    {
        // The lint that collects the targets has no data yet, so it must not report.
        var engine = new LintEngine();
        using var result = engine.Check(Encoding.UTF8.GetBytes(ShaStep), "workflow.yml", EnableAllOnlineRules());

        await Assert.That(result.CopyDiagnostics().Any(static d => d.RuleId is "impostor-commit" or "stale-action-refs")).IsFalse();
        await Assert.That(engine.ActiveOnlineRules[0].CollectedTargets.Count).IsEqualTo(1);
    }

    [Test]
    public async Task ResolveAsync_AddsExpectedDiagnostics_ForWorkflowCallAndStepUses()
    {
        var audit = new OnlineAuditEngine(
            new DelegateActionAdvisoryProvider((owner, repo, reference, _) =>
                Task.FromResult(owner == "actions" && repo == "setup-go" && reference == "main"
                    ? new ActionAdvisory("GHSA-test", "known compromise")
                    : null)),
            new DelegateActionRefResolver((owner, repo, _, _) => Task.FromResult((owner, repo) switch
            {
                ("actions", "checkout") => new ActionRefResolution(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Reachable),
                ("actions", "setup-go") => new ActionRefResolution(CommitExists: false, HasBranchReference: true, HasTagReference: true, IsTaggedCommit: false, Reachability: CommitReachability.Unknown),
                ("octo-org", "reusable") => new ActionRefResolution(CommitExists: false, HasBranchReference: true, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Unknown),
                _ => new ActionRefResolution(),
            })),
            new NetworkConfig());

        var diagnostics = await LintOnlineAsync(
            """
            jobs:
              call-reusable:
                uses: octo-org/reusable/.github/workflows/deploy.yml@release
              build:
                runs-on: ubuntu-latest
                steps:
                  - uses: actions/checkout@aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa
                  - uses: actions/setup-go@main
            """,
            audit);

        await Assert.That(diagnostics.Length).IsEqualTo(3);
        await Assert.That(diagnostics.Any(x => x.RuleId == "known-vulnerable-actions" && x.Message.Contains("actions/setup-go@main", StringComparison.Ordinal))).IsTrue();
        await Assert.That(diagnostics.Any(x => x.RuleId == "ref-confusion" && x.Message.Contains("actions/setup-go@main", StringComparison.Ordinal))).IsTrue();
        await Assert.That(diagnostics.Any(x => x.RuleId == "stale-action-refs" && x.Message.Contains("actions/checkout@aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task ResolveAsync_AddsImpostorCommit_WhenShaMissing()
    {
        var audit = CreateAudit(static (_, _, _) => new ActionRefResolution(CommitExists: false, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Unknown));

        var diagnostics = await LintOnlineAsync(ShaStep, audit);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].RuleId).IsEqualTo("impostor-commit");
        await Assert.That(diagnostics[0].Message).Contains($"pins commit '{Sha}' that is not reachable in 'actions/checkout'");
    }

    [Test]
    public async Task ResolveAsync_ContinuesWhenOnErrorSkip_AndCountsFailures()
    {
        var audit = new OnlineAuditEngine(
            null,
            new DelegateActionRefResolver((_, _, _, _) => throw new InvalidOperationException("boom")),
            new NetworkConfig());

        var diagnostics = await LintOnlineAsync(TagStep, audit);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(audit.Results.FailedCount).IsEqualTo(1);
    }

    [Test]
    public async Task ResolveAsync_ThrowsWhenOnErrorFail()
    {
        var audit = new OnlineAuditEngine(
            null,
            new DelegateActionRefResolver((_, _, _, _) => throw new InvalidOperationException("boom")),
            new NetworkConfig { OnError = NetworkErrorMode.Fail });

        await Assert.That(async () => await LintOnlineAsync(TagStep, audit)).Throws<InvalidOperationException>();
    }

    private const string ThreeSteps = """
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@v1
              - uses: actions/checkout@v2
              - uses: actions/checkout@v3
        """;

    [Test]
    public async Task ResolveAsync_OnErrorFail_StartsNoLookupAfterFirstFailure()
    {
        var requested = new ConcurrentQueue<string>();
        var audit = new OnlineAuditEngine(
            null,
            new DelegateActionRefResolver((_, _, reference, _) =>
            {
                requested.Enqueue(reference);
                throw new InvalidOperationException("boom");
            }),
            new NetworkConfig { OnError = NetworkErrorMode.Fail, MaxConcurrency = 1 });

        await Assert.That(async () => await LintOnlineAsync(ThreeSteps, audit)).Throws<InvalidOperationException>().WithMessage("boom");
        await Assert.That(requested).IsEquivalentTo(new[] { "v1" });
    }

    [Test]
    public async Task ResolveAsync_OnErrorFail_CancelsLookupInFlight_AndThrowsTheFailure()
    {
        var requested = new ConcurrentQueue<string>();
        var audit = new OnlineAuditEngine(
            null,
            new DelegateActionRefResolver(async (_, _, reference, cancellationToken) =>
            {
                requested.Enqueue(reference);
                if (reference == "v1")
                {
                    throw new InvalidOperationException("boom");
                }

                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return default;
            }),
            // The timeout ends the wait of a lookup that nothing cancels.
            new NetworkConfig { OnError = NetworkErrorMode.Fail, MaxConcurrency = 2, TimeoutSeconds = 5 });

        await Assert.That(async () => await LintOnlineAsync(ThreeSteps, audit)).Throws<InvalidOperationException>().WithMessage("boom");
        await Assert.That(requested).DoesNotContain("v3");
    }

    [Test]
    public async Task ResolveAsync_TimeoutIsPerRequest_NotPerLookup()
    {
        // network.timeout-seconds limits each request. A lookup of several requests may take longer in all.
        var audit = new OnlineAuditEngine(
            null,
            new DelegateActionRefResolver(async (_, _, _, cancellationToken) =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(1500), cancellationToken);
                return new ActionRefResolution(CommitExists: false, HasBranchReference: true, HasTagReference: true, IsTaggedCommit: false, Reachability: CommitReachability.Unknown);
            }),
            new NetworkConfig { TimeoutSeconds = 1 });

        var diagnostics = await LintOnlineAsync(TagStep, audit);

        await Assert.That(audit.Results.FailedCount).IsEqualTo(0);
        await Assert.That(diagnostics.Count(static d => d.RuleId == "ref-confusion")).IsEqualTo(1);
    }

    [Test]
    public async Task ResolveAsync_AskedAgain_DoesNotResolveKnownTargets()
    {
        var calls = 0;
        var audit = CreateAudit((_, _, _) =>
        {
            Interlocked.Increment(ref calls);
            return default;
        });
        var engine = new LintEngine();
        using (engine.Check(Encoding.UTF8.GetBytes(TagStep), "workflow.yml", EnableAllOnlineRules()))
        {
        }

        var first = await audit.ResolveAsync(engine.ActiveOnlineRules);
        var second = await audit.ResolveAsync(engine.ActiveOnlineRules);

        await Assert.That(first).IsEqualTo(1);
        await Assert.That(second).IsEqualTo(0);
        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    public async Task ActiveOnlineRules_ContainsAllFourRules_WhenEnabled()
    {
        var engine = new LintEngine();
        using var ignored = engine.Check(Encoding.UTF8.GetBytes(TagStep), "workflow.yml", EnableAllOnlineRules());

        await Assert.That(engine.ActiveOnlineRules.Count).IsEqualTo(4);
        var ruleIds = engine.ActiveOnlineRules.Select(r => r.Id).OrderBy(id => id).ToArray();
        await Assert.That(ruleIds).IsEquivalentTo(new[]
        {
            RuleId.ImpostorCommit,
            RuleId.KnownVulnerableActions,
            RuleId.RefConfusion,
            RuleId.StaleActionRefs,
        });
    }

    [Test]
    public async Task OnlineRules_CollectTargets_DuringVisitorTraversal()
    {
        var engine = new LintEngine();
        var source = Encoding.UTF8.GetBytes(
            """
            jobs:
              call-reusable:
                uses: org/repo/.github/workflows/ci.yml@main
              build:
                runs-on: ubuntu-latest
                steps:
                  - uses: actions/checkout@v4
                  - uses: ./local-action
                  - uses: docker://alpine:3.18
            """);
        using var ignored = engine.Check(source, "workflow.yml", EnableAllOnlineRules());

        for (var i = 0; i < engine.ActiveOnlineRules.Count; i++)
        {
            // org/repo (workflow call) + actions/checkout = 2 remote targets
            await Assert.That(engine.ActiveOnlineRules[i].CollectedTargets.Count).IsEqualTo(2);
        }
    }

    // The request URI turns `\` into `/` and drops `..`, so without the name check this target is looked up as victim/repo.
    [Test]
    [Arguments(@"evil/x\..\..\victim\repo@v1")]
    [Arguments("evil/../victim@v1")]
    [Arguments("evil/x%2F..%2Fvictim@v1")]
    public async Task OnlineRules_DoNotCollect_UsesWhoseNameGitHubCannotHave(string uses)
    {
        var engine = new LintEngine();
        var source = Encoding.UTF8.GetBytes(
            $"""
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  - uses: '{uses}'
                  - uses: actions/checkout@v4
            """);
        using var ignored = engine.Check(source, "workflow.yml", EnableAllOnlineRules());

        for (var i = 0; i < engine.ActiveOnlineRules.Count; i++)
        {
            await Assert.That(engine.ActiveOnlineRules[i].CollectedTargets.Count).IsEqualTo(1);
            await Assert.That(engine.ActiveOnlineRules[i].CollectedTargets[0].Repo).IsEqualTo("checkout");
        }
    }

    [Test]
    public async Task ResolveAsync_MatchingIgnoreActions_Skips_DoesNotCallProviders()
    {
        var audit = new OnlineAuditEngine(
            new DelegateActionAdvisoryProvider((_, _, _, _) => throw new InvalidOperationException("advisory")),
            new DelegateActionRefResolver((_, _, _, _) => throw new InvalidOperationException("resolver")),
            new NetworkConfig(),
            [new IgnoreActionEntry("actions/*", "v4")]);

        var diagnostics = await LintOnlineAsync(TagStep, audit);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(audit.Results.SkippedCount).IsEqualTo(1);
        await Assert.That(audit.Results.FailedCount).IsEqualTo(0);
    }

    [Test]
    public async Task ResolveAsync_WildcardNonMatch_AdvisoryRuns()
    {
        var calls = 0;
        var audit = new OnlineAuditEngine(
            new DelegateActionAdvisoryProvider((_, _, _, _) =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult<ActionAdvisory?>(null);
            }),
            new DelegateActionRefResolver((_, _, _, _) => Task.FromResult(new ActionRefResolution())),
            new NetworkConfig(),
            [new IgnoreActionEntry("other-org/*", "*")]);

        _ = await LintOnlineAsync(TagStep, audit);

        await Assert.That(audit.Results.SkippedCount).IsEqualTo(0);
        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    public async Task ResolveAsync_ImpostorCommit_ByReachability()
    {
        var cases = new (string Name, ActionRefResolution Resolution, bool Expected)[]
        {
            ("unreachable", new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Unreachable), true),
            ("tagged", new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: true, Reachability: CommitReachability.Reachable), false),
            ("in the history of a branch", new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Reachable), false),
            ("reachability unknown", new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Unknown), false),
        };

        foreach (var (name, resolution, expected) in cases)
        {
            var diagnostics = await LintOnlineAsync(ShaStep, CreateAudit((_, _, _) => resolution));

            var impostor = diagnostics.Where(static d => d.RuleId == "impostor-commit").ToArray();
            await Assert.That(impostor.Length).IsEqualTo(expected ? 1 : 0).Because(name);
            if (expected)
            {
                await Assert.That(impostor[0].Message).Contains("is not in the history of any branch or tag (possible impostor commit from a fork)").Because(name);
            }
        }
    }

    [Test]
    public async Task ResolveAsync_StaleActionRefs_ByTagState()
    {
        var cases = new (string Name, ActionRefResolution Resolution, bool Expected)[]
        {
            ("untagged and reachable", new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Reachable), true),
            ("untagged and reachability unknown", new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Unknown), true),
            ("tagged", new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: true, Reachability: CommitReachability.Reachable), false),
            ("tag list incomplete", new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Reachable, IsTagListComplete: false), false),
            // impostor-commit reports this one.
            ("unreachable", new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Unreachable), false),
            ("missing", new(CommitExists: false, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Unknown), false),
        };

        foreach (var (name, resolution, expected) in cases)
        {
            var diagnostics = await LintOnlineAsync(ShaStep, CreateAudit((_, _, _) => resolution));

            await Assert.That(diagnostics.Count(static d => d.RuleId == "stale-action-refs")).IsEqualTo(expected ? 1 : 0).Because(name);
        }
    }

    [Test]
    public async Task ResolveAsync_StaleActionRefs_ReportsWhatImpostorCommitWouldReport_WhenItIsDisabled()
    {
        var staleOnly = new LintConfig
        {
            Rules = new Dictionary<string, RuleConfig>(StringComparer.Ordinal)
            {
                [RuleId.StaleActionRefs.ToId()] = new() { Enabled = true },
            },
        };
        var cases = new (string Name, ActionRefResolution Resolution, bool Expected)[]
        {
            ("unreachable", new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Unreachable), true),
            ("missing", new(CommitExists: false, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Unknown), true),
            // No branch or tag contains the commit, so it is no tag's commit, whatever tags the lookup read.
            ("unreachable, tag list incomplete", new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Unreachable, IsTagListComplete: false), true),
            ("tagged", new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: true, Reachability: CommitReachability.Reachable), false),
            ("reachable, tag list incomplete", new(CommitExists: true, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Reachable, IsTagListComplete: false), false),
        };

        foreach (var (name, resolution, expected) in cases)
        {
            var diagnostics = await LintOnlineAsync(ShaStep, CreateAudit((_, _, _) => resolution), staleOnly);

            await Assert.That(diagnostics.Count(static d => d.RuleId == "stale-action-refs")).IsEqualTo(expected ? 1 : 0).Because(name);
            await Assert.That(diagnostics.Count(static d => d.RuleId == "impostor-commit")).IsEqualTo(0).Because(name);
        }
    }

    [Test]
    public async Task ResolveAsync_SeverityOverride_AppliesToOnlineDiagnostics()
    {
        var config = new LintConfig
        {
            Rules = new Dictionary<string, RuleConfig>(StringComparer.Ordinal)
            {
                [RuleId.ImpostorCommit.ToId()] = new() { Enabled = true, Severity = DiagnosticSeverity.Warning },
            },
        };
        var audit = CreateAudit(static (_, _, _) => new ActionRefResolution(CommitExists: false, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Unknown));

        var diagnostics = await LintOnlineAsync(ShaStep, audit, config);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Severity).IsEqualTo(DiagnosticSeverity.Warning);
    }

    [Test]
    public async Task ResolveAsync_InlineSuppression_AppliesToOnlineDiagnostics()
    {
        var yaml = $"""
            jobs:
              build:
                runs-on: ubuntu-latest
                steps:
                  # seiton: disable-next-line impostor-commit
                  - uses: actions/checkout@{Sha}
            """;
        var audit = CreateAudit(static (_, _, _) => new ActionRefResolution(CommitExists: false, HasBranchReference: false, HasTagReference: false, IsTaggedCommit: false, Reachability: CommitReachability.Unknown));

        var diagnostics = await LintOnlineAsync(yaml, audit);

        await Assert.That(diagnostics).IsEmpty();
    }

    private sealed class DelegateActionAdvisoryProvider(
        Func<string, string, string, CancellationToken, Task<ActionAdvisory?>> impl) : IActionAdvisoryProvider
    {
        public Task<ActionAdvisory?> GetAdvisoryAsync(string owner, string repo, string reference, CancellationToken cancellationToken = default)
            => impl(owner, repo, reference, cancellationToken);
    }

    private sealed class DelegateActionRefResolver(
        Func<string, string, string, CancellationToken, Task<ActionRefResolution>> impl) : IActionRefResolver
    {
        public Task<ActionRefResolution> ResolveAsync(string owner, string repo, string reference, CancellationToken cancellationToken = default)
            => impl(owner, repo, reference, cancellationToken);
    }
}
