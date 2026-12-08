using Seiton.Cli;

namespace Seiton.Tests;

public sealed class CliFormatArgsTests
{
    [Test]
    public async Task WasFormatSpecified_NoFormatFlag_ReturnsFalse()
    {
        await Assert.That(CliFormatArgs.WasFormatSpecified(["check", "workflow.yml"])).IsFalse();
    }

    [Test]
    public async Task WasFormatSpecified_LongFormatFlag_ReturnsTrue()
    {
        await Assert.That(CliFormatArgs.WasFormatSpecified(["check", "--format", "text", "workflow.yml"])).IsTrue();
    }

    [Test]
    public async Task WasFormatSpecified_DashF_IsNotAFormatFlag_ReturnsFalse()
    {
        // --format has no short alias. "-f" can only be a value of another option.
        await Assert.That(CliFormatArgs.WasFormatSpecified(["--ignore", "-f"])).IsFalse();
    }

    [Test]
    public async Task WasFormatSpecified_EqualsSyntax_ReturnsTrue()
    {
        await Assert.That(CliFormatArgs.WasFormatSpecified(["--format=github-actions"])).IsTrue();
    }

    [Test]
    public async Task WasFormatSpecified_AfterDoubleDash_ReturnsFalse()
    {
        await Assert.That(CliFormatArgs.WasFormatSpecified(["check", "--", "--format", "text"])).IsFalse();
    }
}
