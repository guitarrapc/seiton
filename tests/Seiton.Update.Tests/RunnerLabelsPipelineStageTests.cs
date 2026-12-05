using System.Text.Json;
using Seiton.Update.Parsers;
using Seiton.Update.Sources;

namespace Seiton.Update.Tests;

public sealed class RunnerLabelsPipelineStageTests
{
    [Test]
    public async Task MergeParsedSources_IncludesDeprecatedLabelsFromCuratedFile()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            var fetcher = new GitHubRunnerLabelsFetcher();
            fetcher.MergeParsedSources(tempRepo);

            var snapshotPath = Path.Combine(tempRepo, "data", "sources", "runner-labels", "github", "runner_labels.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(snapshotPath));

            await Assert.That(doc.RootElement.TryGetProperty("deprecatedLabels", out var deprecatedElement)).IsTrue();
            var deprecated = deprecatedElement
                .EnumerateArray()
                .Select(static x => x.GetProperty("label").GetString()!)
                .ToArray();

            await Assert.That(deprecated).IsEquivalentTo(new[]
            {
                "ubuntu-22.04",
                "ubuntu-22.04-arm",
                "windows-11-vs2026-arm",
                "windows-2025-vs2026",
            });

            // Every curated label is still a documented label. Every replacement is a documented label that is not deprecated.
            var known = doc.RootElement.GetProperty("stableLabels").EnumerateArray()
                .Concat(doc.RootElement.GetProperty("previewLabels").EnumerateArray())
                .Select(static x => x.GetString()!)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var entry in deprecatedElement.EnumerateArray())
            {
                await Assert.That(known.Contains(entry.GetProperty("label").GetString()!)).IsTrue();
                await Assert.That(entry.GetProperty("referenceUrl").GetString()!).StartsWith("https://");

                var replacements = entry.GetProperty("replacements").EnumerateArray().Select(static x => x.GetString()!).ToArray();
                await Assert.That(replacements.Length).IsGreaterThan(0);
                foreach (var replacement in replacements)
                {
                    await Assert.That(known.Contains(replacement)).IsTrue();
                    await Assert.That(deprecated.Contains(replacement)).IsFalse();
                }
            }
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_MergesDeprecatedLabelsIntoSnapshot()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            File.WriteAllText(
                Path.Combine(tempRepo, "data", "sources", "runner-labels", "github", "deprecated-labels.json"),
                """
                {
                  "schemaVersion": 2,
                  "deprecatedLabels": [
                    {
                      "label": "ubuntu-22.04-arm",
                      "replacements": ["ubuntu-26.04-arm", "ubuntu-24.04-arm"],
                      "referenceUrl": "https://example.test/arm",
                      "deprecatedFrom": "2026-09-17",
                      "retiresOn": "2027-04-17"
                    },
                    {
                      "label": "ubuntu-22.04",
                      "replacements": ["ubuntu-24.04"],
                      "referenceUrl": "https://example.test/x64"
                    }
                  ]
                }
                """);

            var fetcher = new GitHubRunnerLabelsFetcher();
            fetcher.MergeParsedSources(tempRepo);

