using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Lockfile;
using Seiton.Core.Linting.PinRemediation;
using Seiton.Core.Linting.Rules;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

public sealed partial class RuleInterfaceTests
{
    private const string GivenWorkflowPath = ".github/workflows/test.yml";

    [Test]
    public async Task UnpinnedUsesRule_GivenLockfile_CoveredStep_NotReported()
    {
        var cases = new (string Name, string Uses, string[] Pins)[]
        {
            ("tag", "actions/checkout@v7.0.1", ["actions/checkout@v7.0.1"]),
            ("sub-action path", "github/codeql-action/init@v4.39.4", ["github/codeql-action@v4.39.4"]),
            ("other pins beside it", "actions/checkout@v7.0.1", ["actions/cache@v6.1.0", "actions/checkout@v7.0.1"]),
        };

        foreach (var (name, uses, pins) in cases)
        {
            var diagnostics = LintGiven(GivenWorkflowPath, StepWorkflow(uses), LockfileText(GivenWorkflowPath, pins));

            await Assert.That(Messages(diagnostics)).IsEmpty().Because(name);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_GivenLockfile_UncoveredStepInOnboardedWorkflow_ReportedWithoutPinFix()
    {
        var diagnostic = LintGiven(GivenWorkflowPath, StepWorkflow("actions/checkout@v7.0.1"), LockfileText(GivenWorkflowPath, ["actions/checkout@v7.0.0"])).Single();

        await Assert.That(diagnostic.Message).Contains(NotLocked);
        await Assert.That(diagnostic.Help!).Contains($"run 'gh actions-lock {GivenWorkflowPath}' to lock it");
        await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostic, out _)).IsFalse();
    }

