using System.Text.Json;
using Seiton.Update.Services;
using Seiton.Update.Sources;

namespace Seiton.Update.Tests;

public sealed class PopularActionsPipelineStageTests
{
    [Test]
    public async Task ValidateTargetsConfig_WhenTargetsContainsObsoleteUrlProperty_Throws()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var targetsPath = Path.Combine(tempRepo, "data", "sources", "popular-actions", "targets.json");
            var targetsJson = """
                        {
                            "schemaVersion": 1,
                            "targets": [
                                {
                                    "actionRef": "actions/checkout@v6",
                                    "uses": "actions/checkout",
                                    "url": "https://raw.githubusercontent.com/actions/checkout/v6/action.yml",
                                    "rawFileName": "actions_checkout.action.yml"
                                }
                            ]
                        }
                        """;
            File.WriteAllText(targetsPath, targetsJson.Replace("\r\n", "\n"));
            SetPopularActionsSourceUrlsInManifest(tempRepo,
                "https://raw.githubusercontent.com/actions/checkout/v6/action.yml");

            var fetcher = new GitHubPopularActionsFetcher();
            await Assert.That(() => fetcher.ValidateTargetsConfig(tempRepo)).Throws<InvalidDataException>();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task ValidateTargetsConfig_WhenValid_DoesNotThrow()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var fetcher = new GitHubPopularActionsFetcher();
            fetcher.ValidateTargetsConfig(tempRepo);
            var targetsPath = Path.Combine(tempRepo, "data", "sources", "popular-actions", "targets.json");
            await Assert.That(File.Exists(targetsPath)).IsTrue();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task ValidateTargetsConfig_WhenDuplicateRawFileName_Throws()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var targetsPath = Path.Combine(tempRepo, "data", "sources", "popular-actions", "targets.json");
            var targetsJson = """
                        {
                            "schemaVersion": 1,
                            "targets": [
                                {
                                    "actionRef": "actions/checkout@v4",
                                    "uses": "actions/checkout",
                                    "rawFileName": "dup.action.yml"
                                },
                                {
                                    "actionRef": "actions/setup-node@v4",
                                    "uses": "actions/setup-node",
                                    "rawFileName": "dup.action.yml"
                                }
                            ]
                        }
                        """;
            File.WriteAllText(targetsPath, targetsJson.Replace("\r\n", "\n"));
            SetPopularActionsSourceUrlsInManifest(tempRepo,
                "https://raw.githubusercontent.com/actions/checkout/v4/action.yml",
                "https://raw.githubusercontent.com/actions/setup-node/v4/action.yml");

            var fetcher = new GitHubPopularActionsFetcher();
            await Assert.That(() => fetcher.ValidateTargetsConfig(tempRepo)).ThrowsException();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task ValidateTargetsConfig_WhenConfigMissing_Throws()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var targetsPath = Path.Combine(tempRepo, "data", "sources", "popular-actions", "targets.json");
            File.Delete(targetsPath);

            var fetcher = new GitHubPopularActionsFetcher();
            await Assert.That(() => fetcher.ValidateTargetsConfig(tempRepo)).ThrowsException();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task ValidateTargetsConfig_WhenManifestUrlDoesNotMatchUses_Throws()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var targetsPath = Path.Combine(tempRepo, "data", "sources", "popular-actions", "targets.json");
            var targetsJson = """
                        {
                            "schemaVersion": 1,
                            "targets": [
                                {
                                    "actionRef": "actions/checkout@v6",
                                    "uses": "actions/checkout",
                                    "rawFileName": "actions_checkout.action.yml"
                                }
                            ]
                        }
                        """;
            File.WriteAllText(targetsPath, targetsJson.Replace("\r\n", "\n"));
            SetPopularActionsSourceUrlsInManifest(tempRepo,
                "https://raw.githubusercontent.com/actions/cache/v5/action.yml");