            var snapshotPath = Path.Combine(tempRepo, "data", "sources", "runner-labels", "github", "runner_labels.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(snapshotPath));
            var deprecated = doc.RootElement
                .GetProperty("deprecatedLabels")
                .EnumerateArray()
                .Select(static x => JsonSerializer.Serialize(x))
                .ToArray();

            // Sorted by label. Replacements keep the written order. Dates stay in the curated file only.
            await Assert.That(deprecated.Length).IsEqualTo(2);
            await Assert.That(deprecated[0]).IsEqualTo("""{"label":"ubuntu-22.04","replacements":["ubuntu-24.04"],"referenceUrl":"https://example.test/x64"}""");
            await Assert.That(deprecated[1]).IsEqualTo("""{"label":"ubuntu-22.04-arm","replacements":["ubuntu-26.04-arm","ubuntu-24.04-arm"],"referenceUrl":"https://example.test/arm"}""");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_MergedDeprecatedLabels_RoundTripThroughSourceParser()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            File.WriteAllText(
                Path.Combine(tempRepo, "data", "sources", "runner-labels", "github", "deprecated-labels.json"),
                """
                {
                  "deprecatedLabels": [
                    { "label": "ubuntu-22.04", "replacements": ["ubuntu-24.04", "ubuntu-26.04"], "referenceUrl": "https://example.test/x64" }
                  ]
                }
                """);

            new GitHubRunnerLabelsFetcher().MergeParsedSources(tempRepo);

            var snapshotPath = Path.Combine(tempRepo, "data", "sources", "runner-labels", "github", "runner_labels.json");
            var model = new GitHubRunnerLabelsSourceParser().Parse(snapshotPath);

            await Assert.That(model.DeprecatedLabels.Count).IsEqualTo(1);
            await Assert.That(model.DeprecatedLabels[0].Label).IsEqualTo("ubuntu-22.04");
            await Assert.That(string.Join(",", model.DeprecatedLabels[0].Replacements)).IsEqualTo("ubuntu-24.04,ubuntu-26.04");
            await Assert.That(model.DeprecatedLabels[0].ReferenceUrl).IsEqualTo("https://example.test/x64");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    [Arguments("""{ "deprecatedLabels": ["ubuntu-22.04"] }""")]
    [Arguments("""{ "deprecatedLabels": [{ "replacements": ["ubuntu-24.04"], "referenceUrl": "https://example.test/x" }] }""")]
    [Arguments("""{ "deprecatedLabels": [{ "label": " ", "replacements": ["ubuntu-24.04"], "referenceUrl": "https://example.test/x" }] }""")]
    [Arguments("""{ "deprecatedLabels": [{ "label": "ubuntu-22.04", "referenceUrl": "https://example.test/x" }] }""")]
    [Arguments("""{ "deprecatedLabels": [{ "label": "ubuntu-22.04", "replacements": [], "referenceUrl": "https://example.test/x" }] }""")]
    [Arguments("""{ "deprecatedLabels": [{ "label": "ubuntu-22.04", "replacements": "ubuntu-24.04", "referenceUrl": "https://example.test/x" }] }""")]
    [Arguments("""{ "deprecatedLabels": [{ "label": "ubuntu-22.04", "replacements": [""], "referenceUrl": "https://example.test/x" }] }""")]
    [Arguments("""{ "deprecatedLabels": [{ "label": "ubuntu-22.04", "replacements": ["ubuntu-24.04"] }] }""")]
    [Arguments("""{ "deprecatedLabels": [{ "label": "ubuntu-22.04", "replacements": ["ubuntu-24.04"], "referenceUrl": "" }] }""")]
    [Arguments("""{ "deprecatedLabels": [{ "label": "ubuntu-22.04", "replacements": ["ubuntu-24.04"], "referenceUrl": "2026-09-17" }] }""")]
    [Arguments("""{ "deprecatedLabels": [{ "label": "ubuntu-22.04", "replacements": ["ubuntu-24.04"], "referenceUrl": "https://example.test/x" }, { "label": "ubuntu-22.04", "replacements": ["ubuntu-26.04"], "referenceUrl": "https://example.test/y" }] }""")]
    public async Task MergeParsedSources_InvalidDeprecatedLabelEntry_ThrowsInvalidDataException(string json)
    {
        // An entry without a replacement or a reference gives a warning that the user cannot act on.
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            File.WriteAllText(
                Path.Combine(tempRepo, "data", "sources", "runner-labels", "github", "deprecated-labels.json"),
                json);

            var fetcher = new GitHubRunnerLabelsFetcher();
            await Assert.That(() => fetcher.MergeParsedSources(tempRepo))
                .Throws<InvalidDataException>();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_InvalidDeprecatedLabelsRoot_ThrowsInvalidDataException()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            File.WriteAllText(
                Path.Combine(tempRepo, "data", "sources", "runner-labels", "github", "deprecated-labels.json"),
                "[]");

            var fetcher = new GitHubRunnerLabelsFetcher();
            await Assert.That(() => fetcher.MergeParsedSources(tempRepo))
                .Throws<InvalidDataException>();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_InvalidDeprecatedLabelsProperty_ThrowsInvalidDataException()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            File.WriteAllText(
                Path.Combine(tempRepo, "data", "sources", "runner-labels", "github", "deprecated-labels.json"),
                """
                {
                  "deprecatedLabels": "ubuntu-22.04"
                }
                """);

            var fetcher = new GitHubRunnerLabelsFetcher();
            await Assert.That(() => fetcher.MergeParsedSources(tempRepo))
                .Throws<InvalidDataException>();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    private static string CreateTempRepoWithParsed(string repoRoot)
    {
        var tempRepo = Path.Combine(Path.GetTempPath(), "seiton-runner-labels-tests-" + Guid.NewGuid().ToString("N"));
        var baseDir = Path.Combine(tempRepo, "data", "sources", "runner-labels", "github");
        var parsedDir = Path.Combine(baseDir, "parsed");
        Directory.CreateDirectory(parsedDir);

        File.Copy(
            Path.Combine(repoRoot, "data", "sources", "runner-labels", "github", "parsed", "docs-runner-labels.json"),
            Path.Combine(parsedDir, "docs-runner-labels.json"),
            overwrite: true);
        File.Copy(
            Path.Combine(repoRoot, "data", "sources", "runner-labels", "github", "supplemental-labels.json"),
            Path.Combine(baseDir, "supplemental-labels.json"),
            overwrite: true);
        File.Copy(
            Path.Combine(repoRoot, "data", "sources", "runner-labels", "github", "deprecated-labels.json"),
            Path.Combine(baseDir, "deprecated-labels.json"),
            overwrite: true);

        return tempRepo;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "seiton.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Repository root not found from test base directory.");
    }
}
