using Seiton.Commands;

namespace Seiton.Tests;

public sealed class DiagnosticsIgnoreFilterTests
{
    [Test]
    public async Task EmptyPattern_DoesNotSuppressAll()
    {
        string[] patterns = [""];
        var ignored = DiagnosticsIgnoreFilter.IsIgnored(patterns, "some diagnostic message", ruleId: null);

        await Assert.That(ignored).IsFalse();
    }

    [Test]
    public async Task WhitespacePattern_DoesNotSuppressAll()
    {
        string[] patterns = [" "];
        var ignored = DiagnosticsIgnoreFilter.IsIgnored(patterns, "some diagnostic message", ruleId: null);

        await Assert.That(ignored).IsFalse();
    }

    [Test]
    public async Task NormalPattern_StillMatches()
    {
        string[] patterns = ["unpinned"];
        var ignored = DiagnosticsIgnoreFilter.IsIgnored(patterns, "action is unpinned", ruleId: null);

        await Assert.That(ignored).IsTrue();
    }

    [Test]
    public async Task EmptyPatternAmongValid_OnlyValidMatches()
    {
        string[] patterns = ["", "pinned"];
        var ignoredUnrelated = DiagnosticsIgnoreFilter.IsIgnored(patterns, "some other diagnostic", ruleId: null);

        await Assert.That(ignoredUnrelated).IsFalse();
    }

    [Test]
    [Arguments("unpinned-uses")]
    [Arguments("UNPINNED-USES")]
    public async Task RuleIdPattern_MatchesWholeRuleId(string pattern)
    {
        string[] patterns = [pattern];
        var ignored = DiagnosticsIgnoreFilter.IsIgnored(patterns, "action is not pinned", "unpinned-uses");

        await Assert.That(ignored).IsTrue();
    }

    [Test]
    [Arguments("unpinned")]
    [Arguments("uses")]
    [Arguments("unpinned-uses-x")]
    [Arguments(" unpinned-uses")]
    public async Task RuleIdPattern_PartOfRuleId_DoesNotMatch(string pattern)
    {
        string[] patterns = [pattern];
        var ignored = DiagnosticsIgnoreFilter.IsIgnored(patterns, "action is not pinned", "unpinned-uses");

        await Assert.That(ignored).IsFalse();
    }

    [Test]
    public async Task NoRuleId_MatchesMessageOnly()
    {
        string[] patterns = ["unpinned-uses"];
        var ignored = DiagnosticsIgnoreFilter.IsIgnored(patterns, "action is not pinned", ruleId: null);

        await Assert.That(ignored).IsFalse();
    }

    [Test]
    public async Task NoPatterns_NeverIgnored()
    {
        string[] patterns = [];
        var ignored = DiagnosticsIgnoreFilter.IsIgnored(patterns, "anything", ruleId: null);

        await Assert.That(ignored).IsFalse();
    }
}