            var fetcher = new GitHubPopularActionsFetcher();
            await Assert.That(() => fetcher.ValidateTargetsConfig(tempRepo)).Throws<InvalidDataException>();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task ValidateTargetsConfig_WhenManifestUrlRefMismatch_Throws()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var targetsPath = Path.Combine(tempRepo, "data", "sources", "popular-actions", "targets.json");
            var targetsJson = """
                        {
                            "schemaVersion": 1,
                            "targets": [
                                {
                                    "actionRef": "actions/checkout@v6",
                                    "uses": "actions/checkout",
                                    "rawFileName": "actions_checkout.action.yml"
                                }
                            ]
                        }
                        """;
            File.WriteAllText(targetsPath, targetsJson.Replace("\r\n", "\n"));
            SetPopularActionsSourceUrlsInManifest(tempRepo,
                "https://raw.githubusercontent.com/actions/checkout/v5/action.yml");

            var fetcher = new GitHubPopularActionsFetcher();
            await Assert.That(() => fetcher.ValidateTargetsConfig(tempRepo)).Throws<InvalidDataException>();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task ParseLocalSourceFiles_UsesTargetsConfigToSelectActionSet()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var targetsPath = Path.Combine(tempRepo, "data", "sources", "popular-actions", "targets.json");
            var targetsJson = """
                        {
                            "schemaVersion": 1,
                            "targets": [
                                {
                                    "actionRef": "actions/checkout@v6",
                                    "uses": "actions/checkout",
                                    "rawFileName": "actions_checkout.action.yml"
                                }
                            ]
                        }
                        """;
            File.WriteAllText(targetsPath, targetsJson.Replace("\r\n", "\n"));
            SetPopularActionsSourceUrlsInManifest(tempRepo,
                "https://raw.githubusercontent.com/actions/checkout/v6/action.yml");

            var fetcher = new GitHubPopularActionsFetcher();
            fetcher.ParseLocalSourceFiles(tempRepo);

