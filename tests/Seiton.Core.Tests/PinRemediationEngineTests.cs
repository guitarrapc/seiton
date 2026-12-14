using Seiton.Core.Linting;
using Seiton.Core.Linting.PinRemediation;
using Seiton.Core.Parsing;
using System.Text;

namespace Seiton.Core.Tests;

public sealed class PinRemediationEngineTests
{
    [Test]
    public async Task RemediateAsync_PassThrough_WhenAllowNetworkFalse_AndResolversNull()
    {
        var source = Encoding.UTF8.GetBytes("steps:\n  - uses: actions/checkout@v4\n");
        var diagnostics = new[]
        {
            new Diagnostic(
                DiagnosticSeverity.Warning,
                "'actions/checkout@v4' is not pinned to a full-length commit SHA",
                new TextRange(0, source.Length, 1, 1, 2, 30),
                RuleId: "unpinned-uses",
                Metadata: PinDiagnosticMetadata.ForUsesRef("actions/checkout@v4")),
        };

        var engine = new PinRemediationEngine(null, null, new FixPinningConfig(), new FixImagesConfig(), new NetworkConfig());

        var result = await engine.RemediateAsync(diagnostics, source);

        await Assert.That(result.Diagnostics.Count).IsEqualTo(1);
        await Assert.That(result.Diagnostics[0]).IsEqualTo(diagnostics[0]);
        await Assert.That(result.ResolvedCount).IsEqualTo(0);
        await Assert.That(result.SkippedCount).IsEqualTo(0);
        await Assert.That(result.FailedCount).IsEqualTo(0);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RemediateAsync_UsesWithoutReferenceToResolve_IsNotCounted(bool hasActionResolver)
    {
        var source = Encoding.UTF8.GetBytes("steps:\n  - uses: actions/checkout@v4\n");
        var diagnostics = new[]
        {
            new Diagnostic(DiagnosticSeverity.Warning, "withheld", new TextRange(0, source.Length, 1, 1, 2, 30), RuleId: "unpinned-uses"),
            new Diagnostic(
                DiagnosticSeverity.Warning,
                "withheld",
                new TextRange(0, source.Length, 1, 1, 2, 30),
                RuleId: "unpinned-uses",
                Metadata: PinDiagnosticMetadata.ForLockfile(".github/workflows/ci.yml")),
        };
        var resolver = new DelegateActionShaResolver((_, _, _, _) => throw new InvalidOperationException("nothing to resolve"));
        var engine = new PinRemediationEngine(
            hasActionResolver ? resolver : null,
            new DelegateImageDigestResolver((_, _) => Task.FromResult(default(ImageDigestResolution))),
            new FixPinningConfig { EnableNetwork = true },
            new FixImagesConfig { EnableNetwork = true },
            new NetworkConfig());

        var result = await engine.RemediateAsync(diagnostics, source);

        await Assert.That(result.ResolvedCount).IsEqualTo(0);
        await Assert.That(result.SkippedCount).IsEqualTo(0);
        await Assert.That(result.FailedCount).IsEqualTo(0);
        await Assert.That(result.Diagnostics.SequenceEqual(diagnostics)).IsTrue();
    }

    [Test]
    public async Task RemediateAsync_UsesWithReferenceButNoActionResolver_IsSkipped()
    {
        var source = Encoding.UTF8.GetBytes("steps:\n  - uses: actions/checkout@v4\n");
        var diagnostics = new[]
        {
            new Diagnostic(
                DiagnosticSeverity.Warning,
                "not pinned",
                new TextRange(0, source.Length, 1, 1, 2, 30),
                RuleId: "unpinned-uses",
                Metadata: PinDiagnosticMetadata.ForUsesRef("actions/checkout@v4")),
        };
        var engine = new PinRemediationEngine(
            null,
            new DelegateImageDigestResolver((_, _) => Task.FromResult(default(ImageDigestResolution))),
            new FixPinningConfig(),
            new FixImagesConfig { EnableNetwork = true },
            new NetworkConfig());

        var result = await engine.RemediateAsync(diagnostics, source);

        await Assert.That(result.SkippedCount).IsEqualTo(1);
        await Assert.That(result.FailedCount).IsEqualTo(0);
    }

    [Test]
    public async Task RemediateAsync_ResolveSkipFail_AreCountedCorrectly_WhenFailOpenTrue()
    {
        var yaml = "steps:\n  - uses: actions/checkout@v4\n  - uses: docker://ghcr.io/astral-sh/uv:latest\n";
        var source = Encoding.UTF8.GetBytes(yaml);
        var diagnostics = new[]
        {
            new Diagnostic(
                DiagnosticSeverity.Warning,
                "'actions/checkout@v4' is not pinned to a full-length commit SHA",
                new TextRange(0, source.Length, 1, 1, 2, 30),
                RuleId: "unpinned-uses",
                Metadata: PinDiagnosticMetadata.ForUsesRef("actions/checkout@v4")),
            new Diagnostic(
                DiagnosticSeverity.Warning,
                "'docker://ghcr.io/astral-sh/uv:latest' is not pinned by digest (expected @sha256:<64-hex>)",
                new TextRange(0, source.Length, 1, 1, 3, 60),
                RuleId: "unpinned-image",
                Metadata: PinDiagnosticMetadata.ForImageRef("docker://ghcr.io/astral-sh/uv:latest")),
            new Diagnostic(
                DiagnosticSeverity.Warning,
                "'actions/setup-go@v5' is not pinned to a full-length commit SHA",
                new TextRange(0, source.Length, 1, 1, 3, 60),
                RuleId: "unpinned-uses",
                Metadata: PinDiagnosticMetadata.ForUsesRef("actions/setup-go@v5")),
        };

        var actionResolver = new DelegateActionShaResolver((owner, repo, refStr, _) =>
        {
            if (repo == "checkout")
            {
                return Task.FromResult(ActionShaResolution.Resolved("0123456789abcdef0123456789abcdef01234567", "v4"));
            }
            throw new InvalidOperationException("resolver failure");
        });
        var imageResolver = new DelegateImageDigestResolver((_, _) =>
            Task.FromResult(default(ImageDigestResolution)));

        var engine = new PinRemediationEngine(
            actionResolver,
            imageResolver,
            new FixPinningConfig { EnableNetwork = true },
            new FixImagesConfig { EnableNetwork = true },
            new NetworkConfig());

        var result = await engine.RemediateAsync(diagnostics, source);

        await Assert.That(result.ResolvedCount).IsEqualTo(1);
        await Assert.That(result.SkippedCount).IsEqualTo(1);
        await Assert.That(result.FailedCount).IsEqualTo(1);
        await Assert.That(result.Diagnostics[0].Fix.HasValue).IsEqualTo(true);
        await Assert.That(result.Diagnostics[1].Fix.HasValue).IsEqualTo(false);
        await Assert.That(result.Diagnostics[2].Fix.HasValue).IsEqualTo(false);
    }

    [Test]
    public async Task RemediateAsync_Throws_WhenResolverFails_AndFailOpenFalse()
    {
        var source = Encoding.UTF8.GetBytes("steps:\n  - uses: actions/setup-go@v5\n");
        var diagnostics = new[]
        {
            new Diagnostic(
                DiagnosticSeverity.Warning,
                "'actions/setup-go@v5' is not pinned to a full-length commit SHA",
                new TextRange(0, source.Length, 1, 1, 2, 32),
                RuleId: "unpinned-uses",
                Metadata: PinDiagnosticMetadata.ForUsesRef("actions/setup-go@v5")),
        };

        var actionResolver = new DelegateActionShaResolver((_, _, _, _) =>
            throw new InvalidOperationException("boom"));

        var engine = new PinRemediationEngine(
            actionResolver,
            null,
            new FixPinningConfig { EnableNetwork = true },
            new FixImagesConfig { EnableNetwork = true },
            new NetworkConfig { OnError = NetworkErrorMode.Fail });

        await Assert.That(async () => await engine.RemediateAsync(diagnostics, source))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task RemediateAsync_AttachesSkipReasonToHelp_WhenUsesResolutionIsSkipped()
    {
        var source = Encoding.UTF8.GetBytes("steps:\n  - uses: guitarrapc/setup-seiton@v1.0.0\n");
        var diagnostics = new[]
        {
            new Diagnostic(
                DiagnosticSeverity.Warning,
                "'guitarrapc/setup-seiton@v1.0.0' is not pinned to a full-length commit SHA",
                new TextRange(0, source.Length, 1, 1, 2, 45),
                RuleId: "unpinned-uses",
                Metadata: PinDiagnosticMetadata.ForUsesRef("guitarrapc/setup-seiton@v1.0.0")),
        };

        var actionResolver = new DelegateActionShaResolver((_, _, _, _) =>
            Task.FromResult(ActionShaResolution.Skipped("pinning skipped: no eligible tag satisfies fix.pinning.min-age-days=14")));

        var engine = new PinRemediationEngine(
            actionResolver,
            null,
            new FixPinningConfig { EnableNetwork = true, MinAgeDays = 14 },
            new FixImagesConfig(),
            new NetworkConfig());

        var result = await engine.RemediateAsync(diagnostics, source);

        await Assert.That(result.ResolvedCount).IsEqualTo(0);
        await Assert.That(result.SkippedCount).IsEqualTo(1);
        await Assert.That(result.Diagnostics[0].Fix.HasValue).IsEqualTo(false);
        await Assert.That(result.Diagnostics[0].Help).IsEqualTo("pinning skipped: no eligible tag satisfies fix.pinning.min-age-days=14");
    }

    [Test]
    public async Task RemediateAsync_AppendsSkipReasonToExistingHelp_WhenHelpAlreadyExists()
    {
        var source = Encoding.UTF8.GetBytes("steps:\n  - uses: guitarrapc/setup-seiton@v1.0.0\n");
        var diagnostics = new[]
        {
            new Diagnostic(
                DiagnosticSeverity.Warning,
                "'guitarrapc/setup-seiton@v1.0.0' is not pinned to a full-length commit SHA",
                new TextRange(0, source.Length, 1, 1, 2, 45),
                RuleId: "unpinned-uses",
                Help: "fixable with --fix --enable-pin-network",
                Metadata: PinDiagnosticMetadata.ForUsesRef("guitarrapc/setup-seiton@v1.0.0")),
        };

        var actionResolver = new DelegateActionShaResolver((_, _, _, _) =>
            Task.FromResult(ActionShaResolution.Skipped("pinning skipped: no eligible tag satisfies fix.pinning.min-age-days=14")));

        var engine = new PinRemediationEngine(
            actionResolver,
            null,
            new FixPinningConfig { EnableNetwork = true, MinAgeDays = 14 },
            new FixImagesConfig(),
            new NetworkConfig());

        var result = await engine.RemediateAsync(diagnostics, source);

        await Assert.That(result.SkippedCount).IsEqualTo(1);
        await Assert.That(result.Diagnostics[0].Help)
            .IsEqualTo("fixable with --fix --enable-pin-network\npinning skipped: no eligible tag satisfies fix.pinning.min-age-days=14");
    }

    // The stub stands for a whole remediation: one call of 1.5 s against timeout-seconds of 1. The resolvers limit
    // each request, so the engine must not cancel a remediation that takes longer than the setting in all.
    [Test]
    public async Task RemediateAsync_RemediationLongerThanTimeout_IsNotCanceled()
    {
        var source = Encoding.UTF8.GetBytes("steps:\n  - uses: actions/checkout@v4\n");
        var diagnostics = new[]
        {
            new Diagnostic(
                DiagnosticSeverity.Warning,
                "not pinned",
                new TextRange(0, source.Length, 1, 1, 2, 30),
                RuleId: "unpinned-uses",
                Metadata: PinDiagnosticMetadata.ForUsesRef("actions/checkout@v4")),
        };
        var actionResolver = new DelegateActionShaResolver(async (_, _, _, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1500), cancellationToken);
            return ActionShaResolution.Resolved("0123456789abcdef0123456789abcdef01234567", "v4");
        });
        var engine = new PinRemediationEngine(
            actionResolver,
            null,
            new FixPinningConfig { EnableNetwork = true },
            new FixImagesConfig(),
            new NetworkConfig { TimeoutSeconds = 1 });

        var result = await engine.RemediateAsync(diagnostics, source);

        await Assert.That(result.ResolvedCount).IsEqualTo(1);
        await Assert.That(result.FailedCount).IsEqualTo(0);
    }

