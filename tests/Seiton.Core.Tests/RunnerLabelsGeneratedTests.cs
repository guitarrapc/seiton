using Seiton.Core.Generated;

namespace Seiton.Core.Tests;

public sealed class RunnerLabelsGeneratedTests
{
    [Test]
    public async Task IsDeprecatedHostedLabel_CurrentSnapshot_DoesNotFlagKnownLabels()
    {
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("ubuntu-22.04"u8)).IsFalse();
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("ubuntu-24.04"u8)).IsFalse();
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("ubuntu-26.04"u8)).IsFalse();
        await Assert.That(RunnerLabels.IsDeprecatedHostedLabel("self-hosted"u8)).IsFalse();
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
