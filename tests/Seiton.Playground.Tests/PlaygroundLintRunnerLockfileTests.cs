using System.Text;
using System.Text.Json;
using Seiton.Core.Linting.PinRemediation;

namespace Seiton.Playground.Tests;

/// <summary>Tests for <see cref="PlaygroundLintRunner.SetLockfile"/>.</summary>
[NotInParallel(PlaygroundTestParallelism.AssemblyLockKey)]
public sealed class PlaygroundLintRunnerLockfileTests : IDisposable
{
    private const string WorkflowPath = ".github/workflows/test.yml";
    private const string LockedCommit = "3d3c42e5aac5ba805825da76410c181273ba90b1";
    private const string CannotBeUsed = ".github/workflows/actions.lock cannot be used";

    private const string Yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - uses: actions/checkout@v4
              - uses: actions/cache@v4
        """;

    public void Dispose()
    {
        PlaygroundLintRunner.ResetSharedStateForTests();
    }

    [Test]
    public async Task SetLockfile_CoveringLockfile_DropsUnpinnedUsesForCoveredStepOnly()
    {
        var result = PlaygroundLintRunner.SetLockfile(LockfileText(WorkflowPath, "actions/checkout@v4"));

        await Assert.That(ArrayLength(result)).IsEqualTo(0);
        await Assert.That(UnpinnedUsesMessages(Lint(Yaml))).IsEquivalentTo(["'actions/cache@v4' is not pinned to a full-length commit SHA and is not covered for this workflow by .github/workflows/actions.lock. see https://github.com/actions/cache/tree/v4"]);

        PlaygroundLintRunner.SetLockfile(null);

        await Assert.That(UnpinnedUsesMessages(Lint(Yaml)).Length).IsEqualTo(2);
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("  \n\t\n")]
    public async Task SetLockfile_NoContent_LintsAsWithoutLockfile(string? text)
    {
        PlaygroundLintRunner.SetLockfile(LockfileText(WorkflowPath, "actions/checkout@v4", "actions/cache@v4"));

        var result = PlaygroundLintRunner.SetLockfile(text);

        await Assert.That(ArrayLength(result)).IsEqualTo(0);
        var messages = UnpinnedUsesMessages(Lint(Yaml));
        await Assert.That(messages.Length).IsEqualTo(2);
        await Assert.That(messages.Any(static m => m.Contains("actions.lock"))).IsFalse();
    }

    [Test]
    public async Task SetLockfile_WorkflowNotListed_ReportsAsBefore()
    {
        PlaygroundLintRunner.SetLockfile(LockfileText(".github/workflows/other.yml", "actions/checkout@v4"));

        var messages = UnpinnedUsesMessages(Lint(Yaml));

        await Assert.That(messages.Length).IsEqualTo(2);
        await Assert.That(messages.Any(static m => m.Contains("actions.lock"))).IsFalse();
    }

    [Test]
    public async Task SetLockfile_Unusable_ReturnsReasonAndLintSaysSo()
    {
        var cases = new (string Name, string Text, string Reason)[]
        {
            ("malformed", "version: 'v0.0.3\n", "invalid YAML"),
            ("newer version", LockfileText(WorkflowPath, "actions/checkout@v4").Replace("v0.0.3", "v0.0.4"), "version 'v0.0.4' is not supported"),
            ("unknown field", LockfileText(WorkflowPath, "actions/checkout@v4") + "extra: 1\n", "unknown field 'extra'"),
        };

        foreach (var (name, text, reason) in cases)
        {
            var result = PlaygroundLintRunner.SetLockfile(text);

            using var doc = JsonDocument.Parse(result);
            await Assert.That(doc.RootElement.GetArrayLength()).IsEqualTo(1).Because(name);
            var message = doc.RootElement[0].GetProperty("message").GetString()!;
            await Assert.That(message).StartsWith(CannotBeUsed + ": ").Because(name);
            await Assert.That(message).Contains(reason).Because(name);
            await Assert.That(UnpinnedUsesMessages(Lint(Yaml)).All(static m => m.Contains(CannotBeUsed))).IsTrue().Because(name);
        }
    }

    [Test]
    public async Task SetLockfile_SameContent_ReturnsCachedResult()
    {
        const string Unusable = "version: 'v0.0.3\n";

        var first = PlaygroundLintRunner.SetLockfile(Unusable);
        var second = PlaygroundLintRunner.SetLockfile(Unusable);

        await Assert.That(ReferenceEquals(first, second)).IsTrue();
    }

    [Test]
    public async Task SetLockfile_ChangedContent_DropsTheLintOutputCache()
    {
        PlaygroundLintRunner.SetLockfile(LockfileText(WorkflowPath, "actions/checkout@v4", "actions/cache@v4"));
        await Assert.That(UnpinnedUsesMessages(Lint(Yaml))).IsEmpty();

        PlaygroundLintRunner.SetLockfile(LockfileText(WorkflowPath, "actions/checkout@v4"));

        await Assert.That(UnpinnedUsesMessages(Lint(Yaml)).Length).IsEqualTo(1);
    }

    [Test]
    public async Task SetLockfileAndSetConfig_InEitherOrder_KeepEachOther()
    {
        const string Config = """
            rules:
              runner-no-latest:
                enabled: false
            """;

        PlaygroundLintRunner.SetLockfile(LockfileText(WorkflowPath, "actions/checkout@v4", "actions/cache@v4"));
        PlaygroundLintRunner.SetConfig(Config);
        await AssertConfigAndLockfileApply();

        PlaygroundLintRunner.ResetSharedStateForTests();
        PlaygroundLintRunner.SetConfig(Config);
        PlaygroundLintRunner.SetLockfile(LockfileText(WorkflowPath, "actions/checkout@v4", "actions/cache@v4"));
        await AssertConfigAndLockfileApply();

        // An invalid config keeps the previous one, and the lockfile with it.
        PlaygroundLintRunner.SetConfig("rules:\n  nonexistent-rule-xyz: deny\n");
        await AssertConfigAndLockfileApply();

        static async Task AssertConfigAndLockfileApply()
        {
            var json = Lint(Yaml);
            await Assert.That(UnpinnedUsesMessages(json)).IsEmpty();
            await Assert.That(RuleIds(json)).DoesNotContain("runner-no-latest");
        }
    }

    [Test]
    public async Task SetLockfile_ActionMetadata_ReportsRecordedRef()
    {
        const string ActionYaml = """
            name: setup
            description: setup
            runs:
              using: composite
              steps:
                - uses: actions/checkout@v4
            """;
        PlaygroundLintRunner.SetLockfile(LockfileText(WorkflowPath, "actions/checkout@v4"));

        var messages = UnpinnedUsesMessages(PlaygroundLintRunner.RunToJsonUtf8(ActionYaml, "action.yml"));

        await Assert.That(messages.Single()).Contains("but is recorded in .github/workflows/actions.lock");
    }

    [Test]
    public async Task SetLockfile_FlowAndMermaidResponses_UseTheLockfile()
    {
        PlaygroundLintRunner.SetLockfile(LockfileText(WorkflowPath, "actions/checkout@v4", "actions/cache@v4"));

        using var flow = JsonDocument.Parse(PlaygroundLintRunner.RunToJsonWithFlowJsonUtf8(Yaml, WorkflowPath));
        using var mermaid = JsonDocument.Parse(PlaygroundLintRunner.RunToJsonWithMermaidUtf8(Yaml, WorkflowPath));

        await Assert.That(flow.RootElement.GetProperty("diagnostics").GetRawText()).DoesNotContain("unpinned-uses");
        await Assert.That(mermaid.RootElement.GetProperty("diagnostics").GetRawText()).DoesNotContain("unpinned-uses");
    }

    [Test]
    public async Task ResetSharedStateForTests_ClearsTheLockfile()
    {
        PlaygroundLintRunner.SetLockfile(LockfileText(WorkflowPath, "actions/checkout@v4", "actions/cache@v4"));

        PlaygroundLintRunner.ResetSharedStateForTests();

        await Assert.That(UnpinnedUsesMessages(Lint(Yaml)).Length).IsEqualTo(2);
    }

    [Test]
    public async Task ApplyAllFixesAsync_WithLockfile_DoesNotPinLockedStep()
    {
        PlaygroundLintRunner.SetConfig("""
            fix:
              pinning:
                enable-network: true
            """);
        PlaygroundLintRunner.SetLockfile(LockfileText(WorkflowPath, "actions/checkout@v4"));
        PlaygroundLintRunner.ActionShaResolverOverride = new FixedActionShaResolver(LockedCommit);

        var result = await PlaygroundLintRunner.ApplyAllFixesAsync(Yaml, WorkflowPath);

        await Assert.That(result.Yaml).Contains("uses: actions/checkout@v4");
        await Assert.That(result.Yaml).DoesNotContain("actions/checkout@" + LockedCommit);
        await Assert.That(result.ResolvedCount).IsEqualTo(0);
    }

    [Test]
    public async Task LockfileTemplates_InMainJs_AreUsableAndMatchTheDefaultSample()
    {
        var js = await File.ReadAllTextAsync(Path.Combine(RepoPaths.FindRepoRoot(), "src", "Seiton.Playground", "wwwroot", "main.js"));
        var defaultSample = JsTemplateLiteral(js, "default");
        var onboarded = JsTemplateLiteral(js, "onboarded");
        var notOnboarded = JsTemplateLiteral(js, "notOnboarded");

        await Assert.That(ArrayLength(PlaygroundLintRunner.SetLockfile(onboarded))).IsEqualTo(0);
        await Assert.That(UnpinnedUsesMessages(Lint(defaultSample))).IsEmpty();

        await Assert.That(ArrayLength(PlaygroundLintRunner.SetLockfile(notOnboarded))).IsEqualTo(0);
        var messages = UnpinnedUsesMessages(Lint(defaultSample));
        await Assert.That(messages).IsNotEmpty();
        await Assert.That(messages.Any(static m => m.Contains("actions.lock"))).IsFalse();
    }

    /// <summary>Reads <c>key: `...`</c> from main.js, with the escapes that the samples use.</summary>
    private static string JsTemplateLiteral(string js, string key)
    {
        var match = System.Text.RegularExpressions.Regex.Match(js, $@"\n\s*{key}:\s*`([^`]*)`");
        return match.Success ? match.Groups[1].Value.Replace("\\${", "${") : throw new InvalidOperationException($"no template literal '{key}' in main.js");
    }

    private static byte[] Lint(string yaml) => PlaygroundLintRunner.RunToJsonUtf8(yaml, WorkflowPath);

    private static int ArrayLength(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetArrayLength();
    }

    private static string[] RuleIds(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        return [.. doc.RootElement.EnumerateArray().Select(static d => d.GetProperty("ruleId").GetString() ?? "")];
    }

    private static string[] UnpinnedUsesMessages(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.GetProperty("diagnostics") : doc.RootElement;
        return [.. root.EnumerateArray()
            .Where(static d => d.GetProperty("ruleId").GetString() == "unpinned-uses")
            .Select(static d => d.GetProperty("message").GetString()!)];
    }

    private static string LockfileText(string workflowPath, params string[] pins)
    {
        var sb = new StringBuilder();
        sb.Append("version: 'v0.0.3'\nworkflows:\n  '").Append(workflowPath).Append("':\n");
        foreach (var pin in pins)
        {
            sb.Append("    - '").Append(pin).Append("'\n");
        }

        sb.Append("dependencies:\n");
        foreach (var pin in pins)
        {
            sb.Append("  '").Append(pin).Append("':\n");
            sb.Append("    ref: '").Append(pin[(pin.IndexOf('@') + 1)..]).Append("'\n");
            sb.Append("    commit: 'sha1-").Append(LockedCommit).Append("'\n");
            sb.Append("    owner_id: 44036562\n    repo_id: 197814629\n");
        }

        return sb.ToString();
    }

    private sealed class FixedActionShaResolver(string sha) : IActionShaResolver
    {
        public Task<ActionShaResolution> ResolveAsync(string owner, string repo, string refStr, CancellationToken cancellationToken = default)
            => Task.FromResult(ActionShaResolution.Resolved(sha, refStr));
    }
}
