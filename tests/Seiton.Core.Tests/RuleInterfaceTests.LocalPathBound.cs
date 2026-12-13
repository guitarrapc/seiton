using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Rules;

namespace Seiton.Core.Tests;

// A './' or '../' path that leaves the root that './' starts from must not reach the disk.
// On Windows a path such as './//host/share' becomes a UNC path, and a disk check on it sends the user's NTLM credentials to that host.
public sealed partial class RuleInterfaceTests
{
    private const string OutsideActionYaml = """
        name: Outside
        description: Outside action
        inputs:
          target:
            required: true
        runs:
          using: composite
          steps:
            - run: echo ok
              shell: bash
        """;

    private const string OutsideWorkflowYaml = """
        on:
          workflow_call:
            inputs:
              target:
                type: string
                required: true
        jobs:
          a:
            runs-on: ubuntu-24.04
            steps:
              - run: echo ok
        """;

    private static (string TestRoot, string CallerPath) CreateOutsideFixture(string callerYaml)
    {
        var testRoot = Path.Combine(Path.GetTempPath(), "seiton-local-bound-" + Guid.NewGuid().ToString("N"));
        var repositoryRoot = Path.Combine(testRoot, "repository");
        var outside = Path.Combine(testRoot, "outside");
        Directory.CreateDirectory(Path.Combine(repositoryRoot, ".git"));
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "action.yml"), OutsideActionYaml, Encoding.UTF8);
        File.WriteAllText(Path.Combine(outside, "w.yml"), OutsideWorkflowYaml, Encoding.UTF8);
        File.WriteAllText(Path.Combine(outside, "index.js"), "", Encoding.UTF8);
        var workflowDirectory = Path.Combine(repositoryRoot, ".github", "workflows");
        Directory.CreateDirectory(workflowDirectory);
        var callerPath = Path.Combine(workflowDirectory, "caller.yml");
        File.WriteAllText(callerPath, callerYaml, Encoding.UTF8);
        return (testRoot, callerPath);
    }

    [Test]
    [Arguments("./../outside")]
    [Arguments("../../../outside")]
    public async Task LocalActionInputsRule_PathOutsideRepository_DoesNotReadIt(string uses)
    {
        var (testRoot, callerPath) = CreateOutsideFixture($"""
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: {uses}
            """);
        try
        {
            using var result = new LintEngine([new LocalActionInputsRule()])
                .Check(File.ReadAllBytes(callerPath), callerPath);

            await Assert.That(result.Diagnostics.Any(x => x.RuleId == "local-action-inputs")).IsFalse();
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    [Test]
    [Arguments("./../outside")]
    [Arguments("../../../outside")]
    public async Task UnpinnedUsesRule_PathOutsideRepository_ReportsIt(string uses)
    {
        var (testRoot, callerPath) = CreateOutsideFixture($"""
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: {uses}
            """);
        try
        {
            using var result = new LintEngine([new UnpinnedUsesRule()])
                .Check(File.ReadAllBytes(callerPath), callerPath);

            await Assert.That(result.Diagnostics.Any(x =>
                x.RuleId == "unpinned-uses"
                && x.Message.Contains($"local action path '{uses}' is outside the repository", StringComparison.Ordinal))).IsTrue();
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_PathInsideRepositoryWithParentSegment_NoDiagnostics()
    {
        var (testRoot, callerPath) = CreateOutsideFixture("""
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: ../actions/inside
            """);
        try
        {
            var actionDirectory = Path.Combine(testRoot, "repository", ".github", "actions", "inside");
            Directory.CreateDirectory(actionDirectory);
            File.WriteAllText(Path.Combine(actionDirectory, "action.yml"), OutsideActionYaml, Encoding.UTF8);

            using var result = new LintEngine([new UnpinnedUsesRule()])
                .Check(File.ReadAllBytes(callerPath), callerPath);

            await Assert.That(result.Diagnostics.Any(x => x.RuleId == "unpinned-uses")).IsFalse();
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    [Test]
    public async Task ReusableWorkflowRule_PathOutsideRepository_DoesNotReadItAndReportsFormat()
    {
        var (testRoot, callerPath) = CreateOutsideFixture("""
            on: push
            jobs:
              call:
                uses: ./../outside/w.yml
            """);
        try
        {
            using var result = new LintEngine([new ReusableWorkflowRule()])
                .Check(File.ReadAllBytes(callerPath), callerPath);

            var messages = result.Diagnostics.Where(x => x.RuleId == "reusable-workflow").Select(x => x.Message).ToArray();
            await Assert.That(messages.Any(x => x.Contains("target", StringComparison.Ordinal))).IsFalse();
            await Assert.That(messages.Any(x => x.Contains("is not following the format", StringComparison.Ordinal))).IsTrue();
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task LocalActionInputsRule_JavaScriptEntryPointOutsideRepository_ReportsIt(bool absolute)
    {
        var (testRoot, callerPath) = CreateOutsideFixture("""
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: ./.github/actions/js
            """);
        try
        {
            var main = absolute
                ? ActionRefHelpers.NormalizePath(Path.Combine(testRoot, "outside", "index.js"))
                : "../../../../outside/index.js";
            var actionDirectory = Path.Combine(testRoot, "repository", ".github", "actions", "js");
            Directory.CreateDirectory(actionDirectory);
            File.WriteAllText(Path.Combine(actionDirectory, "action.yml"), $"""
                name: JS
                description: JS action
                runs:
                  using: node24
                  main: '{main}'
                """, Encoding.UTF8);

            using var result = new LintEngine([new LocalActionInputsRule()])
                .Check(File.ReadAllBytes(callerPath), callerPath);

            await Assert.That(result.Diagnostics.Any(x =>
                x.RuleId == "local-action-inputs"
                && x.Message.Contains($"file \"{main}\" is outside the repository", StringComparison.Ordinal))).IsTrue();
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    // A symbolic link in the checkout can lead out of the repository, so lexical containment does not prove that a './' path stays inside.
    private static bool TryCreateLink(string linkPath, string targetPath, bool directory)
    {
        try
        {
            if (directory)
            {
                Directory.CreateSymbolicLink(linkPath, targetPath);
            }
            else
            {
                File.CreateSymbolicLink(linkPath, targetPath);
            }

            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private const string LinkedActionCaller = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-24.04
            steps:
              - uses: ./.github/actions/linked
        """;

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task LocalActionInputsRule_LinkOutsideRepository_DoesNotReadIt(bool directoryLink)
    {
        var (testRoot, callerPath) = CreateOutsideFixture(LinkedActionCaller);
        try
        {
            var actionsDirectory = Path.Combine(testRoot, "repository", ".github", "actions");
            Directory.CreateDirectory(actionsDirectory);
            var created = directoryLink
                ? TryCreateLink(Path.Combine(actionsDirectory, "linked"), Path.Combine(testRoot, "outside"), directory: true)
                : Directory.CreateDirectory(Path.Combine(actionsDirectory, "linked")) is not null
                    && TryCreateLink(Path.Combine(actionsDirectory, "linked", "action.yml"), Path.Combine(testRoot, "outside", "action.yml"), directory: false);
            if (!created)
            {
                Skip.Test("Creating symbolic links is not permitted in this environment.");
            }

            using var result = new LintEngine([new LocalActionInputsRule()])
                .Check(File.ReadAllBytes(callerPath), callerPath);

            await Assert.That(result.Diagnostics.Any(x => x.RuleId == "local-action-inputs")).IsFalse();
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    [Test]
    public async Task UnpinnedUsesRule_LinkOutsideRepository_ReportsIt()
    {
        var (testRoot, callerPath) = CreateOutsideFixture(LinkedActionCaller);
        try
        {
            var actionsDirectory = Path.Combine(testRoot, "repository", ".github", "actions");
            Directory.CreateDirectory(actionsDirectory);
            if (!TryCreateLink(Path.Combine(actionsDirectory, "linked"), Path.Combine(testRoot, "outside"), directory: true))
            {
                Skip.Test("Creating symbolic links is not permitted in this environment.");
            }

            using var result = new LintEngine([new UnpinnedUsesRule()])
                .Check(File.ReadAllBytes(callerPath), callerPath);

            await Assert.That(result.Diagnostics.Any(x =>
                x.RuleId == "unpinned-uses"
                && x.Message.Contains("local action path './.github/actions/linked' is a link to a path outside the repository", StringComparison.Ordinal))).IsTrue();
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    // A link that stays in the repository is a normal layout, such as a shared action linked into .github/actions.
    [Test]
    public async Task LocalActionRules_LinkInsideRepository_ReadsIt()
    {
        var (testRoot, callerPath) = CreateOutsideFixture(LinkedActionCaller);
        try
        {
            var shared = Path.Combine(testRoot, "repository", "shared");
            Directory.CreateDirectory(shared);
            File.WriteAllText(Path.Combine(shared, "action.yml"), OutsideActionYaml, Encoding.UTF8);
            var actionsDirectory = Path.Combine(testRoot, "repository", ".github", "actions");
            Directory.CreateDirectory(actionsDirectory);
            if (!TryCreateLink(Path.Combine(actionsDirectory, "linked"), Path.Combine("..", "..", "shared"), directory: true))
            {
                Skip.Test("Creating symbolic links is not permitted in this environment.");
            }

            using var result = new LintEngine([new LocalActionInputsRule(), new UnpinnedUsesRule()])
                .Check(File.ReadAllBytes(callerPath), callerPath);

            await Assert.That(result.Diagnostics.Any(x => x.RuleId == "unpinned-uses")).IsFalse();
            await Assert.That(result.Diagnostics.Any(x =>
                x.RuleId == "local-action-inputs"
                && x.Message.Contains("required input 'target' is not set", StringComparison.Ordinal))).IsTrue();
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    [Test]
    public async Task ReusableWorkflowRule_LinkOutsideRepository_DoesNotReadIt()
    {
        var (testRoot, callerPath) = CreateOutsideFixture("""
            on: push
            jobs:
              call:
                uses: ./.github/workflows/linked.yml
            """);
        try
        {
            var linkPath = Path.Combine(testRoot, "repository", ".github", "workflows", "linked.yml");
            if (!TryCreateLink(linkPath, Path.Combine(testRoot, "outside", "w.yml"), directory: false))
            {
                Skip.Test("Creating symbolic links is not permitted in this environment.");
            }

            using var result = new LintEngine([new ReusableWorkflowRule()])
                .Check(File.ReadAllBytes(callerPath), callerPath);

            var messages = result.Diagnostics.Where(x => x.RuleId == "reusable-workflow").Select(x => x.Message).ToArray();
            await Assert.That(messages.Any(x => x.Contains("'target'", StringComparison.Ordinal))).IsFalse();
            await Assert.That(messages.Any(x => x.Contains("is a link to a file outside the repository", StringComparison.Ordinal))).IsTrue();
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    [Test]
    public async Task LocalActionInputsRule_JavaScriptEntryPointLinkOutsideRepository_ReportsIt()
    {
        var (testRoot, callerPath) = CreateOutsideFixture(LinkedActionCaller);
        try
        {
            var actionDirectory = Path.Combine(testRoot, "repository", ".github", "actions", "linked");
            Directory.CreateDirectory(actionDirectory);
            File.WriteAllText(Path.Combine(actionDirectory, "action.yml"), """
                name: JS
                description: JS action
                runs:
                  using: node24
                  main: index.js
                """, Encoding.UTF8);
            if (!TryCreateLink(Path.Combine(actionDirectory, "index.js"), Path.Combine(testRoot, "outside", "index.js"), directory: false))
            {
                Skip.Test("Creating symbolic links is not permitted in this environment.");
            }

            using var result = new LintEngine([new LocalActionInputsRule()])
                .Check(File.ReadAllBytes(callerPath), callerPath);

            await Assert.That(result.Diagnostics.Any(x =>
                x.RuleId == "local-action-inputs"
                && x.Message.Contains("file \"index.js\" is outside the repository", StringComparison.Ordinal))).IsTrue();
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    // Every rule that reads a './' path must check its links before any other disk access. On Windows, opening a link to a UNC path
    // sends the user's NTLM credentials to that host. 192.0.2.1 is a documentation address, so a connection to it can only time out.
    [Test]
    public async Task LocalPathRules_LinkToUncHost_DoNotOpenTarget()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip.Test("UNC paths exist on Windows only.");
        }

        var (testRoot, callerPath) = CreateOutsideFixture("""
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - id: evil
                    uses: ./.github/actions/linked
                  - run: echo ${{ steps.evil.outputs.x }}
              call:
                uses: ./.github/workflows/linked.yml
            """);
        try
        {
            var actionsDirectory = Path.Combine(testRoot, "repository", ".github", "actions");
            Directory.CreateDirectory(actionsDirectory);
            if (!TryCreateLink(Path.Combine(actionsDirectory, "linked"), @"\\192.0.2.1\share\a", directory: true)
                || !TryCreateLink(Path.Combine(testRoot, "repository", ".github", "workflows", "linked.yml"), @"\\192.0.2.1\share\w.yml", directory: false))
            {
                Skip.Test("Creating symbolic links is not permitted in this environment.");
            }

            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            using var result = new LintEngine([new LocalActionInputsRule(), new UnpinnedUsesRule(), new ReusableWorkflowRule(), new ExprUndefinedVarRule()])
                .Check(File.ReadAllBytes(callerPath), callerPath);
            stopwatch.Stop();

            await Assert.That(stopwatch.Elapsed).IsLessThan(TimeSpan.FromSeconds(3));
            await Assert.That(result.Diagnostics.Any(x =>
                x.RuleId == "unpinned-uses"
                && x.Message.Contains("is a link to a path outside the repository", StringComparison.Ordinal))).IsTrue();
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }

    [Test]
    public async Task LocalActionInputsRule_JavaScriptEntryPointInsideRepository_NoDiagnostics()
    {
        var (testRoot, callerPath) = CreateOutsideFixture("""
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                steps:
                  - uses: ./.github/actions/js
            """);
        try
        {
            var actionDirectory = Path.Combine(testRoot, "repository", ".github", "actions", "js");
            Directory.CreateDirectory(Path.Combine(testRoot, "repository", "dist"));
            Directory.CreateDirectory(actionDirectory);
            File.WriteAllText(Path.Combine(testRoot, "repository", "dist", "index.js"), "", Encoding.UTF8);
            File.WriteAllText(Path.Combine(actionDirectory, "action.yml"), """
                name: JS
                description: JS action
                runs:
                  using: node24
                  main: ../../../dist/index.js
                """, Encoding.UTF8);

            using var result = new LintEngine([new LocalActionInputsRule()])
                .Check(File.ReadAllBytes(callerPath), callerPath);

            await Assert.That(result.Diagnostics.Any(x => x.RuleId == "local-action-inputs")).IsFalse();
        }
        finally
        {
            TryDeleteDirectory(testRoot);
        }
    }
}