    [Test]
    public async Task UnpinnedUsesRule_GivenLockfile_WorkflowNotListed_HelpNamesTheWorkflow()
    {
        var diagnostic = LintGiven(GivenWorkflowPath, StepWorkflow("actions/checkout@v7.0.1"), LockfileText(".github/workflows/other.yml", ["actions/checkout@v7.0.1"])).Single();

        await Assert.That(diagnostic.Message).Contains(NotPinned);
        await Assert.That(diagnostic.Message).DoesNotContain("actions.lock");
        await Assert.That(diagnostic.Help!).Contains($"run 'gh actions-lock {GivenWorkflowPath}' to add this workflow to .github/workflows/actions.lock");
        await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostic, out _)).IsTrue();
        await Assert.That(PinDiagnosticMetadata.TryGetLockfileWorkflow(diagnostic, out var workflow)).IsTrue();
        await Assert.That(workflow).IsEqualTo(GivenWorkflowPath);
    }

    [Test]
    public async Task UnpinnedUsesRule_GivenLockfile_Unusable_ReportedWithReasonAndWithoutPinFix()
    {
        const string Verify = "run 'gh actions-lock --verify' to check it";
        var cases = new (string Name, string Text, string Reason, string Advice)[]
        {
            ("malformed", "version: 'v0.0.3\n", "invalid YAML", Verify),
            ("newer version", LockfileText(GivenWorkflowPath, ["actions/checkout@v7.0.1"]).Replace("v0.0.3", "v0.0.4"), "version 'v0.0.4' is not supported", "Update Seiton to read it"),
            ("older version", LockfileText(GivenWorkflowPath, ["actions/checkout@v7.0.1"]).Replace("v0.0.3", "v0.0.1"), "version 'v0.0.1' is not supported", $"run 'gh actions-lock {GivenWorkflowPath}' to upgrade it"),
            ("empty", "", "must be a mapping", Verify),
        };

        foreach (var (name, text, reason, advice) in cases)
        {
            var diagnostic = LintGiven(GivenWorkflowPath, StepWorkflow("actions/checkout@v7.0.1"), text).Single();

            await Assert.That(diagnostic.Message).Contains(".github/workflows/actions.lock cannot be used").Because(name);
            await Assert.That(diagnostic.Help!).Contains(reason).Because(name);
            await Assert.That(diagnostic.Help!).EndsWith(advice).Because(name);
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostic, out _)).IsFalse().Because(name);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_GivenLockfile_ActionMetadata_UsesAllPins()
    {
        var recorded = LintGiven("action.yml", LockedComposite, LockfileText(GivenWorkflowPath, ["actions/checkout@v7.0.1"])).Single();
        var notRecorded = LintGiven("action.yml", LockedComposite, LockfileText(GivenWorkflowPath, ["actions/checkout@v7.0.0"])).Single();
        var unusable = LintGiven("action.yml", LockedComposite, "version: 'v0.0.3\n").Single();

        await Assert.That(recorded.Help!).Contains("records this ref");
        await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(recorded, out _)).IsFalse();
        await Assert.That(notRecorded.Message).DoesNotContain("actions.lock");
        await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(notRecorded, out _)).IsTrue();
        await Assert.That(unusable.Message).Contains(".github/workflows/actions.lock cannot be used");
        await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(unusable, out _)).IsFalse();
    }

    [Test]
    public async Task UnpinnedUsesRule_GivenLockfile_DoesNotApply_ReportedAsToday()
    {
        var ghes = new LintConfig { Network = new NetworkConfig { GitHub = new GitHubNetworkConfig { GhesApiUrl = "https://ghes.example.com/api/v3" } } };
        var cases = new (string Name, string Path, LintConfig? Config)[]
        {
            ("below the workflow directory", ".github/workflows/sub/test.yml", null),
            ("workflow directory in another case", ".GitHub/workflows/test.yml", null),
            ("outside the workflow directory", "test.yml", null),
            ("leading ./", "./.github/workflows/test.yml", null),
            ("GitHub Enterprise Server", GivenWorkflowPath, ghes),
        };

        foreach (var (name, path, config) in cases)
        {
            var lockfile = LockfileText(path, ["actions/checkout@v7.0.1"]);

            var diagnostic = LintGiven(path, StepWorkflow("actions/checkout@v7.0.1"), lockfile, config).Single();

            await Assert.That(diagnostic.Message).Contains(NotPinned).Because(name);
            await Assert.That(diagnostic.Message).DoesNotContain("actions.lock").Because(name);
            await Assert.That(diagnostic.Help ?? "").DoesNotContain("gh actions-lock").Because(name);
            await Assert.That(PinDiagnosticMetadata.TryGetUsesRef(diagnostic, out _)).IsTrue().Because(name);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_GivenLockfile_BackslashPath_IsTheWorkflow()
    {
        var diagnostics = LintGiven(GivenWorkflowPath.Replace('/', '\\'), StepWorkflow("actions/checkout@v7.0.1"), LockfileText(GivenWorkflowPath, ["actions/checkout@v7.0.1"]));

        await Assert.That(Messages(diagnostics)).IsEmpty();
    }

    [Test]
    public async Task UnpinnedUsesRule_GivenLockfile_DoesNotReadTheRepositoryLockfile()
    {
        // The lockfile on disk covers the step. The given lockfile is the only one, and an absolute path is not in it.
        using var repository = new LockfileRepository();
        repository.WriteLockfile("ci.yml", ["actions/checkout@v7.0.1"]);
        var config = new LintConfig { WorkflowLockfile = ParseLockfile(LockfileText(".github/workflows/ci.yml", ["actions/checkout@v7.0.0"])) };

        var diagnostic = repository.LintStep("ci.yml", "actions/checkout@v7.0.1", config).Single();

        await Assert.That(diagnostic.Message).DoesNotContain("actions.lock");
        await Assert.That(diagnostic.Help ?? "").DoesNotContain("gh actions-lock");
    }

    [Test]
    public async Task UnpinnedUsesRule_GivenLockfile_ChangesBetweenRunsOfOneEngine()
    {
        var engine = new LintEngine([new UnpinnedUsesRule()]);
        var yaml = StepWorkflow("actions/checkout@v7.0.1");

        await Assert.That(LintGiven(GivenWorkflowPath, yaml, LockfileText(GivenWorkflowPath, ["actions/checkout@v7.0.1"]), engine: engine)).IsEmpty();
        await Assert.That(LintGiven(GivenWorkflowPath, yaml, null, engine: engine).Single().Message).DoesNotContain("actions.lock");
        await Assert.That(LintGiven(GivenWorkflowPath, yaml, LockfileText(GivenWorkflowPath, ["actions/checkout@v7.0.0"]), engine: engine).Single().Message).Contains(NotLocked);
    }

    private static ActionsLockfileParseResult ParseLockfile(string text) => ActionsLockfileParser.Parse(Encoding.UTF8.GetBytes(text));

    private static Diagnostic[] LintGiven(string path, string yaml, string? lockfile, LintConfig? config = null, LintEngine? engine = null)
    {
        config ??= new LintConfig();
        config.WorkflowLockfile = lockfile is null ? null : ParseLockfile(lockfile);
        engine ??= new LintEngine([new UnpinnedUsesRule()]);
        using var result = engine.Check(Encoding.UTF8.GetBytes(yaml), path, config);
        return [.. result.CopyDiagnostics().Where(static d => d.RuleId == "unpinned-uses")];
    }
}
