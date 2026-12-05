using Seiton.Core.Generated;

namespace Seiton.Core.Tests;

public sealed class RunnerLabelsGeneratedTests
{
    [Test]
    public async Task IsDeprecatedHostedLabel_CurrentSnapshot_FlagsCuratedLabels()
    {
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("ubuntu-22.04"u8)).IsTrue();
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("ubuntu-22.04-arm"u8)).IsTrue();
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("windows-2025-vs2026"u8)).IsTrue();
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("windows-11-vs2026-arm"u8)).IsTrue();
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("UBUNTU-22.04"u8)).IsTrue();
    }

    [Test]
    public async Task IsDeprecatedHostedLabel_CurrentSnapshot_DoesNotFlagOtherLabels()
    {
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("ubuntu-24.04"u8)).IsFalse();
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("ubuntu-26.04"u8)).IsFalse();
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("ubuntu-latest"u8)).IsFalse();
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("windows-2025"u8)).IsFalse();
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("windows-11-arm"u8)).IsFalse();
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("ubuntu-22.04-large"u8)).IsFalse();
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("self-hosted"u8)).IsFalse();
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel(""u8)).IsFalse();
    }

    [Test]
    public async Task TryGetDeprecatedHostedLabel_CuratedLabel_ReturnsReplacementsAndReference()
    {
        await Assert.That(RunnerLabels.TryGetDeprecatedHostedLabel("ubuntu-22.04-arm"u8, out var replacementList, out var referenceUrl)).IsTrue();
        await Assert.That(replacementList).IsEqualTo("\"ubuntu-24.04-arm\" or \"ubuntu-26.04-arm\"");
        await Assert.That(referenceUrl).IsEqualTo("https://github.com/actions/runner-images/issues/14254");

        await Assert.That(RunnerLabels.TryGetDeprecatedHostedLabel("windows-2025-vs2026"u8, out replacementList, out referenceUrl)).IsTrue();
        await Assert.That(replacementList).IsEqualTo("\"windows-2025\"");
        await Assert.That(referenceUrl).IsEqualTo("https://github.com/actions/runner-images/issues/15373");
    }

    [Test]
    public async Task TryGetDeprecatedHostedLabel_OtherLabel_ReturnsFalseWithEmptyValues()
    {
        await Assert.That(RunnerLabels.TryGetDeprecatedHostedLabel("ubuntu-24.04"u8, out var replacementList, out var referenceUrl)).IsFalse();
        await Assert.That(replacementList).IsEqualTo(string.Empty);
        await Assert.That(referenceUrl).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task IsKnownHostedLabel_Ubuntu2604Labels_AreStable()
    {
        await Assert.That(RunnerLabels.IsKnownHostedLabel("ubuntu-26.04"u8)).IsTrue();
        await Assert.That(RunnerLabels.IsKnownHostedLabel("ubuntu-26.04-arm"u8)).IsTrue();
        await Assert.That(RunnerLabels.IsStableHostedLabel("ubuntu-26.04"u8)).IsTrue();
        await Assert.That(RunnerLabels.IsStableHostedLabel("ubuntu-26.04-arm"u8)).IsTrue();
        await Assert.That(RunnerLabels.IsPreviewHostedLabel("ubuntu-26.04"u8)).IsFalse();
    }

    [Test]
    public async Task IsKnownHostedLabel_Xcode27Labels_AreStable()
    {
        await Assert.That(RunnerLabels.IsKnownHostedLabel("xcode-27"u8)).IsTrue();
        await Assert.That(RunnerLabels.IsKnownHostedLabel("xcode-27-xlarge"u8)).IsTrue();
        await Assert.That(RunnerLabels.IsStableHostedLabel("xcode-27"u8)).IsTrue();
        await Assert.That(RunnerLabels.IsStableHostedLabel("xcode-27-xlarge"u8)).IsTrue();
        await Assert.That(RunnerLabels.IsPreviewHostedLabel("xcode-27"u8)).IsFalse();
    }

    [Test]
    public async Task IsKnownHostedLabel_RetiredMacos14Labels_AreUnknown()
    {
        await Assert.That(RunnerLabels.IsKnownHostedLabel("macos-14"u8)).IsFalse();
        await Assert.That(RunnerLabels.IsKnownHostedLabel("macos-14-large"u8)).IsFalse();
        await Assert.That(RunnerLabels.IsKnownHostedLabel("macos-14-xlarge"u8)).IsFalse();
    }

    [Test]
    public async Task IsKnownHostedLabel_UnknownLabel_ReturnsFalse()
    {
        await Assert.That(RunnerLabels.IsKnownHostedLabel("linux-latest"u8)).IsFalse();
        await Assert.That(RunnerLabels.IsKnownHostedLabel("ubuntu-9999"u8)).IsFalse();
    }
}
