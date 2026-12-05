using Seiton.Update.Generators;
using Seiton.Update.Model;

namespace Seiton.Update.Tests;

public sealed class RunnerLabelsCSharpGeneratorTests
{
    [Test]
    public async Task Generate_WithDeprecatedLabels_EmitsDeprecatedHostedLabelHelpers()
    {
        var model = new RunnerLabelsModel(
            ["ubuntu-24.04"],
            [],
            [
                new DeprecatedRunnerLabel("ubuntu-22.04-arm", ["ubuntu-24.04-arm", "ubuntu-26.04-arm"], "https://example.test/arm"),
                new DeprecatedRunnerLabel("ubuntu-22.04", ["ubuntu-24.04"], "https://example.test/x64"),
            ]);

        var generator = new RunnerLabelsCSharpGenerator();
        var output = generator.Generate(model);

        await Assert.That(output).Contains("internal const string DeprecatedLabelList = \"\\\"ubuntu-22.04\\\", \\\"ubuntu-22.04-arm\\\"\";");
        await Assert.That(output).Contains("internal static bool IsDeprecatedHostedLabel(ReadOnlySpan<byte> labelUtf8)");
        await Assert.That(output).Contains("EqualsAsciiIgnoreCase(labelUtf8, \"ubuntu-22.04\"u8)");
        await Assert.That(output).Contains("EqualsAsciiIgnoreCase(labelUtf8, \"ubuntu-22.04-arm\"u8)");
    }

    [Test]
    public async Task Generate_WithDeprecatedLabels_EmitsReplacementAndReferenceLookup()
    {
        var model = new RunnerLabelsModel(
            ["ubuntu-24.04"],
            [],
            [
                new DeprecatedRunnerLabel("ubuntu-22.04-arm", ["ubuntu-24.04-arm", "ubuntu-26.04-arm"], "https://example.test/arm"),
                new DeprecatedRunnerLabel("ubuntu-22.04", ["ubuntu-24.04"], "https://example.test/x64"),
            ]);

        var generator = new RunnerLabelsCSharpGenerator();
        var output = generator.Generate(model);

        await Assert.That(output).Contains("internal static bool TryGetDeprecatedHostedLabel(ReadOnlySpan<byte> labelUtf8, out string replacementList, out string referenceUrl)");

        // Entries are emitted in label order. Replacements keep the order of the source.
        var x64 = output.IndexOf("if (EqualsAsciiIgnoreCase(labelUtf8, \"ubuntu-22.04\"u8))", StringComparison.Ordinal);
        var arm = output.IndexOf("if (EqualsAsciiIgnoreCase(labelUtf8, \"ubuntu-22.04-arm\"u8))", StringComparison.Ordinal);
        await Assert.That(x64).IsGreaterThan(0);
        await Assert.That(arm).IsGreaterThan(x64);

        await Assert.That(output[x64..arm]).Contains("replacementList = \"\\\"ubuntu-24.04\\\"\";");
        await Assert.That(output[x64..arm]).Contains("referenceUrl = \"https://example.test/x64\";");
        await Assert.That(output[x64..arm]).Contains("return true;");
        await Assert.That(output[arm..]).Contains("replacementList = \"\\\"ubuntu-24.04-arm\\\" or \\\"ubuntu-26.04-arm\\\"\";");
        await Assert.That(output[arm..]).Contains("referenceUrl = \"https://example.test/arm\";");
    }

    [Test]
    public async Task Generate_WithoutDeprecatedLabels_EmitsEmptyDeprecatedHelpers()
    {
        var model = new RunnerLabelsModel(["ubuntu-24.04"], [], []);

        var generator = new RunnerLabelsCSharpGenerator();
        var output = generator.Generate(model);

        await Assert.That(output).Contains("internal const string DeprecatedLabelList = \"\";");
        await Assert.That(output).Contains("internal static bool IsDeprecatedHostedLabel(ReadOnlySpan<byte> labelUtf8)");
        await Assert.That(output).Contains("return false;");
        await Assert.That(output).Contains("internal static bool TryGetDeprecatedHostedLabel(ReadOnlySpan<byte> labelUtf8, out string replacementList, out string referenceUrl)");
        await Assert.That(output).DoesNotContain("replacementList = \"");
    }
}
