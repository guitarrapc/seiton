using Seiton.Benchmark;
using Seiton.Core.Linting;
using Seiton.Core.Parsing;
using Seiton.Core.Parsing.Ast;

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

    // Clean_ReportsNoDiagnostics and Violations_ReportEveryLocalRule pass without the second cron of each input.
    // Only that cron makes schedule-event check every date: the first one ends before the dates, and a cron whose
    // matching days are adjacent early in the year, such as '1,58 0,23 * * *', ends at the first pair.
    [Test]
    [Arguments(RuleCoverageInputs.Variant.Clean, "0 3 * * 1", "1,58 0,23 1 * *")]
    [Arguments(RuleCoverageInputs.Variant.Violations, "0 3 * *", "1,58 0,23 1,28 2,3 *")]
    public async Task ScheduleCrons_MakeTheRuleCheckEveryDate(RuleCoverageInputs.Variant variant, string first, string second)
    {
        var document = RuleCoverageInputs.Load(variant)[0];
        var result = WorkflowParser.ParseDirect(document.Utf8Yaml, document.FilePath, out var arena);

        var crons = new List<string>();
        var events = new EventRefList(arena, result.Workflow!.On);
        for (var i = 0; i < events.Count; i++)
        {
            if (events[i].Kind != EventKind.Scheduled)
            {
                continue;
            }

            var schedules = events[i].AsScheduled().Schedules;
            for (var j = 0; j < schedules.Count; j++)
            {
                crons.Add(schedules[j].Cron.Decode());
            }
        }

        await Assert.That(string.Join('\n', crons)).IsEqualTo($"{first}\n{second}");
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
