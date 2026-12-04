using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Lockfile;
using Seiton.Core.Linting.PinRemediation;
using Seiton.Core.Linting.Rules;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{
    private const string LockedCommit = "3d3c42e5aac5ba805825da76410c181273ba90b1";
    private const string LockedCommit64 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string NotPinned = "is not pinned to a full-length commit SHA";
    private const string NotLocked = "is not covered for this workflow by .github/workflows/actions.lock";
    private const string LockedComposite = """
        name: setup
        description: setup
        runs:
          using: composite
          steps:
            - uses: actions/checkout@v7.0.1
        """;

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_CoveredStep_NotReported()
    {
        var cases = new (string Name, string Uses, string[] Pins)[]
        {
            ("tag", "actions/checkout@v7.0.1", ["actions/checkout@v7.0.1"]),
            ("escaped tag", "\"actions/checkout@v\\x37.0.1\"", ["actions/checkout@v7.0.1"]),
            ("escaped separator", "\"actions/checkout\\x40v7.0.1\"", ["actions/checkout@v7.0.1"]),
            ("partial version", "actions/checkout@v7", ["actions/checkout@v7"]),
            ("branch", "actions/checkout@main", ["actions/checkout@main"]),
            ("branch with slash", "github/gh-actions-lock@verify/v0.5.1", ["github/gh-actions-lock@verify/v0.5.1"]),
            ("sub-action path", "github/codeql-action/init@v4.39.4", ["github/codeql-action@v4.39.4"]),
            ("owner and repo case", "Actions/CheckOut@v7.0.1", ["actions/checkout@v7.0.1"]),
            ("other pins beside it", "actions/checkout@v7.0.1", ["actions/cache@v6.1.0", "actions/checkout@v7.0.1", "actions/attest@v4.1.0"]),
            ("64 digit sha", $"actions/checkout@{LockedCommit64.ToUpperInvariant()}", [$"actions/checkout@{LockedCommit64.ToUpperInvariant()}"]),
            ("sub-action path with dots", "actions/checkout/a.b/c@v7.0.1", ["actions/checkout@v7.0.1"]),
            ("action directory below the workflow directory", "actions/checkout/.github/workflows/a@v7.0.1", ["actions/checkout@v7.0.1"]),
            ("workflow file name in another directory", "actions/checkout/x/.github/workflows/a.yml@v7.0.1", ["actions/checkout@v7.0.1"]),
        };

        foreach (var (name, uses, pins) in cases)
        {
            using var repository = new LockfileRepository();
            repository.WriteLockfile("ci.yml", pins);

            var diagnostics = repository.LintStep("ci.yml", uses);

            await Assert.That(Messages(diagnostics)).IsEmpty().Because(name);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_UncoveredStepInOnboardedWorkflow_ReportedWithoutPinFix()
    {
        var cases = new (string Name, string Uses, string[] Pins)[]
        {
            ("no pins", "actions/checkout@v7.0.1", []),
            ("other ref", "actions/checkout@v7.0.1", ["actions/checkout@v7.0.0"]),
            ("partial version is another key", "actions/checkout@v7", ["actions/checkout@v7.0.1"]),
            ("ref case", "actions/checkout@Main", ["actions/checkout@main"]),
            ("other repo", "actions/checkout@v7.0.1", ["actions/cache@v7.0.1"]),
            ("locked by commit only", "actions/checkout@v7.0.1", [$"actions/checkout@{LockedCommit}"]),
        };

        foreach (var (name, uses, pins) in cases)
        {
            using var repository = new LockfileRepository();
            repository.WriteLockfile("ci.yml", pins);

            var diagnostics = repository.LintStep("ci.yml", uses);

            await Assert.That(diagnostics.Length).IsEqualTo(1).Because(name);
            await Assert.That(diagnostics[0].Message).Contains(NotPinned).Because(name);
            await Assert.That(diagnostics[0].Message).Contains(NotLocked).Because(name);
            await Assert.That(diagnostics[0].Message).DoesNotContain("fixable").Because(name);
            await Assert.That(diagnostics[0].Message).EndsWith($"see https://github.com/{uses.Replace("@", "/tree/")}").Because(name);
            await Assert.That(diagnostics[0].Help!).Contains("gh actions-lock").Because(name);
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostics[0], out _)).IsFalse().Because(name);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_ReferenceThatNoEntryCanCover_ReportedWithoutLockCommand()
    {
        foreach (var uses in new[]
        {
            "actions/checkout@refs/heads/main", "actions/checkout@refs/tags/v7", "actions/checkout@main~1", "actions/checkout@v7.0.1-4-gabc1234",
            "actions/checkout@main:action.yml", "actions/checkout@v1..v2", "actions/checkout@${x}", "\" actions/checkout@v7.0.1\"", "\"actions/checkout@v7.0.1 \"",
            "actions/checkout/sub@evil@v7.0.1", "actions/checkout@v7.0.1@x", "actions/checkout/../../evil@v7.0.1", "actions/checkout/./x@v7.0.1",
            "actions/checkout//x@v7.0.1", "actions/checkout/@v7.0.1", "actions/checkout/a%2e%2e@v7.0.1", "actions/checkout/a b@v7.0.1",
            "\"actions/checkout/a\\\\..\\\\..@v7.0.1\"", "actions/checkout/.github/workflows/x.yml@v7.0.1", "actions/checkout/.github/workflows/x.yaml@v7.0.1",
            "actions/checkout@${{ github.sha }}",
        })
        {
            var cases = new (string Name, Action<LockfileRepository> Arrange, bool HasUsesRef, string? Help)[]
            {
                ("onboarded", static r => r.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]), false, "Seiton does not match this form of reference with the lockfile"),
                ("not onboarded", static r => r.WriteLockfile("other.yml", ["actions/checkout@v7.0.1"]), true, null),
                ("no lockfile", static _ => { }, true, null),
                ("unusable", static r => r.WriteLockfileText("version: v0.0.3\nextra: 1\n"), false, "cannot be used: line 2: unknown field 'extra'"),
            };
            foreach (var (name, arrange, hasUsesRef, help) in cases)
            {
                using var repository = new LockfileRepository();
                arrange(repository);

                var diagnostic = repository.LintStep("ci.yml", uses).Single();

                await Assert.That(diagnostic.Message).Contains(NotPinned).Because($"{uses}: {name}");
                await Assert.That(diagnostic.Help ?? "").DoesNotContain("gh actions-lock .github").Because($"{uses}: {name}");
                await Assert.That(diagnostic.Help ?? "").DoesNotContain("'gh actions-lock'").Because($"{uses}: {name}");
                await Assert.That(diagnostic.Help ?? "").Contains(help ?? "").Because($"{uses}: {name}");
                await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostic, out _)).IsFalse().Because($"{uses}: {name}");
                await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostic, out _)).IsEqualTo(hasUsesRef).Because($"{uses}: {name}");
            }
        }
    }

    [Test]
    [Arguments("actions/checkout@${{github.ref_name}}", "${{github.ref_name}}")]
    [Arguments("actions/checkout@${x}", "${x}")]
    [Arguments("actions/checkout@v7\u00A0", "v7\u00A0")]
    [Arguments("actions/checkout@v7\u3000", "v7\u3000")]
    public async Task UnpinnedUsesRule_Lockfile_SameTextThatIsAnotherReference_IsNotCovered(string uses, string reference)
    {
        // The lockfile has the text as a ref, so only the form of the value keeps the step from being covered.
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", ["actions/checkout@" + reference]);

        var diagnostic = repository.LintStep("ci.yml", $"\"{uses}\"").Single();

        await Assert.That(diagnostic.Message).Contains(NotLocked);
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_ShaPinnedStep_NotReportedWhateverTheLockfileSays()
    {
        var cases = new (string Name, Action<LockfileRepository> Arrange)[]
        {
            ("onboarded without entry", static r => r.WriteLockfile("ci.yml", [])),
            ("onboarded with entry for a tag", static r => r.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"])),
            ("not onboarded", static r => r.WriteLockfile("other.yml", [])),
            ("unusable", static r => r.WriteLockfileText("version: v0.0.3\nextra: 1\n")),
        };
        foreach (var (name, arrange) in cases)
        {
            using var repository = new LockfileRepository();
            arrange(repository);

            await Assert.That(Messages(repository.LintStep("ci.yml", $"actions/checkout@{LockedCommit}"))).IsEmpty().Because(name);
            await Assert.That(Messages(repository.Lint("action.yml", LockedComposite.Replace("v7.0.1", LockedCommit)))).IsEmpty().Because(name);
            await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.2").Length).IsEqualTo(1).Because(name);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_DoesNotApply_ReportedAsToday()
    {
        var cases = new (string Name, Action<LockfileRepository> Arrange, LintConfig? Config)[]
        {
            ("no lockfile", static _ => { }, null),
            ("workflow is not listed", static r => r.WriteLockfile("other.yml", ["actions/checkout@v7.0.1"]), null),
            ("listed path differs by case", static r => r.WriteLockfile("CI.yml", ["actions/checkout@v7.0.1"]), null),
            ("listed without directory", static r => r.WriteLockfileText(LockfileText("ci.yml", ["actions/checkout@v7.0.1"])), null),
            ("lockfile at repository root", static r => r.WriteFile("actions.lock", LockfileText(".github/workflows/ci.yml", ["actions/checkout@v7.0.1"])), null),
            ("lockfile in .github", static r => r.WriteFile(".github/actions.lock", LockfileText(".github/workflows/ci.yml", ["actions/checkout@v7.0.1"])), null),
            (
                "GitHub Enterprise Server",
                static r => r.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]),
                new LintConfig { Network = new NetworkConfig { GitHub = new GitHubNetworkConfig { GhesApiUrl = "https://ghes.example.com/api/v3" } } }),
        };

        foreach (var (name, arrange, config) in cases)
        {
            using var repository = new LockfileRepository();
            arrange(repository);

            var diagnostics = repository.LintStep("ci.yml", "actions/checkout@v7.0.1", config);

            await Assert.That(diagnostics.Length).IsEqualTo(1).Because(name);
            await Assert.That(diagnostics[0].Message).Contains(NotPinned).Because(name);
            await Assert.That(diagnostics[0].Message).DoesNotContain("actions.lock").Because(name);
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostics[0], out _)).IsTrue().Because(name);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_Unusable_ReportedWithReasonAndWithoutPinFix()
    {
        const string Verify = "run 'gh actions-lock --verify' to check it";
        var cases = new (string Name, string Text, string Reason, string Advice, string ActionAdvice)[]
        {
            ("malformed", "version: 'v0.0.3\n", "invalid YAML", Verify, Verify),
            ("newer version", LockfileText(".github/workflows/ci.yml", ["actions/checkout@v7.0.1"]).Replace("v0.0.3", "v0.0.4"), "version 'v0.0.4' is not supported", "Update Seiton to read it", "Update Seiton to read it"),
            (
                "older version",
                LockfileText(".github/workflows/ci.yml", ["actions/checkout@v7.0.1"]).Replace("v0.0.3", "v0.0.1"),
                "version 'v0.0.1' is not supported",
                "run 'gh actions-lock .github/workflows/ci.yml' to upgrade it",
                "run 'gh actions-lock WORKFLOW_PATH' to upgrade it"),
            ("unknown field", LockfileText(".github/workflows/ci.yml", ["actions/checkout@v7.0.1"]) + "extra: 1\n", "unknown field 'extra'", Verify, Verify),
            ("empty", "", "must be a mapping", Verify, Verify),
            ("oversized", new string('#', (1 << 20) + 1), "exceeds", Verify, Verify),
            ("ref with at sign", LockfileText(".github/workflows/ci.yml", ["actions/checkout@a@b"]), "invalid pin", Verify, Verify),
        };

        foreach (var (name, text, reason, advice, actionAdvice) in cases)
        {
            using var repository = new LockfileRepository();
            repository.WriteLockfileText(text);

            var diagnostics = repository.LintStep("ci.yml", "actions/checkout@v7.0.1");

            await Assert.That(diagnostics.Length).IsEqualTo(1).Because(name);
            await Assert.That(diagnostics[0].Message).Contains(NotPinned).Because(name);
            await Assert.That(diagnostics[0].Message).DoesNotContain("fixable").Because(name);
            await Assert.That(diagnostics[0].Help!).Contains(".github/workflows/actions.lock").Because(name);
            await Assert.That(diagnostics[0].Help!).Contains(reason).Because(name);
            // The one-line format prints no help, so the message has to name the lockfile.
            await Assert.That(diagnostics[0].Message).Contains(".github/workflows/actions.lock cannot be used").Because(name);
            await Assert.That(diagnostics[0].Message).DoesNotContain(NotLocked).Because(name);
            await Assert.That(diagnostics[0].Help!).EndsWith(advice).Because(name);
            await Assert.That(repository.Lint("action.yml", LockedComposite).Single().Help!).EndsWith(actionAdvice).Because(name);
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostics[0], out _)).IsFalse().Because(name);
            await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostics[0], out _)).IsFalse().Because(name);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_Unreadable_IsUnusable()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
        var engine = new LintEngine([new UnpinnedUsesRule()]);
        using (repository.OpenLockfileExclusively())
        {
            var diagnostics = repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine);

            await Assert.That(diagnostics.Length).IsEqualTo(1);
            await Assert.That(diagnostics[0].Help!).Contains("file cannot be read");
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostics[0], out _)).IsFalse();
        }

        // The file did not change, so its length and time must not keep the error.
        await Assert.That(Messages(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine))).IsEmpty();
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_ReusableWorkflowCall_IsNotCovered()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", ["octo-org/workflows@v1"]);

        var diagnostics = repository.Lint(".github/workflows/ci.yml", """
            on: push
            jobs:
              call:
                uses: octo-org/workflows/.github/workflows/release.yml@v1
            """);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Message).Contains(NotPinned);
        await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostics[0], out _)).IsTrue();
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_CompositeAction_ReportedWithoutPinFixWhenLockfileRecordsRef()
    {
        var cases = new (string Name, Action<LockfileRepository> Arrange, bool IsPinnable, string? Help)[]
        {
            ("no lockfile", static _ => { }, true, null),
            ("recorded for a workflow", static r => r.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]), false, "run 'gh actions-lock WORKFLOW_PATH' for that workflow in the same change"),
            ("recorded for another ref", static r => r.WriteLockfile("ci.yml", ["actions/checkout@v7.0.0"]), true, null),
            ("no workflow has pins", static r => r.WriteLockfile("ci.yml", []), true, null),
            ("lockfile cannot be used", static r => r.WriteLockfileText("version: v0.0.3\nextra: 1\n"), false, "cannot be used: line 2: unknown field 'extra'"),
        };

        foreach (var path in new[] { "action.yml", ".github/actions/setup/action.yml", ".github/workflows/action.yml" })
        {
            foreach (var (name, arrange, isPinnable, help) in cases)
            {
                using var repository = new LockfileRepository();
                arrange(repository);

                var diagnostics = repository.Lint(path, LockedComposite);

                await Assert.That(diagnostics.Length).IsEqualTo(1).Because($"{path}: {name}");
                await Assert.That(diagnostics[0].Message).Contains(NotPinned).Because($"{path}: {name}");
                // The one-line format prints no help, so the message has to name the lockfile.
                await Assert.That(diagnostics[0].Message.Contains("actions.lock")).IsEqualTo(!isPinnable).Because($"{path}: {name}");
                await Assert.That(diagnostics[0].Message.Contains("but is recorded in .github/workflows/actions.lock")).IsEqualTo(name == "recorded for a workflow").Because($"{path}: {name}");
                await Assert.That(diagnostics[0].Message.Contains("fixable")).IsEqualTo(isPinnable).Because($"{path}: {name}");
                await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostics[0], out _)).IsEqualTo(isPinnable).Because($"{path}: {name}");
                await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostics[0], out _)).IsFalse().Because($"{path}: {name}");
                await Assert.That(diagnostics[0].Help ?? "").Contains(help ?? "").Because($"{path}: {name}");
                await Assert.That(diagnostics[0].Help?.Contains("actions.lock") ?? false).IsEqualTo(help is not null).Because($"{path}: {name}");
            }
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_EscapedReferenceThatLockfileDoesNotManage_ReportedAsWithoutLockfile()
    {
        var cases = new (string Name, string Path, string Pattern)[]
        {
            ("action metadata", "action.yml", LockedComposite),
            ("workflow that is not onboarded", ".github/workflows/ci.yml", StepWorkflow("actions/checkout@v7.0.1")),
        };
        foreach (var (name, path, pattern) in cases)
        {
            foreach (var (uses, separator) in new[] { ("\"act\\x69ons/cache@v9\"", "@"), ("\"actions/cache\\x40v9\"", "\\x40") })
            {
                var yaml = pattern.Replace("actions/checkout@v7.0.1", uses);
                using var repository = new LockfileRepository();
                var expected = repository.Lint(path, yaml).Single();
                await Assert.That(expected.Message).StartsWith("'actions/cache@v9' " + NotPinned).Because($"{name}: {uses}");
                await Assert.That(expected.Location.Start).IsEqualTo(yaml.IndexOf(separator, StringComparison.Ordinal)).Because($"{name}: {uses}");

                repository.WriteLockfile("other.yml", ["actions/checkout@v7.0.1"]);
                var actual = repository.Lint(path, yaml).Single();

                await Assert.That(actual.Message).IsEqualTo(expected.Message).Because($"{name}: {uses}");
                await Assert.That(actual.Severity).IsEqualTo(expected.Severity).Because($"{name}: {uses}");
                await Assert.That(actual.Location).IsEqualTo(expected.Location).Because($"{name}: {uses}");
                PinDiagnosticMetadata.TryGetUsesRef(expected, out var expectedRef);
                PinDiagnosticMetadata.TryGetUsesRef(actual, out var actualRef);
                await Assert.That(actualRef).IsEqualTo(expectedRef).Because($"{name}: {uses}");
            }
        }
    }

    // GitHub reads the YAML value. The local action is in a directory named a, and the escaped SHA is a full SHA.
    [Test]
    public async Task UnpinnedUsesRule_EscapedReference_IsClassifiedByItsValueInEachLockfileState()
    {
        var cases = new (string Uses, string? Separator)[]
        {
            ("\"./.github/actions/\\x61\"", null),
            ("\"actions/checkout@\\x33d3c42e5aac5ba805825da76410c181273ba90b1\"", null),
            ("\"actions/cache@v\\x34\"", "@"),
            ("\"actions/cache\\x40v4\"", "\\x40"),
        };
        foreach (var lockfileWorkflow in new[] { null, "other.yml", "ci.yml" })
        {
            foreach (var (uses, separator) in cases)
            {
                using var repository = new LockfileRepository();
                repository.WriteFile(".github/actions/a/action.yml", "name: a\ndescription: a\nruns: {using: composite, steps: []}\n");
                if (lockfileWorkflow is not null)
                {
                    repository.WriteLockfile(lockfileWorkflow, []);
                }

                var yaml = StepWorkflow(uses);
                var diagnostics = repository.Lint(".github/workflows/ci.yml", yaml);

                var because = $"{lockfileWorkflow ?? "no lockfile"}: {uses}";
                if (separator is null)
                {
                    await Assert.That(diagnostics).IsEmpty().Because(because);
                    continue;
                }

                var diagnostic = diagnostics.Single();
                await Assert.That(diagnostic.Severity).IsEqualTo(DiagnosticSeverity.Warning).Because(because);
                await Assert.That(diagnostic.Message).StartsWith("'actions/cache@v4' ").Because(because);
                await Assert.That(diagnostic.Location.Start).IsEqualTo(yaml.IndexOf(separator, StringComparison.Ordinal)).Because(because);
            }
        }
    }

    // A pin fix resolves the owner, repository and ref written in the source. Each reference has an escape in one of them
    // or in the `@`.
    [Test]
    [Arguments(null)]
    [Arguments("other.yml")]
    public async Task UnpinnedUsesRule_EscapeInOwnerRepositoryOrRef_IsReportedWithoutPinFix(string? lockfileWorkflow)
    {
        foreach (var uses in new[] { "\"\\x61ctions/cache@v4\"", "\"actions/c\\x61che@v4\"", "\"actions/cache\\x40v4\"", "\"actions/cache@v\\x34\"" })
        {
            using var repository = new LockfileRepository();
            if (lockfileWorkflow is not null)
            {
                repository.WriteLockfile(lockfileWorkflow, []);
            }

            var diagnostic = repository.LintStep("ci.yml", uses).Single();

            await Assert.That(diagnostic.Message).StartsWith("'actions/cache@v4' " + NotPinned).Because(uses);
            await Assert.That(diagnostic.Message).DoesNotContain("fixable").Because(uses);
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostic, out _)).IsFalse().Because(uses);
            await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostic, out _)).IsTrue().Because(uses);
        }
    }

    // The source text has the owner, repository and ref of the value, so the fix resolves the value and keeps the escape.
    [Test]
    [Arguments(null)]
    [Arguments("other.yml")]
    public async Task UnpinnedUsesRule_EscapeInPath_KeepsPinFixOfSourceText(string? lockfileWorkflow)
    {
        using var repository = new LockfileRepository();
        if (lockfileWorkflow is not null)
        {
            repository.WriteLockfile(lockfileWorkflow, []);
        }

        var diagnostic = repository.LintStep("ci.yml", "\"actions/cache/p\\x61th@v4\"").Single();

        await Assert.That(diagnostic.Message).StartsWith("'actions/cache/path@v4' " + NotPinned);
        await Assert.That(diagnostic.Message).Contains("fixable");
        await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostic, out var usesRef)).IsTrue();
        await Assert.That(usesRef).IsEqualTo("actions/cache/p\\x61th@v4");
    }

    // The plain and the quoted scalar have the same text between the quotes, and they are two values.
    [Test]
    [Arguments("actions/cache@v\\x34", "\"actions/cache@v\\x34\"")]
    [Arguments("\"actions/cache@v\\x34\"", "actions/cache@v\\x34")]
    public async Task UnpinnedUsesRule_PlainAndEscapedReferenceWithSameText_AreEachReportedByTheirValue(string first, string second)
    {
        foreach (var (lockfileWorkflow, expected) in new (string?, string[])[]
        {
            (null, ["'actions/cache@v\\x34' fixable", "'actions/cache@v4'"]),
            ("ci.yml", ["'actions/cache@v\\x34'", "'actions/cache@v4'"]),
        })
        {
            using var repository = new LockfileRepository();
            if (lockfileWorkflow is not null)
            {
                repository.WriteLockfile(lockfileWorkflow, []);
            }

            var diagnostics = repository.Lint(".github/workflows/ci.yml", StepWorkflow(first + "\n      - uses: " + second));

            await Assert.That(diagnostics.Select(static d => d.Message.Split(' ')[0] + (d.Message.Contains("fixable") ? " fixable" : "")))
                .IsEquivalentTo(expected).Because(lockfileWorkflow ?? "no lockfile");
        }
    }

    [Test]
    [Arguments("\"act\\x69ons/checkout@v7.0.1\"", "@")]
    [Arguments("\"actions/checkout\\x40v7.0.1\"", "\\x40")]
    public async Task UnpinnedUsesRule_Lockfile_EscapedReferenceInActionThatLockfileRecords_ReportedWithoutPinFix(string uses, string separator)
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
        var yaml = LockedComposite.Replace("actions/checkout@v7.0.1", uses);

        var diagnostic = repository.Lint("action.yml", yaml).Single();

        await Assert.That(diagnostic.Message).StartsWith("'actions/checkout@v7.0.1' " + NotPinned + " but is recorded in");
        await Assert.That(diagnostic.Location.Start).IsEqualTo(yaml.IndexOf(separator, StringComparison.Ordinal));
        await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostic, out _)).IsFalse();
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_UncoveredStep_LocationIsRef()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", []);

        // The separator is written as an escape in the last value, so the escape is the location.
        foreach (var uses in new[] { "actions/checkout@v7.0.1", "\"act\\x69ons/checkout@v7.0.1\"", "\"actions/checkout\\x40v7.0.1\"" })
        {
            var yaml = StepWorkflow(uses);
            var separator = uses.Contains("x40") ? "\\x40" : "@";

            var diagnostic = repository.Lint(".github/workflows/ci.yml", yaml).Single();

            await Assert.That(diagnostic.Location.Start).IsEqualTo(yaml.IndexOf(separator, StringComparison.Ordinal)).Because(uses);
            await Assert.That(diagnostic.Message).StartsWith("'actions/checkout@v7.0.1'").Because(uses);
        }
    }

    [Test]
    [Arguments("\"actions/checkout@v\\x37\"")]
    [Arguments("\"act\\x69ons/checkout@v7\"")]
    public async Task UnpinnedUsesRule_Lockfile_EscapedReferenceThatEntryCanCover_SuggestsLocking(string uses)
    {
        foreach (var lockfileWorkflow in new[] { null, "other.yml" })
        {
            using var repository = new LockfileRepository();
            if (lockfileWorkflow is not null)
            {
                repository.WriteLockfile(lockfileWorkflow, []);
            }

            var diagnostic = repository.LintStep("ci.yml", uses).Single();

            await Assert.That(diagnostic.Help!).Contains("gh actions-lock").Because(lockfileWorkflow ?? "no lockfile");
            await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostic, out _)).IsTrue().Because(lockfileWorkflow ?? "no lockfile");
        }
    }

    [Test]
    [Arguments(255)]
    [Arguments(256)]
    [Arguments(257)]
    [Arguments(1000)]
    public async Task UnpinnedUsesRule_Lockfile_LongRef_SuggestsLocking(int length)
    {
        using var repository = new LockfileRepository();

        var diagnostic = repository.LintStep("ci.yml", "actions/checkout@" + new string('x', length)).Single();

        await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostic, out _)).IsTrue();
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_RepositoryRootThatCannotBeListed_UsesPathAsWritten()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
        repository.WriteFile(".github/workflows/ci.yml", "");
        var yaml = Encoding.UTF8.GetBytes(StepWorkflow("actions/checkout@v7.0.1"));
        using (repository.DenyListingOfRoot())
        {
            if (repository.CanListRoot)
            {
                Skip.Test("The user can list every directory.");
            }

            foreach (var (path, expected) in new[] { (".github/workflows/ci.yml", 0), (".GITHUB/workflows/ci.yml", 1) })
            {
                using var result = new LintEngine([new UnpinnedUsesRule()]).Check(yaml, repository.GetPath(path));
                await Assert.That(result.DiagnosticCount).IsEqualTo(expected).Because(path);
            }

            repository.DeleteLockfile();
            using var withoutLockfile = new LintEngine([new UnpinnedUsesRule()]).Check(yaml, repository.GetPath(".github/workflows/ci.yml"));
            await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(withoutLockfile.CopyDiagnostics().Single(), out _)).IsTrue();
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_WorkflowsOnOneEngine_DoNotShareState()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfileText("version: v0.0.3\nworkflows:\n  .github/workflows/a.yml: []\n  .github/workflows/b.yml: []\n");
        var engine = new LintEngine([new UnpinnedUsesRule()]);

        // Both refs have the same offset and length.
        foreach (var (file, uses) in new[] { ("a.yml", "actions/checkout@v7.0.1"), ("b.yml", "actions/checkout@v7.0.2"), ("a.yml", "actions/checkout@v7.0.3") })
        {
            var diagnostic = repository.LintStep(file, uses, engine: engine).Single();

            await Assert.That(diagnostic.Message).StartsWith($"'{uses}'");
            await Assert.That(diagnostic.Help!).Contains($"'gh actions-lock .github/workflows/{file}'");
            await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostic, out var workflow)).IsTrue();
            await Assert.That(workflow).IsEqualTo(".github/workflows/" + file);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_StepsOfWorkflowThatIsNotManaged_HaveTheirOwnUsesRef()
    {
        var cases = new (string Name, Action<LockfileRepository> Arrange, string Target)[]
        {
            ("no lockfile", static _ => { }, ""),
            ("not onboarded", static r => r.WriteLockfile("other.yml", []), ".github/workflows/ci.yml"),
        };
        foreach (var (name, arrange, target) in cases)
        {
            using var repository = new LockfileRepository();
            arrange(repository);
            string[] uses = ["actions/checkout@v7.0.1", "docker/login-action@v4", "actions/checkout@v7.0.1"];

            var diagnostics = repository.Lint(".github/workflows/ci.yml", $"""
                on: push
                jobs:
                  build:
                    runs-on: ubuntu-24.04
                    steps:
                      - uses: {uses[0]}
                      - uses: {uses[1]}
                      - uses: {uses[2]}
                """);

            await Assert.That(diagnostics.Length).IsEqualTo(3).Because(name);
            for (var i = 0; i < uses.Length; i++)
            {
                PinDiagnosticMetadata.TryGetUsesRef(diagnostics[i], out var usesRef);
                await Assert.That(usesRef).IsEqualTo(uses[i]).Because(name);
                await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostics[i], out var workflow)).IsTrue().Because(name);
                await Assert.That(workflow).IsEqualTo(target).Because(name);
            }
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_ReadWorkflowLockfile_AppliesToOneRun()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
        var engine = new LintEngine([new UnpinnedUsesRule()]);

        foreach (var (read, expected) in new (bool?, int)[] { (null, 0), (false, 1), (null, 0), (false, 1), (true, 0) })
        {
            var config = read is { } value ? new LintConfig { ReadWorkflowLockfile = value } : null;
            await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", config, engine).Length).IsEqualTo(expected);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_CompositeActionAfterWorkflow_IsNotCoveredByWorkflow()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
        var engine = new LintEngine([new UnpinnedUsesRule()]);

        for (var i = 0; i < 2; i++)
        {
            await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(0);
            var workflow = repository.LintStep("ci.yml", "actions/checkout@v7.0.0", engine: engine).Single();
            await Assert.That(workflow.Help!).Contains("gh actions-lock .github/workflows/ci.yml");

            var action = repository.Lint(".github/workflows/action.yml", LockedComposite, engine: engine).Single();
            await Assert.That(action.Help!).Contains("records this ref");
            await Assert.That(action.Message).Contains("'actions/checkout@v7.0.1'");
            await Assert.That(action.Message).DoesNotContain(NotLocked);
            await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(action, out _)).IsFalse();
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_WorkflowInNestedDirectory_IsNotCovered()
    {
        foreach (var path in new[] { "sub/.github/workflows/ci.yml", ".github/workflows/sub/ci.yml", "sub/workflows/ci.yml" })
        {
            using var repository = new LockfileRepository();
            repository.WriteLockfileText(LockfileText(path, ["actions/checkout@v7.0.1"]));

            // A lockfile beside the file belongs to no repository root.
            repository.WriteFile("sub/.github/workflows/actions.lock", LockfileText(".github/workflows/ci.yml", ["actions/checkout@v7.0.1"]));

            var diagnostics = repository.Lint(path, StepWorkflow("actions/checkout@v7.0.1"));

            await Assert.That(diagnostics.Length).IsEqualTo(1).Because(path);
            await Assert.That(diagnostics[0].Message).DoesNotContain("actions.lock").Because(path);
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostics[0], out _)).IsTrue().Because(path);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_DirectoryWithNameOfSameLength_IsNotWorkflowDirectory()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);

        var diagnostic = repository.Lint(".github/workflowz/ci.yml", StepWorkflow("actions/checkout@v7.0.1")).Single();

        await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostic, out _)).IsTrue();
        await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostic, out _)).IsFalse();
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_NestedRepository_UsesItsOwnLockfile()
    {
        using var repository = new LockfileRepository();
        repository.WriteFile("sub/.git", "gitdir: ../.git/modules/sub");
        repository.WriteFile("sub/.github/workflows/actions.lock", LockfileText(".github/workflows/ci.yml", ["actions/checkout@v7.0.1"]));

        await Assert.That(Messages(repository.Lint("sub/.github/workflows/ci.yml", StepWorkflow("actions/checkout@v7.0.1")))).IsEmpty();
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_UncoveredStep_HelpIsOnEveryReport()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", []);

        var diagnostics = repository.Lint(".github/workflows/ci.yml", """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v7.0.1
                  - uses: actions/checkout@v7.0.1
                  - uses: actions/checkout@v7.0.2
            """);

        await Assert.That(diagnostics.Length).IsEqualTo(3);
        await Assert.That(diagnostics.All(static d => d.Help?.Contains("gh actions-lock .github/workflows/ci.yml") == true)).IsTrue();
        await Assert.That(ReferenceEquals(diagnostics[0].Message, diagnostics[1].Message)).IsTrue();
        await Assert.That(diagnostics[2].Message).Contains("actions/checkout@v7.0.2");
        await Assert.That(ReferenceEquals(diagnostics[0].Metadata, diagnostics[2].Metadata)).IsTrue();
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_FileNameInAnotherCase_UsesNameOnDisk()
    {
        using (var repository = new LockfileRepository())
        {
            if (repository.DistinguishesCase)
            {
                Skip.Test("The file system distinguishes case, so another spelling is another file.");
            }

            repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
            repository.WriteFile(".github/workflows/ci.yml", "");

            foreach (var typed in new[] { ".github/workflows/CI.yml", ".GitHub/workflows/ci.yml", ".github/Workflows/Ci.yml" })
            {
                await Assert.That(Messages(repository.Lint(typed, StepWorkflow("actions/checkout@v7.0.1")))).IsEmpty().Because(typed);
                var uncovered = repository.Lint(typed, StepWorkflow("actions/checkout@v7.0.0"));
                await Assert.That(uncovered[0].Message).Contains(NotLocked).Because(typed);
                await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(uncovered[0], out _)).IsFalse().Because(typed);
            }
        }

        using (var repository = new LockfileRepository())
        {
            // GitHub sees ci.yml, which the lockfile does not list.
            repository.WriteLockfile("CI.yml", ["actions/checkout@v7.0.1"]);
            repository.WriteFile(".github/workflows/ci.yml", "");

            await Assert.That(repository.Lint(".github/workflows/CI.yml", StepWorkflow("actions/checkout@v7.0.1")).Length).IsEqualTo(1);
        }

        using (var repository = new LockfileRepository())
        {
            var engine = new LintEngine([new UnpinnedUsesRule()]);
            repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
            var path = repository.WriteFile(".github/workflows/CI.yml", "");
            var directory = Path.GetDirectoryName(path)!;
            Directory.SetLastWriteTimeUtc(directory, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(1);

            // A move soon after the creation of the file can leave the time of the directory as it was.
            File.Move(path, Path.Combine(directory, "ci.yml"));
            Directory.SetLastWriteTimeUtc(directory, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
            await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(0);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_RepositoriesOnOneEngine_DoNotShareDirectoryNames()
    {
        using var exact = new LockfileRepository();
        using var otherCase = new LockfileRepository();
        if (exact.DistinguishesCase)
        {
            Skip.Test("The file system distinguishes case, so another spelling is another file.");
        }

        exact.WriteFile(".github/workflows/ci.yml", "");
        otherCase.WriteFile(".github/Workflows/ci.yml", "");
        foreach (var isExactFirst in new[] { false, true })
        {
            var engine = new LintEngine([new UnpinnedUsesRule()]);
            foreach (var isExact in new[] { isExactFirst, !isExactFirst })
            {
                var diagnostic = (isExact ? exact : otherCase).LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Single();
                await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostic, out _)).IsEqualTo(isExact);
            }
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_LockfileNameInAnotherCase_IsNotLockfile()
    {
        // On a file system that ignores case, the expected path opens each of these files.
        foreach (var path in new[] { ".github/workflows/Actions.lock", ".GitHub/workflows/actions.lock", ".github/Workflows/actions.lock" })
        {
            using var repository = new LockfileRepository();
            repository.WriteFile(path, LockfileText(".github/workflows/ci.yml", ["actions/checkout@v7.0.1"]));

            var step = repository.LintStep("ci.yml", "actions/checkout@v7.0.1").Single();
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(step, out _)).IsTrue().Because(path);

            var action = repository.Lint("action.yml", LockedComposite).Single();
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(action, out _)).IsTrue().Because(path);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_FileSystemThatDistinguishesCase_OtherSpellingIsAnotherFile()
    {
        using var repository = new LockfileRepository();
        if (!repository.DistinguishesCase)
        {
            Skip.Test("The file system ignores case.");
        }

        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
        repository.WriteFile(".github/workflows/ci.yml", "");
        foreach (var path in new[] { ".github/workflows/CI.yml", ".GitHub/workflows/ci.yml", ".github/Workflows/ci.yml" })
        {
            var diagnostic = repository.Lint(path, StepWorkflow("actions/checkout@v7.0.1")).Single();
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostic, out _)).IsTrue().Because(path);
            await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostic, out _)).IsEqualTo(path.StartsWith(".github/workflows/", StringComparison.Ordinal)).Because(path);
        }

        await Assert.That(Messages(repository.LintStep("ci.yml", "actions/checkout@v7.0.1"))).IsEmpty();

        // The path names no file, and the file with the other spelling must not stand in for it.
        File.Delete(repository.GetPath(".github/workflows/CI.yml"));
        using var result = new LintEngine([new UnpinnedUsesRule()]).Check(
            Encoding.UTF8.GetBytes(StepWorkflow("actions/checkout@v7.0.1")),
            repository.GetPath(".github/workflows/CI.yml"));
        await Assert.That(result.DiagnosticCount).IsEqualTo(1);
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_FileThatIsNotOnDisk_UsesPathAsWritten()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
        var engine = new LintEngine([new UnpinnedUsesRule()]);

        foreach (var (path, expected, hasLockfileMetadata) in new[] { (".github/workflows/ci.yml", 0, false), (".github/workflows/CI.yml", 1, true), (".GitHub/workflows/ci.yml", 1, false) })
        {
            using var result = engine.Check(Encoding.UTF8.GetBytes(StepWorkflow("actions/checkout@v7.0.1")), repository.GetPath(path));
            await Assert.That(result.DiagnosticCount).IsEqualTo(expected).Because(path);
            await Assert.That(result.CopyDiagnostics().Any(static d => PinDiagnosticMetadata.TryGetLockfileWorkflow(d, out _))).IsEqualTo(hasLockfileMetadata).Because(path);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_DirectoryThatIsNotOnDisk_SuggestsLocking()
    {
        using var repository = new LockfileRepository();

        using var result = new LintEngine([new UnpinnedUsesRule()]).Check(
            Encoding.UTF8.GetBytes(StepWorkflow("actions/checkout@v7.0.1")),
            repository.GetPath(".github/workflows/ci.yml"));

        await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(result.CopyDiagnostics().Single(), out _)).IsTrue();
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_NoLockfile_SuggestionDependsOnDirectoryOnDisk()
    {
        // Where the paths differ, the typed path opens the file only on a file system that ignores case.
        foreach (var (onDisk, typed, isWorkflow) in new[]
        {
            (".github/workflows/ci.yml", ".github/workflows/ci.yml", true),
            (".github/workflows/ci.yml", ".GITHUB/workflows/ci.yml", true),
            (".GitHub/workflows/ci.yml", ".github/workflows/ci.yml", false),
            (".github/Workflows/ci.yml", ".github/workflows/ci.yml", false),
            (".GitHub/workflows/ci.yml", ".GitHub/workflows/ci.yml", false),
        })
        {
            using var repository = new LockfileRepository();
            if (repository.DistinguishesCase && onDisk != typed)
            {
                continue;
            }

            repository.WriteFile(onDisk, "");
            var diagnostic = repository.Lint(typed, StepWorkflow("actions/checkout@v7.0.1")).Single();

            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostic, out _)).IsTrue().Because($"{onDisk}: {typed}");
            await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostic, out _)).IsEqualTo(isWorkflow).Because($"{onDisk}: {typed}");
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_VerboseNamesLockedAction()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);

        var diagnostics = repository.LintStep("ci.yml", "actions/checkout@v7.0.1", new LintConfig { Verbose = true });

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Severity).IsEqualTo(DiagnosticSeverity.Info);
        await Assert.That(diagnostics[0].Message).IsEqualTo("ignored 'actions/checkout@v7.0.1' (locked by .github/workflows/actions.lock)");
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_IgnoreActionsStillApplies()
    {
        var config = new LintConfig
        {
            Rules = new Dictionary<string, RuleConfig>
            {
                ["unpinned-uses"] = new() { IgnoreActions = [new IgnoreActionRule("actions/*", null)] },
            },
        };
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", []);

        await Assert.That(Messages(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", config))).IsEmpty();
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_SuggestsLockingWhenLockfileApplies()
    {
        var cases = new (string Name, Action<LockfileRepository> Arrange, string FileName, string Command, string Metadata, bool HasUsesRef)[]
        {
            ("no lockfile", static _ => { }, "ci.yml", "'gh actions-lock' to lock actions in .github/workflows/actions.lock", "", true),
            ("workflow is not listed", static r => r.WriteLockfile("other.yml", []), "ci.yml", "'gh actions-lock .github/workflows/ci.yml' to add this workflow to .github/workflows/actions.lock", ".github/workflows/ci.yml", true),
            ("step is not covered", static r => r.WriteLockfile("ci.yml", []), "ci.yml", "'gh actions-lock .github/workflows/ci.yml' to lock it", ".github/workflows/ci.yml", false),
            ("file name that a shell would interpret", static r => r.WriteLockfile("other.yml", []), "$(id) x.yml", "'gh actions-lock WORKFLOW_PATH'", ".github/workflows/$(id) x.yml", true),
            ("file name that looks like an option", static r => r.WriteLockfile("other.yml", []), "-x.yml", "'gh actions-lock .github/workflows/-x.yml'", ".github/workflows/-x.yml", true),
        };

        foreach (var (name, arrange, fileName, command, metadata, hasUsesRef) in cases)
        {
            using var repository = new LockfileRepository();
            arrange(repository);

            var diagnostics = repository.LintStep(fileName, "actions/checkout@v7.0.1");

            await Assert.That(diagnostics.Length).IsEqualTo(1).Because(name);
            await Assert.That(diagnostics[0].Help!).Contains(command).Because(name);
            await Assert.That(diagnostics[0].Help!).DoesNotContain("\n").Because(name);
            await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostics[0], out var workflow)).IsTrue().Because(name);
            await Assert.That(workflow).IsEqualTo(metadata).Because(name);
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostics[0], out _)).IsEqualTo(hasUsesRef).Because(name);
        }
    }

    [Test]
    public async Task LockfileCommand_PathWithAnyCharacterOutsideAllowList_IsNotInCommand()
    {
        foreach (var c in " \t`;&|'\"$()<>*?[]{}!#~\\%^=+,@:\u00e9\u30ea\n")
        {
            await Assert.That(LockfileCommand.Build($".github/workflows/a{c}b.yml")).IsEqualTo("gh actions-lock WORKFLOW_PATH").Because($"U+{(int)c:X4}");
        }

        await Assert.That(LockfileCommand.Build(".github/workflows/aZ_09-b.yml")).IsEqualTo("gh actions-lock .github/workflows/aZ_09-b.yml");
        await Assert.That(LockfileCommand.Build()).IsEqualTo("gh actions-lock");
        await Assert.That(LockfileCommand.Build("")).IsEqualTo("gh actions-lock");
        await Assert.That(LockfileCommand.Build("a.yml", "")).IsEqualTo("gh actions-lock");
        await Assert.That(LockfileCommand.Build("a b.yml", "c.yml", "d e.yml")).IsEqualTo("gh actions-lock WORKFLOW_PATH c.yml");
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_DoesNotSuggestLockingWhenLockfileCannotApply()
    {
        var ghes = new LintConfig { Network = new NetworkConfig { GitHub = new GitHubNetworkConfig { GhesApiUrl = "https://ghes.example.com/api/v3" } } };
        const string Call = """
            on: push
            jobs:
              call:
                uses: octo-org/workflows/.github/workflows/release.yml@v1
            """;
        var cases = new (string Name, string Path, string Yaml, LintConfig? Config)[]
        {
            ("GitHub Enterprise Server", ".github/workflows/ci.yml", StepWorkflow("actions/checkout@v7.0.1"), ghes),
            ("reusable workflow call", ".github/workflows/ci.yml", Call, null),
            ("composite action", ".github/actions/setup/action.yml", LockedComposite, null),
            ("workflow in a nested directory", "sub/.github/workflows/ci.yml", StepWorkflow("actions/checkout@v7.0.1"), null),
            ("workflow directory in another case", ".GitHub/workflows/ci.yml", StepWorkflow("actions/checkout@v7.0.1"), null),
        };

        foreach (var (name, path, yaml, config) in cases)
        {
            using var repository = new LockfileRepository();

            var diagnostics = repository.Lint(path, yaml, config);

            await Assert.That(diagnostics.Length).IsEqualTo(1).Because(name);
            await Assert.That(diagnostics[0].Help ?? "").DoesNotContain("gh actions-lock").Because(name);
            await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostics[0], out _)).IsFalse().Because(name);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_SuggestionIsEmittedOncePerWorkflow()
    {
        using var repository = new LockfileRepository();
        var engine = new LintEngine([new UnpinnedUsesRule()]);
        const string Yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: actions/checkout@v7.0.1
                  - uses: docker/login-action@v4
                  - uses: actions/cache@v6.1.0
                  - uses: actions/cache@v6.1.0
            """;

        foreach (var file in new[] { "a.yml", "b.yml" })
        {
            var diagnostics = repository.Lint(".github/workflows/" + file, Yaml, engine: engine);

            await Assert.That(diagnostics.Length).IsEqualTo(4);
            await Assert.That(diagnostics.Count(static d => d.Help?.Contains("gh actions-lock") == true)).IsEqualTo(1);
            await Assert.That(diagnostics.Count(static d => d.Help?.Contains("to ignore this owner") == true)).IsEqualTo(2);
            await Assert.That(diagnostics[2].Metadata).IsNotNull();
            await Assert.That(ReferenceEquals(diagnostics[2].Metadata, diagnostics[3].Metadata)).IsTrue();
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task UnpinnedUsesRule_Lockfile_FirstWarningSuppressed_SurvivingWarningExplainsRemediation(bool malformed)
    {
        using var repository = new LockfileRepository();
        if (malformed)
        {
            repository.WriteLockfileText("version: 'v0.0.3'\nunknown: []\n");
        }

        const string Yaml = """
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  # seiton: disable-next-line unpinned-uses
                  - uses: actions/checkout@v7.0.1
                  - uses: actions/cache@v6.1.0
            """;

        var diagnostics = repository.Lint(".github/workflows/ci.yml", Yaml);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Message).Contains("actions/cache");
        if (malformed)
        {
            await Assert.That(diagnostics[0].Help ?? "").Contains("unknown field 'unknown'");
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostics[0], out _)).IsFalse();
        }
        else
        {
            await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostics[0], out _)).IsTrue();
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_EngineSeesChangesBetweenRuns()
    {
        using var repository = new LockfileRepository();
        var engine = new LintEngine([new UnpinnedUsesRule()]);

        await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(1);

        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
        await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(0);

        // Same time as the first lockfile, so only the length tells them apart.
        repository.WriteLockfile("ci.yml", [], keepTime: true);
        await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(1);

        // Same length as the first lockfile, so only the time tells them apart.
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
        await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(0);
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.2"]);
        await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(1);

        repository.DeleteLockfile();
        await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine)[0].Message).DoesNotContain("actions.lock");
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_EngineSeesNewWorkflowFile()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfileText($"""
            version: 'v0.0.3'
            workflows:
                '.github/workflows/ci.yml':
                    - 'actions/checkout@v7.0.1'
                '.github/workflows/new.yml':
                    - 'actions/checkout@v7.0.1'
            dependencies:
                'actions/checkout@v7.0.1':
                    ref: 'v7.0.1'
                    commit: 'sha1-{LockedCommit}'
                    owner_id: 44036562
                    repo_id: 197814629

            """.Replace("\r\n", "\n"));
        var engine = new LintEngine([new UnpinnedUsesRule()]);
        var yaml = Encoding.UTF8.GetBytes(StepWorkflow("actions/checkout@v7.0.1"));
        var directory = Path.GetDirectoryName(repository.WriteFile(".github/workflows/ci.yml", ""))!;
        Directory.SetLastWriteTimeUtc(directory, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(0);

        // The path names no file, so it is the path as written, which the lockfile does not list.
        using (var beforeFile = engine.Check(yaml, repository.GetPath(".github/workflows/New.yml")))
        {
            await Assert.That(beforeFile.DiagnosticCount).IsEqualTo(1);
        }

        // A file creation soon after the listing can leave the time of the directory as it was.
        repository.WriteFile(".github/workflows/new.yml", "");
        Directory.SetLastWriteTimeUtc(directory, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        await Assert.That(repository.LintStep("new.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(0);

        // On a file system that ignores case, the other spelling opens new.yml, so the lockfile entry of new.yml applies.
        using var otherSpelling = engine.Check(yaml, repository.GetPath(".github/workflows/New.yml"));
        await Assert.That(otherSpelling.DiagnosticCount).IsEqualTo(repository.DistinguishesCase ? 1 : 0);
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_EngineSeesRenamedDirectory()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
        var engine = new LintEngine([new UnpinnedUsesRule()]);
        await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(0);

        // The workflow directory moves away with its lockfile, and a new one without a lockfile takes its place.
        Directory.Move(repository.GetPath(".github/workflows"), repository.GetPath(".github/old"));
        var withoutLockfile = repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Single();
        await Assert.That(withoutLockfile.Message).DoesNotContain("actions.lock");
        await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(withoutLockfile, out var workflow)).IsTrue();
        await Assert.That(workflow).IsEqualTo("");

        // The lockfile of the moved directory applies at its new path in another repository.
        using var moved = new LockfileRepository();
        Directory.Delete(moved.GetPath("."), recursive: true);
        Directory.Move(repository.GetPath("."), moved.GetPath("."));
        Directory.Delete(moved.GetPath(".github/workflows"), recursive: true);
        Directory.Move(moved.GetPath(".github/old"), moved.GetPath(".github/workflows"));
        await Assert.That(moved.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(0);

        // A new repository at the old path has no lockfile.
        Directory.CreateDirectory(repository.GetPath(".git"));
        await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Single().Message).DoesNotContain("actions.lock");
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_EngineKeepsRepositoriesApart()
    {
        using var locked = new LockfileRepository();
        using var unlocked = new LockfileRepository();
        locked.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
        var engine = new LintEngine([new UnpinnedUsesRule()]);

        await Assert.That(locked.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(0);
        await Assert.That(unlocked.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(1);
        await Assert.That(locked.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(0);

        // Same length and time as the other lockfile, so only the repository tells them apart.
        using var other = new LockfileRepository();
        other.WriteLockfile("ci.yml", ["actions/checkout@v7.0.2"]);
        await Assert.That(other.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(1);

        // A file without a repository path does not inherit the state of the previous file.
        await Assert.That(locked.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(0);
        using var result = engine.Check(Encoding.UTF8.GetBytes(StepWorkflow("actions/checkout@v7.0.1")), "ci.yml");
        await Assert.That(result.DiagnosticCount).IsEqualTo(1);
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_SymbolicLink_IsUnusable()
    {
        using var repository = new LockfileRepository();
        repository.WriteFile("real.lock", LockfileText(".github/workflows/ci.yml", ["actions/checkout@v7.0.1"]));
        if (!repository.TryLinkLockfile("real.lock"))
        {
            Skip.Test("Creating symbolic links requires a privilege.");
        }

        var diagnostics = repository.LintStep("ci.yml", "actions/checkout@v7.0.1");

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Help!).Contains("symbolic link");
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_PathWithDotSegments_FindsWorkflow()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);

        await Assert.That(Messages(repository.LintStep("../workflows/ci.yml", "actions/checkout@v7.0.1", normalizePath: false))).IsEmpty();
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_RepositoryWithoutGitDirectory_UsesGithubDirectory()
    {
        using var repository = new LockfileRepository(hasGitDirectory: false);
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);

        await Assert.That(Messages(repository.LintStep("ci.yml", "actions/checkout@v7.0.1"))).IsEmpty();

        // Without a .git entry the root is taken from the text of the path, so dot segments have to be resolved first.
        await Assert.That(Messages(repository.LintStep("../../x/../.github/workflows/ci.yml", "actions/checkout@v7.0.1", normalizePath: false))).IsEmpty();
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_RelativePathInput_ReportedAsToday()
    {
        // The path leads to a real lockfile from the current directory, so only its form keeps the rule from reading it.
        using var repository = new LockfileRepository(parent: AppContext.BaseDirectory);
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
        var relativePath = Path.GetRelativePath(Environment.CurrentDirectory, repository.GetPath(".github/workflows/ci.yml"));
        await Assert.That(Path.IsPathFullyQualified(relativePath)).IsFalse();

        var engine = new LintEngine([new UnpinnedUsesRule()]);
        using var result = engine.Check(Encoding.UTF8.GetBytes(StepWorkflow("actions/checkout@v7.0.1")), relativePath);

        await Assert.That(result.DiagnosticCount).IsEqualTo(1);
        await Assert.That(result.CopyDiagnostics()[0].Message).DoesNotContain("actions.lock");
    }

    private static string[] Messages(Diagnostic[] diagnostics) => [.. diagnostics.Select(static d => d.Message)];

    private static string StepWorkflow(string uses) => $"""
        on: push
        jobs:
          build:
            runs-on: ubuntu-24.04
            steps:
              - uses: {uses}
        """;

    private static string LockfileText(string workflowPath, string[] pins)
    {
        var sb = new StringBuilder();
        sb.Append("version: 'v0.0.3'\nworkflows:\n    '").Append(workflowPath).Append("':");
        sb.Append(pins.Length == 0 ? " []\n" : "\n");
        foreach (var pin in pins)
        {
            sb.Append("        - '").Append(pin).Append("'\n");
        }

        sb.Append(pins.Length == 0 ? "" : "dependencies:\n");
        foreach (var pin in pins)
        {
            var reference = pin[(pin.IndexOf('@') + 1)..];
            var isSha = reference.Length is 40 or 64;
            sb.Append("    '").Append(pin).Append("':\n");
            sb.Append("        ref: '").Append(isSha ? "v7.0.1" : reference).Append("'\n");
            sb.Append("        commit: '").Append(reference.Length == 64 ? "sha256-" + LockedCommit64 : "sha1-" + LockedCommit).Append("'\n");
            sb.Append("        owner_id: 44036562\n        repo_id: 197814629\n");
        }

        return sb.ToString();
    }

    /// <summary>A temporary repository (with a <c>.git</c> marker) on disk.</summary>
    private sealed class LockfileRepository : IDisposable
    {
        private const string LockfilePath = ".github/workflows/actions.lock";
        private readonly string _root;
        private DateTime _lockfileTime = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public LockfileRepository(bool hasGitDirectory = true, string? parent = null)
        {
            _root = Path.Combine(parent ?? Path.GetTempPath(), "seiton-lock-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(hasGitDirectory ? Path.Combine(_root, ".git") : _root);
        }

        public void WriteLockfile(string workflowFileName, string[] pins, bool keepTime = false)
            => WriteLockfileText(LockfileText(".github/workflows/" + workflowFileName, pins), keepTime);

        public void WriteLockfileText(string text, bool keepTime = false)
        {
            var path = WriteFile(LockfilePath, text);
            _lockfileTime = _lockfileTime.AddSeconds(keepTime ? 0 : 1);
            File.SetLastWriteTimeUtc(path, _lockfileTime);
        }

        public void DeleteLockfile() => File.Delete(Path.Combine(_root, LockfilePath));

        public FileStream OpenLockfileExclusively() => new(Path.Combine(_root, LockfilePath), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        public bool CanListRoot
        {
            get
            {
                try
                {
                    return Directory.GetDirectories(_root).Length > 0;
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }
            }
        }

        public IDisposable DenyListingOfRoot()
        {
            if (!OperatingSystem.IsWindows())
            {
                var mode = File.GetUnixFileMode(_root);
                File.SetUnixFileMode(_root, UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                return new Restore(() =>
                {
                    if (!OperatingSystem.IsWindows())
                    {
                        File.SetUnixFileMode(_root, mode);
                    }
                });
            }

            var directory = new DirectoryInfo(_root);
            var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
            var security = directory.GetAccessControl();
            security.AddAccessRule(rule);
            directory.SetAccessControl(security);
            return new Restore(() =>
            {
                if (OperatingSystem.IsWindows())
                {
                    security.RemoveAccessRule(rule);
                    directory.SetAccessControl(security);
                }
            });
        }

        private sealed class Restore(Action restore) : IDisposable
        {
            public void Dispose() => restore();
        }

        public bool DistinguishesCase
        {
            get
            {
                WriteFile("case.txt", "");
                return !File.Exists(Path.Combine(_root, "CASE.TXT"));
            }
        }

        public string GetPath(string relativePath) => Path.GetFullPath(Path.Combine(_root, relativePath));

        public bool TryLinkLockfile(string target)
        {
            var link = Path.Combine(_root, LockfilePath);
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            try
            {
                File.CreateSymbolicLink(link, Path.Combine(_root, target));
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        public string WriteFile(string relativePath, string text)
        {
            var path = Path.GetFullPath(Path.Combine(_root, relativePath));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        public Diagnostic[] LintStep(string workflowFileName, string uses, LintConfig? config = null, LintEngine? engine = null, bool normalizePath = true)
            => Lint(".github/workflows/" + workflowFileName, StepWorkflow(uses), config, engine, normalizePath);

        public Diagnostic[] Lint(string relativePath, string yaml, LintConfig? config = null, LintEngine? engine = null, bool normalizePath = true)
        {
            var path = WriteFile(relativePath, yaml);
            path = normalizePath ? path : Path.Combine(_root, relativePath);
            engine ??= new LintEngine([new UnpinnedUsesRule()]);
            using var result = engine.Check(Encoding.UTF8.GetBytes(yaml), path, config);
            return [.. result.CopyDiagnostics().Where(static d => d.RuleId == "unpinned-uses")];
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // best effort
            }
        }
    }
}