    [Test]
    public async Task RemediateAsync_RequestTimeout_SkipCountsFailed_FailThrows()
    {
        var source = Encoding.UTF8.GetBytes("steps:\n  - uses: actions/checkout@v4\n");
        var diagnostics = new[]
        {
            new Diagnostic(
                DiagnosticSeverity.Warning,
                "not pinned",
                new TextRange(0, source.Length, 1, 1, 2, 30),
                RuleId: "unpinned-uses",
                Metadata: PinDiagnosticMetadata.ForUsesRef("actions/checkout@v4")),
        };
        var actionResolver = new DelegateActionShaResolver((_, _, _, _) => throw new TimeoutException("request timed out"));

        var skip = new PinRemediationEngine(
            actionResolver,
            null,
            new FixPinningConfig { EnableNetwork = true },
            new FixImagesConfig(),
            new NetworkConfig { TimeoutSeconds = 1, OnError = NetworkErrorMode.Skip });
        var skipped = await skip.RemediateAsync(diagnostics, source);
        await Assert.That(skipped.FailedCount).IsEqualTo(1);
        await Assert.That(skipped.Diagnostics[0].Fix.HasValue).IsFalse();

        var fail = new PinRemediationEngine(
            actionResolver,
            null,
            new FixPinningConfig { EnableNetwork = true },
            new FixImagesConfig(),
            new NetworkConfig { TimeoutSeconds = 1, OnError = NetworkErrorMode.Fail });
        await Assert.ThrowsAsync<TimeoutException>(() => fail.RemediateAsync(diagnostics, source));
    }

