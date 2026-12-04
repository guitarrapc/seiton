using BenchmarkDotNet.Order;
using Seiton.Core.Linting;
using System.Text;

namespace Seiton.Benchmark;

/// <summary>
/// Lints workflow files of a temporary repository on one <see cref="LintEngine"/>, as the CLI does.
/// A fully qualified path makes the engine find the repository root and the lockfile state on disk.
/// A relative path does not, so it is the cost without those lookups. Mean is per file.
/// </summary>
[MemoryDiagnoser]
[RankColumn]
[Orderer(SummaryOrderPolicy.FastestToSlowest)]
public class WorkflowLockfileBenchmark
{
    public enum WorkflowPathKind
    {
        Relative,
        FullPathWithoutLockfile,
        FullPathWithLockfile,
    }

    private const int FileCount = 8;

    [Params(WorkflowPathKind.Relative, WorkflowPathKind.FullPathWithoutLockfile, WorkflowPathKind.FullPathWithLockfile)]
    public WorkflowPathKind PathKind { get; set; }

    private string _root = string.Empty;
    private string[] _paths = [];
    private byte[] _yamlBytes = [];
    private LintEngine _engine = null!;
    private LintConfig _lintConfig = null!;

    [GlobalSetup]
    public void Setup()
    {
        _yamlBytes = Encoding.UTF8.GetBytes(WorkflowYamlBuilder.Build(jobCount: 1, stepsPerJob: 3));
        _root = Path.Combine(Path.GetTempPath(), "seiton-bench-lockfile", Guid.NewGuid().ToString("N"));
        var workflowDirectory = Path.Combine(_root, ".github", "workflows");
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        Directory.CreateDirectory(workflowDirectory);

        _paths = new string[FileCount];
        var lockfile = new StringBuilder("version: 'v0.0.3'\nworkflows:\n");
        for (var i = 0; i < FileCount; i++)
        {
            var relativePath = $".github/workflows/ci{i}.yml";
            var fullPath = Path.Combine(workflowDirectory, $"ci{i}.yml");
            File.WriteAllBytes(fullPath, _yamlBytes);
            _paths[i] = PathKind == WorkflowPathKind.Relative ? relativePath : fullPath;
            lockfile.Append("    '").Append(relativePath).Append("':\n        - 'actions/checkout@v4'\n");
        }

        lockfile.Append("""
            dependencies:
                'actions/checkout@v4':
                    ref: 'v4'
                    commit: 'sha1-3d3c42e5aac5ba805825da76410c181273ba90b1'
                    owner_id: 44036562
                    repo_id: 197814629

            """.Replace("\r\n", "\n"));
        if (PathKind == WorkflowPathKind.FullPathWithLockfile)
        {
            File.WriteAllText(Path.Combine(workflowDirectory, "actions.lock"), lockfile.ToString());
        }

        _engine = new LintEngine();
        _lintConfig = new LintConfig();
    }

    [Benchmark(OperationsPerInvoke = FileCount, Description = "LintEngine.Check (workflow files of one repository)")]
    public int CheckWorkflows()
    {
        var count = 0;
        for (var i = 0; i < _paths.Length; i++)
        {
            using var result = _engine.Check(_yamlBytes, _paths[i], _lintConfig);
            count += result.Diagnostics.Length;
        }

        return count;
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
