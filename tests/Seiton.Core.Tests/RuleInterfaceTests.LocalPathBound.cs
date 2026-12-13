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
