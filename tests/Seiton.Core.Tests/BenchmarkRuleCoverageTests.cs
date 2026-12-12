using Seiton.Benchmark;
using Seiton.Core.Linting;

namespace Seiton.Core.Tests;

/// <summary>
/// Keeps the rule coverage inputs of <c>RuleCoverageLintBenchmark</c> in step with the rule catalog.
/// The inputs are in src/Seiton.Benchmark/Inputs.
/// </summary>
public sealed class BenchmarkRuleCoverageTests
{
    [Test]
    public async Task Violations_ReportEveryLocalRule()
    {
        var reported = new HashSet<string>(StringComparer.Ordinal);
        var engine = new LintEngine();
        foreach (var document in RuleCoverageInputs.Load(RuleCoverageInputs.Variant.Violations))
        {
            using var result = engine.Check(document.Utf8Yaml, document.FilePath, RuleCoverageInputs.CreateConfig(document, fixEnabled: false));
            foreach (var diagnostic in result.Diagnostics)
            {
                if (diagnostic.RuleId is { } ruleId)
                {
                    reported.Add(ruleId);
                }
            }
        }

        var missing = RuleCatalog.GetAllRuleDescriptors()
            .Where(d => !d.IsOnline && !RuleCoverageInputs.NotCoveredRuleIds.Contains(d.Id))
            .Select(d => d.Id)
            .Where(id => !reported.Contains(id))
            .ToArray();

        await Assert.That(missing).IsEmpty();
    }

    // The other cron of each input ends before schedule-event reads the dates, and the tests above pass without these two.
    [Test]
    public async Task ScheduleCrons_ReachTheDateCheck()
    {
        var violations = RuleCoverageInputs.Load(RuleCoverageInputs.Variant.Violations)[0];
        using var result = new LintEngine().Check(violations.Utf8Yaml, violations.FilePath, RuleCoverageInputs.CreateConfig(violations, fixEnabled: false));
        var messages = result.Diagnostics.ToArray().Where(d => d.RuleId == "schedule-event").Select(d => d.Message).ToArray();
        await Assert.That(messages.Count(m => m.Contains("shortest interval between two times in the cron expression is 3 minutes", StringComparison.Ordinal))).IsEqualTo(1);

        // Nothing is reported for the clean cron, so its text is the only sign that it is there.
        var clean = System.Text.Encoding.UTF8.GetString(RuleCoverageInputs.Load(RuleCoverageInputs.Variant.Clean)[0].Utf8Yaml);
        await Assert.That(clean).Contains("- cron: '1,58 0,23 1 * *'\n");
    }

    [Test]
    public async Task NotCoveredRuleIds_AreLocalRules()
    {
        var localIds = RuleCatalog.GetAllRuleDescriptors().Where(d => !d.IsOnline).Select(d => d.Id).ToHashSet(StringComparer.Ordinal);

        await Assert.That(RuleCoverageInputs.NotCoveredRuleIds.Where(id => !localIds.Contains(id)).ToArray()).IsEmpty();
    }

    [Test]
    public async Task Clean_ReportsNoDiagnostics()
    {
        var engine = new LintEngine();
        foreach (var document in RuleCoverageInputs.Load(RuleCoverageInputs.Variant.Clean))
        {
            using var result = engine.Check(document.Utf8Yaml, document.FilePath, RuleCoverageInputs.CreateConfig(document, fixEnabled: false));
            var reported = result.Diagnostics.ToArray().Select(d => $"{document.FilePath}: {d.RuleId}: {d.Message}").ToArray();

            await Assert.That(reported).IsEmpty();
        }
    }
}
