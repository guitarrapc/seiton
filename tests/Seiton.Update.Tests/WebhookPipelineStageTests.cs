using System.Text.Json;
using Seiton.Update.Sources;

namespace Seiton.Update.Tests;

/// <summary>
/// Integration tests for Stage 2 (Parse) and Stage 3 (Merge) of the webhook pipeline.
/// These tests operate exclusively on local files — no network access.
/// They verify that parse/merge logic is deterministic and produces the expected outputs
/// given the raw source files already committed to the repository.
/// </summary>
public sealed class WebhookPipelineStageTests
{
    // Stage 2: ParseLocalSourceFiles

    [Test]
    public async Task ParseLocalSourceFiles_ProducesOutputMatchingCommittedParsedFiles()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var fetcher = new GitHubWebhookFetcher();
            fetcher.ParseLocalSourceFiles(tempRepo);

            var parsedDir = Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "parsed");
            var actualSchema = File.ReadAllText(Path.Combine(parsedDir, "schema-webhook-events.json")).Replace("\r\n", "\n");
            var actualDocs = File.ReadAllText(Path.Combine(parsedDir, "docs-webhook-events.json")).Replace("\r\n", "\n");

            var committedDir = Path.Combine(repoRoot, "data", "sources", "webhooks", "github", "parsed");
            var expectedSchema = File.ReadAllText(Path.Combine(committedDir, "schema-webhook-events.json")).Replace("\r\n", "\n");
            var expectedDocs = File.ReadAllText(Path.Combine(committedDir, "docs-webhook-events.json")).Replace("\r\n", "\n");

            await Assert.That(actualSchema).IsEqualTo(expectedSchema);
            await Assert.That(actualDocs).IsEqualTo(expectedDocs);
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task ParseLocalSourceFiles_SchemaSnapshot_ContainsExpectedEventNames()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var fetcher = new GitHubWebhookFetcher();
            fetcher.ParseLocalSourceFiles(tempRepo);

            var parsedSchemaPath = Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "parsed", "schema-webhook-events.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(parsedSchemaPath));
            var eventNames = doc.RootElement
                .GetProperty("events")
                .EnumerateArray()
                .Select(e => e.GetProperty("name").GetString())
                .Where(n => n is not null)
                .ToHashSet(StringComparer.Ordinal);

            // Core webhook events that must come from the schema
            await Assert.That(eventNames).Contains("push");
            await Assert.That(eventNames).Contains("pull_request");
            await Assert.That(eventNames).Contains("check_suite");
            await Assert.That(eventNames).Contains("issues");
            await Assert.That(eventNames).Contains("repository_dispatch");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task ParseLocalSourceFiles_DocsSnapshot_PullRequestMarkedAsUnparseable()
    {
        // pull_request uses Liquid template cells; it should be docs-known but hasParseableActivityTypes=false
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var fetcher = new GitHubWebhookFetcher();
            fetcher.ParseLocalSourceFiles(tempRepo);

            var parsedDocsPath = Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "parsed", "docs-webhook-events.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(parsedDocsPath));
            var prEvent = doc.RootElement
                .GetProperty("events")
                .EnumerateArray()
                .FirstOrDefault(e => e.GetProperty("name").GetString() == "pull_request");

            await Assert.That(prEvent.ValueKind).IsNotEqualTo(JsonValueKind.Undefined);
            await Assert.That(prEvent.GetProperty("hasParseableActivityTypes").GetBoolean()).IsFalse();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task ParseLocalSourceFiles_DocsSnapshot_CheckSuiteMarkedAsParseable()
    {
        // check_suite has a plain table in Docs (no Liquid); should be parseable
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var fetcher = new GitHubWebhookFetcher();
            fetcher.ParseLocalSourceFiles(tempRepo);

            var parsedDocsPath = Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "parsed", "docs-webhook-events.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(parsedDocsPath));
            var csEvent = doc.RootElement
                .GetProperty("events")
                .EnumerateArray()
                .FirstOrDefault(e => e.GetProperty("name").GetString() == "check_suite");

            await Assert.That(csEvent.ValueKind).IsNotEqualTo(JsonValueKind.Undefined);
            await Assert.That(csEvent.GetProperty("hasParseableActivityTypes").GetBoolean()).IsTrue();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task ParseLocalSourceFiles_MissingRawFiles_ThrowsFileNotFoundException()
    {
        var tempRepo = Path.Combine(Path.GetTempPath(), "seiton-update-tests-empty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRepo);

        try
        {
            var fetcher = new GitHubWebhookFetcher();
            await Assert.That(() => fetcher.ParseLocalSourceFiles(tempRepo)).ThrowsException();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    // Stage 3: MergeParsedSources

    [Test]
    public async Task MergeParsedSources_ProducesOutputMatchingCommittedSnapshot()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            var fetcher = new GitHubWebhookFetcher();
            fetcher.MergeParsedSources(tempRepo);

            var actual = File.ReadAllText(
                Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "webhook_types.json"))
                .Replace("\r\n", "\n");

            var expected = File.ReadAllText(
                Path.Combine(repoRoot, "data", "sources", "webhooks", "github", "webhook_types.json"))
                .Replace("\r\n", "\n");

            await Assert.That(actual).IsEqualTo(expected);
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_DefaultIncludesSchemaOnlyEvents()
    {
        // project, project_card, project_column exist only in schema (not in Docs)
        // They must be present when excludeSchemaOnly=false (default)
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            var fetcher = new GitHubWebhookFetcher();
            fetcher.MergeParsedSources(tempRepo, excludeSchemaOnly: false);

            var snapshotPath = Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "webhook_types.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(snapshotPath));
            var names = doc.RootElement
                .GetProperty("events")
                .EnumerateArray()
                .Select(e => e.GetProperty("name").GetString())
                .ToHashSet(StringComparer.Ordinal);

            await Assert.That(names).Contains("project");
            await Assert.That(names).Contains("project_card");
            await Assert.That(names).Contains("project_column");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_ExcludeSchemaOnly_OmitsSchemaOnlyEvents()
    {
        // Use synthetic parsed fixtures: inject a fake "schema_only_event" that is absent from Docs.
        // When excludeSchemaOnly=true it must be omitted; when false, it must appear.
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            // Append a schema-only entry to the parsed schema file.
            InjectSchemaOnlyEvent(tempRepo, "fake_schema_only_event");

            var fetcher = new GitHubWebhookFetcher();
            fetcher.MergeParsedSources(tempRepo, excludeSchemaOnly: true);

            var snapshotPath = Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "webhook_types.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(snapshotPath));
            var names = doc.RootElement
                .GetProperty("events")
                .EnumerateArray()
                .Select(e => e.GetProperty("name").GetString())
                .ToHashSet(StringComparer.Ordinal);

            await Assert.That(names).DoesNotContain("fake_schema_only_event");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_ExcludeSchemaOnly_DocsKnownEventsStillPresent()
    {
        // pull_request is docs-known (heading) even though its table is unparseable (Liquid).
        // It must survive excludeSchemaOnly because it is recognized by Docs.
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            var fetcher = new GitHubWebhookFetcher();
            fetcher.MergeParsedSources(tempRepo, excludeSchemaOnly: true);

            var snapshotPath = Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "webhook_types.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(snapshotPath));
            var names = doc.RootElement
                .GetProperty("events")
                .EnumerateArray()
                .Select(e => e.GetProperty("name").GetString())
                .ToHashSet(StringComparer.Ordinal);

            await Assert.That(names).Contains("pull_request");
            await Assert.That(names).Contains("pull_request_target");
            await Assert.That(names).Contains("push");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_CheckSuiteFollowsDocsNotSchema()
    {
        // Docs has check_suite = [completed]; schema adds requested/rerequested.
        // Merged output must follow Docs: only [completed].
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            var fetcher = new GitHubWebhookFetcher();
            fetcher.MergeParsedSources(tempRepo);

            var snapshotPath = Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "webhook_types.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(snapshotPath));
            var csEvent = doc.RootElement
                .GetProperty("events")
                .EnumerateArray()
                .FirstOrDefault(e => e.GetProperty("name").GetString() == "check_suite");

            await Assert.That(csEvent.ValueKind).IsNotEqualTo(JsonValueKind.Undefined);
            var types = csEvent.GetProperty("activityTypes")
                .EnumerateArray()
                .Select(t => t.GetString())
                .ToArray();

            await Assert.That(types).Contains("completed");
            await Assert.That(types).DoesNotContain("requested");
            await Assert.That(types).DoesNotContain("rerequested");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_ProjectSchemaOnlyTypes_AreAlphabeticallySortedAndIncludeUpdated()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            var fetcher = new GitHubWebhookFetcher();
            fetcher.MergeParsedSources(tempRepo);

            var snapshotPath = Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "webhook_types.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(snapshotPath));
            var projectEvent = doc.RootElement
                .GetProperty("events")
                .EnumerateArray()
                .First(e => e.GetProperty("name").GetString() == "project");

            var types = projectEvent.GetProperty("activityTypes")
                .EnumerateArray()
                .Select(t => t.GetString()!)
                .ToArray();

            await Assert.That(string.Join(',', types)).IsEqualTo("closed,created,deleted,edited,reopened,updated");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_IsIdempotent()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            var fetcher = new GitHubWebhookFetcher();
            fetcher.MergeParsedSources(tempRepo);
            var firstRun = File.ReadAllText(
                Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "webhook_types.json"));

            fetcher.MergeParsedSources(tempRepo);
            var secondRun = File.ReadAllText(
                Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "webhook_types.json"));

            await Assert.That(secondRun).IsEqualTo(firstRun);
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_MissingParsedFiles_ThrowsFileNotFoundException()
    {
        var tempRepo = Path.Combine(Path.GetTempPath(), "seiton-update-tests-empty-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRepo);

        try
        {
            var fetcher = new GitHubWebhookFetcher();
            await Assert.That(() => fetcher.MergeParsedSources(tempRepo)).ThrowsException();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    // Helpers

    [Test]
    public async Task MergeParsedSources_DefaultMode_IncludesInjectedSchemaOnlyEvent()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            InjectSchemaOnlyEvent(tempRepo, "fake_schema_only_event");

            var fetcher = new GitHubWebhookFetcher();
            fetcher.MergeParsedSources(tempRepo, excludeSchemaOnly: false);

            var snapshotPath = Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "webhook_types.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(snapshotPath));
            var names = doc.RootElement
                .GetProperty("events")
                .EnumerateArray()
                .Select(e => e.GetProperty("name").GetString())
                .ToHashSet(StringComparer.Ordinal);

            await Assert.That(names).Contains("fake_schema_only_event");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    // Stage 2: actions/languageservices schema (drift report source)

    [Test]
    public async Task ParseLocalSourceFiles_LanguageServicesSnapshot_MatchesCommittedParsedFile()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithRaw(repoRoot);

        try
        {
            var fetcher = new GitHubWebhookFetcher();
            fetcher.ParseLocalSourceFiles(tempRepo);

            var actual = File.ReadAllText(
                Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "parsed", "languageservices-webhook-events.json"))
                .Replace("\r\n", "\n");
            var expected = File.ReadAllText(
                Path.Combine(repoRoot, "data", "sources", "webhooks", "github", "parsed", "languageservices-webhook-events.json"))
                .Replace("\r\n", "\n");

            await Assert.That(actual).IsEqualTo(expected);
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    // Stage 3: supplemental activity types

    [Test]
    [Arguments("pull_request")]
    [Arguments("pull_request_target")]
    public async Task MergeParsedSources_CommittedSupplemental_AddsStackedToPullRequestEvents(string eventName)
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            new GitHubWebhookFetcher().MergeParsedSources(tempRepo);

            var types = ReadSnapshotTypes(tempRepo, eventName);
            await Assert.That(types).Contains("stacked");
            await Assert.That(types).IsEquivalentTo(types.OrderBy(static x => x, StringComparer.Ordinal).ToArray());
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_SupplementalTypes_AreMergedSortedAndDeduplicated()
    {
        // Docs give check_suite = [completed]. "completed" is listed again and must not be duplicated.
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            WriteSupplemental(tempRepo, """
            { "schemaVersion": 1, "events": [ { "name": "check_suite", "activityTypes": ["zzz_fake", "completed", "aaa_fake"] } ] }
            """);

            new GitHubWebhookFetcher().MergeParsedSources(tempRepo);

            await Assert.That(string.Join(',', ReadSnapshotTypes(tempRepo, "check_suite"))).IsEqualTo("aaa_fake,completed,zzz_fake");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_SupplementalForEventWithoutTypes_AddsTypes()
    {
        // push has no activity types today. GitHub can add types to such an event later.
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            WriteSupplemental(tempRepo, """
            { "schemaVersion": 1, "events": [ { "name": "push", "activityTypes": ["fake"] } ] }
            """);

            new GitHubWebhookFetcher().MergeParsedSources(tempRepo);

            await Assert.That(string.Join(',', ReadSnapshotTypes(tempRepo, "push"))).IsEqualTo("fake");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_WithoutSupplementalFile_KeepsOfficialTypes()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            File.Delete(SupplementalPath(tempRepo));

            new GitHubWebhookFetcher().MergeParsedSources(tempRepo);

            await Assert.That(string.Join(',', ReadSnapshotTypes(tempRepo, "check_suite"))).IsEqualTo("completed");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    [Arguments("not_an_event")]        // unknown event: a typo must not be dropped silently
    [Arguments("repository_dispatch")] // unconstrained types: every value is already accepted, so the entry is a mistake
    public async Task MergeParsedSources_SupplementalForUnknownOrUnconstrainedEvent_Throws(string eventName)
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            WriteSupplemental(tempRepo, $$"""
            { "schemaVersion": 1, "events": [ { "name": "{{eventName}}", "activityTypes": ["fake"] } ] }
            """);

            await Assert.That(() => new GitHubWebhookFetcher().MergeParsedSources(tempRepo))
                .Throws<InvalidDataException>();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    // Stage 3: actions/languageservices drift report

    [Test]
    public async Task MergeParsedSources_DriftReport_ListsDifferencesInBothDirections()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            // check_suite is [completed] in the snapshot. watch is [started] in the snapshot.
            WriteParsedLanguageServices(tempRepo, """
            {
              "schemaVersion": 1,
              "source": "test",
              "events": [
                { "name": "check_suite", "activityTypes": ["completed", "fake_new_type"] },
                { "name": "fake_languageservices_only_event", "activityTypes": [] },
                { "name": "repository_dispatch", "activityTypes": ["fake_constrained"] },
                { "name": "watch", "activityTypes": [] }
              ]
            }
            """);

            new GitHubWebhookFetcher().MergeParsedSources(tempRepo);

            var report = File.ReadAllText(DriftReportPath(tempRepo)).Replace("\r\n", "\n");
            await Assert.That(report).Contains("- check_suite\n  - only in languageservices: [fake_new_type]\n");
            await Assert.That(report).Contains("- watch\n  - only in snapshot: [started]\n");
            await Assert.That(report).Contains("- repository_dispatch\n  - snapshot: null\n  - languageservices: [fake_constrained]\n");
            await Assert.That(report).Contains("## Events Only in languageservices\n- fake_languageservices_only_event\n");
            await Assert.That(report).Contains("## Events Only in Snapshot\n");
            await Assert.That(report).Contains("- push\n");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_DriftReport_OmitsEventsThatAgree()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            WriteParsedLanguageServices(tempRepo, """
            {
              "schemaVersion": 1,
              "source": "test",
              "events": [
                { "name": "check_suite", "activityTypes": ["completed"] },
                { "name": "repository_dispatch", "activityTypes": null }
              ]
            }
            """);

            new GitHubWebhookFetcher().MergeParsedSources(tempRepo);

            var report = File.ReadAllText(DriftReportPath(tempRepo)).Replace("\r\n", "\n");
            await Assert.That(report).Contains("## Activity Type Differences\n- none\n");
            await Assert.That(report).Contains("## Events Only in languageservices\n- none\n");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_DriftReport_HasNoTimestampAndIsIdempotent()
    {
        // The weekly workflow opens a pull request when this file changes, so it must not change on its own.
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            var fetcher = new GitHubWebhookFetcher();
            fetcher.MergeParsedSources(tempRepo);
            var first = File.ReadAllText(DriftReportPath(tempRepo));

            fetcher.MergeParsedSources(tempRepo);
            var second = File.ReadAllText(DriftReportPath(tempRepo));

            await Assert.That(second).IsEqualTo(first);
            await Assert.That(first).DoesNotContain("generated-at");
            await Assert.That(first).DoesNotContain(DateTime.UtcNow.Year.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-");
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_DriftReport_MatchesCommittedReport()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            new GitHubWebhookFetcher().MergeParsedSources(tempRepo);

            var actual = File.ReadAllText(DriftReportPath(tempRepo)).Replace("\r\n", "\n");
            var expected = File.ReadAllText(DriftReportPath(repoRoot)).Replace("\r\n", "\n");

            await Assert.That(actual).IsEqualTo(expected);
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    [Test]
    public async Task MergeParsedSources_MissingParsedLanguageServicesFile_Throws()
    {
        var repoRoot = FindRepoRoot();
        var tempRepo = CreateTempRepoWithParsed(repoRoot);

        try
        {
            File.Delete(Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "parsed", "languageservices-webhook-events.json"));

            await Assert.That(() => new GitHubWebhookFetcher().MergeParsedSources(tempRepo))
                .Throws<FileNotFoundException>();
        }
        finally
        {
            Directory.Delete(tempRepo, recursive: true);
        }
    }

    private static string SupplementalPath(string root)
        => Path.Combine(root, "data", "sources", "webhooks", "github", "supplemental-activity-types.json");

    private static string DriftReportPath(string root)
        => Path.Combine(root, "data", "sources", "reports", "languageservices-webhooks-drift.md");

    private static void WriteSupplemental(string tempRepo, string json)
        => File.WriteAllText(SupplementalPath(tempRepo), json);

    private static void WriteParsedLanguageServices(string tempRepo, string json)
        => File.WriteAllText(
            Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "parsed", "languageservices-webhook-events.json"),
            json);

    private static string[] ReadSnapshotTypes(string tempRepo, string eventName)
    {
        var snapshotPath = Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "webhook_types.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(snapshotPath));
        return doc.RootElement
            .GetProperty("events")
            .EnumerateArray()
            .First(e => e.GetProperty("name").GetString() == eventName)
            .GetProperty("activityTypes")
            .EnumerateArray()
            .Select(static t => t.GetString()!)
            .ToArray();
    }

    private static string CreateTempRepoWithRaw(string repoRoot)
    {
        var tempRepo = Path.Combine(Path.GetTempPath(), "seiton-update-tests-" + Guid.NewGuid().ToString("N"));
        var dstSources = Path.Combine(tempRepo, "data", "sources");
        Directory.CreateDirectory(dstSources);
        File.Copy(
            Path.Combine(repoRoot, "data", "sources", "manifest.json"),
            Path.Combine(dstSources, "manifest.json"),
            overwrite: true);

        var srcRaw = Path.Combine(repoRoot, "data", "sources", "webhooks", "github", "raw");
        var dstRaw = Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "raw");
        Directory.CreateDirectory(dstRaw);

        foreach (var file in Directory.GetFiles(srcRaw))
        {
            File.Copy(file, Path.Combine(dstRaw, Path.GetFileName(file)));
        }

        return tempRepo;
    }

    private static string CreateTempRepoWithParsed(string repoRoot)
    {
        var tempRepo = Path.Combine(Path.GetTempPath(), "seiton-update-tests-" + Guid.NewGuid().ToString("N"));
        var dstSources = Path.Combine(tempRepo, "data", "sources");
        Directory.CreateDirectory(dstSources);
        File.Copy(
            Path.Combine(repoRoot, "data", "sources", "manifest.json"),
            Path.Combine(dstSources, "manifest.json"),
            overwrite: true);

        var srcParsed = Path.Combine(repoRoot, "data", "sources", "webhooks", "github", "parsed");
        var dstParsed = Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "parsed");
        Directory.CreateDirectory(dstParsed);

        foreach (var file in Directory.GetFiles(srcParsed))
        {
            File.Copy(file, Path.Combine(dstParsed, Path.GetFileName(file)));
        }

        // Also need the reports dir for the diff report output
        Directory.CreateDirectory(Path.Combine(tempRepo, "data", "sources", "reports"));

        File.Copy(SupplementalPath(repoRoot), SupplementalPath(tempRepo));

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

    /// <summary>
    /// Appends a schema-only event (absent from docs-webhook-events.json) to the parsed schema
    /// snapshot in a temp repo. Used to test excludeSchemaOnly logic without relying on real
    /// schema-only events (which may not exist if sources stay in sync).
    /// </summary>
    private static void InjectSchemaOnlyEvent(string tempRepo, string eventName)
    {
        var parsedSchemaPath = Path.Combine(tempRepo, "data", "sources", "webhooks", "github", "parsed", "schema-webhook-events.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(parsedSchemaPath));

        var events = doc.RootElement.GetProperty("events").EnumerateArray()
            .Select(e => new { name = e.GetProperty("name").GetString()!, activityTypes = (object?)e.GetProperty("activityTypes") })
            .Append(new { name = eventName, activityTypes = (object?)null })
            .OrderBy(e => e.name, StringComparer.Ordinal)
            .ToArray();

        var updated = new
        {
            schemaVersion = doc.RootElement.GetProperty("schemaVersion").GetInt32(),
            source = doc.RootElement.GetProperty("source").GetString()!,
            events,
        };

        var json = JsonSerializer.Serialize(updated, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        });
        File.WriteAllText(parsedSchemaPath, json.Replace("\r\n", "\n"));
    }
}
