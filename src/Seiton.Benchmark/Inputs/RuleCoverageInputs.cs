using Seiton.Core.Linting;
using System.Reflection;

namespace Seiton.Benchmark;

/// <summary>
/// Documents that make every local rule do its work: <see cref="Variant.Violations"/> makes each local rule report,
/// and <see cref="Variant.Clean"/> has the same shape with nothing to report.
/// BenchmarkRuleCoverageTests in Seiton.Core.Tests keeps them in step with the rule catalog.
/// </summary>
public static class RuleCoverageInputs
{
    public enum Variant
    {
        Violations,
        Clean,
    }

    public readonly record struct Document(string FilePath, byte[] Utf8Yaml);

    /// <summary>Local rules that the inputs do not make report, each for a stated reason.</summary>
    internal static readonly string[] NotCoveredRuleIds =
    [
        // Reads the metadata of a local action from the disk. The benchmark measures lint without file system access.
        "local-action-inputs",
    ];

    // Resource name stem and the path the document is linted as. The path decides the document kind.
    private static readonly (string Stem, string FilePath)[] Documents =
    [
        ("workflow", ".github/workflows/release.yml"),
        ("workflow-pr", ".github/workflows/pr.yml"),
        ("action", "action.yml"),
    ];

    internal static Document[] Load(Variant variant)
    {
        var suffix = variant == Variant.Violations ? "violations" : "clean";
        var assembly = typeof(RuleCoverageInputs).Assembly;
        var documents = new Document[Documents.Length];
        for (var i = 0; i < Documents.Length; i++)
        {
            var name = $"RuleCoverage.{Documents[i].Stem}-{suffix}.yml";
            documents[i] = new Document(Documents[i].FilePath, ReadResource(assembly, name));
        }

        return documents;
    }

    internal static LintConfig CreateConfig(Document document, bool fixEnabled) => new()
    {
        Utf8Yaml = document.Utf8Yaml,
        FilePath = document.FilePath,
        ReadWorkflowLockfile = false,
        Rules = new Dictionary<string, RuleConfig>(StringComparer.Ordinal)
        {
            ["concurrency-limits"] = new RuleConfig(),
            ["forbidden-uses"] = new RuleConfig { Deny = ["bad-org/*"] },
        },
        Fix = new FixConfig
        {
            Enabled = fixEnabled,
            Defaults = new FixDefaultsConfig { JobTimeoutMinutes = 360 },
        },
    };

    private static byte[] ReadResource(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded resource '{name}' is missing.");
        using var reader = new StreamReader(stream);

        // Byte offsets must not depend on the line endings of the checkout.
        return System.Text.Encoding.UTF8.GetBytes(reader.ReadToEnd().Replace("\r\n", "\n"));
    }
}
