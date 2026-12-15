using System.Text;
using Seiton.Core.Generated;
using Seiton.Core.Linting;
using Seiton.Core.Parsing;
using Seiton.Core.Linting.Rules;

namespace Seiton.Core.Tests;

public sealed class PopularActionsGeneratedTests
{
    [Test]
    public async Task TryGet_KnownActionReference_ReturnsSpec()
    {
        var found = PopularActions.TryGet("actions/checkout@v4"u8, out var spec);

        await Assert.That(found).IsTrue();
        await Assert.That(spec.IsInputAllowed("fetch-depth"u8)).IsTrue();
        await Assert.That(spec.IsInputAllowed("FETCH-DEPTH"u8)).IsTrue();
        await Assert.That(spec.IsInputAllowed("fetch-depht"u8)).IsFalse();
    }

    [Test]
    public async Task TryGet_UnknownOrLocalActionReference_ReturnsFalse()
    {
        var unknownFound = PopularActions.TryGet("octocat/unknown@v1"u8, out _);
        var localFound = PopularActions.TryGet("./.github/actions/test"u8, out _);
        var dockerFound = PopularActions.TryGet("docker://alpine:3.20"u8, out _);

        await Assert.That(unknownFound).IsFalse();
        await Assert.That(localFound).IsFalse();
        await Assert.That(dockerFound).IsFalse();
    }

    [Test]
    public async Task GetRunsUsing_KnownAction_ReturnsNonEmpty()
    {
        PopularActions.TryGet("actions/checkout@v4"u8, out var spec);
        var runsUsing = spec.GetRunsUsing();
        var isEmpty = runsUsing.IsEmpty;
        var isNode24 = runsUsing.SequenceEqual("node24"u8);

        await Assert.That(isEmpty).IsFalse();
        await Assert.That(isNode24).IsTrue();
    }

    [Test]
    public async Task GetRunsUsing_AllCatalogEntries_HaveNonEmptyRunsUsing()
    {
        // Every popular action in the catalog should have runs.using metadata
        var actions = new[]
        {
            "actions/cache@v5"u8.ToArray(),
            "actions/checkout@v7"u8.ToArray(),
            "actions/download-artifact@v8"u8.ToArray(),
            "actions/setup-dotnet@v5"u8.ToArray(),
            "actions/setup-go@v6"u8.ToArray(),
            "actions/setup-node@v6"u8.ToArray(),
            "actions/upload-artifact@v7"u8.ToArray(),
            "docker/login-action@v4"u8.ToArray(),
        };

        foreach (var actionRef in actions)
        {
            var found = PopularActions.TryGet(actionRef, out var spec);
            await Assert.That(found).IsTrue();
            await Assert.That(spec.GetRunsUsing().IsEmpty).IsFalse();
        }
    }

    [Test]
    public async Task GetOutputNames_ActionsCache_ContainsCacheHit()
    {
        PopularActions.TryGet("actions/cache@v4"u8, out var spec);
        var outputs = spec.GetOutputNames();

        await Assert.That(outputs.Length).IsGreaterThan(0);

        var hasCacheHit = false;
        for (var i = 0; i < outputs.Length; i++)
        {
            if ("cache-hit"u8.SequenceEqual(outputs[i]))
            {
                hasCacheHit = true;
                break;
            }
        }

        await Assert.That(hasCacheHit).IsTrue();
    }

    [Test]
    public async Task GetOutputNames_ActionsCheckout_ReturnsOutputs()
    {
        PopularActions.TryGet("actions/checkout@v4"u8, out var spec);
        var outputs = spec.GetOutputNames();

        // checkout has "ref" and "commit" as outputs
        await Assert.That(outputs.Length).IsGreaterThan(0);
    }

    [Test]
    [Arguments("actions/checkout@v7", 3, 4)]
    [Arguments("actions/setup-go@v7", 4, 5)]
    [Arguments("actions/download-artifact@v8", 3, 6)]
    [Arguments("octokit/request-action@v3", 1, 2)]
    [Arguments("rhysd/action-setup-vim@v1", 0, 0)]
    public async Task GetRuntimeThresholds_MatchMeasuredMajors(string uses, int maxDeprecated, int maxNode20)
    {
        PopularActions.TryGet(Encoding.UTF8.GetBytes(uses), out var spec);

        await Assert.That(spec.GetMaxDeprecatedMajorVersion()).IsEqualTo(maxDeprecated);
        await Assert.That(spec.GetMaxNode20MajorVersion()).IsEqualTo(maxNode20);
    }

    [Test]
    [Arguments("actions/attest@v3", 4)]
    [Arguments("actions/checkout@v4", 7)]
    [Arguments("octokit/request-action@v2", 3)]
    [Arguments("pypa/gh-action-pypi-publish@v1", 0)]
    public async Task GetMetadataMajorVersion_IsMajorOfTargetActionRef(string uses, int major)
    {
        PopularActions.TryGet(Encoding.UTF8.GetBytes(uses), out var spec);

        await Assert.That(spec.GetMetadataMajorVersion()).IsEqualTo(major);
    }
}

public sealed class OutdatedActionRunnerRuleLogicTests
{
    [Test]
    [Arguments("node12", DiagnosticSeverity.Error)]
    [Arguments("node16", DiagnosticSeverity.Error)]
    [Arguments("node20", DiagnosticSeverity.Warning)]
    public async Task GetRuntimeSeverity_RemovedRuntime_ReturnsSeverity(string runsUsing, DiagnosticSeverity expected)
    {
        var result = OutdatedActionRunnerRule.GetRuntimeSeverity(Encoding.UTF8.GetBytes(runsUsing));
        await Assert.That(result).IsEqualTo(expected);
    }

    [Test]
    [Arguments("node24")]
    [Arguments("composite")]
    [Arguments("docker")]
    [Arguments("")]
    [Arguments("Node20")]
    public async Task GetRuntimeSeverity_ProvidedOrUnknownRuntime_ReturnsNull(string runsUsing)
    {
        // The catalog stores runs.using as written in action.yml, so the comparison is exact.
        var result = OutdatedActionRunnerRule.GetRuntimeSeverity(Encoding.UTF8.GetBytes(runsUsing));
        await Assert.That(result).IsNull();
    }
}
