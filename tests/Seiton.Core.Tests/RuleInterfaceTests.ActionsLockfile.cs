using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.PinRemediation;
using Seiton.Core.Linting.Rules;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{
    private const string LockedCommit = "3d3c42e5aac5ba805825da76410c181273ba90b1";
    private const string NotPinned = "is not pinned to a full-length commit SHA";
    private const string NotLocked = "has no entry for this workflow in .github/workflows/actions.lock";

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
            ("full sha", $"actions/checkout@{LockedCommit}", [$"actions/checkout@{LockedCommit}"]),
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
            ("ref with at sign", "actions/checkout@a@b", ["actions/checkout@a@b"]),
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
            await Assert.That(diagnostics[0].Help!).Contains("gh actions-lock").Because(name);
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostics[0], out _)).IsFalse().Because(name);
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
        var cases = new (string Name, string Text, string Reason)[]
        {
            ("malformed", "version: 'v0.0.3\n", "invalid YAML"),
            ("newer version", LockfileText(".github/workflows/ci.yml", ["actions/checkout@v7.0.1"]).Replace("v0.0.3", "v0.0.4"), "version 'v0.0.4' is not supported"),
            ("unknown field", LockfileText(".github/workflows/ci.yml", ["actions/checkout@v7.0.1"]) + "extra: 1\n", "unknown field 'extra'"),
            ("empty", "", "must be a mapping"),
            ("oversized", new string('#', (1 << 20) + 1), "exceeds"),
        };

        foreach (var (name, text, reason) in cases)
        {
            using var repository = new LockfileRepository();
            repository.WriteLockfileText(text);

            var diagnostics = repository.LintStep("ci.yml", "actions/checkout@v7.0.1");

            await Assert.That(diagnostics.Length).IsEqualTo(1).Because(name);
            await Assert.That(diagnostics[0].Message).Contains(NotPinned).Because(name);
            await Assert.That(diagnostics[0].Message).DoesNotContain("fixable").Because(name);
            await Assert.That(diagnostics[0].Help!).Contains(".github/workflows/actions.lock").Because(name);
            await Assert.That(diagnostics[0].Help!).Contains(reason).Because(name);
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostics[0], out _)).IsFalse().Because(name);
        }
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
    public async Task UnpinnedUsesRule_Lockfile_CompositeAction_IsNotCovered()
    {
        foreach (var path in new[] { "action.yml", ".github/actions/setup/action.yml", ".github/workflows/action.yml" })
        {
            using var repository = new LockfileRepository();
            repository.WriteLockfileText(LockfileText(path, ["actions/checkout@v7.0.1"]));

            var diagnostics = repository.Lint(path, """
                name: setup
                description: setup
                runs:
                  using: composite
                  steps:
                    - uses: actions/checkout@v7.0.1
                """);

            await Assert.That(diagnostics.Length).IsEqualTo(1).Because(path);
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostics[0], out _)).IsTrue().Because(path);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_WorkflowInNestedDirectory_IsNotCovered()
    {
        using var repository = new LockfileRepository();
        repository.WriteLockfileText(LockfileText("sub/.github/workflows/ci.yml", ["actions/checkout@v7.0.1"]));

        var diagnostics = repository.Lint("sub/.github/workflows/ci.yml", StepWorkflow("actions/checkout@v7.0.1"));

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Message).DoesNotContain("actions.lock");
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_HelpIsEmittedOncePerWorkflow()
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
                  - uses: actions/cache@v6.1.0
            """);

        await Assert.That(diagnostics.Length).IsEqualTo(2);
        await Assert.That(diagnostics.Count(static d => d.Help is not null)).IsEqualTo(1);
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
            ("no lockfile", static _ => { }, "ci.yml", "'gh actions-lock'", "", true),
            ("workflow is not listed", static r => r.WriteLockfile("other.yml", []), "ci.yml", "'gh actions-lock .github/workflows/ci.yml'", ".github/workflows/ci.yml", true),
            ("step is not covered", static r => r.WriteLockfile("ci.yml", []), "ci.yml", "'gh actions-lock .github/workflows/ci.yml'", ".github/workflows/ci.yml", false),
            ("file name that a shell would interpret", static r => r.WriteLockfile("other.yml", []), "$(id) x.yml", "'gh actions-lock <workflow-path>'", "<workflow-path>", true),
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
    public async Task UnpinnedUsesRule_Lockfile_DoesNotSuggestLockingWhenLockfileCannotApply()
    {
        var ghes = new LintConfig { Network = new NetworkConfig { GitHub = new GitHubNetworkConfig { GhesApiUrl = "https://ghes.example.com/api/v3" } } };
        const string Call = """
            on: push
            jobs:
              call:
                uses: octo-org/workflows/.github/workflows/release.yml@v1
            """;
        const string Composite = """
            name: setup
            description: setup
            runs:
              using: composite
              steps:
                - uses: actions/checkout@v7.0.1
            """;
        var cases = new (string Name, string Path, string Yaml, LintConfig? Config)[]
        {
            ("GitHub Enterprise Server", ".github/workflows/ci.yml", StepWorkflow("actions/checkout@v7.0.1"), ghes),
            ("reusable workflow call", ".github/workflows/ci.yml", Call, null),
            ("composite action", ".github/actions/setup/action.yml", Composite, null),
            ("workflow in a nested directory", "sub/.github/workflows/ci.yml", StepWorkflow("actions/checkout@v7.0.1"), null),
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

        repository.WriteLockfile("ci.yml", []);
        await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine).Length).IsEqualTo(1);

        repository.DeleteLockfile();
        await Assert.That(repository.LintStep("ci.yml", "actions/checkout@v7.0.1", engine: engine)[0].Message).DoesNotContain("actions.lock");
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
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_SymbolicLink_IsUnusable()
    {
        using var repository = new LockfileRepository();
        repository.WriteFile("real.lock", LockfileText(".github/workflows/ci.yml", ["actions/checkout@v7.0.1"]));
        if (!repository.TryLinkLockfile("real.lock"))
        {
            return; // creating symbolic links needs a privilege on Windows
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

        // The root is taken from the text of the path here, so dot segments must not select another workflow.
        var diagnostics = repository.LintStep("../../x/../.github/workflows/ci.yml", "actions/checkout@v7.0.0", normalizePath: false);
        await Assert.That(diagnostics.Length).IsEqualTo(1);
    }

    [Test]
    public async Task UnpinnedUsesRule_Lockfile_RelativePathInput_ReportedAsToday()
    {
        // stdin and Playground pass a path that is not on disk, so there is no lockfile to read.
        var engine = new LintEngine([new UnpinnedUsesRule()]);
        using var result = engine.Check(Encoding.UTF8.GetBytes(StepWorkflow("actions/checkout@v7.0.1")), ".github/workflows/ci.yml");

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
            sb.Append("    '").Append(pin).Append("':\n");
            sb.Append("        ref: '").Append(reference == LockedCommit ? "v7.0.1" : reference).Append("'\n");
            sb.Append("        commit: 'sha1-").Append(LockedCommit).Append("'\n");
            sb.Append("        owner_id: 44036562\n        repo_id: 197814629\n");
        }

        return sb.ToString();
    }

    /// <summary>A temporary repository (with a <c>.git</c> marker) on disk.</summary>
    private sealed class LockfileRepository : IDisposable
    {
        private const string LockfilePath = ".github/workflows/actions.lock";
        private readonly string _root = Path.Combine(Path.GetTempPath(), "seiton-lock-" + Guid.NewGuid().ToString("N"));
        private DateTime _lockfileTime = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public LockfileRepository(bool hasGitDirectory = true)
        {
            Directory.CreateDirectory(hasGitDirectory ? Path.Combine(_root, ".git") : _root);
        }

        public void WriteLockfile(string workflowFileName, string[] pins)
            => WriteLockfileText(LockfileText(".github/workflows/" + workflowFileName, pins));

        public void WriteLockfileText(string text)
        {
            var path = WriteFile(LockfilePath, text);
            _lockfileTime = _lockfileTime.AddSeconds(1);
            File.SetLastWriteTimeUtc(path, _lockfileTime);
        }

        public void DeleteLockfile() => File.Delete(Path.Combine(_root, LockfilePath));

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