    private sealed class DelegateActionShaResolver(
        Func<string, string, string, CancellationToken, Task<ActionShaResolution>> impl) : IActionShaResolver
    {
        public Task<ActionShaResolution> ResolveAsync(string owner, string repo, string refStr, CancellationToken cancellationToken = default)
            => impl(owner, repo, refStr, cancellationToken);
    }

    [Test]
    public async Task RemediateAsync_AttachesSkipReasonToHelp_WhenImageResolutionIsSkipped()
    {
        var source = Encoding.UTF8.GetBytes("""
            on: push
            jobs:
              build:
                runs-on: ubuntu-24.04
                services:
                  redis:
                    image: redis
            """);
        var diagnostics = new[]
        {
            new Diagnostic(
                DiagnosticSeverity.Warning,
                "job.services image 'redis' is not pinned by digest (expected @sha256:<64-hex>)",
                new TextRange(0, source.Length, 1, 1, 6, 20),
                RuleId: "unpinned-image",
                Metadata: PinDiagnosticMetadata.ForImageRef("redis")),
        };

        var imageResolver = new DelegateImageDigestResolver((_, _) =>
            Task.FromResult(ImageDigestResolution.Skipped("pinning skipped: tag 'latest' matches fix.images.exclude-tags")));

        var engine = new PinRemediationEngine(
            null,
            imageResolver,
            new FixPinningConfig(),
            new FixImagesConfig { EnableNetwork = true },
            new NetworkConfig());

        var result = await engine.RemediateAsync(diagnostics, source);

        await Assert.That(result.SkippedCount).IsEqualTo(1);
        await Assert.That(result.Diagnostics[0].Fix.HasValue).IsEqualTo(false);
        await Assert.That(result.Diagnostics[0].Help).IsEqualTo("pinning skipped: tag 'latest' matches fix.images.exclude-tags");
    }

    private sealed class DelegateImageDigestResolver(
        Func<string, CancellationToken, Task<ImageDigestResolution>> impl) : IImageDigestResolver
    {
        public Task<ImageDigestResolution> ResolveAsync(string imageRef, CancellationToken cancellationToken = default)
            => impl(imageRef, cancellationToken);
    }
}