            var parsedPath = Path.Combine(tempRepo, "data", "sources", "popular-actions", "github", "parsed", "popular-actions-metadata.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(parsedPath));

            var actions = doc.RootElement.GetProperty("actions").EnumerateArray().ToList();
            await Assert.That(actions.Count).IsEqualTo(1);
            await Assert.That(actions[0].GetProperty("uses").GetString()).IsEqualTo("actions/checkout");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task ParseLocalSourceFiles_WhenTargetsConfigHasDuplicateUses_Throws()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var targetsPath = Path.Combine(tempRepo, "data", "sources", "popular-actions", "targets.json");
            var targetsJson = """
                        {
                            "schemaVersion": 1,
                            "targets": [
                                {
                                    "actionRef": "actions/checkout@v4",
                                    "uses": "actions/checkout",
                                    "rawFileName": "actions_checkout_v4.action.yml"
                                },
                                {
                                    "actionRef": "actions/checkout@v4",
                                    "uses": "actions/checkout",
                                    "rawFileName": "actions_setup-node_v4.action.yml"
                                }
                            ]
                        }
                        """;
            File.WriteAllText(targetsPath, targetsJson.Replace("\r\n", "\n"));

            var fetcher = new GitHubPopularActionsFetcher();
            await Assert.That(() => fetcher.ParseLocalSourceFiles(tempRepo)).ThrowsException();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task ParseLocalSourceFiles_WhenTargetsConfigMissingRequiredField_Throws()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var targetsPath = Path.Combine(tempRepo, "data", "sources", "popular-actions", "targets.json");
            var targetsJson = """
                        {
                            "schemaVersion": 1,
                            "targets": [
                                {
                                    "actionRef": "actions/checkout@v4",
                                    "uses": "",
                                    "rawFileName": "actions_checkout_v4.action.yml"
                                }
                            ]
                        }
                        """;
            File.WriteAllText(targetsPath, targetsJson.Replace("\r\n", "\n"));

            var fetcher = new GitHubPopularActionsFetcher();
            await Assert.That(() => fetcher.ParseLocalSourceFiles(tempRepo)).ThrowsException();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task ParseLocalSourceFiles_ProducesOutputMatchingCommittedParsedFile()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var fetcher = new GitHubPopularActionsFetcher();
            fetcher.ParseLocalSourceFiles(tempRepo);

            var actual = File.ReadAllText(
                Path.Combine(tempRepo, "data", "sources", "popular-actions", "github", "parsed", "popular-actions-metadata.json"))
                .Replace("\r\n", "\n");

            var expected = File.ReadAllText(
                Path.Combine(repoRoot, "data", "sources", "popular-actions", "github", "parsed", "popular-actions-metadata.json"))
                .Replace("\r\n", "\n");

            await Assert.That(actual).IsEqualTo(expected);
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_ProducesOutputMatchingCommittedSnapshot()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            var fetcher = new GitHubPopularActionsFetcher();
            fetcher.MergeParsedSources(tempRepo);

            var actual = File.ReadAllText(
                Path.Combine(tempRepo, "data", "sources", "popular-actions", "github", "popular_actions.json"))
                .Replace("\r\n", "\n");

            var expected = File.ReadAllText(
                Path.Combine(repoRoot, "data", "sources", "popular-actions", "github", "popular_actions.json"))
                .Replace("\r\n", "\n");

            await Assert.That(actual).IsEqualTo(expected);
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_WhenTargetsConfigInvalid_Throws()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            var targetsPath = Path.Combine(tempRepo, "data", "sources", "popular-actions", "targets.json");
            var targetsJson = """
                        {
                            "schemaVersion": 1,
                            "targets": [
                                {
                                    "actionRef": "actions/checkout@v4",
                                    "uses": "actions/checkout",
                                    "rawFileName": "dup.action.yml"
                                },
                                {
                                    "actionRef": "actions/setup-node@v4",
                                    "uses": "actions/setup-node",
                                    "rawFileName": "dup.action.yml"
                                }
                            ]
                        }
                        """;
            File.WriteAllText(targetsPath, targetsJson.Replace("\r\n", "\n"));
            SetPopularActionsSourceUrlsInManifest(tempRepo,
                "https://raw.githubusercontent.com/actions/checkout/v4/action.yml",
                "https://raw.githubusercontent.com/actions/setup-node/v4/action.yml");

            var fetcher = new GitHubPopularActionsFetcher();
            await Assert.That(() => fetcher.MergeParsedSources(tempRepo)).ThrowsException();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_SnapshotContainsKnownActionAndInputs()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            var fetcher = new GitHubPopularActionsFetcher();
            fetcher.MergeParsedSources(tempRepo);

            var path = Path.Combine(tempRepo, "data", "sources", "popular-actions", "github", "popular_actions.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(path));

            var checkout = doc.RootElement
                .GetProperty("actions")
                .EnumerateArray()
                .FirstOrDefault(x => x.GetProperty("uses").GetString() == "actions/checkout");

            await Assert.That(checkout.ValueKind).IsNotEqualTo(JsonValueKind.Undefined);

            var inputNames = checkout.GetProperty("inputs")
                .EnumerateArray()
                .Select(x => x.GetProperty("name").GetString())
                .ToHashSet(StringComparer.Ordinal);

            await Assert.That(inputNames).Contains("fetch-depth");
            await Assert.That(inputNames).Contains("repository");
            await Assert.That(inputNames).Contains("token");

            // Verify requiredPermissions from supplemental merge
            var reqPerms = checkout.GetProperty("requiredPermissions")
                .EnumerateArray()
                .Select(x => (scope: x.GetProperty("scope").GetString()!, access: x.GetProperty("access").GetString()!))
                .ToList();

            await Assert.That(reqPerms).Contains(("contents", "read"));
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_SnapshotContainsOutputsAndRunsUsing()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            var fetcher = new GitHubPopularActionsFetcher();
            fetcher.MergeParsedSources(tempRepo);

            var path = Path.Combine(tempRepo, "data", "sources", "popular-actions", "github", "popular_actions.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(path));

            // actions/cache should have outputs and runsUsing
            var cache = doc.RootElement
                .GetProperty("actions")
                .EnumerateArray()
                .FirstOrDefault(x => x.GetProperty("uses").GetString() == "actions/cache");

            await Assert.That(cache.ValueKind).IsNotEqualTo(JsonValueKind.Undefined);

            // Verify runsUsing is present and non-empty
            var runsUsing = cache.GetProperty("runsUsing").GetString();
            await Assert.That(runsUsing).IsNotNull();
            await Assert.That(runsUsing!.Length).IsGreaterThan(0);

            // Verify outputs are present
            var outputNames = cache.GetProperty("outputs")
                .EnumerateArray()
                .Select(x => x.GetProperty("name").GetString())
                .ToHashSet(StringComparer.Ordinal);

            await Assert.That(outputNames).Contains("cache-hit");

            // Verify all actions have runsUsing
            foreach (var action in doc.RootElement.GetProperty("actions").EnumerateArray())
            {
                var uses = action.GetProperty("uses").GetString();
                var ru = action.GetProperty("runsUsing").GetString();
                await Assert.That(ru).IsNotNull().Because($"action '{uses}' should have runsUsing");
            }
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_SnapshotCarriesRuntimeThresholdsFromTargets()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            var fetcher = new GitHubPopularActionsFetcher();
            fetcher.MergeParsedSources(tempRepo);

            var path = Path.Combine(tempRepo, "data", "sources", "popular-actions", "github", "popular_actions.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var actions = doc.RootElement.GetProperty("actions").EnumerateArray()
                .ToDictionary(x => x.GetProperty("uses").GetString()!, StringComparer.Ordinal);

            await Assert.That(actions["actions/setup-go"].GetProperty("maxDeprecatedMajorVersion").GetInt32()).IsEqualTo(4);
            await Assert.That(actions["actions/setup-go"].GetProperty("maxNode20MajorVersion").GetInt32()).IsEqualTo(5);
            await Assert.That(actions["rhysd/action-setup-vim"].GetProperty("maxNode20MajorVersion").GetInt32()).IsEqualTo(0);
            await Assert.That(actions["actions/setup-go"].GetProperty("metadataMajorVersion").GetInt32()).IsEqualTo(7);
            await Assert.That(actions["octokit/request-action"].GetProperty("metadataMajorVersion").GetInt32()).IsEqualTo(3);
            await Assert.That(actions["pypa/gh-action-pypi-publish"].GetProperty("metadataMajorVersion").GetInt32()).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    [Arguments(3, 3)]
    [Arguments(4, 3)]
    [Arguments(-2, -1)]
    [Arguments(-1, 0)]
    [Arguments(0, -1)]
    public async Task ValidateTargetsConfig_WhenRuntimeThresholdsInvalid_Throws(int maxDeprecated, int maxNode20)
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var targetsPath = Path.Combine(tempRepo, "data", "sources", "popular-actions", "targets.json");
            var targetsJson = $$"""
                        {
                            "schemaVersion": 1,
                            "targets": [
                                {
                                    "actionRef": "actions/checkout@v7",
                                    "uses": "actions/checkout",
                                    "rawFileName": "actions_checkout.action.yml",
                                    "maxDeprecatedMajorVersion": {{maxDeprecated}},
                                    "maxNode20MajorVersion": {{maxNode20}}
                                }
                            ]
                        }
                        """;
            File.WriteAllText(targetsPath, targetsJson.Replace("\r\n", "\n"));
            SetPopularActionsSourceUrlsInManifest(tempRepo,
                "https://raw.githubusercontent.com/actions/checkout/v7/action.yml");

            var fetcher = new GitHubPopularActionsFetcher();
            await Assert.That(() => fetcher.ValidateTargetsConfig(tempRepo)).Throws<InvalidDataException>();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    [Arguments(3, 0)]
    [Arguments(0, 2)]
    [Arguments(3, 4)]
    public async Task ValidateTargetsConfig_WhenNode20ThresholdUnsetOrAboveDeprecatedThreshold_DoesNotThrow(int maxDeprecated, int maxNode20)
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var targetsPath = Path.Combine(tempRepo, "data", "sources", "popular-actions", "targets.json");
            var targetsJson = $$"""
                        {
                            "schemaVersion": 1,
                            "targets": [
                                {
                                    "actionRef": "actions/checkout@v7",
                                    "uses": "actions/checkout",
                                    "rawFileName": "actions_checkout.action.yml",
                                    "maxDeprecatedMajorVersion": {{maxDeprecated}},
                                    "maxNode20MajorVersion": {{maxNode20}}
                                }
                            ]
                        }
                        """;
            File.WriteAllText(targetsPath, targetsJson.Replace("\r\n", "\n"));
            SetPopularActionsSourceUrlsInManifest(tempRepo,
                "https://raw.githubusercontent.com/actions/checkout/v7/action.yml");

            var fetcher = new GitHubPopularActionsFetcher();
            fetcher.ValidateTargetsConfig(tempRepo);
            await Assert.That(File.Exists(targetsPath)).IsTrue();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    private static string CreateTempRepoWithRaw(string repoRoot)
    {
        var tempRepo = Path.Combine(Path.GetTempPath(), "seiton-update-tests-" + Guid.NewGuid().ToString("N"));
        var srcRaw = Path.Combine(repoRoot, "data", "sources", "popular-actions", "github", "raw");
        var srcTargets = Path.Combine(repoRoot, "data", "sources", "popular-actions", "targets.json");
        var dstSourcesDir = Path.Combine(tempRepo, "data", "sources");
        var dstTargetsDir = Path.Combine(tempRepo, "data", "sources", "popular-actions");
        var dstRaw = Path.Combine(tempRepo, "data", "sources", "popular-actions", "github", "raw");
        Directory.CreateDirectory(dstSourcesDir);
        File.Copy(
            Path.Combine(repoRoot, "data", "sources", "manifest.json"),
            Path.Combine(dstSourcesDir, "manifest.json"),
            overwrite: true);
        Directory.CreateDirectory(dstTargetsDir);
        Directory.CreateDirectory(dstRaw);

        File.Copy(srcTargets, Path.Combine(dstTargetsDir, "targets.json"), overwrite: true);

        foreach (var file in Directory.GetFiles(srcRaw))
        {
            File.Copy(file, Path.Combine(dstRaw, Path.GetFileName(file)));
        }

        return tempRepo;
    }

    private static string CreateTempRepoWithParsed(string repoRoot)
    {
        var tempRepo = Path.Combine(Path.GetTempPath(), "seiton-update-tests-" + Guid.NewGuid().ToString("N"));
        var srcParsed = Path.Combine(repoRoot, "data", "sources", "popular-actions", "github", "parsed");
        var srcTargets = Path.Combine(repoRoot, "data", "sources", "popular-actions", "targets.json");
        var dstSourcesDir = Path.Combine(tempRepo, "data", "sources");
        var dstTargetsDir = Path.Combine(tempRepo, "data", "sources", "popular-actions");
        var dstParsed = Path.Combine(tempRepo, "data", "sources", "popular-actions", "github", "parsed");
        Directory.CreateDirectory(dstSourcesDir);
        File.Copy(
            Path.Combine(repoRoot, "data", "sources", "manifest.json"),
            Path.Combine(dstSourcesDir, "manifest.json"),
            overwrite: true);
        Directory.CreateDirectory(dstTargetsDir);
        Directory.CreateDirectory(dstParsed);

        File.Copy(srcTargets, Path.Combine(dstTargetsDir, "targets.json"), overwrite: true);

        // Copy supplemental files (e.g., supplemental-required-permissions.json)
        foreach (var supFile in Directory.GetFiles(
            Path.Combine(repoRoot, "data", "sources", "popular-actions"), "supplemental-*.json"))
        {
            File.Copy(supFile, Path.Combine(dstTargetsDir, Path.GetFileName(supFile)), overwrite: true);
        }

        foreach (var file in Directory.GetFiles(srcParsed))
        {
            File.Copy(file, Path.Combine(dstParsed, Path.GetFileName(file)));
        }

        return tempRepo;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var slnxPath = Path.Combine(dir.FullName, "seiton.slnx");
            if (File.Exists(slnxPath))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Repository root not found from test base directory.");
    }

    private static void SetPopularActionsSourceUrlsInManifest(string tempRepo, params string[] urls)
    {
        var svc = new ManifestService();
        var manifest = svc.Load(tempRepo);
        var entry = manifest.Entries.First(static e =>
            string.Equals(e.Dataset, "popular-actions", StringComparison.Ordinal));
        entry.SourceUrls = urls.ToList();
        svc.Save(tempRepo, manifest);
    }
}
