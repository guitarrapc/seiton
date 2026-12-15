using Seiton.Core.Linting;

namespace Seiton.Benchmark;

/// <summary>
/// Lints documents that make every local rule do its work (<see cref="RuleCoverageInputs"/>):
/// two workflows and one composite action per operation.
/// <see cref="RuleCoverageInputs.Variant.Violations"/> measures the paths that report,
/// and <see cref="RuleCoverageInputs.Variant.Clean"/> measures the checks on the same shape with nothing to report.
/// </summary>
[MemoryDiagnoser]
[RankColumn]
[Orderer(BenchmarkDotNet.Order.SummaryOrderPolicy.FastestToSlowest)]
public class RuleCoverageLintBenchmark
{
    [Params(RuleCoverageInputs.Variant.Violations, RuleCoverageInputs.Variant.Clean)]
    public RuleCoverageInputs.Variant Input { get; set; }

    [Params(false, true)]
    public bool FixEnabled { get; set; }

    private RuleCoverageInputs.Document[] _documents = [];
    private LintConfig[] _configs = [];
    private LintEngine _engine = null!;

    [GlobalSetup]
    public void Setup()
    {
        _documents = RuleCoverageInputs.Load(Input);
        _configs = new LintConfig[_documents.Length];
        for (var i = 0; i < _documents.Length; i++)
        {
            _configs[i] = RuleCoverageInputs.CreateConfig(_documents[i], FixEnabled);
        }

        _engine = new LintEngine();

        // Guard: fail fast when an input no longer has the shape the variant promises.
        var count = CheckDocuments();
        if (Input == RuleCoverageInputs.Variant.Clean ? count != 0 : count == 0)
        {
            throw new InvalidOperationException(
                $"Rule coverage input '{Input}' reports {count} diagnostics — update src/Seiton.Benchmark/Inputs and run BenchmarkRuleCoverageTests.");
        }
    }

    [Benchmark(Baseline = true, Description = "LintEngine.Check (parse + lint, 3 documents)")]
    public int CheckDocuments()
    {
        var count = 0;
        for (var i = 0; i < _documents.Length; i++)
        {
            using var result = _engine.Check(_documents[i].Utf8Yaml, _documents[i].FilePath, _configs[i]);
            count += result.Diagnostics.Length;
        }

        return count;
    }
}
